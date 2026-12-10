<script setup lang="ts">
/**
 * 一整份报表的展示（查看页、门户报表页用）：各页上下排开，每页按真实纸张尺寸排，
 * 带抬头页脚，元素落在版心里。筛选器取值变化时各元素自己重查。
 * 页面通过 expose 的 collectTableQueries() 拿到每张表的查询参数，交给整份导出。
 *
 * 长表格自动跨页：开了「自动跨页」的表格元素，在原来那一页的框里只显示放得下的前几行，
 * 剩下的行切成若干续页，紧接在原来那一页后面（每页顶部重复表头，只放这张表）。
 * 续页上的那份表不取数，用原页那个元素取回来的同一份结果。每个虚拟页都是一个页面盒子，打印时一张纸一页。
 */
import { computed, provide, watch } from 'vue'
import type { FilterCondition } from '@/api/chart'
import type { ReportRenderData, ReportItemRender } from '@/api/report'
import type { FilterRole } from '@/api/panel'
import ReportPageShell from './ReportPageShell.vue'
import ReportElementBody from './ReportElementBody.vue'
import {
  parseReportLayout, describeItem, pageVars, periodText, mm, itemFrameStyle, countTables, planReportPages,
  type ReportLayout, type DescribedItem
} from '@/views/report/reportConfig'
import { REPORT_QUERY_KEY, queryChartInReport, useReportQueries, type ChartQueryFn } from './reportQuery'

const props = withDefaults(defineProps<{
  report: ReportRenderData
  /** 报表级筛选角色与当前生效的取值 */
  filterRoles?: FilterRole[]
  filterValues?: Record<string, any>
  /** 旧 URL 字段参数（filter_<field>_<op>），兼容保留 */
  legacyFilters?: FilterCondition[]
  /** 取数方式：不传 = 登录态的图表查询接口（门户传发布令牌接口） */
  query?: ChartQueryFn | null
  /** 发布令牌（门户报表页）：面板引用走令牌接口 */
  token?: string
  accessPassword?: string
  /** 打印时间（页脚显示用）；不传取当前时间 */
  now?: Date
}>(), {
  filterRoles: () => [],
  filterValues: () => ({}),
  legacyFilters: () => [],
  query: null,
  token: '',
  accessPassword: ''
})

const layout = computed<ReportLayout>(() => parseReportLayout(props.report.configJson))
const pages = computed(() => [...(props.report?.pages || [])].sort((a, b) => a.sortOrder - b.sortOrder))

/** 每页元素换算好的位置与样式（下标与 pages 对齐） */
const described = computed<DescribedItem[][]>(() => pages.value.map(page => (page.items || []).map(item => describeItem(item, layout.value))))

const period = computed(() => periodText(props.filterRoles, props.filterValues))
function varsAt(pageNumber: number) {
  return pageVars({
    reportName: props.report.name,
    layout: layout.value,
    pageNumber,
    pageCount: plan.value.pageCount,
    period: period.value,
    now: props.now
  })
}

function elementStyle(rect: { x: number; y: number; width: number; height: number }, style: DescribedItem['style']) {
  return { left: mm(rect.x), top: mm(rect.y), width: mm(rect.width), height: mm(rect.height), ...itemFrameStyle(style) }
}

// ---------- 取数 ----------

const { ctx, collectTableQueries } = useReportQueries(
  computed(() => props.query || queryChartInReport),
  computed(() => props.filterRoles),
  computed(() => props.filterValues),
  computed(() => props.legacyFilters)
)
provide(REPORT_QUERY_KEY, ctx)

const tableCount = computed(() => countTables(props.report))

// 页面把筛选器取值换成了新的对象（点"查询"以后才换）：让各元素按新取值重查
watch(() => [props.filterRoles, props.filterValues, props.legacyFilters], () => { ctx.version += 1 })

// ---------- 页面计划：原页 + 长表格的续页 ----------

const plan = computed(() => planReportPages(described.value, layout.value, ctx.tableRows))

/** 第 index 页的第 j 个元素（页面计划和 pages 是同一份下标，不会越界） */
function itemAt(index: number, j: number): ReportItemRender {
  return (pages.value[index]?.items || [])[j]!
}

/** 原页上的表格进不进固定行高模式：开了自动跨页、并且算出了分段才进 */
function frameRows(index: number, j: number): { rowHeightMm: number | null; rowRange: [number, number] | null } {
  const item = described.value[index]?.[j]
  const range = plan.value.pages[index]?.ranges[j]
  return item && range ? { rowHeightMm: item.pagination.rowHeight, rowRange: range } : { rowHeightMm: null, rowRange: null }
}

defineExpose({ collectTableQueries, tableCount, pageCount: computed(() => plan.value.pageCount) })
</script>

<template>
  <div class="report-document">
    <template v-for="(vp, index) in plan.pages" :key="pages[index]!.id || index">
      <!-- 原来那一页 -->
      <ReportPageShell class="report-document-page" :data-page="index" :layout="layout" :vars="varsAt(vp.pageNumber)">
        <div
          v-for="(item, j) in pages[index]!.items || []"
          :key="item.id || j"
          class="report-element"
          :style="elementStyle(described[index]![j]!.rect, described[index]![j]!.style)"
        >
          <ReportElementBody
            :item="item"
            :path="[index, j]"
            :token="token"
            :access-password="accessPassword"
            :row-height-mm="frameRows(index, j).rowHeightMm"
            :row-range="frameRows(index, j).rowRange"
          />
        </div>
      </ReportPageShell>

      <!-- 这张表剩下的行：续页紧接在原页后面，左右位置和宽度沿用原元素 -->
      <ReportPageShell
        v-for="c in vp.continuations"
        :key="`continuation-${pages[index]!.id || index}-${c.pageNumber}`"
        class="report-document-page is-continuation"
        :data-page="index"
        :layout="layout"
        :vars="varsAt(c.pageNumber)"
      >
        <div class="report-element" :style="elementStyle(c.rect, described[index]![c.itemIndex]!.style)">
          <ReportElementBody
            :item="itemAt(index, c.itemIndex)"
            :path="[index, c.itemIndex]"
            :token="token"
            :access-password="accessPassword"
            :row-height-mm="described[index]![c.itemIndex]!.pagination.rowHeight"
            :row-range="c.range"
            share-result
          />
        </div>
      </ReportPageShell>
    </template>
    <div v-if="pages.length === 0" class="report-document-empty">这份报表还没有页面</div>
  </div>
</template>

<style scoped>
.report-document {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 16px;
}

.report-document-page {
  box-shadow: 0 2px 12px rgba(0, 0, 0, 0.12);
}

.report-element {
  position: absolute;
  box-sizing: border-box;
  overflow: hidden;
}

.report-document-empty {
  padding: 60px 0;
  color: #909399;
}

/* 打印：页面盒子一张纸一页，不留间距和阴影（整页的规则在 useReportPrint 注入的样式里） */
@media print {
  .report-document { display: block; }
  .report-document-page {
    box-shadow: none;
    margin: 0;
  }
}
</style>
