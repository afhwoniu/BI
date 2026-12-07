<template>
  <div class="page-container role-page">
    <el-row :gutter="16">
      <el-col :span="7">
        <el-card>
          <template #header>
            <div class="card-header">
              <span>角色</span>
              <el-button type="primary" size="small" @click="showAdd">新建角色</el-button>
            </div>
          </template>
          <div
            v-for="role in roles"
            :key="role.id"
            :class="['role-item', { active: current?.id === role.id }]"
            @click="selectRole(role)"
          >
            <div class="role-title">
              <span class="role-name">{{ role.roleName }}</span>
              <el-tag v-if="role.isPreset" size="small" type="info">预置</el-tag>
              <el-tag v-else-if="!role.isEnabled" size="small" type="danger">已停用</el-tag>
            </div>
            <div class="role-meta">
              {{ role.roleCode }} · {{ role.userCount ?? 0 }} 人 ·
              {{ role.dataRuleCount ? `${role.dataRuleCount} 条数据规则` : '不限制数据范围' }}
            </div>
          </div>
        </el-card>
      </el-col>

      <el-col :span="17">
        <el-card v-if="current">
          <template #header>
            <div class="card-header">
              <span>
                {{ current.roleName }}
                <span class="role-code">{{ current.roleCode }}</span>
              </span>
              <div>
                <el-button v-if="!current.isPreset" type="danger" plain :loading="deleting" @click="handleDelete">删除角色</el-button>
                <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
              </div>
            </div>
          </template>

          <el-form :model="current" inline label-width="70px">
            <el-form-item label="名称" required>
              <el-input v-model="current.roleName" maxlength="32" style="width: 180px" />
            </el-form-item>
            <el-form-item label="编码">
              <el-input :model-value="current.roleCode" disabled style="width: 140px" />
            </el-form-item>
            <el-form-item label="排序">
              <el-input-number v-model="current.sortOrder" :min="0" :max="999" controls-position="right" style="width: 110px" />
            </el-form-item>
            <el-form-item label="启用">
              <el-switch v-model="current.isEnabled" />
            </el-form-item>
            <el-form-item label="备注" class="remark-item">
              <el-input v-model="current.remark" maxlength="200" placeholder="这个角色给谁用" style="width: 260px" />
            </el-form-item>
          </el-form>

          <!-- 功能权限 -->
          <h4 class="section-title">
            功能权限
            <el-switch v-model="hasAll" active-text="全部权限" style="margin-left: 12px" />
          </h4>
          <p class="section-hint">
            「管理 / 设计」自动包含同模块的「查看」；跨模块也有包含关系（如「设计数据集」包含「查看数据源」，
            「设计面板 / 报表」包含「查看数据集、图表」），置灰的勾选项即已被包含。不能给角色添加当前账号自己没有的权限。
          </p>
          <el-row :gutter="12" class="permission-groups">
            <el-col v-for="group in catalog?.groups || []" :key="group.group" :span="8">
              <div class="perm-group">
                <el-checkbox
                  :model-value="group.items.every(item => isEffective(item.code))"
                  :indeterminate="group.items.some(item => isEffective(item.code)) && !group.items.every(item => isEffective(item.code))"
                  :disabled="hasAll"
                  @change="(val: string | number | boolean) => toggleGroup(group.items, !!val)"
                >
                  <b>{{ group.group }}</b>
                </el-checkbox>
                <div class="perm-items">
                  <div v-for="item in group.items" :key="item.code" class="perm-item">
                    <el-tooltip
                      :disabled="!implied.has(item.code)"
                      content="已被角色勾选的「管理 / 设计」类权限包含（含跨模块包含），不用单独勾选"
                      placement="top"
                    >
                      <el-checkbox
                        :model-value="isEffective(item.code)"
                        :disabled="hasAll || implied.has(item.code)"
                        @change="(val: string | number | boolean) => togglePermission(item.code, !!val)"
                      >
                        {{ item.name }}
                      </el-checkbox>
                    </el-tooltip>
                  </div>
                </div>
              </div>
            </el-col>
          </el-row>

          <!-- 数据范围 -->
          <h4 class="section-title">数据范围</h4>
          <p class="section-hint">
            没有规则的角色不受行级限制（能看全部数据）。加了规则后，账号只能看到规则范围内机构/科室的数据，图表、面板、门户、智能分析都生效；
            "本机构及下级 / 仅本节点"取的是账号所属组织节点（含下级）在"组织机构"里填写的业务取值。
          </p>
          <el-table :data="current.dataRules" size="small" style="width: 100%">
            <el-table-column label="维度" width="130">
              <template #default="{ row }">
                <el-select v-model="row.scopeKind" size="small">
                  <el-option label="按机构" value="org" />
                  <el-option label="按科室" value="dept" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column label="范围" width="170">
              <template #default="{ row }">
                <el-select v-model="row.scopeMode" size="small">
                  <el-option label="本机构及下级" value="subtree" />
                  <el-option label="仅本节点" value="self" />
                  <el-option label="指定取值" value="values" />
                </el-select>
              </template>
            </el-table-column>
            <el-table-column label="取值（指定取值时填写）">
              <template #default="{ row }">
                <el-select
                  v-if="row.scopeMode === 'values'"
                  v-model="row.allowedValues"
                  size="small"
                  multiple
                  filterable
                  allow-create
                  default-first-option
                  :reserve-keyword="false"
                  placeholder="输入或选择业务取值，回车添加"
                  style="width: 100%"
                >
                  <el-option v-for="item in valueSuggestions" :key="item.value" :label="item.value" :value="item.value">
                    <span>{{ item.value }}</span>
                    <span class="option-code">{{ item.orgs }}</span>
                  </el-option>
                </el-select>
                <span v-else class="muted">按账号所属组织取值</span>
              </template>
            </el-table-column>
            <el-table-column width="70">
              <template #default="{ $index }">
                <el-button link type="danger" size="small" @click="current!.dataRules.splice($index, 1)">删除</el-button>
              </template>
            </el-table-column>
          </el-table>
          <el-button size="small" style="margin-top: 8px" @click="addRule">添加规则</el-button>

          <!-- 菜单授权 -->
          <h4 class="section-title">菜单授权</h4>
          <p class="section-hint">控制门户里按角色显示的菜单；勾选子菜单时上级会自动带上。</p>
          <el-tree
            ref="menuTreeRef"
            :data="menuTree"
            :props="{ label: 'name', children: 'children' }"
            node-key="id"
            show-checkbox
            check-strictly
            default-expand-all
            style="max-height: 360px; overflow: auto"
          />
        </el-card>
        <el-card v-else>
          <el-empty description="选择左侧角色进行编辑，或新建角色" />
        </el-card>
      </el-col>
    </el-row>

    <el-dialog v-model="addVisible" title="新建角色" width="460px">
      <el-form label-width="80px">
        <el-form-item label="角色名称" required>
          <el-input v-model="addForm.roleName" maxlength="32" placeholder="例如：卫生院查看者" />
        </el-form-item>
        <el-form-item label="角色编码" required>
          <el-input v-model="addForm.roleCode" maxlength="32" placeholder="小写字母开头，如 township_viewer" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="addVisible = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleCreate">创建</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, nextTick } from 'vue'
