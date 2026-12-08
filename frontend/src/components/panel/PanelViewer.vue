<script setup lang="ts">
/**
 * 面板展示组件：电脑预览页、手机面板页共用（门户、大屏后续也换成它）。
 * 负责：加载面板、筛选角色与 URL 参数、按布局渲染、点击联动 / 下钻 / 查看明细、定时刷新。
 * 页面只管"外壳"：头部样式（page 电脑 / mobile 手机 / none 不要）、返回按钮、额外按钮。
 */
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { RefreshRight, Refresh, Filter, Connection } from '@element-plus/icons-vue'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem, type FilterRole } from '@/api/panel'
import { queryChart, type ChartQueryResult, type ChartParam, type FilterCondition } from '@/api/chart'
import PanelCard from '@/components/panel/PanelCard.vue'
import {
  getPanelGrid, normalizePanelLayout, gridAreaStyle, panelGridVars, resolveDeviceItems, type PanelDevice
} from '@/components/panel/panelLayout'
import ChartDetailDialog from '@/components/chart/ChartDetailDialog.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults, describeActiveParams, expandGranularityValue } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

const props = withDefaults(defineProps<{
  panelId: number
  /** 展示端：决定网格列数和布局来源（电脑用面板自己的布局，手机按电脑布局派生） */
  device?: PanelDevice
  /** 头部：page 电脑页的白色头部（标题 + 筛选栏）；mobile 手机精简顶栏（筛选收进抽屉）；none 不要头部 */
  header?: 'page' | 'mobile' | 'none'
  /** 自动刷新间隔（秒），0 = 不刷新 */
  refreshSeconds?: number
  /** 点击交互（联动 / 下钻 / 查看明细） */
  interactive?: boolean
}>(), {
  device: 'pc',
  header: 'page',
  refreshSeconds: 0,
  interactive: true
})

const emit = defineEmits<{
  (e: 'loaded', panel: { id: number; name: string; panelType: string }): void
  (e: 'error', message: string): void
}>()

const route = useRoute()
const userStore = useUserStore()

const loading = ref(false)
const panelName = ref('')
const panelType = ref('pc_dashboard')

/** 筛选器角色（面板级） */
const filterRoles = ref<FilterRole[]>([])
const linkageEnabled = ref(true)

/** 画布项（含 v2 绑定） */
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
  /** 该图表 v2 定义（联动取行维度字段用） */
  spec?: any | null
}

const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
const skipHints = ref<Map<string, string[]>>(new Map())
/** 必填参数没给值时服务端不执行查询（pendingParams），按图表提示"请选择" */
const pendingHints = ref<Map<string, string[]>>(new Map())

/** 网格参数与面板编辑器共用同一份（列数、行高、间距） */
const gridConfig = computed(() => getPanelGrid(props.device))

/**
 * 每个图表在页面上的位置：按当前展示端自己的布局定位（整理规则与编辑器加载时完全相同），
 * 所以展示页看到的就是编辑器里排的样子
 */
const placed = computed(() => {
  const map = new Map<string, { x: number; y: number; w: number; h: number }>()
  for (const item of normalizePanelLayout(canvasItems.value, gridConfig.value.colNum)) map.set(item.i, item)
  return map
})

const areaOf = (itemKey: string) => placed.value.get(itemKey) || { x: 0, y: 0, w: 1, h: 1 }

// ---------- 筛选值（阶段5 参数统一：服务端解析，页面只收集值） ----------

const filterValues = ref<Record<string, any>>({})

/** URL 参数：?f.<roleId>=value（阶段5 参数）；兼容旧 filter_<field>_<op>（继续按字段筛选传给服务端） */
const urlFilters = ref<FilterCondition[]>([])

function parseUrlParams() {
  const parsed = parseParamUrlQuery(route.query as Record<string, any>, filterRoles.value)
  filterValues.value = { ...parsed.values }
  urlFilters.value = parsed.legacyFilters
  // 默认值预填（当前用户机构/本月/固定值），服务端会按同一套来源兜底
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
}

/** 手机端"重置"：清空筛选，回到默认值 */
function resetFilters() {
  filterValues.value = {}
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
  applyFilters()
}

