<template>
  <div
    v-if="shownRoles.length > 0"
    class="param-filter-bar"
    :class="{ 'is-stacked': stacked, 'is-dark': dark, 'is-compact': compact }"
    :style="dark && accent ? { '--pf-accent': accent } : undefined"
  >
    <template v-for="fr in shownRoles" :key="fr.id">
      <div class="filter-item">
        <span class="filter-label">
          <span v-if="fr.required" class="required-mark">*</span>{{ fr.label }}
        </span>

        <!-- 旧式的机构/科室筛选器（登录态）：选组织节点，取值是节点ID，服务端翻译成业务取值 -->
        <el-tree-select
          v-if="kindOf(fr) === 'tree'"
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
          :style="{ width: px(fr.multi ? widths.treeMulti : widths.tree) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
          @change="emitApply"
        />

        <!-- 下拉：选项按参数编码从参数中心取（引用式参数；匿名页面的旧式机构/科室），支持级联；
             旧式"数据集字段去重值"也走这里 -->
        <el-select
          v-else-if="kindOf(fr) === 'remote-select'"
          :model-value="modelValue[fr.id]"
          :loading="loadingKey === fr.id && optionsFor(fr).length === 0"
          :multiple="!!fr.multi"
          collapse-tags
          collapse-tags-tooltip
          clearable
          filterable
          :placeholder="`选择${fr.label}`"
          :style="{ width: px(fr.multi ? widths.remoteMulti : widths.remote) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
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
          :style="{ width: px(widths.static) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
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
          :style="{ width: px(widths.date) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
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
          :style="{ width: px(widths.range) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
          @change="emitApply"
        />
        <el-input
          v-else
          :model-value="modelValue[fr.id]"
          clearable
          :placeholder="`输入${fr.label}`"
          :style="{ width: px(widths.input) }"
          size="small"
          @update:model-value="(v: any) => setValue(fr, v)"
          @keyup.enter="emitApply"
        />
      </div>
    </template>
    <slot />
  </div>
</template>

<script setup lang="ts">
import { ref, computed, watch } from 'vue'
import type { FilterRole } from '@/api/panel'
import { getOrgTree, type OrgNode } from '@/api/system'
import { getDatasetValues } from '@/api/dataset'
import { getParamOptions, getPortalParamOptions, type ParamOption } from '@/api/param'
import { dateRangeShortcuts, hasValue } from '@/utils/chartParams'
import {
  filterControlKind, remoteOptionSource, clearCascadeChildren, renderedFilterRoles, rememberOptionLabels
} from '@/utils/filterControls'

/**
 * 参数筛选栏：面板、报表、大屏共用的筛选控件。
 *  - 引用式参数（参数中心）按编码取选项：按角色过滤过的值域 + 级联（院区变了，科室只列该院区的）；
 *  - 面板自己建的旧式机构/科室筛选器在登录态选组织节点；
 *  - 级联：父级取值一变，下游已填的取值一并清掉（不然会出现"院区 B + 甲医院的内科"这种对不上的组合）；
 *  - 匿名页面（发布令牌）传 token：选项走门户接口——匿名时调登录接口会被当成登录过期踢到登录页；
 *  - dark：深色页面（大屏）用，控件配色跟着变；stacked：手机上用，每个筛选器占一整行；
 *  - compact：紧凑模式（大屏标题栏里用），控件窄一些。
 * 日期范围控件带快捷项（今日/本月/上月/今年等，与后端默认值规则同一套区间语义）。
 */
const props = defineProps<{
  roles: FilterRole[]
  modelValue: Record<string, any>
  stacked?: boolean
  /** 紧凑模式（大屏标题栏里横向空间紧）：控件窄一些、间距小一些 */
  compact?: boolean
  /** 深色页面用：标签文字与控件配色跟着变 */
  dark?: boolean
  /** 深色页面的主题色（控件边框/聚焦色跟着主题走） */
  accent?: string
  /** 匿名访问的发布令牌（有值 = 选项走门户接口） */
  token?: string
  /** 匿名访问的访问密码 */
  accessPassword?: string
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: Record<string, any>): void
  (e: 'apply'): void
}>()

const dateShortcuts = dateRangeShortcuts()

