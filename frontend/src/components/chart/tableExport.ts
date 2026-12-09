import { ElMessage } from 'element-plus'
import { saveDownload } from '@/api/request'
import { exportChart, exportChartPreview, type ChartExportParams, type TableExportFormat } from '@/api/chart'

/** 从导出失败里读出原因：后端按二进制返回文件，失败时给的是包在二进制里的 JSON */
export function exportError(e: any, fallback: string): string {
  const data = e?.response?.data
  const message = typeof data?.message === 'string' ? data.message : (typeof data === 'string' ? data : '')
  return message || (e?.response ? `导出失败（HTTP ${e.response.status}）` : fallback)
}

function fileName(title: string | undefined, format: TableExportFormat): string {
  return `${(title || '').replace(/[\\/:*?"<>|]/g, '').trim() || '表格'}.${format}`
}

/**
 * 导出已保存的表格图表。带上当前生效的参数与筛选，导出的数据与页面一致，并受同一个行级数据权限约束。
 * 失败（如必填参数没给值、行级权限无法生效）只提示原因，不抛出
 */
export async function downloadChartTable(
  id: number,
  format: TableExportFormat,
  title: string,
  query: Omit<ChartExportParams, 'format'> = {}
): Promise<void> {
  try {
    saveDownload(await exportChart(id, { format, ...query }), fileName(title, format))
  } catch (e) {
    ElMessage.error(exportError(e, '导出失败'))
  }
}

/** 导出设计器里尚未保存的表格草稿 */
export async function downloadChartDraft(
  format: TableExportFormat,
  draft: { datasetId: number; specJson: string; title?: string; params?: ChartExportParams['params'] }
): Promise<void> {
  try {
    // 标题原样交给后端：文件名、Excel 的 sheet 名和标题行都按它来；没填名字时后端用默认名"表格"
    saveDownload(await exportChartPreview({ format, ...draft }), fileName(draft.title, format))
  } catch (e) {
    ElMessage.error(exportError(e, '导出失败'))
  }
}
