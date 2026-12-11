<template>
  <div class="portal-layout">
    <!-- 侧边菜单（手机上由 CSS 隐藏，用抽屉；显示与否交给媒体查询，不靠 JS 量宽度——
         应用内浏览器的窗口宽度在导航瞬间会变，之后不补发 resize 事件，JS 判断会卡在旧值上） -->
    <aside class="portal-sidebar">
      <div class="portal-logo">
        <el-icon v-if="settings.logo" class="portal-logo__icon"><component :is="settings.logo" /></el-icon>
        <h2>{{ settings.name || settings.defaultName || '数据门户' }}</h2>
      </div>
      <div class="portal-nav">
        <PortalNav :items="menuTree" :active-id="activeId" :open-ids="openIds" @select="onSelect" @toggle="toggleOpen" />
        <el-empty v-if="!menuTree.length && !loadingMenus" :description="emptyHint" :image-size="80" />
      </div>
    </aside>
    <el-drawer v-model="drawerOpen" direction="ltr" size="72%" :with-header="false" class="portal-drawer">
      <div class="portal-logo portal-logo--drawer">
        <h2>{{ settings.name || settings.defaultName || '数据门户' }}</h2>
      </div>
      <div class="portal-nav">
        <PortalNav :items="menuTree" :active-id="activeId" :open-ids="openIds" @select="onSelectFromDrawer" @toggle="toggleOpen" />
        <el-empty v-if="!menuTree.length && !loadingMenus" :description="emptyHint" :image-size="80" />
      </div>
    </el-drawer>

    <!-- 主内容区 -->
    <div class="portal-main">
      <div class="portal-header">
        <div class="portal-header__left">
          <el-icon class="portal-burger" @click="drawerOpen = true"><component :is="MenuIcon" /></el-icon>
          <el-breadcrumb v-if="breadcrumbs.length" separator="/">
            <el-breadcrumb-item v-for="b in breadcrumbs" :key="b.id">{{ b.name }}</el-breadcrumb-item>
          </el-breadcrumb>
        </div>
        <div class="portal-header__right">
          <template v-if="userStore.token">
            <span class="portal-user">{{ userStore.realName || userStore.username }}</span>
            <el-button size="small" @click="router.push('/')">进入工作台</el-button>
            <el-button size="small" text @click="logout">退出</el-button>
          </template>
          <el-button v-else size="small" type="primary" plain @click="goLogin">登录查看授权内容</el-button>
        </div>
      </div>

      <!-- 门户筛选栏（参数中心驱动）：取值写进地址，内容区跟着重查 -->
      <PortalParamBar
        v-if="current && current !== 'missing' && visiblePortalParams.length"
        v-model="portalParamValues"
        :params="visiblePortalParams"
        :mode="userStore.token ? 'login' : 'token'"
        :token="current.publishToken"
        :access-password="accessPassword"
        @apply="applyPortalParams"
      />

      <div class="portal-content" v-loading="loading">
        <!-- 欢迎页：门户名称 + 顶层入口卡片 -->
        <div v-if="!current" class="portal-welcome">
          <h1>{{ settings.name || settings.defaultName || '数据门户' }}</h1>
          <p class="portal-welcome__sub">从下面的入口进入，或从左侧菜单选择内容</p>
          <div class="portal-welcome__cards">
            <div v-for="item in menuTree" :key="item.id" class="portal-welcome__card" role="button" @click="onSelect(item.id)">
              <el-icon class="portal-welcome__icon"><component :is="item.icon || (item.children?.length ? 'Folder' : 'DataBoard')" /></el-icon>
              <div class="portal-welcome__name">{{ item.name }}</div>
              <div class="portal-welcome__desc">{{ describeItem(item) }}</div>
            </div>
          </div>
          <el-empty v-if="!menuTree.length && !loadingMenus" :description="emptyHint">
            <el-button v-if="!userStore.token" type="primary" plain @click="goLogin">登录查看授权内容</el-button>
          </el-empty>
        </div>

        <!-- 菜单定位失败 -->
        <div v-else-if="current === 'missing'" class="portal-missing">
          <el-result icon="warning" title="菜单不存在或你没有权限访问">
            <template #extra>
              <el-button v-if="!userStore.token" type="primary" @click="goLogin">登录</el-button>
              <el-button @click="router.push('/portal')">回门户首页</el-button>
            </template>
          </el-result>
        </div>

        <!-- 内容 -->
        <PortalContent
          v-else
          :key="contentKey"
          :mode="contentMode"
          :object-type="current.objectType || 'panel'"
          :object-id="current.objectId"
          :token="current.publishToken"
          :access-password="accessPassword"
          :content-data="contentData"
          :portal-param-codes="visiblePortalParams.map(p => p.code)"
          embedded
        />
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
/**
 * 数据门户（菜单框架页）。
 * 每个菜单项有自己的地址 /portal/m/编号：刷新不丢、能收藏、能发给别人；
 * 首页 = 门户设置里选的菜单项（没有就欢迎页）；大屏整屏打开；手机宽度下菜单收进抽屉。
 * 谁能看到什么、内容怎么取数，规则见 门户与菜单方案 3.1 / 3.4。
 */
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Menu as MenuIcon } from '@element-plus/icons-vue'
import { getPortalMenus, getPortalUserMenus, getPortalSettings, viewByToken, type MenuItem } from '@/api/menu'
import { getPortalParams, type ParamDef } from '@/api/param'
import PortalNav from '@/components/portal/PortalNav.vue'
import PortalContent from '@/components/portal/PortalContent.vue'
import PortalParamBar from '@/components/portal/PortalParamBar.vue'
import { useUserStore } from '@/stores/user'

