<script setup lang="ts">
/**
 * 面板展示组件：电脑预览页、大屏页、手机面板页、数据门户共用。
 * 负责：加载面板（支持登录态 panelId 或发布令牌 token）、按端主题/配色/布局渲染、
 * 筛选角色与 URL 参数、点击联动 / 下钻 / 查看明细、定时刷新。
 */
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { RefreshRight, Refresh, Filter, Connection } from '@element-plus/icons-vue'
import {
  getPanelDetail, parsePanelConfig, parseItemBindings, defaultPanelDevices,
  type PanelItem, type FilterRole, type PanelDevicesConfig
} from '@/api/panel'
import { viewByToken, queryByToken } from '@/api/menu'
import { queryChart, type ChartQueryResult, type ChartParam, type FilterCondition, type TableExportFormat } from '@/api/chart'
import PanelCard from '@/components/panel/PanelCard.vue'
import { downloadChartTable } from '@/components/chart/tableExport'
import {
  getPanelGrid, normalizePanelLayout, gridAreaStyle, panelGridVars, resolveDeviceItems, type PanelDevice
} from '@/components/panel/panelLayout'
import { resolveDeviceAppearance } from '@/components/panel/panelTheme'
import ChartDetailDialog from '@/components/chart/ChartDetailDialog.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults, describeActiveParams, expandGranularityValue } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

const props = withDefaults(defineProps<{
  /** 登录态加载的面板 ID（与 token 二选一） */
  panelId?: number
  /** 发布令牌（免登录大屏、门户浏览用，走 /portal/view 与 /portal/query） */
  token?: string
  /** 发布访问密码（token 模式下需要密码时传入） */
  accessPassword?: string
  /** 外部已通过 viewByToken 取到的面板数据，传入后不再重复请求 viewByToken（门户页复用） */
  initialPanel?: { id: number; name: string; panelType?: string; configJson?: string; items?: PanelItem[] } | null
  /** 展示端：决定网格列数、布局与默认主题 */
  device?: PanelDevice
  /** 卡片风格：默认大屏用 screen，其余用 card */
  variant?: 'card' | 'screen'
  /** 头部：page 电脑页的头部（标题 + 筛选栏）；mobile 手机精简顶栏；none 不要头部 */
  header?: 'page' | 'mobile' | 'none'
  /** 自动刷新间隔（秒），0 = 不刷新 */
  refreshSeconds?: number
  /** 点击交互（联动 / 下钻 / 查看明细）；令牌模式下不支持下钻和明细 */
  interactive?: boolean
  /** ECharts 绘制清晰度倍率（大屏放大到 4K 屏时传入防发虚） */
  pixelRatio?: number
  /** 嵌入容器模式（大屏/门户内使用时去掉 100vh 最小高与自带背景） */
  embedded?: boolean
  /**
   * 外部参数（报表里用）：报表筛选器的取值，已按这个面板的绑定组装好，追加到每张图的查询里；
   * 键相同的参数以这里的为准（盖过面板自己的筛选器）。取值变化时整体重查
   */
  extraParams?: ChartParam[]
  /** 卡片右上角的「导出 Excel / CSV」入口（报表有整份导出，关掉它） */
  exportable?: boolean
  /** 铺满容器（报表里用）：不按固定行高，把容器高度平分给各行 */
  fill?: boolean
  /**
   * 要隐藏的参数编码（门户筛选栏接管时传）：面板里同编号新式筛选器（含参数引用）不显示控件，
   * 但取值照常生效（门户栏的取值写进地址，这里解析后照常发给每张图）
   */
  hideParamCodes?: string[]
}>(), {
  panelId: 0,
  token: '',
  accessPassword: '',
  initialPanel: null,
  device: 'pc',
  variant: undefined,
  header: 'page',
  refreshSeconds: 0,
  interactive: true,
  pixelRatio: 0,
  embedded: false,
  extraParams: () => [],
  exportable: true,
  fill: false,
  hideParamCodes: () => []
})

