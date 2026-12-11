<template>
  <div class="param-center">
    <div class="pc-head">
      <h2>参数中心</h2>
      <div class="pc-head-actions">
        <el-radio-group v-model="activeTab" size="small">
          <el-radio-button value="defs">参数定义</el-radio-button>
          <el-radio-button value="matrix">字段落点对照表</el-radio-button>
        </el-radio-group>
        <el-button v-if="activeTab === 'defs' && canManage" type="primary" size="small" :icon="Plus" @click="openForm()">新建参数</el-button>
      </div>
    </div>

    <el-alert
      v-if="activeTab === 'defs'"
      type="info" :closable="false" show-icon style="margin-bottom: 12px"
      title="筛选参数在这里统一定义：面板、报表、门户的筛选器按编码引用它，改名称或默认值所有引用处自动跟着变。统计期间/院区/科室是预置参数，不可删、编码不可改。"
    />

    <!-- ---------- 参数定义 ---------- -->
    <el-table v-if="activeTab === 'defs'" :data="defs" v-loading="loading" size="small" border>
      <el-table-column label="编码" prop="code" width="130">
        <template #default="{ row }">
          <span class="code">{{ row.code }}</span>
          <el-tag v-if="row.isPreset" size="small" effect="plain" style="margin-left: 4px">预置</el-tag>
        </template>
      </el-table-column>
      <el-table-column label="名称" prop="name" min-width="110" />
      <el-table-column label="角色" width="90">
        <template #default="{ row }">{{ roleLabel[row.role] || row.role }}</template>
      </el-table-column>
      <el-table-column label="控件" width="90">
        <template #default="{ row }">{{ controlLabel[row.controlType] || row.controlType }}</template>
      </el-table-column>
      <el-table-column label="默认值" min-width="150">
        <template #default="{ row }">
          <span v-if="!row.defaultSource" class="muted">不设默认值</span>
          <span v-else>{{ defaultLabel(row.defaultSource) }}{{ row.defaultValue ? `（${row.defaultValue}）` : '' }}</span>
        </template>
      </el-table-column>
      <el-table-column label="值域来源" min-width="130">
        <template #default="{ row }">{{ sourceLabel(row.options?.source) }}</template>
      </el-table-column>
      <el-table-column label="状态" width="130">
        <template #default="{ row }">
          <el-tag v-if="!row.isEnabled" size="small" type="info">已停用</el-tag>
          <el-tag v-else-if="row.referenced" size="small" type="success" effect="plain">引用中</el-tag>
          <el-tag v-else size="small" type="info" effect="plain">未引用</el-tag>
        </template>
      </el-table-column>
      <el-table-column label="操作" width="150" fixed="right">
        <template #default="{ row }">
          <el-button v-if="canManage" link type="primary" size="small" @click="openForm(row)">编辑</el-button>
          <el-button v-if="canManage && !row.isPreset" link :type="row.isEnabled ? 'warning' : 'success'" size="small" @click="toggleEnabled(row)">
            {{ row.isEnabled ? '停用' : '启用' }}
          </el-button>
          <el-button v-if="canManage && !row.isPreset" link type="danger" size="small" @click="removeParam(row)">删除</el-button>
        </template>
      </el-table-column>
    </el-table>

    <!-- ---------- 字段落点对照表 ---------- -->
    <template v-if="activeTab === 'matrix'">
      <el-alert
        type="info" :closable="false" show-icon style="margin-bottom: 12px"
        title="每个数据集用什么字段接住每个参数：格子里直接选输出列，留空 = 自动（参数映射 → 机构/科室列 → 第一个日期字段）。红色格子 = 没配也没有自动来源，查询时会忽略这个参数（图表上会标「未按 X 筛选」）。"
      />
      <el-table :data="matrix" v-loading="matrixLoading" size="small" border>
        <el-table-column label="数据集" min-width="170" fixed="left">
          <template #default="{ row }">
            <span>{{ row.datasetName }}</span>
            <span class="muted" style="margin-left: 4px">#{{ row.datasetId }}</span>
            <el-tag v-if="row.hasSqlParams" size="small" type="warning" effect="plain" style="margin-left: 4px">仅值域</el-tag>
          </template>
        </el-table-column>
        <template v-for="code in matrixCodes" :key="code">
          <el-table-column :label="paramName(code)" min-width="150" align="center">
            <template #default="{ row }">
              <el-select
                :model-value="cellField(row, code)"
                clearable filterable placeholder="自动" size="small"
                :class="{ 'cell-missing': !cellField(row, code) && !cellAuto(row, code) }"
                @update:model-value="(v: string | undefined) => setCell(row, code, v)"
              >
                <el-option v-for="f in row.fields" :key="f.name" :label="f.alias ? `${f.alias}（${f.name}）` : f.name" :value="f.name" />
              </el-select>
            </template>
          </el-table-column>
        </template>
        <el-table-column label="操作" width="110" fixed="right" align="center">
          <template #default="{ row }">
            <el-button type="primary" link size="small" :disabled="!rowDirty(row)" :loading="savingDatasetId === row.datasetId" @click="saveRow(row)">保存</el-button>
          </template>
        </el-table-column>
      </el-table>
    </template>

    <!-- ---------- 参数表单 ---------- -->
    <el-dialog v-model="formVisible" :title="form.id ? '编辑参数' : '新建参数'" width="620px" :close-on-click-modal="false">
      <el-form label-width="96px">
        <el-row :gutter="12">
          <el-col :span="12">
            <el-form-item label="编码" required>
              <el-input v-model="form.code" :disabled="!!form.isPreset" placeholder="字母开头，如 visit_type" maxlength="64" />
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item label="名称" required>
              <el-input v-model="form.name" placeholder="筛选器显示名称" maxlength="100" />
            </el-form-item>
          </el-col>
        </el-row>
        <el-row :gutter="12">
          <el-col :span="12">
            <el-form-item label="语义角色">
              <el-select v-model="form.role" :disabled="!!form.isPreset" style="width: 100%">
                <el-option v-for="r in roleOptions" :key="r.value" :label="r.label" :value="r.value" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item label="控件类型">
              <el-select v-model="form.controlType" style="width: 100%">
                <el-option label="日期范围（带快捷项）" value="daterange" />
                <el-option label="日期" value="date" />
                <el-option label="下拉选择" value="select" />
                <el-option label="输入框" value="input" />
              </el-select>
            </el-form-item>
          </el-col>
        </el-row>
        <el-row :gutter="12">
          <el-col :span="12">
            <el-form-item label="默认值规则">
              <el-select v-model="form.defaultSource" clearable placeholder="不设默认值" style="width: 100%">
                <el-option v-for="s in defaultSources" :key="s.value" :label="s.label" :value="s.value" :disabled="!defaultApplies(s.value)" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item label="默认值">
              <el-input v-model="form.defaultValue" :disabled="form.defaultSource !== 'fixed'" placeholder="多值逗号分隔；机构/科室填节点ID" />
            </el-form-item>
          </el-col>
        </el-row>
        <el-form-item label="值域来源">
          <el-radio-group v-model="form.source">
            <el-radio-button value="static">固定列表</el-radio-button>
            <el-radio-button value="orgTree">组织机构树</el-radio-button>
            <el-radio-button value="datasetColumns">数据集两列</el-radio-button>
            <el-radio-button value="datasetField">数据集去重值</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <template v-if="form.source === 'static'">
          <el-form-item label="选项">
            <el-input v-model="form.staticText" type="textarea" :rows="2" placeholder="每行一个：取值|显示名（只写取值也可以）" />
          </el-form-item>
        </template>
        <template v-if="form.source === 'datasetColumns' || form.source === 'datasetField'">
          <el-row :gutter="12">
            <el-col :span="12">
              <el-form-item label="值域数据集">
                <el-select v-model="form.datasetId" filterable placeholder="选择数据集" style="width: 100%" @visible-change="(v: boolean) => v && loadDatasets()">
                  <el-option v-for="d in datasets" :key="d.id" :label="`${d.name} (#${d.id})`" :value="d.id" />
                </el-select>
              </el-form-item>
            </el-col>
            <el-col :span="6">
              <el-form-item label="取值列">
                <el-input v-model="form.valueField" placeholder="输出列名" />
              </el-form-item>
            </el-col>
            <el-col :span="6">
              <el-form-item label="显示列">
                <el-input v-model="form.labelField" :disabled="form.source === 'datasetField'" placeholder="可选" />
              </el-form-item>
            </el-col>
          </el-row>
          <el-form-item label="级联父参数">
            <el-select v-model="form.parentParam" clearable filterable placeholder="不级联" style="width: 100%">
              <el-option v-for="p in cascadeCandidates" :key="p.code" :label="`${p.name}（${p.code}）`" :value="p.code" />
            </el-select>
            <div class="form-hint">父参数（如科室）选了值就传给这个数据集的 SQL 参数 @{{ form.parentParam || '父参数编码' }}；SQL 里用 @名字 接收，没选值绑 NULL</div>
          </el-form-item>
        </template>
        <el-row :gutter="12">
          <el-col :span="8">
            <el-form-item label="必填">
              <el-switch v-model="form.required" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item label="多选">
              <el-switch v-model="form.multi" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item label="启用">
              <el-switch v-model="form.isEnabled" />
            </el-form-item>
          </el-col>
        </el-row>
        <el-form-item label="排序">
          <el-input-number v-model="form.sortOrder" :min="0" />
          <span class="form-hint" style="margin-left: 8px">筛选栏上按数字升序排列</span>
        </el-form-item>
        <el-form-item label="备注">
          <el-input v-model="form.remark" type="textarea" :rows="2" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="formVisible = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="save">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
