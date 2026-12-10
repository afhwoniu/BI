import request from './request'
export {
  defaultPanelDevices,
  parsePanelConfig,
  parseItemBindings,
  type PanelThemeMode,
  type PcDeviceConfig,
  type ScreenDeviceConfig,
  type MobileDeviceConfig,
  type PanelDevicesConfig,
  type FilterRole
} from '@/components/panel/panelConfig'

export interface Panel {
  id: number
  name: string
  panelType: string
  configJson?: string
  remark?: string
  itemCount: number
  createdAt: string
  updatedAt: string
}

export interface PanelItem {
  id: number
  chartId?: number
  chartName?: string
  chartType?: string
  layoutJson: string
  /** 大屏端布局JSON（空表示按电脑布局派生） */
  screenLayoutJson?: string | null
  /** 移动端布局JSON（空表示按电脑布局派生） */
  mobileLayoutJson?: string | null
  /** 子项配置JSON：{"bindings":{"筛选角色ID":"物理字段名"}} */
  configJson?: string
  sortOrder: number
}

export interface PanelDetail {
  id: number
  name: string
  panelType: string
  configJson: string
  remark?: string
  items: PanelItem[]
}

export interface PanelCreate {
  name: string
  panelType?: string
  configJson?: string
  remark?: string
}

export interface PanelItemUpdate {
  chartId?: number
  layoutJson: string
  /** 大屏端布局JSON（null 表示按电脑布局自动派生） */
  screenLayoutJson?: string | null
  /** 移动端布局JSON（null 表示按电脑布局自动派生） */
  mobileLayoutJson?: string | null
  /** 子项配置JSON：筛选角色绑定 */
  configJson?: string
  sortOrder: number
}

export interface PanelUpdate {
  name: string
  panelType?: string
  configJson?: string
  remark?: string
  items?: PanelItemUpdate[]
}

// 获取面板列表
export function getPanelList(panelType?: string) {
  const params = panelType ? { panelType } : {}
  return request.get<Panel[]>('/panel', { params })
}

// 获取面板详情
export function getPanelDetail(id: number) {
  return request.get<PanelDetail>(`/panel/${id}`)
}

// 创建面板
export function createPanel(data: PanelCreate) {
  return request.post<number>('/panel', data)
}

// 更新面板
export function updatePanel(id: number, data: PanelUpdate) {
  return request.put<boolean>(`/panel/${id}`, data)
}

// 删除面板
export function deletePanel(id: number) {
  return request.delete<boolean>(`/panel/${id}`)
}

/** 复制面板的返回 */
export interface PanelCopyResult {
  id: number
  name: string
  /** 带过来的卡片数 */
  itemCount: number
  /** 没带过来的卡片数：原图已经被删除的卡片不复制 */
  skippedItems: number
}

/** 复制面板：名称、配置和全部卡片（三端布局、筛选绑定）都带过去；不传名称时用「原名 副本」 */
export function copyPanel(id: number, name?: string) {
  return request.post<PanelCopyResult>(`/panel/${id}/copy`, { name: name || null })
}
