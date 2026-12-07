import request from './request'

// ---------- 用户 ----------

export interface UserRoleItem {
  id: number
  roleName: string
}

export interface UserItem {
  id: number
  username: string
  realName?: string | null
  email?: string | null
  phone?: string | null
  avatar?: string | null
  isEnabled: boolean
  lastLoginAt?: string | null
  orgId?: number | null
  orgName?: string | null
  createdAt: string
  roleIds: number[]
  roleNames: string[]
}

export interface UserSave {
  username: string
  /** 创建时必填；更新时传了才改 */
  password?: string
  realName?: string
  email?: string
  phone?: string
  orgId?: number | null
  isEnabled?: boolean
  /** 传 null 表示不改角色；传空数组表示清空 */
  roleIds?: number[] | null
}

export function getUsers(params: { keyword?: string; orgId?: number } = {}) {
  return request.get<UserItem[]>('/users', { params })
}

export function createUser(data: UserSave) {
  return request.post<number>('/users', data)
}

export function updateUser(id: number, data: UserSave) {
  return request.put<boolean>(`/users/${id}`, data)
}

export function deleteUser(id: number) {
  return request.delete<boolean>(`/users/${id}`)
}

// ---------- 角色 ----------

export interface DataRule {
  id?: number
  /** org=按机构, dept=按科室 */
  scopeKind: 'org' | 'dept'
  /** subtree=本机构及下级, self=仅本节点, values=指定取值 */
  scopeMode: 'subtree' | 'self' | 'values'
  /** scopeMode=values 时的取值 */
  allowedValues: string[]
}

export interface RoleItem {
  id: number
  roleCode: string
  roleName: string
  remark?: string | null
  sortOrder: number
  isEnabled: boolean
  createdAt: string
  isPreset?: boolean
  dataRuleCount?: number
  userCount?: number
  permissions: string[]
}

export interface RoleDetail extends RoleItem {
  dataRules: DataRule[]
  menuIds: number[]
}

export interface RoleSave {
  roleCode?: string
  roleName: string
  remark?: string
  sortOrder: number
  isEnabled?: boolean
  /** 传 null / 不传表示不改 */
  permissions?: string[] | null
  dataRules?: DataRule[] | null
  menuIds?: number[] | null
}

export interface PermissionCatalogItem {
  code: string
  name: string
}

export interface PermissionCatalog {
  groups: { group: string; items: PermissionCatalogItem[] }[]
  presetCodes: string[]
  viewerDefaults: string[]
  all: string
}

export function getRoleList(includeDisabled = true) {
  return request.get<RoleItem[]>('/roles', { params: { includeDisabled } })
}

export function getPermissionCatalog() {
  return request.get<PermissionCatalog>('/roles/catalog')
}

export function getRoleDetail(id: number) {
  return request.get<RoleDetail>(`/roles/${id}`)
}

export function createRole(data: RoleSave) {
  return request.post<number>('/roles', data)
}

export function updateRole(id: number, data: RoleSave) {
  return request.put<boolean>(`/roles/${id}`, data)
}

export function deleteRole(id: number) {
  return request.delete<boolean>(`/roles/${id}`)
}

// ---------- 组织 ----------

export interface OrgNode {
  id: number
  orgCode: string
  orgName: string
  parentId: number
  orgType: string
  sortOrder: number
  isEnabled: boolean
  remark?: string | null
  /** 该机构/科室在业务数据里的取值（编码或名称） */
  dataValues: string[]
  children?: OrgNode[]
}

export interface OrgSave {
  orgCode: string
  orgName: string
  parentId: number
  orgType?: string
  sortOrder: number
  isEnabled?: boolean
  remark?: string
  /** 传 null 表示不改 */
  dataValues?: string[] | null
}

export function getOrgTree() {
  return request.get<OrgNode[]>('/orgs/tree')
}

export function getOrgList() {
  return request.get<OrgNode[]>('/orgs')
}

export function createOrg(data: OrgSave) {
  return request.post<{ id: number }>('/orgs', data)
}

export function updateOrg(id: number, data: OrgSave) {
  return request.put(`/orgs/${id}`, data)
}

export function deleteOrg(id: number) {
  return request.delete(`/orgs/${id}`)
}
