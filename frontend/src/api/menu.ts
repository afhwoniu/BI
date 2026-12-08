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
  sortOrder: number
  isVisible: boolean
  remark?: string
  publishTitle?: string
  children?: MenuItem[]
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
}

// 创建菜单请求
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

// 删除菜单
export function deleteMenu(id: number) {
  return request.delete<void>(`/menus/${id}`)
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

// 通过Token访问发布内容。访问密码放在请求头里：写进 URL 会留在浏览器历史和服务端访问日志中
export function viewByToken(token: string, password?: string) {
  return request.get<any>(`/portal/view/${token}`, password ? { headers: { 'X-Access-Password': password } } : undefined)
}


// 门户匿名取数（token 即授权，图表必须属于该发布对象）
export function queryByToken(token: string, chartId: number, filters?: FilterCondition[], password?: string, params?: ChartParam[]) {
  // 发布内容设了访问密码时取数也要带上；失败由门户页面自行处理，不弹全局提示
  return request.post<ChartQueryResult>(`/portal/query/${token}`, { chartId, filters, password, params }, { skipErrorToast: true })
}
