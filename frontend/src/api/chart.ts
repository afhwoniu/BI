import request from './request'
import type { DatasetField } from './dataset'

export interface Chart {
  id: number
  name: string
  datasetId: number
  datasetName?: string
  chartType: string
  remark?: string
  /** 所属分类（空 = 未分类） */
  category?: string | null
  createdAt: string
  updatedAt: string
}

export interface ChartDetail {
  id: number
  name: string
  datasetId: number
  datasetName?: string
  chartType: string
  configJson: string
  remark?: string
  category?: string | null
  createdAt: string
  fields: DatasetField[]
}

export interface ChartCreate {
  name: string
  datasetId: number
  chartType: string
  configJson: string
  remark?: string
  /** 所属分类（空 = 未分类）。更新接口不带分类，改分类走 assignChartCategory */
  category?: string | null
}

/** 更新图表：不含分类，避免老页面保存时把分类清空 */
export type ChartUpdate = Omit<ChartCreate, 'category'>

export interface FilterCondition {
  field: string
  operator: string
  value: any
}

/**
 * 参数（阶段5 参数统一）：面板/报表/图表页/门户/大屏统一用 params 传条件，服务端解析成字段筛选。
 * 机构、科室的 value 传组织节点ID（服务端展开下级并核对数据范围）；时间传 "开始,结束" 或 [开始,结束]。
 */
export interface ChartParam {
  key: string
  /** 语义角色：time/org/dept/doctor/patient/custom */
  role: string
  /** 手动绑定的物理字段（绑定矩阵）；不传按数据集的参数字段映射自动匹配 */
  field?: string
  value?: any
  required?: boolean
  /** 默认值来源：fixed/currentUserOrg/currentUserDept/currentMonth；"当前用户"只按登录令牌解析 */
  defaultSource?: string
  defaultValue?: string
  label?: string
}

export interface ChartQueryDto {
  filters?: FilterCondition[]
  params?: ChartParam[]
  /** 查询定义覆盖（阶段6 下钻：把行维度换成下钻路径的下一级）；字段白名单与行级权限照常生效 */
  specJson?: string
  skipCache?: boolean
}

export interface SeriesData {
  name: string
  data: any[]
}

export interface KpiCompare {
  current?: number | null
  previous?: number | null
  yoy?: number | null
  momRate?: number | null
  yoyRate?: number | null
}

export interface ChartQueryResult {
  categories: string[]
  series: SeriesData[]
  rawData: Record<string, any>[]
  yoySeries?: SeriesData[]  // 同比数据
  momSeries?: SeriesData[]  // 环比数据
  kpi?: KpiCompare | null
  truncated?: boolean
  specJson?: string         // 图表定义 v2（渲染器读取样式/格式）
  skipped?: string[] | null // 构建时被跳过的配置项
  /** 必填参数没有取到值：服务端没有执行查询，前端显示"请选择" */
  pendingParams?: string[] | null
  /** 被忽略的参数说明（数据集接不住某个筛选）：卡片上标"未按 X 筛选" */
  ignoredParams?: string[] | null
  /** 数据集的"角色 → 字段"映射（阶段6 点击联动把维度字段翻译成语义角色，跨数据集联动） */
  paramMap?: Record<string, string> | null
  /** 表格模型（图表类型为 table 时返回）：列、行、小计合计、合并信息；没有度量时为空 */
  table?: ChartTableResult | null
}

/** 度量的数值格式 */
export interface ChartSpecFormat {
  /** number=数值, percent=百分比 */
  type?: string | null
  /** 小数位（0-4）；空 = 自动（最多 2 位） */
  decimals?: number | null
  /** 单位后缀（如 "万元"） */
  unit?: string | null
}

/** 表格的一列 */
export interface ChartTableColumn {
  /** 行维度 dim:序号；度量 = 输出别名；交叉表 = 别名␁列取值；序号列 rownum */
  key: string
  label: string
  /** 上级表头分组名（空 = 没有上级，单层表头） */
  group?: string | null
  /** dim 行维度 / measure 度量 / other 交叉表并入的"其他" / rowtotal 交叉表的行合计 / rownum 序号 */
  kind: string
  /** 度量在图表定义里的别名（列设置、条件格式按它对应） */
  measureKey?: string | null
  format?: ChartSpecFormat | null
  /** 能由下级相加得到小计/合计（求和、计数） */
  additive?: boolean
  hidden?: boolean
  /** left / right / center；空：度量右对齐、其余左对齐 */
  align?: string | null
  /** 列宽（像素） */
  width?: number | null
}

