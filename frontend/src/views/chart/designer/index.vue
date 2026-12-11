<script setup lang="ts">
import { ref, computed, watch, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Close, Delete, Plus, Rank, Search, MagicStick, DArrowLeft, DArrowRight, ArrowLeft, ArrowRight } from '@element-plus/icons-vue'
import {
  getDatasetList, getDatasetDetail, syncDatasetFields, updateDatasetField, updateDataset, createDataset, previewDataset,
  type Dataset, type DatasetDetail, type DatasetField, type PreviewResult
} from '@/api/dataset'
import { getDatasourceList, type Datasource } from '@/api/datasource'
import PermissionFieldSelects, { type PermissionFields } from '@/components/permission/PermissionFieldSelects.vue'
import {
  getChartDetail, getChartList, createChart, updateChart, previewChart, assignChartCategory,
  type ChartQueryResult, type TableExportFormat,
  type ChartSpecV2, type ChartSpecDimension, type ChartSpecStyle, type ChartSpecTable, type ChartSpecSort, type ChartSpecTopN, type ChartSpecFormat,
  type TableSpecColumn, type TableSpecRule
} from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import { downloadChartDraft } from '@/components/chart/tableExport'
import { CHART_TYPES, isValidSpecAlias, styleCaps } from '@/utils/chartTypes'
import { measureKey, renameMeasureAlias } from '@/utils/chartSpecEdit'
import { useSplitLayout } from '@/composables/useSplitLayout'
import { aiDatasetChat } from '@/api/ai'
import { useUserStore } from '@/stores/user'

/**
 * 设计器里的图表定义。载入、新建、AI 配图都先经过 normalizeSpec 补齐缺省值，所以在这里：
 * 样式、排序、TOP N 一定在；每个度量的数值格式一定是对象；表格配置只要存在，列设置和条件格式一定是数组。
 * 类型按这个事实写，槽位和「字段设置」里的输入框就能直接读写，不用到处判空。
 * 存库、发给后端的形状与 api/chart.ts 的 ChartSpecV2 完全一致。
 */
type DesignMeasure = Omit<ChartSpecV2['measures'][number], 'format'> & { format: ChartSpecFormat }
type DesignFilter = Omit<ChartSpecV2['filters'][number], 'value'> & { value?: any }
type DesignTable = Omit<ChartSpecTable, 'columns' | 'rules'> & { columns: TableSpecColumn[]; rules: TableSpecRule[] }
type DesignSpec = Omit<ChartSpecV2, 'measures' | 'filters' | 'sort' | 'topN' | 'style' | 'table'> & {
  measures: DesignMeasure[]
  filters: DesignFilter[]
  sort: ChartSpecSort
  topN: ChartSpecTopN
  style: ChartSpecStyle
  table: DesignTable | null
}

const route = useRoute()
const router = useRouter()
// 设计器里预览/编辑/新建数据集走的是数据集设计接口，没有该权限的账号不显示入口
const userStore = useUserStore()

const chartId = ref<number | null>(null)
const savedName = ref('')
const dirty = ref(false)
const saving = ref(false)
const previewing = ref(false)

const datasetList = ref<Dataset[]>([])
const fields = ref<DatasetField[]>([])
const result = ref<ChartQueryResult | null>(null)
const skippedHints = ref<string[]>([])
const showSqlVisible = ref(false)

// ---------- 表单与定义 ----------

const form = ref({
  name: '',
  datasetId: 0,
  chartType: 'bar' as string,
  remark: '',
  /** 所属分类（图表管理里按它归档）；空 = 未分类 */
  category: ''
})

/** 已保存的分类：保存时只有变了才调归类接口 */
let savedCategory = ''
/** 可选的分类 = 已有图表填过的分类名；下拉里也可以直接输入新名称 */
const categoryOptions = ref<string[]>([])
async function loadCategories() {
  try {
    const res = await getChartList()
    if (res.code !== 0) return
    categoryOptions.value = [...new Set((res.data || []).map((c: { category?: string | null }) => (c.category || '').trim()).filter(Boolean))]
      .sort((a, b) => a.localeCompare(b, 'zh-CN'))
  } catch (e) {
    console.warn('加载分类失败', e)
  }
}

// 样式的缺省值：老定义、AI 生成的定义里缺哪些键就补哪些（normalizeSpec 用同一份）
const DEFAULT_STYLE = (): ChartSpecStyle => ({
  showLegend: true, showLabel: false, stack: false, colors: [], xAxisRotate: 0, yAxisName: '', gaugeMax: null,
  animation: true, animationDuration: 1000
})

// 表格配置的缺省值（与后端 ChartSpecTable 的缺省值一致）；只有表格类型的图表才有
const DEFAULT_TABLE = (): DesignTable => ({
  mode: 'matrix',
  showTotal: false,
  showSubtotal: true,
  zebra: false,
  maxColumns: 60,
  showRowTotal: true,
  showRowNumber: false,
  columns: [],
  rules: []
})

/** 阈值高亮的比较方式 */
const RULE_OPERATORS = [
  { label: '>', value: '>' }, { label: '≥', value: '>=' }, { label: '<', value: '<' }, { label: '≤', value: '<=' },
  { label: '=', value: '=' }, { label: '≠', value: '!=' }, { label: '介于', value: 'between' }
]

/** 四种表格形态的说明（样式区的"表格"面板里显示） */
const TABLE_MODE_HINTS: Record<string, string> = {
  matrix: '基本表-矩阵：连续的二维表格，完整细边框，可带斑马纹和底部合计',
  split: '基本表-分体：表头与表体之间留一条间距，不加外框和竖线，只保留横向分隔线',
  group: '分组表格：按行维度逐级分组，同组的单元格纵向合并，每个上级分组后带一行小计，表尾是合计',
  pivot: '交叉表格：行维度在左，列维度在顶部横向展开，交叉格显示各个度量，带行合计列和合计行'
}

/** 一张空白图的定义（新建，或换了编号还没读出来时的起点）；样式、表格配置的缺省值在上面 */
const defaultSpec = (): DesignSpec => ({
  version: 2,
  title: '',
  dimensions: [],
  seriesDimension: null,
  measures: [],
  filters: [],
  sort: { field: '', dir: 'desc' },
  topN: { enabled: false, count: 10, showOther: true },
  compare: null,
  style: DEFAULT_STYLE(),
  click: null,
  table: null
})

/** 图表定义（类型见 api/chart.ts 的 ChartSpecV2，与后端一致） */
const spec = ref<DesignSpec>(defaultSpec())

// 图表类型：全站共用的中文名与槽位说明（下拉框里显示中文名，存库的是类型代码）
const chartTypes = CHART_TYPES

const aggOptions = [
  { label: '求和', value: 'sum' },
  { label: '计数', value: 'count' },
  { label: '去重计数', value: 'count_distinct' },
  { label: '平均', value: 'avg' },
  { label: '最大', value: 'max' },
  { label: '最小', value: 'min' }
]
const AGG_VALUES = aggOptions.map(o => o.value)

const operatorOptions = ['=', '!=', '>', '<', '>=', '<=', 'like', 'in', 'notnull', 'isnull']

const grainOptions = [
  { label: '年', value: 'year' },
  { label: '季度', value: 'quarter' },
  { label: '月', value: 'month' },
  { label: '周', value: 'week' },
  { label: '日', value: 'day' }
]

// ---------- AI 智能配图（阶段9） ----------
const aiQuestion = ref('')
const aiLoading = ref(false)
const aiHint = ref('')

async function aiApply() {
  if (!form.value.datasetId || !aiQuestion.value.trim()) return
  aiLoading.value = true
  aiHint.value = ''
  try {
    const currentSpec = spec.value.measures.length > 0 ? specToJson() : undefined
    const res = await aiDatasetChat(form.value.datasetId, aiQuestion.value.trim(), currentSpec)
    if (res.code === 0 && res.data) {
      const applied = normalizeSpec(JSON.parse(res.data.specJson))
      spec.value = applied
      // 定义整体换掉了：原来选中的字段已经不在了
      selectedField.value = null
      if (res.data.recommendation?.chartType) {
        form.value.chartType = res.data.recommendation.chartType
        aiHint.value = `已应用 AI 定义；按数据特征推荐图表类型：${form.value.chartType}（${res.data.recommendation.reason}）`
      } else {
        aiHint.value = '已应用 AI 定义'
      }
      if (res.data.notes?.length) aiHint.value += '；' + res.data.notes.join('；')
      markDirty()
      schedulePreview()
    } else {
      aiHint.value = ''
      ElMessage.error(res.message || 'AI 生成失败')
    }
  } catch (e) {
    aiHint.value = ''
    ElMessage.error('AI 生成失败')
    console.error(e)
  } finally {
    aiLoading.value = false
  }
}

// ---------- 点击行为（阶段6） ----------
const clickAction = computed({
  get: () => spec.value.click?.action || '',
  set: (val: string) => {
    if (!val) { spec.value.click = null; markDirty(); schedulePreview(); return }
    const click: any = { action: val }
    if (val === 'drill') {
      // 默认路径：当前行维度 + 现有字段里的第一个日期字段（按月）
      const dim = spec.value.dimensions?.[0]
      const dateField = fields.value.find(f => f.role === 'date')?.fieldName
      click.drillPath = []
      if (dim?.field) click.drillPath.push({ field: dim.field, alias: dim.alias, granularity: dim.granularity })
      if (dateField && dateField !== dim?.field) click.drillPath.push({ field: dateField, granularity: 'month' })
    }
    if (val === 'detail') click.detail = { datasetId: detailDatasetId.value || 0, mappings: {} }
    if (val === 'navigate') click.navigate = { type: navigateType.value, target: navigateTarget.value, paramMap: parseNavigateParamMap() }
    spec.value.click = click
    markDirty()
    schedulePreview()
  }
})

const detailDatasetId = computed({
  get: () => spec.value.click?.detail?.datasetId || undefined,
  set: (val: number | undefined) => {
    if (!spec.value.click) return
    spec.value.click.detail = { datasetId: val || 0, mappings: spec.value.click.detail?.mappings || {} }
  }
})

const navigateType = computed({
  get: () => spec.value.click?.navigate?.type || 'panel',
  set: (val: string) => {
    if (spec.value.click?.navigate) spec.value.click.navigate.type = val
  }
})

const navigateTarget = computed({
  get: () => spec.value.click?.navigate?.target || '',
  set: (val: string) => {
    if (spec.value.click?.navigate) spec.value.click.navigate.target = val
  }
})

const navigateParamMap = computed({
  get: () => {
    const map = spec.value.click?.navigate?.paramMap || {}
    return Object.entries(map).map(([k, v]) => `${k}: ${v}`).join(', ')
  },
  set: (val: string) => {
    if (spec.value.click?.navigate) spec.value.click.navigate.paramMap = parseNavigateParamMapText(val)
  }
})

function parseNavigateParamMap(): Record<string, string> {
  const map = spec.value.click?.navigate?.paramMap || {}
  return Object.keys(map).length ? map : parseNavigateParamMapText(navigateParamMap.value)
}

function parseNavigateParamMapText(text: string): Record<string, string> {
  const result: Record<string, string> = {}
  for (const part of (text || '').split(/[,\n]/)) {
    const idx = part.indexOf(':')
    if (idx > 0) {
      const k = part.slice(0, idx).trim()
      const v = part.slice(idx + 1).trim()
      if (k && v) result[k] = v
    }
  }
  return result
}

function isDateParamField(fieldName: string): boolean {
  return fields.value.some(f => f.fieldName === fieldName && f.role === 'date')
}

function addDrillStep() {
  if (!spec.value.click) return
  const path = spec.value.click.drillPath || []
  spec.value.click.drillPath = path
  const used = new Set(path.map(x => x.field))
  const next = fields.value.find(f => !used.has(f.fieldName))
  path.push({ field: next?.fieldName || '', granularity: next?.role === 'date' ? 'month' : undefined })
  markDirty()
}

function removeDrillStep(i: number) {
  if (!spec.value.click) return
  spec.value.click.drillPath?.splice(i, 1)
  markDirty()
  schedulePreview()
}

// ---------- 字段 ----------
// 角色只是"初始建议"：自动识别可能不准，任意字段都能拖进任意槽位，角色可在字段行上直接改。

type FieldRole = 'dim' | 'measure' | 'date'
type SlotKind = 'dim' | 'series' | 'measure'

const roleKinds: FieldRole[] = ['dim', 'measure', 'date']
const roleLabel: Record<FieldRole, string> = { dim: '维度', measure: '度量', date: '日期' }
const roleOf = (f: DatasetField): FieldRole => (f.role === 'measure' || f.role === 'date' ? f.role : 'dim')

const NUMERIC_TYPE = /int|numeric|decimal|double|float|real|number|money|serial/i
const isNumeric = (f: DatasetField) => NUMERIC_TYPE.test(f.dataType || '')

// 未选择数据集时下拉框显示占位符（而不是 0）
const datasetIdModel = computed({
  get: () => form.value.datasetId || undefined,
  set: (v: number | undefined) => { form.value.datasetId = v ?? 0 }
})

// 日期判定：角色为准；其次看底层类型，再看字段名/中文名（xxx_date / xxx_time / 日期 / 月份 …）
const isDateField = (f: DatasetField) => {
  if (f.role === 'date') return true
  if (/date|time|timestamp/i.test(f.dataType || '')) return true
  const n = (f.fieldName || '').toLowerCase()
  return /(^|_)(date|time|datetime|timestamp|month|year|quarter)(_|$)/.test(n)
    || /(date|time|_at)$/.test(n)
    || /日期|时间|年月|月份|年份|季度/.test(f.fieldAlias || '')
}

const fieldByName = (name: string) => fields.value.find(f => f.fieldName === name)
// 槽位引用的字段在当前数据集里已不存在（改过 SQL 之后）；字段表还没加载出来时不判断
const isMissingField = (name: string) => fields.value.length > 0 && !!name && name !== '*' && !fieldByName(name)
const fieldLabel = (f: DatasetField) => (f.fieldAlias && f.fieldAlias !== f.fieldName ? `${f.fieldAlias} (${f.fieldName})` : f.fieldName)

const fieldKeyword = ref('')
const roleFilter = ref<'all' | FieldRole>('all')
const shownFields = computed(() => {
  const kw = fieldKeyword.value.trim().toLowerCase()
  return fields.value.filter(f => {
    if (roleFilter.value !== 'all' && roleOf(f) !== roleFilter.value) return false
    if (kw && !`${f.fieldName} ${f.fieldAlias || ''}`.toLowerCase().includes(kw)) return false
    return true
  })
})

// 列表按角色分组显示（日期 / 维度 / 度量，与上面的筛选按钮同序），组内保持数据集的字段顺序；
// 不分组的话维度、度量、日期混在一起，字段多时不好找
const roleGroupOrder: FieldRole[] = ['date', 'dim', 'measure']
const fieldGroups = computed(() => {
  const groups = roleGroupOrder.map(role => ({ role, label: roleLabel[role], items: [] as DatasetField[] }))
  for (const f of shownFields.value) groups[roleGroupOrder.indexOf(roleOf(f))].items.push(f)
  return groups
})

