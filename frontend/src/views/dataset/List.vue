<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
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
  permissionFields: { org: '', dept: '' } as PermissionFields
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
    permissionFields: { org: '', dept: '' }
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
        permissionFields: { org: res.data.permissionFields?.org || '', dept: res.data.permissionFields?.dept || '' }
      }
      loadParamSchema(res.data.paramSchema)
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
      permissionFields: { org: form.value.permissionFields.org || null, dept: form.value.permissionFields.dept || null }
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
        <el-form-item label="SQL语句" required>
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
.param-key { font-size: 12px; color: #606266; width: 110px; white-space: nowrap; }
.field-hint { font-size: 12px; color: #909399; margin: 0 0 8px 0; }
</style>