import { ElMessage, ElMessageBox, type ElTree } from 'element-plus'
import {
  getRoleList, getRoleDetail, getPermissionCatalog, createRole, updateRole, deleteRole,
  getOrgList, type RoleItem, type RoleDetail, type DataRule, type PermissionCatalog, type PermissionCatalogItem
} from '@/api/system'
import { getMenuTree, type MenuItem } from '@/api/menu'
import { CROSS_MODULE_IMPLICATIONS } from '@/utils/permission'

const roles = ref<RoleItem[]>([])
const current = ref<RoleDetail | null>(null)
const catalog = ref<PermissionCatalog | null>(null)
const menuTree = ref<MenuItem[]>([])
const menuTreeRef = ref<InstanceType<typeof ElTree>>()
const valueSuggestions = ref<{ value: string; orgs: string }[]>([])
const saving = ref(false)
const deleting = ref(false)
const addVisible = ref(false)
const addForm = ref({ roleName: '', roleCode: '' })

const hasAll = computed({
  get: () => current.value?.permissions.includes('*') || false,
  set: (val: boolean) => {
    if (!current.value) return
    // 关掉"全部权限"时保留明确的查看类权限，避免一关就什么都不剩
    current.value.permissions = val ? ['*'] : (catalog.value?.viewerDefaults || []).filter(code => code !== '*')
  }
})

