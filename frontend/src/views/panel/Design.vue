<script setup lang="ts">
import { ref, reactive, computed, watch, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Close, DArrowLeft, DArrowRight, Delete, Lock, Plus, Rank, RefreshRight, Search, Setting, Unlock, View } from '@element-plus/icons-vue'
import { GridLayout, GridItem } from 'grid-layout-plus'
import { getChartList, getChartDetail, queryChart, type Chart, type ChartQueryResult } from '@/api/chart'
import { getDatasetList, getDatasetDetail, type DatasetField } from '@/api/dataset'
import { getPanelDetail, createPanel, updatePanel, parsePanelConfig, parseItemBindings, type PanelItem, type PanelItemUpdate, type FilterRole } from '@/api/panel'
import PanelCard from '@/components/panel/PanelCard.vue'
import { getPanelGrid, normalizePanelLayout, nextLayoutY, defaultItemSize, panelGridVars, type PanelLayoutItem } from '@/components/panel/panelLayout'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { buildChartParams, applyParamDefaults, describeActiveParams, hasValue } from '@/utils/chartParams'
import { chartTypeLabel } from '@/utils/chartTypes'
import { useSplitLayout } from '@/composables/useSplitLayout'
import { useUserStore } from '@/stores/user'

/**
 * 面板编辑器（所见即所得）。
 * 画布里渲染的就是实际页面的卡片组件、网格参数和筛选栏：预览页、大屏页用的是同一套，
 * 在这里排成什么样，保存后实际页面就是什么样。
 * 编辑操作放在悬浮工具条和右侧设置区，不占用卡片的空间。
 */
const route = useRoute()
const router = useRouter()
const userStore = useUserStore()
const canDesignChart = computed(() => userStore.can('chart.design'))

const panelId = ref<number | null>(null)
const saving = ref(false)
const refreshing = ref(false)
const dirty = ref(false)
/** 加载面板期间不记"未保存"，也不触发面板类型切换时的重新排布 */
let loadingPanel = false
function markDirty() {
  if (!loadingPanel) dirty.value = true
}

const form = ref({
  name: '',
  panelType: 'pc_dashboard',
  remark: ''
})

const { layout, resizing, startResize, resetLayout } = useSplitLayout({
  storageKey: 'bi.panel.designer.layout',
  defaults: { left: 280, right: 360 },
  limits: { left: { min: 220, max: 560 }, right: { min: 300, max: 760 } }
})

// ---------- 筛选器角色（面板级逻辑筛选；字段在各个图表上绑定） ----------
const filterRoles = ref<FilterRole[]>([])
const linkageEnabled = ref(true)
const filterValues = ref<Record<string, any>>({})

const roleOptions = [
  { label: '自定义', value: 'custom' },
  { label: '时间', value: 'time' },
  { label: '机构', value: 'org' },
  { label: '科室', value: 'dept' },
  { label: '医生', value: 'doctor' }
]
const roleLabel: Record<string, string> = { custom: '自定义', time: '时间', org: '机构', dept: '科室', doctor: '医生' }
const typeLabel: Record<string, string> = { input: '输入框', select: '下拉选择', date: '日期', daterange: '日期范围' }

const defaultSourceOptions = [
  { label: '不设默认值', value: '' },
  { label: '固定值', value: 'fixed' },
  { label: '当前用户组织', value: 'currentUserOrg' },
  { label: '本月', value: 'currentMonth' }
]

/** 某个默认值来源是否适用于该筛选器（时间类才能默认本月，机构/科室才能默认当前用户组织） */
function filterDefaultApplies(filter: FilterRole, source: string): boolean {
  if (!source) return true
  if (source === 'currentMonth') return filter.type === 'date' || filter.type === 'daterange'
  if (source === 'currentUserOrg' || source === 'currentUserDept') return filter.role === 'org' || filter.role === 'dept'
  return true
}

// 下拉的选项来自"数据集字段去重值"时，要选数据集和字段
const datasetOptions = ref<Array<{ id: number; name: string }>>([])
const datasetFieldCache = ref<Map<number, DatasetField[]>>(new Map())
const optionsFieldLoading = ref(false)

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

const datasetFieldsOf = (filter: FilterRole): DatasetField[] =>
  filter.optionsDatasetId ? (datasetFieldCache.value.get(filter.optionsDatasetId) || []) : []

// 右侧"筛选器"页：上面是清单，点一条在下面编辑
const editingFilterId = ref('')
const editingFilter = computed(() => filterRoles.value.find(f => f.id === editingFilterId.value) || null)

function addGlobalFilter() {
  const filter: FilterRole = {
    id: `fr_${Date.now()}`,
    label: '新筛选器',
    role: 'custom',
    type: 'input',
    options: [],
    optionsSource: 'static'
  }
  filterRoles.value.push(filter)
  editingFilterId.value = filter.id
  markDirty()
}

function removeGlobalFilter(index: number) {
  const removed = filterRoles.value.splice(index, 1)[0]
  if (removed) {
    if (editingFilterId.value === removed.id) editingFilterId.value = ''
    delete filterValues.value[removed.id]
    // 清理各图表上对这个筛选器的绑定
    for (const item of canvasItems.value) {
      if (item.bindings[removed.id]) delete item.bindings[removed.id]
    }
  }
  markDirty()
  applyFilters()
}

/** 角色/控件类型变了，参数的含义跟着变：重新套默认值并重新取数 */
function onFilterStructChanged() {
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
  markDirty()
  applyFilters()
}

/** 当前生效的参数（画布上的筛选标签，与实际页面一致） */
const activeParams = computed(() => describeActiveParams(filterRoles.value, filterValues.value))

/** 必填但还没选值的筛选器。设计器里不强制必填（没选也照常出图，方便排布），所以单独提示一下 */
const missingRequired = computed(() => filterRoles.value.filter(fr => fr.required && !hasValue(filterValues.value[fr.id], fr)).map(fr => fr.label))

