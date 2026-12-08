<template>
  <div class="screen-view" ref="screenRef" @dblclick="toggleFullscreen">
    <button type="button" class="screen-back" title="返回分析面板" @click="goBack">
      <el-icon><Back /></el-icon>返回
    </button>
    <div class="screen-header">
      <h1 class="screen-title">{{ panelName }}</h1>
      <div class="screen-time">{{ currentTime }}</div>
    </div>
    <div class="screen-content" v-loading="loading">
      <el-empty v-if="canvasItems.length === 0 && !loading" description="面板暂无图表" />
      <div v-else class="grid" :style="panelGridVars(gridConfig)">
        <PanelCard
          v-for="item in canvasItems"
          :key="item.i"
          :style="gridAreaStyle(areaOf(item.i))"
          variant="screen"
          :title="item.chartName"
          :chart-type="item.chartType"
          :result="results.get(item.i) || null"
          :spec="specs.get(item.i) || null"
        />
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Back } from '@element-plus/icons-vue'
import { getPanelDetail, parsePanelConfig, parseItemBindings, type PanelItem, type FilterRole } from '@/api/panel'
import { queryChart, type ChartQueryResult } from '@/api/chart'
import PanelCard from '@/components/panel/PanelCard.vue'
import { PANEL_GRID, normalizePanelLayout, gridAreaStyle, panelGridVars, resolveDeviceItems } from '@/components/panel/panelLayout'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'

/** 大屏渲染：深色主题 + 统一 ChartRenderer + 参数化筛选(URL ?f.<roleId>=value) + 自动刷新 */

const route = useRoute()
const router = useRouter()
const userStore = useUserStore()
const panelId = Number(route.params.id)
const screenRef = ref<HTMLDivElement>()

/** 返回：全屏页没有系统菜单，左上角留一个返回按钮（平时半透明，鼠标移上去才明显） */
function goBack() {
  if ((window.history.state as { back?: string | null } | null)?.back) router.back()
  else router.push({ name: 'Panel' })
}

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

/** 网格参数与面板编辑器共用同一份；按设计时拖好的位置定位 */
const gridConfig = PANEL_GRID.big_screen
const placed = computed(() => {
  const map = new Map<string, { x: number; y: number; w: number; h: number }>()
  for (const item of normalizePanelLayout(canvasItems.value, gridConfig.colNum)) map.set(item.i, item)
  return map
})
const areaOf = (itemKey: string) => placed.value.get(itemKey) || { x: 0, y: 0, w: 1, h: 1 }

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

      const rawItems = res.data.items.map((item: PanelItem, index: number) => ({
        i: `item-${item.chartId}-${index}`,
        chartId: item.chartId || 0,
        chartName: item.chartName || '',
        chartType: item.chartType || 'bar',
        layoutJson: item.layoutJson,
        screenLayoutJson: item.screenLayoutJson,
        mobileLayoutJson: item.mobileLayoutJson,
        bindings: parseItemBindings(item.configJson)
      }))
      const { visible } = resolveDeviceItems(rawItems, res.data.panelType, 'screen')
      canvasItems.value = visible.map(v => ({
        i: v.i,
        chartId: v.chartId,
        chartName: v.chartName,
        chartType: v.chartType,
        x: v.x,
        y: v.y,
        w: v.w,
        h: v.h,
        bindings: v.bindings
      }))
      for (const item of canvasItems.value) {
        await renderItem(item.i)
      }

      const sec = Number(cfg.devices.screen.refreshSeconds) || 0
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
.screen-back {
  position: fixed; left: 12px; top: 12px; z-index: 10; display: inline-flex; align-items: center; gap: 4px;
  padding: 5px 12px; border-radius: 4px; cursor: pointer; font-size: 13px;
  color: #cfe9ff; background: rgba(0, 40, 80, 0.6); border: 1px solid rgba(0, 212, 255, 0.3);
  opacity: 0.3; transition: opacity 0.2s;
}
.screen-back:hover { opacity: 1; }
.screen-header { text-align: center; padding: 8px 0 12px; }
.screen-title { margin: 0; color: #00d4ff; font-size: 24px; letter-spacing: 4px; }
.screen-time { font-size: 13px; color: rgba(0, 212, 255, 0.5); margin-top: 4px; }
.screen-content { min-height: 60px; }
.grid {
  display: grid;
  grid-template-columns: repeat(var(--cols), 1fr);
  grid-auto-rows: var(--row-h);
  gap: var(--gap-y) var(--gap-x);
  /* 与面板编辑器的网格组件同一算法：四周各留一个间距 */
  padding: var(--gap-y) var(--gap-x);
}
</style>
