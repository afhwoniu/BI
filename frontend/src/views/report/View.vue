<template>
  <div class="report-view" v-loading="loading">
    <div class="report-header">
      <h1>{{ report?.name }}</h1>
      <!-- 报表级参数筛选（阶段5 参数统一）：所有图表按各自绑定/数据集映射取数 -->
      <div class="param-bar" v-if="filterRoles.length > 0">
        <ParamFilterBar v-model="filterValues" :roles="filterRoles" @apply="applyFilters">
          <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
        </ParamFilterBar>
      </div>
      <div class="page-nav" v-if="report?.pages?.length > 1">
        <el-button :disabled="currentPageIndex === 0" @click="currentPageIndex--">上一页</el-button>
        <span>{{ currentPageIndex + 1 }} / {{ report.pages.length }}</span>
        <el-button :disabled="currentPageIndex >= report.pages.length - 1" @click="currentPageIndex++">下一页</el-button>
      </div>
    </div>

    <div class="report-content">
      <div class="page-canvas">
        <div v-for="item in currentPageItems" :key="item.id"
             class="report-item" :style="getItemStyle(item)">
          <!-- 图表 -->
          <div v-if="item.itemType === 'chart' && item.chartId" class="chart-container">
            <el-empty
              v-if="pendingFor(item.chartId)?.length"
              :image-size="50"
              :description="`请选择${pendingFor(item.chartId)!.join('、')}后再查看`"
            />
            <ChartRenderer
              v-else
              :type="item.chartType || 'bar'"
              :result="chartData.get(item.chartId) || null"
              :spec="chartSpecs.get(item.chartId) || null"
              :height="parseInt(item.layoutJson ? JSON.parse(item.layoutJson).height || 200 : 200)"
            />
          </div>
          <!-- 文本 -->
          <div v-else-if="item.itemType === 'text'" class="text-container" v-html="item.textContent"></div>
          <!-- 图片 -->
          <div v-else-if="item.itemType === 'image'" class="image-container">
            <img :src="item.imageUrl" v-if="item.imageUrl" />
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, watch, nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { RefreshRight } from '@element-plus/icons-vue'
import { getReportRenderData, parseReportConfig, parseReportItemBindings } from '@/api/report'
import { queryChart, type ChartQueryResult } from '@/api/chart'
import type { FilterRole } from '@/api/panel'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

const route = useRoute()
const userStore = useUserStore()
const reportId = Number(route.params.id)

const loading = ref(false)
const report = ref<any>(null)
const currentPageIndex = ref(0)

/** 报表级筛选角色与取值（存报表 ConfigJson） */
const filterRoles = ref<FilterRole[]>([])
const filterValues = ref<Record<string, any>>({})
/** 旧 URL 字段参数（filter_<field>_<op>），兼容：按字段筛选传给服务端 */
const legacyFilters = ref<any[]>([])

/** 图表查询结果缓存（应用筛选时整体重查） */
const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpecs = ref<Map<number, any>>(new Map())
/** 必填参数缺失（服务端未执行查询） */
const pendingMap = ref<Map<number, string[]>>(new Map())

const currentPage = computed(() => report.value?.pages?.[currentPageIndex.value])
const currentPageItems = computed(() => currentPage.value?.items || [])

function bindingsOf(item: any): Record<string, string> {
  return parseReportItemBindings(item.configJson)
}

function pendingFor(chartId: number): string[] | undefined {
  return pendingMap.value.get(chartId)
}

onMounted(async () => {
  await loadReport()
})

watch(currentPageIndex, async () => {
  await nextTick()
  await loadChartsForPage()
})

async function loadReport() {
  loading.value = true
  try {
    const res = await getReportRenderData(reportId)
    report.value = res.data
    const cfg = parseReportConfig(res.data?.configJson || '{}')
    filterRoles.value = cfg.filterRoles
    const parsed = parseParamUrlQuery(route.query as Record<string, any>, filterRoles.value)
    filterValues.value = parsed.values
    legacyFilters.value = parsed.legacyFilters
    applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)
    await nextTick()
    await loadChartsForPage()
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

/** 应用筛选：清掉缓存重查（参数变了，旧结果全部失效） */
async function applyFilters() {
  chartData.value.clear()
  chartSpecs.value.clear()
  pendingMap.value.clear()
  await loadChartsForPage()
}

/** 只加载当前页的图表（切页时追加） */
async function loadChartsForPage() {
  for (const item of currentPageItems.value) {
    if (item.itemType === 'chart' && item.chartId && !chartData.value.has(item.chartId) && !pendingMap.value.has(item.chartId)) {
      await fetchChartData(item.chartId, bindingsOf(item))
    }
  }
}

async function fetchChartData(chartId: number, bindings: Record<string, string>) {
  try {
    const { params } = buildChartParams(filterRoles.value, filterValues.value, bindings)
    const res = await queryChart(chartId, { params, filters: legacyFilters.value })
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) {
        pendingMap.value.set(chartId, res.data.pendingParams)
        chartData.value.delete(chartId)
        return
      }
      chartData.value.set(chartId, res.data)
      if (res.data.specJson) chartSpecs.value.set(chartId, JSON.parse(res.data.specJson))
    }
  } catch (e) {
    console.warn('报表图表取数失败:', chartId, e)
  }
}

function getItemStyle(item: any): Record<string, string> {
  try {
    const layout = JSON.parse(item.layoutJson || '{}')
    return {
      position: 'absolute',
      left: `${layout.x || 0}px`,
      top: `${layout.y || 0}px`,
      width: `${layout.width || 300}px`,
      height: `${layout.height || 200}px`
    }
  } catch {
    return { position: 'absolute', left: '0px', top: '0px', width: '300px', height: '200px' }
  }
}
</script>

<style scoped>
.report-view { min-height: 100vh; background: #f0f2f5; padding: 20px; }
.report-header { text-align: center; margin-bottom: 20px; }
.report-header h1 { margin: 0 0 16px 0; font-size: 24px; }
.param-bar { display: flex; justify-content: center; margin-bottom: 12px; }
.page-nav { display: flex; justify-content: center; align-items: center; gap: 16px; }
.report-content { display: flex; justify-content: center; }
.page-canvas { position: relative; width: 900px; min-height: 600px; background: #fff; border-radius: 4px; box-shadow: 0 1px 4px rgba(0,0,0,0.1); }
.report-item { position: absolute; overflow: hidden; }
.chart-container { width: 100%; height: 100%; }
.text-container { font-size: 14px; line-height: 1.6; }
.image-container img { max-width: 100%; }
</style>