const emit = defineEmits<{
  (e: 'loaded', panel: { id: number; name: string; panelType: string; devices: PanelDevicesConfig }): void
  (e: 'need-password'): void
  (e: 'error', message: string): void
  /** 每张图取数前报出这次用的参数（报表导出要带上与页面一致的筛选） */
  (e: 'item-queried', payload: { key: string; chartId: number; chartType: string; params: ChartParam[]; filters: FilterCondition[] }): void
}>()

const route = useRoute()
const userStore = useUserStore()

const isTokenMode = computed(() => !!props.token)
const loading = ref(false)
const panelName = ref('')
const panelType = ref('pc_dashboard')
const devices = ref<PanelDevicesConfig>(defaultPanelDevices())

/** 按当前端解析主题、配色与卡片样式 */
const appearance = computed(() => resolveDeviceAppearance(devices.value, props.device))
const effectiveVariant = computed(() => props.variant || (props.device === 'screen' ? 'screen' : 'card'))

/** 筛选器角色（面板级） */
const filterRoles = ref<FilterRole[]>([])
const linkageEnabled = ref(true)

/** 门户筛选栏接管了哪些参数编码：这些筛选器不显示控件（取值照常生效） */
const hiddenIds = computed(() => new Set(
  (props.hideParamCodes || []).flatMap(code => filterRoles.value
    .filter(fr => fr.paramCode === code || fr.id === code)
    .map(fr => fr.id))
))

/** 界面上显示的筛选器（取数仍用完整的 filterRoles） */
const visibleFilterRoles = computed(() => filterRoles.value.filter(fr => !hiddenIds.value.has(fr.id)))

interface CanvasItem {
  i: string
  chartId: number
  chartName: string
  chartType: string
  x: number
  y: number
  w: number
  h: number
  bindings: Record<string, string>
  spec?: any | null
}

const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
const skipHints = ref<Map<string, string[]>>(new Map())
const pendingHints = ref<Map<string, string[]>>(new Map())
/** 被忽略的参数（数据集接不住某个筛选）：查询结果带回，卡片上标"未按 X 筛选" */
const ignoredHints = ref<Map<string, string[]>>(new Map())

const gridConfig = computed(() => getPanelGrid(props.device))

const placed = computed(() => {
  const map = new Map<string, { x: number; y: number; w: number; h: number }>()
  for (const item of normalizePanelLayout(canvasItems.value, gridConfig.value.colNum)) map.set(item.i, item)
  return map
})

const areaOf = (itemKey: string) => placed.value.get(itemKey) || { x: 0, y: 0, w: 1, h: 1 }

/** 网格实际用到几行（铺满容器时把高度平分给这些行） */
const gridRows = computed(() => Math.max(1, ...placed.value.size ? [...placed.value.values()].map(a => a.y + a.h) : [1]))

// ---------- 筛选值 ----------

const filterValues = ref<Record<string, any>>({})
const urlFilters = ref<FilterCondition[]>([])

function parseUrlParams() {
  const parsed = parseParamUrlQuery(route.query as Record<string, any>, filterRoles.value)
  filterValues.value = { ...parsed.values }
  urlFilters.value = parsed.legacyFilters
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
}

function resetFilters() {
  filterValues.value = {}
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
  applyFilters()
}

function buildQueryPayload(item: CanvasItem): { params: ChartParam[]; filters: FilterCondition[]; unbound: string[]; specOverride?: string } {
  const filters: FilterCondition[] = [...urlFilters.value]
  const { params, unbound } = buildChartParams(filterRoles.value, filterValues.value, item.bindings)

  // 外部参数（报表筛选器）追加在后面；键相同的以外部为准
  if (props.extraParams?.length) {
    const keys = new Set(props.extraParams.map(p => p.key))
    for (let i = params.length - 1; i >= 0; i--) if (keys.has(params[i]!.key)) params.splice(i, 1)
    params.push(...props.extraParams.map(p => ({ ...p })))
  }

  if (linkageEnabled.value && linkage.value && linkage.value.sourceItem !== item.i) {
    if (linkage.value.role === 'custom') {
      filters.push({ field: linkage.value.field, operator: '=', value: linkage.value.value })
    } else {
      params.push({ key: '__link', role: linkage.value.role, value: linkage.value.value, label: linkage.value.label })
    }
  }

  const drill = drillStates.value.get(item.i)
  for (const crumb of drill?.crumbs ?? []) {
    const range = expandGranularityValue(crumb.granularity, crumb.value)
    filters.push(range
      ? { field: crumb.field, operator: 'between', value: range }
      : { field: crumb.field, operator: '=', value: crumb.value })
  }

  return { params, filters, unbound, specOverride: buildDrillSpecOverride(item, drill) }
}

