<script setup lang="ts">
/**
 * 表格图表：按后端建好的表格模型渲染四种形态——基本表-矩阵、基本表-分体、分组表格、交叉表格。
 * 表头层级、纵向合并、小计合计的规则与 Excel / CSV 导出共用后端同一份模型；这里只管画出来，
 * 外加列设置、条件格式（取自图表定义 spec.table）和深浅色。
 */
import { computed, getCurrentInstance } from 'vue'
import type { ChartQueryResult, ChartTableColumn, ChartTableResult } from '@/api/chart'
import { cellText, formatMeasure, numOf } from './chartFormat'
import { alignOf, applyColumnSettings, bodyRows, headerRows, sliceBodyRows, tableFontSizePt, type BodyCell, type BodyRow } from './tableModel'
import { decorateCells, type CellDecoration } from './tableRules'

const props = withDefaults(defineProps<{
  result: ChartQueryResult | null
  /** 图表定义 v2（读取 spec.table 的列设置、条件格式、斑马纹） */
  spec?: any | null
  dark?: boolean
  /**
   * 固定行高（毫米）和行区间，报表里长表格自动跨页用。两个都给了才是固定行高模式：
   * 每一行（含表头）都是这个高度、框内不滚动，只画表体的第 start 行到第 end 行（不含末尾）。
   * 固定行高是关键——算出来的分页位置和画出来的必须一致。
   */
  rowHeightMm?: number | null
  rowRange?: [number, number] | null
  /** 字号（磅）：报表元素上设的字号，行高放不下时自动压小 */
  fontSizePt?: number | null
}>(), {
  spec: null,
  dark: false,
  rowHeightMm: null,
  rowRange: null,
  fontSizePt: null
})

const emit = defineEmits<{
  (e: 'chart-click', payload: { category: string; seriesName: string; value: any; dataIndex: number }): void
}>()

// ---------- 展示结构 ----------

const table = computed<ChartTableResult | null>(() => props.result?.table ?? null)
const tableSpec = computed<any>(() => props.spec?.table ?? null)
// 列设置按定义里最新的算：设计器里改隐藏、宽度、对齐时不用等重新查询
const columns = computed<ChartTableColumn[]>(() => applyColumnSettings(table.value?.columns ?? [], tableSpec.value?.columns))
const visible = computed(() => columns.value.filter(c => !c.hidden))
const head = computed(() => headerRows(visible.value))
const zebra = computed(() => tableSpec.value?.zebra ?? table.value?.zebra ?? false)
const rows = computed<BodyRow[]>(() => (table.value ? bodyRows(table.value, columns.value, zebra.value) : []))
const decorations = computed(() => decorateCells(table.value, columns.value, tableSpec.value?.rules, props.dark))

// ---------- 固定行高（报表长表格跨页）----------

const fixedRows = computed(() => !!props.rowRange && (props.rowHeightMm ?? 0) > 0)
const shownRows = computed<BodyRow[]>(() => (fixedRows.value ? sliceBodyRows(rows.value, props.rowRange![0], props.rowRange![1]) : rows.value))
/** 行高放得下的字号（磅）：元素上设的字号太大时压到放得下为止，行高才守得住 */
const fixedFontSize = computed(() => (fixedRows.value && props.fontSizePt ? tableFontSizePt(props.fontSizePt, props.rowHeightMm!) : null))
const fixedStyle = computed(() => (fixedRows.value
  ? { '--tc-row-h': `${Math.round(props.rowHeightMm! * 10) / 10}mm`, fontSize: fixedFontSize.value ? `${fixedFontSize.value}pt` : undefined }
  : undefined))

const mode = computed(() => table.value?.mode || 'matrix')
// 指定了列宽时按固定布局排，列宽才生效
const fixedLayout = computed(() => visible.value.some(c => c.width && c.width > 0))
const clickable = computed(() => !!getCurrentInstance()?.vnode.props?.onChartClick)

