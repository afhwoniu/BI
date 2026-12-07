<template>
  <div class="permission-fields">
    <el-row :gutter="12" style="width: 100%">
      <el-col :span="12">
        <el-select
          :model-value="modelValue?.org || ''"
          :placeholder="placeholder"
          :disabled="readonly"
          clearable
          filterable
          style="width: 100%"
          @change="(val: string) => update('org', val)"
        >
          <el-option v-for="option in options" :key="option.value" :label="option.label" :value="option.value" />
        </el-select>
      </el-col>
      <el-col :span="12">
        <el-select
          :model-value="modelValue?.dept || ''"
          :placeholder="placeholder"
          :disabled="readonly"
          clearable
          filterable
          style="width: 100%"
          @change="(val: string) => update('dept', val)"
        >
          <el-option v-for="option in options" :key="option.value" :label="option.label" :value="option.value" />
        </el-select>
      </el-col>
    </el-row>
    <div v-if="!readonly" class="permission-hint">
      角色配了数据范围的账号查询这个数据集时，只能看到其机构 / 科室范围内的行；这里没声明的维度会让这些账号无法查询。
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'

/** 数据集的数据权限声明：哪个输出列是机构列、哪个是科室列 */
export interface PermissionFields {
  org?: string | null
  dept?: string | null
}

const props = defineProps<{
  modelValue?: PermissionFields | null
  /** 数据集的输出列（字段表） */
  fields: { fieldName: string; fieldAlias?: string | null }[]
  readonly?: boolean
}>()

const emit = defineEmits<{ (e: 'update:modelValue', value: PermissionFields): void }>()

const placeholder = computed(() => (props.fields.length ? '不声明' : '保存并同步字段后可选择'))

const options = computed(() =>
  props.fields
    .filter(field => field.fieldName)
    .map(field => ({
      value: field.fieldName,
      label: field.fieldAlias && field.fieldAlias !== field.fieldName ? `${field.fieldAlias}（${field.fieldName}）` : field.fieldName
    }))
)

function update(key: 'org' | 'dept', value: string) {
  emit('update:modelValue', {
    org: key === 'org' ? value || null : props.modelValue?.org ?? null,
    dept: key === 'dept' ? value || null : props.modelValue?.dept ?? null
  })
}
</script>

<style scoped>
.permission-fields { width: 100%; }
.permission-hint { font-size: 12px; color: #909399; line-height: 18px; margin-top: 4px; }
</style>