/** 各控件的宽度（像素）：紧凑模式窄一些 */
const widths = computed(() => props.compact
  ? { tree: 150, treeMulti: 190, remote: 130, remoteMulti: 170, static: 130, date: 120, range: 200, input: 120 }
  : { tree: 170, treeMulti: 220, remote: 170, remoteMulti: 200, static: 160, date: 140, range: 240, input: 150 })
const px = (n: number) => n + 'px'

/** 引用的参数已被删除/停用的条目不画控件 */
const shownRoles = computed(() => renderedFilterRoles(props.roles))

/** 匿名页面：没有登录态，选项只能走门户接口 */
const anonymous = computed(() => !!props.token)

function kindOf(fr: FilterRole) {
  return filterControlKind(fr, anonymous.value)
}

function setValue(fr: FilterRole, value: any) {
  const next = { ...props.modelValue, [fr.id]: value }
  // 级联：父级的值变了，下游已填的值清掉（和这次的改动一起发给父组件，随后的一次刷新就都对上了）
  emit('update:modelValue', clearCascadeChildren(props.roles, next, fr.id) ?? next)
}

function emitApply() {
  // el-select/tree-select 的 change 与 update 事件同帧触发，稍等模型落定再通知刷新
  setTimeout(() => emit('apply'), 0)
}

// ---------- 组织树（旧式机构/科室筛选器，仅登录态） ----------
interface OrgTreeItem { id: number; name: string; children: OrgTreeItem[] }
const orgTreeData = ref<OrgTreeItem[]>([])

function toTree(nodes: OrgNode[]): OrgTreeItem[] {
  return (nodes || []).map(n => ({ id: n.id, name: n.orgName, children: toTree(n.children || []) }))
}

// ---------- 服务端选项（按需加载 + 缓存；级联的子参数每次展开按当前父取值重取） ----------
const optionsCache = ref<Map<string, ParamOption[]>>(new Map())
const loadingKey = ref('')
/** 每个筛选器最近一次取值的序号：先发后到时不让旧结果盖掉新的 */
const loadSeq = new Map<string, number>()

function optionsFor(fr: FilterRole): ParamOption[] {
  return optionsCache.value.get(fr.id) || []
}

/** 级联：父参数的当前取值（值可能是数组/标量/节点ID，统一成字符串数组） */
function parentValuesOf(fr: FilterRole): Record<string, string[]> {
  if (!fr.parentParam) return {}
  const raw = props.modelValue[fr.parentParam]
  const list = Array.isArray(raw) ? raw : raw !== undefined && raw !== null && raw !== '' ? [raw] : []
  return { [fr.parentParam]: list.map(String) }
}

async function loadOptions(fr: FilterRole) {
  const src = remoteOptionSource(fr, anonymous.value)
  if (!src) return
  const seq = (loadSeq.get(fr.id) || 0) + 1
  loadSeq.set(fr.id, seq)
  loadingKey.value = fr.id
  try {
    let options: ParamOption[] | null = null
    if (src.kind === 'param') {
      const res = anonymous.value
        ? await getPortalParamOptions(src.code, props.token!, props.accessPassword || undefined, parentValuesOf(fr))
        : await getParamOptions(src.code, parentValuesOf(fr))
      if (res.code === 0) options = res.data || []
    } else {
      // 旧式：数据集字段去重值（单列，值即显示名）
      const res = await getDatasetValues(src.datasetId, src.field)
      if (res.code === 0) options = (res.data || []).map(v => ({ value: v, label: v }))
    }
    if (loadSeq.get(fr.id) === seq && options) {
      optionsCache.value.set(fr.id, options)
      // 记下显示名：「当前生效的筛选」标签上要显示名称而不是节点编号
      rememberOptionLabels(fr.id, options)
    }
  } catch {
    // 选项加载失败：下拉为空，不在这里另弹提示（请求层已提示过）
  } finally {
    if (loadSeq.get(fr.id) === seq) loadingKey.value = ''
  }
}

// 级联：父参数取值变了 → 子参数的选项缓存作废，原来有缓存的或有取值的（要回显名称）立刻重取
const parentSignature = computed(() => {
  const sig: Record<string, string> = {}
  for (const fr of shownRoles.value) {
    if (!fr.parentParam) continue
    sig[fr.id] = (parentValuesOf(fr)[fr.parentParam] || []).join(',')
  }
  return JSON.stringify(sig)
})
watch(parentSignature, () => {
  for (const fr of shownRoles.value) {
    if (!fr.parentParam) continue
    const had = optionsCache.value.has(fr.id)
    optionsCache.value.delete(fr.id)
    if (had || hasValue(props.modelValue[fr.id], fr)) loadOptions(fr)
  }
})

