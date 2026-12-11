<template>
  <div v-if="roles.length > 0" class="param-filter-bar" :class="{ 'is-stacked': stacked }">
    <template v-for="fr in roles" :key="fr.id">
      <div class="filter-item">
        <span class="filter-label">
          <span v-if="fr.required" class="required-mark">*</span>{{ fr.label }}
        </span>

        <!-- 机构 / 科室（或选项来源=组织树）：选组织节点，取值是节点ID，服务端翻译成业务取值 -->
        <el-tree-select
          v-if="isOrgRole(fr) || fr.optionsSource === 'orgTree'"
          :model-value="modelValue[fr.id]"
          :data="orgTreeData"
          :props="{ label: 'name', children: 'children' }"
          node-key="id"
          value-key="id"
          check-strictly
          clearable
          :multiple="!!fr.multi"
          :render-after-expand="false"
          :placeholder="`选择${fr.label}`"
          :style="{ width: fr.multi ? '220px' : '170px' }"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @change="emitApply"
        />

        <!-- 下拉：选项来源 = 参数中心（引用式，支持两列取值与级联）/ 数据集字段去重值 -->
        <el-select
          v-else-if="fr.type === 'select' && (fr.paramCode || fr.optionsSource === 'datasetField')"
          :model-value="modelValue[fr.id]"
          :loading="optionsLoadingKey === fr.id"
          :multiple="!!fr.multi"
          collapse-tags
          collapse-tags-tooltip
          clearable
          filterable
          :placeholder="`选择${fr.label}`"
          style="width: 170px"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @change="emitApply"
          @visible-change="(visible: boolean) => visible && loadOptions(fr)"
        >
          <el-option v-for="opt in optionsFor(fr)" :key="opt.value" :label="opt.label" :value="opt.value" />
        </el-select>

        <!-- 下拉：静态选项 -->
        <el-select
          v-else-if="fr.type === 'select'"
          :model-value="modelValue[fr.id]"
          :multiple="!!fr.multi"
          collapse-tags
          collapse-tags-tooltip
          clearable
          :placeholder="`选择${fr.label}`"
          style="width: 160px"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @change="emitApply"
        >
          <el-option v-for="opt in fr.options || []" :key="opt" :label="opt" :value="opt" />
        </el-select>

        <el-date-picker
          v-else-if="fr.type === 'date'"
          :model-value="modelValue[fr.id]"
          type="date"
          value-format="YYYY-MM-DD"
          clearable
          placeholder="选择日期"
          style="width: 140px"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @change="emitApply"
        />
        <el-date-picker
          v-else-if="fr.type === 'daterange'"
          :model-value="modelValue[fr.id]"
          type="daterange"
          value-format="YYYY-MM-DD"
          :shortcuts="dateShortcuts"
          clearable
          start-placeholder="开始"
          end-placeholder="结束"
          style="width: 240px"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @change="emitApply"
        />
        <el-input
          v-else
          :model-value="modelValue[fr.id]"
          clearable
          :placeholder="`输入${fr.label}`"
          style="width: 150px"
          size="small"
          @update:model-value="(v: any) => setValue(fr.id, v)"
          @keyup.enter="emitApply"
        />
      </div>
    </template>
    <slot />
  </div>
</template>

<script setup lang="ts">
import { ref, onMounted, computed, watch } from 'vue'
import type { FilterRole } from '@/api/panel'
import { getOrgTree, type OrgNode } from '@/api/system'
import { getDatasetValues } from '@/api/dataset'
import { getParamOptions, type ParamOption } from '@/api/param'
import { dateRangeShortcuts } from '@/utils/chartParams'

/**
 * 参数筛选栏（阶段5 参数统一）：面板、报表、大屏共用的筛选器编辑控件。
 * 机构/科室选组织节点（取值是节点ID）；必填项带星号；多选按角色配置。
 * 日期范围控件带快捷项（今日/本月/上月/今年等，与后端默认值规则同一套区间语义）。
 * 引用式参数（paramCode 有值）：选项走参数中心的取值接口，支持两列取值（值/显示名）与级联
 * （父参数的取值变化时，重新加载自己的选项）。
 * stacked：手机上用——每个筛选器占一整行，标签在上、控件撑满宽度。
 */
const props = defineProps<{
  roles: FilterRole[]
  modelValue: Record<string, any>
  stacked?: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: Record<string, any>): void
  (e: 'apply'): void
}>()

const dateShortcuts = dateRangeShortcuts()

function isOrgRole(fr: FilterRole) {
  return fr.role === 'org' || fr.role === 'dept'
}

