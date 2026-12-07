<template>
  <div class="page-container org-page">
    <el-row :gutter="16">
      <el-col :span="9">
        <el-card>
          <template #header>
            <div class="card-header">
              <span>组织机构</span>
              <el-button type="primary" size="small" @click="showAdd(0)">新建顶级组织</el-button>
            </div>
          </template>
          <el-tree
            ref="treeRef"
            :data="tree"
            node-key="id"
            :props="treeProps"
            default-expand-all
            highlight-current
            :expand-on-click-node="false"
            @current-change="handleSelect"
          >
            <template #default="{ data }">
              <span class="org-node">
                <span class="org-name">
                  {{ data.orgName }}
                  <span class="org-code">{{ data.orgCode }}</span>
                  <el-tag v-if="!data.isEnabled" size="small" type="danger">已停用</el-tag>
                </span>
                <span class="org-actions" @click.stop>
                  <el-button link size="small" @click="showAdd(data.id)">加下级</el-button>
                  <el-button link size="small" type="danger" @click="handleDelete(data)">删除</el-button>
                </span>
              </span>
            </template>
          </el-tree>
        </el-card>
      </el-col>

      <el-col :span="15">
        <el-card v-if="form">
          <template #header>
            <div class="card-header">
              <span>{{ form.id ? '编辑组织' : '新建组织' }}</span>
              <el-button type="primary" :loading="saving" @click="handleSave">保存</el-button>
            </div>
          </template>

          <el-form :model="form" label-width="90px">
            <el-row :gutter="16">
              <el-col :span="12">
                <el-form-item label="组织名称" required>
                  <el-input v-model="form.orgName" maxlength="64" />
                </el-form-item>
              </el-col>
              <el-col :span="12">
                <el-form-item label="组织编码" required>
                  <el-input v-model="form.orgCode" :disabled="form.id > 0" maxlength="64" placeholder="创建后不能修改" />
                </el-form-item>
              </el-col>
            </el-row>
            <el-row :gutter="16">
              <el-col :span="12">
                <el-form-item label="上级组织">
                  <el-tree-select
                    v-model="form.parentId"
                    :data="parentOptions"
                    :props="treeProps"
                    node-key="id"
                    check-strictly
                    clearable
                    filterable
                    default-expand-all
                    placeholder="不选表示顶级"
                    style="width: 100%"
                  />
                </el-form-item>
              </el-col>
              <el-col :span="12">
                <el-form-item label="类型">
                  <el-select v-model="form.orgType" style="width: 100%">
                    <el-option label="机构（医院 / 卫生院）" value="company" />
                    <el-option label="科室 / 部门" value="dept" />
                    <el-option label="小组" value="group" />
                  </el-select>
                </el-form-item>
              </el-col>
            </el-row>
            <el-row :gutter="16">
              <el-col :span="12">
                <el-form-item label="排序">
                  <el-input-number v-model="form.sortOrder" :min="0" :max="999" controls-position="right" />
                </el-form-item>
              </el-col>
              <el-col :span="12">
                <el-form-item label="启用">
                  <el-switch v-model="form.isEnabled" />
                </el-form-item>
              </el-col>
            </el-row>
            <el-form-item label="备注">
              <el-input v-model="form.remark" maxlength="200" />
            </el-form-item>

            <el-form-item label="业务取值">
              <el-select
                v-model="form.dataValues"
                multiple
                filterable
                allow-create
                default-first-option
                :reserve-keyword="false"
                no-data-text="输入编码或名称后回车添加"
                placeholder="例如机构编码 H03，或科室名称「内科」"
                style="width: 100%"
              >
                <el-option v-for="value in otherValues" :key="value" :label="value" :value="value" />
              </el-select>
              <div class="form-hint">
                该机构/科室在业务数据里的编码或名称，可以填多个（同一机构有新旧两套编码时）。角色的数据范围规则按它过滤数据，
                所以要和数据集"机构列"、数据源"机构字段"里的实际取值对得上。
              </div>
            </el-form-item>
          </el-form>
        </el-card>
        <el-card v-else>
          <el-empty description="选择左侧节点编辑，或新建组织" />
        </el-card>
      </el-col>
    </el-row>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { getOrgTree, createOrg, updateOrg, deleteOrg, type OrgNode, type OrgSave } from '@/api/system'

const treeProps = { label: 'orgName', children: 'children', value: 'id' }
const tree = ref<OrgNode[]>([])
const selectedId = ref<number>(0)
const saving = ref(false)