// 默认聚合：数据集里已为度量配了聚合则沿用；数值列求和；非数值列计数
const defaultAgg = (f: DatasetField) => {
  if (f.role === 'measure' && f.aggType && AGG_VALUES.includes(f.aggType)) return f.aggType
  return isNumeric(f) ? 'sum' : 'count'
}
const defaultGrain = (f: DatasetField) => (isDateField(f) ? 'month' : null)

// 非数值字段只能计数；数值字段可用全部聚合
const aggOptionsFor = (m: any) => {
  if (m?.agg === 'formula') return [{ label: '公式', value: 'formula' }]
  const f = fieldByName(m.field)
  return f && !isNumeric(f) ? aggOptions.filter(o => o.value === 'count' || o.value === 'count_distinct') : aggOptions
}
// 槽位里的维度是否按日期粒度聚合（来源字段找得到就按字段判断，找不到沿用已有粒度）
const dimIsDateLike = (d: any) => {
  const f = d ? fieldByName(d.field) : undefined
  return f ? isDateField(f) : !!d?.granularity
}

// ---------- 加载 ----------

/** 正在按编号打开一张图：期间定义的变化不记"未保存" */
let loadingChart = false

onMounted(async () => {
  await Promise.all([loadDatasets(), loadCategories()])
  await openChart(route.params.id ? Number(route.params.id) : 0)
})

/**
 * 按路由上的编号打开一张图：第一次进入和「同一个页面里换了编号」都走这里。
 * 换编号（手改网址、浏览器前进后退）时先把上一张留下的东西清干净——预览结果、字段、页签、
 * AI 输入、SQL 预览、URL 参数——并让还在路上的预览请求作废；图不存在就停在空白的新建状态。
 */
async function openChart(id: number) {
  loadingChart = true
  try {
    if (previewTimer) clearTimeout(previewTimer)
    previewSeq += 1
    previewing.value = false
    result.value = null
    skippedHints.value = []
    queriedSignature = ''
    fields.value = []
    currentDataset.value = null
    showSqlVisible.value = false
    sqlText.value = ''
    sqlLoading.value = false
    aiQuestion.value = ''
    aiHint.value = ''
    draggingField.value = null
    hoverSlot.value = ''
    selectedField.value = null
    fieldKeyword.value = ''
    roleFilter.value = 'all'
    activeTab.value = 'style'
    previewMode.value = 'chart'
    darkPreview.value = false
    parseUrlParams()
    // 先把编号记上再载入：保存时按「有没有编号」决定是更新还是新建，这里不记的话，改已有的图会被存成一张新图
    chartId.value = id > 0 ? id : null
    savedName.value = ''
    savedCategory = ''
    form.value = { name: '', datasetId: 0, chartType: 'bar', remark: '', category: '' }
    spec.value = defaultSpec()
    // 图不存在：停在空白的新建状态，不能留着一个没有对应图表的编号
    if (id > 0 && !(await loadChart(id))) chartId.value = null
    // 等上面这些改动触发的监听都跑完，再记"已保存"
    await nextTick()
  } finally {
    loadingChart = false
    dirty.value = false
  }
}

async function loadDatasets() {
  const res = await getDatasetList()
  if (res.code === 0) datasetList.value = res.data || []
}

// 字段按数据集缓存，避免 watch 与显式调用重复请求
let loadedDatasetId = 0
let fieldsRequest: Promise<void> | null = null
/** 当前数据集的完整定义（SQL/名称），就地预览与编辑时用 */
const currentDataset = ref<DatasetDetail | null>(null)

function loadDatasetFields(datasetId: number): Promise<void> {
  if (loadedDatasetId === datasetId && (fieldsRequest || fields.value.length > 0)) {
    return fieldsRequest ?? Promise.resolve()
  }
  loadedDatasetId = datasetId
  fieldsRequest = getDatasetDetail(datasetId)
    .then(res => {
      if (res.code === 0 && res.data) applyDatasetDetail(res.data)
    })
    .finally(() => { fieldsRequest = null })
  return fieldsRequest
}

/** 计算字段（阶段7）：来自数据集 calcFields，合成可拖拽的字段条目（无 id；不参与行内保存/改角色） */
function calcFieldEntries(calcJson: string | undefined | null): DatasetField[] {
  let rows: Array<{ name?: string; expr?: string }> = []
  try { rows = JSON.parse(calcJson || '[]') || [] } catch { /* 坏格式当空 */ }
  return rows
    .filter(r => r?.name)
    .map((r, i) => ({
      id: -1 - i,
      fieldName: r.name!,
      fieldAlias: r.name!,
      dataType: '',
      role: 'dim',
      aggType: 'none'
    } as DatasetField))
}

// ---------- 计算度量（阶段7） ----------
async function addFormulaMeasure() {
  try {
    const { value } = await ElMessageBox.prompt(
      '公式里用 [[度量别名]] 引用其他度量的聚合值，支持四则运算与 NULLIF（除零保护）。例：[[总费用]] / NULLIF([[就诊人次]], 0)',
      '添加计算度量',
      { inputPlaceholder: '[[总费用]] / NULLIF([[就诊人次]], 0)', inputValidator: (v: string) => (v && v.trim() ? true : '请输入公式') }
    )
    const formula = value.trim()
    const aliasRes = await ElMessageBox.prompt('计算度量的名称（如 人均费用）', '度量名称', {
      inputValidator: (v: string) => (v && v.trim() ? true : '请输入名称')
    })
    const alias = aliasRes.value.trim()
    spec.value.measures.push({ field: '', alias, agg: 'formula', formula, format: DEFAULT_MEASURE_FORMAT() })
    markDirty()
    schedulePreview()
  } catch { /* 取消 */ }
}

function applyDatasetDetail(d: DatasetDetail) {
  currentDataset.value = d
  fields.value = [...(d.fields || []), ...calcFieldEntries(d.calcFields)]
  loadedDatasetId = d.id
}

/** 重新读取当前数据集定义（就地改过 SQL 后要刷新）；字段表由同步接口维护，这里不动本地字段列表 */
async function reloadDatasetDetail(datasetId: number) {
  const res = await getDatasetDetail(datasetId)
  if (res.code === 0 && res.data && form.value.datasetId === datasetId) currentDataset.value = res.data
}

/** 按编号读一张图；图不存在时提示并返回 false */
async function loadChart(id: number): Promise<boolean> {
  const res = await getChartDetail(id)
  if (res.code !== 0 || !res.data) {
    ElMessage.warning(res.message || '这张图表不存在')
    return false
  }
  form.value = {
    name: res.data.name,
    datasetId: res.data.datasetId,
    chartType: res.data.chartType,
    remark: res.data.remark || '',
    category: res.data.category || ''
  }
  savedCategory = res.data.category || ''
  // 这个图表的分类不在选项里（例如列表里被改过名）：补进去，否则下拉只显示代码不显示名称
  if (savedCategory && !categoryOptions.value.includes(savedCategory)) categoryOptions.value = [...categoryOptions.value, savedCategory].sort((a, b) => a.localeCompare(b, 'zh-CN'))
  savedName.value = res.data.name
  // v2 或旧配置统一由后端解析成 v2（后端返回的 configJson 原文仍是旧格式，
  // 前端直接 Parse：含 version=2 用 v2，否则按 v1 形状迁移）
  spec.value = normalizeSpec(parseSpec(res.data.configJson))
  await loadDatasetFields(res.data.datasetId)
  ensureTableSpec()
  schedulePreview()
  return true
}

function parseSpec(configJson: string): any {
  try {
    const obj = JSON.parse(configJson || '{}')
    if (obj && obj.version >= 2) return obj
    // v1 → v2（与后端 ChartSpecMigrator 等价的前端迁移）
    const v2: any = {
      version: 2,
      title: obj.title || '',
      dimensions: (obj.dimensions || []).map((d: any) => ({ field: d.field, alias: d.alias, granularity: null })),
      seriesDimension: null,
      measures: (obj.measures || []).map((m: any) => ({ field: m.field, alias: m.alias, agg: m.aggType || m.agg || 'sum', format: null })),
      filters: (obj.preFilters || []).map((f: any) => ({ field: f.field, operator: f.operator, value: f.value, enabled: f.enabled !== false })),
      sort: { field: '', dir: 'desc' },
      topN: { enabled: false, count: 10, showOther: true },
      compare: obj.compare
        ? {
            yoyEnabled: !!obj.compare.yoyEnabled,
            momEnabled: !!obj.compare.momEnabled,
            dateField: obj.compare.dateField || '',
            granularity: obj.compare.dateGranularity || 'month'
          }
        : null,
      style: DEFAULT_STYLE()
    }
    return v2
  } catch {
    return JSON.parse(JSON.stringify(spec.value))
  }
}

// 度量数值格式的缺省值：不带 decimals 键 = 自动（显示时最多 2 位）
const DEFAULT_MEASURE_FORMAT = (): ChartSpecFormat => ({ type: 'number', unit: '' })

/**
 * 发给后端 / 存库的定义。小数位留空（自动）时去掉 decimals 键：
 * 旧后端把它当非空整数，遇到 null 会整份定义解析失败（预览退化成"无可用维度/度量"）
 */
function specToJson(): string {
  const s = spec.value
  return JSON.stringify({
    ...s,
    measures: s.measures.map(m =>
      (m.format.decimals == null ? { ...m, format: { ...m.format, decimals: undefined } } : m))
  })
}

/** 表格配置补齐缺省值：列设置、条件格式一定是数组（设计器里按别名往里加条目） */
function normalizeTable(raw: ChartSpecTable): DesignTable {
  return { ...DEFAULT_TABLE(), ...raw, columns: raw.columns || [], rules: raw.rules || [] }
}

/** 把读出来的定义补齐成设计器里的样子：缺的节点补上缺省值，输入框才能直接读写 */
function normalizeSpec(raw: ChartSpecV2): DesignSpec {
  return {
    ...raw,
    dimensions: raw.dimensions || [],
    seriesDimension: raw.seriesDimension || null,
    // 旧版图表、AI 生成的定义里度量没有 format（或为 null），补成对象
    measures: (raw.measures || []).map(m => ({ ...m, format: { ...DEFAULT_MEASURE_FORMAT(), ...(m.format || {}) } })),
    filters: (raw.filters || []).map(f => ({ ...f })),
    sort: { field: '', dir: 'desc', ...(raw.sort || {}) },
    topN: { enabled: false, count: 10, showOther: true, ...(raw.topN || {}) },
    click: raw.click && raw.click.action ? raw.click : null,
    style: { ...DEFAULT_STYLE(), ...(raw.style || {}) },
    table: raw.table ? normalizeTable(raw.table) : null
  }
}

const isTableType = computed(() => form.value.chartType === 'table')

/**
 * 图表类型是表格时保证有表格配置节点。
 * 老的表格图表没有配置：带了列维度的一直是按交叉表显示的（后端对没有配置的定义就这么处理），保存后保持不变。
 */
function ensureTableSpec() {
  if (!isTableType.value) return
  if (!spec.value.table) {
    spec.value.table = {
      ...DEFAULT_TABLE(),
      mode: spec.value.seriesDimension && spec.value.dimensions.length ? 'pivot' : 'matrix'
    }
  }
  ensureColumnSettings()
}

/** 每个度量在列设置里有一条（按别名对应）；交叉表里这一条作用于该度量的各个列 */
function ensureColumnSettings() {
  if (!spec.value.table) return
  const columns = spec.value.table.columns
  for (const m of spec.value.measures) {
    const key = m.alias || m.field
    if (!columns.find((c: any) => c.key === key)) columns.push({ key, group: '', hidden: false, width: undefined, align: '' })
  }
}

// 度量增减后列设置跟着补齐（在渲染前完成，模板里只读）
watch(() => spec.value.measures.map((m: any) => m.alias || m.field).join(','), ensureColumnSettings, { flush: 'pre' })

watch(() => form.value.chartType, () => {
  // 类型变了，后端按类型决定能不能用多个行维度：即使定义没动也要重新取数
  ensureTableSpec()
  schedulePreview()
})

// 堆叠：样式开关；图表类型选了"堆叠柱"也算开着（老定义用的是类型，渲染器两者都认）
const stackOn = computed({
  get: () => spec.value.style.stack === true || form.value.chartType === 'stacked_bar',
  set: (v: boolean) => {
    spec.value.style.stack = v
    if (!v && form.value.chartType === 'stacked_bar') form.value.chartType = 'bar'
  }
})

// ---------- 字段操作 ----------

// 把字段放进槽位：行、系列维度各只放一个（再放即替换）；表格可以放多个行维度；度量可放多个
function addToSlot(f: DatasetField | undefined, slot: SlotKind) {
  if (!f || !f.fieldName) return
  const alias = f.fieldAlias || f.fieldName
  if (slot === 'dim') {
    if (isTableType.value) {
      // 表格按多个行维度分组（最多 3 个），顺序用标签上的箭头调
      if (spec.value.dimensions.some((d: any) => d.field === f.fieldName)) {
        ElMessage.info('该字段已在行维度中，可用标签上的箭头调整顺序')
        return
      }
      if (spec.value.dimensions.length >= MAX_TABLE_DIMS) {
        ElMessage.warning(`表格最多支持 ${MAX_TABLE_DIMS} 个行维度，请先移除一个`)
        return
      }
      spec.value.dimensions.push({ field: f.fieldName, alias, granularity: defaultGrain(f) })
    } else {
      spec.value.dimensions = [{ field: f.fieldName, alias, granularity: defaultGrain(f) }]
    }
  } else if (slot === 'series') {
    spec.value.seriesDimension = { field: f.fieldName, alias, granularity: defaultGrain(f) }
  } else {
    const agg = defaultAgg(f)
    if (spec.value.measures.find((m: any) => m.field === f.fieldName && m.agg === agg)) {
      ElMessage.info('该字段已在度量中；想换聚合方式，点它的标签后在右侧「字段设置」里改')
      return
    }
    spec.value.measures.push({ field: f.fieldName, alias, agg, format: DEFAULT_MEASURE_FORMAT() })
  }
  markDirty()
  schedulePreview()
}

// 双击字段快速加入：度量角色的字段→度量（文本列靠计数），其余→行维度
function quickAdd(f: DatasetField) {
  if (roleOf(f) === 'measure' && !isDateField(f)) addToSlot(f, 'measure')
  else addToSlot(f, 'dim')
}

// 字段当前被用在哪些槽位（字段行上的高亮）
function usageOf(f: DatasetField): SlotKind[] {
  const used: SlotKind[] = []
  if (spec.value.dimensions.some((d: any) => d.field === f.fieldName)) used.push('dim')
  if (spec.value.seriesDimension?.field === f.fieldName) used.push('series')
  if (spec.value.measures.some((m: any) => m.field === f.fieldName)) used.push('measure')
  return used
}