/** 组装某图表的查询载荷：参数（按角色，含联动）+ 旧字段筛选 + 下钻筛选 + 定义覆盖 */
function buildQueryPayload(item: CanvasItem): { params: ChartParam[]; filters: FilterCondition[]; unbound: string[]; specOverride?: string } {
  const filters: FilterCondition[] = [...urlFilters.value]
  const { params, unbound } = buildChartParams(filterRoles.value, filterValues.value, item.bindings)

  // 点击联动（阶段6：按角色 → params，跨数据集生效；自定义角色退回字段筛选，兼容旧面板）
  if (linkageEnabled.value && linkage.value && linkage.value.sourceItem !== item.i) {
    if (linkage.value.role === 'custom') {
      filters.push({ field: linkage.value.field, operator: '=', value: linkage.value.value })
    } else {
      params.push({ key: '__link', role: linkage.value.role, value: linkage.value.value, label: linkage.value.label })
    }
  }

  // 下钻：上层类目值作为筛选（日期粒度展开成当期区间）
  const drill = drillStates.value.get(item.i)
  for (const crumb of drill?.crumbs ?? []) {
    const range = expandGranularityValue(crumb.granularity, crumb.value)
    filters.push(range
      ? { field: crumb.field, operator: 'between', value: range }
      : { field: crumb.field, operator: '=', value: crumb.value })
  }

  return { params, filters, unbound, specOverride: buildDrillSpecOverride(item, drill) }
}

// ---------- 点击行为（阶段6：联动按角色 / 下钻 / 跳转 / 查看明细） ----------

const ROLE_LABELS: Record<string, string> = { org: '机构', dept: '科室', time: '时间', doctor: '医生', patient: '患者' }

interface LinkageState { sourceItem: string; role: string; field: string; value: string; label: string }
const linkage = ref<LinkageState | null>(null)

/** 下钻状态（每图表）：level=当前层（0=路径首级），crumbs=上层类目值（作为筛选） */
interface DrillState { level: number; crumbs: { field: string; granularity?: string; value: string }[] }
const drillStates = ref<Map<string, DrillState>>(new Map())

/** 查看明细弹窗 */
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

  if (action === 'drill') {
    handleDrill(itemKey, spec, payload.category)
    return
  }
  if (action === 'detail') {
    openDetail(itemKey, source, spec)
    return
  }
  if (action === 'navigate') {
    handleNavigate(spec, payload.category)
    return
  }
  handleLinkage(itemKey, spec, dim, payload.category)
}

/** 联动：维度字段 → 数据集角色映射（查询结果带回）→ 按角色筛选其他图表（跨数据集）；映射不上退回字段名筛选 */
function handleLinkage(itemKey: string, spec: any, dim: any, category: string) {
  const role = ROLE_LABELS[spec?.paramMap?.[dim.field]] ? spec.paramMap[dim.field] : 'custom'
  if (linkage.value && linkage.value.sourceItem === itemKey
      && linkage.value.role === role && linkage.value.field === dim.field && linkage.value.value === category) {
    linkage.value = null // 再次点击取消
  } else {
    const label = role === 'custom' ? dim.field : (ROLE_LABELS[role] || role)
    linkage.value = { sourceItem: itemKey, role, field: dim.field, value: category, label }
  }
  refreshOthers(itemKey)
}

