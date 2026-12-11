<template>
  <div class="menu-manage">
    <el-row :gutter="20">
      <!-- 左侧菜单树（可拖拽排序） -->
      <el-col :span="10">
        <el-card>
          <template #header>
            <div class="card-header">
              <span>菜单结构</span>
              <div>
                <el-button size="small" @click="openPortalSettings">门户设置</el-button>
                <el-button type="primary" size="small" @click="handleAddRoot">添加根菜单</el-button>
              </div>
            </div>
          </template>
          <el-alert
            v-if="abnormalCount"
            :title="`有 ${abnormalCount} 个菜单的内容不可用（发布已停用 / 已过期 / 内容已被删除），门户里不再显示它们`"
            type="warning"
            :closable="false"
            show-icon
            style="margin-bottom: 12px"
          />
          <el-tree
            :data="menuTree"
            :props="{ label: 'name', children: 'children' }"
            node-key="id"
            default-expand-all
            highlight-current
            draggable
            @node-click="handleNodeClick"
            @node-drop="handleDrop"
          >
            <template #default="{ node, data }">
              <span class="tree-node">
                <el-icon v-if="data.icon"><component :is="data.icon" /></el-icon>
                <span>{{ node.label }}</span>
                <el-tag size="small" :type="getTypeTag(data.menuType)">{{ getTypeText(data.menuType) }}</el-tag>
                <el-tag v-if="publishProblem(data)" size="small" type="danger">{{ publishProblem(data) }}</el-tag>
                <el-tag v-if="data.isVisible === false" size="small" type="info">隐藏</el-tag>
              </span>
            </template>
          </el-tree>
        </el-card>
      </el-col>

      <!-- 右侧编辑区 -->
      <el-col :span="14">
        <el-card>
          <template #header>
            <div class="card-header">
              <span>{{ editingMenu ? '编辑菜单' : '新建菜单' }}</span>
              <div>
                <el-button v-if="editingMenu" type="success" size="small" @click="handleAddChild">添加子菜单</el-button>
                <el-button v-if="editingMenu" type="danger" size="small" @click="handleDelete">删除</el-button>
              </div>
            </div>
          </template>

          <el-alert
            v-if="editingProblem"
            :title="editingProblem"
            type="error"
            :closable="false"
            show-icon
            style="margin-bottom: 12px"
          />

          <el-form :model="form" label-width="96px">
            <el-form-item label="名称" required>
              <el-input v-model="form.name" placeholder="菜单名称" />
            </el-form-item>
            <el-form-item label="类型">
              <el-radio-group v-model="form.menuType">
                <el-radio value="folder">目录</el-radio>
                <el-radio value="publish">发布内容</el-radio>
                <el-radio value="screen">大屏</el-radio>
                <el-radio value="link">外链</el-radio>
              </el-radio-group>
            </el-form-item>
            <el-form-item label="图标">
              <el-input v-model="form.icon" placeholder="Element Plus 图标名，如 DataBoard" />
            </el-form-item>

            <template v-if="form.menuType === 'publish' || form.menuType === 'screen'">
              <el-form-item label="内容类型" required>
                <el-radio-group v-model="form.objectType" @change="onContentTypeChange">
                  <el-radio value="panel">面板</el-radio>
                  <el-radio v-if="form.menuType !== 'screen'" value="report">报表</el-radio>
                  <el-radio v-if="form.menuType !== 'screen'" value="chart">图表</el-radio>
                </el-radio-group>
                <div v-if="form.menuType === 'screen'" class="form-hint">大屏从 big_screen 类型的面板里选，打开时整屏显示</div>
              </el-form-item>
              <el-form-item :label="form.objectType === 'panel' ? '选择面板' : form.objectType === 'report' ? '选择报表' : '选择图表'" required>
                <el-select v-model="form.objectId" filterable placeholder="选择要挂的内容" style="width: 100%">
                  <el-option v-for="o in objectOptions" :key="o.id" :label="`${o.name} (#${o.id})`" :value="o.id" />
                </el-select>
                <div v-if="!objectOptions.length" class="form-hint">还没有可选的{{ objectTypeLabel }}，先去{{ objectTypeLabel }}列表建一个</div>
              </el-form-item>
              <el-form-item label="可见范围" required>
                <el-radio-group v-model="form.scope">
                  <el-radio value="public">所有人（不用登录）</el-radio>
                  <el-radio value="role">指定角色</el-radio>
                </el-radio-group>
                <div class="form-hint">保存时发布记录、菜单授权一次写齐；角色管理里的「菜单授权」改了这里也会跟着变</div>
              </el-form-item>
              <el-form-item v-if="form.scope === 'role'" label="选择角色" required>
                <el-select v-model="form.roleIds" multiple filterable placeholder="能看到的角色" style="width: 100%">
                  <el-option v-for="r in roles" :key="r.id" :label="r.roleName" :value="r.id" />
                </el-select>
              </el-form-item>
            </template>

            <el-form-item v-if="form.menuType === 'link'" label="链接地址" required>
              <el-input v-model="form.linkUrl" placeholder="https://…" />
            </el-form-item>
            <el-form-item label="排序">
              <el-input-number v-model="form.sortOrder" :min="0" />
              <span class="form-hint" style="margin-left: 8px">同一层内按数字升序；也可以直接在左边拖拽</span>
            </el-form-item>
            <el-form-item label="筛选组">
              <el-select v-model="form.paramCodes" multiple clearable placeholder="继承上级目录 / 门户设置" style="width: 100%">
                <el-option v-for="p in paramDefs" :key="p.code" :label="`${p.name}（${p.code}）`" :value="p.code" :disabled="!p.isEnabled" />
              </el-select>
              <div class="form-hint">这一项（或这个目录下的内容）的门户筛选栏显示哪些参数；留空 = 继承上级/门户设置</div>
            </el-form-item>
            <el-form-item label="可见">
              <el-switch v-model="form.isVisible" />
            </el-form-item>
            <el-form-item label="备注">
              <el-input v-model="form.remark" type="textarea" :rows="2" />
            </el-form-item>
            <el-form-item>
              <el-button type="primary" @click="handleSave" :loading="saving">保存</el-button>
              <el-button @click="resetForm">重置</el-button>
            </el-form-item>
          </el-form>
        </el-card>
      </el-col>
    </el-row>

    <!-- 门户设置 -->
    <el-dialog v-model="settingsVisible" title="门户设置" width="480px">
      <el-form label-width="110px">
        <el-form-item label="门户名称">
          <el-input v-model="settingsForm.name" :placeholder="settings?.defaultName || '数据门户'" maxlength="30" />
        </el-form-item>
        <el-form-item label="门户图标">
          <el-input v-model="settingsForm.logo" placeholder="Element Plus 图标名，如 DataBoard" />
        </el-form-item>
        <el-form-item label="首页">
          <el-select v-model="settingsForm.homeMenuId" clearable placeholder="默认显示欢迎页" style="width: 100%">
            <el-option v-for="m in flatMenus" :key="m.id" :label="menuPathLabel(m.id)" :value="m.id" />
          </el-select>
          <div class="form-hint">打开 /portal 时直接进入这个菜单项；清空则显示欢迎页</div>
        </el-form-item>
        <el-form-item label="筛选组">
          <el-select v-model="settingsForm.paramCodes" multiple clearable placeholder="不显示筛选栏" style="width: 100%">
            <el-option v-for="p in paramDefs" :key="p.code" :label="`${p.name}（${p.code}）`" :value="p.code" :disabled="!p.isEnabled" />
          </el-select>
          <div class="form-hint">门户筛选栏显示哪些参数（参数中心里定义）；菜单管理里还可以给单个目录/菜单项另配</div>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="settingsVisible = false">取消</el-button>
        <el-button type="primary" :loading="settingsSaving" @click="handleSaveSettings">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
