<template>
  <div v-if="params.length" class="portal-param-bar" :class="{ 'is-open': mobileOpen }">
    <button type="button" class="ppb-toggle" @click="mobileOpen = !mobileOpen">
      <el-icon><Filter /></el-icon>
      <span>筛选</span>
      <span v-if="activeCount" class="ppb-count">{{ activeCount }}</span>
      <el-icon class="ppb-arrow"><ArrowDown /></el-icon>
    </button>

    <div class="ppb-items">
      <template v-for="p in params" :key="p.code">
        <!-- 统计期间：快捷按钮 + 自定义区间 -->
        <div v-if="p.role === 'time' && p.controlType === 'daterange'" class="ppb-item">
          <button
            v-for="s in shortcuts"
            :key="s.text"
            type="button"
            class="ppb-shortcut"
            :class="{ 'is-active': activeShortcut === s.text }"
            @click="pickShortcut(s)"
          >{{ s.text }}</button>
          <el-date-picker
            :model-value="modelValue[p.code]"
            type="daterange"
            value-format="YYYY-MM-DD"
            :clearable="true"
            size="small"
            start-placeholder="开始"
            end-placeholder="结束"
            style="width: 220px"
            @update:model-value="(v: any) => setValue(p.code, v)"
            @change="emitApply"
          />
        </div>

        <!-- 院区 / 科室：下拉（选项来自组织树，科室随院区级联；匿名走门户令牌接口） -->
        <div v-else-if="p.role === 'org' || p.role === 'dept' || p.controlType === 'select'" class="ppb-item">
          <el-select
            :model-value="modelValue[p.code]"
            :loading="loadingCode === p.code"
            :multiple="!!p.multi"
            collapse-tags
            collapse-tags-tooltip
            clearable
            filterable
            :placeholder="p.name"
            :style="{ width: p.multi ? '200px' : '150px' }"
            size="small"
            @update:model-value="(v: any) => setValue(p.code, v)"
            @change="emitApply"
            @visible-change="(visible: boolean) => visible && loadOptions(p)"
            @focus="optionsFor(p).length || loadOptions(p)"
          >
            <el-option v-for="opt in optionsFor(p)" :key="opt.value" :label="opt.label" :value="opt.value" />
          </el-select>
        </div>

        <!-- 其他控件类型：输入框兜底 -->
        <div v-else class="ppb-item">
          <el-input
            :model-value="modelValue[p.code]"
            clearable
            :placeholder="p.name"
            style="width: 150px"
            size="small"
            @update:model-value="(v: any) => setValue(p.code, v)"
            @keyup.enter="emitApply"
          />
        </div>
      </template>
      <el-button size="small" text type="primary" @click="reset">重置</el-button>
    </div>
  </div>
</template>

<script setup lang="ts">
/**
 * 门户筛选栏（参数中心驱动）：门户设置里配了哪些参数编码，这里就显示哪些控件。
 * 统计期间用快捷按钮（今日/本月/上月/今年/去年）+ 自定义区间；院区/科室下拉随组织树级联。
 * 取值变化由父页面（Portal.vue）写进地址 ?f.编码=值——可收藏、可转发、切换菜单不丢。
 * 匿名访客的选项走 /portal/params/options（要发布令牌）；登录用户走 /params/options。
 */
import { computed, ref, watch } from 'vue'
import { Filter, ArrowDown } from '@element-plus/icons-vue'
import { getParamOptions, getPortalParamOptions, type ParamDef, type ParamOption } from '@/api/param'
import { dateRangeShortcuts } from '@/utils/chartParams'
import { clearCascadeChildren } from '@/utils/filterControls'

const props = defineProps<{
  /** 要显示的参数定义（已按门户筛选组过滤、按排序排好） */
  params: ParamDef[]
  /** 当前取值：参数编码 → 值（时间是 [开始,结束]，多选是数组） */
  modelValue: Record<string, any>
  /** 登录（用 /params/options）还是匿名（用 /portal/params/options + 发布令牌） */
  mode: 'login' | 'token'
  /** 匿名时的发布令牌与访问密码（当前菜单内容的） */
  token?: string
  accessPassword?: string
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: Record<string, any>): void
  (e: 'apply'): void
}>()

const shortcuts = dateRangeShortcuts().filter(s => ['今日', '本月', '上月', '今年', '去年'].includes(s.text))

const mobileOpen = ref(false)
const loadingCode = ref('')
/** 下拉选项：每个参数各自一份缓存（键 = 参数编码），院区/科室/医生互不混用 */
const optionsCache = ref<Map<string, ParamOption[]>>(new Map())

const activeCount = computed(() => props.params.filter(p => {
  const v = props.modelValue[p.code]
  return Array.isArray(v) ? v.length > 0 : v !== undefined && v !== null && v !== ''
}).length)

/** 某个参数当前的选项：数据集/组织树来源从缓存取；固定列表直接用配置 */
function optionsFor(p: ParamDef): ParamOption[] {
  const src = p.options?.source
  if (src === 'orgTree' || src === 'datasetField' || src === 'datasetColumns') {
    return optionsCache.value.get(p.code) || []
  }
  return (p.options?.options || []).map(o => ({ value: o.value, label: o.label || o.value }))
}

/** 当前命中的快捷项文字（地址里的区间正好等于某快捷项时高亮） */
const activeShortcut = computed(() => {
  const timeParam = props.params.find(p => p.role === 'time')
  const v = timeParam ? props.modelValue[timeParam.code] : null
  if (!Array.isArray(v) || v.length !== 2) return ''
  const fmt = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
  for (const s of shortcuts) {
    const [a, b] = s.value()
    if (fmt(a) === v[0] && fmt(b) === v[1]) return s.text
  }
  return ''
})

