<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import * as echarts from 'echarts'
import type { ChartQueryResult, SeriesData } from '@/api/chart'

/** 图表类型（v2） */
export type ChartTypeV2 =
  | 'bar' | 'hbar' | 'stacked_bar' | 'line' | 'area' | 'pie' | 'donut'
  | 'kpi' | 'table' | 'gauge' | 'funnel' | 'heatmap'

const props = withDefaults(defineProps<{
  type: ChartTypeV2 | string
  result: ChartQueryResult | null
  /** 图表定义 v2 对象（读取样式与数值格式） */
  spec?: any | null
  dark?: boolean
  height?: number | string
}>(), {
  spec: null,
  dark: false,
  height: 300
})

const emit = defineEmits<{
  (e: 'chart-click', payload: { category: string; seriesName: string; value: any; dataIndex: number }): void
}>()

const containerRef = ref<HTMLDivElement>()
let chart: echarts.ECharts | null = null
let resizeObserver: ResizeObserver | null = null

const DEFAULT_COLORS = ['#5470c6', '#91cc75', '#fac858', '#ee6666', '#73c0de', '#3ba272', '#fc8452', '#9a60b4']

const textColor = () => (props.dark ? '#ccc' : '#606266')
const axisColor = () => (props.dark ? '#666' : '#dcdfe6')

// ---------- 数值格式 ----------

function findFormat(seriesName: string): any | null {
  const measures = props.spec?.measures as any[] | undefined
  if (!measures) return null
  const m = measures.find((x: any) => (x.alias || x.field) === seriesName)
  return m?.format ?? null
}

function formatValue(v: any, seriesName?: string): string {
  if (v === null || v === undefined || v === '') return '-'
  const num = Number(v)
  if (Number.isNaN(num)) return String(v)
  const fmt = seriesName ? findFormat(seriesName) : null
  const decimals = fmt?.decimals ?? 2
  let out: string
  if (fmt?.type === 'percent') {
    out = `${(num).toFixed(decimals)}%`
  } else {
    out = num.toLocaleString('zh-CN', { maximumFractionDigits: decimals, minimumFractionDigits: 0 })
  }
  if (fmt?.unit) out += fmt.unit
  return out
}

// ---------- ECharts option ----------