const emptyForm = (parentId: number) => ({
  id: 0,
  orgCode: '',
  orgName: '',
  parentId,
  orgType: 'dept',
  sortOrder: 0,
  isEnabled: true,
  remark: '',
  dataValues: [] as string[]
})

const form = ref(emptyForm(0))

/** 上级组织候选：去掉自己及自己的下级，避免成环 */
const parentOptions = computed(() => {
  if (!form.value.id) return tree.value
  const strip = (nodes: OrgNode[]): OrgNode[] =>
    nodes.filter(node => node.id !== form.value.id).map(node => ({ ...node, children: node.children ? strip(node.children) : [] }))
  return strip(tree.value)
})

/** 其它节点已经用过的业务取值，方便直接选 */
const otherValues = computed(() => {
  const result = new Set<string>()
  const walk = (nodes: OrgNode[]) => {
    for (const node of nodes) {
      if (node.id !== form.value.id) node.dataValues?.forEach(value => result.add(value))
      if (node.children) walk(node.children)
    }
  }
  walk(tree.value)
  return [...result].sort()
})

async function loadTree(keepSelection = true) {
  const res = await getOrgTree()
  if (res.code === 0) {
    const normalize = (nodes: OrgNode[]): OrgNode[] => nodes.map(node => ({ ...node, dataValues: node.dataValues || [], children: normalize(node.children || []) }))
    tree.value = normalize(res.data || [])
    if (keepSelection && selectedId.value) {
      const selected = findNode(tree.value, selectedId.value)
      if (selected) handleSelect(selected)
    }
  } else {
    ElMessage.error(res.message || '加载组织失败')
  }
}

function findNode(nodes: OrgNode[], id: number): OrgNode | null {
  for (const node of nodes) {
    if (node.id === id) return node
    const hit = findNode(node.children || [], id)
    if (hit) return hit
  }
  return null
}

function handleSelect(node: OrgNode) {
  selectedId.value = node.id
  form.value = {
    id: node.id,
    orgCode: node.orgCode,
    orgName: node.orgName,
    parentId: node.parentId,
    orgType: node.orgType || 'dept',
    sortOrder: node.sortOrder,
    isEnabled: node.isEnabled,
    remark: node.remark || '',
    dataValues: [...(node.dataValues || [])]
  }
}

function showAdd(parentId: number) {
  const parent = parentId ? findNode(tree.value, parentId) : null
  const siblings = parent?.children?.length || (parentId === 0 ? tree.value.length : 0)
  form.value = emptyForm(parentId)
  form.value.sortOrder = siblings
  form.value.orgType = parentId === 0 ? 'company' : 'dept'
  if (parent) form.value.orgCode = `${parent.orgCode}-`
}

async function handleSave() {
  if (!form.value.orgCode.trim() || !form.value.orgName.trim()) {
    ElMessage.warning('请填写组织编码和名称')
    return
  }
  saving.value = true
  try {
    const payload: OrgSave = {
      orgCode: form.value.orgCode.trim(),
      orgName: form.value.orgName.trim(),
      parentId: form.value.parentId || 0,
      orgType: form.value.orgType,
      sortOrder: form.value.sortOrder,
      isEnabled: form.value.isEnabled,
      remark: form.value.remark,
      dataValues: form.value.dataValues
    }
    const res = form.value.id ? await updateOrg(form.value.id, payload) : await createOrg(payload)
    if (res.code === 0) {
      ElMessage.success(res.message || '保存成功')
      if (!form.value.id && res.data?.id) selectedId.value = res.data.id
      await loadTree()
    } else {
      ElMessage.error(res.message || '保存失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    saving.value = false
  }
}

async function handleDelete(node: OrgNode) {
  try {
    await ElMessageBox.confirm(`确定删除组织「${node.orgName}」吗？`, '提示', { type: 'warning' })
  } catch {
    return
  }
  const res = await deleteOrg(node.id)
  if (res.code === 0) {
    ElMessage.success('删除成功')
    if (selectedId.value === node.id) {
      selectedId.value = 0
      form.value = emptyForm(0)
    }
    await loadTree()
  } else {
    ElMessage.error(res.message || '删除失败')
  }
}

onMounted(() => loadTree(false))
</script>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; }
.org-node { flex: 1; display: flex; justify-content: space-between; align-items: center; padding-right: 8px; }
.org-name { display: flex; align-items: center; gap: 6px; }
.org-code { color: #909399; font-size: 12px; }
.org-actions { visibility: hidden; }
.org-node:hover .org-actions { visibility: visible; }
.form-hint { font-size: 12px; color: #909399; line-height: 20px; margin-top: 4px; }
</style>