// ---------- 点击行为（联动 / 下钻 / 跳转 / 查看明细） ----------

const ROLE_LABELS: Record<string, string> = { org: '机构', dept: '科室', time: '时间', doctor: '医生', patient: '患者' }

interface LinkageState { sourceItem: string; role: string; field: string; value: string; label: string }
const linkage = ref<LinkageState | null>(null)

interface DrillState { level: number; crumbs: { field: string; granularity?: string; value: string }[] }
const drillStates = ref<Map<string, DrillState>>(new Map())

const detailDialog = ref<{ chartId: number; chartName: string; params: ChartParam[]; filters: FilterCondition[] } | null>(null)
const detailVisible = ref(false)

function specOf(itemKey: string): any | null {
  const raw = results.value.get(itemKey)?.specJson
  return raw ? JSON.parse(raw) : null
}

function handleChartClick(itemKey: string, payload: { category: string }) {
  if (!props.interactive) return
  const source = canvasItems.value.find(i => i.i === itemKey)
  if (!source?.chartId || !payload.category) return
  const spec = specOf(itemKey)
  const dim = spec?.dimensions?.[0]
  if (!dim?.field) return
  const action = (spec?.click?.action || 'linkage').toLowerCase()

  // 发布令牌通道不支持定义覆盖和明细接口，仅保留联动和跳转
  if (action === 'drill') {
    if (isTokenMode.value) return
    handleDrill(itemKey, spec, payload.category)
    return
  }
  if (action === 'detail') {
    if (isTokenMode.value) return
    openDetail(itemKey, source, spec)
    return
  }
  // TOP N 合并出来的「其他」、维度值为空的「(空)」不是一个真实的取值：拿它当筛选值去联动、下钻，查出来的是空的
  if (payload.category === '其他' || payload.category === '(空)') return
  if (action === 'navigate') {
    handleNavigate(spec, payload.category)
    return
  }
  handleLinkage(itemKey, spec, dim, payload.category)
}

function handleLinkage(itemKey: string, spec: any, dim: any, category: string) {
  const role = ROLE_LABELS[spec?.paramMap?.[dim.field]] ? spec.paramMap[dim.field] : 'custom'
  if (linkage.value && linkage.value.sourceItem === itemKey
      && linkage.value.role === role && linkage.value.field === dim.field && linkage.value.value === category) {
    linkage.value = null
  } else {
    const label = role === 'custom' ? dim.field : (ROLE_LABELS[role] || role)
    linkage.value = { sourceItem: itemKey, role, field: dim.field, value: category, label }
  }
  refreshOthers(itemKey)
}

function handleDrill(itemKey: string, spec: any, category: string) {
  const path = spec?.click?.drillPath || []
  if (path.length < 2) return
  const drill = drillStates.value.get(itemKey) ?? { level: 0, crumbs: [] as DrillState['crumbs'] }
  if (drill.level >= path.length - 1) return
  const cur = path[drill.level]
  drill.crumbs.push({ field: cur.field, granularity: cur.granularity, value: category })
  drill.level += 1
  drillStates.value.set(itemKey, drill)
  renderItem(itemKey)
}

function drillCrumbTags(item: CanvasItem) {
  const drill = drillStates.value.get(item.i)
  return drill ? drill.crumbs.map(c => c.value) : []
}

function drillTo(item: CanvasItem, level: number) {
  const drill = drillStates.value.get(item.i)
  if (!drill) return
  drill.crumbs = drill.crumbs.slice(0, level)
  drill.level = level
  renderItem(item.i)
}

