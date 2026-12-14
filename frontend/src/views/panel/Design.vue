<script setup lang="ts">
import { ref, reactive, computed, watch, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import {
  Close, DArrowLeft, DArrowRight, DataBoard, Delete, Hide, Iphone, Lock,
  Monitor, Plus, Rank, RefreshLeft, RefreshRight, Search, Setting, Unlock, View, WarningFilled, ZoomIn, ZoomOut
} from '@element-plus/icons-vue'
import { GridLayout, GridItem } from 'grid-layout-plus'
import { getChartList, getChartDetail, queryChart, type Chart, type ChartQueryResult } from '@/api/chart'
import { getDatasetList, getDatasetDetail, type DatasetField } from '@/api/dataset'
import {
  getPanelDetail, createPanel, updatePanel, parsePanelConfig, parseItemBindings, defaultPanelDevices,
  type PanelItem, type PanelItemUpdate, type FilterRole, type PanelDevicesConfig
} from '@/api/panel'
import PanelCard from '@/components/panel/PanelCard.vue'
import PanelScreenHeader from '@/components/panel/PanelScreenHeader.vue'
import PanelMobileHeader from '@/components/panel/PanelMobileHeader.vue'
import { bindingCellState, countMissingBindings, SCREEN_FILTER_POSITIONS } from '@/components/panel/panelConfig'
import {
  PC_MAX_SCALE, PC_MIN_SCALE, PC_WIDTH_OPTIONS, PC_WIDTH_STORAGE_KEY, clampPcScale, formatScale, parsePcCanvasWidth, pcFitScale,
  pcZoomStep, type PcCanvasWidth
} from '@/components/panel/panelCanvas'
import {
  getPanelGrid, normalizePanelLayout, nextLayoutY, defaultItemSize, panelGridVars,
  resolveAllDeviceLayouts, deriveScreenLayout, deriveMobileLayout, serializeLayoutBox,
  screenContentHeight, isScreenOverflow, PANEL_GRID,
  type PanelLayoutItem, type PanelDevice, type DeviceLayoutBox
} from '@/components/panel/panelLayout'
import { PALETTE_PRESETS, SCREEN_BACKGROUNDS, resolveDeviceAppearance } from '@/components/panel/panelTheme'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { getParams, type ParamDef } from '@/api/param'
import { buildChartParams, applyParamDefaults, describeActiveParams, hasValue } from '@/utils/chartParams'
import { renderedFilterRoles } from '@/utils/filterControls'
import { chartTypeLabel } from '@/utils/chartTypes'
import { useSplitLayout } from '@/composables/useSplitLayout'
import { useUserStore } from '@/stores/user'

/**
 * 面板编辑器（所见即所得，一份内容 + 三端独立展示设置）。
 * 顶部切换「电脑 / 大屏 / 手机」：
 *  - 共用图表、筛选器和字段绑定；
 *  - 大屏和手机默认按电脑布局自动派生，拖动/调尺寸/隐藏后成为该端独立布局，互不影响；
 *  - 大屏画布按固定设计稿（1920x1080 或 3840x2160）等比缩小显示，拖动通过 transformScale 跟手；
 *  - 电脑端画布默认也按固定参考宽度（1280）排布再整体缩放，可以切回「自适应」（见 panelCanvas.ts）；
 *  - 三端画布的页头都按实际页面的样子画，筛选控件直接在画布上操作：
 *    电脑是页头筛选栏，大屏在标题栏里（位置可配），手机收在顶栏「筛选」按钮的抽屉里。
 */
const route = useRoute()
const router = useRouter()
const userStore = useUserStore()
const canDesignChart = computed(() => userStore.can('chart.design'))

const panelId = ref<number | null>(null)
const saving = ref(false)
const refreshing = ref(false)
const dirty = ref(false)
/** 加载面板或切换设备期间不记"未保存"，也不误把派生端标成独立布局 */
let loadingPanel = false
let suppressLayoutEvent = false
/** 第一次保存后改地址是自己发起的：内存里就是刚存的那份，编号监听不用重新加载 */
let selfNavigation = false

function markDirty() {
  if (!loadingPanel) dirty.value = true
}

const form = ref({
  name: '',
  remark: ''
})

/** 当前正在编辑的展示端 */
const activeDevice = ref<PanelDevice>('pc')
const devices = ref<PanelDevicesConfig>(defaultPanelDevices())
/** 大屏 / 手机是否已脱离电脑版独立排布（false = 随电脑版自动派生，保存时写 null） */
const customized = ref<{ screen: boolean; mobile: boolean }>({ screen: false, mobile: false })

const deviceTabs: Array<{ key: PanelDevice; label: string }> = [
  { key: 'pc', label: '电脑' },
  { key: 'screen', label: '大屏' },
  { key: 'mobile', label: '手机' }
]
const deviceLabel: Record<PanelDevice, string> = { pc: '电脑', screen: '大屏', mobile: '手机' }

const screenPresets = [
  { label: '1920 × 1080（标准 16:9，推荐）', value: '1920x1080', w: 1920, h: 1080 },
  { label: '3840 × 2160（4K 16:9）', value: '3840x2160', w: 3840, h: 2160 }
]

const screenSizeKey = computed({
  get: () => `${devices.value.screen.designWidth}x${devices.value.screen.designHeight}`,
  set: (v: string) => {
    const found = screenPresets.find(p => p.value === v)
    if (!found) return
    devices.value.screen.designWidth = found.w
    devices.value.screen.designHeight = found.h
    markDirty()
  }
})

/** 切换某端是否启用（至少保留一个展示端） */
function toggleDeviceEnabled(dev: PanelDevice, nextVal: boolean) {
  if (!nextVal) {
    const enabledCount = Number(devices.value.pc.enabled) + Number(devices.value.screen.enabled) + Number(devices.value.mobile.enabled)
    if (enabledCount <= 1 && devices.value[dev].enabled) {
      ElMessage.warning('至少保留一个启用的展示端')
      return
    }
  }
  devices.value[dev].enabled = nextVal
  markDirty()
}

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

function filterDefaultApplies(filter: FilterRole, source: string): boolean {
  if (!source) return true
  if (source === 'currentMonth') return filter.type === 'date' || filter.type === 'daterange'
  if (source === 'currentUserOrg' || source === 'currentUserDept') return filter.role === 'org' || filter.role === 'dept'
  return true
}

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
    for (const c of panelCharts.value) {
      if (c.bindings[removed.id]) delete c.bindings[removed.id]
    }
  }
  markDirty()
  applyFilters()
}

function onFilterStructChanged() {
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
  markDirty()
  applyFilters()
}

/** 画布上画出来的筛选器：引用的参数已被删除/停用的不画（与实际页面一致） */
const canvasFilterRoles = computed(() => renderedFilterRoles(filterRoles.value))

/** 清空筛选取值（回到各筛选器的默认值）并重新取数——画布上大屏标题栏、手机抽屉里的「重置」用 */
function resetFilters() {
  filterValues.value = {}
  applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
  applyFilters()
}

// ---------- 引用全局参数（参数中心） ----------

const paramCenter = ref<ParamDef[]>([])
const paramRefPick = ref('')

async function loadParamCenter() {
  if (paramCenter.value.length) return
  try {
    const res = await getParams()
    if (res.code === 0) paramCenter.value = (res.data || []).filter(p => p.isEnabled)
  } catch { /* 参数中心读不到：下拉为空 */ }
}

/** 本地筛选器能收编成哪个全局参数：同语义角色、启用中的第一个 */
const adoptCandidate = computed(() => {
  const fr = editingFilter.value
  if (!fr || fr.isGlobal || fr.paramCode) return null
  return paramCenter.value.find(p => p.isEnabled && p.role === fr.role) || null
})

/** 引用全局参数：存 {"id":编码,"param":编码}，读取时服务端补全成完整定义（默认值/名称跟着参数中心走） */
function addParamRef(code: string) {
  paramRefPick.value = ''
  if (!code) return
  const p = paramCenter.value.find(x => x.code === code)
  if (!p) return
  if (filterRoles.value.some(fr => fr.paramCode === code || fr.id === code)) {
    ElMessage.info('这个参数已经引用过了')
    return
  }
  filterRoles.value.push({ id: p.code, param: p.code, isGlobal: true, disabled: false } as FilterRole)
  editingFilterId.value = p.code
  markDirty()
  applyFilters()
}