/** 旧后端、或者图表没有度量时不返回表格模型：按类别 × 度量画一张最简单的表 */
const legacy = computed(() => {
  const r = props.result
  if (!r || table.value) return null
  const series = r.series || []
  const categories = r.categories || []
  return {
    head: [props.spec?.dimensions?.[0]?.alias || '分类', ...series.map(s => s.name)],
    rows: categories.map((c, i) => ({ cells: [c, ...series.map(s => s.data[i])], isTotal: false })),
    total: r.kpi
      ? { cells: ['合计', ...series.map(s => s.data.reduce((acc: number, b: any) => acc + (Number(b) || 0), 0))], isTotal: true }
      : null
  }
})

/** 简单表在固定行高模式下同样只画自己那一段（合计行在这一段的末尾） */
const legacyShown = computed(() => {
  const l = legacy.value
  if (!l) return null
  if (!fixedRows.value) return { rows: l.rows, total: l.total }
  const all = [...l.rows, ...(l.total ? [l.total] : [])].slice(props.rowRange![0], props.rowRange![1])
  return { rows: all.filter(r => !r.isTotal), total: all.find(r => r.isTotal) ?? null }
})

function legacyText(v: any, i: number): string {
  const name = legacy.value?.head[i]
  const measures: any[] = props.spec?.measures || []
  const fmt = measures.find((m: any) => (m.alias || m.field) === name)?.format
  return i === 0 || v === null || v === undefined ? cellText(v) : formatMeasure(v, fmt)
}

const columnOf = (c: BodyCell): ChartTableColumn | undefined => columns.value[c.cell.col]

function text(column: ChartTableColumn | undefined, v: any): string {
  if (!column) return cellText(v)
  if (column.kind === 'dim' || column.kind === 'rownum') return cellText(v)
  const n = numOf(v)
  if (n !== null) return formatMeasure(n, column.format)
  return v === null || v === undefined ? '-' : cellText(v)
}

function cellClass(c: BodyCell): Record<string, boolean> {
  const column = columnOf(c)
  const kind = column?.kind || ''
  return {
    [`ta-${column ? alignOf(column) : 'left'}`]: true,
    'is-dim': kind === 'dim' || kind === 'rownum',
    'is-num': kind !== 'dim' && kind !== 'rownum' && !c.cell.isLabel,
    'is-empty': kind !== 'dim' && kind !== 'rownum' && (c.cell.value === null || c.cell.value === undefined),
    'is-total-col': kind === 'rowtotal',
    'is-other': kind === 'other',
    'is-label': c.cell.isLabel
  }
}

function cellStyle(c: BodyCell): CellDecoration | undefined {
  return decorations.value.get(c.cell)
}

function onRowClick(row: BodyRow) {
  // 只有点击数据行才联动；小计、合计行没有对应的维度取值
  if (row.kind !== 'data' || !clickable.value) return
  emit('chart-click', { category: row.row.category ?? '', seriesName: '', value: null, dataIndex: row.dataIndex })
}
</script>

