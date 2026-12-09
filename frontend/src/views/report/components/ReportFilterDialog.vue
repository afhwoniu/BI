<script setup lang="ts">
/**
 * 报表级筛选器（参数角色）的编辑弹窗。角色直接改在传入的数组上，保存报表时随报表配置落库。
 * 形状与面板的筛选器一致：机构/科室传组织节点，服务端翻译成业务取值并核对数据范围。
 */
import { Close, Plus } from '@element-plus/icons-vue'
import type { ReportFilterRole } from '@/views/report/reportConfig'

defineProps<{
  modelValue: boolean
  roles: ReportFilterRole[]
}>()
const emit = defineEmits<{ (e: 'update:modelValue', value: boolean): void }>()

const roleOptions = [
  { label: '自定义', value: 'custom' },
  { label: '时间', value: 'time' },
  { label: '机构', value: 'org' },
  { label: '科室', value: 'dept' },
  { label: '医生', value: 'doctor' }
]
const defaultSourceOptions = [
  { label: '不设默认值', value: '' },
  { label: '固定值', value: 'fixed' },
  { label: '当前用户组织', value: 'currentUserOrg' },
  { label: '本月', value: 'currentMonth' }
]

function filterDefaultApplies(filter: ReportFilterRole, source: string): boolean {
  if (!source) return true
  if (source === 'currentMonth') return filter.type === 'date' || filter.type === 'daterange'
  if (source === 'currentUserOrg' || source === 'currentUserDept') return filter.role === 'org' || filter.role === 'dept'
  return true
}
</script>

<template>
  <el-dialog :model-value="modelValue" title="报表筛选器（参数角色）" width="600px" @update:model-value="emit('update:modelValue', $event)">
    <el-alert type="info" :closable="false" style="margin-bottom: 12px">
      <template #title>
        报表里的图表、表格、面板引用都按这里的筛选器取数；抬头里写 {统计期间} 可以带出时间筛选器的取值。
        机构/科室取值是组织节点，服务端翻译成业务取值并核对数据范围；URL 参数 ?f.角色ID=值 也可以驱动这些筛选器。
      </template>
    </el-alert>
    <el-empty v-if="roles.length === 0" description="还没有筛选器" :image-size="60" />
    <div v-for="(filter, idx) in roles" :key="idx" class="report-filter-config">
      <div class="filter-row">
        <el-input v-model="filter.label" placeholder="显示标签" size="small" />
        <el-icon class="remove-btn" title="删除这个筛选器" @click="roles.splice(idx, 1)"><Close /></el-icon>
      </div>
      <div class="filter-grid">
        <el-select v-model="filter.role" size="small" placeholder="角色">
          <el-option v-for="r in roleOptions" :key="r.value" :label="`角色：${r.label}`" :value="r.value" />
        </el-select>
        <el-select v-model="filter.type" size="small" placeholder="控件">
          <el-option label="输入框" value="input" />
          <el-option label="下拉选择" value="select" />
          <el-option label="日期" value="date" />
          <el-option label="日期范围" value="daterange" />
        </el-select>
      </div>
      <el-input
        v-if="filter.type === 'select'"
        :model-value="Array.isArray(filter.options) ? filter.options.join(',') : (filter.options || '')"
        placeholder="静态选项，逗号分隔（机构/科室自动用组织树）"
        size="small"
        style="margin-top: 4px"
        @update:model-value="(v: string) => filter.options = v.split(',')"
      />
      <div class="filter-flags">
        <el-checkbox v-model="filter.required" size="small">必填</el-checkbox>
        <el-checkbox v-if="filter.type === 'select' || filter.role === 'org' || filter.role === 'dept'" v-model="filter.multi" size="small">多选</el-checkbox>
      </div>
      <el-select v-model="filter.defaultSource" size="small" clearable style="width: 100%; margin-top: 4px" placeholder="默认值">
        <el-option v-for="o in defaultSourceOptions.filter(o => filterDefaultApplies(filter, o.value))" :key="o.value" :label="o.label" :value="o.value" />
      </el-select>
      <el-input v-if="filter.defaultSource === 'fixed'" v-model="filter.defaultValue" placeholder="默认值（多值逗号分隔；机构/科室填组织节点ID）" size="small" style="margin-top: 4px" />
    </div>
    <el-button type="primary" link size="small" :icon="Plus" @click="roles.push({ id: `fr_${Date.now()}`, label: '新筛选器', role: 'custom', type: 'input', options: [] })">添加筛选器</el-button>
    <template #footer>
      <el-button @click="emit('update:modelValue', false)">完成</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.report-filter-config { background: #f5f7fa; border: 1px solid #e4e7ed; border-radius: 6px; padding: 10px; margin-bottom: 10px; }
.filter-row { display: flex; align-items: center; gap: 8px; }
.filter-row .remove-btn { cursor: pointer; color: #909399; flex-shrink: 0; }
.filter-row .remove-btn:hover { color: #f56c6c; }
.filter-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 4px; margin-top: 4px; }
.filter-flags { display: flex; gap: 12px; margin-top: 4px; }
</style>