/** 本地筛选器改用全局参数：各图表的绑定键一起改到新编号（参数编码），默认值改为跟随全局 */
function adoptParam(index: number) {
  const fr = filterRoles.value[index]
  if (!fr || fr.paramCode) return
  const p = paramCenter.value.find(x => x.isEnabled && x.role === fr.role)
  if (!p) {
    ElMessage.warning(`参数中心里还没有角色为「${roleLabel[fr.role] || fr.role}」的参数，先去参数中心建一个`)
    return
  }
  const oldId = fr.id
  for (const c of panelCharts.value) {
    if (c.bindings[oldId]) {
      c.bindings[p.code] = c.bindings[oldId]
      delete c.bindings[oldId]
    }
  }
  delete filterValues.value[oldId]
  filterRoles.value.splice(index, 1, { id: p.code, param: p.code, isGlobal: true, disabled: false } as FilterRole)
  if (editingFilterId.value === oldId) editingFilterId.value = p.code
  markDirty()
  applyFilters()
  ElMessage.success(`已改用全局参数「${p.name}」，各图表的绑定跟着改了过去`)
}

const activeParams = computed(() => describeActiveParams(filterRoles.value, filterValues.value))
const missingRequired = computed(() => filterRoles.value.filter(fr => fr.required && !hasValue(filterValues.value[fr.id], fr)).map(fr => fr.label))

// ---------- 面板图表清单（三端共享） + 三端独立布局 ----------
interface PanelChartMeta {
  i: string
  chartId: number
  chartName: string
  chartType: string
  bindings: Record<string, string>
  spec: any | null
}

interface CanvasItem extends PanelLayoutItem {
  chartId: number
  chartName: string
  chartType: string
  bindings: Record<string, string>
  spec: any | null
}

const panelCharts = ref<PanelChartMeta[]>([])
const deviceLayouts = reactive<Record<PanelDevice, Map<string, DeviceLayoutBox>>>({
  pc: new Map(),
  screen: new Map(),
  mobile: new Map()
})
/** 当前端正在网格中编辑的可见卡片列表 */
const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
const itemHints = ref<Map<string, string[]>>(new Map())

const grid = computed(() => getPanelGrid(activeDevice.value))
const pageClass = computed(() => ({ pc: 'is-pc', screen: 'is-screen', mobile: 'is-mobile' }[activeDevice.value]))
const activeAppearance = computed(() => resolveDeviceAppearance(devices.value, activeDevice.value))
const canvasEditable = reactive({ isDraggable: true, isResizable: true })

const selectedKey = ref('')
const selectedItem = computed(() => canvasItems.value.find(i => i.i === selectedKey.value) || null)
const chartsOnCanvas = computed(() => new Set(panelCharts.value.map(c => c.chartId)))

/** 当前端被隐藏的图表清单 */
const hiddenOnDevice = computed(() =>
  panelCharts.value.filter(c => deviceLayouts[activeDevice.value].get(c.i)?.hidden === true)
)

/** 从电脑布局重新派生未独立排布的大屏 / 手机端 */
function refreshDerivedFromPc(target?: 'screen' | 'mobile') {
  const pcList: PanelLayoutItem[] = panelCharts.value.map(c => {
    const b = deviceLayouts.pc.get(c.i) || { x: 0, y: 0, w: 6, h: 8 }
    return { i: c.i, chartType: c.chartType, ...b }
  })
  const toMap = (list: PanelLayoutItem[]) => {
    const m = new Map<string, DeviceLayoutBox>()
    for (const it of list) m.set(it.i, { x: it.x, y: it.y, w: it.w, h: it.h })
    return m
  }
  if ((!target || target === 'screen') && !customized.value.screen) {
    deviceLayouts.screen = toMap(deriveScreenLayout(pcList))
  }
  if ((!target || target === 'mobile') && !customized.value.mobile) {
    deviceLayouts.mobile = toMap(deriveMobileLayout(pcList, PANEL_GRID.pc_dashboard.colNum, PANEL_GRID.pc_dashboard.rowHeight))
  }
}

/** 把当前端的布局 Map 同步到网格列表（只含未隐藏项） */
function rebuildActiveCanvas() {
  suppressLayoutEvent = true
  const map = deviceLayouts[activeDevice.value]
  const visible: CanvasItem[] = []
  for (const c of panelCharts.value) {
    const box = map.get(c.i)
    if (!box || box.hidden) continue
    visible.push({
      ...c,
      x: box.x,
      y: box.y,
      w: box.w,
      h: box.h,
      static: box.static === true
    })
  }
  canvasItems.value = normalizePanelLayout(visible, grid.value.colNum)
  if (selectedKey.value && !canvasItems.value.some(x => x.i === selectedKey.value)) {
    selectedKey.value = ''
  }
  nextTick(() => {
    suppressLayoutEvent = false
  })
}

/** 把画布当前可见项的坐标写回当前端 Map，返回是否真的有坐标变化 */
function commitCanvasToMap(): boolean {
  const map = deviceLayouts[activeDevice.value]
  let changed = false
  for (const it of canvasItems.value) {
    const prev = map.get(it.i)
    if (!prev || prev.x !== it.x || prev.y !== it.y || prev.w !== it.w || prev.h !== it.h || !!prev.static !== !!it.static) {
      changed = true
    }
    map.set(it.i, {
      x: it.x,
      y: it.y,
      w: it.w,
      h: it.h,
      ...(it.static ? { static: true } : {})
    })
  }
  return changed
}

function markCurrentDeviceEdited() {
  if (activeDevice.value === 'pc') {
    refreshDerivedFromPc()
  } else {
    customized.value[activeDevice.value] = true
  }
  markDirty()
}

function switchDevice(dev: PanelDevice) {
  if (activeDevice.value === dev) return
  commitCanvasToMap()
  activeDevice.value = dev
  rebuildActiveCanvas()
  nextTick(measureScrollArea)
}

function resetDeviceFromPc(dev: 'screen' | 'mobile') {
  customized.value[dev] = false
  refreshDerivedFromPc(dev)
  if (activeDevice.value === dev) rebuildActiveCanvas()
  markDirty()
  ElMessage.success(`已按电脑版重新生成${deviceLabel[dev]}布局`)
}

// ---------- 大屏等比缩放与超屏提示 ----------
const canvasScrollRef = ref<HTMLDivElement>()
/** 中间滚动区域的宽和高（量出来的），缩放比例和页面最小高度按它算 */
const scrollWidth = ref(1000)
const scrollHeight = ref(600)
let scrollResizeObserver: ResizeObserver | null = null

/** 适应中间区域的大屏缩放比例：按设计稿宽缩到放得下（不超过 1） */
const screenFitScale = computed(() => {
  const avail = Math.max(320, scrollWidth.value - 32)
  return Math.min(1, Math.max(0.2, avail / devices.value.screen.designWidth))
})

/** 手动调过的大屏缩放比例；null = 适应中间区域（画布缩得小、看不清标题栏里的筛选控件时可以放大） */
const screenZoom = ref<number | null>(null)

const screenScale = computed(() => {
  if (activeDevice.value !== 'screen') return 1
  return screenZoom.value === null ? screenFitScale.value : clampPcScale(screenZoom.value)
})
const screenScaleText = computed(() => formatScale(screenScale.value))

function zoomScreen(direction: 1 | -1) {
  screenZoom.value = pcZoomStep(screenScale.value, direction)
}

/**
 * 大屏画布上标题栏的实测高度（未缩放的像素）。筛选栏在标题栏右侧折行、或放在标题下方时标题栏会变高，
 * "超出一屏"的提示和画布高度按实测值算，不用固定估值。
 */
const screenHeaderRef = ref<HTMLDivElement>()
const screenHeaderHeight = ref(84)
let screenHeaderResizeObserver: ResizeObserver | null = null

function measureScreenHeader() {
  if (screenHeaderRef.value) screenHeaderHeight.value = screenHeaderRef.value.offsetHeight || 84
}

watch(screenHeaderRef, (el) => {
  screenHeaderResizeObserver?.disconnect()
  screenHeaderResizeObserver = null
  measureScreenHeader()
  if (!el || typeof ResizeObserver === 'undefined') return
  screenHeaderResizeObserver = new ResizeObserver(measureScreenHeader)
  screenHeaderResizeObserver.observe(el)
})

const screenPageHeight = computed(() => {
  const designH = devices.value.screen.designHeight
  const contentH = screenContentHeight(canvasItems.value, screenHeaderHeight.value)
  return Math.max(designH, contentH)
})

const screenOverflow = computed(() =>
  activeDevice.value === 'screen' && isScreenOverflow(canvasItems.value, devices.value.screen.designHeight, screenHeaderHeight.value)
)

const screenStageStyle = computed(() => {
  if (activeDevice.value !== 'screen') return undefined
  return {
    width: `${Math.round(devices.value.screen.designWidth * screenScale.value)}px`,
    height: `${Math.round(screenPageHeight.value * screenScale.value)}px`
  }
})

const screenPageStyle = computed(() => {
  if (activeDevice.value === 'screen') {
    return {
      width: `${devices.value.screen.designWidth}px`,
      minHeight: `${devices.value.screen.designHeight}px`,
      background: activeAppearance.value.background,
      transform: `scale(${screenScale.value})`,
      transformOrigin: 'top left'
    }
  }
  return { background: activeAppearance.value.background }
})

