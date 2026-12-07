<script setup lang="ts">
import { ref, computed, onMounted, nextTick, onBeforeUnmount, reactive, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { PieChart, Close, Plus, Rank, FullScreen, RefreshRight, Lock, Unlock, DataAnalysis } from '@element-plus/icons-vue'
import * as echarts from 'echarts'
import { getChartList, getChartDetail, queryChart, type Chart } from '@/api/chart'
import { getDatasetList, getDatasetDetail, type DatasetField } from '@/api/dataset'
import { getPanelDetail, createPanel, updatePanel, parsePanelConfig, parseItemBindings, type PanelItem, type PanelItemUpdate, type FilterRole } from '@/api/panel'

// 使用 grid-layout-plus (Vue 3 兼容版)
import { GridLayout, GridItem } from 'grid-layout-plus'

const route = useRoute()
const router = useRouter()
const panelId = ref<number | null>(null)
const saving = ref(false)
const chartList = ref<Chart[]>([])
const chartInstances = ref<Map<string, echarts.ECharts>>(new Map())

const form = ref({
  name: '',
  panelType: 'pc_dashboard',
  remark: ''
})

// 筛选器角色（面板级逻辑筛选；字段在子项上绑定）
const filterRoles = ref<FilterRole[]>([])
const linkageEnabled = ref(true)

// ---------- 阶段5 参数统一：筛选角色的高级属性 ----------
const datasetOptions = ref<Array<{ id: number; name: string }>>([])
const datasetFieldCache = ref<Map<number, DatasetField[]>>(new Map())
const optionsFieldLoading = ref(false)

const defaultSourceOptions = [
  { label: '不设默认值', value: '' },
  { label: '固定值', value: 'fixed' },
  { label: '当前用户组织', value: 'currentUserOrg' },
  { label: '本月', value: 'currentMonth' }
]

async function loadDatasetOptionsForFilter() {
  if (datasetOptions.value.length > 0) return
  try {
    const res = await getDatasetList()
    if (res.code === 0) datasetOptions.value = (res.data || []).map(d => ({ id: d.id, name: d.name }))
  } catch (e) {
    console.warn('加载数据集失败', e)
  }
}

async function onOptionsDatasetChange(filter: FilterRole, datasetId: number | undefined) {
  filter.optionsDatasetId = datasetId
  filter.optionsField = ''
  if (!datasetId) return
  if (!datasetFieldCache.value.has(datasetId)) {
    optionsFieldLoading.value = true
    try {
      const res = await getDatasetDetail(datasetId)
      if (res.code === 0) datasetFieldCache.value.set(datasetId, res.data?.fields || [])
    } finally {
      optionsFieldLoading.value = false
    }
  }
}

function datasetFieldsOf(filter: FilterRole): DatasetField[] {
  return filter.optionsDatasetId ? (datasetFieldCache.value.get(filter.optionsDatasetId) || []) : []
}

const roleOptions = [
  { label: '自定义', value: 'custom' },
  { label: '时间', value: 'time' },
  { label: '机构', value: 'org' },
  { label: '科室', value: 'dept' },
  { label: '医生', value: 'doctor' }
]

// 画布上的图表项
interface CanvasItem {
  i: string
  chartId: number
  chartName: string
  chartType: string
  x: number
  y: number
  w: number
  h: number
  static?: boolean
  /** 筛选角色 → 物理字段 绑定 */
  bindings: Record<string, string>
  /** 该图表数据集字段（绑定下拉用，懒加载） */
  fields?: DatasetField[]
}
const canvasItems = ref<CanvasItem[]>([])

// 画布配置
const canvasConfig = reactive({
  colNum: 12,
  rowHeight: 30,
  margin: [10, 10] as [number, number],
  isDraggable: true,
  isResizable: true,
  useCssTransforms: true,
  verticalCompact: true,
  preventCollision: false
})

// 根据面板类型调整网格配置
const panelTypeConfigs: Record<string, { colNum: number; rowHeight: number }> = {
  pc_dashboard: { colNum: 12, rowHeight: 30 },
  big_screen: { colNum: 24, rowHeight: 20 },
  mobile: { colNum: 4, rowHeight: 40 }
}

watch(() => form.value.panelType, (type) => {
  const config = panelTypeConfigs[type]
  if (config) {
    canvasConfig.colNum = config.colNum
    canvasConfig.rowHeight = config.rowHeight
  }
})



onMounted(async () => {
  await loadCharts()
  if (route.params.id) {
    panelId.value = Number(route.params.id)
    await loadPanel(panelId.value)
  }
})

onBeforeUnmount(() => {
  chartInstances.value.forEach(chart => chart.dispose())
  chartInstances.value.clear()
})

async function loadCharts() {
  try {
    const res = await getChartList()
    if (res.code === 0) {
      chartList.value = res.data || []
    }
  } catch (e) {
    console.error(e)
  }
}

async function loadPanel(id: number) {
  try {
    const res = await getPanelDetail(id)
    if (res.code === 0 && res.data) {
      form.value = {
        name: res.data.name,
        panelType: res.data.panelType,
        remark: res.data.remark || ''
      }
      // 面板配置 v2（v1 globalFilters 自动迁移）
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      linkageEnabled.value = cfg.linkageEnabled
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
          static: false,
          bindings: parseItemBindings(item.configJson)
        }
      })
      await nextTick()
      for (const item of canvasItems.value) {
        await renderItemChart(item.i)
      }
    }
  } catch (e) {
    console.error(e)
  }
}

