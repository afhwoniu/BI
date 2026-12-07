import request from './request'

// API响应类型
export interface ApiResponse<T> {
  code: number
  message: string
  data: T | null
}

export interface LoginResponse {
  token: string
  userId: number
  username: string
  realName?: string
  avatar?: string
  /** 角色编码 */
  roles?: string[]
  /** 生效的功能权限码（旧版本后端不返回这个字段） */
  permissions?: string[]
  orgId?: number | null
  /** 是否受数据范围限制：查询、预览、AI 问数都会按范围过滤行；预警暂不提供 */
  dataRestricted?: boolean
}

export interface UserInfo {
  userId: number
  username: string
  realName?: string
  email?: string
  phone?: string
  avatar?: string
  /** 角色编码 */
  roles?: string[]
  /** 生效的功能权限码（旧版本后端不返回这个字段） */
  permissions?: string[]
  orgId?: number | null
  /** 是否受数据范围限制：查询、预览、AI 问数都会按范围过滤行；预警暂不提供 */
  dataRestricted?: boolean
}

// 登录
export function login(username: string, password: string): Promise<ApiResponse<LoginResponse>> {
  return request.post('/auth/login', { username, password })
}

// 获取用户信息
export function getUserInfo(): Promise<ApiResponse<UserInfo>> {
  return request.get('/auth/userinfo')
}

// 修改本人资料
export function updateProfile(data: { realName?: string; email?: string; phone?: string }) {
  return request.put<boolean>('/auth/profile', data)
}

// 修改本人密码
export function changeMyPassword(oldPassword: string, newPassword: string) {
  return request.post<boolean>('/auth/change-password', { oldPassword, newPassword })
}