<template>
  <div class="table-chart" :class="[`mode-${mode}`, { 'is-dark': dark, 'is-fixed': fixedLayout, 'is-clickable': clickable, 'is-fixed-rows': fixedRows }]" :style="fixedStyle">
    <table v-if="table" class="tc">
      <colgroup>
        <col v-for="(c, i) in visible" :key="`${i}:${c.key}`" :style="c.width && c.width > 0 ? { width: c.width + 'px' } : undefined">
      </colgroup>
      <thead :class="{ 'is-two': head.length > 1 }">
        <tr v-for="(line, r) in head" :key="r">
          <th v-for="h in line" :key="h.colStart"
              class="tc-cell" :class="[`ta-${h.align}`, { 'is-total-col': h.rowSpan === 1 && visible[h.colStart]?.kind === 'rowtotal', 'is-other': visible[h.colStart]?.kind === 'other' }]"
              :colspan="h.colSpan > 1 ? h.colSpan : undefined" :rowspan="h.rowSpan > 1 ? h.rowSpan : undefined"
              :title="h.label">
            {{ h.label }}
          </th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="r in shownRows" :key="r.index" :class="[`kind-${r.kind}`, { 'is-zebra': r.zebra }]" @click="onRowClick(r)">
          <td v-for="c in r.cells" :key="c.cell.col"
              class="tc-cell" :class="cellClass(c)" :style="cellStyle(c)"
              :colspan="c.colSpan > 1 ? c.colSpan : undefined" :rowspan="c.rowSpan > 1 ? c.rowSpan : undefined"
              :title="columnOf(c)?.kind === 'dim' ? cellText(c.cell.value) : undefined">
            {{ text(columnOf(c), c.cell.value) }}
          </td>
        </tr>
      </tbody>
    </table>

    <table v-else-if="legacyShown" class="tc">
      <thead>
        <tr><th v-for="(h, i) in legacy!.head" :key="i" class="tc-cell" :class="i === 0 ? 'ta-left' : 'ta-right'">{{ h }}</th></tr>
      </thead>
      <tbody>
        <tr v-for="(row, i) in legacyShown.rows" :key="i">
          <td v-for="(v, j) in row.cells" :key="j" class="tc-cell" :class="j === 0 ? 'ta-left is-dim' : 'ta-right is-num'">{{ legacyText(v, j) }}</td>
        </tr>
        <tr v-if="legacyShown.total" class="kind-total">
          <td v-for="(v, j) in legacyShown.total.cells" :key="j" class="tc-cell" :class="j === 0 ? 'ta-left' : 'ta-right is-num'">{{ legacyText(v, j) }}</td>
        </tr>
      </tbody>
    </table>

    <div v-else class="tc-empty">暂无数据</div>

    <!-- 固定行高时框里只放得下行，说明文字会被裁掉，不在这里显示 -->
    <div v-if="table?.notice && !fixedRows" class="tc-notice">{{ table.notice }}</div>
  </div>
</template>

<style scoped lang="scss">
// 颜色都走变量：深色（大屏）只换一组值
.table-chart {
  --tc-text: #303133;
  --tc-text-sub: #606266;
  --tc-head-bg: #f5f7fa;
  --tc-line: #ebeef5;
  --tc-line-strong: #dcdfe6;
  --tc-rule: #909399;
  --tc-sub-bg: #f7f8fa;
  --tc-total-bg: #edf1f7;
  --tc-total-col-bg: #f5f7fa;
  --tc-zebra-bg: #fafbfc;
  --tc-hover-bg: #ecf5ff;
  --tc-head-h: 34px;

  height: 100%;
  overflow: auto;
  color: var(--tc-text);
  font-size: 13px;
  scrollbar-width: thin;

  // 纸面上不留滚动条
  @media print {
    scrollbar-width: none;
    &::-webkit-scrollbar { display: none; }
  }

  &.is-dark {
    --tc-text: #dfe9f5;
    --tc-text-sub: #cbd5e1;
    --tc-head-bg: rgba(0, 212, 255, 0.1);
    --tc-line: rgba(255, 255, 255, 0.1);
    --tc-line-strong: rgba(255, 255, 255, 0.22);
    --tc-rule: rgba(0, 212, 255, 0.55);
    --tc-sub-bg: rgba(0, 212, 255, 0.07);
    --tc-total-bg: rgba(0, 212, 255, 0.13);
    --tc-total-col-bg: rgba(255, 255, 255, 0.06);
    --tc-zebra-bg: rgba(255, 255, 255, 0.04);
    --tc-hover-bg: rgba(0, 212, 255, 0.14);
  }
}

