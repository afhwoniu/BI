import request from './request'

export interface Panel {
  id: number
  name: string
  panelType: string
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

// ---------- 面板配置 v2 ----------

/** 筛选器角色：面板级逻辑筛选（时间/机构/科室/医生/自定义），子项绑定物理字段 */
export interface FilterRole {
  id: string
  label: string
  /** 角色语义：time/org/dept/doctor/custom。org/dept 的取值是组织节点ID，服务端翻译成业务取值并核对数据范围 */
  role: string
  type: 'input' | 'select' | 'date' | 'daterange'
  options?: string[]
  /** 必填：没有值（含默认值）时服务端不查询，返回"待选择" */
  required?: boolean
  /** 多选（仅 select / 组织树） */
  multi?: boolean
  /** 默认值来源：fixed / currentUserOrg / currentUserDept / currentMonth */
  defaultSource?: string
  /** defaultSource=fixed 时的默认值（多值逗号分隔） */
  defaultValue?: string
  /** 选项来源：static（用 options）/ orgTree（组织树）/ datasetField（数据集字段去重值） */
  optionsSource?: 'static' | 'orgTree' | 'datasetField'
  optionsDatasetId?: number
  optionsField?: string
}

/** 解析面板 configJson：自动迁移 v1 globalFilters → v2 filterRoles */
export function parsePanelConfig(configJson: string): {
  version: number
  filterRoles: FilterRole[]
  linkageEnabled: boolean
} {
  try {
    const obj = JSON.parse(configJson || '{}')
    if (obj && obj.version >= 2) {
      return {
        version: 2,
        filterRoles: obj.filterRoles || [],
        linkageEnabled: obj.linkageEnabled !== false
      }
    }
    // v1 迁移
    const gf = obj.globalFilters || []
    return {
      version: 2,
      filterRoles: gf.map((g: any) => ({
        id: g.id || `fr_${g.field}_${Math.random().toString(36).slice(2, 6)}`,
        label: g.label || g.field || '筛选器',
        role: 'custom',
        type: g.type || 'input',
        options: g.options || []
      })),
      linkageEnabled: true
    }
  } catch {
    return { version: 2, filterRoles: [], linkageEnabled: true }
  }
}

/** 解析子项 configJson：绑定映射 */
export function parseItemBindings(configJson: string | undefined | null): Record<string, string> {
  try {
    const obj = JSON.parse(configJson || '{}')
    return obj.bindings || {}
  } catch {
    return {}
  }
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

