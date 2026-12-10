<template>
  <div class="report-view" v-loading="loading">
    <!-- 工具栏（打印时不印）：标题、打印与导出、报表筛选器、页码 -->
    <div class="rv-toolbar no-print">
      <div class="rv-bar">
        <el-button link :icon="ArrowLeft" @click="router.push('/report')">报表列表</el-button>
        <h1 class="rv-name" :title="report?.name">{{ report?.name }}</h1>
        <el-button v-if="report && canDesign" link :icon="EditPen" @click="router.push(`/report/design/${report.id}`)">设计</el-button>
        <div class="rv-actions">
          <el-dropdown v-if="tableCount > 0" trigger="click" @command="exportAll">
            <el-button :loading="exporting" :icon="Download">导出表格<el-icon class="el-icon--right"><ArrowDown /></el-icon></el-button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item command="xlsx">Excel（每张表一个 Sheet）</el-dropdown-item>
                <el-dropdown-item command="csv">CSV{{ tableCount > 1 ? '（多张表打成压缩包）' : '' }}</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
          <el-button type="primary" :icon="Printer" @click="print">打印 / 另存 PDF</el-button>
        </div>
      </div>

      <!-- 报表级筛选器：查询后所有元素按各自绑定取数，抬头里的统计期间同步更新 -->
      <div v-if="filterRoles.length" class="rv-filter">
        <ParamFilterBar v-model="draftValues" :roles="filterRoles" @apply="applyFilters">
          <el-button type="primary" size="small" :icon="RefreshRight" @click="applyFilters">查询</el-button>
        </ParamFilterBar>
      </div>

      <div v-if="pageCount > 1" class="rv-pages">
        <span class="rv-pages-label">共 {{ pageCount }} 页{{ pageCount > pages.length ? `（${pages.length} 页 + 长表格的续页 ${pageCount - pages.length} 页）` : '' }}</span>
        <el-button
          v-for="(page, index) in pages"
          :key="page.id"
          size="small"
          :type="currentPage === index ? 'primary' : 'default'"
          :plain="currentPage === index"
          @click="jumpTo(index)"
        >{{ page.title || `第 ${index + 1} 页` }}</el-button>
      </div>
    </div>

    <div class="rv-body">
      <el-empty v-if="loadError && !loading" :description="loadError" />
      <ReportDocument
        v-else-if="report"
        ref="documentRef"
        class="report-print-area"
        :report="report"
        :filter-roles="filterRoles"
        :filter-values="appliedValues"
        :legacy-filters="legacyFilters"
        :now="now"
      />
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ArrowDown, ArrowLeft, Download, EditPen, Printer, RefreshRight } from '@element-plus/icons-vue'
import type { FilterCondition, TableExportFormat } from '@/api/chart'
import type { FilterRole } from '@/api/panel'
import { getReportRenderData, type ReportRenderData } from '@/api/report'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { parseParamUrlQuery, applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'
import ReportDocument from './components/ReportDocument.vue'
import { useReportPrint } from './components/useReportPrint'
import { downloadReport } from './components/reportExport'
import { parseReportConfig, parseReportLayout, filterNoteText, type ReportLayout } from './reportConfig'

const route = useRoute()
const router = useRouter()
const userStore = useUserStore()
const canDesign = computed(() => userStore.can('report.design'))

const loading = ref(false)
const loadError = ref('')
const report = ref<ReportRenderData | null>(null)
const documentRef = ref<InstanceType<typeof ReportDocument> | null>(null)

/** 报表级筛选角色；draftValues 是筛选栏上正在填的，appliedValues 是点了"查询"以后生效的 */
const filterRoles = ref<FilterRole[]>([])
const draftValues = ref<Record<string, any>>({})
const appliedValues = ref<Record<string, any>>({})
/** 旧 URL 字段参数（filter_<field>_<op>），兼容：按字段筛选传给服务端 */
const legacyFilters = ref<FilterCondition[]>([])

/** 打印时间：页脚显示用，点打印时刷新 */
const now = ref(new Date())

const layout = computed<ReportLayout | undefined>(() => (report.value ? parseReportLayout(report.value.configJson) : undefined))
useReportPrint(layout)

const pages = computed(() => [...(report.value?.pages || [])].sort((a, b) => a.sortOrder - b.sortOrder))
const tableCount = computed(() => documentRef.value?.tableCount ?? 0)
/** 页数把长表格的续页算在内（各表取到数以后才定得下来）；取到之前先按报表的页面数显示 */
const pageCount = computed(() => documentRef.value?.pageCount || pages.value.length)

async function loadReport() {
  loading.value = true
  loadError.value = ''
  report.value = null
  try {
    const res = await getReportRenderData(Number(route.params.id))
    if (res.code === 0 && res.data) {
      report.value = res.data
      const roles = parseReportConfig(res.data.configJson || '{}').filterRoles
      filterRoles.value = roles
      const parsed = parseParamUrlQuery(route.query as Record<string, any>, roles)
      applyParamDefaults(roles, parsed.values, userStore.orgId || undefined)
      draftValues.value = parsed.values
      appliedValues.value = { ...parsed.values }
      legacyFilters.value = parsed.legacyFilters
      currentPage.value = 0
    } else {
      loadError.value = res.message || '报表加载失败'
    }
  } catch (e: any) {
    loadError.value = e?.response?.data?.message || '报表加载失败'
  } finally {
    loading.value = false
  }
}

onMounted(() => loadReport())
// 在应用内从一个报表切到另一个报表时路由记录不变、只有 id 变了，组件会被复用；带着不同参数回到同一份报表也一样
watch([() => route.params.id, () => JSON.stringify(route.query)], () => loadReport())

/** 查询：把筛选栏上的取值换成一份新的生效取值，报表里的元素据此重查 */
function applyFilters() {
  appliedValues.value = { ...draftValues.value }
}

// ---------- 翻页：滚动到某一页；滚动时记下正在看第几页 ----------

const currentPage = ref(0)

async function jumpTo(index: number) {
  currentPage.value = index
  await nextTick()
  // 每个页面盒子（长表格的续页也算）都记着自己属于报表的第几页：第一个对得上的就是这一页本身
  pageElements().find(el => el.dataset.page === String(index))?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}

function pageElements(): HTMLElement[] {
  return Array.from(document.querySelectorAll<HTMLElement>('.report-print-area .report-document-page'))
}

// 滚动时记下正在看第几页（每 150 毫秒最多算一次）。续页记的是它所属的那一页
let lastCalc = 0
function onScroll() {
  const nowTs = Date.now()
  if (nowTs - lastCalc < 150) return
  lastCalc = nowTs
  const els = pageElements()
  if (!els.length) return
  // 第一个底边还在工具栏下面的页面就是当前页
  const line = 140
  let page = Number(els[0]!.dataset.page || 0)
  for (let i = 0; i < els.length; i++) {
    if (els[i]!.getBoundingClientRect().bottom > line) { page = Number(els[i]!.dataset.page || 0); break }
    page = Number(els[i]!.dataset.page || 0)
  }
  currentPage.value = page
}
onMounted(() => window.addEventListener('scroll', onScroll, { passive: true }))
onBeforeUnmount(() => window.removeEventListener('scroll', onScroll))

// ---------- 打印与导出 ----------

const exporting = ref(false)

async function print() {
  // 页脚的打印时间按点打印的那一刻算；等页面按新时间排好再调打印
  now.value = new Date()
  await nextTick()
  window.print()
}

async function exportAll(format: TableExportFormat) {
  if (!report.value || exporting.value) return
  exporting.value = true
  try {
    await downloadReport(report.value, {
      format,
      filterNote: filterNoteText(filterRoles.value, appliedValues.value),
      // 每张表带上与页面上相同的筛选参数，按页面顺序
      queries: documentRef.value?.collectTableQueries() || []
    })
  } finally {
    exporting.value = false
  }
}
</script>

<style scoped>
.report-view { min-height: 100vh; background: #f0f2f5; padding-bottom: 32px; }

.rv-toolbar {
  position: sticky;
  top: 0;
  z-index: 20;
  background: #fff;
  border-bottom: 1px solid #e4e7ed;
  padding: 10px 24px 8px;
  box-shadow: 0 2px 8px rgba(0, 0, 0, 0.04);
}
.rv-bar { display: flex; align-items: center; gap: 12px; }
.rv-name {
  flex: 1;
  min-width: 0;
  margin: 0;
  font-size: 18px;
  font-weight: 600;
  color: #303133;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.rv-actions { display: flex; align-items: center; gap: 8px; flex-shrink: 0; }
.rv-actions .el-dropdown { margin-right: 8px; }

.rv-filter { margin-top: 8px; }
.rv-pages {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  margin-top: 8px;
}
.rv-pages-label { font-size: 13px; color: #909399; margin-right: 4px; }

.rv-body { padding: 20px 16px 0; }

@media (max-width: 720px) {
  .rv-bar { flex-wrap: wrap; }
  .rv-name { flex-basis: 100%; order: 3; }
}
</style>
