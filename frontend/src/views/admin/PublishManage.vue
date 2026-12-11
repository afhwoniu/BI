<template>
  <div class="publish-manage">
    <div class="page-header">
      <h2>发布管理</h2>
      <el-button type="primary" @click="handleCreate">
        <el-icon><Plus /></el-icon>新建发布
      </el-button>
    </div>

    <el-table :data="list" v-loading="loading" stripe>
      <el-table-column prop="id" label="ID" width="70" />
      <el-table-column prop="title" label="标题" min-width="150" show-overflow-tooltip />
      <el-table-column label="关联对象" min-width="160" show-overflow-tooltip>
        <template #default="{ row }">
          <el-tag :type="getTypeTag(row.objectType)" size="small" style="margin-right: 6px">{{ getTypeText(row.objectType) }}</el-tag>
          <span>{{ objectNameOf(row.objectType, row.objectId) }}</span>
        </template>
      </el-table-column>
      <el-table-column label="挂在门户菜单" min-width="130" show-overflow-tooltip>
        <template #default="{ row }">
          <span v-if="row.menuNames">{{ row.menuNames }}</span>
          <span v-else class="menu-none">—</span>
        </template>
      </el-table-column>
      <el-table-column prop="accessScope" label="访问范围" width="150">
        <template #default="{ row }">
          <div class="scope-cell">
            <el-tag :type="getScopeTag(row.accessScope)" size="small">{{ getScopeText(row.accessScope) }}</el-tag>
            <el-tag v-if="row.hasPassword" size="small" type="info" effect="plain">密码</el-tag>
          </div>
          <div v-if="row.accessScope === 'role'" class="role-hint" :title="roleNamesOf(row.allowedRoles)">
            {{ roleNamesOf(row.allowedRoles) }}
          </div>
        </template>
      </el-table-column>
      <el-table-column prop="viewCount" label="访问次数" width="90" align="center" />
      <el-table-column prop="isEnabled" label="状态" width="76">
        <template #default="{ row }">
          <el-switch v-model="row.isEnabled" @change="handleToggle(row)" />
        </template>
      </el-table-column>
      <el-table-column label="访问链接" min-width="260">
        <template #default="{ row }">
          <div v-if="row.accessToken" class="link-actions">
            <el-button size="small" plain @click="copyUrl(getPortalUrl(row.accessToken), '门户链接')">复制门户链接</el-button>
            <el-button v-if="row.objectType === 'panel'" size="small" type="warning" plain @click="copyUrl(getScreenUrl(row.accessToken), '大屏链接')">
              复制大屏链接
            </el-button>
            <el-button link type="primary" size="small" @click="openUrl(getPortalUrl(row.accessToken))">打开</el-button>
          </div>
        </template>
      </el-table-column>
      <el-table-column label="操作" width="120" fixed="right">
        <template #default="{ row }">
          <el-button type="primary" link @click="handleEdit(row)">编辑</el-button>
          <el-button type="danger" link @click="handleDelete(row)">删除</el-button>
        </template>
      </el-table-column>
    </el-table>

    <!-- 新建 / 编辑弹窗 -->
    <el-dialog v-model="dialogVisible" :title="editingId ? '编辑发布' : '新建发布'" width="540px">
      <el-form :model="form" label-width="88px">
        <el-form-item label="类型" required>
          <el-select v-model="form.objectType" :disabled="!!editingId" style="width: 100%;" @change="onTypeChange">
            <el-option label="面板" value="panel" />
            <el-option label="报表" value="report" />
            <el-option label="图表" value="chart" />
          </el-select>
        </el-form-item>
        <el-form-item label="发布对象" required>
          <el-select
            v-model="form.objectId"
            :disabled="!!editingId"
            filterable
            placeholder="请选择要发布的对象"
            style="width: 100%;"
            @change="onObjectSelect"
          >
            <el-option
              v-for="opt in currentObjectOptions"
              :key="opt.id"
              :label="`${opt.name} (#${opt.id})`"
              :value="opt.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="发布标题" required>
          <el-input v-model="form.title" placeholder="展示在门户或大屏的标题" />
        </el-form-item>
        <el-form-item label="访问范围" required>
          <el-radio-group v-model="form.accessScope">
            <el-radio value="private">私有（仅自己）</el-radio>
            <el-radio value="role">指定角色</el-radio>
            <el-radio value="public">公开（免登录）</el-radio>
          </el-radio-group>
        </el-form-item>

        <!-- 公开范围安全风险提示 -->
        <el-form-item v-if="form.accessScope === 'public'">
          <el-alert
            type="warning"
            show-icon
            :closable="false"
            title="公开链接支持匿名访问且不做行级数据权限过滤"
            description="适合 7×24 挂电视的汇总大屏或全院公开看板；严禁将包含患者姓名、证件号、联系方式等敏感信息的明细面板或图表设为公开。"
          />
        </el-form-item>

        <!-- 角色多选 -->
        <el-form-item v-if="form.accessScope === 'role'" label="允许角色" required>
          <el-select v-model="form.roleIds" multiple filterable placeholder="选择允许访问的角色" style="width: 100%;">
            <el-option v-for="r in roles" :key="r.id" :label="r.roleName" :value="r.id" />
          </el-select>
        </el-form-item>

        <el-form-item label="访问密码">
          <el-input
            v-model="form.accessPassword"
            type="password"
            show-password
            :disabled="form.clearPassword"
            :placeholder="editingHasPassword ? '已设密码，留空则保持原密码不变' : '可选，留空则无需密码'"
          />
          <el-checkbox v-if="editingHasPassword" v-model="form.clearPassword" style="margin-top: 4px">
            清除现有访问密码
          </el-checkbox>
        </el-form-item>
        <el-form-item label="过期时间">
          <el-date-picker v-model="form.expireAt" type="datetime" placeholder="可选，留空永久有效" style="width: 100%;" />
        </el-form-item>
        <el-form-item label="备注">
          <el-input v-model="form.remark" type="textarea" :rows="2" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="dialogVisible = false">取消</el-button>
        <el-button type="primary" @click="handleSave" :loading="saving">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus } from '@element-plus/icons-vue'
