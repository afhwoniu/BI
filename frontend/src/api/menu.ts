import request from './request'
import type { ChartQueryResult, ChartParam, FilterCondition } from './chart'

// 菜单项
export interface MenuItem {
  id: number
  name: string
  parentId: number
  menuType: string
  icon?: string
  linkUrl?: string
  publishId?: number
  publishToken?: string
  objectType?: string
  /** 挂的对象编号（登录用户在门户里走登录态接口取数用） */
  objectId?: number
  /** 发布有没有设访问密码（设了密码的内容不走登录态，密码是额外的一道门） */
  hasPassword?: boolean
  /** 门户筛选组（参数中心）：这项菜单的筛选栏显示哪些参数编码；空 = 继承上级/门户设置 */
  paramCodes?: string[] | null
  sortOrder: number
  isVisible: boolean
  remark?: string
  publishTitle?: string
  children?: MenuItem[]
}

/** 管理用的菜单树节点：带发布记录的状态（菜单管理页标「停用 / 过期 / 内容已删」用） */
export interface AdminMenuItem extends MenuItem {
  publish?: {
    id: number
    title: string
    objectType: string
    objectId: number
    accessScope: string
    isEnabled: boolean
    expireAt?: string
    /** 有效期已过 */
    expired: boolean
    /** 指向的面板/报表/图表还在不在 */
    objectExists: boolean
    hasPassword: boolean
    /** 允许访问的角色编号（编辑表单里预填「指定角色」） */
    allowedRoleIds: number[]
  } | null
}

// 发布项
export interface PublishItem {
  id: number
  title: string
  objectType: string
  objectId: number
  accessScope: string
  accessToken?: string
  allowedRoles?: string | null
  hasPassword?: boolean
  isEnabled: boolean
  viewCount: number
  lastViewedAt?: string
  expireAt?: string
  createdAt: string
  remark?: string
  /** 挂在哪些门户菜单上（空 = 没有菜单在用） */
  menuNames?: string | null
}

// 创建/更新菜单请求
export interface MenuCreate {
  name: string
  parentId: number
  menuType?: string
  icon?: string
  linkUrl?: string
  publishId?: number
  sortOrder: number
  isVisible?: boolean
  remark?: string
  /** 一步到位：菜单类型是 发布内容/大屏 时，直接选对象（panel/report/chart），后端同时建发布记录 */
  objectType?: string
  objectId?: number
  /** 可见范围的角色编号：空 = 所有人（公开）；有值 = 指定角色（发布范围 + 菜单授权一次写齐） */
  roleIds?: number[]
  /** 门户筛选组（参数中心）：这项菜单的筛选栏显示哪些参数编码；空 = 继承上级/门户设置 */
  paramCodes?: string[]
}

/** 拖拽排序的一项：新父级 + 新顺序 */
export interface MenuReorderItem {
  id: number
  parentId: number
  sortOrder: number
}

/** 门户设置（名称、图标、首页菜单、筛选组；存在系统配置里，首页空 = 欢迎页） */
export interface PortalSettings {
  name?: string
  logo?: string
  homeMenuId?: number
  /** 门户筛选组（参数中心）：门户筛选栏默认显示哪些参数编码 */
  paramCodes?: string[]
  defaultName?: string
}

// 创建发布请求
export interface PublishCreate {
  title: string
  objectType: string
  objectId: number
  accessScope?: string
  accessPassword?: string
  clearPassword?: boolean
  expireAt?: string
  allowedRoles?: string
  remark?: string
}

// 获取菜单树
export function getMenuTree() {
  return request.get<MenuItem[]>('/menus/tree')
}

// 获取菜单列表
export function getMenuList() {
  return request.get<MenuItem[]>('/menus')
}

// 创建菜单
export function createMenu(data: MenuCreate) {
  return request.post<{ id: number }>('/menus', data)
}

// 更新菜单
export function updateMenu(id: number, data: MenuCreate) {
  return request.put<void>(`/menus/${id}`, data)
}

// 删除菜单（后端连带清角色授权；挂的发布记录保留，在发布管理里决定要不要取消）
export function deleteMenu(id: number) {
  return request.delete<void>(`/menus/${id}`)
}

// 拖拽排序：一批菜单的新父级和新顺序；父级成环或不存在时整体拒绝
export function reorderMenus(items: MenuReorderItem[]) {
  return request.put<void>('/menus/reorder', items)
}

// 门户设置：读是匿名的（GET /portal/settings，在下面），写要菜单管理权限
export function savePortalSettings(data: { name?: string; logo?: string; homeMenuId?: number; paramCodes?: string[] }) {
  return request.put<void>('/menus/portal-settings', data)
}

// 获取发布列表
export function getPublishList(objectType?: string) {
  const params = objectType ? `?objectType=${objectType}` : ''
  return request.get<PublishItem[]>(`/publishes${params}`)
}

// 创建发布
export function createPublish(data: PublishCreate) {
  return request.post<{ id: number; token: string }>('/publishes', data)
}

// 更新发布
export function updatePublish(id: number, data: PublishCreate) {
  return request.put<void>(`/publishes/${id}`, data)
}

// 删除发布
export function deletePublish(id: number) {
  return request.delete<void>(`/publishes/${id}`)
}

// 切换发布状态
export function togglePublish(id: number) {
  return request.put<void>(`/publishes/${id}/toggle`)
}

// 重新生成Token
export function regenerateToken(id: number) {
  return request.post<{ token: string }>(`/publishes/${id}/regenerate-token`)
}

// 获取公开菜单（门户匿名访问）
export function getPortalMenus() {
  return request.get<MenuItem[]>('/portal/menus')
}

// 获取当前登录用户可访问的门户菜单（公开项 ∪ 角色授权项，保留父级目录）
export function getPortalUserMenus() {
  return request.get<MenuItem[]>('/portal/user-menus', { skipErrorToast: true })
}

// 门户设置（匿名可读，都是展示用的）：名称、图标、首页菜单
export function getPortalSettings() {
  return request.get<PortalSettings>('/portal/settings')
}

// 通过Token访问发布内容。访问密码放在请求头里：写进 URL 会留在浏览器历史和服务端访问日志中
export function viewByToken(token: string, password?: string) {
  return request.get<any>(`/portal/view/${token}`, password ? { headers: { 'X-Access-Password': password } } : undefined)
}


// 门户匿名取数（token 即授权，图表必须属于该发布对象）
export function queryByToken(token: string, chartId: number, filters?: FilterCondition[], password?: string, params?: ChartParam[]) {
  // 发布内容设了访问密码时取数也要带上；失败由门户页面自行处理，不弹全局提示
  return request.post<ChartQueryResult>(`/portal/query/${token}`, { chartId, filters, password, params }, { skipErrorToast: true })
}
