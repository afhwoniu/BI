<template>
  <div class="page-container">
    <el-card>
      <template #header>
        <div class="card-header">
          <span>用户管理</span>
          <div class="toolbar">
            <el-input v-model="keyword" placeholder="用户名 / 姓名" clearable style="width: 200px" @keyup.enter="loadList" @clear="loadList" />
            <el-tree-select
              v-model="orgFilter"
              :data="orgTree"
              :props="treeProps"
              node-key="id"
              check-strictly
              clearable
              filterable
              placeholder="所属组织"
              style="width: 220px"
              @change="loadList"
              @clear="loadList"
            />
            <el-button @click="loadList">查询</el-button>
            <el-button type="primary" @click="showAdd">新建用户</el-button>
          </div>
        </div>
      </template>

      <el-alert
        type="info"
        :closable="false"
        show-icon
        style="margin-bottom: 12px"
        title="没有分配任何角色的账号按只读默认权限使用；要让账号只能看到本院/本科室的数据，在角色管理里给角色配数据范围规则，并在组织机构里填写各节点的业务取值。"
      />

      <el-table :data="list" v-loading="loading" stripe>
        <el-table-column prop="username" label="用户名" min-width="130" />
        <el-table-column prop="realName" label="姓名" min-width="110">
          <template #default="{ row }">{{ row.realName || '-' }}</template>
        </el-table-column>
        <el-table-column prop="orgName" label="所属组织" min-width="150">
          <template #default="{ row }">{{ row.orgName || '-' }}</template>
        </el-table-column>
        <el-table-column label="角色" min-width="200">
          <template #default="{ row }">
            <el-tag v-for="name in row.roleNames" :key="name" size="small" style="margin-right: 6px">{{ name }}</el-tag>
            <span v-if="!row.roleNames?.length" class="muted">未分配（按只读默认权限）</span>
          </template>
        </el-table-column>
        <el-table-column label="启用" width="90">
          <template #default="{ row }">
            <el-switch :model-value="row.isEnabled" :disabled="row.id === userStore.userId" @change="(val: string | number | boolean) => toggleEnabled(row, val)" />
          </template>
        </el-table-column>
        <el-table-column label="最近登录" width="170">
          <template #default="{ row }">{{ formatDateTime(row.lastLoginAt) }}</template>
        </el-table-column>
        <el-table-column label="操作" width="150" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" @click="handleEdit(row)">编辑</el-button>
            <el-button v-if="row.id !== userStore.userId" link type="danger" @click="handleDelete(row)">删除</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-dialog v-model="dialogVisible" :title="form.id ? '编辑用户' : '新建用户'" width="560px">
      <el-form :model="form" label-width="90px">
        <el-form-item label="用户名" required>
          <el-input v-model="form.username" :disabled="form.id > 0" maxlength="32" placeholder="2–32 位，字母、数字、下划线" />
        </el-form-item>
        <el-form-item label="密码" :required="form.id === 0">
          <el-input v-model="form.password" type="password" show-password :placeholder="form.id ? '不填则不修改' : '至少 6 位，不能是 123456 这类弱口令'" />
        </el-form-item>
        <el-form-item label="姓名">
          <el-input v-model="form.realName" maxlength="32" />
        </el-form-item>
        <el-form-item label="所属组织">
          <el-tree-select
            v-model="form.orgId"
            :data="orgTree"
            :props="treeProps"
            node-key="id"
            check-strictly
            clearable
            filterable
            placeholder="数据范围规则按所属组织取值"
            style="width: 100%"
          />
          <div class="form-hint">角色的"本机构及下级 / 仅本节点"规则按这里的组织节点取业务取值。</div>
        </el-form-item>
        <el-form-item label="角色">
          <el-select v-model="form.roleIds" multiple filterable placeholder="可多选" style="width: 100%">
            <el-option v-for="role in roleList" :key="role.id" :label="role.roleName" :value="role.id" :disabled="!role.isEnabled">
              <span>{{ role.roleName }}</span>
              <span class="option-code">{{ role.roleCode }}{{ role.isEnabled ? '' : '（已停用）' }}</span>
            </el-option>
          </el-select>
        </el-form-item>
        <el-form-item label="邮箱">
          <el-input v-model="form.email" maxlength="100" />
        </el-form-item>
        <el-form-item label="电话">
          <el-input v-model="form.phone" maxlength="30" />
        </el-form-item>
        <el-form-item label="启用">
          <el-switch v-model="form.isEnabled" :disabled="form.id === userStore.userId" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="dialogVisible = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { formatDateTime } from '@/utils/format'