function addChartToCanvas(chart: Chart) {
  const newItem: CanvasItem = {
    i: `item-${chart.id}-${Date.now()}`,
    chartId: chart.id,
    chartName: chart.name,
    chartType: chart.chartType,
    x: 0,
    y: 1000,
    w: 6,
    h: 8,
    static: false,
    bindings: {}
  }
  // 使用 push 后强制触发更新
  canvasItems.value.push(newItem)
  nextTick(() => {
    renderItemChart(newItem.i)
  })
}

function removeItem(itemKey: string) {
  const index = canvasItems.value.findIndex(i => i.i === itemKey)
  if (index > -1) {
    const instance = chartInstances.value.get(itemKey)
    if (instance) {
      instance.dispose()
      chartInstances.value.delete(itemKey)
    }
    canvasItems.value.splice(index, 1)
  }
}

function toggleItemLock(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (item) {
    item.static = !item.static
    ElMessage.success(item.static ? '已锁定' : '已解锁')
  }
}

async function renderItemChart(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (!item?.chartId) return
  
  const el = document.getElementById(`chart-${itemKey}`)
  if (!el) {
    console.warn('图表元素未找到:', `chart-${itemKey}`)
    return
  }

  const oldInstance = chartInstances.value.get(itemKey)
  if (oldInstance) {
    oldInstance.dispose()
  }

  try {
    const res = await queryChart(item.chartId, { skipCache: true })
    if (res.code === 0 && res.data) {
      const chart = echarts.init(el)
      const option: echarts.EChartsOption = {
        tooltip: { trigger: item.chartType === 'pie' ? 'item' : 'axis' },
        legend: { bottom: 0, type: 'scroll' },
        grid: { left: '3%', right: '4%', bottom: '15%', top: '10%', containLabel: true },
        xAxis: item.chartType === 'pie' ? undefined : { type: 'category', data: res.data.categories },
        yAxis: item.chartType === 'pie' ? undefined : { type: 'value' },
        series: res.data.series.map((s: any) => ({
          name: s.name,
          type: item.chartType as 'bar' | 'line' | 'pie',
          data: item.chartType === 'pie'
            ? res.data!.categories.map((c: string, i: number) => ({ name: c, value: s.data[i] }))
            : s.data
        }))
      }
      chart.setOption(option)
      // 新增图表时容器尺寸可能尚未稳定，下一帧强制自适应一次
      requestAnimationFrame(() => chart.resize())
      chartInstances.value.set(itemKey, chart)
    }
  } catch (e) {
    console.error(e)
  }
}

