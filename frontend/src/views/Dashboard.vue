<template>
  <div class="dashboard">
    <h2>欢迎使用智能BI可视化平台</h2>
    <el-row :gutter="20" class="stats-row">
      <el-col :span="4" v-for="item in stats" :key="item.title">
        <el-card shadow="hover" class="stat-card" role="button" @click="router.push(item.path)">
          <div class="stat-icon" :style="{ background: item.color }">
            <el-icon :size="28"><component :is="item.icon" /></el-icon>
          </div>
          <div class="stat-info">
            <div class="count">{{ item.count ?? '—' }}</div>
            <div class="title">{{ item.title }}</div>
          </div>
        </el-card>
      </el-col>
    </el-row>

    <el-row :gutter="20" style="margin-top: 20px;">
      <el-col :span="16">
        <el-card>
          <template #header>快捷入口</template>
          <div class="quick-links">
            <el-button v-for="q in quickLinks" :key="q.path" size="large" @click="router.push(q.path)">
              <el-icon style="margin-right: 6px"><component :is="q.icon" /></el-icon>{{ q.title }}
            </el-button>
          </div>
        </el-card>
        <el-card v-if="recent.length" style="margin-top: 20px;">
          <template #header>最近打开</template>
          <div class="recent-list">
            <el-tag
              v-for="r in recentResolved"
              :key="`${r.type}-${r.id}`"
              class="recent-tag"
              :type="r.type === 'chart' ? 'warning' : r.type === 'panel' ? 'danger' : 'success'"
              size="large"
              @click="openRecent(r)"
            >
              {{ r.type === 'chart' ? '图表' : r.type === 'panel' ? '面板' : '报表' }} · {{ r.name || `#${r.id}` }}
            </el-tag>
          </div>
        </el-card>
      </el-col>
      <el-col :span="8">
        <el-card>
          <template #header>
            <span>系统信息</span>
          </template>
          <el-descriptions :column="1" border size="small">
            <el-descriptions-item label="系统版本">V5.0.0</el-descriptions-item>
            <el-descriptions-item label="后端框架">.NET 9 + PostgreSQL</el-descriptions-item>
            <el-descriptions-item label="前端框架">Vue 3 + Element Plus + ECharts</el-descriptions-item>
          </el-descriptions>
        </el-card>
      </el-col>
    </el-row>
  </div>
</template>

<script setup lang="ts">
/**
 * 工作台首页（门户与菜单方案 3.8）：
 * - 统计卡是真实数量（按账号的查看权限逐类显示；以前是写死的假数）；
 * - 快捷入口按设计权限显示；最近打开记在浏览器里（路由 afterEach 写，最多 8 条）。
 */
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useUserStore } from '@/stores/user'
import { getDatasourceList } from '@/api/datasource'
import { getDatasetList } from '@/api/dataset'
import { getChartList } from '@/api/chart'
import { getPanelList } from '@/api/panel'
import { getReportList } from '@/api/report'
import { RECENT_KEY } from '@/utils/entry'

const router = useRouter()
const userStore = useUserStore()

const counts = ref<{ datasource: number | null; dataset: number | null; chart: number | null; panel: number | null; report: number | null }>({
  datasource: null, dataset: null, chart: null, panel: null, report: null
})

const stats = computed(() => [
  { title: '数据源', count: counts.value.datasource, icon: 'Connection', color: '#409eff', path: '/datasource' },
  { title: '数据集', count: counts.value.dataset, icon: 'Grid', color: '#67c23a', path: '/dataset' },
  { title: '图表', count: counts.value.chart, icon: 'PieChart', color: '#e6a23c', path: '/chart' },
  { title: '分析面板', count: counts.value.panel, icon: 'DataBoard', color: '#f56c6c', path: '/panel' },
  { title: '报表', count: counts.value.report, icon: 'Document', color: '#909399', path: '/report' }
])

const quickLinks = computed(() => {
  const q: { path: string; icon: string; title: string }[] = []
  if (userStore.can('chart.design')) q.push({ path: '/chart/design', icon: 'PieChart', title: '新建图表' })
  if (userStore.can('panel.design')) q.push({ path: '/panel/design', icon: 'DataBoard', title: '新建面板' })
  if (userStore.can('dataset.design')) q.push({ path: '/dataset', icon: 'Grid', title: '新建数据集' })
  if (userStore.can('report.view')) q.push({ path: '/report', icon: 'Document', title: '报表管理' })
  if (userStore.can('portal.view')) q.push({ path: '/portal', icon: 'DataAnalysis', title: '进入门户' })
  return q
})

// 图表/面板/报表的列表还兼着给「最近打开」对名字用
const chartList = ref<{ id: number; name: string }[]>([])
const panelList = ref<{ id: number; name: string }[]>([])
const reportList = ref<{ id: number; name: string }[]>([])

interface RecentEntry { type: 'chart' | 'panel' | 'report'; id: number; at: number }
const recent = ref<RecentEntry[]>([])

const recentResolved = computed(() => recent.value.map(r => ({
  ...r,
  name: (r.type === 'chart' ? chartList.value : r.type === 'panel' ? panelList.value : reportList.value)
    .find(x => x.id === r.id)?.name
})))

function openRecent(r: { type: string; id: number }) {
  if (r.type === 'chart') router.push(`/chart/design/${r.id}`)
  else if (r.type === 'panel') router.push(`/panel/preview/${r.id}`)
  else router.push(`/report/view/${r.id}`)
}

function loadRecent() {
  try {
    const raw = JSON.parse(localStorage.getItem(RECENT_KEY) || '[]')
    recent.value = Array.isArray(raw) ? raw.slice(0, 8) : []
  } catch { recent.value = [] }
}

onMounted(() => {
  loadRecent()
  // 没有查看权限的类型不去请求（列表接口会 403），统计上显示「—」
  if (userStore.can('datasource.view')) getDatasourceList().then(r => { if (r.code === 0) counts.value.datasource = (r.data || []).length }).catch(() => {})
  if (userStore.can('dataset.view')) getDatasetList().then(r => { if (r.code === 0) counts.value.dataset = (r.data || []).length }).catch(() => {})
  if (userStore.can('chart.view')) getChartList().then(r => { if (r.code === 0) { const list = r.data || []; counts.value.chart = list.length; chartList.value = list.map(c => ({ id: c.id, name: c.name })) } }).catch(() => {})
  if (userStore.can('panel.view')) getPanelList().then(r => { if (r.code === 0) { const list = r.data || []; counts.value.panel = list.length; panelList.value = list.map(p => ({ id: p.id, name: p.name })) } }).catch(() => {})
  if (userStore.can('report.view')) getReportList().then(r => { if (r.code === 0) { const list = r.data || []; counts.value.report = list.length; reportList.value = list.map(x => ({ id: x.id, name: x.name })) } }).catch(() => {})
})
</script>

<style scoped>
.dashboard { padding: 4px; }
.stats-row { margin-top: 20px; }
.stat-card { cursor: pointer; }
.stat-card :deep(.el-card__body) { display: flex; align-items: center; gap: 14px; }
.stat-icon { width: 56px; height: 56px; border-radius: 8px; display: flex; align-items: center; justify-content: center; color: #fff; }
.stat-info .count { font-size: 24px; font-weight: 600; line-height: 1.2; }
.stat-info .title { font-size: 13px; color: #909399; }
.quick-links { display: flex; flex-wrap: wrap; gap: 12px; }
.recent-list { display: flex; flex-wrap: wrap; gap: 10px; }
.recent-tag { cursor: pointer; }
</style>