/** 已被别的权限包含的权限码：同模块的"管理 / 设计"包含"查看"，加上跨模块的包含关系；这些勾选项置灰不可改 */
const implied = computed(() => {
  const result = new Set<string>()
  for (const code of current.value?.permissions || []) {
    const match = /^(.+)\.(manage|design)$/.exec(code)
    if (match) result.add(`${match[1]}.view`)
    for (const [target, sources] of Object.entries(CROSS_MODULE_IMPLICATIONS)) {
      if (sources.includes(code)) result.add(target)
    }
  }
  return result
})

function isEffective(code: string) {
  if (!current.value) return false
  return current.value.permissions.includes('*') || current.value.permissions.includes(code) || implied.value.has(code)
}

function togglePermission(code: string, checked: boolean) {
  if (!current.value) return
  const next = current.value.permissions.filter(item => item !== code && item !== '*')
  if (checked) next.push(code)
  current.value.permissions = next
}

function toggleGroup(items: PermissionCatalogItem[], checked: boolean) {
  const codes = items.map(item => item.code)
  if (!current.value) return
  const next = current.value.permissions.filter(item => item !== '*' && !codes.includes(item))
  if (checked) next.push(...codes)
  current.value.permissions = next
}

function addRule() {
  current.value?.dataRules.push({ scopeKind: 'org', scopeMode: 'subtree', allowedValues: [] } as DataRule)
}

async function selectRole(role: RoleItem) {
  const res = await getRoleDetail(role.id)
  if (res.code !== 0 || !res.data) {
    ElMessage.error(res.message || '加载角色失败')
    return
  }
  const isPreset = role.isPreset
  current.value = {
    ...res.data,
    isPreset: res.data.isPreset ?? isPreset,
    permissions: res.data.permissions || [],
    dataRules: (res.data.dataRules || []).map(rule => ({ ...rule, allowedValues: rule.allowedValues || [] })),
    menuIds: res.data.menuIds || []
  }
  await nextTick()
  menuTreeRef.value?.setCheckedKeys(current.value.menuIds, false)
}

function showAdd() {
  addForm.value = { roleName: '', roleCode: '' }
  addVisible.value = true
}

