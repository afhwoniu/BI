<script setup lang="ts">
import { ref, computed, onMounted, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Delete, Plus } from '@element-plus/icons-vue'
import { formatDateTime } from '@/utils/format'
import {
  getDatasetList,
  getDatasetDetail,
  createDataset,
  updateDataset,
  deleteDataset,
  previewDataset,
  syncDatasetFields,
  parseFieldFormat,
  serializeFieldFormat,
  type Dataset,
  type DatasetField,
  type ColumnInfo
} from '@/api/dataset'

/** 把 valueFormat JSON 物化为 row.fmt（表格可直接绑定），保存时序列化回 JSON */
function materializeFmt(row: DatasetField) {
  ;(row as any).fmt = parseFieldFormat(row)
}

/** 保存前把 row.fmt 序列化回 valueFormat */
function serializeAllFmt(fields: DatasetField[]) {
  for (const f of fields) {
    if ((f as any).fmt) f.valueFormat = serializeFieldFormat((f as any).fmt)
  }
}
import { getDatasourceList, type Datasource } from '@/api/datasource'
import { getJoinTables, getJoinColumns, joinPreview, joinRecommend, type JoinOutputInput, type JoinPreviewResult } from '@/api/dataset'
import PermissionFieldSelects, { type PermissionFields } from '@/components/permission/PermissionFieldSelects.vue'
import { useUserStore } from '@/stores/user'

const userStore = useUserStore()
const loading = ref(false)
const list = ref<Dataset[]>([])
const dialogVisible = ref(false)
const saving = ref(false)
const previewing = ref(false)
const datasourceList = ref<Datasource[]>([])
const previewColumns = ref<ColumnInfo[]>([])
const previewRows = ref<Record<string, any>[]>([])

const form = ref({
  id: 0,
  name: '',
  datasourceId: 0,
  sqlText: '',
  paramSchema: '',
  remark: '',
  fields: [] as DatasetField[],
  // 数据权限：哪个输出列是机构列 / 科室列
  permissionFields: { org: '', dept: '' } as PermissionFields,
  // 行级计算字段 JSON（阶段7）
  calcFields: '' as string
})

/** 参数字段映射（阶段5 参数统一）：存 param_schema，角色 → 字段；机构/科室/时间不填时服务端有默认 */
const paramSchemaRows = ref<Array<{ key: string; label: string; field?: string }>>([
  { key: 'time', label: '时间（time）' },
  { key: 'org', label: '机构（org）' },
  { key: 'dept', label: '科室（dept）' },
  { key: 'doctor', label: '医生（doctor）' },
  { key: 'patient', label: '患者（patient）' }
])

function loadParamSchema(json: string | undefined | null) {
  const map: Record<string, string> = {}
  try {
    const roles = JSON.parse(json || '{}')?.roles || []
    for (const r of roles) if (r?.key && r?.field) map[r.key] = r.field
  } catch { /* 坏格式当空 */ }
  for (const row of paramSchemaRows.value) row.field = map[row.key] || ''
}

function setParamField(key: string, field: string) {
  const row = paramSchemaRows.value.find(r => r.key === key)
  if (row) row.field = field || ''
  form.value.paramSchema = buildParamSchema()
}

function buildParamSchema(): string {
  const roles = paramSchemaRows.value
    .filter(r => r.field)
    .map(r => ({ key: r.key, field: r.field }))
  return roles.length > 0 ? JSON.stringify({ roles }) : ''
}

// ---------- 可视化建表（阶段8） ----------
const defineMode = ref<'sql' | 'join'>('sql')
const joinTables = ref<Array<{ name: string; comment?: string }>>([])
const joinMainTable = ref('')
const joinRelations = ref<Array<{ joinType: 'inner' | 'left'; leftTable: string; leftColumn: string; rightTable: string; rightColumn: string; recommend: Array<{ left: string; right: string }> }>>([])
const joinOutputs = ref<Record<string, string[]>>({})
const joinColumnsCache = ref<Map<string, Array<{ name: string; dataType: string }>>>(new Map())
const joinResult = ref<JoinPreviewResult | null>(null)
const joinBuilding = ref(false)