function onLayoutUpdated() {
  nextTick(() => {
    chartInstances.value.forEach((chart) => {
      chart.resize()
    })
  })
}

function refreshAllCharts() {
  chartInstances.value.forEach((chart) => {
    chart.resize()
  })
}

function addGlobalFilter() {
  filterRoles.value.push({
    id: `fr_${Date.now()}`,
    label: '新筛选器',
    role: 'custom',
    type: 'input',
    options: [],
    optionsSource: 'static'
  })
}

/** 某个默认值来源是否适用于该筛选器（时间类才能默认本月，机构/科室才能默认当前用户组织） */
function filterDefaultApplies(filter: FilterRole, source: string): boolean {
  if (!source) return true
  if (source === 'currentMonth') return filter.type === 'date' || filter.type === 'daterange'
  if (source === 'currentUserOrg' || source === 'currentUserDept') return filter.role === 'org' || filter.role === 'dept'
  return true
}

function removeGlobalFilter(index: number) {
  const removed = filterRoles.value.splice(index, 1)
  // 清理各子项上被移除角色的绑定
  const removedId = removed[0]?.id
  if (removedId) {
    for (const item of canvasItems.value) {
      if (item.bindings[removedId]) delete item.bindings[removedId]
    }
  }
}

/** 懒加载图表字段（绑定下拉用） */
const itemFieldsCache = ref<Map<number, DatasetField[]>>(new Map())
const bindingDialogVisible = ref(false)
const bindingItemKey = ref<string | null>(null)

const bindingItem = computed(() => canvasItems.value.find(i => i.i === bindingItemKey.value) || null)
const bindingItemFields = computed<DatasetField[]>(() => {
  if (!bindingItem.value) return []
  return itemFieldsCache.value.get(bindingItem.value.chartId) || []
})
const bindingFieldLabel = (f: DatasetField) =>
  f.fieldAlias && f.fieldAlias !== f.fieldName ? `${f.fieldAlias} (${f.fieldName})` : f.fieldName

async function openBindingDialog(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (!item) return
  bindingItemKey.value = itemKey
  bindingDialogVisible.value = true
  if (!itemFieldsCache.value.has(item.chartId)) {
    try {
      const res = await getChartDetail(item.chartId)
      if (res.code === 0 && res.data) itemFieldsCache.value.set(item.chartId, res.data.fields || [])
    } catch (e) {
      console.error(e)
    }
  }
}

function setBinding(roleId: string, field: string) {
  const item = bindingItem.value
  if (!item) return
  if (field) item.bindings[roleId] = field
  else delete item.bindings[roleId]
}

async function handleSave() {
  if (!form.value.name) {
    ElMessage.warning('请填写面板名称')
    return
  }
  saving.value = true
  try {
    const items: PanelItemUpdate[] = canvasItems.value.map((item, i) => ({
      chartId: item.chartId,
      layoutJson: JSON.stringify({ x: item.x, y: item.y, w: item.w, h: item.h }),
      configJson: JSON.stringify({ bindings: item.bindings }),
      sortOrder: i
    }))
    const configJson = JSON.stringify({
      version: 2,
      filterRoles: filterRoles.value,
      linkageEnabled: linkageEnabled.value
    })
    const payload = {
      name: form.value.name,
      panelType: form.value.panelType,
      configJson,
      remark: form.value.remark,
      items
    }
    if (panelId.value) {
      const res = await updatePanel(panelId.value, payload)
      if (res.code === 0) {
        ElMessage.success('保存成功')
      } else {
        ElMessage.error(res.message || '保存失败')
      }
    } else {
      const res = await createPanel({ name: form.value.name, panelType: form.value.panelType, remark: form.value.remark })
      if (res.code === 0) {
        panelId.value = res.data as number
        await updatePanel(panelId.value, payload)
        ElMessage.success('创建成功')
      } else {
        ElMessage.error(res.message || '创建失败')
      }
    }
  } catch (e) {
    console.error(e)
  } finally {
    saving.value = false
  }
}

