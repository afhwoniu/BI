import request from './request'
import type { PanelItem } from './panel'
import type { ChartParam, FilterCondition, TableExportFormat } from './chart'

// 报表列表项
export interface ReportListItem {
  id: number
  name: string
  reportType: string
  coverImage?: string
  isPublished: boolean
  pageCount: number
  createdAt: string
  updatedAt?: string
}

// 报表详情
export interface ReportDetail {
  id: number
  name: string
  reportType: string
  coverImage?: string
  configJson: string
  remark?: string
  isPublished: boolean
  publishedAt?: string
  createdAt: string
  updatedAt?: string
  pages: ReportPage[]
}

// 报表页面
export interface ReportPage {
  id: number
  title: string
  sortOrder: number
  configJson: string
  items: ReportItem[]
}

// 报表元素
export interface ReportItem {
  id: number
  itemType: 'chart' | 'panel' | 'text' | 'image' | 'shape'
  chartId?: number
  chartName?: string
  /** 图表元素：图表当前的类型（服务端按图表自己的类型带出来；表格、柱图……决定这个元素怎么画） */
  chartType?: string
  panelId?: number
  panelName?: string
  textContent?: string
  imageUrl?: string
  layoutJson: string
  styleJson: string

  /** 元素配置JSON：筛选角色绑定 {"bindings":{"角色ID":"物理字段名"}}（阶段5 参数统一）；图片元素的内嵌图片 {"src":"data:image/..."} */
  configJson?: string
  sortOrder: number
}

// 创建报表请求
export interface ReportCreate {
  name: string
  reportType?: string
  coverImage?: string
  configJson?: string
  remark?: string
}

// 更新报表请求
export interface ReportUpdate extends ReportCreate {}

// 保存页面请求
export interface ReportPageSave {
  id?: number
  title: string
  sortOrder: number
  configJson?: string
}

// 保存元素请求
export interface ReportItemSave {
  id?: number
  itemType: string
  chartId?: number
  panelId?: number
  textContent?: string
  imageUrl?: string
  layoutJson: string
  styleJson?: string

  /** 元素配置JSON：筛选角色绑定（阶段5 参数统一） */
  configJson?: string
  sortOrder: number
}

// 获取报表列表
export function getReportList() {
  return request.get<ReportListItem[]>('/reports')
}

// 获取报表详情
export function getReportDetail(id: number) {
  return request.get<ReportDetail>(`/reports/${id}`)
}

// 创建报表
export function createReport(data: ReportCreate) {
  return request.post<{ id: number }>('/reports', data)
}

// 更新报表
export function updateReport(id: number, data: ReportUpdate) {
  return request.put<void>(`/reports/${id}`, data)
}

// 删除报表
export function deleteReport(id: number) {
  return request.delete<void>(`/reports/${id}`)
}

/** 复制报表的返回 */
export interface ReportCopyResult {
  id: number
  name: string
  pageCount: number
}

/** 复制报表：名称、设置、全部页面和元素都带过去，新报表不是「已发布」状态；不传名称时用「原名 副本」 */
export function copyReport(id: number, name?: string) {
  return request.post<ReportCopyResult>(`/reports/${id}/copy`, { name: name || null })
}

// 保存页面
export function saveReportPage(reportId: number, data: ReportPageSave) {
  return request.post<{ id: number }>(`/reports/${reportId}/pages`, data)
}

// 删除页面
export function deleteReportPage(pageId: number) {
  return request.delete<void>(`/reports/pages/${pageId}`)
}

// 保存元素
export function saveReportItem(pageId: number, data: ReportItemSave) {
  return request.post<{ id: number }>(`/reports/pages/${pageId}/items`, data)
}

// 删除元素
export function deleteReportItem(itemId: number) {
  return request.delete<void>(`/reports/items/${itemId}`)
}


// ---------- 阶段5 参数统一 ----------
// 报表级筛选角色的解析（parseReportConfig / parseReportItemBindings）在 views/report/reportConfig.ts：
// 那里是不依赖请求层的纯函数，设计器、查看页和单元测试共用

// ---------- 多端方案阶段6：整份保存、渲染数据、整表导出 ----------

/** 元素的位置与尺寸（新报表是毫米：{"unit":"mm","x","y","width","height"}；旧报表是像素，渲染时换算） */
export interface ReportItemRender {
  id: number
  itemType: string
  chartId?: number | null
  panelId?: number | null
  layoutJson: string
  styleJson: string
  /** {"bindings":{"角色ID":"物理字段名"}} */
  configJson?: string | null
  /** 图表元素的类型与定义（服务端取好，渲染端不用再逐个取图表详情） */
  chartType?: string | null
  chartConfig?: string | null
  /** 文本内容：服务端已按白名单清洗，渲染前前端再洗一次 */
  textContent?: string | null
  imageUrl?: string | null
  sortOrder: number
  /** 面板引用的面板定义（含子项）；没有就是 null */
  panel?: ReportPanelRender | null
}

/** 面板引用里的子项：字段与面板详情接口一致 */
export type ReportPanelItemRender = PanelItem

export interface ReportPanelRender {
  id: number
  name: string
  panelType: string
  configJson: string
  items: ReportPanelItemRender[]
}

export interface ReportPageRender {
  id: number
  title: string
  sortOrder: number
  configJson: string
  items: ReportItemRender[]
}

export interface ReportRenderData {
  id: number
  name: string
  reportType: string
  coverImage?: string | null
  /** 报表级配置：筛选角色、纸张与页边距、抬头页脚 */
  configJson: string
  pages: ReportPageRender[]
}

/** 整份报表（设计器保存用）。页面、元素带 id 的是更新已有的，不带的是新建；这次没出现的页面和元素删除 */
export interface ReportDocumentSave {
  name: string
  reportType: string
  coverImage?: string
  configJson: string
  remark?: string
  pages: ReportPageDocumentSave[]
}

export interface ReportPageDocumentSave {
  id?: number
  title: string
  configJson: string
  items: ReportItemDocumentSave[]
}

export interface ReportItemDocumentSave {
  id?: number
  itemType: string
  chartId?: number
  panelId?: number
  textContent?: string
  imageUrl?: string
  /** 毫米：{"unit":"mm","x","y","width","height"} */
  layoutJson: string
  styleJson: string
  configJson?: string
  sortOrder: number
}

export function getReportRenderData(id: number) {
  return request.get<ReportRenderData>(`/reports/${id}/render`)
}

/** 一次性保存整份报表：报表设置、全部页面与元素 */
export function saveReportDocument(id: number, data: ReportDocumentSave) {
  // 内容不合法时后端给 400 和原因，由设计器自己提示
  return request.put<ReportDetail>(`/reports/${id}/document`, data, { skipErrorToast: true })
}

/** 报表里的一张表：页面当前生效的参数，与该图表的查询请求是同一套 */
export interface ReportTableQuery {
  chartId: number
  params?: ChartParam[]
  filters?: FilterCondition[]
}

export interface ReportExportParams {
  format: TableExportFormat
  /** 写进每张表上方的筛选条件说明 */
  filterNote?: string
  /** 按页面顺序，每个表格位置一条 */
  queries?: ReportTableQuery[]
}

/** 导出整份报表里的表格（xlsx：一张表一个 Sheet；csv：单表给 .csv，多表给 .zip）。失败时后端给状态码和原因 */
export function exportReport(id: number, data: ReportExportParams) {
  return request.download(`/reports/${id}/export`, data)
}