/**
 * 参数中心：筛选参数统一定义（编码/名称/控件/默认值/值域来源）+ 字段落点对照表。
 * 面板/报表/门户的筛选器按编码引用；对照表回答"哪个数据集接得住哪个参数"，红格子一眼看出要补哪里。
 */
import { computed, onMounted, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus } from '@element-plus/icons-vue'
import { useUserStore } from '@/stores/user'
import {
  getParams, createParam, updateParam, deleteParam,
  getFieldMatrix, saveFieldMatrix,
  type ParamDef, type FieldMatrixRow,
} from '@/api/param'
import { getDatasetList } from '@/api/dataset'

const userStore = useUserStore()
const canManage = computed(() => userStore.can('param.manage'))

const activeTab = ref<'defs' | 'matrix'>('defs')
const loading = ref(false)
const defs = ref<ParamDef[]>([])
const datasets = ref<{ id: number; name: string }[]>([])

const roleLabel: Record<string, string> = { time: '时间', org: '机构/院区', dept: '科室', doctor: '医生', patient: '患者', custom: '自定义' }
const controlLabel: Record<string, string> = { daterange: '日期范围', date: '日期', select: '下拉', input: '输入框' }
const roleOptions = [
  { value: 'time', label: '时间' },
  { value: 'org', label: '机构/院区' },
  { value: 'dept', label: '科室' },
  { value: 'doctor', label: '医生' },
  { value: 'patient', label: '患者' },
  { value: 'custom', label: '自定义' }
]
const defaultSources = [
  { value: 'fixed', label: '固定值' },
  { value: 'today', label: '今日' },
  { value: 'yesterday', label: '昨日' },
  { value: 'thisWeek', label: '本周' },
  { value: 'last7Days', label: '近 7 天' },
  { value: 'last30Days', label: '近 30 天' },
  { value: 'thisMonth', label: '本月' },
  { value: 'lastMonth', label: '上月' },
  { value: 'thisQuarter', label: '本季度' },
  { value: 'thisYear', label: '今年' },
  { value: 'lastYear', label: '去年' },
  { value: 'currentUserOrg', label: '当前用户机构' },
  { value: 'currentUserDept', label: '当前用户科室' }
]
const sourceLabelMap: Record<string, string> = { static: '固定列表', orgTree: '组织机构树', datasetField: '数据集去重值', datasetColumns: '数据集两列' }
const sourceLabel = (s?: string) => (s ? sourceLabelMap[s] || s : '—')
const defaultLabel = (s: string) => defaultSources.find(x => x.value === s)?.label || s