export interface ChartTableCell {
  /** 所在列在 columns 里的序号；被上方纵向合并覆盖的位置不占位 */
  col: number
  key: string
  value: any
  rowSpan: number
  colSpan: number
  /** 静态文字（"小计"/"合计"），不是数据 */
  isLabel: boolean
}

export interface ChartTableRow {
  /** data 数据 / subtotal 小计 / total 合计 */
  kind: string
  /** 小计的分组深度 */
  level: number
  cells: ChartTableCell[]
  /** 第一个行维度的取值（点击联动用）；小计、合计行没有 */
  category?: string | null
}

/** 表格模型：后端按图表定义建好，页面渲染与 Excel/CSV 导出共用同一份 */
export interface ChartTableResult {
  /** matrix 基本表-矩阵 / split 基本表-分体 / group 分组表格 / pivot 交叉表格（条件不满足时已回落成 matrix） */
  mode: string
  columns: ChartTableColumn[]
  rows: ChartTableRow[]
  /** 需要告知用户的说明（如列维度取值过多已并入"其他"） */
  notice?: string | null
  /** 数据行数（不含小计、合计） */
  dataRowCount: number
  zebra?: boolean
}

/** 表格的列设置（按度量别名；交叉表里作用于该度量的各个列） */
export interface TableSpecColumn {
  key: string
  /** 上级表头分组名：相邻的、分组名相同的列合并成一个上级表头 */
  group?: string | null
  hidden?: boolean
  /** 列宽（像素），空 = 自动 */
  width?: number | null
  align?: string | null
}

/** 表格的条件格式 */
export interface TableSpecRule {
  /** 度量别名 */
  key: string
  /** dataBar 数据条 / colorScale 色阶 / highlight 阈值高亮 */
  type?: string
  /** 数据条、色阶的主色；高亮时的文字颜色 */
  color?: string | null
  /** 高亮的比较方式：> >= < <= = != between */
  operator?: string | null
  /** 高亮的阈值（between 时是下限） */
  value?: number | null
  /** 高亮 between 的上限 */
  value2?: number | null
  /** 色阶的浅端颜色；高亮时的背景色 */
  bgColor?: string | null
}

/** 图表定义里的表格配置（图表类型为 table 时生效） */
export interface ChartSpecTable {
  mode?: string
  showTotal?: boolean
  showSubtotal?: boolean
  zebra?: boolean
  maxColumns?: number
  showRowTotal?: boolean
  showRowNumber?: boolean
  columns?: TableSpecColumn[]
  rules?: TableSpecRule[]
}

/**
 * 下面是图表定义（ChartSpec v2）的类型，与后端 `ChartSpecV2.cs` 一一对应，存库就是这份定义的 JSON。
 * 权威定义在后端；这里改了字段，后端也要跟着改（后端按类型反序列化，不认识的键会被丢掉）。
 */

/** 行维度、系列维度、下钻路径里的一个字段 */
export interface ChartSpecDimension {
  field: string
  /** 显示名称；空 = 用字段的中文名 */
  alias?: string | null
  /** 日期粒度 year / quarter / month / week / day；不是日期字段时为空 */
  granularity?: string | null
}

export interface ChartSpecMeasure {
  field: string
  alias?: string | null
  /** 聚合方式：sum / count / count_distinct / avg / max / min；formula = 公式度量 */
  agg?: string
  /** agg = formula 时的公式，如 [[总费用]] / NULLIF([[就诊人次]], 0)；[[ ]] 里是其它度量的别名 */
  formula?: string | null
  format?: ChartSpecFormat | null
}

export interface ChartSpecFilter {
  field: string
  operator?: string
  value?: unknown
  enabled?: boolean
}

export interface ChartSpecSort {
  /** 空 = 按度量；dimension = 按行维度名称；否则是度量的别名 */
  field?: string
  dir?: string
}

export interface ChartSpecTopN {
  enabled?: boolean
  count?: number
  showOther?: boolean
}

export interface ChartSpecCompare {
  yoyEnabled?: boolean
  momEnabled?: boolean
  dateField?: string | null
  granularity?: string
}

/** 点击图表元素后的行为；action = link / drill / detail / navigate */
export interface ChartSpecClick {
  action?: string | null
  /** action = drill：下钻路径 */
  drillPath?: ChartSpecDimension[]
  /** action = detail：查看明细 */
  detail?: { datasetId: number; mappings: Record<string, string> } | null
  /** action = navigate：跳转到面板 / 图表 */
  navigate?: { type?: string; target?: string; paramMap?: Record<string, string> } | null
}

