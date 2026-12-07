using Bi.Api.Controllers;
using Bi.Application.Charts;
using Xunit;

namespace Bi.Tests;

/// <summary>
/// 阶段9 AI 加持：LLM 回复解析（fence/裸JSON）、spec 修正（白名单剔除）、提示词含字段清单与规则
/// </summary>
public class AiDatasetChatTests
{
    [Theory]
    [InlineData("{\"title\":\"t\",\"measures\":[]}", "t")]
    [InlineData("```json\n{\"title\":\"t2\",\"measures\":[]}\n```", "t2")]
    [InlineData("好的，这是定义：\n{\"title\":\"t3\",\"measures\":[]} \n请查收", "t3")]
    public void ExtractJson_Should_Handle_Fences_And_Prose(string reply, string expectedTitle)
    {
        var json = AiDatasetController.ExtractJson(reply);
        var spec = ChartSpecV2Parser.Parse(json);
        Assert.Equal(expectedTitle, spec.Title);
    }

    [Fact]
    public void SanitizeSpec_Should_Drop_Fields_Outside_Whitelist()
    {
        var spec = ChartSpecV2Parser.Parse("""
        {
          "version": 2,
          "dimensions":[{"field":"dept_name"},{"field":"patient_height"}],
          "measures":[{"field":"amount","agg":"sum"},{"field":"magic","agg":"sum"}],
          "filters":[{"field":"dept_name","operator":"=","value":"内科"},{"field":"hack","operator":"=","value":"x"}]
        }
        """);
        var warnings = new List<string>();
        AiDatasetController.SanitizeSpec(spec, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dept_name", "amount" }, warnings);

        Assert.Equal(new[] { "dept_name" }, spec.Dimensions.Select(d => d.Field));
        Assert.Equal(new[] { "amount" }, spec.Measures.Select(m => m.Field));
        Assert.Single(spec.Filters);
        Assert.Contains(warnings, w => w.Contains("剔除"));
    }

    [Fact]
    public void Prompt_Should_List_Fields_Rules_And_CurrentSpec()
    {
        var ds = new Bi.Domain.Entities.Dataset
        {
            Fields = new List<Bi.Domain.Entities.DatasetField>
            {
                new() { FieldName = "dept_name", FieldAlias = "科室", DataType = "text", Role = "dim" },
                new() { FieldName = "charge_time", FieldAlias = "收费时间", DataType = "timestamp", Role = "date" },
                new() { FieldName = "amount", FieldAlias = "金额", DataType = "decimal", Role = "measure", AggType = "sum" }
            },
            CalcFields = """[{"name":"实际金额","expr":"1"}]"""
        };
        var prompt = new AiDatasetController(null!, null!, null!, null!, null!, null!).BuildPrompt(ds, "各科室费用", """{"dimensions":[]}""");
        Assert.Contains("dept_name", prompt);
        Assert.Contains("charge_time", prompt);
        Assert.Contains("实际金额", prompt);
        Assert.Contains("count_distinct", prompt);
        Assert.Contains("当前图表定义", prompt);
        Assert.Contains("只能", prompt);
    }

    [Fact]
    public void PanelPrompt_Should_Require_Complementary_Charts()
    {
        var ds = new Bi.Domain.Entities.Dataset
        {
            Fields = new List<Bi.Domain.Entities.DatasetField> { new() { FieldName = "dept_name", DataType = "text", Role = "dim" } }
        };
        var prompt = new AiDatasetController(null!, null!, null!, null!, null!, null!).BuildPanelPrompt(ds, "门诊分析", "我的面板");
        Assert.Contains("charts", prompt);
        Assert.Contains("2-4 个", prompt);
        Assert.Contains("我的面板", prompt);
    }
}
