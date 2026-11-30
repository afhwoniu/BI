<script setup lang="ts">
import { ref, computed, watch, onMounted } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Close, Delete, Plus } from '@element-plus/icons-vue'
import { getDatasetList, getDatasetDetail, type Dataset, type DatasetField } from '@/api/dataset'
import { getChartDetail, createChart, updateChart, previewChart, type ChartQueryResult } from '@/api/chart'
import ChartRenderer, { type ChartTypeV2 } from '@/components/chart/ChartRenderer.vue'

const route = useRoute()
const router = useRouter()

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
  remark: ''
})

const spec = ref<any>({
  version: 2,
  title: '',
  dimensions: [],
  seriesDimension: null,
  measures: [],
  filters: [],
  sort: { field: '', dir: 'desc' },
  topN: { enabled: false, count: 10, showOther: true },
  compare: null,
  style: { showLegend: true, showLabel: false, stack: false, colors: [], xAxisRotate: 0, yAxisName: '' }
})

const chartTypes: { value: ChartTypeV2 | string; label: string; slots: string }[] = [
  { value: 'bar', label: '柱状图', slots: '1维度 + 1..n度量' },
  { value: 'hbar', label: '条形图', slots: '1维度 + 1..n度量' },
  { value: 'line', label: '折线图', slots: '1日期维度 + 1..n度量' },
  { value: 'area', label: '面积图', slots: '1日期维度 + 1..n度量' },
  { value: 'stacked_bar', label: '堆叠柱', slots: '1维度 + 1系列维度 + 1度量' },
  { value: 'pie', label: '饼图', slots: '1维度 + 1度量' },
  { value: 'donut', label: '环形图', slots: '1维度 + 1度量' },
  { value: 'kpi', label: 'KPI 卡', slots: '0..1度量（可同环比）' },
  { value: 'table', label: '表格', slots: '任意' },
  { value: 'gauge', label: '仪表盘', slots: '1度量' },
  { value: 'funnel', label: '漏斗图', slots: '1维度 + 1度量' },
  { value: 'heatmap', label: '热力矩阵', slots: '1维度 + 1系列维度 + 1度量' }
]

const aggOptions = [
  { label: '求和', value: 'sum' },
  { label: '计数', value: 'count' },
  { label: '去重计数', value: 'count_distinct' },
  { label: '平均', value: 'avg' },
  { label: '最大', value: 'max' },
  { label: '最小', value: 'min' }
]

const operatorOptions = ['=', '!=', '>', '<', '>=', '<=', 'like', 'in', 'notnull', 'isnull']

const grainOptions = [
  { label: '年', value: 'year' },
  { label: '季度', value: 'quarter' },
  { label: '月', value: 'month' },
  { label: '周', value: 'week' },
  { label: '日', value: 'day' }
]

const dimFields = computed(() => fields.value.filter(f => (f.role || 'dim') === 'dim'))
const dateFields = computed(() => fields.value.filter(f => f.role === 'date'))
const measureFields = computed(() => fields.value.filter(f => f.role === 'measure'))
const isDateField = (f: DatasetField) => /date|time|年|月|日/i.test(f.dataType) || /日期|时间|月份/i.test(f.fieldName)

const fieldLabel = (f: DatasetField) => (f.fieldAlias && f.fieldAlias !== f.fieldName ? `${f.fieldAlias} (${f.fieldName})` : f.fieldName)

// ---------- 加载 ----------

onMounted(async () => {
  await loadDatasets()
  if (route.params.id) {
    chartId.value = Number(route.params.id)
    await loadChart(chartId.value)
  }
  markClean()
})

async function loadDatasets() {
  const res = await getDatasetList()
  if (res.code === 0) datasetList.value = res.data || []
}

async function loadDatasetFields(datasetId: number) {
  const res = await getDatasetDetail(datasetId)
  if (res.code === 0 && res.data) fields.value = res.data.fields || []
}

async function loadChart(id: number) {
  const res = await getChartDetail(id)
  if (res.code !== 0 || !res.data) return
  form.value = {
    name: res.data.name,
    datasetId: res.data.datasetId,
    chartType: res.data.chartType,
    remark: res.data.remark || ''
  }
  savedName.value = res.data.name
  // v2 或旧配置统一由后端解析成 v2（后端返回的 configJson 原文仍是旧格式，
  // 前端直接 Parse：含 version=2 用 v2，否则按 v1 形状迁移）
  spec.value = parseSpec(res.data.configJson)
  await loadDatasetFields(res.data.datasetId)
  schedulePreview()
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
      style: { showLegend: true, showLabel: false, stack: false, colors: [], xAxisRotate: 0, yAxisName: '' }
    }
    return v2
  } catch {
    return JSON.parse(JSON.stringify(spec.value))
  }
}