function buildDrillSpecOverride(item: CanvasItem, drill: DrillState | undefined): string | undefined {
  if (!drill || drill.level === 0) return undefined
  const spec = specOf(item.i)
  const path = spec?.click?.drillPath
  if (!path?.length) return undefined
  const levelDef = path[Math.min(drill.level, path.length - 1)]
  if (!levelDef) return undefined
  return JSON.stringify({ ...spec, dimensions: [levelDef], seriesDimension: null })
}

function openDetail(itemKey: string, source: CanvasItem, spec: any) {
  const mappings: Record<string, string> = spec?.click?.detail?.mappings || {}
  const mapField = (f: string) => mappings[f] || f
  const { params } = buildChartParams(filterRoles.value, filterValues.value, source.bindings)
  const filters: FilterCondition[] = urlFilters.value.map(x => ({ ...x, field: mapField(x.field) }))
  const drill = drillStates.value.get(itemKey)
  if (drill) {
    for (const crumb of drill.crumbs) {
      const range = expandGranularityValue(crumb.granularity, crumb.value)
      filters.push(range
        ? { field: mapField(crumb.field), operator: 'between', value: range }
        : { field: mapField(crumb.field), operator: '=', value: crumb.value })
    }
  }
  if (linkage.value && linkage.value.sourceItem !== itemKey) {
    if (linkage.value.role === 'custom') {
      filters.push({ field: mapField(linkage.value.field), operator: '=', value: linkage.value.value })
    } else {
      params.push({ key: '__link', role: linkage.value.role, value: linkage.value.value, label: linkage.value.label })
    }
  }
  detailDialog.value = { chartId: source.chartId, chartName: source.chartName, params, filters }
  detailVisible.value = true
}

function handleNavigate(spec: any, category: string) {
  const nav = spec?.click?.navigate
  if (!nav?.target) return
  const dimField = spec?.dimensions?.[0]?.field
  const roleId = (nav.paramMap || {})[dimField] || (nav.paramMap || {})['*']
  const qs = roleId && category ? `f.${encodeURIComponent(roleId)}=${encodeURIComponent(category)}` : ''
  let url: string
  if (nav.type === 'panel') url = `/panel/preview/${nav.target}${qs ? '?' + qs : ''}`
  else if (nav.type === 'report') url = `/report/view/${nav.target}${qs ? '?' + qs : ''}`
  else url = nav.target + (qs ? (nav.target.includes('?') ? '&' : '?') + qs : '')
  window.open(url, '_blank')
}

function clearLinkage() {
  linkage.value = null
  applyFilters()
}

/**
 * 导出表格卡片：带上当前的筛选、联动、下钻条件，导出的数据与页面上看到的完全一致（受同一个行级数据权限约束）。
 * 发布令牌通道没有登录态，导出接口用不了，所以只在登录态下显示入口
 */
function exportTable(item: CanvasItem, format: TableExportFormat) {
  if (!item.chartId) return
  const { params, filters, specOverride } = buildQueryPayload(item)
  downloadChartTable(item.chartId, format, item.chartName || '表格', { params, filters, specJson: specOverride })
}

const linkageLabel = computed(() => {
  if (!linkage.value) return ''
  const item = canvasItems.value.find(i => i.i === linkage.value!.sourceItem)
  return `${item?.chartName || ''}：${linkage.value.label} = ${linkage.value.value}`
})

const activeParams = computed(() => describeActiveParams(filterRoles.value, filterValues.value))
const filterDrawer = ref(false)

// ---------- 加载与渲染 ----------

let loadSeq = 0

