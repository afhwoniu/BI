using System.Text.Json;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Domain.Entities;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 阶段6 下钻与明细用例：点击行为配置解析、联动参数（org/dept 传业务取值）、数据集角色映射
/// </summary>
public class ChartClickTests
{
    private static JsonElement Json(string s) => JsonSerializer.SerializeToElement(s);

    // ---------- 点击行为定义 ----------

    [Fact]
    public void Click_Config_Should_Round_Trip()
    {
        var config = """
        {
          "version": 2,
          "title": "t",
          "dimensions": [{"field":"dept_name"}],
          "measures": [{"field":"amount","agg":"sum"}],
          "click": {
            "action": "drill",
            "drillPath": [
              {"field":"charge_time","granularity":"month"},
              {"field":"charge_time","granularity":"day"}
            ]
          }
        }
        """;
        var spec = ChartSpecV2Parser.Parse(config);
        Assert.NotNull(spec.Click);
        Assert.Equal("drill", spec.Click.Action);
        Assert.Equal(2, spec.Click.DrillPath.Count);
        Assert.Equal("month", spec.Click.DrillPath[0].Granularity);
        Assert.Null(spec.Click.Detail);

        var roundTrip = ChartSpecV2Parser.Parse(ChartSpecV2Parser.Serialize(spec));
        Assert.NotNull(roundTrip.Click);
        Assert.Equal("day", roundTrip.Click.DrillPath[1].Granularity);
    }

    [Fact]
    public void Click_Detail_Config_Should_Parse()
    {
        var config = """
        {
          "version": 2,
          "click": {
            "action": "detail",
            "detail": {"datasetId": 5, "mappings": {"dept_name": "dept", "charge_time": "charge_date"}}
          }
        }
        """;
        var spec = ChartSpecV2Parser.Parse(config);
        Assert.Equal("detail", spec.Click?.Action);
        Assert.Equal(5L, spec.Click?.Detail?.DatasetId);
        Assert.Equal("dept", spec.Click?.Detail?.Mappings["dept_name"]);
    }

    [Fact]
    public void Old_Config_Should_Have_No_Click()
    {
        var spec = ChartSpecV2Parser.Parse("{}");
        Assert.Null(spec.Click);
        var legacy = ChartSpecV2Parser.Parse("""{"title":"旧图表","dimensions":[{"field":"a"}]}""");
        Assert.Null(legacy.Click);
    }

    // ---------- 联动参数：org/dept 传业务取值（点击联动传类目值，不是节点ID） ----------

    private static Dataset DatasetOf(params (string Name, string Type, string Role)[] fields) => new()
    {
        Fields = fields.Select(f => new DatasetField { FieldName = f.Name, DataType = f.Type, Role = f.Role }).ToList()
    };

    [Fact]
    public void Org_Param_With_Business_Value_Should_Filter_Directly()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "link", Role = "org", Value = Json("医共体医院A") } },
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            new List<DataPermissionService.OrgInput>(), new List<DataPermissionFilter>(), null, ds.Fields.ToList());

        Assert.Null(outcome.Error);
        var f = outcome.Filters.Single();
        Assert.Equal("=", f.Operator);
        Assert.Equal("医共体医院A", ((JsonElement)f.Value!).GetString());
    }

    [Fact]
    public void Org_Param_Mixed_Nodes_And_Values_Should_Union()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        var orgs = new List<DataPermissionService.OrgInput> { new(2, 0, """["医共体医院A"]""") };
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "link", Role = "org", Value = JsonSerializer.SerializeToElement(new object[] { 2, "医共体医院B" }) } },
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            orgs, new List<DataPermissionFilter>(), null, ds.Fields.ToList());

        Assert.Null(outcome.Error);
        Assert.Equal("in", outcome.Filters.Single().Operator);
        var values = ((JsonElement)outcome.Filters.Single().Value!).EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("医共体医院A", values);
        Assert.Contains("医共体医院B", values);
    }

    [Fact]
    public void Org_Param_Business_Value_Out_Of_Scope_Should_Be_Rejected()
    {
        var ds = DatasetOf(("hospital_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        var userFilters = new List<DataPermissionFilter> { new() { ScopeKind = "org", AllowedValues = new() { "医共体医院B" } } };
        var outcome = ChartParamCore.Resolve(
            new[] { new ChartParamInput { Key = "link", Role = "org", Value = Json("医共体医院A") } },
            DatasetParamMap.Empty, new[] { "hospital_name" }, PermissionFieldMap.Parse("""{"org":"hospital_name"}"""), null,
            new List<DataPermissionService.OrgInput>(), userFilters, null, ds.Fields.ToList());

        Assert.NotNull(outcome.Error);
        Assert.Contains("数据范围", outcome.Error);
    }

    // ---------- 数据集角色映射（联动把维度字段翻译成角色用） ----------

    [Fact]
    public void Role_Field_Map_Should_Fill_Defaults_From_Permission_And_Date_Fields()
    {
        var ds = DatasetOf(("charge_time", "timestamp", "date"), ("hospital_name", "text", "dim"), ("dept_name", "text", "dim"));
        ds.PermissionFields = """{"org":"hospital_name"}""";
        ds.ParamSchema = """{"roles":[{"key":"dept","field":"dept_name"}]}""";

        var map = ChartParamRoleMap.Build(ds);
        Assert.Equal("charge_time", map["time"]);
        Assert.Equal("hospital_name", map["org"]);
        Assert.Equal("dept_name", map["dept"]);
        Assert.False(map.ContainsKey("doctor"));
    }
}