function goBack() {
  router.push({ name: 'Panel' })
}
</script>

<template>
  <div class="panel-design">
    <el-page-header @back="goBack">
      <template #content>
        <span>{{ panelId ? '编辑面板' : '新建面板' }}</span>
      </template>
      <template #extra>
        <el-space>
          <el-tag type="info" effect="plain">
            <el-icon><Rank /></el-icon>
            拖拽移动 / 拖拽右下角调整大小
          </el-tag>
          <el-button type="primary" :loading="saving" @click="handleSave">
            保存
          </el-button>
        </el-space>
      </template>
    </el-page-header>

    <div class="design-container">
      <!-- 左栏：图表库 -->
      <div class="left-panel">
        <el-card>
          <template #header>图表库 ({{ chartList.length }})</template>
          <div class="chart-list">
            <div v-if="!chartList.length" class="empty-tip">暂无可用图表</div>
            <div
              v-for="chart in chartList"
              :key="chart.id"
              class="chart-item"
              @click="addChartToCanvas(chart)"
            >
              <el-icon><PieChart /></el-icon>
              <span class="chart-name">{{ chart.name }}</span>
              <el-icon class="add-icon"><Plus /></el-icon>
            </div>
          </div>
        </el-card>
      </div>

      <!-- 中间：画布 -->
      <div class="center-panel">
        <el-card class="canvas-card">
          <!-- 工具栏 -->
          <div class="canvas-toolbar">
            <el-space>
              <el-switch
                v-model="canvasConfig.isDraggable"
                active-text="可拖拽"
                inline-prompt
              />
              <el-switch
                v-model="canvasConfig.isResizable"
                active-text="可调整"
                inline-prompt
              />
              <el-divider direction="vertical" />
              <el-text type="info">网格: {{ canvasConfig.colNum }}列</el-text>
              <el-button
                size="small"
                :icon="RefreshRight"
                circle
                title="刷新图表"
                @click="refreshAllCharts"
              />
            </el-space>
          </div>

          <!-- 画布区域 -->
          <div class="canvas-area">
            <div v-if="!canvasItems.length" class="empty-canvas">
              <el-empty description="点击左侧图表添加到画布" />
            </div>
            <GridLayout
              v-else
              v-model:layout="canvasItems"
              :col-num="canvasConfig.colNum"
              :row-height="canvasConfig.rowHeight"
              :margin="canvasConfig.margin"
              :is-draggable="canvasConfig.isDraggable"
              :is-resizable="canvasConfig.isResizable"
              :use-css-transforms="canvasConfig.useCssTransforms"
              :vertical-compact="canvasConfig.verticalCompact"
              @layout-updated="onLayoutUpdated"
            >
              <GridItem
                v-for="item in canvasItems"
                :key="item.i"
                :x="item.x"
                :y="item.y"
                :w="item.w"
                :h="item.h"
                :i="item.i"
                :static="item.static"
                drag-allow-from=".item-header"
                drag-ignore-from=".no-drag"
              >
                  <div class="grid-item-content" :class="{ locked: item.static }">
                    <div class="item-header">
                      <div class="header-left">
                        <el-icon class="drag-handle"><Rank /></el-icon>
                        <span class="item-title">{{ item.chartName }}</span>
                      </div>
                      <div class="item-actions no-drag">
                        <el-tooltip content="锁定/解锁">
                          <el-button
                            link
                            size="small"
                            :type="item.static ? 'warning' : 'info'"
                            @click="toggleItemLock(item.i)"
                          >
                            <el-icon>
                              <Lock v-if="item.static" />
                              <Unlock v-else />
                            </el-icon>
                          </el-button>
                        </el-tooltip>
                        <el-tooltip :content="`${item.w}列 × ${item.h}行`">
                          <el-icon class="size-icon"><FullScreen /></el-icon>
                        </el-tooltip>
                        <el-tooltip content="筛选器绑定">
                          <el-button
                            link
                            size="small"
                            type="primary"
                            @click="openBindingDialog(item.i)"
                          >
                            <el-icon><DataAnalysis /></el-icon>
                          </el-button>
                        </el-tooltip>
                        <el-button
                          link
                          type="danger"
                          size="small"
                          @click="removeItem(item.i)"
                        >
                          <el-icon><Close /></el-icon>
                        </el-button>
                      </div>
                    </div>
                    <div :id="`chart-${item.i}`" class="item-chart no-drag"></div>
                  </div>
              </GridItem>
            </GridLayout>
          </div>
        </el-card>
      </div>

      <!-- 右栏：配置 -->
      <div class="right-panel">
        <el-card>
          <template #header>面板配置</template>
          <el-form label-position="top" size="small">
            <el-form-item label="面板名称" required>
              <el-input v-model="form.name" placeholder="输入面板名称" />
            </el-form-item>
            <el-form-item label="面板类型">
              <el-select v-model="form.panelType" style="width: 100%">
                <el-option label="PC仪表盘" value="pc_dashboard" />
                <el-option label="大屏" value="big_screen" />
                <el-option label="移动端" value="mobile" />
              </el-select>
            </el-form-item>
            <el-form-item label="网格列数">
              <el-slider v-model="canvasConfig.colNum" :min="4" :max="24" :step="2" show-stops />
            </el-form-item>
            <el-form-item label="行高(px)">
              <el-slider v-model="canvasConfig.rowHeight" :min="20" :max="60" />
            </el-form-item>
            <el-form-item label="备注">
              <el-input v-model="form.remark" type="textarea" :rows="2" placeholder="备注说明" />
            </el-form-item>
          </el-form>

          <el-divider content-position="left">筛选器角色</el-divider>
          <el-alert type="info" :closable="false" style="margin-bottom: 8px">
            <template #title>
              机构/科室取值是组织节点，服务端会翻译成业务取值并核对数据范围；时间/机构/科室/医生按数据集的参数字段映射自动匹配，
              名字对不上时才需要在图表的"筛选绑定"里手动指定。
            </template>
          </el-alert>
          <div class="global-filters">
            <div v-for="(filter, idx) in filterRoles" :key="filter.id" class="filter-config" @mouseenter="loadDatasetOptionsForFilter()">
              <div class="filter-row">
                <el-input v-model="filter.label" placeholder="显示标签" size="small" style="width: 100%" />
                <el-icon class="remove-btn" @click="removeGlobalFilter(idx)"><Close /></el-icon>
              </div>
              <el-select v-model="filter.role" size="small" style="width: 100%; margin-top: 4px">
                <el-option v-for="r in roleOptions" :key="r.value" :label="`角色：${r.label}`" :value="r.value" />
              </el-select>
              <el-select v-model="filter.type" size="small" style="width: 100%; margin-top: 4px">
                <el-option label="输入框" value="input" />
                <el-option label="下拉选择" value="select" />
                <el-option label="日期" value="date" />
                <el-option label="日期范围" value="daterange" />
              </el-select>
              <el-select v-model="filter.optionsSource" size="small" style="width: 100%; margin-top: 4px" placeholder="选项来源">
                <el-option label="选项：固定列表" value="static" />
                <el-option label="选项：组织树" value="orgTree" />
                <el-option label="选项：数据集字段去重值" value="datasetField" />
              </el-select>
              <el-select
                v-if="filter.optionsSource === 'datasetField'"
                :model-value="filter.optionsDatasetId"
                size="small"
                filterable
                placeholder="选择数据集"
                style="width: 100%; margin-top: 4px"
                @update:model-value="(v: number) => onOptionsDatasetChange(filter, v)"
              >
                <el-option v-for="d in datasetOptions" :key="d.id" :label="d.name" :value="d.id" />
              </el-select>
              <el-select
                v-if="filter.optionsSource === 'datasetField' && filter.optionsDatasetId"
                v-model="filter.optionsField"
                size="small"
                :loading="optionsFieldLoading"
                filterable
                placeholder="选择取值字段"
                style="width: 100%; margin-top: 4px"
              >
                <el-option v-for="f in datasetFieldsOf(filter)" :key="f.id" :label="f.fieldAlias || f.fieldName" :value="f.fieldName" />
              </el-select>
              <el-input
                v-if="filter.type === 'select' && (filter.optionsSource || 'static') === 'static'"
                :model-value="Array.isArray(filter.options) ? filter.options.join(',') : (filter.options || '')"
                @update:model-value="(v: string) => filter.options = v.split(',')"
                placeholder="选项，逗号分隔"
                size="small"
                style="margin-top: 4px"
              />
              <div class="filter-flags">
                <el-checkbox v-model="filter.required" size="small">必填</el-checkbox>
                <el-checkbox v-if="filter.type === 'select' || filter.role === 'org' || filter.role === 'dept'" v-model="filter.multi" size="small">多选</el-checkbox>
              </div>
              <el-select v-model="filter.defaultSource" size="small" style="width: 100%; margin-top: 4px" placeholder="默认值">
                <el-option v-for="o in defaultSourceOptions.filter(o => filterDefaultApplies(filter, o.value))" :key="o.value" :label="o.label" :value="o.value" />
              </el-select>
              <el-input
                v-if="filter.defaultSource === 'fixed'"
                v-model="filter.defaultValue"
                placeholder="默认值（多值逗号分隔；机构/科室填组织节点ID）"
                size="small"
                style="margin-top: 4px"
              />
            </div>
            <el-button type="primary" link size="small" :icon="Plus" @click="addGlobalFilter">添加筛选器</el-button>
          </div>
        </el-card>
      </div>
    </div>
  </div>

  <!-- 筛选器绑定弹窗 -->
  <el-dialog v-model="bindingDialogVisible" title="筛选器绑定（该图表各筛选角色对应的物理字段）" width="480px">
    <div v-if="bindingItem">
      <el-alert type="info" :closable="false" style="margin-bottom: 12px">
        图表「{{ bindingItem.chartName }}」：<br />每个筛选器角色选择该图表数据集中对应的字段；未绑定的角色不作用于该图表。
      </el-alert>
      <el-empty v-if="filterRoles.length === 0" description="面板尚无筛选器角色" :image-size="60" />
      <el-form v-else label-position="top" size="small">
        <el-form-item v-for="fr in filterRoles" :key="fr.id" :label="`${fr.label}（${fr.type === 'daterange' ? '日期范围' : fr.type === 'date' ? '日期' : fr.type === 'select' ? '下拉' : '输入'}）`">
          <el-select
            :model-value="bindingItem.bindings[fr.id] || ''"
            placeholder="选择字段（未绑定则不生效）"
            clearable
            style="width: 100%"
            @update:model-value="(v: string) => setBinding(fr.id, v)"
          >
            <el-option v-for="f in bindingItemFields" :key="f.id" :label="bindingFieldLabel(f)" :value="f.fieldName" />
          </el-select>
        </el-form-item>
      </el-form>
    </div>
  </el-dialog>
