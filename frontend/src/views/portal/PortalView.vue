<template>
  <div class="portal-view">
    <!-- 需要密码 -->
    <div v-if="needPassword" class="password-form">
      <el-card style="width: min(400px, 92vw);">
        <template #header>访问验证</template>
        <el-form @submit.prevent="submitPassword">
          <el-form-item label="访问密码">
            <el-input v-model="password" type="password" show-password placeholder="请输入访问密码" />
          </el-form-item>
          <el-form-item>
            <el-button type="primary" native-type="submit" :loading="loading" style="width: 100%">确认</el-button>
          </el-form-item>
        </el-form>
      </el-card>
    </div>

    <!-- 错误信息 -->
    <div v-else-if="errorMsg" class="error-view">
      <el-result icon="error" :title="errorMsg">
        <template #extra>
          <el-button v-if="needLogin" type="primary" @click="goLogin">去登录</el-button>
          <el-button @click="router.push('/portal')">返回门户</el-button>
        </template>
      </el-result>
    </div>

    <!-- 面板：直接交给 PanelViewer 渲染（完整保留布局、深浅色、配色、筛选栏与 URL 参数） -->
    <PanelViewer
      v-else-if="content && content.objectType === 'panel'"
      :key="`${token}-${password}`"
      :token="token"
      :access-password="password"
      :initial-panel="panelInitialData"
      device="pc"
      header="page"
    />

    <!-- 报表：各页按真实纸张尺寸排开，带抬头页脚；筛选栏驱动所有元素取数 -->
    <div v-else-if="content && content.objectType === 'report' && reportData" class="portal-report">
      <div class="portal-report-bar no-print">
        <div class="prb-bar">
          <h2 class="prb-title" :title="content.title">{{ content.title }}</h2>
          <el-button type="primary" :icon="Printer" @click="print">打印 / 另存 PDF</el-button>
        </div>
        <div v-if="reportRoles.length" class="prb-filter">
          <ParamFilterBar v-model="reportDraft" :roles="reportRoles" @apply="applyReportFilters">
            <el-button type="primary" size="small" :icon="RefreshRight" @click="applyReportFilters">查询</el-button>
          </ParamFilterBar>
        </div>
      </div>
      <ReportDocument
        class="report-print-area portal-report-document"
        :report="reportData"
        :query="portalQuery"
        :token="token"
        :access-password="password"
        :filter-roles="reportRoles"
        :filter-values="reportValues"
        :now="now"
      />
    </div>

    <!-- 单图表内容展示 -->
    <div v-else-if="content" class="content-view">
      <div class="view-header">
        <h2>{{ content.title }}</h2>
      </div>
      <div class="view-body">
        <div v-if="content.objectType === 'chart'" class="chart-content">
          <el-card>
            <template #header>{{ content.content?.name }}</template>
            <ChartRenderer
              :type="content.content?.chartType || 'bar'"
              :result="chartData.get(content.content?.id) || null"
              :spec="chartSpec.get(content.content?.id) || null"
              :height="380"
            />
          </el-card>
        </div>
      </div>
    </div>

    <!-- 加载中 -->
    <div v-else class="loading-view" v-loading="loading">
      <div style="height: 300px;"></div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Printer, RefreshRight } from '@element-plus/icons-vue'
import { viewByToken, queryByToken } from '@/api/menu'
import type { ChartParam, ChartQueryResult, FilterCondition } from '@/api/chart'
import type { FilterRole } from '@/api/panel'
import type { ReportRenderData } from '@/api/report'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import PanelViewer from '@/components/panel/PanelViewer.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'
import ReportDocument from '@/views/report/components/ReportDocument.vue'
import { useReportPrint } from '@/views/report/components/useReportPrint'
import type { ChartQueryFn } from '@/views/report/components/reportQuery'
import { parseReportConfig, parseReportLayout, type ReportLayout } from '@/views/report/reportConfig'

const route = useRoute()
const router = useRouter()
const userStore = useUserStore()
// 取计算值：应用内从一个分享直接切到另一个分享时路由记录不变、只有 token 变化，组件会被复用
const token = computed(() => String(route.params.token || ''))

const loading = ref(false)
const needPassword = ref(false)
const needLogin = ref(false)
const password = ref('')
const errorMsg = ref('')
const content = ref<any>(null)

const panelInitialData = computed(() => {
  if (!content.value || content.value.objectType !== 'panel' || !content.value.content) return null
  return {
    ...content.value.content,
    name: content.value.title || content.value.content.name
  }
})

// ---------- 单图表（旧入口：只按 URL 上的标准角色取数） ----------

const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpec = ref<Map<number, any>>(new Map())

const urlParamKeys = ['time', 'org', 'dept', 'doctor', 'patient'] as const

function collectUrlParams(): ChartParam[] {
  const result: ChartParam[] = []
  for (const key of urlParamKeys) {
    const raw = route.query[`f.${key}`]
    if (typeof raw === 'string' && raw) {
      result.push({
        key: `f_${key}`,
        role: key,
        value: key === 'time' ? raw.split(',') : (raw.includes(',') ? raw.split(',').filter(Boolean) : raw),
        label: key
      })
    }
  }
  return result
}

