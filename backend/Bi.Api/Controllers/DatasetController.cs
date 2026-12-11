using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Params;
using Bi.Application.Permissions;
using Bi.Application.Services;
using Bi.Application.Sql;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bi.Api.Controllers;

/// <summary>
/// 数据集管理控制器
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[HasPermission(PermissionCodes.DatasetView)]
public partial class DatasetController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IBusinessSqlGateway _sqlGateway;
    private readonly ISchemaService _schemaService;
    private readonly IDataPermissionService _dataPermission;
    private readonly ILogger<DatasetController> _logger;

    public DatasetController(BiDbContext db, IBusinessSqlGateway sqlGateway, ISchemaService schemaService,
        IDataPermissionService dataPermission, ILogger<DatasetController> logger)
    {
        _db = db;
        _sqlGateway = sqlGateway;
        _schemaService = schemaService;
        _dataPermission = dataPermission;
        _logger = logger;
    }

    /// <summary>
    /// 获取数据集列表
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<DatasetDto>>>> GetList()
    {
        var list = await _db.Datasets
            .Include(d => d.Datasource)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new DatasetDto
            {
                Id = d.Id,
                Name = d.Name,
                DatasourceId = d.DatasourceId,
                DatasourceName = d.Datasource != null ? d.Datasource.Name : null,
                Remark = d.Remark,
                // 声明了 SQL 参数的数据集只能当下拉值域用（前端在选择器里标"仅值域"并禁用）
                HasSqlParams = d.SqlParams != null && d.SqlParams != "[]",
                CreatedAt = d.CreatedAt,
                UpdatedAt = d.UpdatedAt
            })
            .ToListAsync();
        return Ok(ApiResponse<List<DatasetDto>>.Success(list));
    }

    /// <summary>
    /// 获取数据集详情
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<DatasetDetailDto>>> GetById(long id)
    {
        var ds = await _db.Datasets
            .Include(d => d.Fields)
            .FirstOrDefaultAsync(d => d.Id == id);
        if (ds == null)
            return Ok(ApiResponse<DatasetDetailDto>.Fail("数据集不存在", 404));

        return Ok(ApiResponse<DatasetDetailDto>.Success(new DatasetDetailDto
        {
            Id = ds.Id,
            Name = ds.Name,
            DatasourceId = ds.DatasourceId,
            SqlText = ds.SqlText,
            ParamSchema = ds.ParamSchema,
            CalcFields = ds.CalcFields,
            SqlParams = ds.SqlParams,
            IsPublicOptions = ds.IsPublicOptions,
            Remark = ds.Remark,
            Fields = ds.Fields.OrderBy(f => f.SortOrder).Select(ToFieldDto).ToList(),
            PermissionFields = ToPermissionDto(ds.PermissionFields)
        }));
    }

    private static PermissionFieldDto ToPermissionDto(string? json)
    {
        var map = PermissionFieldMap.Parse(json);
        return new PermissionFieldDto { Org = map.Org, Dept = map.Dept };
    }

    /// <summary>校验表单里的机构/科室列声明；通过时返回要落库的 JSON（没声明为 null）</summary>
    private static string? ValidatePermissionFields(PermissionFieldDto? fields, out string? stored)
    {
        stored = null;
        if (fields == null) return null;
        var map = new PermissionFieldMap { Org = fields.Org, Dept = fields.Dept };
        var error = PermissionFieldMap.Validate(map);
        if (error != null) return error;
        stored = PermissionFieldMap.ToJson(map);
        return null;
    }

    /// <summary>校验参数字段映射（阶段5 参数统一）；原样落库（null = 不动/清空由调用方决定）</summary>
    private static string? ValidateParamSchema(string? paramSchema)
        => string.IsNullOrWhiteSpace(paramSchema) ? null : DatasetParamMap.Validate(paramSchema);

    /// <summary>
    /// 校验 SQL 参数定义（参数中心·值域级联用）：JSON 形状、名字合法不重复、
    /// SQL 里出现的 @占位 都有声明、声明的参数都在 SQL 里出现（声明了却不用，多半是漏改）。
    /// </summary>
    private static string? ValidateSqlParams(string? sqlParams, string sqlText)
    {
        var error = DatasetSqlParamDef.Validate(sqlParams);
        if (error != null) return error;
        var defs = DatasetSqlParamDef.Parse(sqlParams);
        if (defs.Count == 0) return null;
        var undeclared = DatasetSqlParamDef.FindUnDeclaredPlaceholder(sqlText, defs);
        if (undeclared != null)
            return $"SQL 里的参数 @{undeclared} 没有在\"SQL 参数\"里声明，请补充定义或从 SQL 里去掉";
        // 反向：声明了但 SQL 里没用到
        var placeholder = SqlSafetyValidator.NormalizeForInspectionPublic(sqlText, out _);
        foreach (var def in defs)
        {
            if (!placeholder.Contains($"@{def.Name}", StringComparison.Ordinal))
                return $"SQL 参数 \"{def.Name}\" 在 SQL 里没有用到，请去掉定义或在 SQL 里使用 @{def.Name}";
        }
        return null;
    }

    /// <summary>
    // ---------- 可视化表关联（阶段8） ----------

    /// <summary>数据源里的表清单（可视化建表用）</summary>
    [HttpGet("join/tables")]
    public async Task<ActionResult<ApiResponse<List<object>>>> GetJoinTables([FromQuery] long datasourceId)
    {
        var datasource = await _db.Datasources.FindAsync(datasourceId);
        if (datasource == null) return Ok(ApiResponse<List<object>>.Fail("数据源不存在", 404));
        try
        {
            var tables = await _schemaService.GetTablesAsync(datasourceId);
            return Ok(ApiResponse<List<object>>.Success(tables.Select(t => new { name = t.Name, comment = t.Comment }).Cast<object>().ToList()));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<object>>.Fail($"读取表清单失败: {ex.Message}"));
        }
    }

    /// <summary>某张表的列清单（可视化建表用）</summary>
    [HttpGet("join/columns")]
    public async Task<ActionResult<ApiResponse<List<object>>>> GetJoinColumns([FromQuery] long datasourceId, [FromQuery] string table)
    {
        if (!SqlIdentifier.IsValidName(table ?? string.Empty))
            return Ok(ApiResponse<List<object>>.Fail("表名不合法"));
        try
        {
            var columns = await _schemaService.GetColumnsAsync(datasourceId, table);
            return Ok(ApiResponse<List<object>>.Success(columns.Select(c => new { name = c.Name, dataType = c.DataType }).Cast<object>().ToList()));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<object>>.Fail($"读取列失败: {ex.Message}"));
        }
    }

    /// <summary>关联预览：校验配置、生成 SQL、试运行 50 行。保存时前端把生成的 SQL 作为数据集的 sql_text（普通 SQL 数据集）。</summary>
    [HttpPost("join/preview")]
    public async Task<ActionResult<ApiResponse<JoinPreviewResult>>> JoinPreview([FromBody] JoinPreviewRequest dto)
    {
        var datasource = await _db.Datasources.FindAsync(dto?.DatasourceId ?? 0);
        if (datasource == null) return Ok(ApiResponse<JoinPreviewResult>.Fail("数据源不存在", 404));

        var def = new JoinDefinition
        {
            Tables = (dto?.Tables ?? new()).Select(t => new JoinTableRef(t)).ToList(),
            Relations = (dto?.Relations ?? new()).Select(r => new JoinRelation
            {
                JoinType = r.JoinType, LeftTable = r.LeftTable, LeftColumn = r.LeftColumn,
                RightTable = r.RightTable, RightColumn = r.RightColumn
            }).ToList(),
            Outputs = (dto?.Outputs ?? new()).Select(o => new JoinOutputColumn { Table = o.Table, Column = o.Column, Alias = o.Alias }).ToList()
        };

        // JoinSqlBuilder 的元数据回调是同步签名：预先把关联涉及的表列取好
        var tableColumns = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in def.Tables.Select(t => t.Table).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var columns = await _schemaService.GetColumnsAsync(datasource.Id, table);
                tableColumns[table] = columns.Select(c => c.Name).ToList();
            }
            catch
            {
                tableColumns[table] = Array.Empty<string>();
            }
        }
        IReadOnlyCollection<string> columnsOf(string table)
            => tableColumns.TryGetValue(table, out var cols) ? cols : Array.Empty<string>();

        var build = JoinSqlBuilder.Build(def, columnsOf, datasource.Type);
        var result = new JoinPreviewResult
        {
            Sql = build.Sql,
            Columns = build.Columns,
            Warnings = build.Warnings
        };
        if (string.IsNullOrWhiteSpace(build.Sql))
            return Ok(ApiResponse<JoinPreviewResult>.Fail(build.Warnings.FirstOrDefault() ?? "关联配置不完整"));

        try
        {
            var probe = BusinessSqlLimiter.Apply(build.Sql, datasource.Type, 50, BusinessRowLimitMode.Append);
            var data = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = probe,
                MaxRows = 50,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "JoinPreview",
                UserId = CurrentUser.Id(HttpContext)
            }, HttpContext.RequestAborted);
            result.Rows = data.Rows;
            result.TotalRows = data.Rows.Count;
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<JoinPreviewResult>.Fail($"关联 SQL 执行失败：{ex.Message}"));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<JoinPreviewResult>.Fail($"关联 SQL 执行失败: {ex.Message}"));
        }
        return Ok(ApiResponse<JoinPreviewResult>.Success(result));
    }

    /// <summary>
    /// 行级计算字段校验（阶段7）：静态校验（名称/表达式）→ 按数据源试运行（未知列、类型错误在这里暴露）→ 与实际输出列重名检查。
    /// 试运行经统一网关（只读、超时、审计）。
    /// </summary>
    private async Task<string?> ValidateCalcFieldsAsync(string? calcFields, string sqlText, long datasourceId)
    {
        if (string.IsNullOrWhiteSpace(calcFields)) return null;
        var fields = DatasetCalcFields.Parse(calcFields);
        if (fields.Count == 0) return null;
        var staticError = DatasetCalcFields.Validate(calcFields, Array.Empty<string>());
        if (staticError != null) return staticError;

        var datasource = await _db.Datasources.FindAsync(datasourceId);
        if (datasource == null) return "数据源不存在";

        var (runError, columns) = DatasetCalcFields.ValidateByRun(
            sqlText, fields, datasource.Type, datasource.ConnString, datasource.Id, _sqlGateway,
            CurrentUser.Id(HttpContext), HttpContext.RequestAborted);
        if (runError != null) return $"计算字段表达式无法执行：{runError}";

        var baseNames = columns.Except(fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            if (baseNames.Contains(f.Name))
                return $"计算字段名 \"{f.Name}\" 与数据集已有的输出列重名";
        }
        return null;
    }

    /// <summary>字段实体 → DTO（含数值格式/说明/可筛选：详情接口要原样带回，否则编辑保存会冲掉）</summary>
    private static DatasetFieldDto ToFieldDto(DatasetField f) => new()
    {
        Id = f.Id,
        FieldName = f.FieldName,
        FieldAlias = f.FieldAlias,
        DataType = f.DataType,
        Role = f.Role,
        AggType = f.AggType,
        SortOrder = f.SortOrder,
        ValueFormat = f.ValueFormat,
        Description = f.Description,
        IsFilterable = f.IsFilterable
    };

    /// <summary>
    /// 新增数据集
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPost]
    public async Task<ActionResult<ApiResponse<long>>> Create([FromBody] DatasetCreateDto dto)
    {
        // SQL安全校验（统一网关校验器）
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<long>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));
        var fieldError = ValidatePermissionFields(dto.PermissionFields, out var permissionFields);
        if (fieldError != null) return Ok(ApiResponse<long>.Fail(fieldError));
        var paramError = ValidateParamSchema(dto.ParamSchema);
        if (paramError != null) return Ok(ApiResponse<long>.Fail(paramError));

        // ★ 计算字段（阶段7）：先做静态校验，保存前再按数据源试运行（数据库会报出未知列/类型错误），并检查与输出列重名
        var calcError = await ValidateCalcFieldsAsync(dto.CalcFields, dto.SqlText, dto.DatasourceId);
        if (calcError != null) return Ok(ApiResponse<long>.Fail(calcError));

        // SQL 参数（参数中心·值域级联）：声明与占位互相核对
        var sqlParamsError = ValidateSqlParams(dto.SqlParams, dto.SqlText);
        if (sqlParamsError != null) return Ok(ApiResponse<long>.Fail(sqlParamsError));

        var entity = new Dataset
        {
            Name = dto.Name,
            DatasourceId = dto.DatasourceId,
            SqlText = dto.SqlText,
            ParamSchema = dto.ParamSchema,
            SqlParams = string.IsNullOrWhiteSpace(dto.SqlParams) ? null : dto.SqlParams,
            IsPublicOptions = dto.IsPublicOptions,
            Remark = dto.Remark,
            PermissionFields = permissionFields,
            CalcFields = string.IsNullOrWhiteSpace(dto.CalcFields) ? null : dto.CalcFields,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Datasets.Add(entity);
        await _db.SaveChangesAsync();

        // 保存字段
        if (dto.Fields != null && dto.Fields.Count > 0)
        {
            var fields = dto.Fields.Select((f, i) => new DatasetField
            {
                DatasetId = entity.Id,
                FieldName = f.FieldName,
                FieldAlias = f.FieldAlias,
                DataType = f.DataType,
                Role = f.Role,
                AggType = f.AggType,
                SortOrder = i,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            }).ToList();
            _db.DatasetFields.AddRange(fields);
            await _db.SaveChangesAsync();
        }

        return Ok(ApiResponse<long>.Success(entity.Id));
    }

    /// <summary>
    /// 更新数据集
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Update(long id, [FromBody] DatasetUpdateDto dto)
    {
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<bool>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));
        var fieldError = ValidatePermissionFields(dto.PermissionFields, out var permissionFields);
        if (fieldError != null) return Ok(ApiResponse<bool>.Fail(fieldError));
        var paramError = ValidateParamSchema(dto.ParamSchema);
        if (paramError != null) return Ok(ApiResponse<bool>.Fail(paramError));
        if (dto.CalcFields != null)
        {
            var calcError = await ValidateCalcFieldsAsync(dto.CalcFields, dto.SqlText, dto.DatasourceId);
            if (calcError != null) return Ok(ApiResponse<bool>.Fail(calcError));
        }

        // SQL 参数（参数中心·值域级联）：声明与占位互相核对
        var sqlParamsError = ValidateSqlParams(dto.SqlParams, dto.SqlText);
        if (sqlParamsError != null) return Ok(ApiResponse<bool>.Fail(sqlParamsError));

        var entity = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据集不存在", 404));
        if (dto.PermissionFields != null) entity.PermissionFields = permissionFields;
        if (dto.CalcFields != null) entity.CalcFields = string.IsNullOrWhiteSpace(dto.CalcFields) ? null : dto.CalcFields;
        entity.Name = dto.Name;
        entity.DatasourceId = dto.DatasourceId;
        entity.SqlText = dto.SqlText;
        entity.ParamSchema = dto.ParamSchema;
        entity.SqlParams = string.IsNullOrWhiteSpace(dto.SqlParams) ? null : dto.SqlParams;
        entity.IsPublicOptions = dto.IsPublicOptions;
        entity.Remark = dto.Remark;
        entity.UpdatedAt = DateTime.UtcNow;

        // 更新字段：fields 为 null 表示不动字段表（只改 SQL/名称，字段交给 sync-fields 同步）；
        // 否则按字段名合并：请求里没出现的字段删除；同名字段就地更新（Id 保持不变），
        // 并保留请求里没带的设置（数值格式/说明/是否可筛选），避免编辑一次数据集就把这些列冲掉
        if (dto.Fields != null)
        {
            var byName = entity.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
            var kept = new HashSet<DatasetField>();
            var order = 0;
            foreach (var f in dto.Fields)
            {
                if (string.IsNullOrWhiteSpace(f.FieldName)) continue;
                if (!byName.TryGetValue(f.FieldName.Trim(), out var field))
                {
                    field = new DatasetField { DatasetId = entity.Id, FieldName = f.FieldName.Trim(), CreatedAt = DateTime.UtcNow };
                    _db.DatasetFields.Add(field);
                }

                field.FieldAlias = f.FieldAlias;
                field.DataType = f.DataType ?? string.Empty;
                field.Role = string.IsNullOrEmpty(f.Role) ? "dim" : f.Role;
                field.AggType = string.IsNullOrEmpty(f.AggType) ? "none" : f.AggType;
                field.SortOrder = order++;
                field.UpdatedAt = DateTime.UtcNow;
                if (f.ValueFormat != null) field.ValueFormat = f.ValueFormat;
                if (f.Description != null) field.Description = f.Description;
                if (f.IsFilterable.HasValue) field.IsFilterable = f.IsFilterable.Value;
                kept.Add(field);
            }

            var removedFields = entity.Fields.Except(kept).ToList();
            if (removedFields.Count > 0) _db.DatasetFields.RemoveRange(removedFields);
        }

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 修改单个字段的设置（角色/聚合/别名/格式/说明），不影响数据集的其他字段。
    /// 设计器里行内切换字段角色用；角色只接受 dim / measure / date。
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPut("{id}/fields/{fieldId}")]
    public async Task<ActionResult<ApiResponse<DatasetFieldDto>>> UpdateField(long id, long fieldId, [FromBody] DatasetFieldPatchDto dto)
    {
        var field = await _db.DatasetFields.FirstOrDefaultAsync(f => f.Id == fieldId && f.DatasetId == id);
        if (field == null)
            return Ok(ApiResponse<DatasetFieldDto>.Fail("字段不存在", 404));

        if (!string.IsNullOrEmpty(dto.Role))
        {
            var role = dto.Role.Trim().ToLowerInvariant();
            if (role is not ("dim" or "measure" or "date"))
                return Ok(ApiResponse<DatasetFieldDto>.Fail("字段角色只能是 dim / measure / date"));
            field.Role = role;
        }

        if (!string.IsNullOrEmpty(dto.AggType))
        {
            var agg = dto.AggType.Trim().ToLowerInvariant();
            if (!SqlIdentifier.TryNormalizeAggregate(agg, out _) && agg != "none" && agg != "count_distinct")
                return Ok(ApiResponse<DatasetFieldDto>.Fail("聚合方式不合法"));
            field.AggType = agg;
        }
        else if (!string.IsNullOrEmpty(dto.Role) && field.Role != "measure")
        {
            // 整列改成维度/日期：默认聚合没有意义，除非请求里明确给了
            field.AggType = "none";
        }

        if (dto.FieldAlias != null)
            field.FieldAlias = string.IsNullOrWhiteSpace(dto.FieldAlias) ? field.FieldName : dto.FieldAlias.Trim();
        if (dto.ValueFormat != null) field.ValueFormat = dto.ValueFormat;
        if (dto.Description != null) field.Description = dto.Description;
        if (dto.IsFilterable.HasValue) field.IsFilterable = dto.IsFilterable.Value;
        field.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<DatasetFieldDto>.Success(ToFieldDto(field)));
    }

    /// <summary>
    /// 删除数据集
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpDelete("{id}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(long id)
    {
        var entity = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (entity == null)
            return Ok(ApiResponse<bool>.Fail("数据集不存在", 404));

        // 检查是否有关联图表
        var hasCharts = await _db.Charts.AnyAsync(c => c.DatasetId == id);
        if (hasCharts)
            return Ok(ApiResponse<bool>.Fail("该数据集下存在图表，无法删除"));

        _db.DatasetFields.RemoveRange(entity.Fields);
        _db.Datasets.Remove(entity);
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true));
    }

    /// <summary>
    /// 按数据集 SQL 的真实输出列同步字段：新增缺失列、删除已不存在的列；
    /// 相同字段名的人工设置（别名/角色/聚合/格式/说明）全部保留，仅修正排序与底层类型。
    /// 新增列走语义推断：底层列类型 + 字段名 + 值采样 判定角色与默认聚合；
    /// 输出列能对应到底层表列时自动取列注释作为中文名与说明。
    /// reinfer=true（用户主动"重新识别"）：已有字段的角色与默认聚合也按当前规则重置，中文名/格式/说明仍保留。
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPost("{id}/sync-fields")]
    public async Task<ActionResult<ApiResponse<List<DatasetFieldDto>>>> SyncFields(long id, [FromQuery] bool reinfer = false)
    {
        var dataset = await _db.Datasets.Include(d => d.Fields).FirstOrDefaultAsync(d => d.Id == id);
        if (dataset == null)
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail("数据集不存在", 404));

        var datasource = await _db.Datasources.FindAsync(dataset.DatasourceId);
        if (datasource == null)
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail("数据源不存在"));

        try
        {
            // 执行数据集 SQL 采样（50 行：列名/类型 + 值样本供编号列识别）。
            // 受数据范围限制的账号先按该数据集声明的机构/科室列过滤再采样：字段角色由值样本推断，不能用到范围外的行
            var sampleParameters = new List<BusinessSqlParam>();
            // SQL 参数（值域数据集）：同步字段也按默认值绑定，不然带 @占位 的 SQL 执行不了
            var syncBindings = DatasetSqlParamDef.Bind(dataset.SqlParams, null);
            if (syncBindings != null) sampleParameters.AddRange(syncBindings);
            var sampleSql = await ApplyRowScopeAsync(dataset.SqlText, dataset.PermissionFields, datasource, sampleParameters, HttpContext.RequestAborted);
            var result = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = sampleSql,
                Parameters = sampleParameters.Count > 0 ? sampleParameters : null,
                MaxRows = 50,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "DatasetSync",
                UserId = CurrentUser.Id(HttpContext)
            });

            // 底层列注释映射（输出列名 → 注释），用于中文名推断；取不到时降级为字段名
            var commentMap = await DatasetFieldInference.LoadCommentMapAsync(
                _schemaService, datasource.Id, dataset.SqlText, _logger);

            var existing = dataset.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
            var synced = new List<DatasetField>();
            var added = 0;
            var removed = 0;
            var reset = 0;

            for (int i = 0; i < result.Columns.Count; i++)
            {
                var colName = result.Columns[i];
                var colType = i < result.ColumnTypes.Count ? result.ColumnTypes[i] : "";

                // 语义推断：底层列类型 + 字段名 + 值采样；注释里的取值说明（"性别代码 sys_codeitems.collectcode=01_102"）
                // 不参与语义判断，也不进中文名
                commentMap.TryGetValue(colName, out var rawComment);
                var semantic = DatasetFieldInference.StripCommentNoise(rawComment);
                var samples = result.Rows.Select(r => r.TryGetValue(colName, out var v) ? v : null).ToList();
                var (role, agg) = DatasetFieldInference.InferRoleAndAgg(colType, colName, samples, semantic);

                if (existing.TryGetValue(colName, out var f))
                {
                    // 保留人工设置：别名/角色/聚合/格式/说明不动，仅同步底层类型与排序
                    if (reinfer)
                    {
                        f.Role = role;
                        f.AggType = agg;
                        reset++;
                    }
                    f.DataType = colType;
                    f.SortOrder = i;
                    f.UpdatedAt = DateTime.UtcNow;
                    synced.Add(f);
                }
                else
                {
                    // 新列：语义推断（角色/聚合）+ 中文别名（列注释）
                    synced.Add(new DatasetField
                    {
                        DatasetId = dataset.Id,
                        FieldName = colName,
                        FieldAlias = string.IsNullOrEmpty(semantic) ? colName : semantic.Trim(),
                        DataType = colType,
                        Role = role,
                        AggType = agg,
                        IsFilterable = true,
                        Description = string.IsNullOrEmpty(rawComment) ? null : rawComment.Trim(),
                        SortOrder = i,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    });
                    _db.DatasetFields.Add(synced[^1]);
                    added++;
                }
            }

            var liveNames = result.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removedFields = dataset.Fields.Where(f => !liveNames.Contains(f.FieldName)).ToList();
            if (removedFields.Count > 0)
            {
                _db.DatasetFields.RemoveRange(removedFields);
                removed = removedFields.Count;
            }

            foreach (var f in synced.Where(x => x.Id == 0)) _db.DatasetFields.Add(f);
            await _db.SaveChangesAsync();

            if (added > 0 || removed > 0 || reset > 0)
                _logger.LogInformation("数据集字段已同步: datasetId={DatasetId}, 新增={Added}, 移除={Removed}, 重置角色={Reset}, 总数={Total}",
                    dataset.Id, added, removed, reset, synced.Count);

            return Ok(ApiResponse<List<DatasetFieldDto>>.Success(synced
                .OrderBy(f => f.SortOrder)
                .Select(ToFieldDto).ToList(),
                $"字段同步完成：新增 {added}，移除 {removed}" + (reinfer ? $"，重置角色 {reset}" : "") + $"，共 {synced.Count} 个字段"));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<DatasetFieldDto>>.Fail($"字段同步失败: {ex.Message}"));
        }
    }

    /// <summary>
    /// 行级数据权限（数据集路径）：当前账号受数据范围限制时，把 SQL 包成只含其机构/科室范围内行的子查询；
    /// 不受限的账号原样返回。声明的机构/科室列落不到输出列上、或没有声明时抛 RowPermissionDeniedException（不会退回全量）。
    /// 预览与"同步字段"共用，保证采样和预览是同一套过滤口径。
    /// </summary>
    private async Task<string> ApplyRowScopeAsync(string sql, string? declaredFieldsJson, Domain.Entities.Datasource datasource,
        List<BusinessSqlParam> parameters, CancellationToken ct)
    {
        var userFilters = await _dataPermission.GetUserFiltersAsync(CurrentUser.Id(HttpContext), ct);
        if (userFilters.Count == 0) return sql;
        return RowPermissionResolver.WrapDatasetSql(sql, declaredFieldsJson, userFilters, datasource.Type, parameters);
    }

    /// <summary>
    /// 预览数据集
    /// </summary>
    [HasPermission(PermissionCodes.DatasetDesign)]
    [HttpPost("preview")]
    public async Task<ActionResult<ApiResponse<DatasetPreviewResult>>> Preview([FromBody] DatasetPreviewDto dto)
    {
        var validation = SqlSafetyValidator.Validate(dto.SqlText);
        if (!validation.IsSafe)
            return Ok(ApiResponse<DatasetPreviewResult>.Fail($"SQL语句仅允许SELECT查询（{validation.Reason}）"));

        var datasource = await _db.Datasources.FindAsync(dto.DatasourceId);
        if (datasource == null)
            return Ok(ApiResponse<DatasetPreviewResult>.Fail("数据源不存在"));

        try
        {
            // 行数上限钳制 1..10000
            var maxRows = Math.Clamp(dto.MaxRows <= 0 ? 100 : dto.MaxRows, 1, 10000);

            // ★ 行级数据权限：受数据范围限制的账号，预览也要按表单里声明的机构/科室列过滤行（之前预览是整表原样返回）
            var parameters = new List<BusinessSqlParam>();
            // SQL 参数（草稿）：按默认值绑定，不然带 @占位 的 SQL 执行不了
            var draftBindings = DatasetSqlParamDef.Bind(dto.SqlParams, null);
            if (draftBindings != null) parameters.AddRange(draftBindings);
            var declared = dto.PermissionFields == null
                ? null
                : PermissionFieldMap.ToJson(new PermissionFieldMap { Org = dto.PermissionFields.Org, Dept = dto.PermissionFields.Dept });
            var sqlText = await ApplyRowScopeAsync(dto.SqlText, declared, datasource, parameters, HttpContext.RequestAborted);

            var request = new BusinessQueryRequest
            {
                Sql = sqlText,
                Parameters = parameters.Count > 0 ? parameters : null,
                MaxRows = maxRows,
                RowLimitMode = BusinessRowLimitMode.Append,
                TimeoutSeconds = 30,
                DatasourceType = datasource.Type,
                ConnString = datasource.ConnString,
                DatasourceId = datasource.Id,
                Purpose = "DatasetPreview",
                UserId = CurrentUser.Id(HttpContext)
            };
            var result = await _sqlGateway.ExecuteAsync(request);

            var preview = new DatasetPreviewResult();
            for (int i = 0; i < result.Columns.Count; i++)
            {
                preview.Columns.Add(new ColumnInfo
                {
                    Name = result.Columns[i],
                    DataType = i < result.ColumnTypes.Count ? result.ColumnTypes[i] : ""
                });
            }
            preview.Rows = result.Rows;
            preview.TotalRows = result.Rows.Count;

            return Ok(ApiResponse<DatasetPreviewResult>.Success(preview));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<DatasetPreviewResult>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<DatasetPreviewResult>.Fail($"执行失败: {ex.Message}"));
        }
    }

    /// <summary>
    /// 数据集某输出列的去重取值（阶段5 参数统一：筛选器的"取值来源=数据集字段"用，面板/报表设计器拉选项）。
    /// 受数据范围限制的账号按数据集声明的机构/科室列过滤后再取值，不会看到范围外的取值。
    /// </summary>
    [HttpGet("{id}/values/{field}")]
    public async Task<ActionResult<ApiResponse<List<string>>>> GetFieldValues(long id, string field, [FromQuery] int max = 200)
    {
        field = (field ?? string.Empty).Trim();
        if (!SqlIdentifier.IsValidName(field))
            return Ok(ApiResponse<List<string>>.Fail("字段名不合法"));

        var dataset = await _db.Datasets.Include(d => d.Fields).Include(d => d.Datasource)
            .FirstOrDefaultAsync(d => d.Id == id);
        if (dataset?.Datasource == null)
            return Ok(ApiResponse<List<string>>.Fail("数据集或数据源不存在", 404));
        if (!dataset.Fields.Any(f => string.Equals(f.FieldName?.Trim(), field, StringComparison.OrdinalIgnoreCase)))
            return Ok(ApiResponse<List<string>>.Fail("字段不在数据集的输出列中，请先同步字段"));

        var maxRows = Math.Clamp(max <= 0 ? 200 : max, 1, 500);
        try
        {
            var parameters = new List<BusinessSqlParam>();
            // SQL 参数（值域数据集）：取值也按默认值绑定
            var valueBindings = DatasetSqlParamDef.Bind(dataset.SqlParams, null);
            if (valueBindings != null) parameters.AddRange(valueBindings);
            var innerSql = await ApplyRowScopeAsync(dataset.SqlText, dataset.PermissionFields, dataset.Datasource, parameters, HttpContext.RequestAborted);
            var sql = $"SELECT DISTINCT {field} AS param_value FROM ({innerSql.Trim().TrimEnd(';')}) AS t WHERE {field} IS NOT NULL";
            sql = BusinessSqlLimiter.Apply(sql, dataset.Datasource.Type, maxRows, BusinessRowLimitMode.Append);

            var result = await _sqlGateway.ExecuteAsync(new BusinessQueryRequest
            {
                Sql = sql,
                Parameters = parameters.Count > 0 ? parameters : null,
                MaxRows = maxRows,
                DatasourceType = dataset.Datasource.Type,
                ConnString = dataset.Datasource.ConnString,
                // 网关按这个编号检查「数据源存在且启用」，必须是数据源的编号（不是数据集的）
                DatasourceId = dataset.Datasource.Id,
                Purpose = "DatasetParamOptions",
                UserId = CurrentUser.Id(HttpContext)
            }, HttpContext.RequestAborted);

            var values = result.Rows
                .Select(r => r.Values.FirstOrDefault())
                .Where(v => v != null && !string.IsNullOrWhiteSpace(Convert.ToString(v)))
                .Select(v => Convert.ToString(v)!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(maxRows)
                .ToList();
            return Ok(ApiResponse<List<string>>.Success(values));
        }
        catch (BusinessSqlRejectException ex)
        {
            return Ok(ApiResponse<List<string>>.Fail(ex.Message));
        }
        catch (Exception ex)
        {
            return Ok(ApiResponse<List<string>>.Fail($"取值失败: {ex.Message}"));
        }
    }
}
