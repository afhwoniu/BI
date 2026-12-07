import request from './request'
import type { DatasetField } from './dataset'

export interface Chart {
  id: number
  name: string
  datasetId: number
  datasetName?: string
  chartType: string
  remark?: string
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
  createdAt: string
  fields: DatasetField[]
}

export interface ChartCreate {
  name: string
  datasetId: number
  chartType: string
  configJson: string
  remark?: string
}

export interface ChartUpdate extends ChartCreate {}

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

// 图表被引用位置
export function getChartUsages(id: number) {
  return request.get<ChartUsage[]>(`/chart/${id}/usages`)
}