function buildOption(): echarts.EChartsOption | null {
  const r = props.result
  if (!r) return null
  const type = String(props.type)
  const style = props.spec?.style ?? {}
  const colors = Array.isArray(style.colors) && style.colors.length > 0 ? style.colors : DEFAULT_COLORS

  // KPI：数值卡片（HTML 分支，模板处直接用 kpiHtml()，这里仅用于触发空数据时的空 option 判定）
  if (type === 'kpi') {
    return { graphic: undefined } as any
  }

  // 表格
  if (type === 'table') {
    return null // 表格走 HTML 分支
  }

  const categories = r.categories || []
  const series = r.series || []
  const rotate = style.xAxisRotate ?? (categories.length > 8 ? 30 : 0)
  const isPieLike = type === 'pie' || type === 'donut'

  const echartsSeries: any[] = []

  if (isPieLike) {
    const s0 = series[0]
    if (s0) {
      echartsSeries.push({
        type: 'pie',
        radius: type === 'donut' ? ['45%', '70%'] : '65%',
        label: { show: style.showLabel !== false, formatter: '{b}: {d}%' },
        data: categories.map((c, i) => ({ name: c, value: s0.data[i] }))
      })
    }
  } else if (type === 'funnel') {
    const s0 = series[0]
    if (s0) {
      echartsSeries.push({
        type: 'funnel',
        label: { show: true, position: 'inside', formatter: '{b}: {c}' },
        data: categories.map((c, i) => ({ name: c, value: Number(s0.data[i]) || 0 })).sort((a, b) => b.value - a.value)
      })
    }
  } else if (type === 'gauge') {
    const s0 = series[0]
    const val = Number(s0?.data?.[0]) || 0
    echartsSeries.push({
      type: 'gauge',
      detail: { formatter: formatValue(val, s0?.name), fontSize: 24, color: props.dark ? '#fff' : '#303133' },
      data: [{ value: val, name: s0?.name || '' }],
      axisLine: { lineStyle: { width: 16 } },
      progress: { show: true }
    })
  } else if (type === 'heatmap') {
    echartsSeries.push({
      type: 'heatmap',
      label: { show: true },
      data: categories.flatMap((_c, ci) => series.map((s, si) => [ci, si, Number(s.data[ci]) || 0]))
    })
  } else {
    // bar / hbar / stacked_bar / line / area
    const stack = type === 'stacked_bar' ? 'total' : undefined
    for (const s of series) {
      echartsSeries.push({
        name: s.name,
        type: type === 'line' || type === 'area' ? 'line' : 'bar',
        stack,
        areaStyle: type === 'area' ? { opacity: 0.3 } : undefined,
        barMaxWidth: 40,
        label: style.showLabel ? { show: true, position: 'top' } : undefined,
        data: s.data
      })
    }
    // 同环比虚线系列
    for (const extra of [r.yoySeries, r.momSeries]) {
      for (const s of extra || []) {
        echartsSeries.push({
          name: s.name,
          type: 'line',
          lineStyle: { type: 'dashed' },
          symbol: 'circle',
          data: s.data
        })
      }
    }
  }

  const option: any = {
    color: colors,
    tooltip: {
      trigger: isPieLike || type === 'funnel' || type === 'gauge' ? 'item' : 'axis',
      valueFormatter: (v: any) => formatValue(v)
    },
    legend: {
      show: style.showLegend !== false && (series.length > 1 || (r.yoySeries?.length ?? 0) + (r.momSeries?.length ?? 0) > 0),
      bottom: 0,
      type: 'scroll',
      textStyle: { color: textColor() }
    },
    grid: { left: '3%', right: '4%', bottom: '12%', top: '8%', containLabel: true }
  }

  if (type === 'hbar') {
    option.xAxis = { type: 'value', axisLabel: { color: textColor() }, splitLine: { lineStyle: { color: axisColor() } } }
    option.yAxis = { type: 'category', data: categories, axisLabel: { color: textColor() } }
    option.grid = { left: '3%', right: '8%', bottom: '8%', top: '6%', containLabel: true }
  } else if (type === 'heatmap') {
    option.xAxis = { type: 'category', data: categories, axisLabel: { color: textColor(), rotate } }
    option.yAxis = { type: 'category', data: series.map(s => s.name), axisLabel: { color: textColor() } }
    option.visualMap = { min: 0, max: maxOf(series), calculable: true, orient: 'horizontal', left: 'center', bottom: 0 }
    option.tooltip = { trigger: 'item', formatter: (p: any) => `${categories[p.value[0]]}<br/>${series[p.value[1]].name}: ${formatValue(p.value[2])}` }
    option.grid = { left: '3%', right: '4%', bottom: '18%', top: '6%', containLabel: true }
  } else if (!isPieLike && type !== 'gauge' && type !== 'funnel') {
    option.xAxis = { type: 'category', data: categories, axisLabel: { color: textColor(), rotate }, axisLine: { lineStyle: { color: axisColor() } } }
    option.yAxis = { type: 'value', name: style.yAxisName || '', axisLabel: { color: textColor() }, splitLine: { lineStyle: { color: axisColor() } } }
  }

  option.series = echartsSeries
  return option
}

function maxOf(series: SeriesData[]): number {
  let max = 0
  for (const s of series) for (const v of s.data) { const n = Number(v); if (!Number.isNaN(n) && n > max) max = n }
  return max || 100
}

function tableHtml(): string {
  const r = props.result
  if (!r) return ''
  const cols = (r.series || []).map(s => s.name)
  const rows = r.categories || []
  let html = '<table class="cr-table"><thead><tr><th>' + (props.spec?.dimensions?.[0]?.alias || '分类') + '</th>'
  for (const c of cols) html += `<th>${c}</th>`
  html += '</tr></thead><tbody>'
  rows.forEach((row, i) => {
    html += `<tr><td>${row}</td>`
    for (const s of r.series || []) html += `<td class="num">${formatValue(s.data[i], s.name)}</td>`
    html += '</tr>'
  })
  if (r.kpi) {
    html += `<tr class="summary"><td>合计</td>`
    for (const s of r.series || []) html += `<td class="num">${formatValue(s.data.reduce((a: number, b: any) => a + (Number(b) || 0), 0), s.name)}</td>`
    html += '</tr>'
  }
  html += '</tbody></table>'
  return html
}