// ---------- 画布上的图表 ----------
interface CanvasItem extends PanelLayoutItem {
  chartId: number
  chartName: string
  chartType: string
  /** 筛选角色 → 物理字段 绑定 */
  bindings: Record<string, string>
  /** 该图表的 v2 定义（渲染器读取样式、排序等） */
  spec: any | null
}
const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
/** 取数失败 / 筛选器未绑定等提示，显示在卡片标题右侧 */
const itemHints = ref<Map<string, string[]>>(new Map())

/** 网格参数：与实际页面共用同一份 */
const grid = computed(() => getPanelGrid(form.value.panelType))
const pageClass = computed(() => ({ pc_dashboard: 'is-pc', big_screen: 'is-screen', mobile: 'is-mobile' }[form.value.panelType] || 'is-pc'))

const canvasEditable = reactive({ isDraggable: true, isResizable: true })

const selectedKey = ref('')
const selectedItem = computed(() => canvasItems.value.find(i => i.i === selectedKey.value) || null)

const chartsOnCanvas = computed(() => new Set(canvasItems.value.map(i => i.chartId)))

/** 大屏页头的时钟（与实际大屏页面一致） */
const nowText = ref('')
let clockTimer: any = null

function toggleLock(item: CanvasItem) {
  item.static = !item.static
}

function toggleSelectedLock() {
  if (selectedItem.value) toggleLock(selectedItem.value)
}

function removeItem(itemKey: string) {
  const index = canvasItems.value.findIndex(i => i.i === itemKey)
  if (index < 0) return
  canvasItems.value.splice(index, 1)
  results.value.delete(itemKey)
  itemHints.value.delete(itemKey)
  if (selectedKey.value === itemKey) selectedKey.value = ''
  markDirty()
}

/** 新加的图表放在最下面一行 */
function addChart(chart: Chart) {
  if (!chart.id) return
  const size = defaultItemSize(chart.chartType, grid.value.colNum)
  const key = `item-${chart.id}-${Date.now()}`
  canvasItems.value.push({
    i: key,
    chartId: chart.id,
    chartName: chart.name,
    chartType: chart.chartType || 'bar',
    x: 0,
    y: nextLayoutY(canvasItems.value),
    w: size.w,
    h: size.h,
    bindings: {},
    spec: null
  })
  selectedKey.value = key
  markDirty()
  renderItem(key)
  // 新图表在最下面，滚过去让它露出来
  nextTick(() => {
    const scroller = document.querySelector('.canvas-scroll')
    if (scroller) scroller.scrollTop = scroller.scrollHeight
  })
}

function setItemSize(patch: { w?: number; h?: number }) {
  const item = selectedItem.value
  if (!item) return
  Object.assign(item, patch)
  // 改宽度后可能越界或压到别的图表：按网格规则重新整理（与拖拽后的处理一致）
  canvasItems.value = normalizePanelLayout(canvasItems.value, grid.value.colNum)
  markDirty()
}
const setSelectedWidth = (w: number | undefined) => { if (w) setItemSize({ w }) }
const setSelectedHeight = (h: number | undefined) => { if (h) setItemSize({ h }) }

/** 宽度快捷按钮：按当前列数换算（1/4、1/3、1/2、2/3、整行） */
const widthPresets = computed(() => {
  const n = grid.value.colNum
  const presets = [
    { label: '1/4', w: Math.max(1, Math.round(n / 4)) },
    { label: '1/3', w: Math.max(1, Math.round(n / 3)) },
    { label: '1/2', w: Math.max(1, Math.round(n / 2)) },
    { label: '2/3', w: Math.max(1, Math.round((n * 2) / 3)) },
    { label: '整行', w: n }
  ]
  return presets.filter((p, i, a) => a.findIndex(x => x.w === p.w) === i)
})

function onLayoutUpdated() {
  // 网格组件在挂载、拖动、缩放后都会触发；加载期间不算修改
  markDirty()
}

/** 面板类型变了，列数跟着变：把现有图表按比例换算到新的列数上，再按新列数整理 */
function rescaleForColumns(items: CanvasItem[], from: number, to: number): CanvasItem[] {
  if (from === to) return items
  if (to <= 4) {
    // 窄屏只有一列宽：每个图表占满一行，保持先后顺序
    return normalizePanelLayout(items.map(it => ({ ...it, x: 0, w: to })), to)
  }
  const ratio = to / from
  return normalizePanelLayout(
    items.map(it => ({ ...it, x: Math.round(it.x * ratio), w: Math.max(1, Math.round(it.w * ratio)) })),
    to
  )
}

/** 切到移动端之前的那份宽屏布局：移动端每个图表占满一行，切回来时按它换算，不至于全部变成通栏 */
let wideLayout: { colNum: number; items: CanvasItem[] } | null = null

watch(() => form.value.panelType, (type, oldType) => {
  if (loadingPanel || canvasItems.value.length === 0 || !oldType) return
  const from = getPanelGrid(oldType).colNum
  const to = getPanelGrid(type).colNum
  if (from > 4 && to <= 4) {
    wideLayout = { colNum: from, items: canvasItems.value.map(it => ({ ...it })) }
    canvasItems.value = rescaleForColumns(canvasItems.value, from, to)
  } else if (from <= 4 && to > 4 && wideLayout) {
    canvasItems.value = rescaleForColumns(wideLayout.items.map(it => ({ ...it })), wideLayout.colNum, to)
  } else {
    canvasItems.value = rescaleForColumns(canvasItems.value, from, to)
  }
  markDirty()
})

// ---------- 取数 ----------
async function renderItem(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (!item?.chartId) return

  const { params, unbound } = buildChartParams(filterRoles.value, filterValues.value, item.bindings)
  // 设计器里不强制必填：没选值也照常出图，方便排布（实际页面会提示先选择）
  const relaxed = params.map(p => ({ ...p, required: false }))
  const hints = unbound.length > 0 ? [`筛选器未绑定字段：${unbound.join('、')}，对该图表不生效`] : []

  try {
    const res = await queryChart(item.chartId, { params: relaxed, skipCache: true })
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        results.value.delete(itemKey)
        itemHints.value.set(itemKey, [`请选择：${res.data.pendingParams.join('、')}`])
        return
      }
      results.value.set(itemKey, res.data)
      item.spec = res.data.specJson ? JSON.parse(res.data.specJson) : null
      itemHints.value.set(itemKey, hints)
    } else {
      results.value.delete(itemKey)
      itemHints.value.set(itemKey, [res.message || '取数失败'])
    }
  } catch (e) {
    console.error('面板图表取数失败', itemKey, e)
    results.value.delete(itemKey)
    itemHints.value.set(itemKey, ['取数失败'])
  }
}