async function fetchChartData(chartId: number) {
  if (chartData.value.has(chartId)) return
  try {
    const res = await queryByToken(token.value, chartId, undefined, password.value || undefined, collectUrlParams())
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) return
      chartData.value.set(chartId, res.data)
      if (res.data.specJson) chartSpec.value.set(chartId, JSON.parse(res.data.specJson))
    } else if ((res as any).needPassword) {
      needPassword.value = true
    }
  } catch (e: any) {
    if (e.response?.data?.needPassword) needPassword.value = true
    else console.warn('门户图表取数失败:', chartId, e)
  }
}

// ---------- 报表（多端方案阶段6） ----------

const reportData = computed<ReportRenderData | null>(() => {
  if (!content.value || content.value.objectType !== 'report' || !content.value.content) return null
  return content.value.content as ReportRenderData
})

/** 报表级筛选角色；URL 参数 ?f.角色ID=值 先填进去，筛选栏上改了点"查询"才生效 */
const reportRoles = ref<FilterRole[]>([])
const reportDraft = ref<Record<string, any>>({})
const reportValues = ref<Record<string, any>>({})

function applyReportFilters() {
  reportValues.value = { ...reportDraft.value }
}

/** 筛选栏按 URL 参数填；URL 没给的按默认值预填（服务端取数会按同一套来源兜底，界面上要看得见当前筛选） */
function fillReportValuesFromUrl() {
  const parsed = parseParamUrlQuery(route.query as Record<string, any>, reportRoles.value)
  applyParamDefaults(reportRoles.value, parsed.values, userStore.orgId || undefined)
  reportDraft.value = parsed.values
  reportValues.value = { ...parsed.values }
}

/** 打印时间：页脚显示用，点打印时刷新 */
const now = ref(new Date())

const reportLayout = computed<ReportLayout | undefined>(() => (reportData.value ? parseReportLayout(reportData.value.configJson) : undefined))
useReportPrint(reportLayout)

async function print() {
  now.value = new Date()
  await nextTick()
  window.print()
}

/** 报表里的元素经发布令牌取数：图表必须属于这份发布内容，由服务端校验 */
const portalQuery: ChartQueryFn = async (chartId, payload: ChartQueryPayload) => {
  try {
    const res: any = await queryByToken(token.value, chartId, payload.filters, password.value || undefined, payload.params)
    if (res.code === 0 && res.data) return res.data
    if (res?.needPassword) needPassword.value = true
    else ElMessage.error({ message: res.message || '图表取数失败', grouping: true })
    return null
  } catch (e: any) {
    if (e.response?.data?.needPassword) needPassword.value = true
    else ElMessage.error({ message: e.response?.data?.message || '图表取数失败', grouping: true })
    return null
  }
}
type ChartQueryPayload = { params: ChartParam[]; filters: FilterCondition[] }

// ---------- 加载 ----------

onMounted(() => loadContent())

watch(() => route.params.token, () => {
  password.value = ''
  needPassword.value = false
  needLogin.value = false
  content.value = null
  loadContent()
})

// 带着不同的参数回到同一份报表（应用内切换，令牌没变）：筛选条件按新的 URL 取值
watch(() => JSON.stringify(route.query), () => {
  if (!reportData.value) return
  fillReportValuesFromUrl()
})

async function loadContent() {
  loading.value = true
  errorMsg.value = ''
  needLogin.value = false
  try {
    const res = await viewByToken(token.value, password.value || undefined)
    content.value = res.data
    needPassword.value = false
    if (res.data.objectType === 'chart' && res.data.content?.id) {
      chartData.value = new Map()
      chartSpec.value = new Map()
      fetchChartData(res.data.content.id)
    } else if (res.data.objectType === 'report' && res.data.content) {
      reportRoles.value = parseReportConfig(res.data.content.configJson || '{}').filterRoles
      fillReportValuesFromUrl()
    }
  } catch (e: any) {
    const status = e.response?.status
    if (e.response?.data?.needPassword) {
      needPassword.value = true
    } else {
      needLogin.value = status === 401
      errorMsg.value = e.response?.data?.message || '加载失败'
    }
  } finally {
    loading.value = false
  }
}

function submitPassword() {
  loadContent()
}

function goLogin() {
  router.push({ name: 'Login', query: { redirect: route.fullPath } })
}
</script>

<style scoped>
.portal-view { min-height: 100vh; background: #f5f7fa; }
.password-form, .error-view, .loading-view { display: flex; align-items: center; justify-content: center; min-height: 100vh; }
.content-view { padding: 20px; }
.view-header { background: #fff; padding: 20px; margin-bottom: 20px; border-radius: 4px; }
.view-header h2 { margin: 0; }
.view-body { background: #fff; padding: 20px; border-radius: 4px; }

.portal-report { padding-bottom: 24px; }
.portal-report-bar {
  position: sticky;
  top: 0;
  z-index: 20;
  background: #fff;
  border-bottom: 1px solid #e4e7ed;
  padding: 10px 24px 8px;
}
.prb-bar { display: flex; align-items: center; gap: 12px; }
.prb-title {
  flex: 1;
  min-width: 0;
  margin: 0;
  font-size: 18px;
  font-weight: 600;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.prb-filter { margin-top: 8px; }
/* 子组件的根元素带着本组件的 scoped 标记，直接写类名就能命中 */
.portal-report-document { margin-top: 20px; padding: 0 16px; }
</style>