// ---------- 电脑端画布：按参考宽度排布，整体缩放（思路同大屏，见 panelCanvas.ts） ----------
/** 上次选的参考宽度记在浏览器里；存不了（隐私模式等）就只用这一次 */
function readPcCanvasWidth(): PcCanvasWidth {
  try { return parsePcCanvasWidth(localStorage.getItem(PC_WIDTH_STORAGE_KEY)) } catch { return 1280 }
}

/** 参考宽度：按这个宽度排卡片；'auto' = 跟着中间区域变（以前的做法）。只影响设计器，不改面板数据 */
const pcCanvasWidth = ref<PcCanvasWidth>(readPcCanvasWidth())
watch(pcCanvasWidth, (v) => {
  try { localStorage.setItem(PC_WIDTH_STORAGE_KEY, String(v)) } catch { /* 存不了就算了 */ }
})

/** 手动调过的比例；null = 适应中间区域 */
const pcZoom = ref<number | null>(null)
const pcReferenceWidth = computed(() => (pcCanvasWidth.value === 'auto' ? null : pcCanvasWidth.value))
const pcScale = computed(() =>
  pcZoom.value === null ? pcFitScale(scrollWidth.value, pcReferenceWidth.value || 0) : clampPcScale(pcZoom.value)
)
const pcScaleText = computed(() => formatScale(pcScale.value))

/** 页面自己（没缩放时）的高度：外层占位块按它乘以比例占位，缩放以后下面才不会空出一块 */
const pcPageHeight = ref(0)
const pageEl = ref<HTMLElement>()
let pageResizeObserver: ResizeObserver | null = null

/** 页面元素的引用回调：每次更新都会被调用，元素换了才重新挂观察器 */
function onPageEl(el: unknown) {
  const next = (el as HTMLElement | null) ?? undefined
  if (next === pageEl.value) return
  pageEl.value = next
  pageResizeObserver?.disconnect()
  if (!next) return
  if (!pageResizeObserver && typeof ResizeObserver !== 'undefined') {
    pageResizeObserver = new ResizeObserver(() => {
      if (pageEl.value) pcPageHeight.value = pageEl.value.offsetHeight
    })
  }
  pageResizeObserver?.observe(next)
}

/** 当前端画布的缩放比例：大屏按设计稿宽，电脑端按参考宽度（自适应时为 1），手机端不缩放。网格组件按它换算鼠标位移 */
const canvasScale = computed(() => {
  if (activeDevice.value === 'screen') return screenScale.value
  if (activeDevice.value === 'pc' && pcReferenceWidth.value) return pcScale.value
  return 1
})

/** 电脑端是否处于「按参考宽度缩放」 */
const pcCanvasScaled = computed(() => activeDevice.value === 'pc' && pcReferenceWidth.value !== null)

function setPcCanvasWidth(v: PcCanvasWidth) {
  pcCanvasWidth.value = v
  pcZoom.value = null
}

function zoomPc(direction: 1 | -1) {
  pcZoom.value = pcZoomStep(pcScale.value, direction)
}

/**
 * 现在就量一次中间区域。尺寸监听要等下一帧绘制才回调：面板刚载入、切换展示端、拖完分隔条的时候
 * 马上就要用正确的比例，先量一次，免得先闪一下错误的比例。
 */
function measureScrollArea() {
  const el = canvasScrollRef.value
  if (!el) return
  scrollWidth.value = el.clientWidth || 1000
  scrollHeight.value = el.clientHeight || 600
  if (pageEl.value) pcPageHeight.value = pageEl.value.offsetHeight
}

// 拖分隔条松手后量一次（拖动过程中由尺寸监听跟着变）
watch(resizing, (r) => { if (!r) measureScrollArea() })

/** 画布外层的占位块：按缩放以后的尺寸占位，里面才是原尺寸的页面 */
const canvasStageStyle = computed(() => {
  if (activeDevice.value === 'screen') return screenStageStyle.value
  const width = pcReferenceWidth.value
  if (activeDevice.value === 'pc' && width) {
    return {
      width: `${Math.round(width * pcScale.value)}px`,
      height: pcPageHeight.value ? `${Math.round(pcPageHeight.value * pcScale.value)}px` : undefined
    }
  }
  return undefined
})

/** 页面本身：缩放时按参考宽度排，再用 transform 整体缩放 */
const canvasPageStyle = computed(() => {
  if (activeDevice.value === 'screen') return screenPageStyle.value
  const width = pcReferenceWidth.value
  if (activeDevice.value === 'pc' && width) {
    return {
      width: `${width}px`,
      // 至少把看得见的区域铺满（上下各留 14 像素）；按没缩放时的高度给，所以除以比例
      minHeight: `${Math.max(360, Math.round((scrollHeight.value - 28) / pcScale.value))}px`,
      background: activeAppearance.value.background,
      transform: `scale(${pcScale.value})`,
      transformOrigin: 'top left'
    }
  }
  return { background: activeAppearance.value.background }
})

/** 大屏页头的时钟（与实际大屏页面一致） */
const nowText = ref('')
let clockTimer: any = null

function toggleLock(item: CanvasItem) {
  item.static = !item.static
  commitCanvasToMap()
  markCurrentDeviceEdited()
}

function toggleSelectedLock() {
  if (selectedItem.value) toggleLock(selectedItem.value)
}

/** 在当前端隐藏一张图（不影响其它端，也不删除图表本身） */
function hideOnCurrentDevice(itemKey: string) {
  commitCanvasToMap()
  const map = deviceLayouts[activeDevice.value]
  const prev = map.get(itemKey) || { x: 0, y: 0, w: 6, h: 8 }
  map.set(itemKey, { ...prev, hidden: true })
  markCurrentDeviceEdited()
  rebuildActiveCanvas()
}

/** 重新在当前端显示某张被隐藏的图 */
function showOnCurrentDevice(itemKey: string) {
  commitCanvasToMap()
  const map = deviceLayouts[activeDevice.value]
  const prev = map.get(itemKey)
  const meta = panelCharts.value.find(c => c.i === itemKey)
  const def = defaultItemSize(meta?.chartType || 'bar', grid.value.colNum)
  map.set(itemKey, {
    x: prev?.x ?? 0,
    y: prev?.y ?? nextLayoutY(canvasItems.value),
    w: prev?.w ?? def.w,
    h: prev?.h ?? def.h,
    ...(prev?.static ? { static: true } : {})
  })
  markCurrentDeviceEdited()
  rebuildActiveCanvas()
  selectedKey.value = itemKey
}

/** 从面板彻底移除图表（三端同时移除） */
function removeItem(itemKey: string) {
  const index = panelCharts.value.findIndex(c => c.i === itemKey)
  if (index < 0) return
  panelCharts.value.splice(index, 1)
  deviceLayouts.pc.delete(itemKey)
  deviceLayouts.screen.delete(itemKey)
  deviceLayouts.mobile.delete(itemKey)
  results.value.delete(itemKey)
  itemHints.value.delete(itemKey)
  if (selectedKey.value === itemKey) selectedKey.value = ''
  refreshDerivedFromPc()
  rebuildActiveCanvas()
  markDirty()
}

/** 新加的图表加入全部三端，放在当前最下面一行 */
function addChart(chart: Chart) {
  if (!chart.id) return
  commitCanvasToMap()
  const key = `item-${chart.id}-${Date.now()}`
  const meta: PanelChartMeta = {
    i: key,
    chartId: chart.id,
    chartName: chart.name,
    chartType: chart.chartType || 'bar',
    bindings: {},
    spec: null
  }
  panelCharts.value.push(meta)

  // 电脑端始终放底部
  const pcVisible = [...deviceLayouts.pc.values()].filter(b => !b.hidden)
  const pcSize = defaultItemSize(meta.chartType, PANEL_GRID.pc_dashboard.colNum)
  deviceLayouts.pc.set(key, { x: 0, y: nextLayoutY(pcVisible), w: pcSize.w, h: pcSize.h })

  // 已独立排布的大屏 / 手机放底部，未独立排布的由电脑自动派生
  if (customized.value.screen) {
    const vis = [...deviceLayouts.screen.values()].filter(b => !b.hidden)
    const sz = defaultItemSize(meta.chartType, PANEL_GRID.big_screen.colNum)
    deviceLayouts.screen.set(key, { x: 0, y: nextLayoutY(vis), w: sz.w, h: sz.h })
  }
  if (customized.value.mobile) {
    const vis = [...deviceLayouts.mobile.values()].filter(b => !b.hidden)
    const sz = defaultItemSize(meta.chartType, PANEL_GRID.mobile.colNum)
    deviceLayouts.mobile.set(key, { x: 0, y: nextLayoutY(vis), w: sz.w, h: sz.h })
  }
  refreshDerivedFromPc()
  rebuildActiveCanvas()

  selectedKey.value = key
  markDirty()
  renderItem(key)
  nextTick(() => {
    if (canvasScrollRef.value) canvasScrollRef.value.scrollTop = canvasScrollRef.value.scrollHeight
  })
}