// 边框用 separate + 单元格自己的边：表头吸顶时边框才不会消失（collapse 下吸顶的表头没有下边线）
.tc {
  width: 100%;
  border-collapse: separate;
  border-spacing: 0;
  .table-chart.is-fixed & { table-layout: fixed; }

  .tc-cell {
    padding: 5px 10px;
    line-height: 20px;
    box-sizing: border-box;
    border-left: 1px solid var(--tc-line);
    border-bottom: 1px solid var(--tc-line);
    white-space: nowrap;
    vertical-align: middle;
    &:last-child { border-right: 1px solid var(--tc-line); }
  }
  // 维度文字过长时省略，鼠标停上去看全文（title）
  .tc-cell.is-dim { max-width: 280px; overflow: hidden; text-overflow: ellipsis; }
  // 纵向合并的上级单元格文字靠上：一个分组可能跨几十行，居中的话滚到上面时这一列看着是空的
  .tc-cell[rowspan] { vertical-align: top; }
  .tc-cell.is-num { font-variant-numeric: tabular-nums; }
  .tc-cell.is-empty { color: #c0c4cc; }
  .tc-cell.is-total-col { background: var(--tc-total-col-bg); font-weight: 600; }
  .tc-cell.is-other { font-style: italic; color: var(--tc-text-sub); }
  .tc-cell.is-label { font-weight: 600; }
  .ta-left { text-align: left; }
  .ta-center { text-align: center; }
  .ta-right { text-align: right; }

  thead th {
    position: sticky;
    top: 0;
    z-index: 2;
    height: var(--tc-head-h);
    background: var(--tc-head-bg);
    color: var(--tc-text-sub);
    font-weight: 600;
    border-top: 1px solid var(--tc-line);
    // 数据行从表头下面滚过时模糊掉：深色主题的表头是半透明的，否则文字会透出来
    backdrop-filter: blur(6px);
  }
  // 两层表头：第二层吸在第一层下面
  thead.is-two tr:last-child th { top: var(--tc-head-h); }
  thead tr:last-child th { border-bottom: 2px solid var(--tc-rule); }
  // 打印：纸面上不滚动，表头不需要吸顶；吸顶加背景模糊在打印里会让两层表头的文字丢掉
  @media print {
    thead th { position: static; backdrop-filter: none; }
  }

  .table-chart.is-clickable & tbody tr.kind-data { cursor: pointer; }
  .table-chart.is-clickable & tbody tr.kind-data:hover > .tc-cell { background-color: var(--tc-hover-bg); }
  tbody tr.is-zebra > .tc-cell { background-color: var(--tc-zebra-bg); }
  tbody tr.kind-subtotal > .tc-cell {
    font-weight: 600;
    background: var(--tc-sub-bg);
    border-top: 1px solid var(--tc-line-strong);
  }
  tbody tr.kind-total > .tc-cell {
    font-weight: 700;
    background: var(--tc-total-bg);
    border-top: 2px double var(--tc-rule);
  }
  tbody tr:last-child > .tc-cell { border-bottom: 1px solid var(--tc-line); }
}

// 固定行高（报表长表格跨页）：每一行都是行高那么高，框内不滚动；文字放不下时省略
.table-chart.is-fixed-rows {
  overflow: hidden;
  .tc-cell {
    padding: 0 6px;
    line-height: 1;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    vertical-align: middle;
  }
  // 高度设在单元格上（含边框）；一行文字在行高里放得下，行高才是准的
  thead th,
  tbody tr > .tc-cell { height: var(--tc-row-h); }
  // 不滚动，表头不用吸顶
  thead th { position: static; }
}
// 基本表-分体：表头与表体之间留一条间距，不要外框和竖线，只留横向分隔线
.table-chart.mode-split {
  // 浅色卡片是白底：表头用白色，看起来就是透明的，吸顶时又能挡住下面滚过的行
  &:not(.is-dark) { --tc-head-bg: #fff; }
  .tc {
    .tc-cell { border-left: 0; border-right: 0; }
    thead th { border-top: 2px solid var(--tc-rule); color: var(--tc-text); }
    tbody tr:first-child > .tc-cell { padding-top: 14px; }
    tbody tr:last-child > .tc-cell { border-bottom: 2px solid var(--tc-rule); }
  }
}
// 固定行高时不要这条间距：行高就守不住了
.table-chart.is-fixed-rows.mode-split .tc tbody tr:first-child > .tc-cell { padding-top: 0; }

.tc-empty {
  display: flex;
  align-items: center;
  justify-content: center;
  height: 100%;
  min-height: 120px;
  color: #909399;
}
.table-chart.is-dark .tc-empty { color: #8fa3bf; }
.tc-notice {
  padding: 6px 10px;
  font-size: 12px;
  font-style: italic;
  color: var(--tc-text-sub);
  opacity: 0.85;
}
</style>