import { getPublishList, createPublish, updatePublish, deletePublish, togglePublish, type PublishItem } from '@/api/menu'
import { getPanelList } from '@/api/panel'
import { getReportList } from '@/api/report'
import { getChartList } from '@/api/chart'
import { getRoleList, type RoleItem } from '@/api/system'

interface SimpleObject { id: number; name: string }

const loading = ref(false)
const saving = ref(false)
const list = ref<PublishItem[]>([])
const dialogVisible = ref(false)
const editingId = ref<number | null>(null)
const editingHasPassword = ref(false)

const panels = ref<SimpleObject[]>([])
const reports = ref<SimpleObject[]>([])
const charts = ref<SimpleObject[]>([])
const roles = ref<RoleItem[]>([])

const form = ref({
  title: '',
  objectType: 'panel',
  objectId: undefined as number | undefined,
  accessScope: 'private',
  roleIds: [] as number[],
  accessPassword: '',
  clearPassword: false,
  expireAt: '',
  remark: ''
})

const currentObjectOptions = computed<SimpleObject[]>(() => {
  if (form.value.objectType === 'panel') return panels.value
  if (form.value.objectType === 'report') return reports.value
  return charts.value
})

onMounted(() => {
  loadList()
  loadRefs()
})

async function loadList() {
  loading.value = true
  try {
    const res = await getPublishList()
    list.value = res.data || []
  } finally {
    loading.value = false
  }
}

async function loadRefs() {
  await Promise.all([
    getPanelList().then(r => { if (r.code === 0) panels.value = (r.data || []).map(x => ({ id: x.id, name: x.name })) }).catch(() => {}),
    getReportList().then(r => { if (r.code === 0) reports.value = (r.data || []).map(x => ({ id: x.id, name: x.name })) }).catch(() => {}),
    getChartList().then(r => { if (r.code === 0) charts.value = (r.data || []).map(x => ({ id: x.id, name: x.name })) }).catch(() => {}),
    getRoleList(false).then(r => { if (r.code === 0) roles.value = r.data || [] }).catch(() => {})
  ])
}

function objectNameOf(type: string, id: number): string {
  const pool = type === 'panel' ? panels.value : type === 'report' ? reports.value : charts.value
  return pool.find(x => x.id === id)?.name || `#${id}`
}

function parseRoleIds(raw?: string | null): number[] {
  if (!raw) return []
  try {
    const arr = JSON.parse(raw)
    return Array.isArray(arr) ? arr.map(Number).filter(n => Number.isFinite(n) && n > 0) : []
  } catch {
    return []
  }
}

