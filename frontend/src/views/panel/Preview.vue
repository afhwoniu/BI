<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { RefreshRight, Connection } from '@element-plus/icons-vue'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem, type FilterRole } from '@/api/panel'
import { queryChart, type ChartQueryResult, type ChartParam, type FilterCondition } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults, describeActiveParams } from '@/utils/chartParams'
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

/** 组装某图表的查询载荷：参数（按角色）+ 旧字段筛选 + 联动筛选 */
function buildQueryPayload(item: CanvasItem): { params: ChartParam[]; filters: FilterCondition[]; unbound: string[] } {
  const filters: FilterCondition[] = [...urlFilters.value]
  const { params, unbound } = buildChartParams(filterRoles.value, filterValues.value, item.bindings)

  // 点击联动（阶段5 仍按字段筛选传递；阶段6 改为按参数联动）
  if (linkageEnabled.value && linkage.value && linkage.value.sourceItem !== item.i) {
    filters.push({ field: linkage.value.field, operator: '=', value: linkage.value.value })
  }
  return { params, filters, unbound }
}

// ---------- 联动 ----------

interface LinkageState { sourceItem: string; field: string; value: string }
const linkage = ref<LinkageState | null>(null)

function handleChartClick(itemKey: string, payload: { category: string }) {
  const source = canvasItems.value.find(i => i.i === itemKey)
  if (!source) return
  const spec = results.value.get(itemKey)?.specJson
    ? JSON.parse(results.value.get(itemKey)!.specJson!)
    : null
  const field = spec?.dimensions?.[0]?.field
  if (!field || !payload.category) return

  if (linkage.value && linkage.value.sourceItem === itemKey
      && linkage.value.field === field && linkage.value.value === payload.category) {
    linkage.value = null // 再次点击取消
  } else {
    linkage.value = { sourceItem: itemKey, field, value: payload.category }
  }
  refreshOthers(itemKey)
}

function clearLinkage() {
  linkage.value = null
  applyFilters()
}

const linkageLabel = computed(() => {
  if (!linkage.value) return ''
  const item = canvasItems.value.find(i => i.i === linkage.value!.sourceItem)
  return `${item?.chartName || ''}：${linkage.value.field} = ${linkage.value.value}`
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

  const { params, filters, unbound } = buildQueryPayload(item)
  skipHints.value.set(itemKey, unbound.length > 0 ? [`筛选器未绑定字段：${unbound.join('、')}，对该图表不生效`] : [])
  pendingHints.value.delete(itemKey)

  try {
    const res = await queryChart(item.chartId, { params, filters, skipCache: true })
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
</style>
