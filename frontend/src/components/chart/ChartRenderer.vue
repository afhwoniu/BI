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
  /** 面板配色预设（图表自己手动指定的 style.colors 优先） */
  palette?: string[] | null
  /** ECharts 绘制清晰度倍率（大屏放大到 4K 屏时传入防止发虚） */
  pixelRatio?: number
  height?: number | string
}>(), {
  spec: null,
  dark: false,
  palette: null,
  pixelRatio: 0,
  height: 300
})

const emit = defineEmits<{
  (e: 'chart-click', payload: { category: string; seriesName: string; value: any; dataIndex: number }): void
}>()

const containerRef = ref<HTMLDivElement>()
let chart: echarts.ECharts | null = null
let resizeObserver: ResizeObserver | null = null

const DEFAULT_COLORS = ['#5470c6', '#91cc75', '#fac858', '#ee6666', '#73c0de', '#3ba272', '#fc8452', '#9a60b4']

function resolveColors(): string[] {
  const manual = props.spec?.style?.colors
  if (Array.isArray(manual) && manual.length > 0) return manual
  if (Array.isArray(props.palette) && props.palette.length > 0) return props.palette
  return DEFAULT_COLORS
}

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

// ---------- 类别顺序 ----------

/** X 轴标签的自动旋转角度：按可用宽度和最长标签估算，放不下才转 30°，差得多转 60° */
function autoRotate(categories: string[]): number {
  if (categories.length <= 1) return 0
  const width = containerRef.value?.clientWidth || 600
  const slot = (width - 80) / categories.length
  const maxLen = categories.reduce((m, c) => Math.max(m, String(c).length), 0)
  const need = maxLen * 13 // 一个汉字约 13px
  if (need <= slot) return 0
  return need > slot * 3 ? 60 : 30
}

/**
 * 类别顺序兜底，规则与后端 SortRows 一致：未指定排序时，日期粒度维度按时间升序（趋势图）、其余按第一个度量降序
 * （有系列维度时按各系列合计）；指定了排序则按维度或按对应度量，"其他"固定在最后，空值排最后。
 * 度量相同的类别按类别名排（方向同主排序），否则并列项每次查询的先后都可能不同（Doris 不保证并列顺序）。
 * 后端已排序时结果相同；旧后端或外部数据源返回乱序时，图上顺序仍然正确、稳定。
 */
