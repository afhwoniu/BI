import { createRouter, createWebHistory, RouteRecordRaw } from 'vue-router'
import { ElMessage } from 'element-plus'
import { useUserStore } from '@/stores/user'
import { PERMISSIONS } from '@/utils/permission'
import { safeRedirect } from '@/utils/redirect'
import { landingPath } from '@/utils/entry'

/**
 * meta.permission：进入这个页面需要的功能权限码（不写 = 登录即可）。
 * 后端对每个接口都有同样的校验，这里只负责菜单显示和进入页面时的提示。
 */
const routes: RouteRecordRaw[] = [
  {
    path: '/login',
    name: 'Login',
    component: () => import('@/views/Login.vue'),
    meta: { requiresAuth: false }
  },
  {
    // 根地址：按角色决定去门户还是工作台（permissions 还没取到时先到 /entry，取完再跳）
    path: '/',
    component: () => import('@/layouts/MainLayout.vue'),
    redirect: () => {
      const store = useUserStore()
      if (!store.isLoggedIn) return '/login'
      return store.profileLoaded ? landingPath() : '/entry'
    },
    meta: { requiresAuth: true },
    children: [
      {
        path: 'dashboard',
        name: 'Dashboard',
        component: () => import('@/views/Dashboard.vue'),
        meta: { title: '工作台' }
      },
      {
        path: 'datasource',
        name: 'Datasource',
        component: () => import('@/views/datasource/List.vue'),
        meta: { title: '数据源管理', permission: PERMISSIONS.DatasourceView }
      },
      {
        path: 'dataset',
        name: 'Dataset',
        component: () => import('@/views/dataset/List.vue'),
        meta: { title: '数据集管理', permission: PERMISSIONS.DatasetView }
      },
      {
        path: 'chart',
        name: 'Chart',
        component: () => import('@/views/chart/List.vue'),
        meta: { title: '图表管理', permission: PERMISSIONS.ChartView }
      },
      {
        path: 'chart/design/:id?',
        name: 'ChartDesign',
        component: () => import('@/views/chart/designer/index.vue'),
        meta: { title: '图表设计', permission: PERMISSIONS.ChartDesign }
      },
      {
        path: 'panel',
        name: 'Panel',
        component: () => import('@/views/panel/List.vue'),
        meta: { title: '分析面板', permission: PERMISSIONS.PanelView }
      },
      {
        path: 'panel/design/:id?',
        name: 'PanelDesign',
        component: () => import('@/views/panel/Design.vue'),
        meta: { title: '面板设计', permission: PERMISSIONS.PanelDesign }
      },
      {
        path: 'panel/preview/:id',
        name: 'PanelPreview',
        component: () => import('@/views/panel/Preview.vue'),
        meta: { title: '面板预览', permission: PERMISSIONS.PanelView }
      },
      {
        path: 'ai-analysis',
        name: 'AiAnalysis',
        component: () => import('@/views/admin/AiAnalysis.vue'),
        meta: { title: '智能分析', permission: PERMISSIONS.AiUse }
      },
      {
        path: 'kpi',
        name: 'KpiManage',
        component: () => import('@/views/admin/KpiManage.vue'),
        meta: { title: '指标知识库', permission: PERMISSIONS.KpiView }
      },
      {
        path: 'alert/rules',
        name: 'AlertRuleManage',
        component: () => import('@/views/admin/AlertRuleManage.vue'),
        meta: { title: '预警规则管理', permission: PERMISSIONS.AlertManage }
      },
      {
        path: 'alert/events',
        name: 'AlertEventCenter',
        component: () => import('@/views/admin/AlertEventCenter.vue'),
        meta: { title: '预警事件中心', permission: PERMISSIONS.AlertView }
      },
      {
        path: 'knowledge',
        name: 'KnowledgeManage',
        component: () => import('@/views/admin/KnowledgeManage.vue'),
        meta: { title: '文档知识库', permission: PERMISSIONS.KnowledgeView }
      },
      {
        path: 'system-config',
        name: 'SystemConfig',
        component: () => import('@/views/admin/SystemConfig.vue'),
        meta: { title: '系统配置', permission: PERMISSIONS.SystemManage }
      },
      {
        path: 'report',
        name: 'Report',
        component: () => import('@/views/report/List.vue'),
        meta: { title: '报表管理', permission: PERMISSIONS.ReportView }
      },
      {
        path: 'report/design/:id',
        name: 'ReportDesign',
        component: () => import('@/views/report/Design.vue'),
        meta: { title: '报表设计', permission: PERMISSIONS.ReportDesign }
      },
      {
        path: 'admin/menu',
        name: 'MenuManage',
        component: () => import('@/views/admin/MenuManage.vue'),
        meta: { title: '菜单管理', permission: PERMISSIONS.MenuManage }
      },
      {
        path: 'admin/publish',
        name: 'PublishManage',
        component: () => import('@/views/admin/PublishManage.vue'),
        meta: { title: '发布管理', permission: PERMISSIONS.PublishView }
      },
      {
        path: 'admin/knowledge-test',
        name: 'KnowledgeTest',
        component: () => import('@/views/admin/KnowledgeTest.vue'),
        meta: { title: '知识库检索', permission: PERMISSIONS.KnowledgeView }
      },
      {
        path: 'admin/users',
        name: 'UserManage',
        component: () => import('@/views/admin/UserManage.vue'),
        meta: { title: '用户管理', permission: PERMISSIONS.UserManage }
      },
      {
        path: 'admin/roles',
        name: 'RoleManage',
        component: () => import('@/views/admin/RoleManage.vue'),
        meta: { title: '角色管理', permission: PERMISSIONS.UserManage }
      },
      {
        path: 'admin/orgs',
        name: 'OrgManage',
        component: () => import('@/views/admin/OrgManage.vue'),
        meta: { title: '组织机构', permission: PERMISSIONS.OrgManage }
      },
      {
        path: 'admin/params',
        name: 'ParamCenter',
        component: () => import('@/views/admin/ParamCenter.vue'),
        meta: { title: '参数中心', permission: PERMISSIONS.ParamView }
      }
    ]
  },
  // 登录后的落点：取一次用户信息再按角色决定去门户还是工作台（三处入口统一走 landingPath，见 utils/entry）
  {
    path: '/entry',
    name: 'Entry',
    // 守卫一定会改道，这个组件只是占位（vue-router 的类型不接受异步 redirect，运行时改用 beforeEnter）
    component: () => import('@/views/Dashboard.vue'),
    beforeEnter: async () => {
      const store = useUserStore()
      if (!store.isLoggedIn) return '/login'
      if (!store.profileLoaded) await store.fetchUserInfo().catch(() => { /* 401 时拦截器已登出 */ })
      if (!useUserStore().isLoggedIn) return '/login'
      return landingPath()
    }
  },
  // 报表预览（独立页面）
  {
    path: '/report/view/:id',
    name: 'ReportView',
    component: () => import('@/views/report/View.vue'),
    meta: { title: '报表预览', requiresAuth: false }
  },
  // 门户（公开访问）
  {
    path: '/portal',
    name: 'Portal',
    component: () => import('@/views/portal/Portal.vue'),
    meta: { title: '数据门户', requiresAuth: false }
  },
  // 门户里选中的菜单项：地址能收藏、能发给别人，刷新不丢（2026-12 门户与菜单）
  {
    path: '/portal/m/:menuId',
    name: 'PortalMenu',
    component: () => import('@/views/portal/Portal.vue'),
    meta: { title: '数据门户', requiresAuth: false }
  },
  {
    path: '/portal/view/:token',
    name: 'PortalView',
    component: () => import('@/views/portal/PortalView.vue'),
    meta: { title: '内容查看', requiresAuth: false }
  },
  // 大屏轮播路由 /screen/carousel?ids=1,2,3&interval=30 或 ?tokens=tok1,tok2&interval=30
  {
    path: '/screen/carousel',
    name: 'ScreenCarousel',
    component: () => import('@/views/screen/ScreenCarousel.vue'),
    meta: { title: '大屏轮播', requiresAuth: false }
  },
  // 免登录大屏（发布令牌通道：公开分享可 7x24 挂电视，不受 24h 登录过期影响）
  {
    path: '/screen/t/:token',
    name: 'ScreenToken',
    component: () => import('@/views/screen/ScreenView.vue'),
    meta: { title: '大屏展示', requiresAuth: false }
  },
  // 大屏展示路由（登录态）
  {
    path: '/screen/:id',
    name: 'Screen',
    component: () => import('@/views/screen/ScreenView.vue'),
    meta: { title: '大屏展示', requiresAuth: false }
  },
  // 移动端路由：手机浏览器里打开（公众号菜单 / 企业微信工作台），要登录，和电脑端同一套数据权限
  {
    path: '/m',
    name: 'MobileHome',
    component: () => import('@/views/mobile/MobileHome.vue'),
    meta: { title: '数据分析', permission: PERMISSIONS.PanelView }
  },
  {
    path: '/m/panel/:id',
    name: 'MobilePanel',
    component: () => import('@/views/mobile/MobilePanel.vue'),
    meta: { title: '分析面板', permission: PERMISSIONS.PanelView }
  },
  {
    path: '/m/charts',
    name: 'MobileCharts',
    component: () => import('@/views/mobile/MobileCharts.vue'),
    // 和电脑端图表列表一致：要登录、要有图表查看权限（这条是早期路由，之前标成了免登录）
    meta: { title: '图表列表', permission: PERMISSIONS.ChartView }
  },
  {
    path: '/m/ai',
    name: 'MobileAi',
    component: () => import('@/views/mobile/MobileAi.vue'),
    // 问数要登录、要有 AI 使用权限，和电脑端智能分析页一致（这条是早期路由，之前标成了免登录）
    meta: { title: '智能分析', permission: PERMISSIONS.AiUse }
  },
  // 桌面悬浮窗专用智能分析页面（需要登录，但只显示智能分析界面）
  {
    path: '/desktop/ai',
    name: 'DesktopAi',
    component: () => import('@/views/desktop/DesktopAi.vue'),
    meta: { title: '智能分析助手', requiresAuth: true, isDesktopMode: true, permission: PERMISSIONS.AiUse }
  }
]

