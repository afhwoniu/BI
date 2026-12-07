<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { RefreshRight, Connection } from '@element-plus/icons-vue'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem, type FilterRole } from '@/api/panel'
import { queryChart, type ChartQueryResult, type ChartParam, type FilterCondition } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import ChartDetailDialog from '@/components/chart/ChartDetailDialog.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults, describeActiveParams, expandGranularityValue } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

const route = useRoute()
const userStore = useUserStore()
const panelId = Number(route.params.id)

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
const chartEls = new Map<string, HTMLElement>()
const containerRefs = ref<Map<string, HTMLElement>>(new Map())

const gridConfig = computed(() => {
  switch (panelType.value) {
    case 'big_screen': return { colNum: 24, rowHeight: 20, margin: [8, 8] as [number, number] }
    case 'mobile': return { colNum: 4, rowHeight: 40, margin: [8, 8] as [number, number] }
    default: return { colNum: 12, rowHeight: 30, margin: [10, 10] as [number, number] }
  }
})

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

// ---------- 加载与渲染 ----------

async function loadPanel() {
  loading.value = true
  try {
    const res = await getPanelDetail(panelId)
    if (res.code === 0 && res.data) {
      panelName.value = res.data.name
      panelType.value = res.data.panelType
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      linkageEnabled.value = cfg.linkageEnabled
      parseUrlParams()

      canvasItems.value = res.data.items.map((item: PanelItem, index: number) => {
        const layout = JSON.parse(item.layoutJson || '{}')
        return {
          i: `item-${item.chartId}-${index}`,
          chartId: item.chartId || 0,
          chartName: item.chartName || '',
          chartType: item.chartType || 'bar',
          x: layout.x || 0,
          y: layout.y || (index * 4),
          w: layout.w || 6,
          h: layout.h || 8,
          bindings: parseItemBindings(item.configJson),
          spec: null
        }
      })
      await nextTick()
      for (const item of canvasItems.value) {
        await renderItem(item.i)
      }
    } else {
      ElMessage.error(res.message || '加载面板失败')
    }
  } catch (e) {
    console.error(e)
    ElMessage.error('加载面板失败')
  } finally {
    loading.value = false
  }
}

function setContainerRef(itemKey: string) {
  return (el: any) => {
    if (el) containerRefs.value.set(itemKey, el as HTMLElement)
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

let resizeObserver: ResizeObserver | null = null

onMounted(async () => {
  await loadPanel()
  await nextTick()
  resizeObserver = new ResizeObserver(() => {
    // ChartRenderer 内部已自带 ResizeObserver；此处无需处理
  })
})

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  results.value.clear()
  containerRefs.value.clear()
  chartEls.clear()
})

watch(() => route.query, () => {
  if (route.params.id) {
    urlFilters.value = []
    filterValues.value = {}
    loadPanel()
  }
})
</script>

<template>
  <div class="panel-preview">
    <!-- 顶部：标题 + 参数筛选栏 + 联动状态 -->
    <div class="preview-header">
      <h2>{{ panelName }}</h2>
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

    <!-- 网格 -->
    <div class="preview-grid" v-loading="loading">
      <el-empty v-if="canvasItems.length === 0" description="面板暂无图表" />
      <div
        v-else
        class="grid"
        :style="{
          '--cols': gridConfig.colNum,
          '--row-h': gridConfig.rowHeight + 'px'
        }"
      >
        <el-card
          v-for="item in canvasItems"
          :key="item.i"
          :ref="setContainerRef(item.i)"
          class="grid-item"
          :style="{
            gridColumn: `span ${Math.min(item.w, gridConfig.colNum)}`,
            gridRow: `span ${item.h}`,
            minHeight: `calc(${item.h} * var(--row-h))`
          }"
        >
          <template #header>
            <div class="item-head">
              <span class="item-title">{{ item.chartName }}</span>
              <span v-if="pendingHints.get(item.i)?.length" class="item-pending">
                请选择：{{ pendingHints.get(item.i)!.join('、') }}
              </span>
              <span v-else-if="skipHints.get(item.i)?.length" class="item-hint">
                {{ skipHints.get(item.i)![0] }}
              </span>
            </div>
            <div v-if="drillCrumbTags(item).length" class="drill-crumbs">
              <el-tag size="small" effect="plain" class="crumb" @click="drillTo(item, 0)">全部</el-tag>
              <el-tag v-for="(c, ci) in drillCrumbTags(item)" :key="ci" size="small" type="info" class="crumb"
                      :effect="ci === drillCrumbTags(item).length - 1 ? 'dark' : 'plain'"
                      @click="drillTo(item, ci + 1)">{{ c }}</el-tag>
            </div>
          </template>
          <div v-if="pendingHints.get(item.i)?.length" class="pending-box">
            <el-empty :image-size="60" :description="`请选择${pendingHints.get(item.i)!.join('、')}后再查看`" />
          </div>
          <ChartRenderer
            v-else
            :type="item.chartType"
            :result="results.get(item.i) || null"
            :spec="item.spec"
            :height="Math.max(200, item.h * gridConfig.rowHeight - 60)"
            @chart-click="(p: any) => handleChartClick(item.i, p)"
          />
        </el-card>
      </div>
    </div>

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
.panel-preview { min-height: 100vh; background: #f0f2f5; }
.preview-header {
  background: #fff; padding: 14px 20px; margin-bottom: 12px;
  border-radius: 4px;
}
.preview-header h2 { margin: 0 0 10px 0; font-size: 18px; }
.filter-bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
.active-params { margin-top: 8px; display: flex; flex-wrap: wrap; gap: 6px; }
.param-tag { max-width: 320px; overflow: hidden; text-overflow: ellipsis; }
.linkage-bar { margin-top: 8px; }
.preview-grid { padding: 0 12px 12px; }
.grid {
  display: grid;
  grid-template-columns: repeat(var(--cols), 1fr);
  grid-auto-rows: var(--row-h);
  gap: 10px;
}
.grid-item { overflow: hidden; }
.grid-item :deep(.el-card__body) { padding: 10px; height: calc(100% - 0px); display: flex; flex-direction: column; }
.grid-item :deep(.el-card__header) { padding: 8px 12px; }
.item-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; }
.item-title { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.item-hint { font-size: 11px; color: #e6a23c; }
.item-pending { font-size: 12px; color: #e6a23c; font-weight: 600; }
.pending-box { flex: 1; display: flex; align-items: center; justify-content: center; }
.grid-item :deep(.chart-renderer) { flex: 1; }
.drill-crumbs { display: flex; flex-wrap: wrap; gap: 4px; margin-top: 6px; }
.drill-crumbs .crumb { cursor: pointer; }
</style>