function orderedResult(r: ChartQueryResult, type: string): Pick<ChartQueryResult, 'categories' | 'series' | 'yoySeries' | 'momSeries'> {
  const categories = r.categories || []
  const series = r.series || []
  const keep = () => ({ categories, series, yoySeries: r.yoySeries, momSeries: r.momSeries })
  if (categories.length < 2 || type === 'kpi' || type === 'gauge') return keep()

  const dim = props.spec?.dimensions?.[0]
  const grain = dim?.granularity
  const sortField: string = props.spec?.sort?.field || ''
  const desc: boolean = (props.spec?.sort?.dir || 'desc').toLowerCase() !== 'asc'
  const byMeasure = !sortField || sortField === 'measure'
  const cmp = (a: any, b: any) => String(a).localeCompare(String(b))
  // 并列时的次序键按字符编码比较（与后端一致），不用 localeCompare：它随浏览器语言变，和后端、导出的顺序会对不上
  const cmpOrdinal = (a: any, b: any) => {
    const x = String(a)
    const y = String(b)
    return x < y ? -1 : x > y ? 1 : 0
  }
  const positions = categories.map((_, i) => i)

  let order: number[]
  if (grain && byMeasure) {
    // 粒度格式 YYYY / YYYY-Qn / YYYY-MM / YYYY-Wnn / YYYY-MM-DD 可直接按字符串比较
    order = positions.sort((a, b) => cmp(categories[a], categories[b]))
  } else if (sortField === 'dimension' || (dim?.field && sortField === dim.field)) {
    order = positions.sort((a, b) => (desc ? cmp(categories[b], categories[a]) : cmp(categories[a], categories[b])))
  } else if (byMeasure || series.some(s => s.name === sortField)) {
    const target = byMeasure ? null : series.find(s => s.name === sortField)
    const source = target ? [target] : series
    const value = (i: number) => {
      if (target) return Number(target.data[i]) || 0
      if (props.spec?.seriesDimension) return series.reduce((acc, s) => acc + (Number(s.data[i]) || 0), 0)
      return Number(series[0]?.data[i]) || 0
    }
    const empty = (i: number) => source.length > 0 && source.every(s => s.data[i] === null || s.data[i] === undefined)
    const isOther = (i: number) => categories[i] === '其他'
    const byCat = (a: number, b: number) => (desc ? cmpOrdinal(categories[b], categories[a]) : cmpOrdinal(categories[a], categories[b]))
    order = positions.filter(i => !isOther(i))
      .sort((a, b) => (Number(empty(a)) - Number(empty(b))) || (desc ? value(b) - value(a) : value(a) - value(b)) || byCat(a, b))
    order.push(...positions.filter(isOther))
  } else {
    return keep()
  }

  const reorder = (arr: any[]) => order.map(i => arr[i])
  return {
    categories: reorder(categories),
    series: series.map(s => ({ ...s, data: reorder(s.data) })),
    yoySeries: (r.yoySeries || []).map(s => ({ ...s, data: reorder(s.data) })),
    momSeries: (r.momSeries || []).map(s => ({ ...s, data: reorder(s.data) }))
  }
}

// ---------- ECharts option ----------