function setItemSize(patch: { w?: number; h?: number }) {
  const item = selectedItem.value
  if (!item) return
  Object.assign(item, patch)
  canvasItems.value = normalizePanelLayout(canvasItems.value, grid.value.colNum)
  commitCanvasToMap()
  markCurrentDeviceEdited()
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
  if (loadingPanel || suppressLayoutEvent) return
  // 只在坐标真正变化时才记改动（避免网格挂载或切设备触发假脏标记、误把派生端写成独立布局）
  if (!commitCanvasToMap()) return
  markCurrentDeviceEdited()
}

// ---------- 取数 ----------
async function renderItem(itemKey: string) {
  const meta = panelCharts.value.find(c => c.i === itemKey)
  if (!meta?.chartId) return

  const { params, unbound } = buildChartParams(filterRoles.value, filterValues.value, meta.bindings)
  const relaxed = params.map(p => ({ ...p, required: false }))
  const hints = unbound.length > 0 ? [`筛选器未绑定字段：${unbound.join('、')}，对该图表不生效`] : []

  try {
    const res = await queryChart(meta.chartId, { params: relaxed, skipCache: true })
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        results.value.delete(itemKey)
        itemHints.value.set(itemKey, [`请选择：${res.data.pendingParams.join('、')}`])
        return
      }
      results.value.set(itemKey, res.data)
      meta.spec = res.data.specJson ? JSON.parse(res.data.specJson) : null
      const ci = canvasItems.value.find(x => x.i === itemKey)
      if (ci) ci.spec = meta.spec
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
    await Promise.all(panelCharts.value.map(c => renderItem(c.i)))
  } finally {
    refreshing.value = false
  }
}

// ---------- 筛选绑定（选中图表的表单和「筛选器」页签里的绑定矩阵，改的是同一份数据） ----------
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

/** 给某张图设置（或取消）某个筛选器的字段绑定，改完重查这张图 */
function setBinding(itemKey: string, roleId: string, field: string) {
  const meta = panelCharts.value.find(c => c.i === itemKey)
  if (!meta) return
  const item = canvasItems.value.find(c => c.i === itemKey)
  if (field) {
    if (item) item.bindings[roleId] = field
    meta.bindings[roleId] = field
  } else {
    if (item) delete item.bindings[roleId]
    delete meta.bindings[roleId]
  }
  markDirty()
  renderItem(itemKey)
}

function setSelectedBinding(roleId: string, field: string) {
  if (selectedItem.value) setBinding(selectedItem.value.i, roleId, field)
}

// ---------- 绑定矩阵：一张表看清每张图绑了哪个筛选器的哪个字段 ----------
const matrixLoading = ref(false)
/** 自定义筛选器没绑定字段的格数：这些筛选器对那张图不生效，页签上提醒一下 */
const missingBindingCount = computed(() => countMissingBindings(filterRoles.value, panelCharts.value))

/** 矩阵要用到每一张图的字段：打开「筛选器」页签时把还没取过的都取一遍（取过的不重复取） */
async function loadAllItemFields() {
  const pending = [...new Set(panelCharts.value.map(c => c.chartId))].filter(id => id && !itemFieldsCache.value.has(id))
  if (pending.length === 0) return
  matrixLoading.value = true
  try {
    await Promise.all(pending.map(loadItemFields))
  } finally {
    matrixLoading.value = false
  }
}

const matrixCellState = (role: FilterRole, chart: PanelChartMeta) => bindingCellState(role, chart.bindings[role.id])

/** 点矩阵里的图名：在画布上选中它，并切到它的「图表设置」 */
function focusChart(itemKey: string) {
  if (!canvasItems.value.some(c => c.i === itemKey)) {
    ElMessage.info('这张图在当前端是隐藏的：先在画布上方点「显示」，再来设置')
    return
  }
  selectedKey.value = itemKey
  activeTab.value = 'item'
}

// ---------- 右侧配置区的页签 ----------
const activeTab = ref<'panel' | 'filters' | 'item'>('panel')

// 打开「筛选器」页签、或页签开着时图表清单变了：把绑定矩阵要用的字段取齐
watch([activeTab, panelCharts], () => {
  if (activeTab.value === 'filters') loadAllItemFields()
})

function openItemSettings(item: CanvasItem) {
  selectedKey.value = item.i
  activeTab.value = 'item'
  // 设置区是收起的就先展开：否则点了这个按钮，屏幕上看不到任何变化
  layout.value.hideRight = false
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
  loadParamCenter() // 筛选器页签的「引用全局参数」与收编按钮要用
  clockTimer = setInterval(() => {
    nowText.value = new Date().toLocaleString('zh-CN')
  }, 1000)
  if (canvasScrollRef.value) {
    scrollWidth.value = canvasScrollRef.value.clientWidth || 1000
    scrollHeight.value = canvasScrollRef.value.clientHeight || 600
    scrollResizeObserver = new ResizeObserver((entries) => {
      const rect = entries[0]?.contentRect
      if (rect?.width) scrollWidth.value = rect.width
      if (rect?.height) scrollHeight.value = rect.height
    })
    scrollResizeObserver.observe(canvasScrollRef.value)
  }
  await loadCharts()
  await openPanel(route.params.id ? Number(route.params.id) : 0)
})

/**
 * 按路由上的编号打开面板：第一次进入和「同一个页面里换了编号」都走这里。
 * 换编号时先清掉上一份留下的选中和页签；面板不存在（或没有编号）就停在空白面板上。
 */
async function openPanel(id: number) {
  selectedKey.value = ''
  activeTab.value = 'panel'
  editingFilterId.value = ''
  panelId.value = id > 0 ? id : null
  if (id > 0 && await loadPanel(id)) {
    await nextTick()
    measureScrollArea()
    return
  }
  await resetToBlankPanel()
  await nextTick()
  measureScrollArea()
}