// 行内切换角色：本地立即生效，并保存回数据集（保存失败只是临时生效，不影响出图）
async function changeRole(f: DatasetField, role: string) {
  if (!roleKinds.includes(role as FieldRole) || roleOf(f) === role) return
  const idx = fields.value.indexOf(f)
  if (idx < 0) return
  const next: DatasetField = {
    ...f,
    role: role as FieldRole,
    aggType: role === 'measure' ? defaultAgg(f) : 'none'
  }
  fields.value.splice(idx, 1, next)
  if (!form.value.datasetId || !f.id) return
  const res = await updateDatasetField(form.value.datasetId, f.id, { role: next.role, aggType: next.aggType })
  if (res.code === 404) {
    ElMessage.info('角色已临时生效；重启后端到最新版本后可保存回数据集')
  } else if (res.code !== 0) {
    ElMessage.warning(`角色已临时生效，保存到数据集失败：${res.message || '请求失败'}`)
  }
}

// 拖拽：字段行 → 槽位（拖到预览区则按字段角色自动决定去向）
const draggingField = ref<DatasetField | null>(null)
const hoverSlot = ref<SlotKind | 'chart' | ''>('')

function onDragStart(f: DatasetField, e: DragEvent) {
  draggingField.value = f
  if (e.dataTransfer) {
    e.dataTransfer.setData('text/plain', f.fieldName)
    e.dataTransfer.effectAllowed = 'copy'
  }
}

function onDragEnd() {
  draggingField.value = null
  hoverSlot.value = ''
}

function onDrop(slot: SlotKind | 'auto') {
  const f = draggingField.value
  onDragEnd()
  if (!f) return
  if (slot === 'auto') quickAdd(f)
  else addToSlot(f, slot)
}

// 在区域内部的子元素之间移动不算离开
function onDragLeave(slot: SlotKind | 'chart', e: DragEvent) {
  const el = e.currentTarget as HTMLElement | null
  if (el && e.relatedTarget && el.contains(e.relatedTarget as Node)) return
  if (hoverSlot.value === slot) hoverSlot.value = ''
}

const isEmptySpec = computed(() =>
  spec.value.dimensions.length === 0 && !spec.value.seriesDimension && spec.value.measures.length === 0
)

function clearSlots() {
  spec.value.dimensions = []
  spec.value.seriesDimension = null
  spec.value.measures = []
  result.value = null
  selectedField.value = null
  markDirty()
}

// 智能配图：按字段角色给出一张能直接出图的默认配置
// 有日期字段→按月趋势（折线）；有文本维度→维度对比（柱状）；只有数值→KPI
function autoConfigure() {
  const fs = fields.value
  if (fs.length === 0) return
  const date = fs.find(f => roleOf(f) === 'date') || fs.find(isDateField)
  const dim = fs.find(f => roleOf(f) === 'dim' && !isNumeric(f))
  // 度量候选：角色是度量的字段优先（就诊号这类文本列靠去重计数做度量，不能只看是否数值列）
  const measureRole = fs.filter(f => roleOf(f) === 'measure' && !isDateField(f))
  const numeric = fs.filter(f => isNumeric(f) && !isDateField(f))
  const ms = (measureRole.length > 0 ? measureRole : numeric).slice(0, 2)

  spec.value.dimensions = []
  spec.value.seriesDimension = null
  spec.value.measures = []
  if (date) addToSlot(date, 'dim')
  else if (dim) addToSlot(dim, 'dim')
  for (const m of ms) addToSlot(m, 'measure')
  if (!date && !dim && ms.length === 0) addToSlot(fs[0], 'measure')
  form.value.chartType = date ? 'line' : dim ? 'bar' : 'kpi'
}

async function applyAuto() {
  if (!isEmptySpec.value) {
    try {
      await ElMessageBox.confirm('将用智能推荐替换当前的字段配置，是否继续？', '智能配图', { type: 'warning' })
    } catch {
      return
    }
  }
  autoConfigure()
}

// 用户主动切换数据集：旧字段配置已不适用，加载字段后直接配一张图
async function onDatasetChange(nv: number) {
  if (!nv) return
  await loadDatasetFields(nv)
  clearSlots()
  autoConfigure()
}

const syncing = ref(false)

async function syncFields(reinfer = false) {
  if (!form.value.datasetId) return
  syncing.value = true
  try {
    const res = await syncDatasetFields(form.value.datasetId, reinfer)
    if (res.code === 0 && res.data) {
      fields.value = res.data
      loadedDatasetId = form.value.datasetId
      // 旧版后端不认识 reinfer 参数：返回消息里没有"重置角色"就说明并没有真正重新识别
      if (reinfer && !/重置角色/.test(res.message || '')) {
        ElMessage.info('后端仍是旧版本，重启后端后才能按新规则重新识别')
      } else {
        ElMessage.success(res.message || '字段同步完成')
      }
      if (isEmptySpec.value) autoConfigure()
    } else {
      ElMessage.error(res.message || '字段同步失败')
    }
  } finally {
    syncing.value = false
  }
}

// 重新识别：全部字段的角色/默认聚合按当前规则重置（中文名、格式、说明保留），已配好的槽位不动
async function reinferFields() {
  try {
    await ElMessageBox.confirm('将按当前识别规则重置该数据集全部字段的角色和默认聚合（中文名、格式、说明保留）。继续？', '重新识别', { type: 'warning' })
  } catch {
    return
  }
  syncFields(true)
}

// ---------- 数据集就地预览 / 编辑 / 新建 ----------
// 不用离开设计器就能看数据、改 SQL；保存后字段表按新 SQL 同步（已有字段的人工设置保留），槽位配置不动

const dsDialog = ref({
  visible: false,
  mode: 'preview' as 'preview' | 'edit' | 'create',
  id: 0,
  name: '',
  datasourceId: 0,
  datasourceName: '',
  sqlText: '',
  paramSchema: '',
  remark: '',
  // 数据权限：哪个输出列是机构列 / 科室列
  permissionFields: { org: '', dept: '' } as PermissionFields,
  // SQL 参数（参数中心·值域级联用）：SQL 里写 @名字；声明了参数的数据集只能当下拉值域
  sqlParamRows: [] as { name: string; defaultValue: string; description: string }[],
  isPublicOptions: false,
  running: false,
  saving: false,
  error: '',
  preview: null as PreviewResult | null
})

/** SQL 参数行 → 落库的 JSON（空行滤掉；没有参数时给 null） */
function sqlParamsJson(): string | null {
  const rows = dsDialog.value.sqlParamRows
    .map(r => ({ name: r.name.trim(), type: 'string', defaultValue: r.defaultValue.trim(), description: r.description.trim() }))
    .filter(r => r.name)
  return rows.length ? JSON.stringify(rows) : null
}
const datasourceList = ref<Datasource[]>([])

const dsDialogTitle = computed(() =>
  dsDialog.value.mode === 'create' ? '新建数据集' : `数据集：${dsDialog.value.name || ''}`)

// 未选择数据源时下拉框显示占位符（而不是 0）
const dsDatasourceModel = computed({
  get: () => dsDialog.value.datasourceId || undefined,
  set: (v: number | undefined) => { dsDialog.value.datasourceId = v ?? 0 }
})

async function openDatasetDialog(mode: 'preview' | 'edit' | 'create') {
  if (mode === 'create') {
    if (datasourceList.value.length === 0) {
      const res = await getDatasourceList()
      if (res.code === 0) datasourceList.value = (res.data || []).filter((d: Datasource) => d.isEnabled)
    }
    dsDialog.value = {
      visible: true, mode, id: 0, name: '', datasourceId: 0, datasourceName: '', sqlText: '', paramSchema: '', remark: '',
      permissionFields: { org: '', dept: '' }, sqlParamRows: [], isPublicOptions: false,
      running: false, saving: false, error: '', preview: null
    }
    return
  }
  const id = form.value.datasetId
  if (!id) return
  await reloadDatasetDetail(id)
  const d = currentDataset.value
  if (!d || d.id !== id) {
    ElMessage.error('数据集加载失败')
    return
  }
  dsDialog.value = {
    visible: true, mode, id: d.id, name: d.name, datasourceId: d.datasourceId,
    datasourceName: datasetList.value.find(x => x.id === d.id)?.datasourceName || '',
    sqlText: d.sqlText, paramSchema: d.paramSchema || '', remark: d.remark || '',
    permissionFields: { org: d.permissionFields?.org || '', dept: d.permissionFields?.dept || '' },
    sqlParamRows: parseSqlParamRows(d.sqlParams),
    isPublicOptions: !!d.isPublicOptions,
    running: false, saving: false, error: '', preview: null
  }
  if (mode === 'preview') runDatasetPreview()
}

/** 库里的 SQL 参数 JSON → 可编辑的行（坏格式按空处理） */
function parseSqlParamRows(json?: string | null): { name: string; defaultValue: string; description: string }[] {
  try {
    const rows = JSON.parse(json || '[]')
    if (!Array.isArray(rows)) return []
    return rows.map((r: any) => ({ name: String(r.name || ''), defaultValue: String(r.defaultValue ?? ''), description: String(r.description ?? '') }))
  } catch { return [] }
}

// 用弹窗里的 SQL 试运行（不保存）
async function runDatasetPreview() {
  const d = dsDialog.value
  if (!d.datasourceId || !d.sqlText.trim()) {
    ElMessage.warning('请选择数据源并输入 SQL')
    return
  }
  d.running = true
  d.error = ''
  try {
    const res = await previewDataset({
      datasourceId: d.datasourceId, sqlText: d.sqlText, maxRows: 50,
      // 受数据范围限制的账号预览时按声明的机构/科室列过滤
      permissionFields: { org: d.permissionFields.org || undefined, dept: d.permissionFields.dept || undefined },
      // SQL 参数按默认值绑定，不然带 @占位 的 SQL 执行不了
      sqlParams: sqlParamsJson() || undefined
    })
    if (res.code === 0 && res.data) {
      d.preview = res.data
    } else {
      d.preview = null
      d.error = res.message || '执行失败'
    }
  } catch (e: any) {
    d.preview = null
    d.error = e?.response?.data?.message || e?.message || '执行失败'
  } finally {
    d.running = false
  }
}

// SQL 改动后槽位里引用的字段可能已不存在：配置保留并提示，由用户决定换字段还是撤销
function warnMissingFields() {
  const names = new Set(fields.value.map(f => (f.fieldName || '').toLowerCase()))
  const used = [
    ...spec.value.dimensions.map((x: any) => x?.field),
    spec.value.seriesDimension?.field,
    ...spec.value.measures.map((m: any) => m?.field)
  ].filter(f => f && f !== '*' && !names.has(String(f).toLowerCase()))
  if (used.length > 0) ElMessage.warning(`以下字段在新 SQL 中已不存在：${used.join('、')}`)
}

async function saveDatasetFromDialog() {
  const d = dsDialog.value
  if (!d.name.trim()) {
    ElMessage.warning('请填写数据集名称')
    return
  }
  if (!d.datasourceId || !d.sqlText.trim()) {
    ElMessage.warning('请选择数据源并输入 SQL')
    return
  }
  d.saving = true
  try {
    if (d.mode === 'create') {
      const res = await createDataset({
        name: d.name.trim(), datasourceId: d.datasourceId, sqlText: d.sqlText, remark: d.remark,
        sqlParams: sqlParamsJson(), isPublicOptions: d.isPublicOptions
      })
      if (res.code !== 0 || !res.data) {
        ElMessage.error(res.message || '创建失败')
        return
      }
      const newId = Number(res.data)
      await loadDatasets()
      d.visible = false
      // 同步出字段表后直接作为当前数据集并自动配图
      const sync = await syncDatasetFields(newId)
      fields.value = sync.code === 0 && sync.data ? sync.data : []
      loadedDatasetId = newId
      form.value.datasetId = newId
      reloadDatasetDetail(newId)
      ElMessage.success(sync.code === 0 ? '数据集已创建' : sync.message || '数据集已创建，但字段同步失败')
      clearSlots()
      autoConfigure()
      return
    }

    // 编辑：更新接口会删除请求里没带的字段，所以把当前字段表一并提交；保存后按新 SQL 同步
    const res = await updateDataset(d.id, {
      name: d.name.trim(),
      datasourceId: d.datasourceId,
      sqlText: d.sqlText,
      paramSchema: d.paramSchema || undefined,
      remark: d.remark,
      fields: fields.value,
      permissionFields: { org: d.permissionFields.org || null, dept: d.permissionFields.dept || null },
      sqlParams: sqlParamsJson(),
      isPublicOptions: d.isPublicOptions
    })
    if (res.code !== 0) {
      ElMessage.error(res.message || '保存失败')
      return
    }
    await Promise.all([loadDatasets(), reloadDatasetDetail(d.id)])
    await syncFields()
    d.visible = false
    warnMissingFields()
    schedulePreview() // 数据变了：定义没动也要重新取数
  } finally {
    d.saving = false
  }
}

/** 表格最多支持的行维度数（与后端 ChartQueryEngine.MaxTableDims 一致） */
const MAX_TABLE_DIMS = 3

/** 移除第 i 个行维度；其余图表只认第一个，从表格切过来时可能留着多个，这里按个删 */
function removeDimension(i: number) {
  spec.value.dimensions.splice(i, 1)
  dropSelectionAfter('dim', i)
  markDirty()
  schedulePreview()
}

/** 调整行维度的顺序：表格按这个顺序逐级分组 */
function moveDimension(i: number, step: number) {
  const dims = spec.value.dimensions
  const j = i + step
  if (j < 0 || j >= dims.length) return
  const [d] = dims.splice(i, 1)
  dims.splice(j, 0, d)
  swapSelection('dim', i, j)
  markDirty()
  schedulePreview()
}

function removeSeriesDimension() {
  spec.value.seriesDimension = null
  if (selectedField.value?.kind === 'series') selectedField.value = null
  markDirty()
  schedulePreview()
}

function removeMeasure(i: number) {
  spec.value.measures.splice(i, 1)
  dropSelectionAfter('measure', i)
  markDirty()
  schedulePreview()
}

/** 调整度量的顺序：图上的系列、表格里的列按这个顺序排 */
function moveMeasure(i: number, step: number) {
  const ms = spec.value.measures
  const j = i + step
  if (j < 0 || j >= ms.length) return
  const [m] = ms.splice(i, 1)
  ms.splice(j, 0, m)
  swapSelection('measure', i, j)
  markDirty()
  schedulePreview()
}

// ---------- 选中的字段 ----------
// 「字段配置」里的标签只显示名称和一行小字；点一下选中，显示名称、聚合方式、数值格式、日期粒度到右侧「字段设置」里改。
// 原来每个标签里都塞着下拉框和数字框，一行放不下几个度量，也容易点错。

type FieldSelKind = 'dim' | 'series' | 'measure'
type FieldSel = { kind: FieldSelKind; index: number }

const selectedField = ref<FieldSel | null>(null)

const isSelected = (kind: FieldSelKind, index = 0) =>
  selectedField.value?.kind === kind && selectedField.value.index === index

function selectField(kind: FieldSelKind, index = 0) {
  selectedField.value = { kind, index }
  // 配置区收起着的话先展开，不然点了标签看不到设置在哪
  if (layout.value.hideRight) layout.value.hideRight = false
  activeTab.value = 'field'
}