function defaultApplies(source: string): boolean {
  const role = form.value.role
  if (role === 'time') return true
  // 日期区间类规则只能配在时间角色上；当前用户两类只能配在机构/科室上
  const isDateRange = !['fixed', 'currentUserOrg', 'currentUserDept', ''].includes(source)
  if (isDateRange) return false
  if (source === 'currentUserOrg' || source === 'currentUserDept') return role === 'org' || role === 'dept'
  return true
}

onMounted(async () => {
  await loadDefs()
})

async function loadDefs() {
  loading.value = true
  try {
    const res = await getParams()
    if (res.code === 0) defs.value = res.data || []
  } finally { loading.value = false }
}

async function loadDatasets() {
  if (datasets.value.length) return
  const res = await getDatasetList()
  if (res.code === 0) datasets.value = (res.data || []).map(d => ({ id: d.id, name: d.name }))
}

// ---------- 表单 ----------

const formVisible = ref(false)
const saving = ref(false)
const form = ref<{
  id?: number; isPreset?: boolean; code: string; name: string; role: string; controlType: string;
  required: boolean; multi: boolean; isEnabled: boolean; sortOrder: number;
  defaultSource: string; defaultValue: string;
  source: string; staticText: string; datasetId?: number; valueField: string; labelField: string; parentParam: string;
  remark: string
}>(blankForm())

