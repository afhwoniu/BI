/**
 * 登录后落在哪（门户与菜单方案 3.7，2026-12-11 用户确认）：
 *   地址里带 redirect 最优先（登录页与路由守卫已做过站内校验）；
 *   其次个人偏好（浏览器里存的「下次登录先进门户 / 工作台」）；
 *   没有偏好按角色：全部权限都在查看类（*.view + ai.use）且能访问门户 → 门户，其余 → 工作台。
 *   手机宽度：前者进手机版门户（/portal 自带手机版式），后者进 /m。
 * 三处入口（登录成功、已登录再访问登录页、根地址 /）都用这一个函数，规则只写一遍。
 */
import { useUserStore } from '@/stores/user'
import { isViewOnlyPermissionList } from '@/utils/permission'

/** 个人偏好存在浏览器里：'portal' / 'workbench'；不存 = 按角色 */
export const LANDING_PREF_KEY = 'bi.landing'

/** 工作台菜单分组的折叠状态（记在浏览器里） */
export const MENU_GROUPS_KEY = 'bi.menu.groups'

/** 最近打开（记在浏览器里，最多 8 条） */
export const RECENT_KEY = 'bi.recent'

/** 登录后落在哪。width 不传取当前窗口宽度（测试里显式传） */
export function landingPath(width: number = window.innerWidth): string {
  const store = useUserStore()
  const portalOk = store.can('portal.view')

  let pref: string | null = null
  try { pref = localStorage.getItem(LANDING_PREF_KEY) } catch { /* 存储不可用就按角色 */ }
  if (pref === 'portal' && portalOk) return '/portal'
  if (pref === 'workbench') return '/dashboard'

  const viewOnly = isViewOnlyPermissionList(store.permissions)
  if (viewOnly && portalOk) return '/portal'
  return width <= 768 ? '/m' : '/dashboard'
}
