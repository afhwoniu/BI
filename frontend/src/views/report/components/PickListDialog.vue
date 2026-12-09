<script setup lang="ts">
/**
 * 选一个图表或面板加进报表：按名称搜索，点一行就选中。
 */
import { computed, ref } from 'vue'
import { Search } from '@element-plus/icons-vue'

export interface PickRow {
  id: number
  name: string
  /** 类型或说明 */
  note?: string
}

const props = defineProps<{
  modelValue: boolean
  title: string
  rows: PickRow[]
  loading?: boolean
}>()
const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'pick', row: PickRow): void
}>()

const keyword = ref('')
const filtered = computed(() => {
  const k = keyword.value.trim().toLowerCase()
  if (!k) return props.rows
  return props.rows.filter(r =>
    String(r.name).toLowerCase().includes(k) || String(r.note || '').toLowerCase().includes(k) || String(r.id) === k
  )
})

function pick(row: PickRow) {
  keyword.value = ''
  emit('pick', row)
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    :title="title"
    width="600px"
    top="8vh"
    @update:model-value="emit('update:modelValue', $event)"
    @open="keyword = ''"
  >
    <el-input v-model="keyword" clearable :prefix-icon="Search" placeholder="按名称、类型或 ID 搜索" style="margin-bottom: 10px" />
    <el-table :data="filtered" v-loading="loading" height="420" highlight-current-row style="cursor: pointer" @row-click="pick">
      <el-table-column prop="id" label="ID" width="80" />
      <el-table-column prop="name" label="名称" show-overflow-tooltip />
      <el-table-column prop="note" label="类型" width="140" show-overflow-tooltip />
    </el-table>
  </el-dialog>
</template>
