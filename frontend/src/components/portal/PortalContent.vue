<template>
  <!-- 面板：面板查看器（完整布局、筛选、联动；登录态支持下钻和明细）。
       门户筛选栏接管筛选：面板自带头部（标题+筛选栏）不显示（标题在面包屑里），同编号新式筛选器隐藏、取值照常生效 -->
  <PanelViewer
    v-if="objectType === 'panel'"
    :key="contentKey"
    :token="mode === 'token' ? token : undefined"
    :access-password="mode === 'token' ? accessPassword : undefined"
    :panel-id="mode === 'login' ? objectId : undefined"
    :initial-panel="mode === 'token' ? panelInitialData : null"
    device="pc"
    header="none"
    :embedded="embedded"
    :hide-param-codes="portalParamCodes"
  />

  <!-- 报表：真纸张版式 + 筛选栏 + 打印（与分享链接页同一个样子） -->
  <div v-else-if="objectType === 'report' && reportData" class="pc-report" :class="{ 'pc-report--embedded': embedded }">
    <div class="pc-report-bar no-print">
      <div class="pcr-bar">
        <h2 class="pcr-title" :title="reportData.name">{{ reportData.name }}</h2>
        <el-button type="primary" :icon="Printer" @click="print">打印 / 另存 PDF</el-button>
      </div>
      <div v-if="reportRoles.length" class="pcr-filter">
        <!-- 匿名打开时带上发布令牌：筛选控件的下拉选项走门户接口（不调登录接口） -->
        <ParamFilterBar
          v-model="reportDraft"
          :roles="reportRoles"
          :token="mode === 'token' ? token : undefined"
          :access-password="accessPassword"
          @apply="applyReportFilters"
        >
          <el-button type="primary" size="small" :icon="RefreshRight" @click="applyReportFilters">查询</el-button>
        </ParamFilterBar>
      </div>
    </div>
    <ReportDocument
      class="pc-report-document"
      :report="reportData"
      :query="mode === 'token' ? portalQuery : undefined"
      :token="mode === 'token' ? token : undefined"
      :access-password="accessPassword"
      :filter-roles="reportRoles"
      :filter-values="reportValues"
      :now="now"
    />
  </div>

  <!-- 图表：卡片 + 渲染器（令牌模式要等页面把内容取回来，见下方 loadIfReady） -->
  <div v-else-if="objectType === 'chart' && (mode === 'login' || contentData)" class="pc-chart" :class="{ 'pc-chart--embedded': embedded }">
    <el-card>
      <template #header>{{ chartName }}</template>
      <ChartRenderer :type="chartType || 'bar'" :result="chartResult" :spec="chartSpec" :height="380" />
    </el-card>
  </div>

  <!-- 加载中 -->
  <div v-else class="pc-loading" v-loading="loading">
    <div style="height: 300px;"></div>
  </div>
</template>

<script setup lang="ts">
/**
 * 门户内容的统一渲染出口：门户菜单页和分享链接页共用。
 * 取数分两种（见 门户与菜单方案 3.4）：
 * - 登录了、有这类内容的查看权限、内容没设访问密码 → 登录态接口（能下钻、看明细，数据按账号范围过滤）
 * - 其余（没登录 / 没权限 / 设了密码）→ 发布令牌接口（token 即授权，设了密码的先输过密码）
 * 访问密码的输错重试由页面（Portal / PortalView）负责：它先调 viewByToken，成功才把内容传进来。
 */
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Printer, RefreshRight } from '@element-plus/icons-vue'
import { queryByToken } from '@/api/menu'
import { queryChart, getChartDetail, type ChartParam, type ChartQueryResult, type FilterCondition } from '@/api/chart'
import { getReportRenderData } from '@/api/report'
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

const props = withDefaults(defineProps<{
  /** login = 登录态接口；token = 发布令牌接口 */
  mode: 'login' | 'token'
  objectType: string
  /** 登录态：对象编号 */
  objectId?: number
  /** 令牌态：发布令牌与访问密码 */
  token?: string
  accessPassword?: string
  /** 令牌态：viewByToken 已经拿到的内容（分享页有；传了就不再请求） */
  contentData?: any
  /** 嵌入模式（门户菜单页里去掉自带的外边距和背景） */
  embedded?: boolean
  /** 门户筛选栏的参数编码：面板里同编号新式筛选器隐藏（门户栏接管）；图表取数按这些编码收地址参数 */
  portalParamCodes?: string[]
}>(), {
  objectId: 0,
  token: '',
  accessPassword: '',
  contentData: null,
  embedded: false,
  portalParamCodes: () => []
})

const route = useRoute()
const userStore = useUserStore()

/** 内容标识变化时整个重挂（面板查看器、报表筛选状态都要重来） */
const contentKey = computed(() => `${props.mode}-${props.objectType}-${props.mode === 'login' ? props.objectId : props.token}-${props.accessPassword}`)

// ---------- 面板 ----------

const panelInitialData = computed(() => {
  if (props.mode !== 'token' || !props.contentData?.content) return null
  return { ...props.contentData.content, name: props.contentData.title || props.contentData.content.name }
})

// ---------- 报表 ----------

const loading = ref(false)
const reportData = ref<ReportRenderData | null>(null)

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