function kpiHtml(): string {
  const r = props.result
  if (!r) return ''
  const series = r.series || []
  const kpi = r.kpi || null
  const colors = (props.spec?.style?.colors as string[] | undefined)?.length ? props.spec.style.colors : DEFAULT_COLORS
  if (kpi) {
    const fmt = (delta: number | null | undefined) => {
      if (delta === null || delta === undefined) return ''
      const arrow = delta >= 0 ? '▲' : '▼'
      const color = delta >= 0 ? '#f56c6c' : '#67c23a'
      return `<span style="color:${color};font-size:15px;margin-left:10px">${arrow} ${Math.abs(delta).toFixed(1)}%</span>`
    }
    const name = series[0]?.name || '指标'
    const cur = formatValue(kpi.current ?? series[0]?.data?.[0], series[0]?.name)
    return `<div style="display:flex;gap:16px;justify-content:center;padding:28px;flex-wrap:wrap">
      <div style="text-align:center;min-width:170px">
        <div style="font-size:36px;font-weight:bold;color:${props.dark ? '#fff' : '#303133'}">${cur}${fmt(kpi.momRate)}${fmt(kpi.yoyRate)}</div>
        <div style="font-size:13px;color:${textColor()};margin-top:8px">${name}</div>
        <div style="font-size:12px;color:${textColor()};margin-top:10px">环比 ${formatValue(kpi.previous ?? '-', series[0]?.name)} / 同比 ${formatValue(kpi.yoy ?? '-', series[0]?.name)}</div>
      </div>
    </div>`
  }
  if (series.length === 0) return '<div style="text-align:center;color:#999;padding:40px">暂无数据</div>'
  return `<div style="display:flex;flex-wrap:wrap;gap:16px;justify-content:center;padding:20px">
    ${series.map((s, i) => `
      <div style="text-align:center;min-width:120px;padding:14px 22px;background:linear-gradient(135deg,${colors[i % colors.length]},${colors[(i + 2) % colors.length]});border-radius:8px;color:#fff">
        <div style="font-size:28px;font-weight:bold">${formatValue(s.data[0], s.name)}</div>
        <div style="font-size:13px;margin-top:4px;opacity:.9">${s.name}</div>
      </div>`).join('')}
  </div>`
}

// ---------- 渲染 ----------

function render() {
  const el = containerRef.value
  if (!el) return
  const type = String(props.type)

  if (type === 'kpi') {
    el.innerHTML = kpiHtml()
    return
  }
  if (type === 'table') {
    el.innerHTML = tableHtml()
    return
  }

  const option = buildOption()
  if (!option) return

  if (!chart) {
    chart = echarts.init(el, props.dark ? 'dark' : undefined)
    chart.on('click', (params: any) => {
      const category = props.result?.categories?.[params.dataIndex] ?? params.name ?? ''
      emit('chart-click', {
        category,
        seriesName: params.seriesName ?? '',
        value: params.value,
        dataIndex: params.dataIndex
      })
    })
    resizeObserver = new ResizeObserver(() => chart?.resize())
    resizeObserver.observe(el)
  }
  chart.setOption(option, true)
}

onMounted(async () => {
  await nextTick()
  render()
})

watch(() => [props.result, props.type, props.spec, props.dark], async () => {
  await nextTick()
  // 类型切换到/离开 HTML 渲染时需要清理 ECharts 实例
  const type = String(props.type)
  if ((type === 'kpi' || type === 'table') && chart) {
    chart.dispose()
    chart = null
    resizeObserver?.disconnect()
    resizeObserver = null
    if (containerRef.value) containerRef.value.innerHTML = ''
  }
  render()
})

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  resizeObserver = null
  chart?.dispose()
  chart = null
})

defineExpose({
  /** 供父组件触发 resize */
  resize: () => chart?.resize()
})
</script>

<template>
  <div class="chart-renderer" :style="{ height: typeof height === 'number' ? height + 'px' : height }">
    <div ref="containerRef" class="cr-container"></div>
  </div>
</template>

<style scoped>
.chart-renderer {
  width: 100%;
  overflow: hidden;
}
.cr-container {
  width: 100%;
  height: 100%;
}
.cr-container :deep(table.cr-table) {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}
.cr-container :deep(table.cr-table th) {
  background: #f5f7fa;
  padding: 8px 10px;
  text-align: left;
  border-bottom: 2px solid #e4e7ed;
  white-space: nowrap;
}
.cr-container :deep(table.cr-table td) {
  padding: 7px 10px;
  border-bottom: 1px solid #ebeef5;
}
.cr-container :deep(table.cr-table td.num) {
  text-align: right;
  font-variant-numeric: tabular-nums;
}
.cr-container :deep(table.cr-table tr.summary td) {
  font-weight: 600;
  background: #f5f7fa;
}
</style>
