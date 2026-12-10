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

/**
 * 渲染器支持的样式项（与 ChartRenderer.vue 的 buildOption 一一对应）。
 * 设计器的「样式」面板只显示当前图表类型用得上的，免得饼图下面也摆着「X 轴标签旋转」「堆叠」这种改了没反应的开关。
 */
export interface ChartStyleCaps {
  /** 图例开关 */
  legend: boolean
  /** 数值标签开关 */
  label: boolean
  /** 堆叠开关 */
  stack: boolean
  /** X 轴标签旋转角度 */
  xAxisRotate: boolean
  /** Y 轴名称 */
  yAxisName: boolean
  /** 仪表盘量程上限 */
  gaugeMax: boolean
  /** 入场动画 */
  animation: boolean
}

/** 带 X、Y 轴的图表；条形图的类别在竖轴上，另算 */
const CARTESIAN_TYPES = ['bar', 'line', 'area', 'stacked_bar']

/** 某种图表类型能用上哪些样式；不认识的类型只有动效 */
export function styleCaps(chartType?: string | null): ChartStyleCaps {
  const t = chartType || ''
  const pie = t === 'pie' || t === 'donut'
  const cartesian = CARTESIAN_TYPES.includes(t)
  const axisLike = cartesian || t === 'hbar'
  return {
    legend: axisLike || pie || t === 'heatmap',
    label: axisLike || pie,
    stack: cartesian,
    xAxisRotate: cartesian || t === 'heatmap',
    yAxisName: cartesian,
    gaugeMax: t === 'gauge',
    animation: t !== 'table' && t !== 'kpi'
  }
}

/**
 * 度量显示名称（查询里的输出别名）合不合法：只能用中英文、数字、下划线，1–128 个字符，与后端 SqlIdentifier.IsValidName 一致。
 * 不合法的名称查询时不会被采用（改用字段名），图上的系列名、小数位、单位也就跟着对不上。
 */
export function isValidSpecAlias(alias?: string | null): boolean {
  return !!alias && /^[A-Za-z0-9_\u4e00-\u9fa5]{1,128}$/.test(alias)
}
