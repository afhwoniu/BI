<template>
  <div class="screen-view" ref="screenRef" @dblclick="toggleFullscreen">
    <div class="screen-header">
      <h1 class="screen-title">{{ panelName }}</h1>
      <div class="screen-time">{{ currentTime }}</div>
    </div>
    <div class="screen-content" v-loading="loading">
      <el-empty v-if="canvasItems.length === 0 && !loading" description="面板暂无图表" />
      <div v-for="item in canvasItems" :key="item.i" class="grid-item"
           :style="{
             gridColumn: `span ${Math.min(item.w, 24)}`,
             gridRow: `span ${item.h}`,
             minHeight: `calc(${item.h} * 24px)`
           }">
        <div class="item-frame">
          <div class="item-title">{{ item.chartName }}</div>
          <ChartRenderer
            :type="item.chartType"
            :result="results.get(item.i) || null"
            :spec="specs.get(item.i) || null"
            :dark="true"
            :height="Math.max(120, item.h * 24 - 44)"
          />
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount, watch } from 'vue'
import { useRoute } from 'vue-router'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem, type FilterRole } from '@/api/panel'
import { queryChart, type ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

/** 大屏渲染：深色主题 + 统一 ChartRenderer + 参数化筛选(URL ?f.<roleId>=value) + 自动刷新 */

const route = useRoute()
const userStore = useUserStore()
const panelId = Number(route.params.id)
const screenRef = ref<HTMLDivElement>()

const loading = ref(false)
const panelName = ref('')
const currentTime = ref('')
const filterRoles = ref<FilterRole[]>([])
const filterValues = ref<Record<string, any>>({})

interface CanvasItem {
  i: string
  chartId: number
  chartName: string
  chartType: string
  x: number; y: number; w: number; h: number
  bindings: Record<string, string>
}
const canvasItems = ref<CanvasItem[]>([])
const results = ref<Map<string, ChartQueryResult>>(new Map())
const specs = ref<Map<string, any>>(new Map())

let refreshTimer: any = null
let clockTimer: any = null

function toggleFullscreen() {
  if (!document.fullscreenElement) screenRef.value?.requestFullscreen()
  else document.exitFullscreen()
}

async function loadPanel() {
  loading.value = true
  try {
    const res = await getPanelDetail(panelId)
    if (res.code === 0 && res.data) {
      panelName.value = res.data.name
      const cfg = parsePanelConfig(res.data.configJson || '{}')
      filterRoles.value = cfg.filterRoles
      // URL 参数 + 默认值（当前用户机构/本月/固定值）；机构/科室传组织节点ID，服务端翻译并核对数据范围
      const parsed = parseParamUrlQuery(route.query as Record<string, any>, filterRoles.value)
      filterValues.value = parsed.values
      applyParamDefaults(filterRoles.value, filterValues.value, userStore.orgId || undefined)

      canvasItems.value = res.data.items.map((item: PanelItem, index: number) => {
        const layout = JSON.parse(item.layoutJson || '{}')
        return {
          i: `item-${item.chartId}-${index}`,
          chartId: item.chartId || 0,
          chartName: item.chartName || '',
          chartType: item.chartType || 'bar',
          x: layout.x || 0,
          y: layout.y || (index * 4),
          w: layout.w || 6,
          h: layout.h || 8,
          bindings: parseItemBindings(item.configJson)
        }
      })
      for (const item of canvasItems.value) {
        await renderItem(item.i)
      }

      const sec = Number((cfg as any).refreshSeconds) || 0
      if (sec >= 30) {
        refreshTimer = setInterval(() => {
          for (const item of canvasItems.value) renderItem(item.i)
        }, sec * 1000)
      }
    }
  } finally {
    loading.value = false
  }
}

async function renderItem(itemKey: string) {
  const item = canvasItems.value.find(i => i.i === itemKey)
  if (!item?.chartId) return
  try {
    // 参数（阶段5）：服务端解析；必填缺失时服务端不执行查询，大屏按空图处理
    const { params } = buildChartParams(filterRoles.value, filterValues.value, item.bindings)
    const res = await queryChart(item.chartId, { params, skipCache: true })
    if (res.code === 0 && res.data && !res.data.pendingParams?.length) {
      results.value.set(itemKey, res.data)
      if (res.data.specJson) specs.value.set(itemKey, JSON.parse(res.data.specJson))
    }
  } catch (e) {
    console.warn('大屏图表取数失败:', itemKey, e)
  }
}

watch(() => route.params.id, () => {
  if (route.name === 'Screen' && route.params.id) {
    loadPanel()
  }
})

onMounted(() => {
  loadPanel()
  clockTimer = setInterval(() => {
    currentTime.value = new Date().toLocaleString('zh-CN')
  }, 1000)
})

onBeforeUnmount(() => {
  if (refreshTimer) clearInterval(refreshTimer)
  if (clockTimer) clearInterval(clockTimer)
  results.value.clear()
  specs.value.clear()
})
</script>

<style scoped>
.screen-view { min-height: 100vh; background: #0a1628; padding: 12px; }
.screen-header { text-align: center; padding: 8px 0 12px; }
.screen-title { margin: 0; color: #00d4ff; font-size: 24px; letter-spacing: 4px; }
.screen-time { font-size: 13px; color: rgba(0, 212, 255, 0.5); margin-top: 4px; }
.screen-content {
  display: grid;
  grid-template-columns: repeat(24, 1fr);
  grid-auto-rows: 24px;
  gap: 8px;
}
.grid-item { overflow: hidden; }
.item-frame {
  height: 100%;
  border: 1px solid rgba(0, 212, 255, 0.2);
  border-radius: 4px;
  background: rgba(0, 40, 80, 0.3);
  padding: 8px;
  display: flex;
  flex-direction: column;
}
.item-title {
  font-size: 13px; color: #00d4ff; margin-bottom: 4px;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.item-frame :deep(.chart-renderer) { flex: 1; }
</style>
