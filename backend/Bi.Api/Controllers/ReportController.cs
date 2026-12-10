using Bi.Api.Auth;
using Bi.Api.Models;
using Bi.Application.Charts;
using Bi.Application.Permissions;
using Bi.Application.Reports;
using Bi.Application.Services;
using Bi.Application.Sql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bi.Api.Controllers;

/// <summary>
/// 报表管理控制器
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Authorize]
[HasPermission(PermissionCodes.ReportView)]
public class ReportController : ControllerBase
{
    private readonly IReportService _reportService;
    private readonly ReportExporter _exporter;

    public ReportController(IReportService reportService, ReportExporter exporter)
    {
        _reportService = reportService;
        _exporter = exporter;
    }

    /// <summary>
    /// 获取报表列表
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetList()
    {
        var list = await _reportService.GetListAsync();
        return Ok(new { code = 0, message = "success", data = list });
    }

    /// <summary>
    /// 获取报表详情
    /// </summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> GetById(long id)
    {
        var report = await _reportService.GetByIdAsync(id);
        if (report == null)
            return NotFound(new { code = 404, message = "报表不存在" });
        return Ok(new { code = 0, message = "success", data = report });
    }

    /// <summary>
    /// 创建报表
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ReportCreateDto dto)
    {
        var report = await _reportService.CreateAsync(dto, CurrentUser.Id(HttpContext) ?? 0);
        return Ok(new { code = 0, message = "创建成功", data = new { id = report.Id } });
    }

    /// <summary>
    /// 更新报表
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] ReportUpdateDto dto)
    {
        var success = await _reportService.UpdateAsync(id, dto);
        if (!success)
            return NotFound(new { code = 404, message = "报表不存在" });
        return Ok(new { code = 0, message = "更新成功" });
    }

    /// <summary>
    /// 删除报表
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        var success = await _reportService.DeleteAsync(id);
        if (!success)
            return NotFound(new { code = 404, message = "报表不存在" });
        return Ok(new { code = 0, message = "删除成功" });
    }

    /// <summary>
    /// 保存页面
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPost("{reportId:long}/pages")]
    public async Task<IActionResult> SavePage(long reportId, [FromBody] ReportPageDto dto)
    {
        try
        {
            var page = await _reportService.SavePageAsync(reportId, dto);
            return Ok(new { code = 0, message = "保存成功", data = new { id = page.Id } });
        }
        catch (ReportValidationException ex)
        {
            return BadRequest(new { code = -1, message = ex.Message });
        }
    }

    /// <summary>
    /// 删除页面
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpDelete("pages/{pageId:long}")]
    public async Task<IActionResult> DeletePage(long pageId)
    {
        var success = await _reportService.DeletePageAsync(pageId);
        if (!success)
            return NotFound(new { code = 404, message = "页面不存在" });
        return Ok(new { code = 0, message = "删除成功" });
    }

    /// <summary>
    /// 保存元素
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPost("pages/{pageId:long}/items")]
    public async Task<IActionResult> SaveItem(long pageId, [FromBody] ReportItemDto dto)
    {
        try
        {
            var item = await _reportService.SaveItemAsync(pageId, dto);
            return Ok(new { code = 0, message = "保存成功", data = new { id = item.Id } });
        }
        catch (ReportValidationException ex)
        {
            return BadRequest(new { code = -1, message = ex.Message });
        }
    }

    /// <summary>
    /// 删除元素
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpDelete("items/{itemId:long}")]
    public async Task<IActionResult> DeleteItem(long itemId)
    {
        var success = await _reportService.DeleteItemAsync(itemId);
        if (!success)
            return NotFound(new { code = 404, message = "元素不存在" });
        return Ok(new { code = 0, message = "删除成功" });
    }

    /// <summary>
    /// 复制报表：名称、类型、封面、报表设置、备注和全部页面与元素；元素继续引用原来的图表和面板。
    /// 新报表不是「已发布」状态。列表里的「复制」按钮走这里。
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPost("{id:long}/copy")]
    public async Task<IActionResult> Copy(long id, [FromBody] ReportCopyDto? dto)
    {
        try
        {
            var report = await _reportService.CopyAsync(id, dto?.Name, CurrentUser.Id(HttpContext) ?? 0);
            if (report == null)
                return NotFound(new { code = 404, message = "报表不存在" });
            return Ok(new { code = 0, message = "复制成功", data = new { id = report.Id, name = report.Name, pageCount = report.Pages.Count } });
        }
        catch (ReportValidationException ex)
        {
            return BadRequest(new { code = -1, message = ex.Message });
        }
    }

    /// <summary>
    /// 获取报表渲染数据（不含查询结果；图表数据由前端按当前筛选逐个查询，门户经发布令牌走 PortalController）
    /// </summary>
    [HttpGet("{id:long}/render")]
    public async Task<IActionResult> GetRenderData(long id)
    {
        var data = await _reportService.GetRenderDataAsync(id);
        if (data == null)
            return NotFound(new { code = 404, message = "报表不存在" });
        return Ok(new { code = 0, message = "success", data });
    }

    /// <summary>
    /// 一次性保存整份报表（报表设置、页面、元素）。设计器的保存按钮走这里。
    /// </summary>
    [HasPermission(PermissionCodes.ReportDesign)]
    [HttpPut("{id:long}/document")]
    public async Task<IActionResult> SaveDocument(long id, [FromBody] ReportDocumentDto dto)
    {
        try
        {
            var report = await _reportService.SaveDocumentAsync(id, dto);
            return Ok(new { code = 0, message = "保存成功", data = report });
        }
        catch (ReportValidationException ex)
        {
            return BadRequest(new { code = -1, message = ex.Message });
        }
    }

    /// <summary>
    /// 导出整份报表里的表格（表格类型的图表元素，以及面板引用里的表格图表）。
    /// xlsx：一张表一个 Sheet；csv：只有一张表时直接给 .csv，多张表打成 .zip。
    /// 每张表都带上传入的筛选参数，与页面上的查询同一套参数解析、SQL 网关和行级数据权限。
    /// </summary>
    [HttpPost("{id:long}/export")]
    public async Task<IActionResult> Export(long id, [FromBody] ReportExportDto? dto)
    {
        var queries = (dto?.Queries ?? []).Select(q => new ReportTableQuery
        {
            ChartId = q.ChartId,
            Parameters = q.Params?.Select(x => x.ToInput()).ToList(),
            Filters = q.Filters?.Select(f => new ChartFilterSpec { Field = f.Field, Operator = f.Operator, Value = f.Value }).ToList()
        }).ToList();
        try
        {
            var file = await _exporter.ExportAsync(id, dto?.Format, dto?.FilterNote, queries,
                CurrentUser.Id(HttpContext) ?? 0, HttpContext.RequestAborted);
            return File(file.Bytes, file.ContentType, file.FileName);
        }
        catch (ReportExportException ex)
        {
            // 导出失败时也返回 HTTP 状态码 + JSON（前端按二进制接收，要能读出原因）
            return StatusCode(ex.Status, new { code = -1, message = ex.Message });
        }
    }
}

/// <summary>复制报表请求</summary>
public class ReportCopyDto
{
    /// <summary>新报表的名称；不填时用「原名 副本」，重名自动加序号</summary>
    public string? Name { get; set; }
}

/// <summary>报表导出请求</summary>
public class ReportExportDto
{
    /// <summary>xlsx 或 csv；不传按 xlsx</summary>
    public string? Format { get; set; }

    /// <summary>写进每张表上方的筛选条件说明（页面上当前生效的筛选）</summary>
    public string? FilterNote { get; set; }

    /// <summary>报表里每张表对应的查询参数：按图表 ID 对应，与该图表的查询请求是同一套</summary>
    public List<ReportTableQueryDto>? Queries { get; set; }
}

public class ReportTableQueryDto
{
    public long ChartId { get; set; }
    public List<ChartParamDto>? Params { get; set; }
    public List<FilterCondition>? Filters { get; set; }
}