/** 令牌态：报表里的元素经发布令牌取数，图表必须属于这份发布内容（服务端校验） */
const portalQuery: ChartQueryFn = async (chartId, payload: ChartQueryPayload) => {
  try {
    const res: any = await queryByToken(props.token, chartId, payload.filters, props.accessPassword || undefined, payload.params)
    if (res.code === 0 && res.data) return res.data
    ElMessage.error({ message: res.message || '图表取数失败', grouping: true })
    return null
  } catch (e: any) {
    ElMessage.error({ message: e.response?.data?.message || '图表取数失败', grouping: true })
    return null
  }
}
type ChartQueryPayload = { params: ChartParam[]; filters: FilterCondition[] }

async function loadReport() {
  loading.value = true
  try {
    if (props.mode === 'token') {
      const content = props.contentData?.content
      if (!content) return
      reportData.value = content as ReportRenderData
      reportRoles.value = parseReportConfig(content.configJson || '{}').filterRoles
      fillReportValuesFromUrl()
    } else {
      // 登录态：和工作台的报表预览同一份数据；取数走登录态图表接口（数据按账号的数据范围过滤）
      const res = await getReportRenderData(props.objectId)
      reportData.value = res.data as unknown as ReportRenderData
      reportRoles.value = parseReportConfig((reportData.value as any)?.configJson || '{}').filterRoles
      fillReportValuesFromUrl()
    }
  } finally {
    loading.value = false
  }
}

// 门户筛选栏写地址后内容跟着重查：报表整份重载（图表元素随报表重挂重查）、单图表按新参数重查
// （面板走 PanelViewer 自己的地址监听，不经这里）
watch(() => JSON.stringify(route.query), () => {
  const ready = props.mode === 'login' || !!props.contentData
  if (!ready) return
  if (props.objectType === 'report' && reportData.value) loadReport()
  else if (props.objectType === 'chart') loadChart()
})

// ---------- 图表 ----------

const chartName = ref('')
const chartType = ref('')
const chartSpec = ref<any>(null)
const chartResult = ref<ChartQueryResult | null>(null)

const urlParamKeys = ['time', 'org', 'dept', 'doctor', 'patient'] as const

/** 门户筛选栏的参数编码 → 地址参数（f.编码=值；编码即语义角色或自定义参数，服务端按参数映射落到字段） */
function collectUrlParams(): ChartParam[] {
  const result: ChartParam[] = []
  const codes = props.portalParamCodes?.length ? props.portalParamCodes : [...urlParamKeys]
  for (const code of codes) {
    const raw = route.query[`f.${code}`]
    if (typeof raw !== 'string' || !raw) continue
    const parts = raw.split(',').filter(Boolean)
    result.push({
      key: code,
      role: code,
      value: parts.length > 1 ? parts : parts[0],
      label: code
    })
  }
  return result
}

async function loadChart() {
  loading.value = true
  try {
    if (props.mode === 'token') {
      const content = props.contentData?.content
      if (!content?.id) return
      chartName.value = content.name || props.contentData.title || ''
      chartType.value = content.chartType || 'bar'
      const res = await queryByToken(props.token, content.id, undefined, props.accessPassword || undefined, collectUrlParams())
      if (res.code === 0 && res.data) {
        if (res.data.pendingParams?.length) return
        chartResult.value = res.data
        if (res.data.specJson) chartSpec.value = JSON.parse(res.data.specJson)
      }
    } else {
      // 登录态：图表定义走详情接口，数据走查询接口（同一套行级数据权限）
      const detail = await getChartDetail(props.objectId)
      chartName.value = detail.data?.name || ''
      chartType.value = detail.data?.chartType || 'bar'
      if (detail.data?.configJson) chartSpec.value = JSON.parse(detail.data.configJson)
      const res = await queryChart(props.objectId, { params: collectUrlParams() })
      if (res.code === 0 && res.data) {
        if (res.data.pendingParams?.length) return
        chartResult.value = res.data
        if (res.data.specJson) chartSpec.value = JSON.parse(res.data.specJson)
      }
    }
  } finally {
    loading.value = false
  }
}

/**
 * 什么时候去取数。门户菜单页是先挂载组件、再异步取内容（viewByToken），令牌模式下
 * contentData 一开始是 null——不能只在挂载时取一次，要等这些入参就绪了才取、变了就重取
 * （分享链接页是取完才渲染，以前没暴露这个问题；匿名打开门户里的单图表子项就是空的）。
 */
function loadIfReady() {
  if (props.mode === 'token' && !props.contentData) return
  if (props.objectType === 'report') loadReport()
  else if (props.objectType === 'chart') loadChart()
}

watch(
  () => [props.mode, props.objectType, props.token, props.accessPassword, props.contentData, props.objectId],
  () => loadIfReady(),
  { immediate: true }
)
</script>

<style scoped>
.pc-loading { background: transparent; }
.pc-report { padding-bottom: 24px; }
.pc-report--embedded { padding-top: 4px; }
.pc-report-bar {
  position: sticky;
  top: 0;
  z-index: 20;
  background: #fff;
  border-bottom: 1px solid #e4e7ed;
  padding: 10px 24px 8px;
}
.pcr-bar { display: flex; align-items: center; gap: 12px; }
.pcr-title {
  flex: 1;
  min-width: 0;
  margin: 0;
  font-size: 18px;
  font-weight: 600;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.pcr-filter { margin-top: 8px; }
/* 子组件的根元素带着本组件的 scoped 标记，直接写类名就能命中 */
.pc-report-document { margin-top: 20px; padding: 0 16px; }
.pc-chart { padding: 4px 0; }
.pc-chart--embedded { padding: 12px; }
</style>