import { useUserStore } from '@/stores/user'
import {
  getUsers, createUser, updateUser, deleteUser,
  getRoleList, getOrgTree,
  type UserItem, type RoleItem, type OrgNode
} from '@/api/system'

const userStore = useUserStore()
const loading = ref(false)
const saving = ref(false)
const list = ref<UserItem[]>([])
const roleList = ref<RoleItem[]>([])
const orgTree = ref<OrgNode[]>([])
const keyword = ref('')
const orgFilter = ref<number | null>(null)
const dialogVisible = ref(false)

// 叶子节点的 children 置空数组，树才能正常显示
const treeProps = { label: 'orgName', children: 'children', value: 'id' }

const form = ref({
  id: 0,
  username: '',
  password: '',
  realName: '',
  email: '',
  phone: '',
  orgId: null as number | null,
  isEnabled: true,
  roleIds: [] as number[]
})

onMounted(async () => {
  await Promise.all([loadOrgs(), loadRoles()])
  await loadList()
})

async function loadOrgs() {
  try {
    const res = await getOrgTree()
    const normalize = (nodes: OrgNode[] | undefined): OrgNode[] =>
      (nodes || []).map(n => ({ ...n, children: normalize(n.children) }))
    orgTree.value = normalize(res.data || [])
  } catch (e) {
    console.error(e)
  }
}

async function loadRoles() {
  try {
    const res = await getRoleList()
    if (res.code === 0) roleList.value = res.data || []
  } catch (e) {
    console.error(e)
  }
}

async function loadList() {
  loading.value = true
  try {
    const res = await getUsers({ keyword: keyword.value || undefined, orgId: orgFilter.value || undefined })
    if (res.code === 0) {
      list.value = (res.data || []).map(u => ({ ...u, roleIds: u.roleIds || [], roleNames: u.roleNames || [] }))
    } else {
      ElMessage.error(res.message || '加载失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

function showAdd() {
  form.value = { id: 0, username: '', password: '', realName: '', email: '', phone: '', orgId: null, isEnabled: true, roleIds: [] }
  dialogVisible.value = true
}

function handleEdit(row: UserItem) {
  form.value = {
    id: row.id,
    username: row.username,
    password: '',
    realName: row.realName || '',
    email: row.email || '',
    phone: row.phone || '',
    orgId: row.orgId ?? null,
    isEnabled: row.isEnabled,
    roleIds: [...(row.roleIds || [])]
  }
  dialogVisible.value = true
}

async function toggleEnabled(row: UserItem, val: string | number | boolean) {
  const enabled = !!val
  const res = await updateUser(row.id, { username: row.username, isEnabled: enabled })
  if (res.code === 0) {
    row.isEnabled = enabled
  } else {
    ElMessage.error(res.message || '操作失败')
  }
}

async function handleSave() {
  if (!form.value.username.trim()) {
    ElMessage.warning('请填写用户名')
    return
  }
  if (form.value.id === 0 && !form.value.password) {
    ElMessage.warning('请设置密码')
    return
  }
  saving.value = true
  try {
    const payload = {
      username: form.value.username.trim(),
      password: form.value.password || undefined,
      realName: form.value.realName,
      email: form.value.email,
      phone: form.value.phone,
      orgId: form.value.orgId,
      isEnabled: form.value.isEnabled,
      roleIds: form.value.roleIds
    }
    const res = form.value.id ? await updateUser(form.value.id, payload) : await createUser(payload)
    if (res.code === 0) {
      ElMessage.success(res.message || '保存成功')
      dialogVisible.value = false
      loadList()
    } else {
      ElMessage.error(res.message || '保存失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    saving.value = false
  }
}

async function handleDelete(row: UserItem) {
  try {
    await ElMessageBox.confirm(`确定删除用户「${row.realName || row.username}」吗？`, '提示', { type: 'warning' })
  } catch {
    return
  }
  const res = await deleteUser(row.id)
  if (res.code === 0) {
    ElMessage.success('删除成功')
    loadList()
  } else {
    ElMessage.error(res.message || '删除失败')
  }
}
</script>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 8px; }
.toolbar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.muted { color: #909399; font-size: 12px; }
.form-hint { font-size: 12px; color: #909399; line-height: 18px; margin-top: 4px; }
.option-code { float: right; color: #909399; font-size: 12px; }
</style>