function blankForm() {
  return {
    id: undefined as number | undefined, isPreset: false,
    code: '', name: '', role: 'custom', controlType: 'select',
    required: false, multi: false, isEnabled: true, sortOrder: 100,
    defaultSource: '', defaultValue: '',
    source: 'static', staticText: '', datasetId: undefined as number | undefined,
    valueField: '', labelField: '', parentParam: '',
    remark: ''
  }
}

/** 级联父参数候选：其他参数（排除自己） */
const cascadeCandidates = computed(() => defs.value.filter(p => p.code !== form.value.code && p.isEnabled))

function openForm(row?: ParamDef) {
  const f = blankForm()
  if (row) {
    f.id = row.id
    f.isPreset = row.isPreset
    f.code = row.code
    f.name = row.name
    f.role = row.role
    f.controlType = row.controlType
    f.required = row.required
    f.multi = row.multi
    f.isEnabled = row.isEnabled
    f.sortOrder = row.sortOrder
    f.defaultSource = row.defaultSource || ''
    f.defaultValue = row.defaultValue || ''
    f.source = row.options?.source || 'static'
    f.staticText = (row.options?.options || []).map(o => (o.label && o.label !== o.value) ? `${o.value}|${o.label}` : o.value).join('\n')
    f.datasetId = row.options?.datasetId
    f.valueField = row.options?.valueField || ''
    f.labelField = row.options?.labelField || ''
    f.parentParam = row.options?.parentParam || ''
    f.remark = row.remark || ''
  }
  form.value = f
  formVisible.value = true
}

/** 固定列表文本 → 选项数组（每行"取值|显示名"或只写取值） */
function parseStatic(text: string): { value: string; label?: string }[] {
  return text.split('\n').map(line => line.trim()).filter(Boolean).map(line => {
    const [value, label] = line.split('|').map(x => x.trim())
    return label ? { value, label } : { value }
  })
}

async function save() {
  const f = form.value
  if (!f.code.trim()) { ElMessage.warning('请填写参数编码'); return }
  if (!f.name.trim()) { ElMessage.warning('请填写参数名称'); return }

  const optionsConfig: Record<string, any> = { source: f.source }
  if (f.source === 'static') {
    optionsConfig.options = parseStatic(f.staticText)
    if (!optionsConfig.options.length) { ElMessage.warning('固定列表至少要有一行选项'); return }
  }
  if (f.source === 'datasetColumns' || f.source === 'datasetField') {
    optionsConfig.datasetId = f.datasetId
    optionsConfig.valueField = f.valueField.trim()
    if (f.source === 'datasetColumns' && f.labelField.trim()) optionsConfig.labelField = f.labelField.trim()
    if (f.parentParam) optionsConfig.parentParam = f.parentParam
    if (!f.datasetId) { ElMessage.warning('请选择值域数据集'); return }
    if (!f.valueField.trim()) { ElMessage.warning('请填写取值列'); return }
  }

  saving.value = true
  try {
    const payload = {
      code: f.code.trim(),
      name: f.name.trim(),
      role: f.role,
      controlType: f.controlType,
      required: f.required,
      multi: f.multi,
      defaultSource: f.defaultSource || null,
      defaultValue: f.defaultSource === 'fixed' ? f.defaultValue.trim() : null,
      optionsConfig: JSON.stringify(optionsConfig),
      sortOrder: f.sortOrder,
      isEnabled: f.isEnabled,
      remark: f.remark.trim() || null
    }
    const res = f.id ? await updateParam(f.id, payload) : await createParam(payload)
    if (res.code !== 0) { ElMessage.error(res.message || '保存失败'); return }
    ElMessage.success('已保存')
    formVisible.value = false
    await loadDefs()
  } finally { saving.value = false }
}