/**
 * 菜单管理（门户与菜单方案 3.3）：
 * - 发布内容 / 大屏类型一步到位：直接选对象，保存时后端同时建发布记录、菜单项、角色授权；
 * - 拖拽排序（后端成环整体拒绝）；删除连带清角色授权；
 * - 内容不可用（发布停用/过期/对象已删）在树上标红，门户里也不再显示；
 * - 右上角「门户设置」：名称、图标、首页。
 */
import { computed, onMounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import {
  getMenuTree, createMenu, updateMenu, deleteMenu, reorderMenus,
  savePortalSettings, getPortalSettings,
  type AdminMenuItem, type MenuCreate, type PortalSettings,
} from '@/api/menu'
import { getPanelList } from '@/api/panel'
import { getReportList } from '@/api/report'
import { getChartList } from '@/api/chart'
import { getRoleList, type RoleItem } from '@/api/system'
import { getParams, type ParamDef } from '@/api/param'

const menuTree = ref<AdminMenuItem[]>([])
const panels = ref<{ id: number; name: string; panelType?: string }[]>([])
const reports = ref<{ id: number; name: string }[]>([])
const charts = ref<{ id: number; name: string }[]>([])
const roles = ref<RoleItem[]>([])
const paramDefs = ref<ParamDef[]>([])
const editingMenu = ref<AdminMenuItem | null>(null)
const saving = ref(false)

const settings = ref<PortalSettings | null>(null)
const settingsVisible = ref(false)
const settingsSaving = ref(false)
const settingsForm = ref<{ name: string; logo: string; homeMenuId?: number; paramCodes?: string[] }>({ name: '', logo: '', homeMenuId: undefined, paramCodes: [] })

const form = ref({
  name: '',
  parentId: 0,
  menuType: 'folder',
  icon: '',
  linkUrl: '',
  objectType: 'panel',
  objectId: undefined as number | undefined,
  scope: 'public',
  roleIds: [] as number[],
  paramCodes: [] as string[],
  sortOrder: 0,
  isVisible: true,
  remark: ''
})

onMounted(async () => {
  await loadData()
  await loadSettings()
})

async function loadData() {
  const [menuRes, panelRes, reportRes, chartRes, roleRes] = await Promise.all([
    getMenuTree(),
    getPanelList().then(r => (r.code === 0 ? r.data || [] : [])).catch(() => []),
    getReportList().then(r => (r.code === 0 ? r.data || [] : [])).catch(() => []),
    getChartList().then(r => (r.code === 0 ? r.data || [] : [])).catch(() => []),
    getRoleList(false).then(r => (r.code === 0 ? r.data || [] : [])).catch(() => [])
  ])
  menuTree.value = (menuRes.data || []) as AdminMenuItem[]
  panels.value = panelRes.map(p => ({ id: p.id, name: p.name, panelType: (p as any).panelType }))
  reports.value = reportRes.map(r => ({ id: r.id, name: r.name }))
  charts.value = chartRes.map(c => ({ id: c.id, name: c.name }))
  roles.value = roleRes
}

async function loadSettings() {
  try {
    const res = await getPortalSettings()
    if (res.code === 0) settings.value = res.data
  } catch { /* 读不到用默认 */ }
  try {
    const res = await getParams()
    if (res.code === 0) paramDefs.value = res.data || []
  } catch { /* 参数中心读不到：筛选组下拉为空 */ }
}

// ---------- 异常标记 ----------

function publishProblem(data: AdminMenuItem): string {
  const p = data.publish
  if (!p) return ''
  if (!p.isEnabled) return '发布已停用'
  if (p.expired) return '发布已过期'
  if (!p.objectExists) return '内容已被删除'
  return ''
}

const abnormalCount = computed(() => {
  let n = 0
  const walk = (items: AdminMenuItem[]) => {
    for (const i of items) {
      if (publishProblem(i)) n++
      if (i.children?.length) walk(i.children as AdminMenuItem[])
    }
  }
  walk(menuTree.value)
  return n
})

const editingProblem = computed(() => (editingMenu.value ? publishProblem(editingMenu.value) : ''))

// ---------- 表单 ----------

const objectTypeLabel = computed(() => (form.value.objectType === 'panel' ? '面板' : form.value.objectType === 'report' ? '报表' : '图表'))
const objectOptions = computed(() => {
  if (form.value.menuType === 'screen') return panels.value.filter(p => p.panelType === 'big_screen')
  if (form.value.objectType === 'panel') return panels.value
  if (form.value.objectType === 'report') return reports.value
  return charts.value
})

function handleNodeClick(data: AdminMenuItem) {
  editingMenu.value = data
  const p = data.publish
  form.value = {
    name: data.name,
    parentId: data.parentId,
    menuType: data.menuType,
    icon: data.icon || '',
    linkUrl: data.linkUrl || '',
    objectType: p?.objectType || 'panel',
    objectId: p?.objectId,
    scope: p ? (p.accessScope === 'role' ? 'role' : 'public') : 'public',
    roleIds: p?.allowedRoleIds ? [...p.allowedRoleIds] : [],
    paramCodes: data.paramCodes ? [...data.paramCodes] : [],
    sortOrder: data.sortOrder,
    isVisible: data.isVisible,
    remark: data.remark || ''
  }
}

function handleAddRoot() {
  resetForm()
}

function handleAddChild() {
  if (!editingMenu.value) return
  const parentId = editingMenu.value.id
  resetForm()
  form.value.parentId = parentId
}

function onContentTypeChange() {
  form.value.objectId = undefined
}

function blankForm() {
  return {
    name: '', parentId: 0, menuType: 'folder', icon: '', linkUrl: '',
    objectType: 'panel', objectId: undefined as number | undefined,
    scope: 'public', roleIds: [] as number[],
    paramCodes: [] as string[],
    sortOrder: 0, isVisible: true, remark: ''
  }
}

function resetForm() {
  editingMenu.value = null
  form.value = blankForm()
}

async function handleSave() {
  if (!form.value.name) { ElMessage.warning('请输入菜单名称'); return }
  if (form.value.menuType === 'publish' || form.value.menuType === 'screen') {
    if (!form.value.objectId) { ElMessage.warning('请选择要挂的内容'); return }
    if (form.value.scope === 'role' && !form.value.roleIds.length) { ElMessage.warning('选了「指定角色」就要至少选一个角色'); return }
  }
  if (form.value.menuType === 'link' && !form.value.linkUrl) { ElMessage.warning('请填写链接地址'); return }

  saving.value = true
  try {
    const dto: MenuCreate = {
      name: form.value.name,
      parentId: form.value.parentId,
      menuType: form.value.menuType,
      icon: form.value.icon || undefined,
      linkUrl: form.value.menuType === 'link' ? form.value.linkUrl : undefined,
      sortOrder: form.value.sortOrder,
      isVisible: form.value.isVisible,
      remark: form.value.remark || undefined,
      objectType: form.value.menuType === 'publish' || form.value.menuType === 'screen' ? form.value.objectType : undefined,
      objectId: form.value.menuType === 'publish' || form.value.menuType === 'screen' ? form.value.objectId : undefined,
      roleIds: form.value.menuType === 'publish' || form.value.menuType === 'screen'
        ? (form.value.scope === 'role' ? form.value.roleIds : [])
        : undefined,
      paramCodes: form.value.paramCodes.length ? form.value.paramCodes : undefined
    }
    if (editingMenu.value) {
      await updateMenu(editingMenu.value.id, dto)
      ElMessage.success('已保存')
    } else {
      await createMenu(dto)
      ElMessage.success('已创建，门户里按可见范围生效')
    }
    resetForm()
    await loadData()
  } finally { saving.value = false }
}

async function handleDelete() {
  if (!editingMenu.value) return
  await ElMessageBox.confirm('删除这个菜单项吗？它的角色授权会一并清掉；挂的发布记录保留，可在发布管理里取消。', '确认删除', { type: 'warning' })
  await deleteMenu(editingMenu.value.id)
  ElMessage.success('删除成功')
  resetForm()
  await loadData()
}

// ---------- 拖拽排序 ----------

/** 拖完按整棵树的新顺序提交；后端发现成环或父级不存在会整体拒绝，前端重新加载恢复原状 */
async function handleDrop(_dragging: unknown, _target: unknown, _pos: unknown, _event: unknown) {
  void _dragging; void _target; void _pos; void _event
  const items: { id: number; parentId: number; sortOrder: number }[] = []
  const walk = (nodes: AdminMenuItem[], parentId: number) => {
    nodes.forEach((n, i) => {
      items.push({ id: n.id, parentId, sortOrder: i })
      if (n.children?.length) walk(n.children as AdminMenuItem[], n.id)
    })
  }
  walk(menuTree.value, 0)
  try {
    await reorderMenus(items)
    ElMessage.success('排序已保存')
  } catch (e: any) {
    ElMessage.error(e?.response?.data?.message || '排序没有保存')
    await loadData()
  }
}

// ---------- 门户设置 ----------

const flatMenus = computed(() => {
  const list: AdminMenuItem[] = []
  const walk = (items: AdminMenuItem[], depth: number, prefix: string) => {
    for (const i of items) {
      list.push(i)
      if (i.children?.length) walk(i.children as AdminMenuItem[], depth + 1, `${prefix}${i.name} / `)
    }
  }
  walk(menuTree.value, 0, '')
  return list
})

function menuPathLabel(id: number) {
  const found = flatMenus.value.find(m => m.id === id)
  if (!found) return `#${id}`
  const parents = menuTree.value.length ? collectParents(menuTree.value, id, []) : []
  return [...parents, found.name].join(' / ')
}

function collectParents(items: AdminMenuItem[], id: number, acc: string[]): string[] {
  for (const i of items) {
    if (i.id === id) return acc
    if (i.children?.length) {
      const r = collectParents(i.children as AdminMenuItem[], id, [...acc, i.name])
      if (r.length) return r
    }
  }
  return []
}

function openPortalSettings() {
  settingsForm.value = {
    name: settings.value?.name || '',
    logo: settings.value?.logo || '',
    homeMenuId: settings.value?.homeMenuId || undefined,
    paramCodes: settings.value?.paramCodes ? [...settings.value.paramCodes] : []
  }
  settingsVisible.value = true
}

async function handleSaveSettings() {
  settingsSaving.value = true
  try {
    await savePortalSettings({
      name: settingsForm.value.name,
      logo: settingsForm.value.logo,
      homeMenuId: settingsForm.value.homeMenuId || 0,
      paramCodes: settingsForm.value.paramCodes || []
    })
    ElMessage.success('门户设置已保存')
    settingsVisible.value = false
    await loadSettings()
  } finally { settingsSaving.value = false }
}

// ---------- 类型标签 ----------

function getTypeTag(type: string) {
  return type === 'folder' ? 'info' : type === 'link' ? 'warning' : type === 'screen' ? 'danger' : 'success'
}
function getTypeText(type: string) {
  return type === 'folder' ? '目录' : type === 'link' ? '外链' : type === 'screen' ? '大屏' : '内容'
}
</script>

<style scoped>
.menu-manage { padding: 20px; }
.card-header { display: flex; justify-content: space-between; align-items: center; }
.tree-node { display: flex; align-items: center; gap: 8px; }
.form-hint { font-size: 12px; color: #909399; line-height: 1.6; margin-top: 2px; }
</style>