function clearFieldSelection() { selectedField.value = null }

/** 删掉一项后，选中项的下标跟着变：删的就是它 → 取消选中；它排在被删项后面 → 往前挪一位 */
function dropSelectionAfter(kind: FieldSelKind, removedIndex: number) {
  const sel = selectedField.value
  if (!sel || sel.kind !== kind) return
  if (sel.index === removedIndex) selectedField.value = null
  else if (sel.index > removedIndex) sel.index -= 1
}

/** 两项换了位置（上移 / 下移）：选中的那一项跟着挪 */
function swapSelection(kind: FieldSelKind, a: number, b: number) {
  const sel = selectedField.value
  if (!sel || sel.kind !== kind) return
  if (sel.index === a) sel.index = b
  else if (sel.index === b) sel.index = a
}

/** 选中的度量、行维度、列 / 系列维度；没选中，或者它已经被删了，就是 null */
const selMeasure = computed(() => {
  const sel = selectedField.value
  return sel?.kind === 'measure' ? spec.value.measures[sel.index] ?? null : null
})
const selSeries = computed(() => (selectedField.value?.kind === 'series' ? spec.value.seriesDimension : null))
const selDim = computed(() => {
  const sel = selectedField.value
  return sel?.kind === 'dim' ? spec.value.dimensions[sel.index] ?? null : null
})
/** 选中的维度（行维度，或列 / 系列维度）：能设置的项一样 */
const selDimension = computed(() => selDim.value || selSeries.value)

// 选中的那一项没了（清空、智能配图、换了一张图……）：取消选中；
// 取消后「字段设置」的入口跟着消失，正停在这个面板就回到「样式」
watch([selMeasure, selSeries, selDim], ([m, s, d]) => { if (!m && !s && !d) selectedField.value = null })
watch(selectedField, (sel) => { if (!sel && activeTab.value === 'field') activeTab.value = 'style' })

/** 选中项里维度的日期粒度。el-select 不接受 null，这里在 undefined 和 null 之间转一下 */
const selectedGranularity = computed({
  get: () => selDimension.value?.granularity || undefined,
  set: (v: string | undefined) => { if (selDimension.value) selDimension.value.granularity = v || null }
})

function removeSelected() {
  const sel = selectedField.value
  if (!sel) return
  if (sel.kind === 'measure') removeMeasure(sel.index)
  else if (sel.kind === 'series') removeSeriesDimension()
  else removeDimension(sel.index)
}

function moveSelected(step: number) {
  const sel = selectedField.value
  if (!sel) return
  if (sel.kind === 'measure') moveMeasure(sel.index, step)
  else if (sel.kind === 'dim') moveDimension(sel.index, step)
}

/** 选中的字段能不能上移 / 下移：度量可以（不止一个时）；行维度要表格里放了不止一个 */
const selCanMove = computed(() => {
  const sel = selectedField.value
  if (!sel) return false
  return sel.kind === 'measure' ? spec.value.measures.length > 1
    : sel.kind === 'dim' ? spec.value.dimensions.length > 1 : false
})

/** 选中的字段是否已经排在头（step < 0）或尾（step > 0） */
function selAtEdge(step: number): boolean {
  const sel = selectedField.value
  if (!sel) return true
  const len = sel.kind === 'measure' ? spec.value.measures.length : spec.value.dimensions.length
  return step < 0 ? sel.index === 0 : sel.index >= len - 1
}

const aggLabel = (agg?: string) => aggOptions.find(o => o.value === agg)?.label || (agg === 'formula' ? '公式' : agg || '')
const grainLabel = (g?: string | null) => grainOptions.find(o => o.value === g)?.label || g || ''

/** 度量在图上显示的名字：别名；没有别名时后端用字段的物理名（ChartQueryEngine.ResolveAlias） */
const measureName = (m: DesignMeasure) => m.alias || m.field
/** 维度的别名只用在设计器的标签上；没有别名用字段的中文名 */
const dimName = (d: ChartSpecDimension) => d.alias || fieldByName(d.field)?.fieldAlias || d.field

/** 度量标签下面的一行小字：聚合方式 · 小数位 · 百分比 · 单位 */
function measureSubText(m: DesignMeasure): string {
  const parts = [aggLabel(m.agg)]
  const fmt = m.format || DEFAULT_MEASURE_FORMAT()
  if (fmt.decimals !== null && fmt.decimals !== undefined) parts.push(`${fmt.decimals} 位小数`)
  if (fmt.type === 'percent') parts.push('百分比')
  if (fmt.unit) parts.push(fmt.unit)
  // 没有别名时图上显示的是物理名，小字里带上中文名，方便认
  const cn = m.alias ? '' : fieldByName(m.field)?.fieldAlias
  if (cn && cn !== m.field) parts.push(cn)
  return parts.filter(Boolean).join(' · ')
}

/** 维度标签下面的一行小字：日期字段显示粒度；改过名的显示物理字段名 */
function dimSubText(d: ChartSpecDimension): string {
  if (dimIsDateLike(d)) return d.granularity ? `按${grainLabel(d.granularity)}汇总` : '未按时间汇总'
  return dimName(d) !== d.field ? d.field : ''
}

/** 改度量的显示名称：表格的列设置、条件格式、排序、别的公式里的引用一起改（见 utils/chartSpecEdit.ts） */
function setMeasureAlias(m: DesignMeasure, alias: string) {
  renameMeasureAlias(spec.value, m, alias)
}

/** 选中度量的名称有没有问题：不合法的名称查询时不会被采用；重名的查询时会被自动改名，小数位、单位就对不上 */
const selAliasProblem = computed(() => {
  const m = selMeasure.value
  if (!m) return ''
  const key = measureKey(m)
  if (!key) return m.agg === 'formula' ? '计算度量必须有名称' : ''
  if (!isValidSpecAlias(key)) return '名称只能用中英文、数字、下划线。现在的名称查询时不会被采用，会用字段名代替'
  if (spec.value.measures.some(x => x !== m && measureKey(x) === key)) return '和另一个度量重名：查询时会自动改名（后面加 2、3），小数位、单位就对不上了'
  return ''
})

/** 「字段设置」顶上的类别和名称 */
const selKindLabel = computed(() => (selMeasure.value ? '度量'
  : selSeries.value ? (isTableType.value ? '列维度' : '系列维度') : '行维度'))
const selName = computed(() => (selMeasure.value ? measureName(selMeasure.value)
  : selDimension.value ? dimName(selDimension.value) : ''))
/** 鼠标悬停在名称上看的东西：计算度量看公式，其余看物理字段名 */
const selHeadTitle = computed(() => {
  const m = selMeasure.value
  if (m) return m.agg === 'formula' ? (m.formula || '') : m.field
  return selDimension.value?.field || ''
})

/** 选中的字段已经不在当前数据集里了（数据集的 SQL 改过）；字段表还没读出来时不判断 */
const selMissing = computed(() => {
  const m = selMeasure.value
  return isMissingField(m ? (m.agg === 'formula' ? '' : m.field) : selDimension.value?.field || '')
})

function isTypingTarget(t: EventTarget | null): boolean {
  const el = t as HTMLElement | null
  if (!el || !el.tagName) return false
  const tag = el.tagName.toLowerCase()
  return tag === 'input' || tag === 'textarea' || el.isContentEditable
}

/** 有对话框开着时不响应删除键：焦点可能在对话框的按钮上，删的是背后的字段 */
function hasOpenOverlay(): boolean {
  return dsDialog.value.visible || showSqlVisible.value || !!document.querySelector('.el-overlay:not([style*="display: none"])')
}

/** 选中字段后：Delete 删除它，Escape 取消选中。光标在输入框里时不响应（那是在编辑文字） */
function onFieldKeydown(e: KeyboardEvent) {
  if (e.key === 'Escape') {
    if (selectedField.value && !isTypingTarget(e.target) && !hasOpenOverlay()) selectedField.value = null
    return
  }
  if (e.key !== 'Delete') return
  if (!selectedField.value || isTypingTarget(e.target) || hasOpenOverlay()) return
  e.preventDefault()
  removeSelected()
}

onMounted(() => window.addEventListener('keydown', onFieldKeydown))
onBeforeUnmount(() => window.removeEventListener('keydown', onFieldKeydown))

/** 点了「字段配置」区的空白处：取消选中（点在标签、按钮、输入框上不算） */
function onSlotsMousedown(e: MouseEvent) {
  const t = e.target as HTMLElement | null
  if (t && t.closest('.slot-tag, button, a, input, .el-select, .el-switch')) return
  clearFieldSelection()
}

function addFilter() {
  spec.value.filters.push({ field: '', operator: '=', value: '', enabled: true })
  markDirty()
}

// ---------- 预览（防抖自动） ----------

// ---------- 阶段5 参数统一：URL 语义参数（单独打开图表页时用） ----------
// ?f.time=2026-02-01,2026-02-28 & ?f.org=<节点ID> & ?f.dept=<节点ID> & ?f.doctor=… & ?f.patient=…
// 只认语义角色键；字段不传，按数据集的参数字段映射自动匹配（数据集详情页可配置）
const urlParamKeys = ['time', 'org', 'dept', 'doctor', 'patient'] as const
const urlParamLabels: Record<string, string> = { time: '时间', org: '机构', dept: '科室', doctor: '医生', patient: '患者' }
const urlParams = ref<{ key: string; value: any }[]>([])

function parseUrlParams() {
  const found: { key: string; value: any }[] = []
  for (const key of urlParamKeys) {
    const raw = route.query[`f.${key}`]
    if (typeof raw === 'string' && raw) {
      found.push({ key, value: key === 'time' ? raw.split(',') : (raw.includes(',') ? raw.split(',').filter(Boolean) : raw) })
    }
  }
  urlParams.value = found
}
parseUrlParams()

function urlParamInputs() {
  return urlParams.value.map(p => ({
    key: `f_${p.key}`, role: p.key, value: p.value, label: urlParamLabels[p.key]
  }))
}

let previewTimer: any = null
let previewSeq = 0

function schedulePreview() {
  if (previewTimer) clearTimeout(previewTimer)
  previewTimer = setTimeout(() => doPreview(), 400)
}

// 只有影响取数的定义才需要重新查询。纯样式（数值标签/堆叠/图例/旋转/动效）只重绘：每次重新取数，
// 数值并列的类别返回顺序可能不同（Doris 不保证并列顺序），看起来就像"一改样式排序就变"
function querySignature(s: any): string {
  return JSON.stringify({
    d: s.dimensions,
    sd: s.seriesDimension,
    m: (s.measures || []).map((x: any) => [x.field, x.alias, x.agg, x.formula]),
    f: s.filters,
    s: s.sort,
    t: s.topN,
    c: s.compare,
    // 表格里影响查询和模型的设置（形态决定分组方式，小计、合计决定要不要回库重算）；
    // 斑马纹、列设置、条件格式只影响显示，不在这里：渲染器直接读定义，改了立刻重绘，不重新取数
    tb: s.table ? [s.table.mode, s.table.showTotal, s.table.showSubtotal, s.table.maxColumns, s.table.showRowTotal, s.table.showRowNumber] : null
  })
}
let queriedSignature = ''

async function doPreview() {
  if (!form.value.datasetId) return
  if (spec.value.measures.length === 0 && spec.value.dimensions.length === 0) {
    result.value = null
    return
  }
  const seq = ++previewSeq
  const signature = querySignature(spec.value)
  previewing.value = true
  try {
    const res = await previewChart({
      datasetId: form.value.datasetId,
      specJson: specToJson(),
      params: urlParamInputs(),
      // 表格类型才按多个行维度查询
      chartType: form.value.chartType
    })
    if (seq !== previewSeq) return // 过期响应丢弃
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        // URL 参数里有必填项（不会发生：URL 参数不带 required），防御性处理
        result.value = null
        skippedHints.value = res.data.pendingParams.map(x => `请选择：${x}`)
        return
      }
      result.value = res.data
      queriedSignature = signature
      skippedHints.value = res.data.skipped || []
    } else {
      result.value = null
      if (res.message) ElMessage.warning(res.message)
    }
  } catch (e) {
    console.error(e)
  } finally {
    if (seq === previewSeq) previewing.value = false
  }
}

watch(() => JSON.stringify(spec.value), () => {
  markDirty()
  if (!form.value.datasetId) return
  // 数据没变、只是样式变了：不重新取数（渲染器监听 spec，自己会重绘）
  if (result.value && querySignature(spec.value) === queriedSignature) return
  schedulePreview()
})

watch(() => form.value.datasetId, (nv) => {
  if (!nv) {
    fields.value = []
    loadedDatasetId = 0
    return
  }
  loadDatasetFields(nv)
})

// ---------- 保存 ----------

function buildSpecJson(): string {
  // 保存时把 name 写进 spec.title（不改内存里的定义）
  const draft: any = { ...JSON.parse(specToJson()), title: form.value.name }
  // 表格配置只属于表格类型的图表：从表格切成别的类型后保存，不带上去
  if (form.value.chartType !== 'table') delete draft.table
  return JSON.stringify(draft)
}

/** 按编号打开一张图期间，定义的变化不算"未保存" */
function markDirty() { if (!loadingChart) dirty.value = true }
function markClean() { dirty.value = false }

async function doSave(asNew = false) {
  if (!form.value.name || !form.value.datasetId) {
    ElMessage.warning('请填写图表名称并选择数据集')
    return
  }
  saving.value = true
  try {
    const category = (form.value.category || '').trim()
    const payload = {
      name: form.value.name,
      datasetId: form.value.datasetId,
      chartType: form.value.chartType,
      configJson: buildSpecJson(),
      remark: form.value.remark,
      category: category || null
    }
    if (chartId.value && !asNew) {
      const res = await updateChart(chartId.value, payload)
      if (res.code !== 0) { ElMessage.error(res.message || '保存失败'); return }
      // 更新接口不带分类：分类变了才单独调归类接口（老版本后端没有这个接口，不影响图表本身保存）
      if (category !== savedCategory) {
        try {
          const cat = await assignChartCategory([chartId.value], category || null)
          if (cat.code !== 0) ElMessage.info(`图表已保存，但分类没有更新：${cat.message || '后端还是旧版本，重启后端后可用'}`)
          else savedCategory = category
        } catch {
          ElMessage.info('图表已保存，但分类没有更新：后端还是旧版本，重启后端后可用')
        }
      }
      savedName.value = form.value.name
      ElMessage.success('保存成功')
    } else {
      const res = await createChart(payload)
      if (res.code !== 0) { ElMessage.error(res.message || '创建失败'); return }
      chartId.value = res.data as number
      savedName.value = form.value.name
      // 替换路由为编辑模式。这是自己发起的改地址：告诉编号监听不要重新加载（内存里就是刚存的那份）。
      // 同页切换的守卫要等这行同步代码跑完才执行，先把"已保存"记上，免得误弹确认
      markClean()
      selfNavigation = true
      router.replace({ name: 'ChartDesign', params: { id: String(chartId.value) } })
        .then((failure) => { if (failure) selfNavigation = false })
        .catch(() => { selfNavigation = false })
      ElMessage.success('创建成功')
    }
    markClean()
  } finally {
    saving.value = false
  }
}

