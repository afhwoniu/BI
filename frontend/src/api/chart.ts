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

export interface ChartQueryDto {
  filters?: FilterCondition[]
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
}

export interface ChartPreviewDto {
  datasetId: number
  specJson: string
  filters?: FilterCondition[]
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