function applyLoadedPanel(data: { id: number; name: string; panelType?: string; configJson?: string; items?: PanelItem[] }) {
  panelName.value = data.name || ''
  panelType.value = data.panelType || 'pc_dashboard'
  const cfg = parsePanelConfig(data.configJson || '{}')
  filterRoles.value = cfg.filterRoles
  linkageEnabled.value = cfg.linkageEnabled
  devices.value = cfg.devices
  parseUrlParams()

  const rawItems = (data.items || []).map((item: PanelItem, index: number) => ({
    i: `item-${item.chartId}-${index}`,
    chartId: item.chartId || 0,
    chartName: item.chartName || '',
    chartType: item.chartType || 'bar',
    layoutJson: item.layoutJson,
    screenLayoutJson: item.screenLayoutJson,
    mobileLayoutJson: item.mobileLayoutJson,
    bindings: parseItemBindings(item.configJson),
    spec: null
  }))
  const { visible } = resolveDeviceItems(rawItems, panelType.value, props.device)
  canvasItems.value = visible.map(v => ({
    i: v.i,
    chartId: v.chartId,
    chartName: v.chartName,
    chartType: v.chartType,
    x: v.x,
    y: v.y,
    w: v.w,
    h: v.h,
    bindings: v.bindings,
    spec: null
  }))
  emit('loaded', { id: data.id, name: panelName.value, panelType: panelType.value, devices: cfg.devices })
}

async function loadPanel() {
  if ((!props.panelId && !props.token) || disposed) return
  const seq = ++loadSeq
  loading.value = true
  try {
    if (props.initialPanel) {
      // 外部已经取到面板数据（门户页、报表引用）：不再重复请求
      applyLoadedPanel(props.initialPanel)
    } else if (props.token) {
      const res = await viewByToken(props.token, props.accessPassword || undefined)
      if (seq !== loadSeq) return
      if (res.code === 0 && res.data?.objectType === 'panel' && res.data.content) {
        applyLoadedPanel({
          ...res.data.content,
          name: res.data.content.name || res.data.title
        })
      } else {
        const msg = res.data?.objectType && res.data.objectType !== 'panel'
          ? '该分享链接不是分析面板'
          : (res.message || '加载发布内容失败')
        emit('error', msg)
        return
      }
    } else {
      const res = await getPanelDetail(props.panelId)
      if (seq !== loadSeq) return
      if (res.code === 0 && res.data) {
        applyLoadedPanel(res.data)
      } else {
        const msg = res.message || '加载面板失败'
        ElMessage.error(msg)
        emit('error', msg)
        return
      }
    }
    await nextTick()
    if (seq === loadSeq) loading.value = false
    await renderItemsBatched(canvasItems.value.map(i => i.i))
  } catch (e: any) {
    if (seq !== loadSeq) return
    const status = e?.response?.status
    const data = e?.response?.data
    if (props.token && status === 401 && data?.needPassword) {
      emit('need-password')
      return
    }
    const msg = data?.message || '加载面板失败'
    if (!props.token) ElMessage.error(msg)
    emit('error', msg)
  } finally {
    if (seq === loadSeq) loading.value = false
  }
}

async function renderItem(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (!item?.chartId) return
  await nextTick()

  const { params, filters, unbound, specOverride } = buildQueryPayload(item)
  skipHints.value.set(itemKey, unbound.length > 0 ? [`筛选器未绑定字段：${unbound.join('、')}，对该图表不生效`] : [])
  pendingHints.value.delete(itemKey)
  ignoredHints.value.delete(itemKey)
  emit('item-queried', { key: itemKey, chartId: item.chartId, chartType: item.chartType, params, filters })

  try {
    const res = props.token
      ? await queryByToken(props.token, item.chartId, filters, props.accessPassword || undefined, params)
      : await queryChart(item.chartId, { params, filters, specJson: specOverride, skipCache: true })
    if (!canvasItems.value.includes(item)) return
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        pendingHints.value.set(itemKey, res.data.pendingParams)
        results.value.delete(itemKey)
        return
      }
      // 数据集接不住某个参数时服务端会给说明：卡片上标"未按 X 筛选"，别让没生效看着像生效了
      if (res.data.ignoredParams?.length) ignoredHints.value.set(itemKey, res.data.ignoredParams)
      results.value.set(itemKey, res.data)
      const specJson = res.data.specJson
      item.spec = specJson ? JSON.parse(specJson) : null
    }
  } catch (e) {
    console.error(e)
  }
}

