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
  /** 数据集的"角色 → 字段"映射（阶段6 点击联动把维度字段翻译成语义角色，跨数据集联动） */
  paramMap?: Record<string, string> | null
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
