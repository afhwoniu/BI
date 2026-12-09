<script setup lang="ts">
/**
 * 一整份报表的展示（查看页、门户报表页用）：各页上下排开，每页按真实纸张尺寸排，
 * 带抬头页脚，元素落在版心里。筛选器取值变化时各元素自己重查。
 * 页面通过 expose 的 collectTableQueries() 拿到每张表的查询参数，交给整份导出。
 */
import { computed, provide, watch } from 'vue'
import type { FilterCondition } from '@/api/chart'
import type { ReportRenderData } from '@/api/report'
import type { FilterRole } from '@/api/panel'
import ReportPageShell from './ReportPageShell.vue'
import ReportElementBody from './ReportElementBody.vue'
import { parseReportLayout, describeItem, pageVars, periodText, mm, itemFrameStyle, countTables, type ReportLayout } from '@/views/report/reportConfig'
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
const described = computed(() => pages.value.map(page => (page.items || []).map(item => describeItem(item, layout.value))))

const period = computed(() => periodText(props.filterRoles, props.filterValues))
function varsAt(index: number) {
  return pageVars({
    reportName: props.report.name,
    layout: layout.value,
    pageNumber: index + 1,
    pageCount: pages.value.length,
    period: period.value,
    now: props.now
  })
}

function elementStyle(rect: { x: number; y: number; width: number; height: number }, style: ReturnType<typeof describeItem>['style']) {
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

defineExpose({ collectTableQueries, tableCount })
</script>

<template>
  <div class="report-document">
    <ReportPageShell v-for="(page, index) in pages" :key="page.id || index" class="report-document-page" :layout="layout" :vars="varsAt(index)">
      <div
        v-for="(item, j) in page.items || []"
        :key="item.id || j"
        class="report-element"
        :style="elementStyle(described[index]![j]!.rect, described[index]![j]!.style)"
      >
        <ReportElementBody :item="item" :path="[index, j]" :token="token" :access-password="accessPassword" />
      </div>
    </ReportPageShell>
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