/** 限流并发拉取各图表数据（一次最多 4 个），既避免 16 张图串行等待，也不瞬时打满业务库连接池 */
async function renderItemsBatched(keys: string[], concurrency = 4) {
  let idx = 0
  const workers = Array.from({ length: Math.min(concurrency, keys.length) }, async () => {
    while (idx < keys.length && !disposed) {
      const key = keys[idx++]
      await renderItem(key)
    }
  })
  await Promise.all(workers)
}

async function applyFilters() {
  await renderItemsBatched(canvasItems.value.map(i => i.i))
}

function refreshOthers(sourceKey: string) {
  for (const item of canvasItems.value) {
    if (item.i !== sourceKey) renderItem(item.i)
  }
}

// ---------- 生命周期 ----------

let refreshTimer: any = null

function setupRefresh() {
  if (refreshTimer) clearInterval(refreshTimer)
  refreshTimer = null
  const sec = Number(props.refreshSeconds) || 0
  if (sec > 0) {
    refreshTimer = setInterval(() => {
      if (!document.hidden) for (const item of canvasItems.value) renderItem(item.i)
    }, Math.max(sec, 10) * 1000)
  }
}

watch(() => props.refreshSeconds, setupRefresh, { immediate: true })

let disposed = false

onMounted(loadPanel)

onBeforeUnmount(() => {
  disposed = true
  if (refreshTimer) clearInterval(refreshTimer)
  results.value.clear()
})

watch(() => route.query, async () => {
  await nextTick()
  if (disposed) return
  if (props.embedded) {
    // 门户里的面板：地址参数变了（门户筛选栏写地址）→ 重新解析取值并重查所有图，不整页重载
    if (canvasItems.value.length) {
      urlFilters.value = []
      parseUrlParams()
      await renderItemsBatched(canvasItems.value.map(i => i.i))
    }
    return
  }
  const routeId = route.params.id
  if (routeId !== undefined && props.panelId && String(routeId) !== String(props.panelId)) return
  urlFilters.value = []
  filterValues.value = {}
  loadPanel()
})

watch([() => props.panelId, () => props.token, () => props.accessPassword, () => props.initialPanel], () => {
  results.value = new Map()
  skipHints.value = new Map()
  pendingHints.value = new Map()
  ignoredHints.value = new Map()
  drillStates.value = new Map()
  linkage.value = null
  loadPanel()
})

// 报表筛选器的取值变了（嵌入报表时面板自己没有筛选栏）：所有图按新参数重查。
// 按内容比较：父组件每次重算都会给一个新数组，取值没变就不该重查
watch(() => JSON.stringify(props.extraParams || []), (next, prev) => {
  if (next !== prev && canvasItems.value.length) applyFilters()
})

defineExpose({
  reload: loadPanel,
  refresh: applyFilters,
  panelName,
  loading,
  devices,
  appearance,
  filterRoles,
  filterValues
})
</script>

