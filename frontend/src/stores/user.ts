import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { login as apiLogin, getUserInfo, type LoginResponse, type UserInfo } from '@/api/auth'
import { permissionSatisfies } from '@/utils/permission'

/** 依赖新接口的模块：后端没升级（不返回权限码）时不显示 */
const NEW_MODULE_PERMISSIONS = new Set(['user.manage', 'org.manage'])

export const useUserStore = defineStore('user', () => {
  const token = ref<string>(localStorage.getItem('token') || '')
  const userId = ref<number>(0)
  const username = ref<string>('')
  const realName = ref<string>('')
  const avatar = ref<string>('')
  const email = ref<string>('')
  const phone = ref<string>('')
  const roles = ref<string[]>([])
  /** 所属组织节点（登录响应带回），机构/科室类筛选的默认值用它 */
  const orgId = ref<number | null>(null)

  /**
   * 生效的功能权限码。
   * null = 还没取到，或者后端还是旧版本（登录/用户信息里不带 permissions）：
   * 旧版本后端不做权限校验，这里按"原有模块全部可见"处理，避免升级后端之前菜单全空。
   */
  const permissions = ref<string[] | null>(null)
  const profileLoaded = ref(false)

  /** 是否受数据范围限制（角色配了机构/科室范围）：查询、预览、AI 问数都按范围过滤行；预警暂不提供 */
  const dataRestricted = ref(false)

  const isLoggedIn = computed(() => !!token.value)

  function applyProfile(data: LoginResponse | UserInfo) {
    userId.value = data.userId
    username.value = data.username
    realName.value = data.realName || ''
    avatar.value = data.avatar || ''
    email.value = (data as UserInfo).email || ''
    phone.value = (data as UserInfo).phone || ''
    roles.value = data.roles || []
    orgId.value = (data as any).orgId ?? null
    // 注意：空数组表示"有角色但没有任何权限"，与"字段不存在"（旧后端）不同
    permissions.value = Array.isArray(data.permissions) ? data.permissions : null
    dataRestricted.value = data.dataRestricted === true
  }

  /** 是否有某个功能权限 */
  function can(code: string): boolean {
    const list = permissions.value
    if (list === null) return !NEW_MODULE_PERMISSIONS.has(code)
    return permissionSatisfies(list, code)
  }

  async function login(userName: string, password: string) {
    const res = await apiLogin(userName, password)
    if (res.code === 0 && res.data) {
      token.value = res.data.token
      localStorage.setItem('token', res.data.token)
      applyProfile(res.data)
      profileLoaded.value = true
      return true
    }
    return false
  }

  /** 取当前用户信息与生效权限；后台改了角色权限后，刷新页面即生效 */
  async function fetchUserInfo() {
    if (!token.value) return false
    const res = await getUserInfo()
    if (res.code === 0 && res.data) {
      applyProfile(res.data)
      profileLoaded.value = true
      return true
    }
    return false
  }

  function logout() {
    token.value = ''
    userId.value = 0
    username.value = ''
    realName.value = ''
    avatar.value = ''
    email.value = ''
    phone.value = ''
    roles.value = []
    orgId.value = null
    permissions.value = null
    profileLoaded.value = false
    dataRestricted.value = false
    localStorage.removeItem('token')
  }

  return {
    token, userId, username, realName, avatar, email, phone, roles, orgId, permissions, profileLoaded, dataRestricted,
    isLoggedIn, can, login, logout, fetchUserInfo
  }
})