// ---------- 字段操作 ----------

function addDimension(f: DatasetField, forcedGrain?: string) {
  if (spec.value.dimensions.length >= 1) {
    ElMessage.info('当前支持 1 个行维度；如需多系列请使用"系列维度"')
    return
  }
  const grain = forcedGrain ?? (f.role === 'date' || isDateField(f) ? 'month' : null)
  spec.value.dimensions.push({
    field: f.fieldName,
    alias: f.fieldAlias || f.fieldName,
    granularity: grain
  })
  markDirty()
  schedulePreview()
}

function addSeriesDimension(f: DatasetField) {
  spec.value.seriesDimension = {
    field: f.fieldName,
    alias: f.fieldAlias || f.fieldName,
    granularity: isDateField(f) ? 'month' : null
  }
  markDirty()
  schedulePreview()
}

function addMeasure(f: DatasetField) {
  if (spec.value.measures.find((m: any) => m.field === f.fieldName)) return
  const isNumeric = /int|numeric|decimal|double|float|real|number/i.test(f.dataType)
  spec.value.measures.push({
    field: f.fieldName,
    alias: f.fieldAlias || f.fieldName,
    agg: isNumeric ? 'sum' : 'count',
    format: { type: 'number', decimals: 0, unit: '' }
  })
  markDirty()
  schedulePreview()
}

function removeDimension() {
  spec.value.dimensions = []
  markDirty()
  schedulePreview()
}

function removeSeriesDimension() {
  spec.value.seriesDimension = null
  markDirty()
  schedulePreview()
}

function removeMeasure(i: number) {
  spec.value.measures.splice(i, 1)
  markDirty()
  schedulePreview()
}

function addFilter() {
  spec.value.filters.push({ field: '', operator: '=', value: '', enabled: true })
  markDirty()
}

// ---------- 预览（防抖自动） ----------

let previewTimer: any = null
let previewSeq = 0

function schedulePreview() {
  if (previewTimer) clearTimeout(previewTimer)
  previewTimer = setTimeout(() => doPreview(), 400)
}