async function toggleEnabled(row: ParamDef) {
  const res = await updateParam(row.id, {
    code: row.code, name: row.name, role: row.role, controlType: row.controlType,
    required: row.required, multi: row.multi,
    defaultSource: row.defaultSource || null, defaultValue: row.defaultValue || null,
    optionsConfig: row.options ? JSON.stringify(row.options) : null,
    sortOrder: row.sortOrder, isEnabled: !row.isEnabled, remark: row.remark || null
  })
  if (res.code !== 0) { ElMessage.error(res.message || '操作失败'); return }
  await loadDefs()
}

async function removeParam(row: ParamDef) {
  await ElMessageBox.confirm(
    `删除参数「${row.name}」（${row.code}）吗？被面板/报表/门户引用的参数删不掉，会提示引用数量。`,
    '确认删除', { type: 'warning' }
  )
  const res = await deleteParam(row.id)
  if (res.code !== 0) { ElMessage.error(res.message || '删除失败'); return }
  ElMessage.success('已删除')
  await loadDefs()
}

// ---------- 对照表 ----------

const matrix = ref<FieldMatrixRow[]>([])
const matrixLoading = ref(false)
const savingDatasetId = ref(0)
/** 每行的本地改动：datasetId → { code: field } */
const edits = ref<Map<number, Record<string, string | null>>>(new Map())

const matrixCodes = computed(() => {
  const codes = new Set<string>()
  for (const row of matrix.value) for (const c of row.cells) codes.add(c.code)
  return [...codes]
})
const paramName = (code: string) => defs.value.find(p => p.code === code)?.name || code

async function switchToMatrix() {
  if (activeTab.value !== 'matrix') return
  matrixLoading.value = true
  edits.value = new Map()
  try {
    const [m, p] = await Promise.all([getFieldMatrix(), getParams()])
    if (m.code === 0) matrix.value = m.data || []
    if (p.code === 0) defs.value = p.data || []
  } finally { matrixLoading.value = false }
}
watch(activeTab, switchToMatrix)

function cellField(row: FieldMatrixRow, code: string): string | undefined {
  const edit = edits.value.get(row.datasetId)?.[code]
  if (edit !== undefined) return edit ?? undefined
  return row.cells.find(c => c.code === code)?.field || undefined
}
function cellAuto(row: FieldMatrixRow, code: string): string | undefined {
  return row.cells.find(c => c.code === code)?.auto || undefined
}
function setCell(row: FieldMatrixRow, code: string, field: string | undefined) {
  const map = edits.value.get(row.datasetId) || {}
  map[code] = field || null
  edits.value.set(row.datasetId, map)
}
function rowDirty(row: FieldMatrixRow): boolean {
  return edits.value.has(row.datasetId)
}

async function saveRow(row: FieldMatrixRow) {
  const editsFor = edits.value.get(row.datasetId) || {}
  savingDatasetId.value = row.datasetId
  try {
    const mappings = matrixCodes.value.map(code => ({
      code,
      field: code in editsFor ? editsFor[code] : row.cells.find(c => c.code === code)?.field || null
    }))
    const res = await saveFieldMatrix(row.datasetId, mappings)
    if (res.code !== 0) { ElMessage.error(res.message || '保存失败'); return }
    ElMessage.success(`「${row.datasetName}」的落点已保存`)
    edits.value.delete(row.datasetId)
    const fresh = await getFieldMatrix()
    if (fresh.code === 0) matrix.value = fresh.data || []
  } finally { savingDatasetId.value = 0 }
}
</script>

<style scoped>
.param-center { padding: 16px 20px; }
.pc-head { display: flex; align-items: center; justify-content: space-between; margin-bottom: 14px; }
.pc-head h2 { margin: 0; font-size: 20px; }
.pc-head-actions { display: flex; align-items: center; gap: 12px; }
.code { font-family: Consolas, monospace; color: #1d7dfa; }
.muted { color: #909399; }
.form-hint { font-size: 12px; color: #909399; line-height: 1.5; }
.cell-missing :deep(.el-input__wrapper) { box-shadow: 0 0 0 1px #f56c6c inset; }
.cell-missing :deep(.el-input__inner)::placeholder { color: #f56c6c; }
</style>
