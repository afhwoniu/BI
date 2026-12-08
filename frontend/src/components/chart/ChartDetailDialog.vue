<template>
  <!-- 宽度随屏幕收：手机上不超出屏幕 -->
  <el-dialog v-model="visible" :title="`明细：${chartName || ''}`" width="min(860px, 94vw)" destroy-on-close @closed="onClosed">
    <div v-if="pending?.length" class="detail-pending">
      <el-empty :image-size="70" :description="`请选择${pending.join('、')}后再查看明细`" />
    </div>
    <template v-else>
      <el-table :data="rows" v-loading="loading" size="small" max-height="420" stripe border>
        <el-table-column
          v-for="col in columns"
          :key="col"
          :prop="col"
          :label="col"
          min-width="110"
          show-overflow-tooltip
        />
      </el-table>
      <div class="detail-footer">
        <span class="detail-total">共 {{ total }} 行</span>
        <el-pagination
          v-model:current-page="page"
          :page-size="pageSize"
          :total="total"
          layout="prev, pager, next"
          @current-change="load"
        />
      </div>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { getChartDetailRows, type ChartDetailResult, type ChartParam, type FilterCondition } from '@/api/chart'

/**
 * 查看明细弹窗（阶段6）：图表声明明细数据集后，点类目看明细行。
 * 参数（角色语义）与筛选（已按"图表字段 → 明细字段"映射换算）由调用方传入——总是当前全部条件，时间范围不丢。
 */
const props = defineProps<{
  chartId: number
  chartName?: string
  params: ChartParam[]
  /** 已经换算成明细数据集字段名的筛选 */
  filters: FilterCondition[]
}>()

const visible = defineModel<boolean>({ default: false })

const loading = ref(false)
const columns = ref<string[]>([])
const rows = ref<Record<string, any>[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = 50
const pending = ref<string[] | null>(null)

watch(visible, v => {
  if (v) {
    page.value = 1
    pending.value = null
    load()
  }
})

function onClosed() {
  rows.value = []
  columns.value = []
}

async function load() {
  if (!props.chartId) return
  loading.value = true
  try {
    const res = await getChartDetailRows(props.chartId, {
      params: props.params,
      filters: props.filters,
      page: page.value,
      pageSize
    })
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        pending.value = res.data.pendingParams
        rows.value = []
        return
      }
      const d: ChartDetailResult = res.data
      columns.value = d.columns
      rows.value = d.rows
      total.value = d.total
    } else {
      ElMessage.error(res.message || '明细查询失败')
    }
  } catch (e) {
    console.error(e)
    ElMessage.error('明细查询失败')
  } finally {
    loading.value = false
  }
}
</script>

<style scoped>
.detail-footer { display: flex; justify-content: space-between; align-items: center; margin-top: 10px; }
.detail-total { font-size: 13px; color: #606266; }
.detail-pending { min-height: 200px; display: flex; align-items: center; justify-content: center; }
</style>