function roleNamesOf(raw?: string | null): string {
  const ids = parseRoleIds(raw)
  if (ids.length === 0) return '未指定角色'
  return ids.map(id => roles.value.find(r => r.id === id)?.roleName || `角色#${id}`).join('、')
}

function onTypeChange() {
  if (!editingId.value) form.value.objectId = undefined
}

function onObjectSelect(id: number) {
  if (!editingId.value && !form.value.title.trim()) {
    const opt = currentObjectOptions.value.find(x => x.id === id)
    if (opt) form.value.title = opt.name
  }
}

function handleCreate() {
  editingId.value = null
  editingHasPassword.value = false
  form.value = {
    title: '',
    objectType: 'panel',
    objectId: undefined,
    accessScope: 'private',
    roleIds: [],
    accessPassword: '',
    clearPassword: false,
    expireAt: '',
    remark: ''
  }
  dialogVisible.value = true
}

function handleEdit(row: PublishItem) {
  editingId.value = row.id
  editingHasPassword.value = !!row.hasPassword
  form.value = {
    title: row.title,
    objectType: row.objectType,
    objectId: row.objectId,
    accessScope: row.accessScope || 'private',
    roleIds: parseRoleIds(row.allowedRoles),
    accessPassword: '',
    clearPassword: false,
    expireAt: row.expireAt || '',
    remark: row.remark || ''
  }
  dialogVisible.value = true
}

async function handleSave() {
  if (!form.value.title.trim() || !form.value.objectId) {
    ElMessage.warning('请选择发布对象并填写标题')
    return
  }
  if (form.value.accessScope === 'role' && form.value.roleIds.length === 0) {
    ElMessage.warning('访问范围为“指定角色”时请至少选择一个角色')
    return
  }
  saving.value = true
  try {
    const payload = {
      title: form.value.title.trim(),
      objectType: form.value.objectType,
      objectId: form.value.objectId,
      accessScope: form.value.accessScope,
      allowedRoles: form.value.accessScope === 'role' ? JSON.stringify(form.value.roleIds) : undefined,
      accessPassword: form.value.clearPassword ? undefined : (form.value.accessPassword.trim() || undefined),
      clearPassword: form.value.clearPassword || undefined,
      expireAt: form.value.expireAt || undefined,
      remark: form.value.remark || undefined
    }
    if (editingId.value) {
      await updatePublish(editingId.value, payload)
      ElMessage.success('更新成功')
    } else {
      await createPublish(payload)
      ElMessage.success('发布成功')
    }
    dialogVisible.value = false
    await loadList()
  } finally {
    saving.value = false
  }
}

async function handleDelete(row: PublishItem) {
  await ElMessageBox.confirm('确定取消发布吗？关联链接将立即失效。', '确认', { type: 'warning' })
  await deletePublish(row.id)
  ElMessage.success('已取消发布')
  await loadList()
}

async function handleToggle(row: PublishItem) {
  await togglePublish(row.id)
}

function getPortalUrl(token: string) {
  return `${location.origin}/portal/view/${token}`
}

function getScreenUrl(token: string) {
  return `${location.origin}/screen/t/${token}`
}

async function copyUrl(url: string, label: string) {
  try {
    await navigator.clipboard.writeText(url)
    ElMessage.success(`${label}已复制`)
  } catch {
    ElMessage.info(`请手动复制：${url}`)
  }
}

function openUrl(url: string) {
  window.open(url, '_blank')
}

function getTypeTag(t: string) { return t === 'report' ? 'primary' : t === 'panel' ? 'success' : 'warning' }
function getTypeText(t: string) { return t === 'report' ? '报表' : t === 'panel' ? '面板' : '图表' }
function getScopeTag(s: string) { return s === 'public' ? 'danger' : s === 'private' ? 'info' : 'warning' }
function getScopeText(s: string) { return s === 'public' ? '公开' : s === 'private' ? '私有' : '角色' }
</script>

<style scoped>
.publish-manage { padding: 20px; }
.page-header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 20px; }
.scope-cell { display: flex; align-items: center; gap: 6px; }
.role-hint { font-size: 12px; color: #909399; margin-top: 2px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.link-actions { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.menu-none { color: #c0c4cc; }
</style>