const joinTablesForOutputs = computed(() => {
  const list = [joinMainTable.value, ...joinRelations.value.map(r => r.rightTable)].filter(t => t)
  return [...new Set(list)]
})
const canBuildJoin = computed(() => joinMainTable.value && joinTablesForOutputs.value.some(t => (joinOutputs.value[t] ?? []).length > 0))

// 进入可视化建表（或换了数据源）时加载表清单
watch([defineMode, () => form.value.datasourceId], async ([mode, dsId]) => {
  joinTables.value = []
  joinMainTable.value = ''
  joinRelations.value = []
  joinOutputs.value = {}
  joinResult.value = null
  joinColumnsCache.value = new Map()
  if (mode === 'join' && dsId) {
    try {
      const res = await getJoinTables(dsId)
      if (res.code === 0) joinTables.value = res.data || []
    } catch (e) {
      console.warn('加载表清单失败', e)
    }
  }
})

async function onJoinMainChange(table: string) {
  joinRelations.value = []
  joinOutputs.value = table ? { [table]: (await joinColumnsOfAsync(table)).map(c => c.name) } : {}
}

function addJoinRelation() {
  joinRelations.value.push({ joinType: 'left', leftTable: joinMainTable.value, leftColumn: '', rightTable: '', rightColumn: '', recommend: [] })
}

async function onJoinRelTableChange(rel: { joinType: 'inner' | 'left'; leftTable: string; leftColumn: string; rightTable: string; rightColumn: string; recommend: Array<{ left: string; right: string }> }) {
  rel.leftColumn = ''
  rel.rightColumn = ''
  rel.recommend = []
  if (!rel.rightTable) return
  const leftCols = await joinColumnsOfAsync(rel.leftTable)
  const rightCols = await joinColumnsOfAsync(rel.rightTable)
  rel.recommend = joinRecommend(leftCols.map(c => c.name), rightCols.map(c => c.name))
  if (rel.recommend.length === 1) {
    rel.leftColumn = rel.recommend[0].left
    rel.rightColumn = rel.recommend[0].right
  }
  // 新表的输出列默认全选
  if (!joinOutputs.value[rel.rightTable]) joinOutputs.value[rel.rightTable] = rightCols.map(c => c.name)
}

function applyRecommend(rel: { leftColumn: string; rightColumn: string }, r0: { left: string; right: string }) {
  rel.leftColumn = r0.left
  rel.rightColumn = r0.right
}

function joinColumnsOf(table: string) {
  return joinColumnsCache.value.get(table) ?? []
}

async function joinColumnsOfAsync(table: string): Promise<Array<{ name: string; dataType: string }>> {
  if (joinColumnsCache.value.has(table)) return joinColumnsCache.value.get(table)!
  const res = await getJoinColumns(form.value.datasourceId, table)
  const cols = res.code === 0 ? (res.data || []) : []
  joinColumnsCache.value.set(table, cols)
  return cols
}

async function buildJoin() {
  if (!form.value.datasourceId) {
    ElMessage.warning('请先选择数据源')
    return
  }
  joinBuilding.value = true
  try {
    const outputs: JoinOutputInput[] = []
    for (const t of joinTablesForOutputs.value) {
      for (const c of joinOutputs.value[t] ?? []) outputs.push({ table: t, column: c })
    }
    const res = await joinPreview(form.value.datasourceId, {
      tables: joinTablesForOutputs.value,
      relations: joinRelations.value.map(r => ({ joinType: r.joinType, leftTable: r.leftTable, leftColumn: r.leftColumn, rightTable: r.rightTable, rightColumn: r.rightColumn })),
      outputs
    })
    if (res.code === 0 && res.data) {
      joinResult.value = res.data
      // 生成成功即填入 sqlText（预览数据/保存都用它）；可视化区保留可继续调整
      form.value.sqlText = res.data.sql
    } else {
      ElMessage.error(res.message || '关联配置不完整')
    }
  } finally {
    joinBuilding.value = false
  }
}

function useJoinSql() {
  if (!joinResult.value?.sql) return
  form.value.sqlText = joinResult.value.sql
  defineMode.value = 'sql'
  ElMessage.success('已把关联 SQL 填入定义，可直接保存数据集')
}