function buildOption(): echarts.EChartsOption | null {
  const r = props.result
  if (!r) return null
  const type = String(props.type)
  const style = props.spec?.style ?? {}
  const colors = resolveColors()

  // KPI：数值卡片（HTML 分支，模板处直接用 kpiHtml()，这里仅用于触发空数据时的空 option 判定）
  if (type === 'kpi') {
    return { graphic: undefined } as any
  }

  // 表格
  if (type === 'table') {
    return null // 表格走 HTML 分支
  }

  const { categories, series, yoySeries, momSeries } = orderedResult(r, type)
  // 点击回调用的是图上的下标：类别的顺序以这里排好的为准（可能与后端返回的顺序不同）
  lastCategories = categories
  // X 轴标签旋转：配置了大于 0 的角度则用它；否则自动——标签多或很长、会互相遮挡时才旋转
  const rotate = Number(style.xAxisRotate) > 0 ? Number(style.xAxisRotate) : autoRotate(categories)
  const isPieLike = type === 'pie' || type === 'donut'

  const echartsSeries: any[] = []

  if (isPieLike) {
    const s0 = series[0]
    if (s0) {
      echartsSeries.push({
        type: 'pie',
        // 上移圆心给底部图例留位置
        center: ['50%', '46%'],
        radius: type === 'donut' ? ['40%', '66%'] : '62%',
        label: { show: style.showLabel === true, formatter: '{b}: {d}%' },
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
    // 环的大小、线宽、字号都按容器短边算。面板里矮小的卡片（比如 5 行高的那种）放不下刻度数字和指针，
    // 这时只留环、数值和指标名，环尽量占满卡片高度；否则文字会叠在一起
    const side = Math.min(containerRef.value?.clientWidth || 300, containerRef.value?.clientHeight || 300, 600)
    const compact = side < 240
    const radius = (side / 2) * (compact ? 0.94 : 0.75)
    const clamp = (v: number, min: number, max: number) => Math.round(Math.min(max, Math.max(min, v)))
    const detailFont = clamp(radius * 0.38, 13, 30)
    echartsSeries.push({
      type: 'gauge',
      radius: compact ? '94%' : '75%',
      // 仪表盘量程：样式里配置了最大值则用它，否则按 ECharts 默认 100
      max: Number(style.gaugeMax) > 0 ? Number(style.gaugeMax) : 100,
      detail: {
        formatter: formatValue(val, s0?.name),
        fontSize: detailFont,
        // ECharts 默认的文本框只有 100px 宽还带内边距，数值带单位时会被挤成两行
        width: side * 2,
        padding: 0,
        lineHeight: Math.round(detailFont * 1.2),
        offsetCenter: [0, compact ? '-4%' : '-8%'],
        color: props.dark ? '#fff' : '#303133'
      },
      // 指标名放在数值下方，避免和数值叠在一起
      title: { show: !!s0?.name, offsetCenter: [0, compact ? '40%' : '34%'], fontSize: clamp(radius * 0.13, 10, 16), color: textColor() },
      data: [{ value: val, name: s0?.name || '' }],
      axisLine: { lineStyle: { width: clamp(radius * 0.15, 5, 22) } },
      progress: { show: true },
      // 刻度数字、刻度线、指针只在放得下的卡片里显示
      axisLabel: { show: !compact, color: textColor(), fontSize: clamp(radius * 0.11, 10, 14), distance: clamp(radius * 0.13, 8, 18) },
      axisTick: { show: !compact, distance: clamp(radius * 0.09, 5, 12), length: clamp(radius * 0.05, 3, 8) },
      splitLine: { show: !compact, distance: clamp(radius * 0.09, 5, 12), length: clamp(radius * 0.09, 5, 12) },
      // 指针画在数值和环的下面：否则指针线会从数字中间穿过去，小数点都看不清
      pointer: { show: !compact, length: '60%', width: clamp(radius * 0.05, 3, 8), showAbove: false }
    })
  } else if (type === 'heatmap') {
    echartsSeries.push({
      type: 'heatmap',
      label: { show: true },
      data: categories.flatMap((_c, ci) => series.map((s, si) => [ci, si, Number(s.data[ci]) || 0]))
    })
  } else {
    // bar / hbar / stacked_bar / line / area
    // 堆叠：样式里的开关，或图表类型选了"堆叠柱"。各系列的值叠在一根柱/一条线上，总高 = 该类别的合计
    const stack = type === 'stacked_bar' || style.stack === true ? 'total' : null
    for (const s of series) {
      echartsSeries.push({
        name: s.name,
        type: type === 'line' || type === 'area' ? 'line' : 'bar',
        stack,
        areaStyle: type === 'area' ? { opacity: 0.3 } : undefined,
        barMaxWidth: 40,
        // 数值标签：柱图放柱顶，条形图放条右侧（放顶部会和上一根条重叠）。
        // 关闭时也要显式传 show:false——同一份数据只改样式时走合并更新，不传会保留上一次的标签
        label: { show: style.showLabel === true, position: type === 'hbar' ? 'right' : 'top' },
        data: s.data
      })
    }
    // 同环比虚线系列
    for (const extra of [yoySeries, momSeries]) {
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

  // 动效：默认开启（数据变化时 1 秒入场）；样式里可以关闭或改时长，关闭后直接到位（大屏、截图、性能敏感时用）
  const animationMs = Number(style.animationDuration) > 0 ? Number(style.animationDuration) : 1000
  const option: any = {
    backgroundColor: 'transparent',
    color: colors,
    animation: style.animation !== false,
    animationDuration: animationMs,
    animationDurationUpdate: Math.min(animationMs, 300),
    // 标签互相遮挡时自动隐藏被盖住的（柱多、堆叠时段很小的时候）
    ...(style.showLabel && !isPieLike && type !== 'gauge' && type !== 'funnel' && type !== 'heatmap' ? { labelLayout: { hideOverlap: true } } : {}),
    tooltip: {
      trigger: isPieLike || type === 'funnel' || type === 'gauge' ? 'item' : 'axis',
      valueFormatter: (v: any) => formatValue(v)
    },
    legend: {
      // 饼/环形单系列也要图例（否则看不出每块对应什么）
      show: style.showLegend !== false && (series.length > 1 || isPieLike || (yoySeries?.length ?? 0) + (momSeries?.length ?? 0) > 0),
      bottom: 0,
      type: 'scroll',
      textStyle: { color: textColor() }
    },
    grid: { left: '3%', right: '4%', bottom: '12%', top: '8%', containLabel: true }
  }

  if (type === 'hbar') {
    option.xAxis = { type: 'value', axisLabel: { color: textColor() }, splitLine: { lineStyle: { color: axisColor() } } }
    // 类别轴倒序：排第一的（最大值）显示在最上面
    option.yAxis = { type: 'category', data: categories, inverse: true, axisLabel: { color: textColor() } }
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
  const { categories: rows, series } = orderedResult(r, 'table')
  const cols = (series || []).map(s => s.name)
  let html = '<table class="cr-table"><thead><tr><th>' + (props.spec?.dimensions?.[0]?.alias || '分类') + '</th>'
  for (const c of cols) html += `<th>${c}</th>`
  html += '</tr></thead><tbody>'
  rows.forEach((row, i) => {
    html += `<tr><td>${row}</td>`
    for (const s of series) html += `<td class="num">${formatValue(s.data[i], s.name)}</td>`
    html += '</tr>'
  })
  if (r.kpi) {
    html += `<tr class="summary"><td>合计</td>`
    for (const s of series) html += `<td class="num">${formatValue(s.data.reduce((a: number, b: any) => a + (Number(b) || 0), 0), s.name)}</td>`
    html += '</tr>'
  }
  html += '</tbody></table>'
  return html
}

/** 估算文字宽度（像素）：汉字和全角符号按 1 个字号，数字、字母、符号按 0.58 个字号 */
function estimateTextWidth(text: string, fontSize: number): number {
  let em = 0
  for (const ch of text) em += /[\u3000-\u9fff\uff00-\uffef]/.test(ch) ? 1 : 0.58
  return em * fontSize
}

/**
 * 让文字在一行里放得下的字号：按可用宽度估算，窄就缩小。
 * 电脑上的卡片都放得下，还是原来的字号；手机上一排两张的窄卡片里自动变小，数值不被裁掉。
 */
function fitFontSize(text: string, available: number, max: number, min: number): number {
  const need = estimateTextWidth(text, max)
  if (need <= available || need === 0) return max
  return Math.max(min, Math.round(max * available / need))
}

function kpiHtml(): string {
  const r = props.result
  if (!r) return ''
  const series = r.series || []
  const kpi = r.kpi || null
  const colors = resolveColors()
  const width = containerRef.value?.clientWidth || 300
  if (kpi) {
    const fmt = (delta: number | null | undefined) => {
      if (delta === null || delta === undefined) return ''
      const arrow = delta >= 0 ? '▲' : '▼'
      const color = delta >= 0 ? '#f56c6c' : '#67c23a'
      return `<span style="color:${color};font-size:15px;margin-left:10px">${arrow} ${Math.abs(delta).toFixed(1)}%</span>`
    }
    const name = series[0]?.name || '指标'
    const cur = formatValue(kpi.current ?? series[0]?.data?.[0], series[0]?.name)
    // 数值字号按卡片宽度算（去掉容器内边距）；环比、同比的箭头放不下时自动换到下一行
    const font = fitFontSize(cur, Math.max(width - 30, 60), 36, 20)
    return `<div style="height:100%;display:flex;gap:16px;justify-content:center;align-items:center;padding:12px;flex-wrap:wrap;box-sizing:border-box">
      <div style="text-align:center;min-width:min(170px,100%)">
        <div style="font-size:${font}px;font-weight:bold;color:${props.dark ? '#fff' : '#303133'}">${cur}${fmt(kpi.momRate)}${fmt(kpi.yoyRate)}</div>
        <div style="font-size:13px;color:${textColor()};margin-top:8px">${name}</div>
        <div style="font-size:12px;color:${textColor()};margin-top:10px">环比 ${formatValue(kpi.previous ?? '-', series[0]?.name)} / 同比 ${formatValue(kpi.yoy ?? '-', series[0]?.name)}</div>
      </div>
    </div>`
  }
  if (series.length === 0) return '<div style="text-align:center;color:#999;padding:40px">暂无数据</div>'
  // 多个指标各一张渐变小卡。按容器宽高自动收敛内边距与字号，短卡片（如大屏 2 行 KPI）不出多余滚动条
  const n = series.length
  const height = containerRef.value?.clientHeight || 160
  const compact = height < 115
  const outerPad = compact ? 4 : 12
  const rowWidth = width - outerPad * 2
  const cardWidth = n * 120 + (n - 1) * 16 <= rowWidth
    ? (rowWidth - (n - 1) * 16) / n
    : Math.max(120, Math.min(rowWidth, 180))
  const padX = cardWidth < 170 ? 12 : 22
  const padY = compact ? 6 : 14
  const maxFont = compact ? Math.max(16, Math.min(26, Math.floor(height * 0.32))) : 28
  return `<div style="height:100%;display:flex;flex-wrap:wrap;gap:${compact ? 10 : 16}px;justify-content:center;align-items:center;align-content:center;padding:${outerPad}px;box-sizing:border-box;overflow:auto">
    ${series.map((s, i) => {
      const text = formatValue(s.data[0], s.name)
      const font = fitFontSize(text, Math.max(cardWidth - padX * 2, 50), maxFont, 16)
      const c1 = colors[i % colors.length]
      const c2 = colors[(i + 2) % colors.length]
      const tileBg = props.dark
        ? `linear-gradient(135deg,color-mix(in srgb,${c1} 28%,#0b1e3b),color-mix(in srgb,${c2} 22%,#081428))`
        : `linear-gradient(135deg,${c1},${c2})`
      const tileBorder = props.dark ? `border:1px solid color-mix(in srgb,${c1} 55%,transparent);` : ''
      const valColor = props.dark ? c1 : '#fff'
      const labelColor = props.dark ? '#cbd5e1' : 'rgba(255,255,255,0.92)'
      return `
      <div style="text-align:center;min-width:min(120px,100%);padding:${padY}px ${padX}px;background:${tileBg};${tileBorder}border-radius:8px;color:#fff">
        <div style="font-size:${font}px;font-weight:bold;line-height:1.15;white-space:nowrap;color:${valColor}">${text}</div>
        <div style="font-size:${compact ? 12 : 13}px;margin-top:${compact ? 2 : 4}px;color:${labelColor}">${s.name}</div>
      </div>`
    }).join('')}
  </div>`
}

// ---------- 渲染 ----------

// 上一次绘制用的数据、类型与类别顺序：同一份数据只是样式变了（标签/堆叠/图例/动效…）时走合并更新，
// 不重建图表——否则每次改样式都会重新播放入场动画
let lastResult: ChartQueryResult | null = null
let lastType = ''
let lastDark = false
let lastDpr = 0
let lastCategories: string[] = []
/** KPI 是 HTML 画的，没有 ECharts 的 ResizeObserver；字号按容器宽度算，容器变了要重画 */
let kpiResizeObserver: ResizeObserver | null = null

function stopKpiObserver() {
  kpiResizeObserver?.disconnect()
  kpiResizeObserver = null
}

function render() {
  const el = containerRef.value
  if (!el) return
  const type = String(props.type)

  if (type === 'kpi' || type === 'table') {
    // 切到 HTML 渲染的类型：释放 ECharts 实例，否则它还挂在被重写的容器上
    if (chart) {
      chart.dispose()
      chart = null
      resizeObserver?.disconnect()
      resizeObserver = null
      lastResult = null
    }
    if (type === 'kpi') {
      // 窗口或卡片变宽变窄（手机横竖屏切换）后按新宽度重算字号
      if (!kpiResizeObserver) {
        kpiResizeObserver = new ResizeObserver(scheduleRender)
        kpiResizeObserver.observe(el)
      }
    } else {
      stopKpiObserver()
    }
    el.innerHTML = type === 'kpi' ? kpiHtml() : tableHtml()
    return
  }

  stopKpiObserver()

  const option = buildOption()
  if (!option) return

  const effectiveDpr = props.pixelRatio > 0 ? Math.min(3, Math.max(1, Number(props.pixelRatio.toFixed(2)))) : undefined
  // 深浅色或绘制清晰度倍率变化时重建实例（ECharts 的 dark 主题与 devicePixelRatio 仅在 init 时生效）
  if (chart && (lastDark !== !!props.dark || lastDpr !== (effectiveDpr || 0))) {
    chart.dispose()
    chart = null
    resizeObserver?.disconnect()
    resizeObserver = null
    lastResult = null
  }

  const styleOnly = !!chart && lastResult === props.result && lastType === type
  lastResult = props.result
  lastType = type
  lastDark = !!props.dark
  lastDpr = effectiveDpr || 0

  if (!chart) {
    chart = echarts.init(el, props.dark ? 'dark' : undefined, effectiveDpr ? { devicePixelRatio: effectiveDpr } : undefined)
    chart.on('click', (params: any) => {
      const category = lastCategories[params.dataIndex] ?? props.result?.categories?.[params.dataIndex] ?? params.name ?? ''
      emit('chart-click', {
        category,
        seriesName: params.seriesName ?? '',
        value: params.value,
        dataIndex: params.dataIndex
      })
    })
    resizeObserver = new ResizeObserver(() => {
      // 仪表盘的环宽、字号是按容器大小算出来的像素值，容器变了要重设一遍（其余图表 resize 即可）
      if (String(props.type) === 'gauge') scheduleRender()
      chart?.resize()
    })
    resizeObserver.observe(el)
  }
  if (styleOnly) chart.setOption(option)
  else chart.setOption(option, true)
}

onMounted(async () => {
  await nextTick()
  render()
})

// result/type/dark/palette/pixelRatio 引用变化，或 spec 内部字段被改，都要重绘
watch([() => props.result, () => props.type, () => props.dark, () => props.palette, () => props.pixelRatio], scheduleRender)
watch(() => props.spec, scheduleRender, { deep: true })

let renderScheduled = false
function scheduleRender() {
  if (renderScheduled) return
  renderScheduled = true
  nextTick(() => {
    renderScheduled = false
    render()
  })
}

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  resizeObserver = null
  stopKpiObserver()
  chart?.dispose()
  chart = null
})

defineExpose({
  /** 供父组件触发 resize */
  resize: () => chart?.resize()
})
</script>

<template>
  <div class="chart-renderer" :class="{ 'is-table': String(type) === 'table', 'is-dark': dark }" :style="{ height: typeof height === 'number' ? height + 'px' : height }">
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
/* 表格类型：行数多时在卡片内滚动，而不是被裁掉 */
.chart-renderer.is-table .cr-container {
  overflow: auto;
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
/* 深色（大屏）：表格是 HTML 画的，不跟 ECharts 的深色主题走，要单独换成浅色文字和表头 */
.chart-renderer.is-dark :deep(table.cr-table th) {
  background: rgba(0, 212, 255, 0.1);
  color: #cfe9ff;
  border-bottom-color: rgba(0, 212, 255, 0.3);
}
.chart-renderer.is-dark :deep(table.cr-table td) {
  color: #dfe9f5;
  border-bottom-color: rgba(255, 255, 255, 0.1);
}
.chart-renderer.is-dark :deep(table.cr-table tr.summary td) {
  background: rgba(0, 212, 255, 0.08);
}
</style>