const route = useRoute()
const router = useRouter()
const userStore = useUserStore()

const settings = ref<{ name?: string; logo?: string; homeMenuId?: number; paramCodes?: string[]; defaultName?: string }>({})
const menuTree = ref<MenuItem[]>([])
const loadingMenus = ref(false)
const loading = ref(false)
const drawerOpen = ref(false)
const openIds = ref(new Set<number>())
/** 当前选中的菜单项；'missing' = 地址上的编号找不到或没权限 */
const current = ref<MenuItem | 'missing' | null>(null)
const accessPassword = ref('')
const contentData = ref<any>(null)

// ---------- 门户筛选组（参数中心） ----------
const portalParams = ref<ParamDef[]>([])
const portalParamValues = ref<Record<string, any>>({})

/** 门户筛选栏要显示的参数：门户设置配的编码，按参数的排序排好 */
const visiblePortalParams = computed<ParamDef[]>(() => {
  const codes = settings.value.paramCodes || []
  const byCode = new Map(portalParams.value.map(p => [p.code, p]))
  return codes.map(code => byCode.get(code)).filter((p): p is ParamDef => !!p && p.isEnabled)
})

/** 把当前筛选取值转成地址上的 ?f.编码=值（多选/日期逗号拼接） */
function portalParamQuery(): Record<string, string> {
  const query: Record<string, string> = {}
  for (const p of visiblePortalParams.value) {
    const v = portalParamValues.value[p.code]
    if (v === undefined || v === null || v === '') continue
    if (Array.isArray(v)) {
      if (v.length === 0) continue
      query[`f.${p.code}`] = v.join(',')
    } else {
      query[`f.${p.code}`] = String(v)
    }
  }
  return query
}

/** 地址 → 取值（刷新/前进后退/直接打开链接都从这里恢复） */
function parsePortalValues() {
  const values: Record<string, any> = {}
  for (const p of visiblePortalParams.value) {
    const raw = route.query[`f.${p.code}`]
    if (typeof raw !== 'string' || !raw) continue
    if (p.controlType === 'daterange' || p.role === 'time') {
      const parts = raw.split(',')
      if (parts.length === 2) values[p.code] = parts
    } else if (p.multi) {
      values[p.code] = raw.split(',').filter(Boolean)
    } else {
      values[p.code] = raw
    }
  }
  portalParamValues.value = values
}

/** 筛选栏点"查询"/改取值：写进地址（可收藏、可转发；内容区监听地址变化自动重查） */
function applyPortalParams() {
  const kept: Record<string, any> = {}
  for (const [k, v] of Object.entries(route.query)) if (!k.startsWith('f.')) kept[k] = v
  router.replace({ query: { ...kept, ...portalParamQuery() } }).catch(() => {})
}

// 地址变化（含前进后退）：取值跟着地址走
watch(() => JSON.stringify(route.query), () => {
  if (route.name === 'Portal' || route.name === 'PortalMenu') parsePortalValues()
})

const VIEW_PERMISSION: Record<string, string> = { panel: 'panel.view', report: 'report.view', chart: 'chart.view' }

const activeId = computed(() => (current.value && current.value !== 'missing' ? current.value.id : 0))
const contentKey = computed(() => (activeId.value ? `${activeId.value}` : ''))

const emptyHint = computed(() => (userStore.token ? '当前暂无可访问的门户菜单，请联系管理员在菜单管理里配置' : '当前暂无公开内容，登录后可查看授权给你的菜单'))

function describeItem(item: MenuItem) {
  if (item.children?.length) return `${item.children.length} 个子项`
  return item.objectType === 'report' ? '报表' : item.objectType === 'chart' ? '图表' : item.objectType === 'panel' ? '面板' : ''
}