// ---------- 计算字段（阶段7） ----------
interface CalcRow { name: string; expr: string }
const calcRows = ref<CalcRow[]>([])

function loadCalcRows(json: string | undefined | null) {
  let rows: CalcRow[] = []
  try { rows = JSON.parse(json || '[]') || [] } catch { /* 坏格式当空 */ }
  calcRows.value = rows.map(r => ({ name: r?.name || '', expr: r?.expr || '' }))
}

function syncCalcFields() {
  const rows = calcRows.value.filter(r => r.name.trim() && r.expr.trim())
  form.value.calcFields = rows.length > 0 ? JSON.stringify(rows) : ''
}

function addCalcRow(template?: string) {
  const text = sqlTextOf()
  if (template === '金额') {
    calcRows.value.push({ name: '金额', expr: 'unit_price * quantity' })
  } else if (template === '年龄段') {
    calcRows.value.push({ name: '年龄段', expr: "CASE WHEN age < 18 THEN '未成年' WHEN age < 45 THEN '青年' WHEN age < 60 THEN '中年' ELSE '老年' END" })
  } else if (template === '月份') {
    calcRows.value.push({ name: '月份', expr: 'SUBSTRING(charge_time, 1, 7)' })
  } else {
    calcRows.value.push({ name: '', expr: '' })
  }
  syncCalcFields()
  void text
}

function removeCalcRow(i: number) {
  calcRows.value.splice(i, 1)
  syncCalcFields()
}

function sqlTextOf(): string {
  return form.value.sqlText || ''
}

onMounted(async () => {
  await loadDatasources()
  await loadList()
})

async function loadDatasources() {
  try {
    const res = await getDatasourceList()
    if (res.code === 0) {
      datasourceList.value = res.data?.filter((d: Datasource) => d.isEnabled) || []
    }
  } catch (e) {
    console.error(e)
  }
}