/** 下钻：沿配置的路径换到下一级，上层类目值成为筛选；面包屑可回退 */
function handleDrill(itemKey: string, spec: any, category: string) {
  const path = spec?.click?.drillPath || []
  if (path.length < 2) return
  const drill = drillStates.value.get(itemKey) ?? { level: 0, crumbs: [] as DrillState['crumbs'] }
  if (drill.level >= path.length - 1) return // 已是最细一级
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

/** 回退到某层（0=全部） */
function drillTo(item: CanvasItem, level: number) {
  const drill = drillStates.value.get(item.i)
  if (!drill) return
  drill.crumbs = drill.crumbs.slice(0, level)
  drill.level = level
  renderItem(item.i)
}

/** 下钻的定义覆盖：行维度换成路径的下一级（字段白名单与行级权限在服务端照常生效） */
function buildDrillSpecOverride(item: CanvasItem, drill: DrillState | undefined): string | undefined {
  if (!drill || drill.level === 0) return undefined
  const spec = specOf(item.i)
  const path = spec?.click?.drillPath
  if (!path?.length) return undefined
  const levelDef = path[Math.min(drill.level, path.length - 1)]
  if (!levelDef) return undefined
  return JSON.stringify({ ...spec, dimensions: [levelDef], seriesDimension: null })
}

/** 查看明细：当前全部参数 + 筛选（按"图表字段 → 明细字段"映射换算） */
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

/** 跳转：按映射把类目值带成目标页的 URL 参数 */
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

const linkageLabel = computed(() => {
  if (!linkage.value) return ''
  const item = canvasItems.value.find(i => i.i === linkage.value!.sourceItem)
  return `${item?.chartName || ''}：${linkage.value.label} = ${linkage.value.value}`
})

/** 当前生效的参数（筛选标签） */
const activeParams = computed(() => describeActiveParams(filterRoles.value, filterValues.value))

/** 手机端筛选抽屉 */
const filterDrawer = ref(false)

// ---------- 加载与渲染 ----------

/** 每次加载面板的序号：连续切换时只认最后一次的结果 */
let loadSeq = 0

async function loadPanel() {
  if (!props.panelId || disposed) return
  const seq = ++loadSeq
  loading.value = true
  try {
    const res = await getPanelDetail(props.panelId)
    if (seq !== loadSeq) return
    if (res.code === 0 && res.data) {
      panelName.value = res.data.name
      panelType.value = res.data.panelType
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      linkageEnabled.value = cfg.linkageEnabled
      parseUrlParams()

      // 按当前端解析三端独立布局（无独立布局时自动派生；该端隐藏的图表直接过滤、不发查询）
      const rawItems = res.data.items.map((item: PanelItem, index: number) => ({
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
      const { visible } = resolveDeviceItems(rawItems, res.data.panelType, props.device)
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
      emit('loaded', { id: res.data.id, name: res.data.name, panelType: res.data.panelType })
      await nextTick()
      for (const item of canvasItems.value) {
        await renderItem(item.i)
      }
    } else {
      ElMessage.error(res.message || '加载面板失败')
      emit('error', res.message || '加载面板失败')
    }
  } catch (e) {
    console.error(e)
    if (seq === loadSeq) ElMessage.error('加载面板失败')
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

  try {
    const res = await queryChart(item.chartId, { params, filters, specJson: specOverride, skipCache: true })
    // 等待期间面板已经重新加载（切换了面板或改了 URL 参数）：丢弃这次的结果
    if (!canvasItems.value.includes(item)) return
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        // 必填参数缺失：服务端没有执行查询，显示"请选择"而不是全量数据
        pendingHints.value.set(itemKey, res.data.pendingParams)
        results.value.delete(itemKey)
        return
      }
      results.value.set(itemKey, res.data)
      const specJson = res.data.specJson
      item.spec = specJson ? JSON.parse(specJson) : null
    }
  } catch (e) {
    console.error(e)
  }
}

async function applyFilters() {
  for (const item of canvasItems.value) {
    await renderItem(item.i)
  }
}

function refreshOthers(sourceKey: string) {
  for (const item of canvasItems.value) {
    if (item.i !== sourceKey) renderItem(item.i)
  }
}

// ---------- 生命周期 ----------

/** 定时刷新：页面在后台（切到别的标签页）时跳过，回到前台后的下一次再刷 */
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

/** 组件已卸载：离开页面时路由参数会先变，不要再发起加载 */
let disposed = false

onMounted(loadPanel)

onBeforeUnmount(() => {
  disposed = true
  if (refreshTimer) clearInterval(refreshTimer)
  results.value.clear()
})

// URL 参数变了（带参数跳转过来）：按新参数重新加载
watch(() => route.query, async () => {
  const routeId = route.params.id
  // 路由带编号时，编号已经换成了别的页面的：说明正在离开本页面
  if (routeId !== undefined && String(routeId) !== String(props.panelId)) return
  await nextTick()
  if (disposed) return
  urlFilters.value = []
  filterValues.value = {}
  loadPanel()
})

// 换了面板（同一个页面实例里从 /m/panel/1 跳到 /m/panel/2）：状态清空重新加载
watch(() => props.panelId, () => {
  results.value = new Map()
  skipHints.value = new Map()
  pendingHints.value = new Map()
  drillStates.value = new Map()
  linkage.value = null
  loadPanel()
})

defineExpose({
  /** 重新加载面板（含面板定义） */
  reload: loadPanel,
  /** 按当前筛选重新取数 */
  refresh: applyFilters,
  panelName,
  loading,
  filterRoles,
  filterValues
})
</script>

<template>
  <div class="panel-viewer" :class="`is-${device}`">
    <!-- 电脑端头部：标题 + 参数筛选栏 + 生效参数 + 联动状态 -->
    <div v-if="header === 'page'" class="pv-header">
      <div class="pv-title">
        <slot name="title-prefix" />
        <h2>{{ panelName }}</h2>
        <div class="pv-actions"><slot name="actions" /></div>
      </div>
      <div class="filter-bar">
        <ParamFilterBar v-model="filterValues" :roles="filterRoles" @apply="applyFilters">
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
        <button v-if="filterRoles.length" type="button" class="m-btn" @click="filterDrawer = true">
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
        <template v-if="filterRoles.length">
          <el-tag v-for="p in activeParams" :key="p.id" size="small" type="info" effect="plain" class="m-tag"
                  @click="filterDrawer = true">{{ p.label }}：{{ p.text }}</el-tag>
        </template>
        <el-tag v-if="linkage" size="small" type="warning" closable class="m-tag" @close="clearLinkage">
          联动：{{ linkageLabel }}
        </el-tag>
      </div>
    </div>

    <!-- 网格：按设计时的位置排布，卡片与图表编辑器/面板编辑器用的是同一个组件 -->
    <div class="pv-grid" v-loading="loading">
      <el-empty v-if="canvasItems.length === 0" description="面板暂无图表" />
      <div v-else class="grid" :style="panelGridVars(gridConfig)">
        <PanelCard
          v-for="item in canvasItems"
          :key="item.i"
          class="grid-item"
          :style="gridAreaStyle(areaOf(item.i))"
          :title="item.chartName"
          :chart-type="item.chartType"
          :result="results.get(item.i) || null"
          :spec="item.spec"
          :pending="pendingHints.get(item.i) || []"
          :hints="skipHints.get(item.i) || []"
          @chart-click="(p: any) => handleChartClick(item.i, p)"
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
      <ParamFilterBar v-model="filterValues" :roles="filterRoles" stacked @apply="applyFilters" />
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
.panel-viewer { min-height: 60vh; }
.panel-viewer.is-mobile { min-height: 100vh; background: #f5f6f8; }

/* 电脑端头部 */
.pv-header {
  background: #fff; padding: 14px 20px; margin-bottom: 12px;
  border-radius: 4px;
}
.pv-title { display: flex; align-items: center; gap: 10px; margin-bottom: 10px; min-width: 0; }
.pv-actions { margin-left: auto; flex-shrink: 0; display: flex; align-items: center; gap: 8px; }
.pv-title h2 { margin: 0; font-size: 18px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.filter-bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
.active-params { margin-top: 8px; display: flex; flex-wrap: wrap; gap: 6px; }
.param-tag { max-width: 320px; overflow: hidden; text-overflow: ellipsis; }
.linkage-bar { margin-top: 8px; }

.pv-grid { padding: 0 12px 12px; }
.is-mobile .pv-grid { padding: 8px 8px calc(12px + env(safe-area-inset-bottom, 0px)); }
.grid {
  display: grid;
  grid-template-columns: repeat(var(--cols), 1fr);
  grid-auto-rows: var(--row-h);
  gap: var(--gap-y) var(--gap-x);
  /* 与面板编辑器的网格组件同一算法：四周各留一个间距，列宽 = (容器宽 − (列数+1)×间距) / 列数 */
  padding: var(--gap-y) var(--gap-x);
}
.grid-item { min-width: 0; }
.drill-crumbs { display: flex; flex-wrap: wrap; gap: 4px; margin-top: 6px; }
.drill-crumbs .crumb { cursor: pointer; }

/* 手机端头部 */
.pv-m-header {
  position: sticky; top: 0; z-index: 20;
  background: #fff; border-bottom: 1px solid #ebeef5;
}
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