function setValue(id: string, value: any) {
  emit('update:modelValue', { ...props.modelValue, [id]: value })
}

function emitApply() {
  // el-select/tree-select 的 change 与 update 事件同帧触发，稍等模型落定再通知刷新
  setTimeout(() => emit('apply'), 0)
}

// ---------- 组织树（机构/科室选择） ----------
interface OrgTreeItem { id: number; name: string; children: OrgTreeItem[] }
const orgTreeData = ref<OrgTreeItem[]>([])

function toTree(nodes: OrgNode[]): OrgTreeItem[] {
  return (nodes || []).map(n => ({ id: n.id, name: n.orgName, children: toTree(n.children || []) }))
}

// ---------- 数据集/参数中心选项（按需加载 + 缓存） ----------
const optionsCache = ref<Map<string, ParamOption[]>>(new Map())
const optionsLoadingKey = ref('')

/** 静态选项转成统一形状；数据集/参数中心来源从缓存取 */
function optionsFor(fr: FilterRole): ParamOption[] {
  if (fr.paramCode || fr.optionsSource === 'datasetField') return optionsCache.value.get(fr.id) || []
  return (fr.options || []).map(o => ({ value: o, label: o }))
}

/** 级联：父参数的当前取值（值可能是数组/标量/节点ID，统一成字符串数组） */
function parentValuesOf(fr: FilterRole): Record<string, string[]> {
  if (!fr.parentParam) return {}
  const raw = props.modelValue[fr.parentParam]
  const list = Array.isArray(raw) ? raw : raw !== undefined && raw !== null && raw !== '' ? [raw] : []
  return { [fr.parentParam]: list.map(String) }
}

async function loadOptions(fr: FilterRole) {
  if (optionsLoadingKey.value === fr.id && optionsCache.value.has(fr.id)) return
  optionsLoadingKey.value = fr.id
  try {
    if (fr.paramCode) {
      // 引用式参数：走参数中心取值（组织树/数据集/级联都在服务端解析）
      const res = await getParamOptions(fr.paramCode, parentValuesOf(fr))
      if (res.code === 0) optionsCache.value.set(fr.id, res.data || [])
    } else if (fr.optionsDatasetId && fr.optionsField) {
      // 旧式：数据集字段去重值（单列，值即显示名）
      const res = await getDatasetValues(fr.optionsDatasetId, fr.optionsField)
      if (res.code === 0) optionsCache.value.set(fr.id, (res.data || []).map(v => ({ value: v, label: v })))
    }
  } finally {
    optionsLoadingKey.value = ''
  }
}

// 级联：父参数取值变了，清掉子参数的选项缓存并重载有缓存的（界面上一次只开一个下拉，按需刷新）
const parentSignature = computed(() => {
  const sig: Record<string, string> = {}
  for (const fr of props.roles) {
    if (!fr.parentParam) continue
    const vals = parentValuesOf(fr)[fr.parentParam] || []
    sig[fr.id] = vals.join(',')
  }
  return JSON.stringify(sig)
})
let firstParentRun = true
watch(parentSignature, () => {
  if (firstParentRun) { firstParentRun = false; return }
  for (const fr of props.roles) {
    if (!fr.parentParam) continue
    optionsCache.value.delete(fr.id)
    if (optionsCache.value.has(fr.id) || props.modelValue[fr.id] != null) loadOptions(fr)
  }
})

onMounted(async () => {
  if (props.roles.some(fr => isOrgRole(fr) || fr.optionsSource === 'orgTree')) {
    try {
      const res = await getOrgTree()
      if (res.code === 0) orgTreeData.value = toTree(res.data || [])
    } catch (e) {
      console.warn('加载组织树失败', e)
    }
  }
  for (const fr of props.roles) {
    if (fr.type === 'select' && (fr.paramCode || fr.optionsSource === 'datasetField')) loadOptions(fr)
  }
})
</script>

<style scoped>
.param-filter-bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
.filter-item { display: flex; align-items: center; gap: 6px; }
.filter-label { font-size: 13px; color: #606266; white-space: nowrap; }
.required-mark { color: #f56c6c; margin-right: 2px; }

/* 手机：一个筛选器一行，控件撑满 */
.param-filter-bar.is-stacked { flex-direction: column; align-items: stretch; }
.param-filter-bar.is-stacked .filter-item { flex-direction: column; align-items: stretch; gap: 4px; }
.param-filter-bar.is-stacked .filter-label { font-size: 14px; }
.param-filter-bar.is-stacked :deep(.el-select),
.param-filter-bar.is-stacked :deep(.el-input),
.param-filter-bar.is-stacked :deep(.el-date-editor) { width: 100% !important; }
</style>
