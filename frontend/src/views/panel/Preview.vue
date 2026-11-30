<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { RefreshRight, Connection } from '@element-plus/icons-vue'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem } from '@/api/panel'
import { queryChart, type ChartQueryResult, type FilterCondition } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const route = useRoute()
const panelId = Number(route.params.id)

const loading = ref(false)
const panelName = ref('')
const panelType = ref('pc_dashboard')

/** 筛选器角色（面板级） */
interface FilterRole {
  id: string
  label: string
  role: string
  type: 'input' | 'select' | 'date' | 'daterange'
  options?: string[]
}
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
  /** 该图表数据集字段名（联动白名单提示用，可不填） */
}

const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
const skipHints = ref<Map<string, string[]>>(new Map())
const chartEls = new Map<string, HTMLElement>()
const containerRefs = ref<Map<string, HTMLElement>>(new Map())

const gridConfig = computed(() => {
  switch (panelType.value) {
    case 'big_screen': return { colNum: 24, rowHeight: 20, margin: [8, 8] as [number, number] }
    case 'mobile': return { colNum: 4, rowHeight: 40, margin: [8, 8] as [number, number] }
    default: return { colNum: 12, rowHeight: 30, margin: [10, 10] as [number, number] }
  }
})

// ---------- 筛选值 ----------

const filterValues = ref<Record<string, any>>({})

/** URL 参数：?f.<roleId>=value（daterange 用逗号分隔）；兼容旧 filter_<field>_<op> */
const urlFilters = ref<FilterCondition[]>([])

function parseUrlParams() {
  const query = route.query
  for (const [key, val] of Object.entries(query)) {
    if (typeof val !== 'string' || !val) continue
    if (key.startsWith('f.')) {
      const roleId = key.slice(2)
      const fr = filterRoles.value.find(x => x.id === roleId)
      if (fr?.type === 'daterange') {
        const parts = val.split(',')
        if (parts.length === 2) filterValues.value[roleId] = parts
      } else {
        filterValues.value[roleId] = val
      }
    } else if (key.startsWith('filter_')) {
      // 旧参数兼容：filter_<field>[_<op>]
      const rest = key.substring(7)
      const parts = rest.split('_')
      let field = rest
      let operator = '='
      const opMap: Record<string, string> = { eq: '=', ne: '!=', gt: '>', lt: '<', gte: '>=', lte: '<=', like: 'like', in: 'in' }
      const lastPart = parts[parts.length - 1]
      if (opMap[lastPart]) {
        operator = opMap[lastPart]
        field = parts.slice(0, -1).join('_')
      }
      let value: any = val
      if (operator === 'in' && typeof val === 'string') value = val.split(',')
      if (field && value !== '') urlFilters.value.push({ field, operator, value })
    }
  }
}

/** 组装某图表的筛选条件：绑定字段的角色筛选 + URL 筛选 + 联动筛选 */
function buildFilters(item: CanvasItem): { filters: FilterCondition[]; unbound: string[] } {
  const filters: FilterCondition[] = [...urlFilters.value]
  const unbound: string[] = []

  for (const fr of filterRoles.value) {
    const val = filterValues.value[fr.id]
    const hasValue = Array.isArray(val) ? val.length === 2 : (val !== undefined && val !== '' && val !== null)
    if (!hasValue) continue

    const field = item.bindings[fr.id]
    if (!field) {
      unbound.push(fr.label)
      continue
    }
    if (fr.type === 'daterange' && Array.isArray(val) && val.length === 2) {
      filters.push({ field, operator: 'between', value: val })
    } else if (fr.type === 'date') {
      filters.push({ field, operator: '=', value: val })
    } else if (fr.type === 'select' && Array.isArray(val)) {
      filters.push({ field, operator: 'in', value: val })
    } else {
      filters.push({ field, operator: '=', value: val })
    }
  }

  // 点击联动
  if (linkageEnabled.value && linkage.value && linkage.value.sourceItem !== item.i) {
    filters.push({ field: linkage.value.field, operator: '=', value: linkage.value.value })
  }

  return { filters, unbound }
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

  const { filters, unbound } = buildFilters(item)
  skipHints.value.set(itemKey, unbound.length > 0 ? [`未绑定筛选器：${unbound.join('、')}`] : [])

  try {
    const res = await queryChart(item.chartId, { filters, skipCache: true })
    if (res.code === 0 && res.data) {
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
    <!-- 顶部：标题 + 筛选器 + 联动状态 -->
    <div class="preview-header">
      <h2>{{ panelName }}</h2>
      <div v-if="filterRoles.length > 0" class="filter-bar">
        <template v-for="fr in filterRoles" :key="fr.id">
          <div class="filter-item">
            <span class="filter-label">{{ fr.label }}</span>
            <el-input
              v-if="fr.type === 'input'"
              v-model="filterValues[fr.id]"
              size="small"
              clearable
              :placeholder="'输入' + fr.label"
              @keyup.enter="applyFilters"
            />
            <el-select
              v-else-if="fr.type === 'select'"
              v-model="filterValues[fr.id]"
              size="small"
              clearable
              :placeholder="'选择' + fr.label"
              style="width: 140px"
            >
              <el-option v-for="opt in fr.options || []" :key="opt" :label="opt" :value="opt" />
            </el-select>
            <el-date-picker
              v-else-if="fr.type === 'date'"
              v-model="filterValues[fr.id]"
              size="small"
              type="date"
              value-format="YYYY-MM-DD"
              placeholder="选择日期"
              style="width: 140px"
            />
            <el-date-picker
              v-else-if="fr.type === 'daterange'"
              v-model="filterValues[fr.id]"
              size="small"
              type="daterange"
              value-format="YYYY-MM-DD"
              start-placeholder="开始"
              end-placeholder="结束"
              style="width: 240px"
            />
          </div>
        </template>
        <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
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
              <span v-if="skipHints.get(item.i)?.length" class="item-hint">
                {{ skipHints.get(item.i)![0] }}
              </span>
            </div>
          </template>
          <ChartRenderer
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
.filter-item { display: flex; align-items: center; gap: 6px; }
.filter-label { font-size: 13px; color: #606266; white-space: nowrap; }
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
.item-head { display: flex; justify-content: space-between; align-items: center; }
.item-title { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.item-hint { font-size: 11px; color: #e6a23c; }
.grid-item :deep(.chart-renderer) { flex: 1; }
</style>