/** 回到一张空白面板（新建时的样子）。等这些改动触发的监听跑完之前不记"未保存" */
async function resetToBlankPanel() {
  loadingPanel = true
  try {
    // 空白面板没有编号：面板不存在时不能留着那个编号，否则标题显示「编辑面板」、保存去更新一张不存在的图
    panelId.value = null
    form.value = { name: '', remark: '' }
    filterRoles.value = []
    linkageEnabled.value = true
    devices.value = defaultPanelDevices()
    customized.value = { screen: false, mobile: false }
    filterValues.value = {}
    activeDevice.value = 'pc'
    panelCharts.value = []
    deviceLayouts.pc = new Map()
    deviceLayouts.screen = new Map()
    deviceLayouts.mobile = new Map()
    results.value.clear()
    itemHints.value.clear()
    rebuildActiveCanvas()
    await nextTick()
  } finally {
    loadingPanel = false
    dirty.value = false
  }
}

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('beforeunload', onBeforeUnload)
  scrollResizeObserver?.disconnect()
  pageResizeObserver?.disconnect()
  screenHeaderResizeObserver?.disconnect()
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
        remark: res.data.remark || ''
      }
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      linkageEnabled.value = cfg.linkageEnabled
      devices.value = cfg.devices
      filterValues.value = {}
      applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)

      // 兼容旧大屏/旧手机面板：按原本的面板类型进入对应端，或者保持默认电脑端
      if (res.data.panelType === 'big_screen' && !res.data.items.some(x => x.screenLayoutJson)) {
        activeDevice.value = 'screen'
      } else if (res.data.panelType === 'mobile' && !res.data.items.some(x => x.mobileLayoutJson)) {
        activeDevice.value = 'mobile'
      } else {
        activeDevice.value = devices.value.pc.enabled ? 'pc' : devices.value.screen.enabled ? 'screen' : 'mobile'
      }

      const rawItems = res.data.items.map((item: PanelItem, index: number) => ({
        i: `item-${item.chartId}-${index}`,
        chartId: item.chartId || 0,
        chartName: item.chartName || '',
        chartType: item.chartType || 'bar',
        layoutJson: item.layoutJson,
        screenLayoutJson: item.screenLayoutJson,
        mobileLayoutJson: item.mobileLayoutJson,
        bindings: parseItemBindings(item.configJson)
      }))

      panelCharts.value = rawItems.map(r => ({
        i: r.i,
        chartId: r.chartId,
        chartName: r.chartName,
        chartType: r.chartType,
        bindings: r.bindings,
        spec: null
      }))

      const resolved = resolveAllDeviceLayouts(rawItems, res.data.panelType)
      deviceLayouts.pc = resolved.pc
      deviceLayouts.screen = resolved.screen
      deviceLayouts.mobile = resolved.mobile
      customized.value = { ...resolved.customized }

      rebuildActiveCanvas()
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
  commitCanvasToMap()
  saving.value = true
  try {
    const items: PanelItemUpdate[] = panelCharts.value.map((c, i) => {
      const pcBox = deviceLayouts.pc.get(c.i) || { x: 0, y: i * 4, w: 6, h: 8 }
      const screenBox = customized.value.screen ? deviceLayouts.screen.get(c.i) : undefined
      const mobileBox = customized.value.mobile ? deviceLayouts.mobile.get(c.i) : undefined
      return {
        chartId: c.chartId,
        layoutJson: serializeLayoutBox(pcBox),
        screenLayoutJson: screenBox ? serializeLayoutBox(screenBox) : null,
        mobileLayoutJson: mobileBox ? serializeLayoutBox(mobileBox) : null,
        configJson: JSON.stringify({ bindings: c.bindings }),
        sortOrder: i + 1
      }
    })
    const configJson = JSON.stringify({
      version: 2,
      filterRoles: filterRoles.value,
      linkageEnabled: linkageEnabled.value,
      devices: devices.value
    })
    // panelType 保留作旧代码兼容：以启用的第一个端为准
    const panelType = devices.value.pc.enabled ? 'pc_dashboard' : devices.value.screen.enabled ? 'big_screen' : 'mobile'
    const payload = {
      name: form.value.name,
      panelType,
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
      const res = await createPanel({ name: form.value.name, panelType, configJson, remark: form.value.remark })
      if (res.code !== 0 || !res.data) {
        message = res.message || ''
      } else {
        panelId.value = res.data as number
        const saved = await updatePanel(panelId.value, payload)
        ok = saved.code === 0
        message = saved.message || ''
        if (ok) {
          // 下面改地址是自己发起的：告诉编号监听不要重新加载（内存里就是刚存的那份）
          selfNavigation = true
          router.replace({ name: 'PanelDesign', params: { id: panelId.value } })
            .then((failure) => { if (failure) selfNavigation = false })
            .catch(() => { selfNavigation = false })
        }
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

/** 按当前正在编辑的展示端，在新窗口打开对应实际页面 */
async function openPreview() {
  if (!panelId.value || dirty.value) {
    try {
      await ElMessageBox.confirm('面板有未保存的修改，先保存再预览？', '预览', { confirmButtonText: '保存并预览' })
    } catch {
      return
    }
    if (!(await handleSave())) return
  }
  const target = activeDevice.value === 'screen'
    ? { name: 'Screen', params: { id: panelId.value } }
    : activeDevice.value === 'mobile'
      ? { name: 'MobilePanel', params: { id: panelId.value } }
      : { name: 'PanelPreview', params: { id: panelId.value } }
  window.open(router.resolve(target).href, '_blank')
}

function goBack() {
  router.push({ name: 'Panel' })
}

watch([form, filterRoles, linkageEnabled, devices], () => markDirty(), { deep: true })

function onKeydown(e: KeyboardEvent) {
  if (e.key !== 'Delete' && e.key !== 'Backspace') return
  const target = e.target
  if (target instanceof Element) {
    if (['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName) || (target as HTMLElement).isContentEditable) return
    if (target.closest('.el-select, .el-input, .el-textarea')) return
  }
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

async function confirmLeave(): Promise<boolean> {
  if (!dirty.value) return true
  try {
    await ElMessageBox.confirm('面板有未保存的修改，确定离开吗？', '提示', { type: 'warning' })
    return true
  } catch {
    return false
  }
}

onBeforeRouteLeave(() => confirmLeave())

// 同一个页面里换了编号（手改网址、浏览器前进后退）：有未保存的修改先确认，再按新编号重新打开
onBeforeRouteUpdate((to, from) => {
  if (to.params.id === from.params.id) return true
  return confirmLeave()
})

watch(() => route.params.id, (id, old) => {
  if (id === old) return
  if (selfNavigation) {
    selfNavigation = false
    return
  }
  openPanel(Number(id) || 0)
})
</script>

<template>
  <div class="panel-design" :class="{ 'is-resizing': !!resizing }">
    <div class="design-header">
      <el-button text @click="goBack">← 返回</el-button>
      <span class="title">{{ panelId ? '编辑面板' : '新建面板' }}{{ dirty ? ' *' : '' }}</span>

      <!-- 顶部展示端切换：一份内容，电脑 / 大屏 / 手机独立排布 -->
      <div class="device-switcher" role="tablist" aria-label="切换展示端">
        <button
          v-for="tab in deviceTabs"
          :key="tab.key"
          type="button"
          class="device-tab"
          :class="{ active: activeDevice === tab.key, disabled: !devices[tab.key].enabled }"
          @click="switchDevice(tab.key)"
        >
          <el-icon>
            <Monitor v-if="tab.key === 'pc'" />
            <DataBoard v-else-if="tab.key === 'screen'" />
            <Iphone v-else />
          </el-icon>
          <span>{{ tab.label }}</span>
          <span v-if="!devices[tab.key].enabled" class="off-tag">未启用</span>
        </button>
      </div>

      <div class="actions">
        <el-button :icon="View" @click="openPreview">预览{{ deviceLabel[activeDevice] }}</el-button>
        <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
      </div>
    </div>

    <div class="design-body">
      <div v-if="layout.hideLeft" class="side-bar" title="展开图表库" @click="layout.hideLeft = false">
        <el-icon><DArrowRight /></el-icon>
      </div>

      <!-- 左：图表库（点击加入面板，三端共享） -->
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
          <div class="hint line">点击图表加入面板（三端共用）</div>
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
            <!-- 大屏缩放：默认适应中间区域；画布小、看不清标题栏里的筛选控件时可以放大（中间区域可滚动） -->
            <template v-if="activeDevice === 'screen'">
              <el-button-group size="small" class="pc-zoom">
                <el-button :icon="ZoomOut" title="缩小" :disabled="screenScale <= PC_MIN_SCALE" @click="zoomScreen(-1)" />
                <el-button
                  :class="{ 'is-fit': screenZoom === null }"
                  :title="screenZoom === null ? `适应中间区域：${screenScaleText}` : `当前 ${screenScaleText}，点这里回到适应中间区域`"
                  @click="screenZoom = null"
                >{{ devices.screen.designWidth }}×{{ devices.screen.designHeight }} · {{ screenScaleText }}</el-button>
                <el-button :icon="ZoomIn" title="放大" :disabled="screenScale >= PC_MAX_SCALE" @click="zoomScreen(1)" />
              </el-button-group>
            </template>
            <template v-else-if="activeDevice === 'pc'">
              <el-select
                :model-value="pcCanvasWidth"
                size="small"
                class="pc-width-select"
                title="设计器里按哪个宽度排卡片。实际页面的宽度跟着窗口变，这里只是预览用的参考宽度"
                @update:model-value="setPcCanvasWidth"
              >
                <el-option v-for="o in PC_WIDTH_OPTIONS" :key="String(o.value)" :label="o.label" :value="o.value" />
              </el-select>
              <template v-if="pcReferenceWidth">
                <el-button-group size="small" class="pc-zoom">
                  <el-button :icon="ZoomOut" title="缩小" :disabled="pcScale <= PC_MIN_SCALE" @click="zoomPc(-1)" />
                  <el-button
                    :class="{ 'is-fit': pcZoom === null }"
                    :title="pcZoom === null ? `适应中间区域：${pcScaleText}` : `当前 ${pcScaleText}，点这里回到适应中间区域`"
                    @click="pcZoom = null"
                  >{{ pcScaleText }}</el-button>
                  <el-button :icon="ZoomIn" title="放大" :disabled="pcScale >= PC_MAX_SCALE" @click="zoomPc(1)" />
                </el-button-group>
                <span class="hint" title="实际页面的宽度跟着窗口变化；设计器里按这个宽度排好卡片，再整体缩放到看得下的大小">按 {{ pcReferenceWidth }} 宽预览</span>
              </template>
              <span v-else class="hint"><el-icon class="hint-icon"><Rank /></el-icon>画布跟着中间区域变化；拖卡片标题栏移动，拖右下角调整大小</span>
            </template>
            <span v-else class="hint"><el-icon class="hint-icon"><Rank /></el-icon>拖卡片标题栏移动，拖右下角调整大小</span>
          </div>
          <div class="tool-right">
            <el-button
              v-if="activeDevice !== 'pc' && customized[activeDevice]"
              size="small"
              :icon="RefreshLeft"
              @click="resetDeviceFromPc(activeDevice)"
            >按电脑版重新生成</el-button>
            <el-button size="small" :icon="RefreshRight" :loading="refreshing" @click="applyFilters">刷新数据</el-button>
          </div>
        </div>

        <!-- 大屏超出一屏提示 -->
        <div v-if="screenOverflow" class="canvas-banner is-warn">
          <el-icon><WarningFilled /></el-icon>
          <span>当前大屏布局超出一屏高度（{{ devices.screen.designWidth }}×{{ devices.screen.designHeight }}），建议在大屏端隐藏次要图表或精简到 6–9 张图。</span>
        </div>

        <!-- 当前端已隐藏的图表，可一键恢复 -->
        <div v-if="hiddenOnDevice.length > 0" class="canvas-banner is-info">
          <span>{{ deviceLabel[activeDevice] }}端已隐藏 {{ hiddenOnDevice.length }} 张图：</span>
          <el-tag
            v-for="hc in hiddenOnDevice"
            :key="hc.i"
            size="small"
            type="info"
            effect="plain"
            class="restore-tag"
            @click="showOnCurrentDevice(hc.i)"
          >+ 显示「{{ hc.chartName }}」</el-tag>
        </div>

        <div ref="canvasScrollRef" class="canvas-scroll" @mousedown.self="selectedKey = ''">
          <div
            class="canvas-stage"
            :class="{ 'is-screen-stage': activeDevice === 'screen', 'is-pc-stage': pcCanvasScaled }"
            :style="canvasStageStyle"
          >
            <!-- 模拟实际页面：PC 按参考宽度排布再整体缩放（或自适应）；大屏按固定设计稿缩放；手机 390 框 -->
            <div
              :ref="onPageEl"
              class="panel-page"
              :class="[pageClass, { 'is-dark-page': activeAppearance.dark, 'is-pc-scaled': pcCanvasScaled }]"
              :style="canvasPageStyle"
              @mousedown.self="selectedKey = ''"
            >
              <!-- 大屏：标题栏 + 筛选控件。和实际大屏页面是同一个组件，位置跟着右侧「筛选栏位置」设置变 -->
              <div v-if="activeDevice === 'screen'" ref="screenHeaderRef">
                <PanelScreenHeader
                  :title="form.name || '大屏标题'"
                  :time-text="nowText"
                  :title-style="activeAppearance.titleStyle"
                  :accent="activeAppearance.accent"
                  :dark="activeAppearance.dark"
                  :filter-position="devices.screen.filterPosition"
                  :filter-roles="canvasFilterRoles"
                  :filter-values="filterValues"
                  @update:filter-values="(v: any) => (filterValues = v)"
                  @apply="applyFilters"
                  @reset="resetFilters"
                />
              </div>

              <!-- 手机：顶栏（标题 + 「筛选」按钮，点开是底部抽屉）+ 当前生效的筛选条件，和实际手机页面一致 -->
              <PanelMobileHeader
                v-else-if="activeDevice === 'mobile'"
                v-model="filterValues"
                :title="form.name || '未命名面板'"
                :roles="canvasFilterRoles"
                :tags="activeParams"
                :dark="activeAppearance.dark"
                :sticky="false"
                @apply="applyFilters"
                @refresh="applyFilters"
                @reset="resetFilters"
              />

              <!-- 电脑：标题 + 筛选栏 + 生效参数 -->
              <div v-else class="page-header">
                <h2>{{ form.name || '未命名面板' }}</h2>
                <ParamFilterBar
                  v-model="filterValues"
                  :roles="canvasFilterRoles"
                  :dark="activeAppearance.dark"
                  :accent="activeAppearance.accent"
                  @apply="applyFilters"
                >
                  <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
                  <el-button size="small" link @click="resetFilters">重置</el-button>
                </ParamFilterBar>
                <div v-if="missingRequired.length" class="design-hint">
                  必填筛选器（{{ missingRequired.join('、') }}）还没选值：实际页面会提示先选择，设计器里照常显示数据
                </div>
                <div v-if="activeParams.length" class="active-params">
                  <el-tag v-for="p in activeParams" :key="p.id" size="small" type="info" effect="plain">{{ p.label }}：{{ p.text }}</el-tag>
                </div>
              </div>

              <div class="page-grid" :class="{ empty: canvasItems.length === 0 }" :style="panelGridVars(grid)">
                <el-empty
                  v-if="canvasItems.length === 0"
                  class="canvas-empty"
                  :description="panelCharts.length === 0 ? '点击左侧图表库，把图表加到面板里' : `该端已隐藏全部图表，可在上方点击恢复`"
                />
                <GridLayout
                  v-else
                  :key="activeDevice"
                  v-model:layout="canvasItems"
                  :col-num="grid.colNum"
                  :row-height="grid.rowHeight"
                  :margin="grid.margin"
                  :transform-scale="canvasScale"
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
                        :variant="activeDevice === 'screen' ? 'screen' : 'card'"
                        :dark="activeAppearance.dark"
                        :palette="activeAppearance.colors"
                        :accent="activeAppearance.accent"
                        :card-style="activeAppearance.cardStyle"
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
                            <el-button link size="small" type="info" :title="`在${deviceLabel[activeDevice]}端隐藏`" @click="hideOnCurrentDevice(item.i)">
                              <el-icon><Hide /></el-icon>
                            </el-button>
                            <el-button link size="small" type="primary" title="设置这张图：尺寸、锁定、隐藏与筛选绑定" @click="openItemSettings(item)">
                              <el-icon><Setting /></el-icon>
                            </el-button>
                            <el-button link size="small" type="danger" title="从面板移除（三端同步移除）" @click="removeItem(item.i)">
                              <el-icon><Delete /></el-icon>
                            </el-button>
                          </div>
                        </template>
                      </PanelCard>
                    </div>
                  </GridItem>
                </GridLayout>
              </div>

              <!-- 大屏一屏底线参考 -->
              <div
                v-if="activeDevice === 'screen' && screenOverflow"
                class="screen-fold-line"
                :style="{ top: `${devices.screen.designHeight}px` }"
              >
                <span>一屏底线（{{ devices.screen.designHeight }}px）</span>
              </div>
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
            <button
              type="button"
              class="config-nav-btn"
              :class="{ active: activeTab === 'filters', 'has-warning': missingBindingCount > 0 }"
              :title="missingBindingCount > 0 ? `有 ${missingBindingCount} 处筛选器对图表不生效（自定义筛选器没绑定字段），进来看「图表绑定」` : ''"
              @click="activeTab = 'filters'"
            >
              筛选器{{ filterRoles.length ? ` ${filterRoles.length}` : '' }}<span v-if="missingBindingCount > 0" class="nav-warning-dot"></span>
            </button>
            <button type="button" class="config-nav-btn" :class="{ active: activeTab === 'item' }" @click="activeTab = 'item'">图表设置</button>
          </div>

          <!-- 面板 -->
          <div v-show="activeTab === 'panel'" class="config-pane">
            <el-form label-position="top" size="default" @submit.prevent>
              <el-form-item label="面板名称" required>
                <el-input v-model="form.name" placeholder="输入面板名称" />
              </el-form-item>

              <el-form-item label="启用的展示端">
                <div class="device-checks">
                  <el-checkbox :model-value="devices.pc.enabled" @update:model-value="(v: any) => toggleDeviceEnabled('pc', !!v)">电脑</el-checkbox>
                  <el-checkbox :model-value="devices.screen.enabled" @update:model-value="(v: any) => toggleDeviceEnabled('screen', !!v)">大屏</el-checkbox>
                  <el-checkbox :model-value="devices.mobile.enabled" @update:model-value="(v: any) => toggleDeviceEnabled('mobile', !!v)">手机</el-checkbox>
                </div>
                <div class="hint">面板列表会按启用的端提供对应打开入口；顶部切换各端独立排布</div>
              </el-form-item>

              <!-- 当前端设置 -->
              <div class="device-box">
                <div class="device-box-head">
                  <span class="sub-title">当前端：{{ deviceLabel[activeDevice] }}</span>
                  <el-tag v-if="activeDevice !== 'pc'" size="small" :type="customized[activeDevice] ? 'success' : 'info'" effect="plain">
                    {{ customized[activeDevice] ? '已独立排布' : '随电脑自动生成' }}
                  </el-tag>
                </div>
                <div class="hint">网格 {{ grid.colNum }} 列 × 行高 {{ grid.rowHeight }}px</div>

                <el-form-item label="深浅色" size="small" style="margin-top: 10px; margin-bottom: 8px">
                  <el-radio-group v-model="devices[activeDevice].theme" size="small">
                    <el-radio-button value="light">浅色</el-radio-button>
                    <el-radio-button value="dark">深色</el-radio-button>
                  </el-radio-group>
                </el-form-item>

                <el-form-item label="配色预设" size="small" style="margin-bottom: 8px">
                  <el-select v-model="devices[activeDevice].palette" style="width: 100%">
                    <el-option v-for="p in PALETTE_PRESETS" :key="p.id" :label="p.label" :value="p.id">
                      <div class="palette-opt">
                        <span>{{ p.label }}</span>
                        <span class="swatches">
                          <i v-for="c in p.colors.slice(0, 5)" :key="c" :style="{ background: c }"></i>
                        </span>
                      </div>
                    </el-option>
                  </el-select>
                </el-form-item>

                <!-- 手机：筛选控件收在顶栏「筛选」按钮里，这里说明一下省得找不到 -->
                <div v-if="activeDevice === 'mobile' && canvasFilterRoles.length" class="hint" style="margin: -2px 0 8px; line-height: 1.6">
                  手机页面里，筛选控件收在顶栏「筛选」按钮里（点开是底部抽屉）；画布上点「筛选」就能试
                </div>

                <template v-if="activeDevice === 'screen'">
                  <el-form-item label="大屏设计尺寸" size="small" style="margin-bottom: 8px">
                    <el-select v-model="screenSizeKey" style="width: 100%">
                      <el-option v-for="p in screenPresets" :key="p.value" :label="p.label" :value="p.value" />
                    </el-select>
                    <div class="hint">50–100 寸屏均为 16:9，默认 1920×1080 等比高清缩放即可覆盖</div>
                  </el-form-item>

                  <el-form-item label="窗口缩放方式" size="small" style="margin-bottom: 8px">
                    <el-radio-group v-model="devices.screen.scaleMode" size="small">
                      <el-radio-button value="contain">等比缩放（推荐）</el-radio-button>
                      <el-radio-button value="stretch">拉伸铺满</el-radio-button>
                    </el-radio-group>
                  </el-form-item>

                  <el-form-item label="标题栏样式" size="small" style="margin-bottom: 8px">
                    <el-radio-group v-model="devices.screen.titleStyle" size="small">
                      <el-radio-button value="simple">简约</el-radio-button>
                      <el-radio-button value="tech">科技装饰</el-radio-button>
                      <el-radio-button value="center">居中大标题</el-radio-button>
                    </el-radio-group>
                  </el-form-item>

                  <!-- 筛选栏位置：面板有筛选器时，大屏页面里按这里选的位置显示筛选控件 -->
                  <el-form-item label="筛选栏位置" size="small" style="margin-bottom: 8px">
                    <el-radio-group v-model="devices.screen.filterPosition" size="small">
                      <el-radio-button v-for="o in SCREEN_FILTER_POSITIONS" :key="o.value" :value="o.value">{{ o.label }}</el-radio-button>
                    </el-radio-group>
                    <div class="hint" style="line-height: 1.6; margin-top: 4px">
                      <template v-if="canvasFilterRoles.length">
                        面板有 {{ canvasFilterRoles.length }} 个筛选器，大屏页面里按这里的位置显示，取值一变图表跟着刷新；筛选器多、标题栏右侧放不下时选「标题下方」
                      </template>
                      <template v-else>面板还没有筛选器；在「筛选器」页签里添加后，大屏页面里按这里的位置显示筛选控件</template>
                    </div>
                  </el-form-item>

                  <el-form-item label="卡片边框样式" size="small" style="margin-bottom: 8px">
                    <el-radio-group v-model="devices.screen.cardStyle" size="small">
                      <el-radio-button value="tech">科技框</el-radio-button>
                      <el-radio-button value="plain">简洁</el-radio-button>
                      <el-radio-button value="glow">微光</el-radio-button>
                    </el-radio-group>
                  </el-form-item>

                  <el-form-item label="背景" size="small" style="margin-bottom: 8px">
                    <el-select v-model="devices.screen.background" filterable allow-create default-first-option style="width: 100%">
                      <el-option v-for="bg in SCREEN_BACKGROUNDS" :key="bg.value" :label="bg.label" :value="bg.value" />
                    </el-select>
                  </el-form-item>

                  <el-form-item label="自动刷新间隔（秒，0 = 关闭）" size="small" style="margin-bottom: 6px">
                    <el-input-number v-model="devices.screen.refreshSeconds" :min="0" :max="3600" :step="30" style="width: 100%" />
                  </el-form-item>
                </template>

                <el-button
                  v-if="activeDevice !== 'pc' && customized[activeDevice]"
                  size="small"
                  :icon="RefreshLeft"
                  style="width: 100%; margin-top: 8px"
                  @click="resetDeviceFromPc(activeDevice)"
                >按电脑版重新生成{{ deviceLabel[activeDevice] }}布局</el-button>
              </div>

              <el-form-item label="点击图表联动其它图表" style="margin-top: 12px">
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
            <div class="filter-add-row">
              <el-button type="primary" link size="small" :icon="Plus" @click="addGlobalFilter">添加筛选器</el-button>
              <el-select
                v-model="paramRefPick"
                size="small" filterable clearable
                placeholder="引用全局参数…"
                style="width: 150px"
                @visible-change="(v: boolean) => v && loadParamCenter()"
                @focus="loadParamCenter()"
                @change="addParamRef"
              >
                <el-option
                  v-for="p in paramCenter.filter(x => !filterRoles.some(fr => fr.paramCode === x.code || fr.id === x.code))"
                  :key="p.code" :label="`${p.name}（${p.code}）`" :value="p.code"
                />
              </el-select>
            </div>

            <el-form v-if="editingFilter" label-position="top" size="small" class="filter-form" @submit.prevent>
              <el-form-item label="显示名称">
                <el-input v-model="editingFilter.label" placeholder="筛选器名称" />
              </el-form-item>
              <el-form-item label="角色">
                <el-select v-model="editingFilter.role" style="width: 100%" @change="onFilterStructChanged">
                  <el-option v-for="r in roleOptions" :key="r.value" :label="`角色：${r.label}`" :value="r.value" />
                </el-select>
                <div v-if="editingFilter.isGlobal" class="adopt-hint">这是全局参数「{{ editingFilter.param }}」的引用：名称/默认值在参数中心里改，这里不用配</div>
                <el-button
                  v-else-if="adoptCandidate"
                  link type="primary" size="small"
                  @click="adoptParam(filterRoles.indexOf(editingFilter!))"
                >
                  改用全局参数「{{ adoptCandidate.name }}」（各图表绑定一起改过去）
                </el-button>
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

            <!-- 图表绑定：行是图，列是筛选器。这里改的和「图表设置」里的下拉是同一份数据 -->
            <div v-if="filterRoles.length > 0" class="binding-matrix">
              <div class="matrix-head">
                <span class="sub-title">图表绑定</span>
                <el-tag v-if="missingBindingCount > 0" type="warning" size="small" effect="plain">{{ missingBindingCount }} 处不生效</el-tag>
              </div>
              <div class="hint line">每格选这张图数据集里对应的字段。留空 = 自动匹配；自定义筛选器留空则对这张图不生效。</div>
              <el-table v-if="panelCharts.length > 0" v-loading="matrixLoading" :data="panelCharts" size="small" border class="matrix-table">
                <el-table-column label="图表" min-width="150" fixed>
                  <template #default="{ row }">
                    <el-button link type="primary" size="small" class="matrix-chart" :title="`${row.chartName}（点开这张图的设置）`" @click="focusChart(row.i)">
                      {{ row.chartName }}
                    </el-button>
                  </template>
                </el-table-column>
                <el-table-column v-for="role in filterRoles" :key="role.id" :min-width="filterRoles.length > 2 ? 130 : 150">
                  <template #header>
                    <span :title="`${role.label || '未命名筛选器'}（${roleLabel[role.role] || role.role}）`">{{ role.label || '未命名筛选器' }}</span>
                  </template>
                  <template #default="{ row }">
                    <el-select
                      :model-value="row.bindings[role.id] || ''"
                      :placeholder="matrixCellState(role, row) === 'missing' ? '不生效' : '自动匹配'"
                      :class="['matrix-cell', `is-${matrixCellState(role, row)}`]"
                      clearable
                      filterable
                      @visible-change="(visible: boolean) => visible && loadItemFields(row.chartId)"
                      @update:model-value="(v: string) => setBinding(row.i, role.id, v || '')"
                    >
                      <el-option v-for="f in (itemFieldsCache.get(row.chartId) || [])" :key="f.id ?? f.fieldName" :label="bindingFieldLabel(f)" :value="f.fieldName" />
                    </el-select>
                  </template>
                </el-table-column>
              </el-table>
              <div v-else class="hint line">面板里还没有图表。从左侧图表库添加后，在这里给每张图绑定字段。</div>
            </div>

            <el-alert type="info" :closable="false" style="margin-top: 12px">
              <template #title>
                机构/科室取值是组织节点，服务端会翻译成业务取值并核对数据范围；时间/机构/科室/医生按数据集的参数字段映射自动匹配，
                名字对不上时在「图表绑定」里给对应图表手动指定字段。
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
                <el-form-item :label="`宽度（${deviceLabel[activeDevice]}端，占几列）`">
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
                <el-form-item :label="`高度（${deviceLabel[activeDevice]}端，占几行）`">
                  <el-input-number :model-value="selectedItem.h" :min="2" :max="60" @update:model-value="setSelectedHeight" />
                </el-form-item>
                <el-form-item label="锁定位置（锁定后不能拖动和缩放）">
                  <el-switch :model-value="!!selectedItem.static" @update:model-value="toggleSelectedLock" />
                </el-form-item>
                <el-button size="small" :icon="Hide" style="width: 100%; margin-bottom: 6px" @click="hideOnCurrentDevice(selectedItem.i)">
                  仅在{{ deviceLabel[activeDevice] }}端隐藏此图
                </el-button>
              </el-form>

              <el-divider border-style="dashed" style="margin: 8px 0 14px" />

              <div class="sub-title">筛选绑定（三端共用）</div>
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

              <el-button type="danger" plain :icon="Delete" style="width: 100%; margin-top: 14px" @click="removeItem(selectedItem.i)">从面板移除（三端同步）</el-button>
            </template>
            <div v-else class="hint block">点击画布中的图表，在这里设置它在当前端的尺寸、隐藏和筛选绑定</div>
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
  .title { font-weight: 600; font-size: 16px; color: #303133; min-width: 100px; }
  .actions { margin-left: auto; display: flex; gap: 8px; }
}
.device-switcher {
  display: inline-flex; align-items: center; gap: 4px;
  padding: 3px; background: #f0f2f5; border-radius: 8px;
  margin: 0 auto;
}
.device-tab {
  display: inline-flex; align-items: center; gap: 5px;
  padding: 5px 14px; border: 0; border-radius: 6px;
  background: transparent; color: #606266; font-size: 13px; cursor: pointer;
  transition: all 0.15s;
  &:hover { color: #409eff; }
  &.active { background: #fff; color: #409eff; font-weight: 600; box-shadow: 0 1px 3px rgba(0, 0, 0, 0.1); }
  &.disabled { opacity: 0.65; }
  .off-tag { font-size: 10px; padding: 0 4px; border-radius: 3px; background: #ebeef5; color: #909399; }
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
.canvas-banner {
  display: flex; align-items: center; flex-wrap: wrap; gap: 6px;
  padding: 6px 12px; font-size: 12px; border-left: 1px solid #e4e7ed; border-right: 1px solid #e4e7ed;
  &.is-warn { background: #fdf6ec; color: #b88230; border-top: 1px solid #faecd8; }
  &.is-info { background: #f4f4f5; color: #606266; border-top: 1px solid #e9e9eb; }
}
.restore-tag { cursor: pointer; &:hover { color: #409eff; border-color: #409eff; } }
.canvas-scroll { flex: 1; min-height: 0; overflow: auto; background: #e9ecf1; border: 1px solid #e4e7ed; border-top: none; border-radius: 0 0 8px 8px; }

.canvas-stage.is-screen-stage {
  margin: 14px auto;
  overflow: visible;
  position: relative;
}
// 电脑端按参考宽度缩放：占位块居中，页面加一圈投影，看得出 1280 宽的边界
.canvas-stage.is-pc-stage {
  margin: 14px auto;
  position: relative;
}
.panel-page.is-pc-scaled { box-shadow: 0 2px 12px rgba(15, 23, 42, 0.14); }
.pc-width-select { width: 96px; }
.pc-zoom {
  // 「适应」状态下的比例用主题色加粗，一眼看出现在不是手动调的
  .el-button + .el-button { margin-left: 0; }
  .is-fit { color: #409eff; font-weight: 600; }
}

.panel-page {
  min-height: 100%; box-sizing: border-box; background: #f0f2f5; position: relative;
  &.is-screen { background: #0a1628; padding: 12px; box-shadow: 0 4px 20px rgba(0, 0, 0, 0.3); }
  &.is-mobile {
    width: 390px; margin: 16px auto; min-height: calc(100% - 32px); box-sizing: content-box;
    border: 10px solid #1f2d3d; border-radius: 28px; background: #f5f6f8;
  }
}
.page-header {
  background: #fff; padding: 14px 20px; margin-bottom: 12px;
  h2 { margin: 0 0 10px 0; font-size: 18px; }
  .design-hint { margin-top: 8px; font-size: 12px; color: #e6a23c; }
  .active-params { margin-top: 8px; display: flex; flex-wrap: wrap; gap: 6px; }
}
.panel-page.is-dark-page .page-header {
  background: #1e293b; color: #f1f5f9; border-bottom: 1px solid #334155;
}
// 手机画布：顶栏（与实际手机页面同一个组件）贴着手机外框的圆角
.panel-page.is-mobile :deep(.mobile-header) { border-radius: 18px 18px 0 0; }
.palette-opt {
  display: flex; align-items: center; justify-content: space-between; width: 100%;
  .swatches { display: inline-flex; gap: 3px; i { display: inline-block; width: 10px; height: 10px; border-radius: 2px; } }
}
.screen-fold-line {
  position: absolute; left: 0; right: 0; border-top: 2px dashed rgba(230, 162, 60, 0.85); pointer-events: none; z-index: 20;
  span {
    position: absolute; right: 16px; top: -22px; font-size: 12px;
    background: rgba(230, 162, 60, 0.92); color: #fff; padding: 2px 8px; border-radius: 4px;
  }
}
.page-grid {
  position: relative;
  &.empty { min-height: 420px; display: flex; align-items: center; justify-content: center; }
}
.is-pc .page-grid { padding: 0 calc(12px - var(--gap-x)) 12px calc(12px + var(--gap-x)); }
.is-screen .page-grid { padding: 0 calc(12px - var(--gap-x)) 0 calc(12px + var(--gap-x)); }
.is-mobile .page-grid { padding: 0 8px 8px; }
.canvas-empty { grid-column: 1 / -1; }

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

.item-toolbar {
  position: absolute; top: 5px; right: 8px; z-index: 5; display: none; align-items: center; gap: 6px;
  padding: 0 2px; border-radius: 6px; background: rgba(255, 255, 255, 0.94); box-shadow: 0 1px 6px rgba(0, 0, 0, 0.14);
  // 按钮之间不留 Element Plus 默认的 12px 间距：画布窄的时候卡片只有一百来像素宽，工具栏越窄越不容易被卡片边缘裁掉
  :deep(.el-button + .el-button) { margin-left: 0; }
  .size-text { display: none; font-size: 11px; color: #606266; padding: 0 4px; }
}
.canvas-item:hover .item-toolbar, .canvas-item.selected .item-toolbar { display: inline-flex; }
.page-grid :deep(.vgl-item--resizing) .item-toolbar .size-text { display: inline; }
.canvas-item:hover :deep(.panel-card__head), .canvas-item.selected :deep(.panel-card__head) { padding-right: 96px; }
.page-grid :deep(.vgl-item--resizing) .panel-card__head { padding-right: 132px; }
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
.device-checks { display: flex; gap: 14px; }
.device-box {
  padding: 10px 12px; background: #f8f9fb; border: 1px solid #ebeef5; border-radius: 6px;
}
.device-box-head { display: flex; align-items: center; justify-content: space-between; margin-bottom: 4px; }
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
.filter-add-row { display: flex; align-items: center; gap: 8px; margin-top: 4px; }
.adopt-hint { font-size: 12px; color: #909399; line-height: 1.5; }
.filter-flags { display: flex; gap: 16px; margin-bottom: 12px; }
.item-info { margin-bottom: 12px; }
.item-name { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.item-sub { display: flex; align-items: center; gap: 10px; margin-top: 6px; }
.link { font-size: 12px; color: #409eff; text-decoration: none; &:hover { text-decoration: underline; } }
.preset-row { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 6px; }
.sub-title { font-size: 13px; font-weight: 600; color: #303133; margin-bottom: 4px; }

// ---------- 筛选绑定矩阵 ----------
.binding-matrix { margin-top: 16px; }
.matrix-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.matrix-table { margin-top: 8px; width: 100%; }
.matrix-chart { max-width: 100%; :deep(span) { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
// 没绑定字段的自定义筛选器：占位文字用警示色，一眼看出哪格不生效
.matrix-cell.is-missing :deep(.el-select__placeholder.is-transparent) { color: var(--el-color-warning); }
.config-nav-btn {
  position: relative;
  .nav-warning-dot {
    position: absolute; top: 3px; right: 3px; width: 6px; height: 6px; border-radius: 50%;
    background: var(--el-color-warning);
  }
  &.active .nav-warning-dot { background: #fff; }
}
</style>