// 筛选器一到位就把选项取好，展开即有。不能只在挂载时取一次：
// 面板的筛选器是面板加载完才到的（实开时抓到过：电脑端面板页首次展开显示"无数据"）。
watch(shownRoles, async (roles) => {
  if (!anonymous.value && roles.some(fr => kindOf(fr) === 'tree') && orgTreeData.value.length === 0) {
    try {
      const res = await getOrgTree()
      if (res.code === 0) {
        orgTreeData.value = toTree(res.data || [])
        // 组织树选择器：记下节点编号 → 名称，标签上显示名称
        const flat: { value: string; label: string }[] = []
        const walk = (nodes: OrgTreeItem[]) => { for (const n of nodes) { flat.push({ value: String(n.id), label: n.name }); walk(n.children || []) } }
        walk(orgTreeData.value)
        for (const fr of shownRoles.value) if (kindOf(fr) === 'tree') rememberOptionLabels(fr.id, flat)
      }
    } catch (e) {
      console.warn('加载组织树失败', e)
    }
  }
  for (const fr of roles) {
    if (kindOf(fr) === 'remote-select' && !optionsCache.value.has(fr.id)) loadOptions(fr)
  }
}, { immediate: true })
</script>

<style scoped lang="scss">
.param-filter-bar { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
.filter-item { display: flex; align-items: center; gap: 6px; }
.param-filter-bar.is-compact { gap: 8px; }
.param-filter-bar.is-compact .filter-item { gap: 4px; }
.filter-label { font-size: 13px; color: #606266; white-space: nowrap; }
.required-mark { color: #f56c6c; margin-right: 2px; }

/* 手机：一个筛选器一行，控件撑满 */
.param-filter-bar.is-stacked { flex-direction: column; align-items: stretch; }
.param-filter-bar.is-stacked .filter-item { flex-direction: column; align-items: stretch; gap: 4px; }
.param-filter-bar.is-stacked .filter-label { font-size: 14px; }
.param-filter-bar.is-stacked :deep(.el-select),
.param-filter-bar.is-stacked :deep(.el-input),
.param-filter-bar.is-stacked :deep(.el-date-editor) { width: 100% !important; }

/* 深色页面（大屏深色主题）：半透明深底 + 主题色描边，文字浅色；主题色由父组件通过 --pf-accent 给（默认蓝） */
.param-filter-bar.is-dark {
  --pf-accent: #409eff;
  .filter-label { color: #dbeafe; }
  :deep(.el-input__wrapper),
  :deep(.el-select__wrapper) {
    background-color: rgba(8, 30, 60, 0.72);
    box-shadow: 0 0 0 1px color-mix(in srgb, var(--pf-accent) 40%, transparent) inset;
  }
  :deep(.el-input__wrapper.is-focus),
  :deep(.el-select__wrapper.is-focused),
  :deep(.el-select__wrapper.filtering) {
    box-shadow: 0 0 0 1px var(--pf-accent) inset;
  }
  :deep(.el-input__inner),
  :deep(.el-select__selected-item),
  :deep(.el-select__input),
  :deep(.el-range-input) { color: #e8f6ff; }
  :deep(.el-input__inner::placeholder),
  :deep(.el-range-input::placeholder) { color: rgba(168, 214, 255, 0.55); }
  :deep(.el-select__placeholder.is-transparent) { color: rgba(168, 214, 255, 0.55); }
  :deep(.el-select__caret),
  :deep(.el-input__icon),
  :deep(.el-range__icon),
  :deep(.el-range__close-icon) { color: rgba(150, 210, 255, 0.85); }
  :deep(.el-range-separator) { color: rgba(168, 214, 255, 0.7); }
  // 多选时选中的标签
  :deep(.el-tag) {
    background-color: color-mix(in srgb, var(--pf-accent) 16%, transparent);
    border-color: color-mix(in srgb, var(--pf-accent) 40%, transparent);
    color: #d9f1ff;
  }
}
</style>
