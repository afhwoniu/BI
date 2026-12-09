<script setup lang="ts">
/**
 * 报表元素的内容：图表/表格、面板引用、文字、图片。设计器画布和查看页共用。
 * 图表元素自己取数；面板引用交给 PanelViewer，把报表筛选器的取值作为外部参数传给它。
 * 取数方式、筛选器取值由页面 provide（见 reportQuery.ts）。
 */
import { computed, inject, onBeforeUnmount, ref, watch } from 'vue'
import type { ChartParam, ChartQueryResult, FilterCondition } from '@/api/chart'
import type { ReportItemRender } from '@/api/report'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import PanelViewer from '@/components/panel/PanelViewer.vue'
import { safeHtml } from '@/utils/safeHtml'
import { parseItemStyle, parseReportItemBindings, imageSourceOf } from '@/views/report/reportConfig'
import { REPORT_QUERY_KEY, roleParamsOf } from './reportQuery'

/** 元素里与显示、取数有关的字段 */
export type ReportItemBodyItem = Pick<ReportItemRender,
  'itemType' | 'chartId' | 'chartType' | 'chartConfig' | 'panelId' | 'panel' | 'textContent' | 'imageUrl' | 'configJson' | 'styleJson'>

const props = withDefaults(defineProps<{
  item: ReportItemBodyItem
  /** 在报表里的位置 [页下标, 元素下标]：表格登记导出参数用 */
  path: number[]
  /** 发布令牌（门户报表页用）：面板引用走令牌接口取数 */
  token?: string
  accessPassword?: string
}>(), {
  token: '',
  accessPassword: ''
})

const ctx = inject(REPORT_QUERY_KEY, null)

const style = computed(() => parseItemStyle(props.item.styleJson))
const bindings = computed(() => parseReportItemBindings(props.item.configJson))
const isChart = computed(() => props.item.itemType === 'chart' && !!props.item.chartId)
const isPanel = computed(() => props.item.itemType === 'panel' && (!!props.item.panelId || !!props.token))
const isTable = computed(() => String(props.item.chartType) === 'table')

// ---------- 图表元素 ----------

const result = ref<ChartQueryResult | null>(null)
/** 必填参数没给：服务端没有查询 */
const pending = ref<string[]>([])
/** 请求失败（没有权限、数据集坏了等） */
const failed = ref(false)
let fetchSeq = 0

/** 优先用查询返回的定义（服务端归一化过），没取到数之前用元素自带的 */
const spec = computed<any | null>(() => {
  const raw = result.value?.specJson || props.item.chartConfig
  if (!raw) return null
  try { return JSON.parse(raw) } catch { return null }
})

async function fetchChart() {
  if (!isChart.value || !ctx) return
  const chartId = props.item.chartId!
  const seq = ++fetchSeq
  const payload = { params: roleParamsOf(ctx, bindings.value), filters: [...ctx.legacyFilters] }
  // 表格先登记：即使这次取数失败，导出时也要用同一套参数；不再是表格的（换了图）就撤掉
  if (isTable.value) ctx.registerTable({ path: props.path, chartId, ...payload })
  else ctx.unregisterTable(props.path)
  try {
    const data = await ctx.query(chartId, payload)
    if (seq !== fetchSeq) return
    failed.value = false
    if (data?.pendingParams?.length) {
      pending.value = data.pendingParams
      result.value = null
    } else {
      result.value = data
      pending.value = []
    }
  } catch {
    if (seq !== fetchSeq) return
    failed.value = true
    result.value = null
  }
}

// 筛选器取值应用了、换了一张图、绑定改了：重查
watch(() => [ctx?.version, props.item.chartId, props.item.configJson], fetchChart, { immediate: true })

onBeforeUnmount(() => ctx?.unregisterTable(props.path))

// ---------- 面板引用 ----------

/** 报表筛选器 → 这个面板的参数（按元素上的绑定；没绑定的角色按各图表数据集的参数映射自动匹配） */
const extraParams = computed(() => (ctx ? roleParamsOf(ctx, bindings.value) : []))

/** 面板里的表格图登记导出参数：路径带上子项下标，顺序与后端遍历面板子项一致 */
function onPanelQueried(payload: { key: string; chartId: number; chartType: string; params: ChartParam[]; filters: FilterCondition[] }) {
  if (!ctx || payload.chartType !== 'table') return
  // PanelViewer 的子项键是 item-<图表ID>-<原始下标>
  const parsed = Number(payload.key.slice(payload.key.lastIndexOf('-') + 1))
  const index = Number.isInteger(parsed) ? parsed : 0
  ctx.registerTable({ path: [...props.path, index], chartId: payload.chartId, params: payload.params, filters: payload.filters })
}

// ---------- 文字、图片 ----------

const html = computed(() => safeHtml(props.item.textContent))
const imageSrc = computed(() => imageSourceOf(props.item))
const textStyle = computed(() => ({
  fontSize: `${style.value.fontSize}pt`,
  color: style.value.color,
  textAlign: style.value.align,
  lineHeight: String(style.value.lineHeight)
}))
</script>

<template>
  <div class="report-element-body" :class="`is-${item.itemType}`">
    <template v-if="isChart">
      <div v-if="pending.length" class="re-state">请选择{{ pending.join('、') }}后再查看</div>
      <div v-else-if="failed" class="re-state">图表取数失败</div>
      <ChartRenderer v-else :type="item.chartType || 'bar'" :result="result" :spec="spec" height="100%" />
    </template>

    <PanelViewer
      v-else-if="isPanel"
      :panel-id="item.panelId || 0"
      :initial-panel="item.panel || null"
      :token="token"
      :access-password="accessPassword"
      device="pc"
      header="none"
      embedded
      fill
      :interactive="false"
      :exportable="false"
      :extra-params="extraParams"
      @item-queried="onPanelQueried"
    />

    <div v-else-if="item.itemType === 'text'" class="re-text" :style="textStyle" v-html="html"></div>

    <template v-else-if="item.itemType === 'image'">
      <img v-if="imageSrc" class="re-image" :src="imageSrc" :style="{ objectFit: style.fit }" alt="" />
      <div v-else class="re-state">图片</div>
    </template>
  </div>
</template>

<style scoped>
.report-element-body {
  width: 100%;
  height: 100%;
  min-height: 0;
}

.re-state {
  height: 100%;
  box-sizing: border-box;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 2mm;
  color: #909399;
  font-size: 10pt;
  text-align: center;
  background: #fafafa;
}

.re-text {
  height: 100%;
  box-sizing: border-box;
  overflow: hidden;
  /* 表格、列表按元素宽度折行 */
  overflow-wrap: anywhere;
}
.re-text :deep(table) { border-collapse: collapse; }
.re-text :deep(td), .re-text :deep(th) {
  border: 0.5pt solid #dcdfe6;
  padding: 0 1.2mm;
}
.re-text :deep(p) { margin: 0 0 0.4em; }
.re-text :deep(p:last-child) { margin-bottom: 0; }
.re-text :deep(img) { max-width: 100%; }

.re-image {
  display: block;
  width: 100%;
  height: 100%;
}
</style>