/** 离开（或同一个页面里换编号）之前：有未保存的修改先确认 */
async function confirmLeave(): Promise<boolean> {
  if (!dirty.value) return true
  try {
    await ElMessageBox.confirm('当前图表尚未保存，确定离开吗？', '提示', { type: 'warning' })
    return true
  } catch {
    return false
  }
}

/** 第一次保存、另存为之后改地址是自己发起的：内存里就是刚存的那份，编号监听不用重新加载 */
let selfNavigation = false

onBeforeRouteLeave(() => confirmLeave())

// 同一个页面里换了编号（手改网址、浏览器前进后退）：有未保存的修改先确认，再按新编号重新打开。
// 从列表点"设计"进来每次都是新页面，不走这里。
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
  openChart(Number(id) || 0)
})

// 刷新、关闭标签页：有未保存的修改时让浏览器弹确认
function onBeforeUnload(e: BeforeUnloadEvent) {
  if (!dirty.value) return
  e.preventDefault()
  e.returnValue = ''
}

onMounted(() => window.addEventListener('beforeunload', onBeforeUnload))

onBeforeUnmount(() => {
  window.removeEventListener('beforeunload', onBeforeUnload)
  // 离开时别让排队的预览再发请求
  if (previewTimer) clearTimeout(previewTimer)
  previewSeq += 1
})

function goBack() {
  router.push({ name: 'Chart' })
}

// ---------- SQL 查看 ----------

const sqlText = ref('')
const sqlLoading = ref(false)

async function showSqlDialog() {
  if (!form.value.datasetId) return
  sqlLoading.value = true
  showSqlVisible.value = true
  try {
    const res = await previewChart({ datasetId: form.value.datasetId, specJson: specToJson(), chartType: form.value.chartType })
    // 预览接口不直接返回 SQL；通过 skipped/spec 展示定义。SQL 调试走"数据表"页签。
    sqlText.value = res.code === 0 ? JSON.stringify(JSON.parse(res.data?.specJson || '{}'), null, 2) : (res.message || '')
  } finally {
    sqlLoading.value = false
  }
}

// 右侧配置区：按钮式导航（原来用页签，300px 宽里 8 个页签挤成一行还溢出）。
// "数据表""定义"不在这里：数据表在预览区切换（更宽），定义用预览区右上角的"查看定义"。
// 表格类型多一个"表格"面板（形态、列设置、小计合计、条件格式），同环比对表格没有作用，不显示；
// 在「字段配置」里点选了一个标签时，最前面多一个"字段设置"
const configSections = computed(() => {
  const sections = [
    ...(selectedField.value ? [{ key: 'field', label: '字段设置' }] : []),
    { key: 'style', label: '样式' },
    ...(isTableType.value ? [{ key: 'table', label: '表格' }] : []),
    { key: 'sort', label: '排序 / TOP N' },
    { key: 'filters', label: '筛选' }
  ]
  if (!isTableType.value) sections.push({ key: 'compare', label: '同环比' })
  sections.push({ key: 'aicfg', label: 'AI 配图' }, { key: 'click', label: '点击行为' })
  return sections
})
const activeTab = ref('style')
// 从表格切成别的类型：正停在"表格"面板就回到"样式"
watch(isTableType, (v) => { if (!v && activeTab.value === 'table') activeTab.value = 'style' })

/** 当前图表类型用得上的样式项：用不上的不显示（饼图没有 X 轴旋转、堆叠，改了也没反应） */
const caps = computed(() => styleCaps(form.value.chartType))

/**
 * 行维度带日期粒度、没选排序依据、开了 TOP N：后端按数值挑出前 N 个时间点（不是时间上最早的 N 个），图上仍按时间先后排。
 * 右侧据此给出一句说明
 */
const topByValueOnDate = computed(() => {
  const s = spec.value
  if (!s.topN.enabled || s.sort.field) return false
  const first = s.dimensions[0]
  return !!first?.granularity && first.granularity !== 'none'
})

/** 某个度量在"列设置"里的一条（按别名对应）。条目在 ensureColumnSettings 里建好，这里只读 */
function columnSetting(m: any): any {
  const key = m.alias || m.field
  return spec.value.table?.columns?.find((c: any) => c.key === key)
    || { key, group: '', hidden: false, width: undefined, align: '' }
}

function addRule() {
  if (!spec.value.table) return
  const first = spec.value.measures[0]
  spec.value.table.rules.push({
    key: first ? (first.alias || first.field) : '', type: 'dataBar', color: null, operator: '>', value: null, value2: null, bgColor: null
  })
}

/** 导出设计器里当前的表格（还没保存的也按现在的定义导出），带上地址栏里的参数 */
function exportDraft(format: TableExportFormat) {
  if (!form.value.datasetId) return
  downloadChartDraft(format, {
    datasetId: form.value.datasetId,
    specJson: specToJson(),
    // 没填名称就不传标题：Excel 里不写标题行，文件名用后端的默认名
    title: form.value.name.trim() || undefined,
    params: urlParamInputs()
  })
}

/** 预览区显示图表还是查询结果的数据表 */
const previewMode = ref<'chart' | 'data'>('chart')
/** 深色预览：方便调试大屏深色模式下的图表与表格效果（不修改图表定义） */
const darkPreview = ref(false)

// ---------- 三栏布局：宽度可拖、左右栏可收起（记在浏览器本地，下次进来保持）----------
const { layout, resizing, startResize, resetLayout } = useSplitLayout({
  storageKey: 'bi.chart.designer.layout',
  defaults: { left: 300, right: 360 },
  limits: { left: { min: 220, max: 640 }, right: { min: 300, max: 760 } }
})

const enableCompare = computed({
  get: () => !!spec.value.compare,
  set: (v: boolean) => {
    if (v) {
      spec.value.compare = { yoyEnabled: true, momEnabled: true, dateField: '', granularity: 'month' }
    } else {
      spec.value.compare = null
    }
    markDirty()
    schedulePreview()
  }
})
</script>