<template>
  <div
    class="panel-viewer"
    :class="[`is-${device}`, { 'is-dark': appearance.dark, 'is-embedded': embedded, 'is-fill': fill }]"
    :style="!embedded ? { background: appearance.background } : undefined"
  >
    <!-- 电脑端头部：标题 + 参数筛选栏 + 生效参数 + 联动状态 -->
    <div v-if="header === 'page'" class="pv-header">
      <div class="pv-title">
        <slot name="title-prefix" />
        <h2>{{ panelName }}</h2>
        <div class="pv-actions"><slot name="actions" /></div>
      </div>
      <div class="filter-bar">
        <ParamFilterBar v-model="filterValues" :roles="visibleFilterRoles" @apply="applyFilters">
          <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
        </ParamFilterBar>
      </div>
      <div v-if="activeParams.length" class="active-params">
        <el-tag v-for="p in activeParams" :key="p.id" size="small" type="info" effect="plain" class="param-tag">
          {{ p.label }}：{{ p.text }}
        </el-tag>
      </div>
      <div v-if="linkage" class="linkage-bar">
        <el-tag closable type="warning" @close="clearLinkage">
          <el-icon><Connection /></el-icon>
          联动筛选：{{ linkageLabel }}
        </el-tag>
      </div>
    </div>

    <!-- 手机端头部：精简顶栏，筛选收进底部抽屉 -->
    <div v-else-if="header === 'mobile'" class="pv-m-header">
      <div class="m-bar">
        <slot name="title-prefix" />
        <span class="m-title">{{ panelName }}</span>
        <button v-if="visibleFilterRoles.length" type="button" class="m-btn" @click="filterDrawer = true">
          <el-icon><Filter /></el-icon>
          <span>筛选</span>
          <span v-if="activeParams.length" class="m-count">{{ activeParams.length }}</span>
        </button>
        <button type="button" class="m-btn" title="刷新" @click="applyFilters">
          <el-icon><Refresh /></el-icon>
        </button>
        <slot name="actions" />
      </div>
      <div v-if="activeParams.length || linkage" class="m-tags">
        <template v-if="visibleFilterRoles.length">
          <el-tag v-for="p in activeParams" :key="p.id" size="small" type="info" effect="plain" class="m-tag"
                  @click="filterDrawer = true">{{ p.label }}：{{ p.text }}</el-tag>
        </template>
        <el-tag v-if="linkage" size="small" type="warning" closable class="m-tag" @close="clearLinkage">
          联动：{{ linkageLabel }}
        </el-tag>
      </div>
    </div>

    <!-- 网格：按当前端设计好的位置排布 -->
    <div
      class="pv-grid"
      v-loading="loading"
      :element-loading-background="appearance.dark ? 'rgba(8, 18, 38, 0.72)' : 'rgba(255, 255, 255, 0.8)'"
    >
      <el-empty v-if="canvasItems.length === 0 && !loading" description="面板暂无图表" />
      <div v-else-if="canvasItems.length" class="grid" :style="{ ...panelGridVars(gridConfig), '--rows': String(gridRows) }">
        <PanelCard
          v-for="item in canvasItems"
          :key="item.i"
          class="grid-item"
          :style="gridAreaStyle(areaOf(item.i))"
          :variant="effectiveVariant"
          :dark="appearance.dark"
          :palette="appearance.colors"
          :accent="appearance.accent"
          :card-style="appearance.cardStyle"
          :pixel-ratio="pixelRatio"
          :title="item.chartName"
          :chart-type="item.chartType"
          :chart-id="item.chartId"
          :exportable="exportable && !isTokenMode"
          :result="results.get(item.i) || null"
          :spec="item.spec"
          :pending="pendingHints.get(item.i) || []"
          :hints="[...(skipHints.get(item.i) || []), ...(ignoredHints.get(item.i) || [])]"
          @chart-click="(p: any) => handleChartClick(item.i, p)"
          @export="(f: TableExportFormat) => exportTable(item, f)"
        >
          <template v-if="drillCrumbTags(item).length" #header-extra>
            <div class="drill-crumbs">
              <el-tag size="small" effect="plain" class="crumb" @click="drillTo(item, 0)">全部</el-tag>
              <el-tag v-for="(c, ci) in drillCrumbTags(item)" :key="ci" size="small" type="info" class="crumb"
                      :effect="ci === drillCrumbTags(item).length - 1 ? 'dark' : 'plain'"
                      @click="drillTo(item, ci + 1)">{{ c }}</el-tag>
            </div>
          </template>
        </PanelCard>
      </div>
    </div>

    <!-- 手机端筛选抽屉 -->
    <el-drawer v-if="header === 'mobile'" v-model="filterDrawer" direction="btt" size="auto" class="m-filter-drawer">
      <template #header><span class="m-drawer-title">筛选条件</span></template>
      <ParamFilterBar v-model="filterValues" :roles="visibleFilterRoles" stacked @apply="applyFilters" />
      <template #footer>
        <div class="m-drawer-footer">
          <el-button @click="resetFilters">重置</el-button>
          <el-button type="primary" @click="filterDrawer = false">完成</el-button>
        </div>
      </template>
    </el-drawer>

    <!-- 查看明细（阶段6） -->
    <ChartDetailDialog
      v-if="detailDialog"
      v-model="detailVisible"
      :chart-id="detailDialog.chartId"
      :chart-name="detailDialog.chartName"
      :params="detailDialog.params"
      :filters="detailDialog.filters"
    />
  </div>