</template>

<style scoped lang="scss">
.panel-design {
  height: 100vh;
  display: flex;
  flex-direction: column;
  padding: 16px;
  box-sizing: border-box;
  background: #f0f2f5;

  .design-container {
    flex: 1;
    display: flex;
    gap: 16px;
    margin-top: 16px;
    overflow: hidden;

    .left-panel {
      width: 260px;
      flex-shrink: 0;
      overflow-y: auto;
      
      .chart-list {
        max-height: calc(100vh - 200px);
        overflow-y: auto;
        
        .chart-item {
          display: flex;
          align-items: center;
          gap: 8px;
          padding: 12px;
          margin-bottom: 8px;
          background: #f5f7fa;
          border-radius: 6px;
          cursor: pointer;
          transition: all 0.2s;
          border: 1px solid transparent;
          
          &:hover {
            background: #e6f2ff;
            border-color: #409eff;
            transform: translateX(4px);
          }
          
          .chart-name {
            flex: 1;
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
          }
          
          .add-icon {
            color: #409eff;
            opacity: 0;
            transition: opacity 0.2s;
          }
          
          &:hover .add-icon {
            opacity: 1;
          }
        }
      }
      
      .empty-tip {
        color: #909399;
        text-align: center;
        padding: 40px 0;
      }
    }

    .center-panel {
      flex: 1;
      min-width: 0;
      
      .canvas-card {
        height: 100%;
        display: flex;
        flex-direction: column;
        
        :deep(.el-card__body) {
          flex: 1;
          display: flex;
          flex-direction: column;
          padding: 0;
          overflow: hidden;
        }
      }
      
      .canvas-toolbar {
        padding: 12px 16px;
        border-bottom: 1px solid #e4e7ed;
        background: #fff;
        flex-shrink: 0;
      }
      
      .canvas-area {
        flex: 1;
        background: #f5f7fa;
        overflow: auto;
        position: relative;
        padding: 16px;
        
        .empty-canvas,
        .loading-layout,
        .error-layout {
          position: absolute;
          top: 50%;
          left: 50%;
          transform: translate(-50%, -50%);
        }
      }
    }

    .right-panel {
      width: 300px;
      flex-shrink: 0;
      overflow-y: auto;
    }
  }
}