async function applyFilters() {
  refreshing.value = true
  try {
    await Promise.all(canvasItems.value.map(item => renderItem(item.i)))
  } finally {
    refreshing.value = false
  }
}

// ---------- 选中图表的筛选绑定（要该图表数据集的字段） ----------
const itemFieldsCache = ref<Map<number, DatasetField[]>>(new Map())
const selectedItemFields = computed<DatasetField[]>(() =>
  selectedItem.value ? (itemFieldsCache.value.get(selectedItem.value.chartId) || []) : []
)
const bindingFieldLabel = (f: DatasetField) =>
  f.fieldAlias && f.fieldAlias !== f.fieldName ? `${f.fieldAlias} (${f.fieldName})` : f.fieldName

async function loadItemFields(chartId: number) {
  if (!chartId || itemFieldsCache.value.has(chartId)) return
  try {
    const res = await getChartDetail(chartId)
    if (res.code === 0 && res.data) itemFieldsCache.value.set(chartId, res.data.fields || [])
  } catch (e) {
    console.error('加载图表字段失败', e)
  }
}

watch(selectedItem, (item) => {
  if (item) loadItemFields(item.chartId)
})

function setSelectedBinding(roleId: string, field: string) {
  const item = selectedItem.value
  if (!item) return
  if (field) item.bindings[roleId] = field
  else delete item.bindings[roleId]
  markDirty()
  renderItem(item.i)
}

// ---------- 右侧配置区的页签 ----------
const activeTab = ref<'panel' | 'filters' | 'item'>('panel')

function openItemSettings(item: CanvasItem) {
  selectedKey.value = item.i
  activeTab.value = 'item'
}

const chartDesignerUrl = computed(() => {
  const item = selectedItem.value
  return item?.chartId ? router.resolve({ name: 'ChartDesign', params: { id: item.chartId } }).href : ''
})

// ---------- 图表库 ----------
const chartList = ref<Chart[]>([])
const libraryKeyword = ref('')
const libraryCategory = ref('')

const categoryOf = (c: Chart) => (c.category || '').trim()
const libraryCategories = computed(() => [...new Set(chartList.value.map(categoryOf).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'zh-CN')))
const libraryCharts = computed(() => {
  const kw = libraryKeyword.value.trim().toLowerCase()
  return chartList.value.filter(c => {
    if (libraryCategory.value === '__none__' && categoryOf(c)) return false
    if (libraryCategory.value && libraryCategory.value !== '__none__' && categoryOf(c) !== libraryCategory.value) return false
    if (kw && !`${c.name} ${c.datasetName || ''}`.toLowerCase().includes(kw)) return false
    return true
  })
})

async function loadCharts() {
  try {
    const res = await getChartList()
    if (res.code === 0) chartList.value = res.data || []
  } catch (e) {
    console.error(e)
  }
}

// ---------- 加载 / 保存 ----------
onMounted(async () => {
  window.addEventListener('keydown', onKeydown)
  window.addEventListener('beforeunload', onBeforeUnload)
  clockTimer = setInterval(() => {
    nowText.value = new Date().toLocaleString('zh-CN')
  }, 1000)
  await loadCharts()
  if (route.params.id) {
    panelId.value = Number(route.params.id)
    await loadPanel(panelId.value)
  }
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('beforeunload', onBeforeUnload)
  if (clockTimer) clearInterval(clockTimer)
  results.value.clear()
})

async function loadPanel(id: number) {
  let ok = false
  loadingPanel = true
  try {
    const res = await getPanelDetail(id)
    if (res.code === 0 && res.data) {
      ok = true
      form.value = {
        name: res.data.name,
        panelType: res.data.panelType || 'pc_dashboard',
        remark: res.data.remark || ''
      }
      // 面板配置 v2（v1 globalFilters 自动迁移）
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      linkageEnabled.value = cfg.linkageEnabled
      filterValues.value = {}
      applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)

      const colNum = getPanelGrid(form.value.panelType).colNum
      // 按网格规则整理一次：旧数据缺 x/y、面板类型改过列数的也能正常排开（预览页用的是同一规则）
      canvasItems.value = normalizePanelLayout(res.data.items.map((item: PanelItem, index: number) => {
        const l = JSON.parse(item.layoutJson || '{}')
        return {
          i: `item-${item.chartId}-${index}`,
          chartId: item.chartId || 0,
          chartName: item.chartName || '',
          chartType: item.chartType || 'bar',
          x: l.x ?? 0,
          y: l.y ?? index * 4,
          w: l.w ?? 6,
          h: l.h ?? 8,
          static: l.static === true,
          bindings: parseItemBindings(item.configJson),
          spec: null
        }
      }), colNum)
      await nextTick()
      await applyFilters()
      await nextTick()
    } else {
      ElMessage.error(res.message || '加载面板失败')
    }
  } catch (e) {
    console.error(e)
    ElMessage.error('加载面板失败')
  } finally {
    loadingPanel = false
    dirty.value = false
  }
  return ok
}