const router = createRouter({
  history: createWebHistory(),
  routes
})

function routePermission(route: { meta: Record<string, unknown> }): string | undefined {
  const permission = route.meta.permission
  return typeof permission === 'string' && permission ? permission : undefined
}

// 路由守卫
router.beforeEach(async (to, from, next) => {
  const userStore = useUserStore()
  const requiresAuth = to.meta.requiresAuth !== false

  if (requiresAuth && !userStore.isLoggedIn) {
    // 未登录，跳转到登录页，并记录原目标地址
    next({ name: 'Login', query: { redirect: to.fullPath } })
    return
  }

  if (to.name === 'Login' && userStore.isLoggedIn) {
    // 已登录访问登录页，根据来源决定跳转目标（redirect 只认站内地址）
    const redirect = safeRedirect(to.query.redirect)
    if (redirect) {
      next(redirect)
    } else if (from.meta.isDesktopMode) {
      // 如果来自桌面模式，返回桌面模式
      next({ name: 'DesktopAi' })
    } else {
      // 没带目标地址：按角色决定去门户还是工作台（profileLoaded 没好时先去 /entry 取）
      next(userStore.profileLoaded ? landingPath() : '/entry')
    }
    return
  }

  // 登录后首次进入或刷新页面：先取一次生效权限（角色权限在后台改过后，刷新页面即生效）
  if (userStore.isLoggedIn && !userStore.profileLoaded) {
    try {
      await userStore.fetchUserInfo()
    } catch {
      // 401 时响应拦截器已登出；这里吞掉避免路由守卫抛未捕获异常
    }
    if (!userStore.isLoggedIn) {
      // 取用户信息时发现登录已过期：请求拦截器已经登出
      next({ name: 'Login', query: { redirect: to.fullPath } })
      return
    }
  }

  const permission = routePermission(to)
  if (permission && !userStore.can(permission)) {
    ElMessage.warning(`没有访问「${(to.meta.title as string) || '该页面'}」的权限`)
    // 从别的页面点过来的就留在原处；直接输入地址进来的回到工作台
    const canStay = from.name && from.name !== 'Login' && from.fullPath !== to.fullPath && !from.meta.isDesktopMode
    next(canStay ? from.fullPath : '/dashboard')
    return
  }

  next()
})

// 最近打开（工作台首页用）：看过的图表/面板/报表记在浏览器里，最多 8 条
const RECENT_ROUTES: Record<string, 'chart' | 'panel' | 'report'> = {
  ChartDesign: 'chart',
  PanelDesign: 'panel',
  PanelPreview: 'panel',
  MobilePanel: 'panel',
  ReportDesign: 'report',
  ReportView: 'report'
}
router.afterEach((to) => {
  const type = RECENT_ROUTES[to.name as string]
  const id = Number(to.params.id)
  if (!type || !id) return
  try {
    const raw = JSON.parse(localStorage.getItem('bi.recent') || '[]')
    const list: { type: string; id: number; at: number }[] = Array.isArray(raw)
      ? raw.filter((x: any) => !(x.type === type && x.id === id))
      : []
    list.unshift({ type, id, at: Date.now() })
    localStorage.setItem('bi.recent', JSON.stringify(list.slice(0, 8)))
  } catch { /* 存储不可用就忽略 */ }
})

export default router