// ---------- 菜单定位 ----------

function flatten(items: MenuItem[], map: Map<number, { item: MenuItem; parents: MenuItem[] }>, parents: MenuItem[] = []) {
  for (const item of items) {
    map.set(item.id, { item, parents })
    if (item.children?.length) flatten(item.children, map, [...parents, item])
  }
}
const menuMap = ref(new Map<number, { item: MenuItem; parents: MenuItem[] }>())

/** 面包屑：上级目录 + 当前项 */
const breadcrumbs = computed(() => {
  if (!current.value || current.value === 'missing') return []
  const found = menuMap.value.get(current.value.id)
  return found ? [...found.parents, found.item] : []
})

/** 展开到当前项的全部上级 */
function expandTo(item: MenuItem) {
  const parents = menuMap.value.get(item.id)?.parents ?? []
  openIds.value = new Set([...openIds.value, ...parents.map(p => p.id), item.id])
}

// ---------- 加载 ----------

onMounted(async () => {
  await Promise.all([loadSettings(), loadMenus(), loadPortalParams()])
  parsePortalValues()
  await resolveRoute()
})

async function loadSettings() {
  try {
    const res = await getPortalSettings()
    if (res.code === 0) settings.value = res.data || {}
  } catch { /* 读不到就用默认名称 */ }
}

/** 门户筛选栏可用的参数定义（匿名接口，只有启用的） */
async function loadPortalParams() {
  try {
    const res = await getPortalParams()
    if (res.code === 0) portalParams.value = res.data || []
  } catch { /* 加载失败：筛选栏为空 */ }
}

async function loadMenus() {
  loadingMenus.value = true
  try {
    if (userStore.token) {
      try {
        const res = await getPortalUserMenus()
        if (res.code === 0) {
          menuTree.value = res.data || []
          rebuildMap()
          return
        }
      } catch { /* 登录令牌过期或无 portal.view 权限时自动降级到公开菜单 */ }
    }
    const res = await getPortalMenus()
    menuTree.value = res.data || []
    rebuildMap()
  } finally {
    loadingMenus.value = false
  }
}

function rebuildMap() {
  menuMap.value = new Map()
  flatten(menuTree.value, menuMap.value)
}

/** 地址 / 首页设置 → 当前菜单。地址上的编号优先，其次门户设置的首页，最后欢迎页 */
async function resolveRoute() {
  const menuId = Number(route.params.menuId || 0)
  if (menuId > 0) {
    const found = menuMap.value.get(menuId)
    if (!found || found.item.menuType === 'folder') {
      current.value = 'missing'
      return
    }
    current.value = found.item
    expandTo(found.item)
    await loadContent(found.item)
    return
  }
  // 没选菜单：门户设置里配了首页就进它
  const homeId = settings.value.homeMenuId || 0
  if (homeId > 0 && menuMap.value.has(homeId)) {
    await router.replace(`/portal/m/${homeId}`)
    return
  }
  current.value = null
}

// 地址变化（点菜单 / 刷新 / 直接输入链接）
watch(() => route.params.menuId, () => { if (route.name === 'Portal' || route.name === 'PortalMenu') resolveRoute() })

// ---------- 选中与内容 ----------

function onSelect(id: number) {
  const found = menuMap.value.get(id)
  if (!found) return
  const item = found.item
  if (item.children?.length) {
    toggleOpen(id)
    return
  }
  if (item.menuType === 'link' && item.linkUrl) {
    window.open(item.linkUrl, '_blank')
    return
  }
  if (item.menuType === 'screen') {
    // 大屏整屏打开：登录的走编号（有返回按钮），没登录的走发布令牌；带上当前筛选条件
    const paramQuery = portalParamQuery()
    if (userStore.token && userStore.can('panel.view') && item.objectId) {
      router.push({ path: `/screen/${item.objectId}`, query: { ...paramQuery, from: 'portal' } })
    } else if (item.publishToken) {
      router.push({ path: `/screen/t/${item.publishToken}`, query: { ...paramQuery, from: 'portal' } })
    }
    return
  }
  if (item.menuType !== 'publish') return
  if (route.params.menuId !== String(id)) router.push(`/portal/m/${id}`)
  else resolveRoute()
}

function onSelectFromDrawer(id: number) {
  drawerOpen.value = false
  onSelect(id)
}

function toggleOpen(id: number) {
  const next = new Set(openIds.value)
  if (next.has(id)) next.delete(id)
  else next.add(id)
  openIds.value = next
}

/**
 * 谁看什么走哪条路（方案 3.4）：
 * 设了访问密码的内容不走登录态（密码是额外的一道门，登录了也不该绕过去）；
 * 登录了且有这类内容的查看权限 → 登录态接口（能下钻、看明细）；其余 → 发布令牌。
 */