async function handleSave(): Promise<boolean> {
  if (!form.value.name) {
    ElMessage.warning('请填写面板名称')
    return false
  }
  saving.value = true
  try {
    const items: PanelItemUpdate[] = canvasItems.value.map((item, i) => ({
      chartId: item.chartId,
      // 锁定状态跟着布局保存（只对编辑器有意义，展示页面不读它）
      layoutJson: JSON.stringify({ x: item.x, y: item.y, w: item.w, h: item.h, ...(item.static ? { static: true } : {}) }),
      configJson: JSON.stringify({ bindings: item.bindings }),
      sortOrder: i + 1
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
    let ok = false
    let message = ''
    if (panelId.value) {
      const res = await updatePanel(panelId.value, payload)
      ok = res.code === 0
      message = res.message || ''
    } else {
      const res = await createPanel({ name: form.value.name, panelType: form.value.panelType, remark: form.value.remark })
      if (res.code !== 0 || !res.data) {
        message = res.message || ''
      } else {
        panelId.value = res.data as number
        const saved = await updatePanel(panelId.value, payload)
        ok = saved.code === 0
        message = saved.message || ''
        // 切到编辑模式的地址（不刷新页面）
        if (ok) router.replace({ name: 'PanelDesign', params: { id: panelId.value } })
      }
    }
    if (ok) {
      dirty.value = false
      ElMessage.success('保存成功')
    } else {
      ElMessage.error(message || '保存失败')
    }
    return ok
  } catch (e) {
    console.error(e)
    ElMessage.error('保存失败')
    return false
  } finally {
    saving.value = false
  }
}

/** 新窗口打开实际页面：大屏类型打开大屏页，移动端类型打开手机面板页，其余打开预览页 */
async function openPreview() {
  if (!panelId.value || dirty.value) {
    try {
      await ElMessageBox.confirm('面板有未保存的修改，先保存再预览？', '预览', { confirmButtonText: '保存并预览' })
    } catch {
      return
    }
    if (!(await handleSave())) return
  }
  const target = form.value.panelType === 'big_screen'
    ? { name: 'Screen', params: { id: panelId.value } }
    : form.value.panelType === 'mobile'
      ? { name: 'MobilePanel', params: { id: panelId.value } }
      : { name: 'PanelPreview', params: { id: panelId.value } }
  window.open(router.resolve(target).href, '_blank')
}

function goBack() {
  router.push({ name: 'Panel' })
}

// 名称/类型/备注、筛选器、联动开关变了都算修改（图表的拖动、缩放由网格事件标记）
watch([form, filterRoles, linkageEnabled], () => markDirty(), { deep: true })

/** 选中图表后按 Delete / Backspace 移除（光标在输入框里、或有弹窗打开时不处理） */
function onKeydown(e: KeyboardEvent) {
  if (e.key !== 'Delete' && e.key !== 'Backspace') return
  const target = e.target
  if (target instanceof Element) {
    if (['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName) || (target as HTMLElement).isContentEditable) return
    if (target.closest('.el-select, .el-input, .el-textarea')) return
  }
  // 弹窗（确认框、对话框、抽屉）打开时按键不是冲着画布来的
  if ([...document.querySelectorAll('.el-overlay')].some(el => getComputedStyle(el).display !== 'none')) return
  if (!selectedKey.value) return
  e.preventDefault()
  removeItem(selectedKey.value)
}

function onBeforeUnload(e: BeforeUnloadEvent) {
  if (!dirty.value) return
  e.preventDefault()
  e.returnValue = ''
}

onBeforeRouteLeave(async () => {
  if (!dirty.value) return true
  try {
    await ElMessageBox.confirm('面板有未保存的修改，确定离开吗？', '提示', { type: 'warning' })
    return true
  } catch {
    return false
  }
})
</script>

<template>
  <div class="panel-design" :class="{ 'is-resizing': !!resizing }">
    <div class="design-header">
      <el-button text @click="goBack">← 返回</el-button>
      <span class="title">{{ panelId ? '编辑面板' : '新建面板' }}{{ dirty ? ' *' : '' }}</span>
      <div class="actions">
        <el-button :icon="View" @click="openPreview">预览</el-button>
        <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
      </div>
    </div>

    <div class="design-body">
      <!-- 左栏收起后留一条窄边，点一下展开 -->
      <div v-if="layout.hideLeft" class="side-bar" title="展开图表库" @click="layout.hideLeft = false">
        <el-icon><DArrowRight /></el-icon>
      </div>

      <!-- 左：图表库（点击加入面板） -->
      <template v-if="!layout.hideLeft">
      <div class="left" :style="{ width: layout.left + 'px' }">
        <el-card shadow="never" class="lib-card">
          <template #header>
            <div class="card-head">
              <span class="pt">图表库 <span class="cnt">{{ chartList.length }}</span></span>
              <el-icon class="panel-toggle" title="收起图表库" @click="layout.hideLeft = true"><DArrowLeft /></el-icon>
            </div>
          </template>
          <el-input v-model="libraryKeyword" size="small" clearable placeholder="搜索图表 / 数据集" :prefix-icon="Search" />
          <el-select
            v-if="libraryCategories.length > 0"
            v-model="libraryCategory"
            size="small"
            clearable
            placeholder="全部分类"
            style="width: 100%; margin-top: 8px"
          >
            <el-option label="未分类" value="__none__" />
            <el-option v-for="c in libraryCategories" :key="c" :label="c" :value="c" />
          </el-select>
          <div class="hint line">点击图表加入面板</div>
          <div class="lib-list">
            <div v-if="libraryCharts.length === 0" class="hint block">没有匹配的图表</div>
            <div
              v-for="c in libraryCharts"
              :key="c.id"
              class="lib-item"
              :class="{ used: chartsOnCanvas.has(c.id) }"
              :title="c.name"
              @click="addChart(c)"
            >
              <span class="lib-type">{{ chartTypeLabel(c.chartType) }}</span>
              <span class="lib-name">{{ c.name }}</span>
              <el-icon class="add-icon"><Plus /></el-icon>
            </div>
          </div>
        </el-card>
      </div>
      <div class="splitter" title="拖动调整宽度，双击恢复默认" @mousedown="startResize('left', $event)" @dblclick="resetLayout"></div>
      </template>

      <!-- 中：所见即所得的画布 -->
      <div class="center">
        <div class="canvas-toolbar">
          <div class="tool-left">
            <el-switch v-model="canvasEditable.isDraggable" active-text="可拖拽" inline-prompt size="small" />
            <el-switch v-model="canvasEditable.isResizable" active-text="可调整" inline-prompt size="small" />
            <span class="hint"><el-icon class="hint-icon"><Rank /></el-icon>拖卡片标题栏移动，拖右下角调整大小</span>
          </div>
          <div class="tool-right">
            <!-- 大屏页面本身没有筛选栏：筛选值在这里给，用来出数据 -->
            <ParamFilterBar v-if="form.panelType !== 'pc_dashboard' && filterRoles.length > 0" v-model="filterValues" :roles="filterRoles" @apply="applyFilters" />
            <el-button size="small" :icon="RefreshRight" :loading="refreshing" @click="applyFilters">刷新数据</el-button>
          </div>
        </div>

        <div class="canvas-scroll" @mousedown.self="selectedKey = ''">
          <!-- 模拟实际页面：页头 + 网格；卡片组件和网格参数与预览页/大屏页相同 -->
          <div class="panel-page" :class="pageClass" @mousedown.self="selectedKey = ''">
            <div v-if="form.panelType === 'big_screen'" class="page-header screen-header">
              <h2 class="screen-title">{{ form.name || '大屏标题' }}</h2>
              <div class="screen-time">{{ nowText }}</div>
            </div>
            <div v-else class="page-header">
              <h2>{{ form.name || '未命名面板' }}</h2>
              <ParamFilterBar v-model="filterValues" :roles="filterRoles" @apply="applyFilters">
                <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
              </ParamFilterBar>
              <div v-if="missingRequired.length" class="design-hint">
                必填筛选器（{{ missingRequired.join('、') }}）还没选值：实际页面会提示先选择，设计器里照常显示数据
              </div>
              <div v-if="activeParams.length" class="active-params">
                <el-tag v-for="p in activeParams" :key="p.id" size="small" type="info" effect="plain">{{ p.label }}：{{ p.text }}</el-tag>
              </div>
            </div>

            <div class="page-grid" :class="{ empty: canvasItems.length === 0 }" :style="panelGridVars(grid)">
              <el-empty v-if="canvasItems.length === 0" class="canvas-empty" description="点击左侧图表库，把图表加到面板里" />
              <GridLayout
                v-else
                v-model:layout="canvasItems"
                :col-num="grid.colNum"
                :row-height="grid.rowHeight"
                :margin="grid.margin"
                :is-draggable="canvasEditable.isDraggable"
                :is-resizable="canvasEditable.isResizable"
                :vertical-compact="true"
                @layout-updated="onLayoutUpdated"
              >
                <GridItem
                  v-for="item in canvasItems"
                  :key="item.i"
                  :i="item.i"
                  :x="item.x"
                  :y="item.y"
                  :w="item.w"
                  :h="item.h"
                  :static="item.static"
                  drag-allow-from=".panel-card__head"
                  drag-ignore-from=".no-drag"
                  resize-ignore-from=".no-drag"
                >
                  <div class="canvas-item" :class="{ selected: selectedKey === item.i, locked: item.static }" @mousedown="selectedKey = item.i">
                    <PanelCard
                      editable
                      :variant="form.panelType === 'big_screen' ? 'screen' : 'card'"
                      :title="item.chartName"
                      :chart-type="item.chartType"
                      :result="results.get(item.i) || null"
                      :spec="item.spec"
                      :locked="!!item.static"
                      :hints="itemHints.get(item.i) || []"
                      @chart-click="selectedKey = item.i"
                    >
                      <template #overlay>
                        <div class="item-toolbar no-drag">
                          <span class="size-text">{{ item.w }}×{{ item.h }}</span>
                          <el-button link size="small" :type="item.static ? 'warning' : 'info'" :title="item.static ? '解锁位置' : '锁定位置'" @click="toggleLock(item)">
                            <el-icon><Lock v-if="item.static" /><Unlock v-else /></el-icon>
                          </el-button>
                          <el-button link size="small" type="primary" title="尺寸与筛选绑定" @click="openItemSettings(item)">
                            <el-icon><Setting /></el-icon>
                          </el-button>
                          <el-button link size="small" type="danger" title="从面板移除" @click="removeItem(item.i)">
                            <el-icon><Delete /></el-icon>
                          </el-button>
                        </div>
                      </template>
                    </PanelCard>
                  </div>
                </GridItem>
              </GridLayout>
            </div>
          </div>
        </div>
      </div>

      <!-- 右：设置 -->
      <template v-if="!layout.hideRight">
      <div class="splitter" title="拖动调整宽度，双击恢复默认" @mousedown="startResize('right', $event)" @dblclick="resetLayout"></div>
      <div class="right" :style="{ width: layout.right + 'px' }">
        <el-card shadow="never">
          <template #header>
            <div class="card-head">
              <span class="pt">面板设置</span>
              <el-icon class="panel-toggle" title="收起设置区" @click="layout.hideRight = true"><DArrowRight /></el-icon>
            </div>
          </template>

          <div class="config-nav">
            <button type="button" class="config-nav-btn" :class="{ active: activeTab === 'panel' }" @click="activeTab = 'panel'">面板</button>
            <button type="button" class="config-nav-btn" :class="{ active: activeTab === 'filters' }" @click="activeTab = 'filters'">
              筛选器{{ filterRoles.length ? ` ${filterRoles.length}` : '' }}
            </button>
            <button type="button" class="config-nav-btn" :class="{ active: activeTab === 'item' }" @click="activeTab = 'item'">图表设置</button>
          </div>

          <!-- 面板 -->
          <div v-show="activeTab === 'panel'" class="config-pane">
            <el-form label-position="top" size="default" @submit.prevent>
              <el-form-item label="面板名称" required>
                <el-input v-model="form.name" placeholder="输入面板名称" />
              </el-form-item>
              <el-form-item label="面板类型">
                <el-select v-model="form.panelType" style="width: 100%">
                  <el-option label="PC仪表盘" value="pc_dashboard" />
                  <el-option label="大屏" value="big_screen" />
                  <el-option label="移动端" value="mobile" />
                </el-select>
                <div class="hint">网格 {{ grid.colNum }} 列 × 行高 {{ grid.rowHeight }}px，按面板类型固定，与实际页面一致</div>
              </el-form-item>
              <el-form-item label="点击图表联动其它图表">
                <el-switch v-model="linkageEnabled" />
              </el-form-item>
              <el-form-item label="备注">
                <el-input v-model="form.remark" type="textarea" :rows="3" placeholder="备注说明" />
              </el-form-item>
            </el-form>
          </div>

          <!-- 筛选器 -->
          <div v-show="activeTab === 'filters'" class="config-pane">
            <div v-if="filterRoles.length > 0" class="filter-rows">
              <div
                v-for="(filter, idx) in filterRoles"
                :key="filter.id"
                class="filter-row-item"
                :class="{ active: editingFilterId === filter.id }"
                @click="editingFilterId = filter.id"
              >
                <span class="fr-label" :title="filter.label">{{ filter.label || '未命名筛选器' }}</span>
                <el-tag size="small" effect="plain">{{ roleLabel[filter.role] || filter.role }}</el-tag>
                <span v-if="filter.required" class="fr-required">必填</span>
                <el-icon class="rm" title="删除筛选器" @click.stop="removeGlobalFilter(idx)"><Close /></el-icon>
              </div>
            </div>
            <el-button type="primary" link size="small" :icon="Plus" @click="addGlobalFilter">添加筛选器</el-button>

            <el-form v-if="editingFilter" label-position="top" size="small" class="filter-form" @submit.prevent>
              <el-form-item label="显示名称">
                <el-input v-model="editingFilter.label" placeholder="筛选器名称" />
              </el-form-item>
              <el-form-item label="角色">
                <el-select v-model="editingFilter.role" style="width: 100%" @change="onFilterStructChanged">
                  <el-option v-for="r in roleOptions" :key="r.value" :label="`角色：${r.label}`" :value="r.value" />
                </el-select>
              </el-form-item>
              <el-form-item label="控件类型">
                <el-select v-model="editingFilter.type" style="width: 100%" @change="onFilterStructChanged">
                  <el-option label="输入框" value="input" />
                  <el-option label="下拉选择" value="select" />
                  <el-option label="日期" value="date" />
                  <el-option label="日期范围" value="daterange" />
                </el-select>
              </el-form-item>
              <el-form-item label="选项来源">
                <el-select v-model="editingFilter.optionsSource" style="width: 100%" placeholder="选项来源">
                  <el-option label="选项：固定列表" value="static" />
                  <el-option label="选项：组织树" value="orgTree" />
                  <el-option label="选项：数据集字段去重值" value="datasetField" />
                </el-select>
              </el-form-item>
              <el-form-item v-if="editingFilter.optionsSource === 'datasetField'" label="取值的数据集">
                <el-select
                  :model-value="editingFilter.optionsDatasetId"
                  filterable
                  placeholder="选择数据集"
                  style="width: 100%"
                  @visible-change="(visible: boolean) => visible && loadDatasetOptionsForFilter()"
                  @update:model-value="(v: number) => onOptionsDatasetChange(editingFilter!, v)"
                >
                  <el-option v-for="d in datasetOptions" :key="d.id" :label="d.name" :value="d.id" />
                </el-select>
              </el-form-item>
              <el-form-item v-if="editingFilter.optionsSource === 'datasetField' && editingFilter.optionsDatasetId" label="取值字段">
                <el-select v-model="editingFilter.optionsField" :loading="optionsFieldLoading" filterable placeholder="选择取值字段" style="width: 100%">
                  <el-option v-for="f in datasetFieldsOf(editingFilter)" :key="f.id" :label="f.fieldAlias || f.fieldName" :value="f.fieldName" />
                </el-select>
              </el-form-item>
              <el-form-item v-if="editingFilter.type === 'select' && (editingFilter.optionsSource || 'static') === 'static'" label="选项（逗号分隔）">
                <el-input
                  :model-value="Array.isArray(editingFilter.options) ? editingFilter.options.join(',') : (editingFilter.options || '')"
                  placeholder="选项，逗号分隔"
                  @update:model-value="(v: string) => editingFilter!.options = v.split(',')"
                />
              </el-form-item>
              <div class="filter-flags">
                <el-checkbox v-model="editingFilter.required">必填</el-checkbox>
                <el-checkbox v-if="editingFilter.type === 'select' || editingFilter.role === 'org' || editingFilter.role === 'dept'" v-model="editingFilter.multi">多选</el-checkbox>
              </div>
              <el-form-item label="默认值">
                <el-select v-model="editingFilter.defaultSource" style="width: 100%" placeholder="默认值">
                  <el-option v-for="o in defaultSourceOptions.filter(o => filterDefaultApplies(editingFilter!, o.value))" :key="o.value" :label="o.label" :value="o.value" />
                </el-select>
              </el-form-item>
              <el-form-item v-if="editingFilter.defaultSource === 'fixed'" label="默认值">
                <el-input v-model="editingFilter.defaultValue" placeholder="多值逗号分隔；机构/科室填组织节点ID" />
              </el-form-item>
            </el-form>
            <div v-else-if="filterRoles.length > 0" class="hint">点击上面的筛选器进行编辑</div>
            <div v-else class="hint">面板还没有筛选器。添加后，画布顶部会显示筛选栏（与实际页面一致）</div>

            <el-alert type="info" :closable="false" style="margin-top: 12px">
              <template #title>
                机构/科室取值是组织节点，服务端会翻译成业务取值并核对数据范围；时间/机构/科室/医生按数据集的参数字段映射自动匹配，
                名字对不上时在"图表设置"里给对应图表手动指定字段。
              </template>
            </el-alert>
          </div>

          <!-- 选中的图表 -->
          <div v-show="activeTab === 'item'" class="config-pane">
            <template v-if="selectedItem">
              <div class="item-info">
                <div class="item-name" :title="selectedItem.chartName">{{ selectedItem.chartName }}</div>
                <div class="item-sub">
                  <el-tag size="small" effect="plain">{{ chartTypeLabel(selectedItem.chartType) }}</el-tag>
                  <a v-if="canDesignChart && chartDesignerUrl" class="link" :href="chartDesignerUrl" target="_blank" rel="noopener">在图表设计器中打开</a>
                </div>
              </div>

              <el-form label-position="top" size="small" @submit.prevent>
                <el-form-item label="宽度（占几列）">
                  <div class="preset-row">
                    <el-button
                      v-for="p in widthPresets"
                      :key="p.w"
                      size="small"
                      :type="selectedItem.w === p.w ? 'primary' : 'default'"
                      @click="setItemSize({ w: p.w })"
                    >{{ p.label }}</el-button>
                  </div>
                  <el-input-number :model-value="selectedItem.w" :min="1" :max="grid.colNum" @update:model-value="setSelectedWidth" />
                </el-form-item>
                <el-form-item label="高度（占几行）">
                  <el-input-number :model-value="selectedItem.h" :min="2" :max="60" @update:model-value="setSelectedHeight" />
                </el-form-item>
                <el-form-item label="锁定位置（锁定后不能拖动和缩放）">
                  <el-switch :model-value="!!selectedItem.static" @update:model-value="toggleSelectedLock" />
                </el-form-item>
              </el-form>

              <el-divider border-style="dashed" style="margin: 8px 0 14px" />

              <div class="sub-title">筛选绑定</div>
              <div class="hint">面板的每个筛选器对应这个图表数据集里的哪个字段；不绑定则按名称自动匹配</div>
              <el-empty v-if="filterRoles.length === 0" description="面板还没有筛选器" :image-size="50" />
              <el-form v-else label-position="top" size="small" @submit.prevent>
                <el-form-item v-for="fr in filterRoles" :key="fr.id" :label="`${fr.label || '未命名筛选器'}（${typeLabel[fr.type] || fr.type}）`">
                  <el-select
                    :model-value="selectedItem.bindings[fr.id] || ''"
                    placeholder="自动匹配"
                    clearable
                    filterable
                    style="width: 100%"
                    @update:model-value="(v: string) => setSelectedBinding(fr.id, v || '')"
                  >
                    <el-option v-for="f in selectedItemFields" :key="f.id" :label="bindingFieldLabel(f)" :value="f.fieldName" />
                  </el-select>
                </el-form-item>
              </el-form>

              <el-button type="danger" plain :icon="Delete" style="width: 100%; margin-top: 14px" @click="removeItem(selectedItem.i)">从面板移除</el-button>
            </template>
            <div v-else class="hint block">点击画布中的图表，在这里设置它的尺寸和筛选绑定</div>
          </div>
        </el-card>
      </div>
      </template>
      <div v-else class="side-bar" title="展开设置区" @click="layout.hideRight = false">
        <el-icon><DArrowLeft /></el-icon>
      </div>
    </div>
  </div>
</template>

<style scoped lang="scss">
.pt { font-weight: 600; font-size: 14px; }
.cnt { font-weight: 400; font-size: 12px; color: #a8abb2; }
.hint { color: #909399; font-size: 12px; }
.hint.block { padding: 18px 4px; text-align: center; line-height: 1.7; }
.hint.line { margin-top: 6px; }
.card-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; }

.panel-design {
  height: 100%;
  display: flex;
  flex-direction: column;
  background: #f0f2f5;
  &.is-resizing { cursor: col-resize; user-select: none; }
}
.design-header {
  display: flex; align-items: center; gap: 12px; padding: 10px 20px;
  background: #fff; border-bottom: 1px solid #e4e7ed;
  .title { font-weight: 600; font-size: 16px; color: #303133; flex: 1; }
  .actions { display: flex; gap: 8px; }
}
.design-body { flex: 1; display: flex; padding: 12px; overflow: hidden; }

.side-bar {
  flex: 0 0 18px; margin: 0 2px; display: flex; align-items: center; justify-content: center;
  color: #909399; background: #fff; border-radius: 6px; cursor: pointer;
  &:hover { color: #409eff; background: #ecf5ff; }
}
.splitter {
  flex: 0 0 6px; margin: 0 3px; position: relative; cursor: col-resize; border-radius: 3px;
  &::after { content: ''; position: absolute; left: 2px; top: 0; bottom: 0; width: 2px; border-radius: 1px; background: #dcdfe6; }
  &:hover::after, .is-resizing &::after { background: #409eff; }
}
.panel-toggle { cursor: pointer; color: #909399; font-size: 16px; vertical-align: middle; &:hover { color: #409eff; } }

// ---------- 左：图表库 ----------
.left { flex: 0 0 auto; min-width: 0; display: flex; }
.lib-card {
  width: 100%; display: flex; flex-direction: column;
  :deep(.el-card__header) { padding: 10px 12px; }
  :deep(.el-card__body) { flex: 1; min-height: 0; padding: 12px; overflow-y: auto; }
}
.lib-list { margin-top: 4px; }
.lib-item {
  display: flex; align-items: center; gap: 6px; padding: 7px 8px; margin-bottom: 4px;
  border-radius: 6px; border: 1px solid transparent; cursor: pointer; user-select: none;
  &:hover { background: #ecf5ff; border-color: #d9ecff; }
  &.used { border-color: #ebeef5; background: #fafafa; }
  .lib-type {
    flex-shrink: 0; font-size: 11px; line-height: 18px; padding: 0 6px; border-radius: 9px;
    color: #409eff; background: #ecf5ff; white-space: nowrap;
  }
  .lib-name { flex: 1; min-width: 0; font-size: 13px; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .add-icon { opacity: 0; color: #409eff; }
  &:hover .add-icon { opacity: 1; }
}

// ---------- 中：画布 ----------
.center { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.canvas-toolbar {
  display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap;
  padding: 8px 12px; background: #fff; border: 1px solid #e4e7ed; border-bottom: none; border-radius: 8px 8px 0 0;
  .tool-left { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; }
  .tool-right { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
  .hint-icon { vertical-align: -2px; margin-right: 3px; }
}
.canvas-scroll { flex: 1; min-height: 0; overflow: auto; background: #e9ecf1; border: 1px solid #e4e7ed; border-top: none; border-radius: 0 0 8px 8px; }

// 模拟实际页面
.panel-page {
  min-height: 100%; box-sizing: border-box; background: #f0f2f5;
  &.is-screen { background: #0a1628; padding: 12px; }
  &.is-mobile {
    width: 390px; margin: 16px auto; min-height: calc(100% - 32px); box-sizing: content-box;
    border: 10px solid #1f2d3d; border-radius: 28px; background: #fff;
  }
}
.page-header {
  background: #fff; padding: 14px 20px; margin-bottom: 12px;
  h2 { margin: 0 0 10px 0; font-size: 18px; }
  .design-hint { margin-top: 8px; font-size: 12px; color: #e6a23c; }
  .active-params { margin-top: 8px; display: flex; flex-wrap: wrap; gap: 6px; }
}
.is-mobile .page-header { padding: 12px 12px 10px; }
.screen-header {
  text-align: center; padding: 8px 0 12px; background: transparent; margin-bottom: 0;
  .screen-title { margin: 0; color: #00d4ff; font-size: 24px; letter-spacing: 4px; }
  .screen-time { font-size: 13px; color: rgba(0, 212, 255, 0.5); margin-top: 4px; }
}
.page-grid {
  position: relative;
  &.empty { min-height: 420px; display: flex; align-items: center; justify-content: center; }
}
// 网格组件按"容器宽 − (列数+1)×间距"算列宽，四周各留一个间距（预览页、大屏页同一规则）：这里把间距补进水平内边距，列宽和位置就与实际页面一致
.is-pc .page-grid { padding: 0 calc(12px - var(--gap-x)) 12px calc(12px + var(--gap-x)); }
.is-screen .page-grid { padding: 0 calc(12px - var(--gap-x)) 0 calc(12px + var(--gap-x)); }
.is-mobile .page-grid { padding: 0 8px 8px; }
.canvas-empty { grid-column: 1 / -1; }

// 网格组件：项目里没有引入它的样式表，定位靠组件的内联样式，交互细节在这里补
:deep(.vgl-layout) { position: relative; transition: height 200ms ease; }
:deep(.vgl-item) {
  touch-action: none;
  transition: all 200ms ease;
  transition-property: left, top, right, width, height, transform;
}
:deep(.vgl-item--dragging), :deep(.vgl-item--resizing) { transition: none; z-index: 30; }
:deep(.vgl-item--placeholder) { opacity: 0.35; }
:deep(.vgl-item__resizer) {
  position: absolute; width: 18px; height: 18px; right: 2px; bottom: 2px; cursor: se-resize;
  border-right: 3px solid #a0cfff; border-bottom: 3px solid #a0cfff; border-radius: 0 0 6px 0;
}
:deep(.vgl-item__resizer:hover) { border-color: #409eff; }

.canvas-item { height: 100%; }
.canvas-item.selected :deep(.panel-card) { outline: 2px solid #409eff; outline-offset: -2px; }
.canvas-item.locked :deep(.panel-card) { outline: 2px dashed #e6a23c; outline-offset: -2px; }

// 悬浮工具条：不占卡片空间，移上去或选中时出现
.item-toolbar {
  position: absolute; top: 5px; right: 8px; z-index: 5; display: none; align-items: center; gap: 2px;
  padding: 0 2px; border-radius: 6px; background: rgba(255, 255, 255, 0.94); box-shadow: 0 1px 6px rgba(0, 0, 0, 0.14);
  // 尺寸只在拖动缩放时显示（平时在右侧"图表设置"里看）
  .size-text { display: none; font-size: 11px; color: #606266; padding: 0 4px; }
}
.canvas-item:hover .item-toolbar, .canvas-item.selected .item-toolbar { display: inline-flex; }
.page-grid :deep(.vgl-item--resizing) .item-toolbar .size-text { display: inline; }
// 工具条出现时标题栏让出位置，避免盖住标题
.canvas-item:hover :deep(.panel-card__head), .canvas-item.selected :deep(.panel-card__head) { padding-right: 84px; }
.page-grid :deep(.vgl-item--resizing) .panel-card__head { padding-right: 124px; }
.canvas-item :deep(.panel-card--screen) .item-toolbar { background: rgba(4, 28, 58, 0.94); }

// ---------- 右：设置 ----------
.right {
  flex: 0 0 auto; display: flex; flex-direction: column; overflow-y: auto; background: #fff;
  :deep(.el-card) { width: 100%; box-shadow: none; }
  :deep(.el-card__header) { padding: 10px 12px; }
  :deep(.el-card__body) { padding: 12px; }
}
.config-nav { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 6px; margin-bottom: 14px; }
.config-nav-btn {
  padding: 6px 4px; font-size: 12px; line-height: 18px; border: 1px solid #dcdfe6; background: #fff; color: #606266;
  border-radius: 6px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  &:hover { color: #409eff; border-color: #c6e2ff; background: #ecf5ff; }
  &.active { color: #fff; background: #409eff; border-color: #409eff; font-weight: 600; }
}
.filter-rows { margin-bottom: 4px; }
.filter-row-item {
  display: flex; align-items: center; gap: 8px; padding: 7px 8px; margin-bottom: 4px;
  border: 1px solid #ebeef5; border-radius: 6px; cursor: pointer; font-size: 13px;
  &:hover { border-color: #c6e2ff; }
  &.active { border-color: #409eff; background: #ecf5ff; }
  .fr-label { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .fr-required { font-size: 11px; color: #f56c6c; }
  .rm { cursor: pointer; color: #909399; &:hover { color: #f56c6c; } }
}
.filter-form { margin-top: 12px; }
.filter-flags { display: flex; gap: 16px; margin-bottom: 12px; }
.item-info { margin-bottom: 12px; }
.item-name { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.item-sub { display: flex; align-items: center; gap: 10px; margin-top: 6px; }
.link { font-size: 12px; color: #409eff; text-decoration: none; &:hover { text-decoration: underline; } }
.preset-row { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 6px; }
.sub-title { font-size: 13px; font-weight: 600; color: #303133; margin-bottom: 4px; }
</style>
