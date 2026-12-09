import { ElMessage } from 'element-plus'
import { saveDownload } from '@/api/request'
import { exportReport, type ReportExportParams, type ReportRenderData } from '@/api/report'
import { exportError } from '@/components/chart/tableExport'
import { countTables } from '@/views/report/reportConfig'

/**
 * 导出整份报表里的表格：xlsx 是多 Sheet 的工作簿；csv 只有一张表时给 .csv，多张表打成一个 .zip。
 * 失败（必填参数没给、行级权限无法生效、报表里没有表格）只提示原因，不抛出
 */
export async function downloadReport(report: ReportRenderData, params: ReportExportParams): Promise<void> {
  const ext = params.format === 'csv' ? (countTables(report) > 1 ? 'zip' : 'csv') : params.format
  try {
    saveDownload(await exportReport(report.id, params), `${report.name}.${ext}`)
  } catch (e) {
    ElMessage.error(exportError(e, '导出失败'))
  }
}
