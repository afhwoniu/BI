<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Search, Edit, Delete } from '@element-plus/icons-vue'
import { getChartList, deleteChart, getChartUsages, queryChart, type Chart, type ChartQueryResult, type ChartUsage } from '@/api/chart'
import { formatDateTime } from '@/utils/format'
import { useUserStore } from '@/stores/user'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const router = useRouter()
// 新建/设计/删除是设计动作，没有图表设计权限的账号（查看者）不显示入口
const userStore = useUserStore()
const canDesign = computed(() => userStore.can('chart.design'))
const loading = ref(false)
const list = ref<Chart[]>([])
const keyword = ref('')

const chartTypeLabels: Record<string, string> = {
  bar: '柱状图', hbar: '条形图', stacked_bar: '堆叠柱', line: '折线图', area: '面积图',
  pie: '饼图', donut: '环形图', kpi: 'KPI卡', table: '表格', gauge: '仪表盘',
  funnel: '漏斗图', heatmap: '热力矩阵'
}

// 预览弹窗
const previewVisible = ref(false)
const previewChart = ref<Chart | null>(null)
const previewResult = ref<ChartQueryResult | null>(null)
const previewLoading = ref(false)

// 引用弹窗
const usagesVisible = ref(false)
const usagesChart = ref<Chart | null>(null)
const usages = ref<ChartUsage[]>([])
const usagesLoading = ref(false)

const filteredList = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  if (!kw) return list.value
  return list.value.filter(c =>
    c.name.toLowerCase().includes(kw) ||
    (c.datasetName || '').toLowerCase().includes(kw) ||
    (c.remark || '').toLowerCase().includes(kw))
})

onMounted(() => {
  loadList()
})

async function loadList() {
  loading.value = true
  try {
    const res = await getChartList()
    if (res.code === 0) list.value = res.data || []
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

function goDesign(id?: number) {
  router.push({ name: 'ChartDesign', params: id ? { id } : {} })
}

async function openPreview(row: Chart) {
  previewChart.value = row
  previewResult.value = null
  previewVisible.value = true
  previewLoading.value = true
  try {
    const res = await queryChart(row.id)
    if (res.code === 0) previewResult.value = res.data
    else ElMessage.error(res.message || '预览失败')
  } finally {
    previewLoading.value = false
  }
}

async function openUsages(row: Chart) {
  usagesChart.value = row
  usages.value = []
  usagesLoading.value = true
  usagesVisible.value = true
  try {
    const res = await getChartUsages(row.id)
    if (res.code === 0) usages.value = res.data || []
  } finally {
    usagesLoading.value = false
  }
}

const usageTypeLabel: Record<string, string> = { panel: '分析面板', report: '报表', alert: '预警规则' }

async function handleDelete(row: Chart) {
  try {
    const usagesRes = await getChartUsages(row.id)
    const usagesList = usagesRes.code === 0 ? usagesRes.data || [] : []
    if (usagesList.length > 0) {
      await ElMessageBox.confirm(
        `该图表被 ${usagesList.length} 处引用（${usagesList.map(u => `${usageTypeLabel[u.type] || u.type}「${u.name}」`).join('、')}），删除会失败。仍要尝试删除吗？`,
        '无法删除', { type: 'warning', confirmButtonText: '知道了', showCancelButton: false })
      return
    }
    await ElMessageBox.confirm(`确定删除图表「${row.name}」吗？`, '提示', { type: 'warning' })
  } catch {
    return
  }
  try {
    const res = await deleteChart(row.id)
    if (res.code === 0) {
      ElMessage.success('删除成功')
      loadList()
    } else {
      ElMessage.error(res.message || '删除失败')
    }
  } catch (e) {
    console.error(e)
  }
}
</script>

<template>
  <div class="page-container chart-list">
    <el-card>
      <template #header>
        <div class="card-header">
          <span>图表管理</span>
          <div class="header-actions">
            <el-input v-model="keyword" placeholder="搜索名称/数据集/备注" clearable style="width: 240px" :prefix-icon="Search" />
            <el-button v-if="canDesign" type="primary" @click="goDesign()">新建图表</el-button>
          </div>
        </div>
      </template>

      <div v-loading="loading">
        <el-empty v-if="filteredList.length === 0" description="暂无图表" />
        <div v-else class="cards">
          <el-card v-for="row in filteredList" :key="row.id" shadow="hover" class="chart-card">
            <div class="chart-name" :title="row.name">{{ row.name }}</div>
            <div class="chart-meta">
              <el-tag size="small" effect="plain">{{ chartTypeLabels[row.chartType] || row.chartType }}</el-tag>
              <span class="meta-item">{{ row.datasetName || '-' }}</span>
            </div>
            <div class="chart-time">更新于 {{ formatDateTime(row.updatedAt) }}</div>
            <div class="chart-actions">
              <el-button v-if="canDesign" size="small" type="primary" plain :icon="Edit" @click="goDesign(row.id)">设计</el-button>
              <el-button size="small" @click="openPreview(row)">预览</el-button>
              <el-button size="small" @click="openUsages(row)">引用</el-button>
              <el-button v-if="canDesign" size="small" type="danger" plain :icon="Delete" @click="handleDelete(row)">删除</el-button>
            </div>
          </el-card>
        </div>
      </div>
    </el-card>

    <!-- 预览弹窗 -->
    <el-dialog v-model="previewVisible" :title="`预览：${previewChart?.name || ''}`" width="760px" destroy-on-close>
      <div v-loading="previewLoading" style="min-height: 300px">
        <ChartRenderer v-if="previewResult" :type="previewChart?.chartType || 'bar'" :result="previewResult" :height="380" />
      </div>
    </el-dialog>

    <!-- 引用弹窗 -->
    <el-dialog v-model="usagesVisible" :title="`引用位置：${usagesChart?.name || ''}`" width="520px">
      <div v-loading="usagesLoading" style="min-height: 80px">
        <el-empty v-if="usages.length === 0" description="未被引用，可以安全删除" :image-size="60" />
        <ul v-else class="usage-list">
          <li v-for="u in usages" :key="u.type + u.id">
            <el-tag size="small" effect="plain">{{ usageTypeLabel[u.type] || u.type }}</el-tag>
            <span style="margin-left: 8px">{{ u.name }}</span>
          </li>
        </ul>
      </div>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; }
.header-actions { display: flex; gap: 12px; align-items: center; }
.cards {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
  gap: 16px;
}
.chart-card :deep(.el-card__body) { padding: 16px; }
.chart-name {
  font-size: 15px; font-weight: 600; color: #303133;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
  margin-bottom: 8px;
}
.chart-meta { display: flex; align-items: center; gap: 8px; margin-bottom: 6px; }
.meta-item { font-size: 12px; color: #909399; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.chart-time { font-size: 12px; color: #c0c4cc; margin-bottom: 12px; }
.chart-actions { display: flex; gap: 4px; flex-wrap: wrap; }
.usage-list { list-style: none; margin: 0; padding: 0; }
.usage-list li { padding: 6px 0; }
</style>