</template>

<style scoped>
.panel-viewer { min-height: 100vh; }
.panel-viewer.is-embedded { min-height: 0; background: transparent; }

/* 电脑端头部 */
.pv-header {
  background: #fff; padding: 14px 20px; margin-bottom: 12px;
  border-radius: 4px;
}
.panel-viewer.is-dark .pv-header {
  background: #1e293b; color: #f1f5f9; border-bottom: 1px solid #334155;
}
.pv-title { display: flex; align-items: center; gap: 10px; margin-bottom: 10px; min-width: 0; }
.pv-actions { margin-left: auto; flex-shrink: 0; display: flex; align-items: center; gap: 8px; }
.pv-title h2 { margin: 0; font-size: 18px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.filter-bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
.active-params { margin-top: 8px; display: flex; flex-wrap: wrap; gap: 6px; }
.param-tag { max-width: 320px; overflow: hidden; text-overflow: ellipsis; }
.linkage-bar { margin-top: 8px; }

.pv-grid { padding: 0 12px 12px; }
.is-screen .pv-grid, .is-embedded .pv-grid { padding: 0; }
.is-mobile .pv-grid { padding: 8px 8px calc(12px + env(safe-area-inset-bottom, 0px)); }
.grid {
  display: grid;
  grid-template-columns: repeat(var(--cols), 1fr);
  grid-auto-rows: var(--row-h);
  gap: var(--gap-y) var(--gap-x);
  padding: var(--gap-y) var(--gap-x);
}
.grid-item { min-width: 0; }
/* 报表里：不按固定行高，把元素框的高度平分给各行 */
.panel-viewer.is-fill { height: 100%; min-height: 0; }
.is-fill .pv-grid { height: 100%; }
.is-fill .grid {
  height: 100%; box-sizing: border-box;
  grid-template-rows: repeat(var(--rows), minmax(0, 1fr));
}
.drill-crumbs { display: flex; flex-wrap: wrap; gap: 4px; margin-top: 6px; }
.drill-crumbs .crumb { cursor: pointer; }

/* 手机端头部 */
.pv-m-header {
  position: sticky; top: 0; z-index: 20;
  background: #fff; border-bottom: 1px solid #ebeef5;
}
.panel-viewer.is-dark .pv-m-header {
  background: #1e293b; border-bottom-color: #334155;
}
.panel-viewer.is-dark .m-title,
.panel-viewer.is-dark .m-btn { color: #f1f5f9; }
.m-bar {
  display: flex; align-items: center; gap: 8px;
  height: 44px; padding: 0 10px;
}
.m-title {
  flex: 1; min-width: 0;
  font-size: 16px; font-weight: 600; color: #303133;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.m-btn {
  flex-shrink: 0;
  display: inline-flex; align-items: center; gap: 3px;
  height: 32px; min-width: 32px; padding: 0 6px;
  border: 0; border-radius: 4px; background: transparent;
  color: #606266; font-size: 13px; cursor: pointer;
}
.m-btn:active { background: #f0f2f5; }
.m-count {
  display: inline-flex; align-items: center; justify-content: center;
  min-width: 16px; height: 16px; padding: 0 4px; border-radius: 8px;
  background: #409eff; color: #fff; font-size: 11px; line-height: 1;
}
.m-tags {
  display: flex; gap: 6px;
  padding: 0 10px 8px;
  overflow-x: auto; white-space: nowrap;
  scrollbar-width: none;
}
.m-tags::-webkit-scrollbar { display: none; }
.m-tag { max-width: 240px; cursor: pointer; }

/* 手机端筛选抽屉 */
.m-drawer-title { font-size: 15px; font-weight: 600; }
.m-drawer-footer { display: flex; gap: 12px; }
.m-drawer-footer .el-button { flex: 1; }
:deep(.m-filter-drawer) { max-height: 80vh; }
:deep(.m-filter-drawer .el-drawer__body) {
  padding: 12px 16px;
  overflow-y: auto;
}
</style>