async function loadList() {
  loading.value = true
  try {
    const res = await getDatasetList()
    if (res.code === 0) {
      list.value = res.data || []
    }
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

function showAdd() {
  form.value = {
    id: 0, name: '', datasourceId: 0, sqlText: '', paramSchema: '', remark: '', fields: [],
    permissionFields: { org: '', dept: '' },
    calcFields: ''
  }
  previewColumns.value = []
  previewRows.value = []
  dialogVisible.value = true
}

async function handleEdit(row: Dataset) {
  try {
    const res = await getDatasetDetail(row.id)
    if (res.code === 0 && res.data) {
      const fields = res.data.fields || []
      fields.forEach(materializeFmt)
      form.value = {
        id: res.data.id,
        name: res.data.name,
        datasourceId: res.data.datasourceId,
        sqlText: res.data.sqlText,
        paramSchema: res.data.paramSchema || '',
        remark: res.data.remark || '',
        fields,
        permissionFields: { org: res.data.permissionFields?.org || '', dept: res.data.permissionFields?.dept || '' },
        calcFields: res.data.calcFields || ''
      }
      loadParamSchema(res.data.paramSchema)
      loadCalcRows(res.data.calcFields)
      previewColumns.value = []
      previewRows.value = []
      dialogVisible.value = true
    }
  } catch (e) {
    console.error(e)
  }
}

async function handleDelete(row: Dataset) {
  await ElMessageBox.confirm('确定删除该数据集吗？', '提示')
  try {
    const res = await deleteDataset(row.id)
    if (res.code === 0) {
      ElMessage.success('删除成功')
      loadList()
    } else {
      ElMessage.error(res.message || '删除失败')
    }
  } catch (e) {
    console.error(e)
  }
}

async function handlePreview() {
  if (!form.value.datasourceId || !form.value.sqlText) {
    ElMessage.warning('请选择数据源并输入SQL')
    return
  }
  previewing.value = true
  try {
    const res = await previewDataset({
      datasourceId: form.value.datasourceId,
      sqlText: form.value.sqlText,
      maxRows: 50,
      // 受数据范围限制的账号预览时按声明的机构/科室列过滤
      permissionFields: { org: form.value.permissionFields.org || undefined, dept: form.value.permissionFields.dept || undefined }
    })
    if (res.code === 0 && res.data) {
      previewColumns.value = res.data.columns
      previewRows.value = res.data.rows
      // 注意：预览只看数据，不再覆盖字段表（字段由"保存后自动同步"维护，人工设置不丢失）
      ElMessage.success(`预览成功，共${res.data.totalRows}行`)
    } else {
      ElMessage.error(res.message || '预览失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    previewing.value = false
  }
}

// 按真实输出列同步字段（保留人工设置的别名/角色/聚合）；reinfer=true 为"重新识别"，角色/默认聚合也重置
async function doSyncFields(datasetId: number, reinfer = false) {
  const res = await syncDatasetFields(datasetId, reinfer)
  if (res.code === 0) {
    form.value.fields = res.data || []
    form.value.fields.forEach(materializeFmt)
    // 旧版后端不认识 reinfer 参数：返回消息里没有"重置角色"就说明并没有真正重新识别
    if (reinfer && !/重置角色/.test(res.message || '')) {
      ElMessage.info('后端仍是旧版本，重启后端后才能按新规则重新识别')
    } else {
      ElMessage.success(res.message || '字段同步完成')
    }
  } else {
    ElMessage.error(res.message || '字段同步失败')
  }
}

const reinferring = ref(false)

// 重新识别：全部字段的角色/默认聚合按当前规则重置（中文名、格式、说明保留），用于修正旧规则识别错的角色
async function handleReinfer() {
  if (!form.value.id) return
  try {
    await ElMessageBox.confirm('将按当前识别规则重置全部字段的角色和默认聚合（中文名、格式、说明保留），表格里未保存的修改会丢失。继续？', '重新识别', { type: 'warning' })
  } catch {
    return
  }
  reinferring.value = true
  try {
    await doSyncFields(form.value.id, true)
  } finally {
    reinferring.value = false
  }
}

async function handleSave() {
  if (!form.value.name || !form.value.datasourceId || !form.value.sqlText) {
    ElMessage.warning('请填写名称、选择数据源并输入SQL')
    return
  }
  saving.value = true
  try {
    serializeAllFmt(form.value.fields) // 表格编辑的 fmt 物化字段序列化回 valueFormat
    const payload = {
      name: form.value.name,
      datasourceId: form.value.datasourceId,
      sqlText: form.value.sqlText,
      paramSchema: form.value.paramSchema || undefined,
      remark: form.value.remark || undefined,
      fields: form.value.fields,
      permissionFields: { org: form.value.permissionFields.org || null, dept: form.value.permissionFields.dept || null },
      calcFields: form.value.calcFields || null
    }
    if (form.value.id) {
      const res = await updateDataset(form.value.id, payload)
      if (res.code === 0) {
        // 保存后按真实输出列同步字段（人工设置的别名/角色/聚合由后端保留）
        await doSyncFields(form.value.id)
        dialogVisible.value = false
        loadList()
      } else {
        ElMessage.error(res.message || '保存失败')
      }
    } else {
      const res = await createDataset(payload)
      if (res.code === 0) {
        const newId = res.data as number
        // 新建后立即同步字段，自动生成字段表
        await doSyncFields(newId)
        dialogVisible.value = false
        loadList()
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
</script>

<template>
  <div class="page-container">
    <el-card>
      <template #header>
        <div class="card-header">
          <span>数据集管理</span>
          <el-button v-if="userStore.can('dataset.design')" type="primary" @click="showAdd">新建数据集</el-button>
        </div>
      </template>
      <el-table :data="list" v-loading="loading" stripe>
        <el-table-column prop="name" label="名称" />
        <el-table-column prop="datasourceName" label="所属数据源" />
        <el-table-column prop="remark" label="备注" />
        <el-table-column prop="createdAt" label="创建时间" width="180">
          <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
        </el-table-column>
        <el-table-column v-if="userStore.can('dataset.design')" label="操作" width="150" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" @click="handleEdit(row)">编辑</el-button>
            <el-button link type="danger" @click="handleDelete(row)">删除</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-dialog v-model="dialogVisible" :title="form.id ? '编辑数据集' : '新建数据集'" width="900px" top="5vh">
      <el-form :model="form" label-width="100px">
        <el-row :gutter="20">
          <el-col :span="12">
            <el-form-item label="名称" required>
              <el-input v-model="form.name" placeholder="数据集名称" />
            </el-form-item>
          </el-col>
          <el-col :span="12">
            <el-form-item label="数据源" required>
              <el-select v-model="form.datasourceId" placeholder="选择数据源" style="width: 100%">
                <el-option v-for="ds in datasourceList" :key="ds.id" :label="ds.name" :value="ds.id" />
              </el-select>
            </el-form-item>
          </el-col>
        </el-row>
        <el-form-item label="定义方式">
          <el-radio-group v-model="defineMode">
            <el-radio-button value="sql">编写 SQL</el-radio-button>
            <el-radio-button value="join">可视化建表（表关联）</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item v-if="defineMode === 'join'" label="表关联">
          <div class="join-box" v-loading="joinBuilding">
            <div class="join-section">
              <span class="join-label">主表</span>
              <el-select v-model="joinMainTable" size="small" filterable placeholder="选择主表" style="width: 260px" @change="onJoinMainChange">
                <el-option v-for="t in joinTables" :key="t.name" :label="t.name" :value="t.name" />
              </el-select>
            </div>

            <div v-for="(rel, i) in joinRelations" :key="i" class="join-section">
              <span class="join-label">关联 {{ i + 1 }}</span>
              <div class="join-row">
                <el-select v-model="rel.joinType" size="small" style="width: 90px">
                  <el-option label="LEFT" value="left" />
                  <el-option label="INNER" value="inner" />
                </el-select>
                <el-select v-model="rel.rightTable" size="small" filterable placeholder="关联表" style="width: 180px" @change="onJoinRelTableChange(rel)">
                  <el-option v-for="t in joinTables" :key="t.name" :label="t.name" :value="t.name" />
                </el-select>
                <el-select v-model="rel.leftColumn" size="small" filterable placeholder="本方列" style="width: 150px">
                  <el-option v-for="c in joinColumnsOf(rel.leftTable)" :key="c.name" :label="c.name" :value="c.name" />
                </el-select>
                <span class="join-eq">=</span>
                <el-select v-model="rel.rightColumn" size="small" filterable placeholder="对方列" style="width: 150px">
                  <el-option v-for="c in joinColumnsOf(rel.rightTable)" :key="c.name" :label="c.name" :value="c.name" />
                </el-select>
                <el-icon class="calc-rm" @click="joinRelations.splice(i, 1)"><Delete /></el-icon>
              </div>
              <div v-if="rel.recommend.length" class="join-recommend">
                推荐关联：
                <el-tag v-for="r0 in rel.recommend" :key="r0.left + '=' + r0.right" size="small" class="join-rec-tag"
                        @click="applyRecommend(rel, r0)">{{ r0.left }} = {{ r0.right }}</el-tag>
              </div>
            </div>
            <el-button v-if="joinMainTable" size="small" :icon="Plus" @click="addJoinRelation">添加关联表</el-button>

            <div v-if="joinTablesForOutputs.length > 0" class="join-section">
              <span class="join-label">输出列</span>
              <div v-for="t in joinTablesForOutputs" :key="t" class="join-output-group">
                <div class="join-output-title">{{ t }}</div>
                <el-checkbox-group v-model="joinOutputs[t]" class="join-output-cols">
                  <el-checkbox v-for="c in joinColumnsOf(t)" :key="c.name" :value="c.name" size="small">{{ c.name }}</el-checkbox>
                </el-checkbox-group>
              </div>
            </div>

            <div class="join-actions">
              <el-button type="primary" size="small" :loading="joinBuilding" :disabled="!canBuildJoin" @click="buildJoin">生成并预览</el-button>
              <el-button v-if="joinResult" size="small" type="success" @click="useJoinSql">使用此 SQL（{{ joinResult.totalRows }} 行样例）</el-button>
            </div>
            <el-alert v-for="(w, i) in joinResult?.warnings || []" :key="i" type="warning" :closable="false" style="margin-top:6px" :title="w" />
            <el-input v-if="joinResult" :model-value="joinResult.sql" type="textarea" :rows="3" readonly style="margin-top:6px;font-family:monospace" />
            <div v-if="joinResult && joinResult.rows.length > 0" class="join-preview">
              <table class="join-preview-table">
                <thead><tr><th v-for="c in joinResult.columns" :key="c">{{ c }}</th></tr></thead>
                <tbody>
                  <tr v-for="(row, ri) in joinResult.rows.slice(0, 8)" :key="ri">
                    <td v-for="c in joinResult.columns" :key="c">{{ row[c] }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
          </div>
        </el-form-item>
        <el-form-item v-else label="SQL语句" required>
          <el-input v-model="form.sqlText" type="textarea" :rows="6" placeholder="SELECT * FROM ..." />
          <div style="margin-top: 8px;">
            <el-button size="small" :loading="previewing" @click="handlePreview">预览数据</el-button>
          </div>
        </el-form-item>
        <el-form-item label="备注">
          <el-input v-model="form.remark" placeholder="备注说明" />
        </el-form-item>
        <el-form-item label="数据权限">
          <PermissionFieldSelects v-model="form.permissionFields" :fields="form.fields" />
        </el-form-item>
        <el-form-item label="参数字段">
          <div class="param-schema-box">
            <p class="field-hint" style="margin-top:0">
              面板/报表筛选器的参数按这里的映射落到字段上；不填也有默认：机构/科室用上面的权限列，时间用第一个"日期"角色字段。
              适合给医生、患者这类自定义参数指定字段。
            </p>
            <div v-for="entry in paramSchemaRows" :key="entry.key" class="param-schema-row">
              <span class="param-key">{{ entry.label }}</span>
              <el-select
                :model-value="entry.field"
                size="small"
                clearable
                filterable
                placeholder="自动"
                style="width: 220px"
                @update:model-value="(v: string) => setParamField(entry.key, v)"
              >
                <el-option v-for="f in form.fields" :key="f.id || f.fieldName" :label="f.fieldAlias || f.fieldName" :value="f.fieldName" />
              </el-select>
            </div>
          </div>
        </el-form-item>
        <el-form-item label="计算字段">
          <div class="calc-box">
            <p class="field-hint" style="margin-top:0">
              对同一行的字段做四则、分段（CASE WHEN）、拼接、日期提取，作为一个输出列供图表/筛选使用。
              表达式按数据源方言书写并直接进 SQL（保存时服务端试运行校验）；名称不与输出列重名。
            </p>
            <div v-for="(cf, i) in calcRows" :key="i" class="calc-row">
              <el-input v-model="cf.name" size="small" placeholder="字段名（如 年龄段）" style="width: 180px" @input="syncCalcFields" />
              <el-input
                v-model="cf.expr"
                size="small"
                type="textarea"
                :rows="1"
                placeholder="表达式，如 CASE WHEN unit_price * quantity > 100 THEN '高' ELSE '低' END"
                style="flex: 1"
                @input="syncCalcFields"
              />
              <el-icon class="calc-rm" @click="removeCalcRow(i)"><Delete /></el-icon>
            </div>
            <div class="calc-actions">
              <el-button size="small" :icon="Plus" @click="addCalcRow()">添加计算字段</el-button>
              <el-dropdown @command="(t: string) => addCalcRow(t)">
                <el-button size="small">常用模板</el-button>
                <template #dropdown>
                  <el-dropdown-menu>
                    <el-dropdown-item command="金额">金额 = 单价 × 数量</el-dropdown-item>
                    <el-dropdown-item command="年龄段">年龄段分段（有年龄列时）</el-dropdown-item>
                    <el-dropdown-item command="月份">日期截取年月</el-dropdown-item>
                  </el-dropdown-menu>
                </template>
              </el-dropdown>
            </div>
          </div>
        </el-form-item>
      </el-form>

      <!-- 字段列表 - 可编辑：别名/角色/聚合/格式/说明 -->
      <div v-if="form.fields.length > 0" style="margin-top: 16px;">
        <div class="field-head">
          <h4>字段列表（语义层）</h4>
          <el-button v-if="form.id" link type="primary" size="small" :loading="reinferring" @click="handleReinfer">重新识别</el-button>
        </div>
        <p class="field-hint">角色与中文名由保存时自动推断（取底层列注释），可在此调整；人工设置在字段同步时保留。</p>
        <el-table :data="form.fields" size="small" max-height="360">
          <el-table-column prop="fieldName" label="字段名" width="160" show-overflow-tooltip />
          <el-table-column label="显示名" min-width="140">
            <template #default="{ row }">
              <el-input v-model="row.fieldAlias" size="small" placeholder="中文名" />
            </template>
          </el-table-column>
          <el-table-column label="角色" width="110">
            <template #default="{ row }">
              <el-select v-model="row.role" size="small">
                <el-option label="维度" value="dim" />
                <el-option label="度量" value="measure" />
                <el-option label="日期" value="date" />
              </el-select>
            </template>
          </el-table-column>
          <el-table-column label="默认聚合" width="120">
            <template #default="{ row }">
              <el-select v-if="row.role === 'measure'" v-model="row.aggType" size="small">
                <el-option label="求和" value="sum" />
                <el-option label="计数" value="count" />
                <el-option label="去重计数" value="count_distinct" />
                <el-option label="平均" value="avg" />
                <el-option label="最大" value="max" />
                <el-option label="最小" value="min" />
              </el-select>
              <span v-else style="color:#c0c4cc">-</span>
            </template>
          </el-table-column>
          <el-table-column label="小数位" width="90">
            <template #default="{ row }">
              <el-input-number v-if="row.role === 'measure' && row.fmt" v-model="row.fmt.decimals" size="small" :min="0" :max="4"
                               controls-position="right" style="width:70px" />
              <span v-else style="color:#c0c4cc">-</span>
            </template>
          </el-table-column>
          <el-table-column label="说明" min-width="150">
            <template #default="{ row }">
              <el-input v-model="row.description" size="small" placeholder="业务口径" />
            </template>
          </el-table-column>
        </el-table>
      </div>

      <!-- 预览数据 -->
      <div v-if="previewRows.length > 0" style="margin-top: 16px;">
        <h4>数据预览 (前50行)</h4>
        <el-table :data="previewRows" size="small" max-height="200">
          <el-table-column v-for="col in previewColumns" :key="col.name" :prop="col.name" :label="col.name" min-width="100" />
        </el-table>
      </div>

      <template #footer>
        <el-button @click="dialogVisible = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; }
h4 { margin: 0 0 8px 0; font-size: 14px; color: #606266; }
.field-head { display: flex; justify-content: space-between; align-items: center; }
.param-schema-box { width: 100%; }
.param-schema-row { display: flex; align-items: center; gap: 10px; margin-bottom: 4px; }
.calc-box { width: 100%; }
.calc-row { display: flex; align-items: flex-start; gap: 8px; margin-bottom: 6px; }
.calc-row .calc-rm { margin-top: 6px; cursor: pointer; color: #909399; }
.calc-row .calc-rm:hover { color: #f56c6c; }
.calc-actions { display: flex; gap: 8px; margin-top: 4px; }
.join-box { width: 100%; border: 1px solid #ebeef5; border-radius: 6px; padding: 10px; }
.join-section { margin-bottom: 10px; }
.join-label { display: inline-block; width: 70px; font-size: 13px; color: #606266; }
.join-row { display: flex; align-items: center; gap: 8px; }
.join-eq { color: #909399; }
.join-recommend { margin-top: 6px; font-size: 12px; color: #909399; }
.join-rec-tag { cursor: pointer; margin-right: 4px; }
.join-output-group { margin-bottom: 6px; }
.join-output-title { font-size: 12px; color: #909399; margin-bottom: 2px; }
.join-output-cols { display: flex; flex-wrap: wrap; }
.join-actions { display: flex; gap: 8px; margin-top: 8px; }
.join-preview { margin-top: 8px; overflow: auto; max-height: 220px; border: 1px solid #ebeef5; border-radius: 4px; }
.join-preview-table { border-collapse: collapse; font-size: 12px; min-width: 100%; }
.join-preview-table th, .join-preview-table td { border: 1px solid #ebeef5; padding: 4px 8px; white-space: nowrap; }
.param-key { font-size: 12px; color: #606266; width: 110px; white-space: nowrap; }
.field-hint { font-size: 12px; color: #909399; margin: 0 0 8px 0; }
</style>