async function handleCreate() {
  if (!addForm.value.roleName.trim() || !addForm.value.roleCode.trim()) {
    ElMessage.warning('请填写角色名称和编码')
    return
  }
  saving.value = true
  try {
    const res = await createRole({
      roleCode: addForm.value.roleCode.trim(),
      roleName: addForm.value.roleName.trim(),
      sortOrder: roles.value.length,
      permissions: [],
      dataRules: [],
      menuIds: []
    })
    if (res.code === 0) {
      ElMessage.success('创建成功')
      addVisible.value = false
      await loadRoles()
      const created = roles.value.find(role => role.roleCode === addForm.value.roleCode.trim())
      if (created) await selectRole(created)
    } else {
      ElMessage.error(res.message || '创建失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    saving.value = false
  }
}

/** 勾选的菜单 + 它们的上级（上级不在授权里，门户里子菜单会显示不出来） */
function collectMenuIds(): number[] {
  const tree = menuTreeRef.value
  if (!tree) return current.value?.menuIds || []
  const checked = tree.getCheckedKeys(false).map(key => Number(key))
  const parentOf = new Map<number, number>()
  const walk = (nodes: MenuItem[] | undefined, parentId: number) => {
    for (const node of nodes || []) {
      parentOf.set(node.id, parentId)
      walk(node.children, node.id)
    }
  }
  walk(menuTree.value, 0)
  const result = new Set<number>(checked)
  for (const id of checked) {
    let parent = parentOf.get(id) || 0
    let guard = 0
    while (parent > 0 && guard++ < 20) {
      result.add(parent)
      parent = parentOf.get(parent) || 0
    }
  }
  return [...result]
}

async function handleSave() {
  if (!current.value) return
  if (!current.value.roleName.trim()) {
    ElMessage.warning('请填写角色名称')
    return
  }
  if (current.value.dataRules.some(rule => rule.scopeMode === 'values' && !rule.allowedValues?.length)) {
    ElMessage.warning('指定取值的数据规则至少要填一个取值')
    return
  }
  saving.value = true
  try {
    const res = await updateRole(current.value.id, {
      roleName: current.value.roleName.trim(),
      remark: current.value.remark || undefined,
      sortOrder: current.value.sortOrder,
      isEnabled: current.value.isEnabled,
      permissions: current.value.permissions,
      dataRules: current.value.dataRules.map(rule => ({
        scopeKind: rule.scopeKind,
        scopeMode: rule.scopeMode,
        allowedValues: rule.scopeMode === 'values' ? rule.allowedValues : []
      })),
      menuIds: collectMenuIds()
    })
    if (res.code === 0) {
      ElMessage.success('保存成功，相关账号刷新页面后生效')
      await loadRoles()
    } else {
      ElMessage.error(res.message || '保存失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    saving.value = false
  }
}

async function handleDelete() {
  if (!current.value) return
  try {
    await ElMessageBox.confirm(`确定删除角色「${current.value.roleName}」吗？`, '提示', { type: 'warning' })
  } catch {
    return
  }
  deleting.value = true
  try {
    const res = await deleteRole(current.value.id)
    if (res.code === 0) {
      ElMessage.success('删除成功')
      current.value = null
      await loadRoles()
    } else {
      ElMessage.error(res.message || '删除失败')
    }
  } finally {
    deleting.value = false
  }
}

async function loadRoles() {
  const res = await getRoleList()
  if (res.code === 0) {
    roles.value = (res.data || []).map(role => ({ ...role, permissions: role.permissions || [] }))
    // 列表里的条数是保存前的旧值，同步一下当前编辑的角色
    const editing = roles.value.find(role => role.id === current.value?.id)
    if (editing && current.value) {
      editing.isEnabled = current.value.isEnabled
      editing.dataRuleCount = current.value.dataRules.length
    }
  } else {
    ElMessage.error(res.message || '加载角色失败')
  }
}

onMounted(async () => {
  try {
    const [roleRes, catalogRes, menuRes, orgRes] = await Promise.all([
      getRoleList(), getPermissionCatalog(), getMenuTree(), getOrgList()
    ])
    if (roleRes.code === 0) roles.value = (roleRes.data || []).map(role => ({ ...role, permissions: role.permissions || [] }))
    if (catalogRes.code === 0) catalog.value = catalogRes.data
    if (menuRes.code === 0) {
      menuTree.value = menuRes.data || []
      if (roleRes.data?.length) await selectRole(roleRes.data[0])
    }
    if (orgRes.code === 0) {
      const byValue = new Map<string, string[]>()
      for (const org of orgRes.data || []) {
        for (const value of org.dataValues || []) {
          if (!byValue.has(value)) byValue.set(value, [])
          byValue.get(value)!.push(org.orgName)
        }
      }
      valueSuggestions.value = [...byValue.entries()].map(([value, orgs]) => ({ value, orgs: orgs.join('、') }))
    }
  } catch (e) {
    console.error(e)
  }
})
</script>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; }
.role-item { padding: 10px 12px; border-radius: 4px; cursor: pointer; }
.role-item:hover { background: #f5f7fa; }
.role-item.active { background: #ecf5ff; }
.role-title { display: flex; align-items: center; gap: 6px; }
.role-name { font-weight: 600; color: #303133; }
.role-code { color: #909399; font-size: 12px; margin-left: 6px; }
.role-meta { font-size: 12px; color: #909399; margin-top: 4px; }
.remark-item { margin-right: 0 !important; }
.section-title { margin: 20px 0 6px; font-size: 14px; color: #303133; display: flex; align-items: center; }
.section-hint { font-size: 12px; color: #909399; line-height: 20px; margin: 0 0 10px; }
.permission-groups { row-gap: 12px; }
.perm-group { border: 1px solid #ebeef5; border-radius: 4px; padding: 8px 12px; min-height: 120px; }
.perm-items { display: flex; flex-direction: column; gap: 2px; margin-left: 4px; }
.muted { color: #909399; font-size: 12px; }
.option-code { float: right; color: #909399; font-size: 12px; }
</style>