<template>
  <div class="designer" :class="{ 'is-dragging': !!draggingField }">
    <div class="designer-header">
      <el-button text @click="goBack">← 返回</el-button>
      <span class="title">{{ chartId ? '编辑图表' : '新建图表' }}{{ dirty ? ' *' : '' }}</span>
      <el-tag v-for="p in urlParams" :key="p.key" size="small" type="info" effect="plain" class="url-param-tag">
        URL参数 {{ urlParamLabels[p.key] }}：{{ Array.isArray(p.value) ? p.value.join(' ~ ') : p.value }}
      </el-tag>
      <div class="actions">
        <el-button :disabled="!chartId" @click="doSave(true)">另存为</el-button>
        <el-button type="primary" :loading="saving" @click="doSave()">保存</el-button>
      </div>
    </div>

    <div class="designer-body" :class="{ 'is-resizing': !!resizing }">
      <!-- 左栏收起后留一条窄边，点一下展开 -->
      <div v-if="layout.hideLeft" class="side-bar" title="展开字段区" @click="layout.hideLeft = false">
        <el-icon><DArrowRight /></el-icon>
      </div>

      <!-- 左：数据集与全部字段（拖拽 / 双击 / 点按钮加入槽位） -->
      <template v-if="!layout.hideLeft">
      <div class="left" :style="{ width: layout.left + 'px' }">
        <el-card shadow="never" class="fields-card">
          <template #header>
            <div class="card-head">
              <span class="pt">数据集与字段</span>
              <div class="head-ops">
                <el-button v-if="form.datasetId && fields.length" link type="primary" size="small" :loading="syncing" @click="reinferFields">重新识别</el-button>
                <el-icon class="panel-toggle" title="收起字段区" @click="layout.hideLeft = true"><DArrowLeft /></el-icon>
              </div>
            </div>
          </template>
          <el-select v-model="datasetIdModel" placeholder="选择数据集" filterable style="width:100%" @change="onDatasetChange">
            <el-option v-for="d in datasetList" :key="d.id" :label="d.name" :value="d.id" :disabled="d.hasSqlParams">
              <div class="ds-option-wrap">
                <span>{{ d.name }}</span>
                <span v-if="d.hasSqlParams" class="ds-option-tag">仅值域</span>
              </div>
            </el-option>
          </el-select>
          <div v-if="userStore.can('dataset.design')" class="ds-actions">
            <el-button link type="primary" size="small" :disabled="!form.datasetId" @click="openDatasetDialog('preview')">预览数据</el-button>
            <el-button link type="primary" size="small" :disabled="!form.datasetId" @click="openDatasetDialog('edit')">编辑数据集</el-button>
            <el-button link type="primary" size="small" @click="openDatasetDialog('create')">新建</el-button>
          </div>
          <div class="hint line">拖到槽位或双击加入，点角色标签切换</div>

          <div class="field-tools">
            <el-input v-model="fieldKeyword" size="small" clearable placeholder="搜索字段名 / 中文名" :prefix-icon="Search" />
            <el-radio-group v-model="roleFilter" size="small" class="role-filter">
              <el-radio-button value="all">全部</el-radio-button>
              <el-radio-button value="date">日期</el-radio-button>
              <el-radio-button value="dim">维度</el-radio-button>
              <el-radio-button value="measure">度量</el-radio-button>
            </el-radio-group>
          </div>

          <div v-if="!form.datasetId" class="hint block">请先选择数据集</div>
          <div v-else-if="fields.length === 0" class="hint block">
            该数据集还没有字段
            <el-button link type="primary" size="small" :loading="syncing" @click="syncFields()">同步字段</el-button>
          </div>
          <div v-else-if="shownFields.length === 0" class="hint block">没有匹配的字段</div>

          <div v-else class="field-list">
            <template v-for="g in fieldGroups" :key="g.role">
              <div v-if="g.items.length > 0 && roleFilter === 'all'" class="field-group-title" :class="g.role">
                {{ g.label }}<span class="cnt">{{ g.items.length }}</span>
              </div>
              <div v-for="f in g.items" :key="f.id ?? f.fieldName" class="field-row" draggable="true"
                   :title="`${fieldLabel(f)} · ${f.dataType}`"
                   @dragstart="onDragStart(f, $event)" @dragend="onDragEnd" @dblclick="quickAdd(f)">
                <div class="row1">
                  <el-icon class="drag-handle"><Rank /></el-icon>
                  <span class="fname">{{ f.fieldAlias && f.fieldAlias !== f.fieldName ? f.fieldAlias : f.fieldName }}</span>
                  <el-dropdown trigger="click" placement="bottom-end" @command="(cmd: string) => changeRole(f, cmd)">
                    <span class="role-tag" :class="roleOf(f)" title="点击切换字段角色">{{ roleLabel[roleOf(f)] }} ▾</span>
                    <template #dropdown>
                      <el-dropdown-menu>
                        <el-dropdown-item v-for="r in roleKinds" :key="r" :command="r" :disabled="roleOf(f) === r">{{ roleLabel[r] }}</el-dropdown-item>
                      </el-dropdown-menu>
                    </template>
                  </el-dropdown>
                </div>
                <div class="row2">
                  <span class="fmeta">{{ f.fieldAlias && f.fieldAlias !== f.fieldName ? f.fieldName + ' · ' : '' }}{{ f.dataType }}</span>
                  <span class="ops">
                    <span class="op" :class="{ active: usageOf(f).includes('dim') }" title="加入行维度" @click="addToSlot(f, 'dim')">行</span>
                    <span class="op" :class="{ active: usageOf(f).includes('series') }" title="加入系列维度" @click="addToSlot(f, 'series')">系列</span>
                    <span class="op" :class="{ active: usageOf(f).includes('measure') }" title="加入度量" @click="addToSlot(f, 'measure')">＋</span>
                  </span>
                </div>
              </div>
            </template>
          </div>
        </el-card>
      </div>
      <div class="splitter" title="拖动调整宽度，双击恢复默认" @mousedown="startResize('left', $event)" @dblclick="resetLayout"></div>
      </template>

      <!-- 中：槽位 + 预览 -->
      <div class="center">
        <el-card shadow="never" class="preview-card">
          <template #header>
            <div class="preview-head">
              <el-radio-group v-model="previewMode" size="small">
                <el-radio-button value="chart">图表</el-radio-button>
                <el-radio-button value="data">数据表</el-radio-button>
              </el-radio-group>
              <div class="preview-tools">
                <el-switch
                  v-if="previewMode === 'chart'"
                  v-model="darkPreview"
                  size="small"
                  active-text="深色预览"
                  style="margin-right: 10px"
                />
                <!-- 表格导出：按当前定义导出 Excel / CSV（还没保存的也按现在的样子导出） -->
                <el-dropdown v-if="form.chartType === 'table' && result?.table" trigger="click" style="margin-right: 10px" @command="exportDraft">
                  <el-button size="small">导出</el-button>
                  <template #dropdown>
                    <el-dropdown-menu>
                      <el-dropdown-item command="xlsx">导出 Excel</el-dropdown-item>
                      <el-dropdown-item command="csv">导出 CSV</el-dropdown-item>
                    </el-dropdown-menu>
                  </template>
                </el-dropdown>
                <el-button size="small" :loading="previewing" @click="doPreview()">刷新</el-button>
                <el-button size="small" @click="showSqlDialog">查看定义</el-button>
              </div>
            </div>
          </template>

          <!-- 槽位（拖拽放置区）。标签只显示名称和一行小字，点一下选中，到右侧「字段设置」里改 -->
          <div class="slots" @mousedown="onSlotsMousedown">
            <div class="slots-head">
              <span>字段配置</span>
              <div>
                <el-button link type="primary" size="small" :icon="MagicStick" :disabled="fields.length === 0" @click="applyAuto">智能配图</el-button>
                <el-button link size="small" :disabled="isEmptySpec" @click="clearSlots">清空</el-button>
              </div>
            </div>
            <!-- 行维度：表格最多 3 个（按顺序逐级分组，箭头调顺序）；其余图表只用第一个 -->
            <div class="slot-row" :class="{ 'drop-over': hoverSlot === 'dim' }"
                 @dragover.prevent="hoverSlot = 'dim'" @dragleave="onDragLeave('dim', $event)" @drop.prevent="onDrop('dim')">
              <span class="slot-label">行维度</span>
              <div class="slot-content">
                <span v-if="spec.dimensions.length === 0" class="hint">{{ isTableType ? `把左侧字段拖到这里，最多 ${MAX_TABLE_DIMS} 个，按顺序逐级分组` : '把左侧字段拖到这里，或点击字段行的“行”' }}</span>
                <div v-for="(d, i) in spec.dimensions" :key="`${i}:${d.field}`" class="slot-tag dim"
                     :class="{ missing: isMissingField(d.field), selected: isSelected('dim', Number(i)) }"
                     :title="isMissingField(d.field) ? '该字段已不在当前数据集中，请重新选择' : '点击后在右侧设置名称、日期粒度'"
                     @click="selectField('dim', Number(i))">
                  <span class="tag-main">
                    <template v-if="spec.dimensions.length > 1">
                      <el-icon class="mv" :class="{ off: i === 0 }" title="上移（先按它分组）" @click.stop="moveDimension(Number(i), -1)"><ArrowLeft /></el-icon>
                      <el-icon class="mv" :class="{ off: i === spec.dimensions.length - 1 }" title="下移" @click.stop="moveDimension(Number(i), 1)"><ArrowRight /></el-icon>
                    </template>
                    <span class="tag-name">{{ dimName(d) }}</span>
                    <el-icon class="rm" title="移除" @click.stop="removeDimension(Number(i))"><Close /></el-icon>
                  </span>
                  <span v-if="dimSubText(d)" class="tag-sub">{{ dimSubText(d) }}</span>
                </div>
              </div>
            </div>
            <div class="slot-row" :class="{ 'drop-over': hoverSlot === 'series' }"
                 @dragover.prevent="hoverSlot = 'series'" @dragleave="onDragLeave('series', $event)" @drop.prevent="onDrop('series')">
              <span class="slot-label">{{ isTableType ? '列维度' : '系列维度' }}</span>
              <div class="slot-content">
                <span v-if="!spec.seriesDimension" class="hint">{{ isTableType ? '可选；表格形态选「交叉」时，它的取值横向展开成列' : '可选；每个取值一条系列' }}</span>
                <div v-if="spec.seriesDimension" class="slot-tag dim"
                     :class="{ missing: isMissingField(spec.seriesDimension.field), selected: isSelected('series') }"
                     :title="isMissingField(spec.seriesDimension.field) ? '该字段已不在当前数据集中，请重新选择' : '点击后在右侧设置名称、日期粒度'"
                     @click="selectField('series')">
                  <span class="tag-main">
                    <span class="tag-name">{{ dimName(spec.seriesDimension) }}</span>
                    <el-icon class="rm" title="移除" @click.stop="removeSeriesDimension"><Close /></el-icon>
                  </span>
                  <span v-if="dimSubText(spec.seriesDimension)" class="tag-sub">{{ dimSubText(spec.seriesDimension) }}</span>
                </div>
              </div>
            </div>
            <div class="slot-row" :class="{ 'drop-over': hoverSlot === 'measure' }"
                 @dragover.prevent="hoverSlot = 'measure'" @dragleave="onDragLeave('measure', $event)" @drop.prevent="onDrop('measure')">
              <span class="slot-label">度量</span>
              <div class="slot-content">
                <span v-if="spec.measures.length === 0" class="hint">把左侧字段拖到这里，或点击字段行的“＋”；可放多个</span>
                <div v-for="(m, i) in spec.measures" :key="i" class="slot-tag measure"
                     :class="{ missing: m.agg !== 'formula' && isMissingField(m.field), selected: isSelected('measure', Number(i)) }"
                     :title="m.agg === 'formula' ? `公式：${m.formula || ''}` : (isMissingField(m.field) ? '该字段已不在当前数据集中，请重新选择' : '点击后在右侧设置名称、聚合方式、小数位')"
                     @click="selectField('measure', Number(i))">
                  <span class="tag-main">
                    <span class="tag-name">{{ measureName(m) }}</span>
                    <el-icon class="rm" title="移除" @click.stop="removeMeasure(Number(i))"><Close /></el-icon>
                  </span>
                  <span v-if="measureSubText(m)" class="tag-sub">{{ measureSubText(m) }}</span>
                </div>
                <el-button link type="primary" size="small" @click="addFormulaMeasure">添加计算度量</el-button>
              </div>
            </div>
            <div class="hint slots-hint">
              点标签选中字段，在右侧「字段设置」里改；按 Delete 删除选中的字段。
              计算度量：对其他度量的聚合值做四则运算（如 人均费用 = [[总费用]] / NULLIF([[就诊人次]], 0)）。
            </div>
          </div>

          <el-alert v-if="skippedHints.length > 0" type="warning" :closable="false" style="margin-bottom:8px">
            <div v-for="(s, i) in skippedHints" :key="i">{{ s }}</div>
          </el-alert>

          <!-- 数据表：查询返回的原始行（类别顺序与图上一致）；核对数值时用，比挤在右侧配置区里宽得多 -->
          <div v-if="previewMode === 'data'" class="data-area" @mousedown.capture="clearFieldSelection">
            <el-table v-if="result && result.rawData.length > 0" :data="result.rawData" size="small" height="100%" border>
              <el-table-column v-for="k in Object.keys(result.rawData[0] || {})" :key="k" :prop="k" :label="k" min-width="110" show-overflow-tooltip />
            </el-table>
            <div v-else class="empty">暂无数据</div>
          </div>

          <!-- 点预览区取消选中的字段（capture：ECharts 不会把点击冒泡出来，捕获阶段一定收得到） -->
          <div v-else class="chart-area" :class="{ 'drop-over': hoverSlot === 'chart', 'is-dark': darkPreview }"
               @mousedown.capture="clearFieldSelection"
               @dragover.prevent="hoverSlot = 'chart'" @dragleave="onDragLeave('chart', $event)" @drop.prevent="onDrop('auto')">
            <div v-if="!result" class="empty">配置维度与度量后自动预览</div>
            <ChartRenderer
              v-else
              :type="form.chartType"
              :result="result"
              :spec="spec"
              :dark="darkPreview"
              height="100%"
            />
          </div>
        </el-card>
      </div>

      <!-- 右：类型/样式/高级 -->
      <template v-if="!layout.hideRight">
      <div class="splitter" title="拖动调整宽度，双击恢复默认" @mousedown="startResize('right', $event)" @dblclick="resetLayout"></div>
      <div class="right" :style="{ width: layout.right + 'px' }">
        <el-card shadow="never">
          <template #header>
            <div class="card-head">
              <span class="pt">图表配置</span>
              <el-icon class="panel-toggle" title="收起配置区" @click="layout.hideRight = true"><DArrowRight /></el-icon>
            </div>
          </template>
          <el-form label-position="top" size="default">
            <el-form-item label="* 图表名称">
              <el-input v-model="form.name" @input="markDirty" />
            </el-form-item>
            <el-form-item label="分类">
              <el-select v-model="form.category" filterable allow-create default-first-option clearable
                         placeholder="未分类（可选已有分类或输入新名称）" style="width:100%" @change="markDirty">
                <el-option v-for="c in categoryOptions" :key="c" :label="c" :value="c" />
              </el-select>
            </el-form-item>
            <el-form-item label="图表类型">
              <el-select v-model="form.chartType" style="width:100%">
                <el-option v-for="t in chartTypes" :key="t.value" :value="t.value" :label="t.label">
                  <span>{{ t.label }}</span>
                  <span style="float:right;color:#999;font-size:12px">{{ t.slots }}</span>
                </el-option>
              </el-select>
            </el-form-item>

            <div class="config-nav">
              <button v-for="s in configSections" :key="s.key" type="button" class="config-nav-btn"
                      :class="{ active: activeTab === s.key }" @click="activeTab = s.key">{{ s.label }}</button>
            </div>

            <!-- 字段设置：显示的是「字段配置」里点选的那个标签。度量改名称、聚合、公式、数值格式；维度改名称、日期粒度 -->
            <div v-show="activeTab === 'field'" class="config-pane">
              <template v-if="selMeasure || selDimension">
                <div class="field-head">
                  <span class="field-kind" :class="selMeasure ? 'measure' : 'dim'">{{ selKindLabel }}</span>
                  <span class="field-name" :title="selHeadTitle">{{ selName }}</span>
                </div>
                <el-alert v-if="selMissing" type="warning" :closable="false" show-icon style="margin-bottom:12px"
                          title="这个字段已不在当前数据集中（数据集的 SQL 改过），请移除后重新选择" />

                <template v-if="selMeasure">
                  <el-form-item label="显示名称">
                    <el-input :model-value="selMeasure.alias || ''" :placeholder="selMeasure.field || '计算度量必须填名称'"
                              @update:model-value="setMeasureAlias(selMeasure, $event)" />
                    <div class="hint">图例、提示框、表格表头上显示的名字。留空用字段的物理名{{ selMeasure.field ? `（${selMeasure.field}）` : '' }}。</div>
                    <div v-if="selAliasProblem" class="hint warn">{{ selAliasProblem }}</div>
                  </el-form-item>

                  <el-form-item v-if="selMeasure.agg === 'formula'" label="公式">
                    <el-input v-model="selMeasure.formula" type="textarea" :rows="3" spellcheck="false"
                              placeholder="[[总费用]] / NULLIF([[就诊人次]], 0)" />
                    <div class="hint">用 [[其他度量的名称]] 引用它的聚合值，支持四则运算和 NULLIF（除零保护）；按当前的粒度重新计算。</div>
                  </el-form-item>

                  <template v-else>
                    <el-form-item label="聚合方式">
                      <el-select v-model="selMeasure.agg" style="width:100%">
                        <el-option v-for="o in aggOptionsFor(selMeasure)" :key="o.value" :label="o.label" :value="o.value" />
                      </el-select>
                    </el-form-item>
                    <el-form-item label="小数位">
                      <el-input-number v-model="selMeasure.format.decimals" :min="0" :max="4" placeholder="自动（最多 2 位）" style="width:100%" />
                    </el-form-item>
                    <el-form-item label="单位">
                      <el-input v-model="selMeasure.format.unit" placeholder="可空，如 万元、人次" />
                    </el-form-item>
                    <el-form-item label="显示成百分比">
                      <el-switch :model-value="selMeasure.format.type === 'percent'"
                                 @update:model-value="selMeasure.format.type = $event ? 'percent' : 'number'" />
                      <div class="hint">在数值后面加 %。数值本身要是百分数（比如用计算度量算出的占比 12.5），这里只管显示。</div>
                    </el-form-item>
                  </template>
                </template>

                <template v-else-if="selDimension">
                  <el-form-item label="名称">
                    <el-input :model-value="selDimension.alias || ''" :placeholder="selDimension.field"
                              @update:model-value="selDimension.alias = $event" />
                    <div class="hint">只是「字段配置」里标签上的名字，方便辨认（图上显示的是字段的取值）；留空用字段的中文名。</div>
                  </el-form-item>
                  <el-form-item label="日期粒度">
                    <el-select v-if="dimIsDateLike(selDimension)" v-model="selectedGranularity" clearable
                               placeholder="按原始取值分组" style="width:100%">
                      <el-option v-for="g in grainOptions" :key="g.value" :label="g.label" :value="g.value" />
                    </el-select>
                    <div v-else class="hint">不是日期字段：按取值分组，不能按时间汇总。</div>
                    <div v-if="dimIsDateLike(selDimension)" class="hint">按年 / 季度 / 月 / 周 / 日汇总；清空就按这个字段的原始取值分组。</div>
                  </el-form-item>
                </template>

                <div class="field-ops">
                  <el-button size="small" :disabled="!selCanMove || selAtEdge(-1)" @click="moveSelected(-1)">上移</el-button>
                  <el-button size="small" :disabled="!selCanMove || selAtEdge(1)" @click="moveSelected(1)">下移</el-button>
                  <el-button size="small" type="danger" plain @click="removeSelected">移除</el-button>
                </div>
                <div class="hint">按 Delete 删除这个字段；点预览区的空白处取消选中。</div>
              </template>
              <div v-else class="hint">点「字段配置」里的标签，设置那个字段的名称、聚合方式、数值格式。</div>
            </div>

            <!-- 样式：只列当前图表类型用得上的项（见 utils/chartTypes.ts 的 styleCaps） -->
            <div v-show="activeTab === 'style'" class="config-pane">
              <div v-if="isTableType" class="hint" style="line-height:1.7">表格的显示设置在「表格」面板里：形态、序号、小计合计、列设置、条件格式。</div>
              <template v-else>
              <el-form-item v-if="caps.legend" label="图例"><el-switch v-model="spec.style.showLegend" /></el-form-item>
              <el-form-item v-if="caps.label" label="数值标签"><el-switch v-model="spec.style.showLabel" /></el-form-item>
              <el-form-item v-if="caps.stack" label="堆叠">
                <el-switch v-model="stackOn" />
                <div class="hint">各系列的值叠在同一根柱（或同一条线上）上，总高 = 该类别的合计；关闭则各系列并排</div>
              </el-form-item>
              <el-form-item v-if="caps.gaugeMax" label="仪表盘最大值">
                <el-input-number v-model="spec.style.gaugeMax" :min="0" :step="10" placeholder="默认 100" style="width:100%" />
              </el-form-item>
              <el-form-item v-if="caps.xAxisRotate" label="X轴标签旋转（度）">
                <el-input-number v-model="spec.style.xAxisRotate" :min="0" :max="90" :step="15" />
                <div class="hint">0 = 自动：标签放不下时才转</div>
              </el-form-item>
              <el-form-item v-if="caps.yAxisName" label="Y轴名称">
                <el-input v-model="spec.style.yAxisName" placeholder="可空" />
              </el-form-item>
              <template v-if="caps.animation">
                <el-form-item label="动效">
                  <el-switch v-model="spec.style.animation" />
                  <span class="hint" style="margin-left:8px">数据变化时的入场动画；面板、报表、大屏里同样生效</span>
                </el-form-item>
                <el-form-item v-if="spec.style.animation !== false" label="动效时长（毫秒）">
                  <el-input-number v-model="spec.style.animationDuration" :min="0" :max="5000" :step="100" />
                </el-form-item>
              </template>
              <div v-if="form.chartType === 'kpi'" class="hint" style="line-height:1.7">
                KPI 卡的数值格式在「字段设置」里（点度量的标签）；同环比在「同环比」面板里。
              </div>
              </template>
            </div>

            <!-- 表格：形态、序号、小计合计、列设置、条件格式。改了就重新查询的只有形态和小计合计，其余只重绘。
                 v-show 只是隐藏、里面的表达式照常求值：没有表格配置节点（非表格图表）时必须整块不渲染，否则读到 undefined.mode -->
            <div v-if="spec.table" v-show="activeTab === 'table'" class="config-pane">
              <el-form-item label="表格形态">
                <el-radio-group v-model="spec.table.mode" size="small">
                  <el-radio-button value="matrix">矩阵</el-radio-button>
                  <el-radio-button value="split">分体</el-radio-button>
                  <el-radio-button value="group">分组</el-radio-button>
                  <el-radio-button value="pivot">交叉</el-radio-button>
                </el-radio-group>
                <div class="hint" style="line-height:1.7">{{ TABLE_MODE_HINTS[spec.table.mode || 'matrix'] }}</div>
                <div v-if="spec.table.mode === 'group' && spec.dimensions.length < 2" class="hint warn">分组表格需要至少 2 个行维度，当前按基本表显示</div>
                <div v-if="spec.table.mode === 'pivot' && (!spec.seriesDimension || spec.dimensions.length === 0)" class="hint warn">交叉表格需要行维度和列维度，当前按基本表显示</div>
              </el-form-item>
              <div class="form-inline">
                <el-form-item label="序号列"><el-switch v-model="spec.table.showRowNumber" /></el-form-item>
                <el-form-item label="斑马纹"><el-switch v-model="spec.table.zebra" /></el-form-item>
                <el-form-item label="合计行"><el-switch v-model="spec.table.showTotal" /></el-form-item>
              </div>
              <el-form-item v-if="spec.table.mode === 'group'" label="分组小计">
                <el-switch v-model="spec.table.showSubtotal" />
                <div class="hint">每个上级分组后面加一行小计；只有一个下级的分组不另起小计。平均、去重计数这类度量的小计按分组重新计算，不是把下级相加</div>
              </el-form-item>
              <template v-if="spec.table.mode === 'pivot'">
                <el-form-item label="行合计列">
                  <el-switch v-model="spec.table.showRowTotal" />
                  <div class="hint">每个度量后面加一列行合计</div>
                </el-form-item>
                <el-form-item label="列数上限">
                  <el-input-number v-model="spec.table.maxColumns" :min="5" :max="60" />
                  <div class="hint">列维度的取值超过上限时，其余的并入“其他”</div>
                </el-form-item>
              </template>

              <el-divider border-style="dashed" style="margin:8px 0 12px">列设置</el-divider>
              <div v-if="isTableType && spec.table.mode === 'pivot'" class="hint" style="margin-bottom:8px">交叉表格里，一条设置作用于该度量的各个列（含行合计列）。</div>
              <div v-for="m in spec.measures" :key="m.alias || m.field" class="col-setting">
                <div class="col-name" :title="m.agg === 'formula' ? (m.formula || '') : m.field">{{ m.alias || m.field }}</div>
                <el-input v-model="columnSetting(m).group" size="small" clearable placeholder="上级表头（分组名）" />
                <div class="col-ops">
                  <el-checkbox v-model="columnSetting(m).hidden">隐藏</el-checkbox>
                  <el-input-number v-model="columnSetting(m).width" size="small" :min="40" :max="600" :step="10" placeholder="宽度(px)"
                                   controls-position="right" style="width:96px" />
                  <el-select v-model="columnSetting(m).align" size="small" clearable placeholder="对齐" style="width:84px">
                    <el-option label="左对齐" value="left" />
                    <el-option label="居中" value="center" />
                    <el-option label="右对齐" value="right" />
                  </el-select>
                </div>
              </div>
              <div class="hint">上级表头：相邻的、分组名相同的列合并成一个上级表头（两层表头）。</div>

              <el-divider border-style="dashed" style="margin:8px 0 12px">条件格式</el-divider>
              <div v-for="(r, i) in spec.table.rules" :key="i" class="rule-item">
                <div class="rule-row">
                  <el-select v-model="r.key" size="small" placeholder="度量" style="flex:1">
                    <el-option v-for="m in spec.measures" :key="m.alias || m.field" :label="m.alias || m.field" :value="m.alias || m.field" />
                  </el-select>
                  <el-select v-model="r.type" size="small" style="width:96px">
                    <el-option label="数据条" value="dataBar" />
                    <el-option label="色阶" value="colorScale" />
                    <el-option label="高亮" value="highlight" />
                  </el-select>
                  <el-icon class="rm" title="删除规则" @click="spec.table.rules.splice(i, 1)"><Delete /></el-icon>
                </div>
                <div v-if="r.type !== 'highlight'" class="rule-row">
                  <span class="rl">主色</span>
                  <el-color-picker v-model="r.color" size="small" />
                  <template v-if="r.type === 'colorScale'">
                    <span class="rl">浅端</span>
                    <el-color-picker v-model="r.bgColor" size="small" />
                  </template>
                  <span class="hint">{{ r.type === 'dataBar' ? '按这一列的最大值画长短' : '从浅端到主色渐变' }}，只看数据行</span>
                </div>
                <template v-else>
                  <div class="rule-row">
                    <span class="rl">当数值</span>
                    <el-select v-model="r.operator" size="small" style="width:78px">
                      <el-option v-for="op in RULE_OPERATORS" :key="op.value" :label="op.label" :value="op.value" />
                    </el-select>
                    <el-input-number v-model="r.value" size="small" :controls="false" placeholder="阈值" style="width:88px" />
                    <template v-if="r.operator === 'between'">
                      <span class="rl">至</span>
                      <el-input-number v-model="r.value2" size="small" :controls="false" placeholder="上限" style="width:88px" />
                    </template>
                  </div>
                  <div class="rule-row">
                    <span class="rl">文字</span>
                    <el-color-picker v-model="r.color" size="small" />
                    <span class="rl">背景</span>
                    <el-color-picker v-model="r.bgColor" size="small" />
                    <span class="hint">都不选时文字用红色</span>
                  </div>
                </template>
              </div>
              <el-button type="primary" link size="small" :icon="Plus" @click="addRule">添加规则</el-button>
            </div>

            <div v-show="activeTab === 'sort'" class="config-pane">
              <el-form-item label="排序依据">
                <el-select v-model="spec.sort.field" style="width:100%" clearable placeholder="不选 = 按度量">
                  <el-option label="行维度（按名称）" value="dimension" />
                  <el-option v-for="m in spec.measures" :key="m.alias || m.field" :label="'度量：' + (m.alias || m.field)" :value="m.alias || m.field" />
                </el-select>
                <div class="hint" style="line-height:1.7">
                  <template v-if="!spec.sort.field">
                    日期粒度的维度按时间先后排；其余按第一个度量{{ spec.seriesDimension ? '（各系列相加的合计）' : '' }}排。
                  </template>
                  数值相同的类别按名称排，方向与下面一致，所以每次查询的顺序都相同。
                </div>
              </el-form-item>
              <el-form-item label="方向">
                <el-radio-group v-model="spec.sort.dir">
                  <el-radio-button value="desc">降序</el-radio-button>
                  <el-radio-button value="asc">升序</el-radio-button>
                </el-radio-group>
              </el-form-item>
              <el-form-item label="TOP N">
                <el-switch v-model="spec.topN.enabled" />
              </el-form-item>
              <el-form-item v-if="spec.topN.enabled" label="保留前">
                <el-input-number v-model="spec.topN.count" :min="1" :max="100" />
                <el-checkbox v-model="spec.topN.showOther" style="margin-left:12px">其余合并为"其他"</el-checkbox>
                <div v-if="spec.seriesDimension" class="hint" style="width:100%;line-height:1.7">
                  带系列维度时按类别的合计（各系列相加）排名，每个类别的全部系列都保留{{ spec.dimensions.length > 1 ? '；表格有多个行维度时，类别指行维度的组合' : '' }}。
                </div>
                <div v-if="topByValueOnDate" class="hint" style="width:100%;line-height:1.7">
                  行维度是日期又没选排序依据：按数值挑出前 N 个时间点，图上仍按时间先后排。
                </div>
              </el-form-item>
            </div>

            <div v-show="activeTab === 'filters'" class="config-pane">
                <div v-for="(f, i) in spec.filters" :key="i" class="filter-item">
                  <el-select v-model="f.field" size="small" placeholder="字段" style="width:100%;margin-bottom:4px">
                    <el-option v-for="ff in fields" :key="ff.id" :label="fieldLabel(ff)" :value="ff.fieldName" />
                  </el-select>
                  <div class="filter-row">
                    <el-select v-model="f.operator" size="small" style="width:88px">
                      <el-option v-for="op in operatorOptions" :key="op" :label="op" :value="op" />
                    </el-select>
                    <el-input v-if="!['notnull', 'isnull'].includes(f.operator || '')" v-model="f.value" size="small" placeholder="值" style="flex:1" />
                    <el-switch v-model="f.enabled" size="small" />
                    <el-icon class="rm" @click="spec.filters.splice(i, 1)"><Delete /></el-icon>
                  </div>
                </div>
                <el-button type="primary" link size="small" :icon="Plus" @click="addFilter">添加筛选</el-button>
            </div>

            <div v-show="activeTab === 'compare'" class="config-pane">
                <el-form-item label="启用同环比">
                  <el-switch v-model="enableCompare" />
                </el-form-item>
                <template v-if="spec.compare">
                  <el-form-item label="日期字段">
                    <el-select v-model="spec.compare.dateField" placeholder="选择日期字段" style="width:100%" clearable
                               @change="() => { markDirty(); schedulePreview() }">
                      <el-option v-for="f in fields" :key="f.id" :label="fieldLabel(f)" :value="f.fieldName" />
                    </el-select>
                  </el-form-item>
                  <el-form-item label="期间粒度">
                    <el-select v-model="spec.compare.granularity" style="width:100%" @change="() => { markDirty(); schedulePreview() }">
                      <el-option v-for="g in grainOptions" :key="g.value" :label="g.label" :value="g.value" />
                    </el-select>
                  </el-form-item>
                  <el-checkbox v-model="spec.compare.yoyEnabled" @change="markDirty">同比（去年同期）</el-checkbox>
                  <el-checkbox v-model="spec.compare.momEnabled" @change="markDirty">环比（上一期间）</el-checkbox>
                  <div class="hint" style="margin-top:6px">需要在面板/查询中给出该日期字段的范围筛选后，同环比才会计算。</div>
                </template>
                <div v-else class="hint">启用后，KPI 卡显示本期值与环比/同比箭头，趋势图叠加同比/环比虚线。</div>
            </div>

            <div v-show="activeTab === 'aicfg'" class="config-pane">
                <el-form-item label="描述想要的图表">
                  <el-input
                    v-model="aiQuestion"
                    type="textarea"
                    :rows="3"
                    placeholder="例如：各科室费用构成；按月看门诊人次趋势；只看内科的人均费用"
                  />
                </el-form-item>
                <el-button type="primary" size="small" :loading="aiLoading" :disabled="!form.datasetId || !aiQuestion.trim()"
                           style="width:100%" @click="aiApply">
                  {{ aiLoading ? 'AI 生成中…' : (spec.measures.length > 0 ? 'AI 按描述调整当前图表' : 'AI 生成图表定义') }}
                </el-button>
                <div v-if="aiHint" class="hint" style="margin-top:6px">{{ aiHint }}</div>
                <div class="hint">AI 只产出图表定义（字段/聚合/筛选），查询与数据权限和手工图表完全一致；生成后可继续手动微调并保存。</div>
            </div>

            <div v-show="activeTab === 'click'" class="config-pane">
                <el-form-item label="点击类目时">
                  <el-select v-model="clickAction" style="width:100%">
                    <el-option label="跟随面板（联动其他图表）" value="" />
                    <el-option label="联动其他图表" value="linkage" />
                    <el-option label="下钻（本图表换维度）" value="drill" />
                    <el-option label="跳转到面板/报表/链接" value="navigate" />
                    <el-option label="查看明细行" value="detail" />
                  </el-select>
                </el-form-item>

                <template v-if="clickAction === 'drill'">
                  <el-form-item label="下钻路径（从第一级开始）">
                    <div v-for="(step, i) in spec.click?.drillPath || []" :key="i" class="drill-step">
                      <el-select v-model="step.field" size="small" filterable placeholder="字段" style="width:100%"
                                 @change="() => { markDirty(); schedulePreview() }">
                        <el-option v-for="f in fields" :key="f.id" :label="fieldLabel(f)" :value="f.fieldName" />
                      </el-select>
                      <el-select v-if="isDateParamField(step.field)" :model-value="step.granularity || undefined" size="small"
                                 style="width:100%;margin-top:4px" clearable placeholder="按原始取值"
                                 @update:model-value="(v: string) => { step.granularity = v || null; markDirty(); schedulePreview() }">
                        <el-option v-for="g in grainOptions" :key="g.value" :label="g.label" :value="g.value" />
                      </el-select>
                      <el-icon class="rm" @click="removeDrillStep(Number(i))"><Delete /></el-icon>
                    </div>
                    <el-button type="primary" link size="small" :icon="Plus" @click="addDrillStep">添加层级</el-button>
                    <div class="hint">路径第一级应与当前行维度一致；点击类目换到下一级，上层值成为筛选，面板里带面包屑返回。</div>
                  </el-form-item>
                </template>

                <template v-if="clickAction === 'detail'">
                  <el-form-item label="明细数据集（一行 = 一条明细）">
                    <el-select v-model="detailDatasetId" style="width:100%" filterable placeholder="选择数据集"
                               @change="() => markDirty()">
                      <el-option v-for="d in datasetList" :key="d.id" :label="d.name" :value="d.id" />
                    </el-select>
                  </el-form-item>
                  <div class="hint">
                    图表字段与明细数据集字段按同名的自动对应；对不上的可在定义 JSON 里写 click.detail.mappings。
                    查看明细自动带上当前全部参数（含时间范围），并按查看者的数据权限过滤。
                  </div>
                </template>

                <template v-if="clickAction === 'navigate'">
                  <el-form-item label="跳转类型">
                    <el-select v-model="navigateType" style="width:100%" @change="() => markDirty()">
                      <el-option label="分析面板" value="panel" />
                      <el-option label="报表" value="report" />
                      <el-option label="链接 URL" value="url" />
                    </el-select>
                  </el-form-item>
                  <el-form-item :label="navigateType === 'url' ? '链接地址' : '目标ID'">
                    <el-input v-model="navigateTarget" :placeholder="navigateType === 'url' ? 'https://…' : '面板/报表的数字ID'" @input="markDirty" />
                  </el-form-item>
                  <el-form-item label="参数映射（维度字段 → 目标页筛选角色ID）">
                    <el-input v-model="navigateParamMap" placeholder='如 hospital_name: fr_org，多行或逗号分隔' @input="markDirty" />
                  </el-form-item>
                  <div class="hint">点击类目后新窗口打开目标页，并把类目值带成目标页的 URL 参数 f.角色ID=值。</div>
                </template>

                <div v-if="!clickAction || clickAction === 'linkage'" class="hint">
                  默认联动：面板里点击类目，其他图表按数据集的角色映射（机构/科室/时间/医生）自动联动，跨数据集也能联动。
                </div>
            </div>

            <el-divider border-style="dashed" style="margin:12px 0 16px" />

            <el-form-item label="备注">
              <el-input v-model="form.remark" type="textarea" :rows="2" @input="markDirty" />
            </el-form-item>
          </el-form>
        </el-card>
      </div>
      </template>
      <div v-else class="side-bar" title="展开配置区" @click="layout.hideRight = false">
        <el-icon><DArrowLeft /></el-icon>
      </div>
    </div>

    <el-dialog v-model="showSqlVisible" title="图表定义 JSON" width="640px">
      <pre class="spec-json">{{ sqlText }}</pre>
    </el-dialog>

    <!-- 数据集就地预览 / 编辑 / 新建 -->
    <el-dialog v-model="dsDialog.visible" :title="dsDialogTitle" width="880px" top="6vh" :close-on-click-modal="false">
      <el-form label-width="72px" @submit.prevent>
        <el-row :gutter="12">
          <el-col :span="11">
            <el-form-item label="名称" required>
              <el-input v-model="dsDialog.name" :readonly="dsDialog.mode === 'preview'" placeholder="数据集名称" />
            </el-form-item>
          </el-col>
          <el-col :span="13">
            <el-form-item label="数据源">
              <el-select v-if="dsDialog.mode === 'create'" v-model="dsDatasourceModel" placeholder="选择数据源" style="width:100%">
                <el-option v-for="ds in datasourceList" :key="ds.id" :label="ds.name" :value="ds.id" />
              </el-select>
              <span v-else>{{ dsDialog.datasourceName || `#${dsDialog.datasourceId}` }}</span>
            </el-form-item>
          </el-col>
        </el-row>
        <el-form-item label="SQL">
          <el-input v-model="dsDialog.sqlText" type="textarea" :rows="9" :readonly="dsDialog.mode === 'preview'"
                    spellcheck="false" class="sql-input" placeholder="SELECT ... FROM ..." />
        </el-form-item>
        <el-form-item v-if="dsDialog.mode !== 'create'" label="数据权限">
          <PermissionFieldSelects v-model="dsDialog.permissionFields" :fields="fields" :readonly="dsDialog.mode === 'preview'" />
        </el-form-item>
        <!-- SQL 参数（参数中心·值域级联）：SQL 里写 @名字；声明了参数的数据集只能当下拉值域 -->
        <el-form-item v-if="dsDialog.mode !== 'preview'" label="SQL 参数">
          <div class="sql-param-editor">
            <div v-for="(row, i) in dsDialog.sqlParamRows" :key="i" class="sql-param-row">
              <el-input v-model="row.name" placeholder="@参数名，如 dept" style="width: 160px" />
              <el-input v-model="row.defaultValue" placeholder="默认值（可选）" style="width: 160px" />
              <el-input v-model="row.description" placeholder="说明（可选）" style="flex: 1" />
              <el-button link type="danger" @click="dsDialog.sqlParamRows.splice(i, 1)">删除</el-button>
            </div>
            <el-button link type="primary" :icon="Plus" @click="dsDialog.sqlParamRows.push({ name: '', defaultValue: '', description: '' })">添加参数</el-button>
            <div class="form-hint">声明了 SQL 参数的数据集只能用作下拉值域，不能再建图表；SQL 里写 @名字 接收，没传值时绑默认值或 NULL</div>
          </div>
        </el-form-item>
        <el-form-item label="匿名取值">
          <el-switch v-model="dsDialog.isPublicOptions" />
          <span class="form-hint" style="margin-left: 8px">开了匿名访客才能在门户筛选栏里加载这个数据集的下拉选项（默认关，防止借下拉拉取业务取值）</span>
        </el-form-item>
      </el-form>

      <div class="ds-result">
        <div class="ds-result-head">
          <span>查询结果</span>
          <span v-if="dsDialog.preview" class="hint">共 {{ dsDialog.preview.totalRows }} 行，显示前 {{ dsDialog.preview.rows.length }} 行</span>
        </div>
        <el-alert v-if="dsDialog.error" :title="dsDialog.error" type="error" :closable="false" show-icon />
        <el-table v-else-if="dsDialog.preview" v-loading="dsDialog.running" :data="dsDialog.preview.rows" size="small" max-height="300" border>
          <el-table-column v-for="c in dsDialog.preview.columns" :key="c.name" :prop="c.name" min-width="120" show-overflow-tooltip>
            <template #header>{{ c.name }} <span class="col-type">{{ c.dataType }}</span></template>
          </el-table-column>
        </el-table>
        <div v-else class="hint ds-result-empty">{{ dsDialog.running ? '正在执行…' : '点击“试运行”查看结果' }}</div>
      </div>

      <template #footer>
        <el-button @click="dsDialog.visible = false">关闭</el-button>
        <el-button :loading="dsDialog.running" @click="runDatasetPreview">试运行</el-button>
        <el-button v-if="dsDialog.mode === 'preview'" type="primary" @click="dsDialog.mode = 'edit'">编辑</el-button>
        <el-button v-else type="primary" :loading="dsDialog.saving" @click="saveDatasetFromDialog">
          {{ dsDialog.mode === 'create' ? '创建并使用' : '保存' }}
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped lang="scss">
.designer {
  height: 100%;
  display: flex;
  flex-direction: column;
  background: #f0f2f5;
}
.designer-header {
  display: flex;
  align-items: center;
  padding: 10px 20px;
  background: #fff;
  border-bottom: 1px solid #e4e7ed;
  gap: 12px;
  .title { font-weight: 600; color: #303133; flex: 1; }
  .actions { display: flex; gap: 8px; }
}
.designer-body {
  flex: 1;
  display: flex;
  padding: 12px;
  overflow: hidden;
  // 拖分隔条时整页不选中文字
  &.is-resizing { cursor: col-resize; user-select: none; }
}
.pt { font-weight: 600; font-size: 14px; }
.hint { color: #909399; font-size: 12px; }
.hint.block { padding: 14px 4px; text-align: center; }
.hint.line { margin-top: 6px; }

// 左右栏收起后留的窄边
.side-bar {
  flex: 0 0 18px; margin: 0 2px; display: flex; align-items: center; justify-content: center;
  color: #909399; background: #fff; border-radius: 6px; cursor: pointer;
  &:hover { color: #409eff; background: #ecf5ff; }
}
// 栏间分隔条：拖动调宽，双击恢复默认
.splitter {
  flex: 0 0 6px; margin: 0 3px; position: relative; cursor: col-resize; border-radius: 3px;
  &::after { content: ''; position: absolute; left: 2px; top: 0; bottom: 0; width: 2px; border-radius: 1px; background: #dcdfe6; }
  &:hover::after, .is-resizing &::after { background: #409eff; }
}
.panel-toggle { cursor: pointer; color: #909399; font-size: 16px; vertical-align: middle; &:hover { color: #409eff; } }
.head-ops { display: flex; align-items: center; gap: 8px; }

.left { flex: 0 0 auto; min-width: 0; display: flex; }
.fields-card { width: 100%; display: flex; flex-direction: column;
  :deep(.el-card__header) { padding: 10px 12px; }
  :deep(.el-card__body) { flex: 1; padding: 12px; overflow-y: auto; }
}
.card-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; }

.field-tools {
  margin: 10px 0 8px;
  .role-filter { margin-top: 8px; display: flex; }
  :deep(.el-radio-button__inner) { padding: 5px 11px; }
}

.field-group-title {
  display: flex; align-items: center; gap: 6px; margin: 10px 2px 3px; font-size: 12px; font-weight: 600; color: #606266;
  &:first-child { margin-top: 2px; }
  .cnt { font-weight: 400; color: #a8abb2; }
  &.date { color: #e6a23c; }
  &.dim { color: #409eff; }
  &.measure { color: #67c23a; }
}

.field-row {
  padding: 4px 6px 3px;
  margin-bottom: 2px;
  border-radius: 6px;
  border: 1px solid transparent;
  cursor: grab;
  user-select: none;
  &:hover { background: #f5f7fa; border-color: #ebeef5; }
  &:active { cursor: grabbing; }
  .row1, .row2 { display: flex; align-items: center; gap: 4px; }
  .row2 { padding-left: 20px; min-height: 22px; }
  .drag-handle { color: #c0c4cc; flex-shrink: 0; }
  &:hover .drag-handle { color: #409eff; }
  .fname { flex: 1; font-size: 13px; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .fmeta { flex: 1; font-size: 11px; color: #a8abb2; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .ops { display: flex; gap: 2px; flex-shrink: 0; }
  .op {
    cursor: pointer; font-size: 12px; line-height: 20px; padding: 0 6px; border-radius: 4px; color: #606266;
    &:hover { color: #409eff; background: #ecf5ff; }
    &.active { color: #409eff; background: #ecf5ff; font-weight: 600; }
  }
}
.role-tag {
  flex-shrink: 0; font-size: 11px; line-height: 18px; padding: 0 7px; border-radius: 9px; cursor: pointer;
  border: 1px solid transparent; outline: none;
  &.dim { color: #409eff; background: #ecf5ff; border-color: #d9ecff; }
  &.measure { color: #67c23a; background: #f0f9eb; border-color: #e1f3d8; }
  &.date { color: #e6a23c; background: #fdf6ec; border-color: #faecd8; }
}

.center { flex: 1; min-width: 0; display: flex; }
.preview-card { width: 100%; display: flex; flex-direction: column;
  :deep(.el-card__body) { flex: 1; min-height: 0; padding: 12px; display: flex; flex-direction: column; }
}
.preview-head { display: flex; justify-content: space-between; align-items: center; }
.preview-tools { display: flex; align-items: center; }
// 右栏宽度由内联样式给（可拖动）；内容超出时整栏滚动
.right { flex: 0 0 auto; display: flex; flex-direction: column; overflow-y: auto;
  :deep(.el-card) { width: 100%; }
  :deep(.el-card__body) { padding: 12px; }
}
// 配置导航：按钮平铺成两行，不用页签（窄栏里页签会溢出成一行箭头）
.config-nav { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 6px; margin: 2px 0 14px; }
.config-nav-btn {
  padding: 6px 4px; font-size: 12px; line-height: 18px; border: 1px solid #dcdfe6; background: #fff; color: #606266;
  border-radius: 6px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  &:hover { color: #409eff; border-color: #c6e2ff; background: #ecf5ff; }
  &.active { color: #fff; background: #409eff; border-color: #409eff; font-weight: 600; }
}

.slots {
  background: #fafafa; border-radius: 8px; padding: 8px 14px 6px; margin-bottom: 12px;
  .slots-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; font-size: 12px; font-weight: 600; color: #606266; }
}
.slot-row {
  display: flex; align-items: flex-start;
  margin-bottom: 6px; padding: 4px 8px; border: 1px dashed transparent; border-radius: 8px;
  transition: background .15s, border-color .15s;
  &:last-child { margin-bottom: 0; }
  .is-dragging & { border-color: #b1d2ff; }
  &.drop-over { border-color: #409eff; background: #ecf5ff; }
}
.slot-label { width: 68px; font-size: 13px; font-weight: 600; color: #606266; padding-top: 4px; flex-shrink: 0; }
.slot-content { flex: 1; display: flex; flex-wrap: wrap; gap: 6px; min-height: 26px; align-items: center; }
// 标签：上面一行是名称，下面一行小字（聚合方式、粒度）。不带输入框，一行能放下好几个；点一下选中，到右侧「字段设置」里改
.slot-tag {
  display: inline-flex; flex-direction: column; align-items: stretch; gap: 1px; padding: 3px 8px 4px; border-radius: 6px;
  font-size: 13px; line-height: 20px; cursor: pointer; user-select: none; max-width: 100%;
  border: 1px solid transparent;
  &:hover { border-color: currentColor; }
  &.dim { background: #ecf5ff; color: #409eff; }
  &.measure { background: #f0f9eb; color: #67c23a; }
  // 选中的标签加一圈蓝框（度量的绿底上也能一眼看出来）
  &.selected { border-color: #409eff; box-shadow: 0 0 0 1px #409eff; }
  &.missing { background: #fef0f0; color: #f56c6c; .tag-name { text-decoration: line-through; } }
  .tag-main { display: flex; align-items: center; gap: 4px; min-width: 0; }
  .tag-name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .tag-sub { font-size: 11px; line-height: 14px; opacity: .85; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .rm { cursor: pointer; flex-shrink: 0; &:hover { color: #f56c6c; } }
  // 行维度的上移、下移：调整分组顺序（到头的箭头变淡、不可点）
  .mv {
    cursor: pointer;
    color: #79bbff;
    flex-shrink: 0;
    &:hover { color: #337ecc; }
    &.off { color: #d9ecff; cursor: default; &:hover { color: #d9ecff; } }
  }
}
.slots-hint { margin: 2px 0 6px; line-height: 1.6; }
.hint.warn { color: #e6a23c; }
// 「字段设置」面板：顶上一行是类别和名称，底下一排操作按钮
.field-head { display: flex; align-items: center; gap: 8px; margin-bottom: 12px; }
.field-kind {
  flex-shrink: 0; font-size: 12px; line-height: 20px; padding: 0 8px; border-radius: 10px;
  &.dim { color: #409eff; background: #ecf5ff; }
  &.measure { color: #67c23a; background: #f0f9eb; }
}
.field-name { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.field-ops { display: flex; gap: 8px; margin: 4px 0 8px; }
// 表格面板：三个开关并排；列设置、条件格式一条一行
.form-inline { display: flex; gap: 18px; flex-wrap: wrap; :deep(.el-form-item) { margin-bottom: 12px; } }
.col-setting {
  padding: 6px 8px; margin-bottom: 6px; background: #f5f7fa; border-radius: 6px;
  .col-name { font-size: 12px; font-weight: 600; color: #606266; margin-bottom: 4px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .col-ops { display: flex; align-items: center; gap: 8px; margin-top: 6px; }
}
.rule-item { padding: 6px 8px; margin-bottom: 6px; background: #f5f7fa; border-radius: 6px; }
.rule-row { display: flex; align-items: center; gap: 6px; & + & { margin-top: 6px; } .hint { flex: 1; min-width: 0; } }
.rule-row .rm { cursor: pointer; color: #909399; flex-shrink: 0; &:hover { color: #f56c6c; } }
.rl { font-size: 12px; color: #909399; flex-shrink: 0; }
.ds-actions {
  display: flex; gap: 10px; margin-top: 4px;
  .el-button + .el-button { margin-left: 0; }
}
.ds-result { margin-top: 4px; }
.ds-result-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; font-size: 13px; font-weight: 600; color: #606266; }
.ds-result-empty { padding: 20px 0; text-align: center; }
.col-type { font-weight: 400; font-size: 11px; color: #a8abb2; }
:deep(.sql-input textarea) { font-family: Consolas, "Courier New", monospace; font-size: 12px; line-height: 1.6; }
.sql-param-editor { width: 100%; }
.sql-param-row { display: flex; align-items: center; gap: 6px; margin-bottom: 4px; }
.sql-param-editor .form-hint { margin-top: 4px; }
.ds-option-wrap { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.ds-option-tag { font-size: 11px; color: #e6a23c; }
// 图表区占满预览卡片的剩余高度（原来固定 360px，屏幕高时下面空一大块）
.chart-area {
  min-height: 360px; flex: 1; display: flex; flex-direction: column; border-radius: 8px; transition: box-shadow .15s, background .15s;
  .is-dragging & { box-shadow: inset 0 0 0 2px #b1d2ff; }
  &.drop-over { box-shadow: inset 0 0 0 2px #409eff; }
  &.is-dark { background: #0a1628; padding: 8px; }
}
.data-area { min-height: 360px; flex: 1; }
.empty { display: flex; align-items: center; justify-content: center; height: 100%; min-height: 360px; color: #909399; }
.filter-item { background: #f5f7fa; padding: 8px; border-radius: 6px; margin-bottom: 8px; }
.filter-row { display: flex; align-items: center; gap: 4px; }
.drill-step { position: relative; padding-right: 22px; margin-bottom: 8px; }
.drill-step .rm { position: absolute; right: 0; top: 6px; cursor: pointer; color: #909399; }
.drill-step .rm:hover { color: #f56c6c; }
.spec-json { max-height: 380px; overflow: auto; background: #1e1e1e; color: #d4d4d4; padding: 12px; border-radius: 6px; font-size: 12px; }
</style>