/** 样式。后端只认前七项；动效两项由渲染器读，存库时原样保留 */
export interface ChartSpecStyle {
  showLegend?: boolean
  showLabel?: boolean
  /** 柱 / 条 / 线堆叠 */
  stack?: boolean
  /** 自定义色板；空 = 默认色板 */
  colors?: string[]
  /** X 轴标签旋转角度（0 / 30 / 45 / 90） */
  xAxisRotate?: number
  yAxisName?: string | null
  /** 仪表盘量程上限；空或 <= 0 用 100 */
  gaugeMax?: number | null
  /** 入场动画 */
  animation?: boolean
  animationDuration?: number
}

/** 图表定义 v2 */
export interface ChartSpecV2 {
  version: number
  title?: string | null
  dimensions: ChartSpecDimension[]
  seriesDimension: ChartSpecDimension | null
  measures: ChartSpecMeasure[]
  filters: ChartSpecFilter[]
  sort?: ChartSpecSort | null
  topN?: ChartSpecTopN | null
  compare?: ChartSpecCompare | null
  style?: ChartSpecStyle
  click?: ChartSpecClick | null
  table?: ChartSpecTable | null
}

export type TableExportFormat = 'xlsx' | 'csv'

/** 导出表格：带上当前生效的参数、筛选，导出的数据与页面看到的一致（受行级数据权限约束） */
export interface ChartExportParams {
  format: TableExportFormat
  params?: ChartParam[]
  filters?: FilterCondition[]
  /** 定义覆盖（下钻后导出当前看到的那张表） */
  specJson?: string
}

export interface ChartExportPreviewParams extends ChartExportParams {
  datasetId: number
  specJson: string
  /** 文件名（不含扩展名） */
  title?: string
}

/** 图表明细（阶段6 查看明细） */
export interface ChartDetailResult {
  columns: string[]
  columnTypes: string[]
  rows: Record<string, any>[]
  total: number
  page: number
  pageSize: number
  pendingParams?: string[] | null
}

export interface ChartPreviewDto {
  datasetId: number
  specJson: string
  filters?: FilterCondition[]
  params?: ChartParam[]
  /** 图表类型（设计器里正在用的类型）：表格类型才按多个行维度查询 */
  chartType?: string
}

export interface ChartUsage {
  type: 'panel' | 'report' | 'alert'
  id: number
  name: string
}

// 获取图表列表
export function getChartList() {
  return request.get<Chart[]>('/chart')
}

// 获取图表详情
export function getChartDetail(id: number) {
  return request.get<ChartDetail>(`/chart/${id}`)
}

// 创建图表
export function createChart(data: ChartCreate) {
  return request.post<number>('/chart', data)
}

// 更新图表
export function updateChart(id: number, data: ChartUpdate) {
  return request.put<boolean>(`/chart/${id}`, data)
}

// 删除图表
export function deleteChart(id: number) {
  return request.delete<boolean>(`/chart/${id}`)
}

// 图表查询（已保存的图表）
export function queryChart(id: number, dto?: ChartQueryDto) {
  return request.post<ChartQueryResult>(`/chart/${id}/query`, dto || {})
}

// 草稿预览（不落库，新设计器自动预览）
export function previewChart(dto: ChartPreviewDto) {
  return request.post<ChartQueryResult>('/chart/preview', dto)
}

// 查看明细（阶段6：图表声明明细数据集后，按当前全部参数与筛选返回分页明细）
export function getChartDetailRows(id: number, dto: { params?: ChartParam[]; filters?: FilterCondition[]; page?: number; pageSize?: number }) {
  return request.post<ChartDetailResult>(`/chart/${id}/detail`, dto)
}

// 图表被引用位置
export function getChartUsages(id: number) {
  return request.get<ChartUsage[]>(`/chart/${id}/usages`)
}

// 批量归类：分类名留空 = 移出分类。只改分类，不动图表定义。
// 错误由调用方提示（旧版本后端没有这个接口，返回 404，要提示"重启后端"而不是笼统的请求失败）
export function assignChartCategory(ids: number[], category?: string | null) {
  return request.put<boolean>('/chart/category/assign', { ids, category: category ?? null }, { skipErrorToast: true })
}

// 分类改名：该分类下的图表全部改到新名称
export function renameChartCategory(from: string, to: string) {
  return request.put<boolean>('/chart/category/rename', { from, to }, { skipErrorToast: true })
}

// 导出已保存的表格（Excel / CSV）：文件在响应的 data 里，用 components/chart/tableExport.ts 下载
export function exportChart(id: number, data: ChartExportParams) {
  return request.download(`/chart/${id}/export`, data)
}

// 导出设计器里还没保存的表格草稿（所见即所得）
export function exportChartPreview(data: ChartExportPreviewParams) {
  return request.download('/chart/export-preview', data)
}
