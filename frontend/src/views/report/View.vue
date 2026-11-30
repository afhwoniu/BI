<template>
  <div class="report-view" v-loading="loading">
    <div class="report-header">
      <h1>{{ report?.name }}</h1>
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
            <ChartRenderer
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
import { getReportRenderData } from '@/api/report'
import { queryChart, type ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const route = useRoute()
const reportId = Number(route.params.id)

const loading = ref(false)
const report = ref<any>(null)
const currentPageIndex = ref(0)

/** 图表查询结果缓存 */
const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpecs = ref<Map<number, any>>(new Map())

const currentPage = computed(() => report.value?.pages?.[currentPageIndex.value])
const currentPageItems = computed(() => currentPage.value?.items || [])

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
    await nextTick()
    await loadChartsForPage()
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

/** 只加载当前页的图表（切页时追加） */
async function loadChartsForPage() {
  for (const item of currentPageItems.value) {
    if (item.itemType === 'chart' && item.chartId && !chartData.value.has(item.chartId)) {
      await fetchChartData(item.chartId)
    }
  }
}

async function fetchChartData(chartId: number) {
  try {
    const res = await queryChart(chartId)
    if (res.code === 0 && res.data) {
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
.page-nav { display: flex; justify-content: center; align-items: center; gap: 16px; }
.report-content { display: flex; justify-content: center; }
.page-canvas { position: relative; width: 900px; min-height: 600px; background: #fff; border-radius: 4px; box-shadow: 0 1px 4px rgba(0,0,0,0.1); }
.report-item { position: absolute; overflow: hidden; }
.chart-container { width: 100%; height: 100%; }
.text-container { font-size: 14px; line-height: 1.6; }
.image-container img { max-width: 100%; }
</style>
