/**
 * 图表类型（ChartSpec v2 / 统一渲染器）的中文名称与槽位说明。
 * 图表设计器、图表管理、面板编辑器的图表库共用这一份，不要各页面各写一份。
 */
export const CHART_TYPES: { value: string; label: string; slots: string }[] = [
  { value: 'bar', label: '柱状图', slots: '1维度 + 1..n度量' },
  { value: 'hbar', label: '条形图', slots: '1维度 + 1..n度量' },
  { value: 'line', label: '折线图', slots: '1日期维度 + 1..n度量' },
  { value: 'area', label: '面积图', slots: '1日期维度 + 1..n度量' },
  { value: 'stacked_bar', label: '堆叠柱', slots: '1维度 + 1系列维度 + 1度量' },
  { value: 'pie', label: '饼图', slots: '1维度 + 1度量' },
  { value: 'donut', label: '环形图', slots: '1维度 + 1度量' },
  { value: 'kpi', label: 'KPI卡', slots: '0..1度量（可同环比）' },
  { value: 'table', label: '表格', slots: '1..3维度 + 1..n度量' },
  { value: 'gauge', label: '仪表盘', slots: '1度量' },
  { value: 'funnel', label: '漏斗图', slots: '1维度 + 1度量' },
  { value: 'heatmap', label: '热力矩阵', slots: '1维度 + 1系列维度 + 1度量' }
]

const LABELS: Record<string, string> = Object.fromEntries(CHART_TYPES.map(t => [t.value, t.label]))

/** 类型代码 → 中文名；不认识的类型原样返回 */
export const chartTypeLabel = (type?: string | null): string => LABELS[type || ''] || type || ''