/** 级联关系（参数编码 → 父参数编码）：父级取值变了要清下游用 */
const cascadeNodes = computed(() => props.params.map(p => ({
  id: p.code, parentParam: p.options?.parentParam, multi: p.multi, type: p.controlType
})))

function setValue(code: string, value: any) {
  const next = { ...props.modelValue, [code]: value }
  // 级联：院区变了，已选的科室/医生清掉，不留下"院区 B + 甲医院的内科"这种对不上的组合
  emit('update:modelValue', clearCascadeChildren(cascadeNodes.value, next, code) ?? next)
}

function emitApply() {
  setTimeout(() => emit('apply'), 0)
}

function pickShortcut(s: { text: string; value: () => [Date, Date] }) {
  const timeParam = props.params.find(p => p.role === 'time')
  if (!timeParam) return
  const fmt = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
  const [a, b] = s.value()
  // 再点一次同一个快捷项 = 取消
  if (activeShortcut.value === s.text) setValue(timeParam.code, [])
  else setValue(timeParam.code, [fmt(a), fmt(b)])
  emitApply()
}

function reset() {
  const cleared: Record<string, any> = {}
  for (const p of props.params) cleared[p.code] = p.multi ? [] : undefined
  emit('update:modelValue', cleared)
  emitApply()
}

/** 级联父取值：院区参数的当前值（作为科室选项的过滤条件传给服务端） */
function parentValues(): Record<string, string[]> {
  const result: Record<string, string[]> = {}
  for (const p of props.params) {
    if (!p.options?.parentParam) continue
    const raw = props.modelValue[p.options.parentParam]
    const list = Array.isArray(raw) ? raw : raw ? [raw] : []
    result[p.options.parentParam] = list.map(String)
  }
  return result
}

async function loadOptions(p: ParamDef) {
  const src = p.options?.source
  if (src !== 'orgTree' && src !== 'datasetField' && src !== 'datasetColumns') return
  if (optionsCache.value.has(p.code) && !p.options?.parentParam) return
  loadingCode.value = p.code
  try {
    const parents = parentValues()
    const res = props.mode === 'login'
      ? await getParamOptions(p.code, parents)
      : await getPortalParamOptions(p.code, props.token || '', props.accessPassword || undefined, parents)
    if (res.code === 0) optionsCache.value.set(p.code, res.data || [])
  } catch { /* 选项加载失败：下拉为空，不弹全局提示 */ }
  finally { loadingCode.value = '' }
}

// 带着取值打开页面（收藏/转发的链接）：预加载有值参数的选项，下拉回显显示名称而不是节点ID
watch(() => props.params, () => {
  for (const p of props.params) {
    const v = props.modelValue[p.code]
    if (Array.isArray(v) ? v.length : v) loadOptions(p)
  }
}, { immediate: true, deep: false })

// 级联：院区取值变了，科室的选项缓存作废（下次展开按新院区取）
watch(() => JSON.stringify(props.modelValue), (next, prev) => {
  if (next === prev) return
  for (const p of props.params) {
    if (!p.options?.parentParam) continue
    const parentCode = p.options.parentParam
    const before = prev ? JSON.parse(prev)[parentCode] : undefined
    const now = props.modelValue[parentCode]
    if (JSON.stringify(before) !== JSON.stringify(now)) optionsCache.value.delete(p.code)
  }
}, { immediate: false })
</script>

<style scoped>
.portal-param-bar {
  display: flex;
  align-items: center;
  gap: 12px;
  background: #fff;
  border-bottom: 1px solid #e4e7ed;
  padding: 8px 20px;
  flex-wrap: wrap;
  position: sticky;
  top: 0;
  z-index: 15;
}
.ppb-items { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
.ppb-item { display: flex; align-items: center; gap: 4px; }

/* 统计期间快捷按钮 */
.ppb-shortcut {
  border: 1px solid #dcdfe6;
  background: #fff;
  color: #606266;
  border-radius: 4px;
  padding: 4px 10px;
  font-size: 12px;
  cursor: pointer;
  transition: all 0.15s;
}
.ppb-shortcut:hover { color: #1d7dfa; border-color: #1d7dfa; }
.ppb-shortcut.is-active { background: #1d7dfa; border-color: #1d7dfa; color: #fff; }

/* 手机：收成一行"筛选"，点开展开 */
.ppb-toggle { display: none; align-items: center; gap: 4px; border: 1px solid #dcdfe6; background: #fff; border-radius: 4px; padding: 4px 10px; font-size: 13px; color: #606266; cursor: pointer; }
.ppb-count { background: #1d7dfa; color: #fff; border-radius: 8px; font-size: 11px; padding: 0 6px; }
@media (max-width: 768px) {
  .portal-param-bar { padding: 6px 12px; }
  .ppb-toggle { display: inline-flex; }
  .ppb-items { display: none; width: 100%; padding-top: 8px; }
  .portal-param-bar.is-open .ppb-items { display: flex; }
  .portal-param-bar.is-open .ppb-item { flex: 1 1 100%; }
  .portal-param-bar.is-open :deep(.el-select),
  .portal-param-bar.is-open :deep(.el-input),
  .portal-param-bar.is-open :deep(.el-date-editor) { width: 100% !important; }
  .ppb-arrow { transition: transform 0.2s; }
  .is-open .ppb-arrow { transform: rotate(180deg); }
}
</style>