async function doPreview() {
  if (!form.value.datasetId) return
  if (spec.value.measures.length === 0 && spec.value.dimensions.length === 0) {
    result.value = null
    return
  }
  const seq = ++previewSeq
  previewing.value = true
  try {
    const res = await previewChart({
      datasetId: form.value.datasetId,
      specJson: JSON.stringify(spec.value)
    })
    if (seq !== previewSeq) return // 过期响应丢弃
    if (res.code === 0 && res.data) {
      result.value = res.data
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
  if (!form.value.datasetId) return
  markDirty()
  schedulePreview()
})

watch(() => form.value.datasetId, async (nv, ov) => {
  if (!nv) { fields.value = []; return }
  await loadDatasetFields(nv)
  if (ov && ov !== nv) {
    spec.value.dimensions = []
    spec.value.seriesDimension = null
    spec.value.measures = []
    spec.value.filters = []
    result.value = null
  }
})

// ---------- 保存 ----------

function buildSpecJson(): string {
  // 保存时把 name 写进 spec.title
  spec.value.title = form.value.name
  return JSON.stringify(spec.value)
}

function markDirty() { dirty.value = true }
function markClean() { dirty.value = false }

async function doSave(asNew = false) {
  if (!form.value.name || !form.value.datasetId) {
    ElMessage.warning('请填写图表名称并选择数据集')
    return
  }
  saving.value = true
  try {
    const payload = {
      name: form.value.name,
      datasetId: form.value.datasetId,
      chartType: form.value.chartType,
      configJson: buildSpecJson(),
      remark: form.value.remark
    }
    if (chartId.value && !asNew) {
      const res = await updateChart(chartId.value, payload)
      if (res.code !== 0) { ElMessage.error(res.message || '保存失败'); return }
      savedName.value = form.value.name
      ElMessage.success('保存成功')
    } else {
      const res = await createChart(payload)
      if (res.code !== 0) { ElMessage.error(res.message || '创建失败'); return }
      chartId.value = res.data as number
      savedName.value = form.value.name
      // 替换路由为编辑模式（不刷新页面）
      router.replace({ name: 'ChartDesign', params: { id: String(chartId.value) } })
      ElMessage.success('创建成功')
    }
    markClean()
  } finally {
    saving.value = false
  }
}

onBeforeRouteLeave(async () => {
  if (!dirty.value) return true
  try {
    await ElMessageBox.confirm('当前图表尚未保存，确定离开吗？', '提示', { type: 'warning' })
    return true
  } catch {
    return false
  }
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
    const res = await previewChart({ datasetId: form.value.datasetId, specJson: JSON.stringify(spec.value) })
    // 预览接口不直接返回 SQL；通过 skipped/spec 展示定义。SQL 调试走"数据表"页签。
    sqlText.value = res.code === 0 ? JSON.stringify(JSON.parse(res.data?.specJson || '{}'), null, 2) : (res.message || '')
  } finally {
    sqlLoading.value = false
  }
}

const activeTab = ref('style')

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
  <div class="designer">
    <div class="designer-header">
      <el-button text @click="goBack">← 返回</el-button>
      <span class="title">{{ chartId ? '编辑图表' : '新建图表' }}{{ dirty ? ' *' : '' }}</span>
      <div class="actions">
        <el-button :disabled="!chartId" @click="doSave(true)">另存为</el-button>
        <el-button type="primary" :loading="saving" @click="doSave()">保存</el-button>
      </div>
    </div>

    <div class="designer-body">
      <!-- 左：字段 -->
      <div class="left">
        <el-card shadow="never">
          <template #header><span class="pt">数据集与字段</span></template>
          <el-select v-model="form.datasetId" placeholder="选择数据集" style="width:100%">
            <el-option v-for="d in datasetList" :key="d.id" :label="d.name" :value="d.id" />
          </el-select>
          <el-divider content-position="left">日期字段（支持粒度切换）</el-divider>
          <div v-if="dateFields.length === 0" class="hint">无日期角色字段（可在数据集中设置）</div>
          <div v-for="f in dateFields" :key="'d' + f.id" class="field-row">
            <span class="fname" :title="fieldLabel(f)">{{ fieldLabel(f) }}</span>
            <span class="dtype">{{ f.dataType }}</span>
            <span class="ops"><span class="op" title="加入行维度（默认按月）" @click="addDimension(f, 'month')">行</span></span>
          </div>
          <el-divider content-position="left">维度字段（点击加入行）</el-divider>
          <div v-if="dimFields.length === 0" class="hint">该数据集暂无维度字段</div>
          <div v-for="f in dimFields" :key="f.id" class="field-row">
            <span class="fname" :title="fieldLabel(f)">{{ fieldLabel(f) }}</span>
            <span class="dtype">{{ f.dataType }}</span>
            <span class="ops">
              <span class="op" title="加入行维度" @click="addDimension(f)">行</span>
              <span class="op" title="加入系列维度" @click="addSeriesDimension(f)">系列</span>
            </span>
          </div>
          <el-divider content-position="left">度量字段（点击加入度量）</el-divider>
          <div v-if="measureFields.length === 0" class="hint">该数据集暂无度量字段</div>
          <div v-for="f in measureFields" :key="f.id" class="field-row">
            <span class="fname" :title="fieldLabel(f)">{{ fieldLabel(f) }}</span>
            <span class="dtype">{{ f.dataType }}</span>
            <span class="ops"><span class="op" title="加入度量" @click="addMeasure(f)">＋</span></span>
          </div>
        </el-card>
      </div>

      <!-- 中：槽位 + 预览 -->
      <div class="center">
        <el-card shadow="never" class="preview-card">
          <template #header>
            <div class="preview-head">
              <span class="pt">预览</span>
              <div>
                <el-button size="small" :loading="previewing" @click="doPreview()">刷新</el-button>
                <el-button size="small" @click="showSqlDialog">查看定义</el-button>
              </div>
            </div>
          </template>

          <!-- 槽位 -->
          <div class="slots">
            <div class="slot-row">
              <span class="slot-label">行维度</span>
              <div class="slot-content">
                <span v-if="spec.dimensions.length === 0" class="hint">点击左侧维度的"行"</span>
                <div v-for="(d, i) in spec.dimensions" :key="i" class="slot-tag dim">
                  {{ d.alias || d.field }}
                  <el-select v-if="d.granularity !== null" v-model="d.granularity" size="small"
                             style="width:76px;margin-left:6px" placeholder="粒度" clearable
                             @clear="d.granularity = null" @change="schedulePreview">
                    <el-option v-for="g in grainOptions" :key="g.value" :label="g.label" :value="g.value" />
                  </el-select>
                  <el-icon class="rm" @click="removeDimension"><Close /></el-icon>
                </div>
              </div>
            </div>
            <div class="slot-row">
              <span class="slot-label">系列维度</span>
              <div class="slot-content">
                <span v-if="!spec.seriesDimension" class="hint">可选；每个取值一条系列</span>
                <div v-if="spec.seriesDimension" class="slot-tag dim">
                  {{ spec.seriesDimension.alias || spec.seriesDimension.field }}
                  <el-icon class="rm" @click="removeSeriesDimension"><Close /></el-icon>
                </div>
              </div>
            </div>
            <div class="slot-row">
              <span class="slot-label">度量</span>
              <div class="slot-content">
                <span v-if="spec.measures.length === 0" class="hint">点击左侧度量的"＋"</span>
                <div v-for="(m, i) in spec.measures" :key="i" class="slot-tag measure">
                  <el-select v-model="m.agg" size="small" style="width:96px">
                    <el-option v-for="o in aggOptions" :key="o.value" :label="o.label" :value="o.value" />
                  </el-select>
                  <span class="mname">{{ m.alias || m.field }}</span>
                  <el-input-number v-model="m.format!.decimals" size="small" style="width:70px" :min="0" :max="4" placeholder="小数位" controls-position="right" />
                  <el-icon class="rm" @click="removeMeasure(Number(i))"><Close /></el-icon>
                </div>
              </div>
            </div>
          </div>

          <el-alert v-if="skippedHints.length > 0" type="warning" :closable="false" style="margin-bottom:8px">
            <div v-for="(s, i) in skippedHints" :key="i">{{ s }}</div>
          </el-alert>

          <div class="chart-area">
            <div v-if="!result" class="empty">配置维度与度量后自动预览</div>
            <ChartRenderer
              v-else
              :type="form.chartType"
              :result="result"
              :spec="spec"
              :height="360"
            />
          </div>
        </el-card>
      </div>

      <!-- 右：类型/样式/高级 -->
      <div class="right">
        <el-card shadow="never">
          <template #header><span class="pt">图表配置</span></template>
          <el-form label-position="top" size="default">
            <el-form-item label="* 图表名称">
              <el-input v-model="form.name" @input="markDirty" />
            </el-form-item>
            <el-form-item label="图表类型">
              <el-select v-model="form.chartType" style="width:100%">
                <el-option v-for="t in chartTypes" :key="t.value" :value="t.value">
                  <span>{{ t.label }}</span>
                  <span style="float:right;color:#999;font-size:12px">{{ t.slots }}</span>
                </el-option>
              </el-select>
            </el-form-item>

            <el-tabs v-model="activeTab">
              <el-tab-pane label="样式" name="style">
                <el-form-item label="图例"><el-switch v-model="spec.style.showLegend" /></el-form-item>
                <el-form-item label="数值标签"><el-switch v-model="spec.style.showLabel" /></el-form-item>
                <el-form-item label="堆叠（柱类）"><el-switch v-model="spec.style.stack" /></el-form-item>
                <el-form-item label="X轴标签旋转（度）">
                  <el-input-number v-model="spec.style.xAxisRotate" :min="0" :max="90" :step="15" />
                </el-form-item>
                <el-form-item label="Y轴名称">
                  <el-input v-model="spec.style.yAxisName" placeholder="可空" />
                </el-form-item>
              </el-tab-pane>

              <el-tab-pane label="排序与TOP N" name="sort">
                <el-form-item label="排序依据">
                  <el-select v-model="spec.sort.field" style="width:100%" clearable placeholder="缺省按第一个度量">
                    <el-option label="行维度" value="dimension" />
                    <el-option v-for="m in spec.measures" :key="m.alias || m.field" :label="m.alias || m.field" :value="m.alias || m.field" />
                  </el-select>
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
                </el-form-item>
              </el-tab-pane>

              <el-tab-pane label="筛选" name="filters">
                <div v-for="(f, i) in spec.filters" :key="i" class="filter-item">
                  <el-select v-model="f.field" size="small" placeholder="字段" style="width:100%;margin-bottom:4px">
                    <el-option v-for="ff in fields" :key="ff.id" :label="fieldLabel(ff)" :value="ff.fieldName" />
                  </el-select>
                  <div class="filter-row">
                    <el-select v-model="f.operator" size="small" style="width:88px">
                      <el-option v-for="op in operatorOptions" :key="op" :label="op" :value="op" />
                    </el-select>
                    <el-input v-if="!['notnull', 'isnull'].includes(f.operator)" v-model="f.value" size="small" placeholder="值" style="flex:1" />
                    <el-switch v-model="f.enabled" size="small" />
                    <el-icon class="rm" @click="spec.filters.splice(i, 1)"><Delete /></el-icon>
                  </div>
                </div>
                <el-button type="primary" link size="small" :icon="Plus" @click="addFilter">添加筛选</el-button>
              </el-tab-pane>

              <el-tab-pane label="同环比" name="compare">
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
              </el-tab-pane>

              <el-tab-pane label="数据" name="data">
                <div v-if="result" style="max-height:420px;overflow:auto">
                  <el-table :data="result.rawData" size="small" max-height="380">
                    <el-table-column v-for="k in Object.keys(result.rawData[0] || {})" :key="k" :prop="k" :label="k" min-width="100" />
                  </el-table>
                </div>
                <div v-else class="hint">暂无数据</div>
              </el-tab-pane>

              <el-tab-pane label="定义" name="spec">
                <el-button size="small" :loading="sqlLoading" @click="showSqlDialog">刷新定义 JSON</el-button>
                <pre class="spec-json">{{ sqlText }}</pre>
              </el-tab-pane>
            </el-tabs>

            <el-form-item label="备注">
              <el-input v-model="form.remark" type="textarea" :rows="2" @input="markDirty" />
            </el-form-item>
          </el-form>
        </el-card>
      </div>
    </div>

    <el-dialog v-model="showSqlVisible" title="图表定义 JSON" width="640px">
      <pre class="spec-json">{{ sqlText }}</pre>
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
  gap: 12px;
  padding: 12px;
  overflow: hidden;
}
.pt { font-weight: 600; font-size: 14px; }
.hint { color: #909399; font-size: 12px; }
.left { width: 280px; overflow-y: auto; :deep(.el-card__body) { padding: 12px; } }
.center { flex: 1; min-width: 0; display: flex; }
.preview-card { width: 100%; display: flex; flex-direction: column; :deep(.el-card__body) { flex: 1; padding: 12px; } }
.preview-head { display: flex; justify-content: space-between; align-items: center; }
.right { width: 300px; overflow-y: auto; :deep(.el-card__body) { padding: 12px; } }

.field-row {
  display: flex; align-items: center; gap: 6px; padding: 6px 8px; border-radius: 6px; background: #fafafa; margin-bottom: 4px;
  &:hover { background: #f0f2f5; }
  .fname { flex: 1; font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .dtype { font-size: 11px; color: #909399; }
  .op { cursor: pointer; font-size: 12px; color: #409eff; padding: 1px 6px; border-radius: 4px; &:hover { background: #409eff20; } }
}

.slots { background: #fafafa; border-radius: 8px; padding: 12px; margin-bottom: 12px; }
.slot-row { display: flex; align-items: flex-start; margin-bottom: 8px; &:last-child { margin-bottom: 0; } }
.slot-label { width: 76px; font-size: 13px; font-weight: 600; color: #606266; padding-top: 4px; flex-shrink: 0; }
.slot-content { flex: 1; display: flex; flex-wrap: wrap; gap: 6px; min-height: 28px; align-items: center; }
.slot-tag {
  display: inline-flex; align-items: center; gap: 4px; padding: 3px 8px; border-radius: 6px; font-size: 13px;
  &.dim { background: #ecf5ff; color: #409eff; }
  &.measure { background: #f0f9eb; color: #67c23a; }
  .rm { cursor: pointer; color: #909399; &:hover { color: #f56c6c; } }
  .mname { margin: 0 4px; }
}
.chart-area { min-height: 360px; }
.empty { display: flex; align-items: center; justify-content: center; height: 360px; color: #909399; }
.filter-item { background: #f5f7fa; padding: 8px; border-radius: 6px; margin-bottom: 8px; }
.filter-row { display: flex; align-items: center; gap: 4px; }
.spec-json { max-height: 380px; overflow: auto; background: #1e1e1e; color: #d4d4d4; padding: 12px; border-radius: 6px; font-size: 12px; }
</style>