// grid-layout-plus 样式
:deep(.vgl-layout) {
  min-height: 100%;
}

:deep(.vgl-item) {
  touch-action: none;
  
  .grid-item-content {
    height: 100%;
    background: #fff;
    border-radius: 8px;
    box-shadow: 0 2px 8px rgba(0, 0, 0, 0.08);
    display: flex;
    flex-direction: column;
    overflow: hidden;
    transition: box-shadow 0.2s;
    position: relative;
    
    &:hover {
      box-shadow: 0 4px 16px rgba(0, 0, 0, 0.12);
    }
    
    &.locked {
      .item-header {
        background: #fdf6ec;
      }
    }
    
    .item-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 10px 12px;
      border-bottom: 1px solid #e4e7ed;
      background: #fafafa;
      cursor: move;
      user-select: none;
      
      .header-left {
        display: flex;
        align-items: center;
        gap: 8px;
        flex: 1;
        min-width: 0;
        
        .drag-handle {
          color: #909399;
          cursor: move;
        }
        
        .item-title {
          font-weight: 500;
          font-size: 14px;
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
      }
      
      .item-actions {
        display: flex;
        align-items: center;
        gap: 4px;
        
        .size-icon {
          color: #909399;
          font-size: 14px;
          margin: 0 4px;
        }
      }
    }
    
    .item-chart {
      flex: 1;
      min-height: 0;
      padding: 8px;
    }
  }
  
  .vgl-item__resizer {
    position: absolute;
    width: 20px;
    height: 20px;
    bottom: 0;
    right: 0;
    cursor: se-resize;
    background: linear-gradient(135deg, transparent 50%, #409eff 50%);
    border-radius: 0 0 8px 0;
    
    &:hover {
      background: linear-gradient(135deg, transparent 50%, #66b1ff 50%);
    }
  }
  
  &.vgl-item--dragging .grid-item-content {
    opacity: 0.9;
    box-shadow: 0 8px 32px rgba(0, 0, 0, 0.2);
    z-index: 100;
  }
  
  &.vgl-item--resizing .grid-item-content {
    opacity: 0.9;
    box-shadow: 0 8px 32px rgba(0, 0, 0, 0.2);
  }
}

.global-filters {
  margin-top: 8px;
  
  .filter-config {
    background: #f5f7fa;
    border-radius: 6px;
    padding: 10px;
    margin-bottom: 10px;
    border: 1px solid #e4e7ed;
    
    .filter-row {
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .filter-flags {
      display: flex;
      gap: 12px;
      margin-top: 4px;

      :deep(.el-checkbox) { height: 20px; }
    }
    
    .remove-btn {
      cursor: pointer;
      color: #909399;
      flex-shrink: 0;
      
      &:hover {
        color: #f56c6c;
      }
    }
  }
}
</style>