const contentMode = computed<'login' | 'token'>(() => {
  const item = current.value
  if (!item || item === 'missing') return 'token'
  if (item.hasPassword) return 'token'
  const permission = VIEW_PERMISSION[item.objectType || '']
  if (userStore.token && permission && userStore.can(permission) && item.objectId) return 'login'
  return 'token'
})

/** 令牌模式下先取一次内容：成功把数据传给渲染组件，要密码就先问，其它错误给提示 */
async function loadContent(item: MenuItem) {
  accessPassword.value = ''
  contentData.value = null
  if (contentMode.value !== 'token' || !item.publishToken) return
  loading.value = true
  try {
    const res = await viewByToken(item.publishToken)
    contentData.value = res.data
  } catch (e: any) {
    if (e.response?.data?.needPassword) {
      try {
        const { value } = await ElMessageBox.prompt('该内容设置了访问密码，请输入', '访问密码', {
          inputType: 'password',
          inputPattern: /\S+/,
          inputErrorMessage: '请输入访问密码'
        })
        accessPassword.value = value
        const retry = await viewByToken(item.publishToken, value)
        contentData.value = retry.data
      } catch (e2: any) {
        if (e2 !== 'cancel' && e2?.message !== 'cancel' && e2?.response?.data?.message) ElMessage.warning(e2.response.data.message)
        current.value = 'missing'
      }
    } else {
      if (e.response?.data?.message) ElMessage.warning(e.response.data.message)
      current.value = 'missing'
    }
  } finally {
    loading.value = false
  }
}

// 登录态变化（门户页点登录回来）时，菜单和内容都要按新的身份重新取
watch(() => userStore.token, async () => {
  await loadMenus()
  await resolveRoute()
})

function goLogin() {
  router.push({ name: 'Login', query: { redirect: route.fullPath } })
}

function logout() {
  userStore.logout()
  router.push('/login')
}
</script>

<style scoped>
.portal-layout { display: flex; height: 100vh; background: #f5f7fa; }
.portal-sidebar { width: 240px; background: #1f2d3d; flex-shrink: 0; display: flex; flex-direction: column; }
.portal-logo { height: 60px; display: flex; align-items: center; justify-content: center; gap: 8px; color: #fff; border-bottom: 1px solid #304156; flex-shrink: 0; }
.portal-logo h2 { margin: 0; font-size: 18px; }
.portal-logo__icon { font-size: 20px; }
.portal-nav { flex: 1; overflow-y: auto; padding: 8px 0; }
.portal-main { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.portal-header {
  height: 50px; background: #fff; border-bottom: 1px solid #e6e6e6;
  display: flex; align-items: center; justify-content: space-between; padding: 0 20px; flex-shrink: 0;
}
.portal-header__left { display: flex; align-items: center; gap: 10px; min-width: 0; }
.portal-burger { font-size: 20px; cursor: pointer; display: none; }
.portal-header__right { display: flex; align-items: center; gap: 10px; flex-shrink: 0; }
.portal-user { color: #606266; font-size: 13px; }
.portal-content { flex: 1; min-height: 0; padding: 16px 20px; overflow: auto; }

.portal-welcome { max-width: 960px; margin: 6vh auto 0; text-align: center; padding: 0 16px; }
.portal-welcome h1 { margin: 0; font-size: 28px; color: #303133; }
.portal-welcome__sub { color: #909399; margin: 10px 0 32px; }
.portal-welcome__cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(200px, 1fr)); gap: 16px; }
.portal-welcome__card {
  background: #fff; border: 1px solid #e4e7ed; border-radius: 8px; padding: 24px 16px;
  cursor: pointer; transition: box-shadow 0.2s, transform 0.2s;
}
.portal-welcome__card:hover { box-shadow: 0 4px 16px rgba(0, 0, 0, 0.08); transform: translateY(-2px); }
.portal-welcome__icon { font-size: 28px; color: #1d7dfa; }
.portal-welcome__name { margin-top: 12px; font-size: 15px; font-weight: 600; color: #303133; }
.portal-welcome__desc { margin-top: 4px; font-size: 12px; color: #909399; }

.portal-missing { display: flex; align-items: center; justify-content: center; min-height: 60vh; }

/* 手机（768 以内）：侧边栏隐藏、内容收进抽屉，显示汉堡按钮；判断交给 CSS 媒体查询 */
@media (max-width: 768px) {
  .portal-sidebar { display: none; }
  .portal-burger { display: inline-flex; }
  .portal-content { padding: 12px; }
}
.portal-logo--drawer { border-bottom: 1px solid #eee; color: #303133; }
.portal-drawer .portal-nav { background: #fff; }
</style>
