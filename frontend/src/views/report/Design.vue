<template>
  <div class="report-design" v-loading="loading">
    <!-- 工具栏 -->
    <div class="rd-toolbar">
      <div class="rd-bar">
        <el-button link :icon="ArrowLeft" @click="router.push('/report')">返回</el-button>
        <el-input v-model="reportName" class="rd-name" placeholder="报表名称" maxlength="200" :disabled="!doc" />
        <span v-if="dirty" class="rd-dirty" title="有未保存的修改">未保存</span>
        <div class="rd-spacer" />
        <span v-if="doc" class="rd-page-pos">第 {{ pageIndex + 1 }} / {{ doc.pages.length }} 页</span>
        <el-button-group size="small">
          <el-button :disabled="pageIndex === 0" title="上一页" @click="switchPage(pageIndex - 1)">上一页</el-button>
          <el-button :disabled="!doc || pageIndex >= doc.pages.length - 1" title="下一页" @click="switchPage(pageIndex + 1)">下一页</el-button>
        </el-button-group>
        <el-button-group size="small" class="rd-history">
          <el-button :icon="RefreshLeft" :disabled="!canUndo" :title="undoTitle" @click="undo" />
          <el-button :icon="RefreshRight" :disabled="!canRedo" :title="redoTitle" @click="redo" />
        </el-button-group>
        <el-button-group size="small" class="rd-zoom">
          <el-button :icon="ZoomOut" title="缩小" @click="setZoom(zoom - 0.1)" />
          <el-button title="缩放比例" style="min-width: 58px">{{ Math.round(zoom * 100) }}%</el-button>
          <el-button :icon="ZoomIn" title="放大" @click="setZoom(zoom + 0.1)" />
          <el-button :icon="FullScreen" :type="fitMode ? 'primary' : 'default'" title="适应宽度" @click="fitWidth" />
        </el-button-group>
        <el-switch v-model="snapEnabled" active-text="吸附" title="拖动时对齐版心和其它元素的边线" />
        <el-button :icon="Filter" @click="filterDialog = true">筛选器{{ filterRoles.length ? `（${filterRoles.length}）` : '' }}</el-button>
        <el-button :icon="Setting" @click="settingsDialog = true">报表设置</el-button>
        <el-button :icon="Printer" :loading="saving" title="先保存，再在新标签页打开查看页" @click="preview">预览</el-button>
        <el-button type="primary" :loading="saving" title="保存整份报表（Ctrl+S）" @click="save">保存</el-button>
      </div>
      <div v-if="filterRoles.length" class="rd-bar rd-sub">
        <span class="rd-sub-label">预览筛选</span>
        <ParamFilterBar v-model="previewDraft" :roles="filterRoles" @apply="applyPreview">
          <el-button type="primary" size="small" :icon="RefreshRight" @click="applyPreview">查询</el-button>
        </ParamFilterBar>
      </div>
    </div>

    <el-result v-if="loadError && !loading" icon="error" title="报表加载失败" :sub-title="loadError">
      <template #extra><el-button type="primary" @click="router.push('/report')">返回报表列表</el-button></template>
    </el-result>

    <div v-else-if="doc" class="rd-body">
      <!-- 左侧：页面与元素库 -->
      <aside class="rd-left">
        <section class="rd-section">
          <h4>页面（{{ doc.pages.length }}）</h4>
          <div class="rd-page-list">
            <div
              v-for="(p, i) in doc.pages"
              :key="p.key"
              class="rd-page-row"
              :class="{ 'is-active': i === pageIndex }"
              :title="p.title"
              @click="switchPage(i)"
            >
              <span class="rd-page-no">{{ i + 1 }}</span>
              <span class="rd-page-title">{{ p.title || '未命名页' }}</span>
              <span class="rd-page-count">{{ p.items.length }}</span>
              <!-- 这一页有开了自动跨页的长表格：预览、打印时后面会多出续页 -->
              <span v-if="plan.extraPages[i] > 0" class="rd-page-extra" :title="`长表格的续页：预览、打印时紧接在这一页后面`">续 {{ plan.extraPages[i] }} 页</span>
            </div>
          </div>
          <el-button class="rd-add-page" :icon="Plus" @click="addPage">新增页面</el-button>
          <div v-if="page" class="rd-page-tools">
            <el-input :model-value="page.title" size="small" maxlength="200" placeholder="当前页名称" @update:model-value="setPageTitle" />
            <el-button-group size="small">
              <el-button :icon="ArrowUp" :disabled="pageIndex === 0" title="上移这一页" @click="movePage(-1)" />
              <el-button :icon="ArrowDown" :disabled="pageIndex >= doc.pages.length - 1" title="下移这一页" @click="movePage(1)" />
              <el-button :icon="CopyDocument" title="复制这一页" @click="copyPage" />
              <el-button :icon="Delete" type="danger" plain title="删除这一页" @click="removePage" />
            </el-button-group>
          </div>
        </section>

        <section class="rd-section">
          <h4>添加元素</h4>
          <p class="rd-hint">点一下加到当前页，也可以点后再到右侧更换。</p>
          <div class="rd-library">
            <div class="rd-tile" @click="openPicker('add', 'chart')">
              <el-icon><Histogram /></el-icon><span>图表 / 表格</span>
            </div>
            <div class="rd-tile" @click="openPicker('add', 'panel')">
              <el-icon><DataBoard /></el-icon><span>面板引用</span>
            </div>
            <div class="rd-tile" @click="addText">
              <el-icon><Document /></el-icon><span>文字</span>
            </div>
            <div class="rd-tile" @click="addImage">
              <el-icon><Picture /></el-icon><span>图片</span>
            </div>
          </div>
          <p class="rd-hint">
            拖动元素移动位置，拖四个角和边调大小；位置和尺寸都是毫米，打印出来与画面一致。
          </p>
        </section>
      </aside>

      <!-- 中间：所见即所得的画布 -->
      <main :ref="onCanvasArea" class="rd-canvas" :class="{ 'is-dragging': !!drag }">
        <div class="rd-scaler" :style="scalerStyle">
          <div class="rd-canvas-zoom" :style="{ transform: `scale(${zoom})` }">
            <ReportPageShell class="rd-page" :layout="layout" :vars="canvasVars">
              <template v-for="(item, j) in page!.items" :key="item.key">
                <div
                  class="design-element"
                  :class="{ 'is-selected': selectedKey === item.key, 'is-resizing': isResizing(item) }"
                  :style="elementStyle(item)"
                  @pointerdown="onPointerDown($event, item, 'move')"
                >
                  <div class="design-element-body">
                    <ReportElementBody
                      :item="bodyOf(item)"
                      :path="[pageIndex, j]"
                      :row-height-mm="frameRows(j).rowHeightMm"
                      :row-range="frameRows(j).rowRange"
                    />
                  </div>
                </div>
              </template>

              <!-- 开了自动跨页的长表格：画布上只显示第一段，这里标出预览、打印时会续几页 -->
              <div
                v-for="note in continuationNotes"
                :key="note.key"
                class="design-continuation"
                :class="{ 'is-warning': note.warning }"
                :style="note.style"
                :title="note.title"
              >{{ note.text }}</div>

              <!-- 选中元素的手柄：盖在元素上面一层，不被元素自己的裁剪切掉 -->
              <div v-if="selected" class="design-handles" :style="rectStyle(rectOf(selected))">
                <span
                  v-for="h in RESIZE_HANDLES"
                  :key="h"
                  :class="`handle handle-${h}`"
                  @pointerdown="onPointerDown($event, selected, h)"
                ></span>
              </div>
              <div v-if="drag" class="design-size" :style="sizeLabelStyle">{{ sizeLabel }}</div>

              <div
                v-for="(g, i) in guides"
                :key="i"
                class="design-guide"
                :class="g.axis === 'v' ? 'is-v' : 'is-h'"
                :style="g.axis === 'v' ? { left: mm(g.pos) } : { top: mm(g.pos) }"
              ></div>

              <div v-if="page!.items.length === 0" class="design-empty">从左侧添加元素，比如一个面板引用、一张表格和一段说明文字</div>
            </ReportPageShell>
          </div>
        </div>
      </main>

      <!-- 右侧：选中元素的属性；没选中时是这一页的概况 -->
      <aside class="rd-right">
        <DesignItemPanel
          v-if="selected"
          :key="selected.key"
          :item="selected"
          :layout="layout"
          :filter-roles="filterRoles"
          :continuation-pages="itemContinuations(selected)"
          :blocked="isBlocked(selected)"
          @will-change="willChange($event, true)"
          @pick-chart="openPicker('replace', 'chart')"
          @pick-panel="openPicker('replace', 'panel')"
          @duplicate="duplicateItem(selected)"
          @remove="removeItem(selected)"
          @move-layer="moveLayer(selected, $event)"
        />
        <div v-else-if="page" class="rd-page-info">
          <h4>这一页的元素（{{ page.items.length }}）</h4>
          <p class="rd-hint">点一下选中，按 Delete 删除，Ctrl+D 复制。</p>
          <div
            v-for="item in page.items"
            :key="item.key"
            class="rd-item-row"
            :class="{ 'is-selected': selectedKey === item.key }"
            @click="selectedKey = item.key"
          >
            <span class="rd-item-type">{{ ITEM_TYPE_LABELS[item.itemType] }}</span>
            <span class="rd-item-name">{{ itemName(item) }}</span>
            <span class="rd-item-pos">{{ rectText(item.rect) }}</span>
          </div>
          <el-empty v-if="page.items.length === 0" description="这一页还是空的" :image-size="60" />
          <h4 class="rd-gap">报表</h4>
          <p class="rd-hint">
            {{ PAPER_SIZES[layout.paper].label }} · {{ layout.orientation === 'landscape' ? '横向' : '纵向' }} · 共 {{ plan.pageCount }} 页{{ plan.pageCount > doc.pages.length ? `（${doc.pages.length} 页 + 长表格的续页 ${plan.pageCount - doc.pages.length} 页）` : '' }}<br />
            版心 {{ content.width }} × {{ content.height }} 毫米
          </p>
          <el-button size="small" :icon="Setting" @click="settingsDialog = true">报表设置</el-button>
          <el-button size="small" :icon="Filter" @click="filterDialog = true">筛选器</el-button>
        </div>
      </aside>
    </div>

    <!-- 弹窗：报表设置、筛选器、选图表、选面板 -->
    <ReportSettingsDialog v-model="settingsDialog" :layout="layout" @apply="applyLayout" />
    <ReportFilterDialog v-model="filterDialog" :roles="doc?.filterRoles || []" />
    <PickListDialog v-model="chartPicker" title="选择图表" :rows="chartRows" :loading="librariesLoading" @pick="onPickChart" />
    <PickListDialog v-model="panelPicker" title="选择面板" :rows="panelRows" :loading="librariesLoading" @pick="onPickPanel" />
  </div>
</template>

<script setup lang="ts">
/**
 * 报表设计器（多端方案阶段6）。中间是按真实纸张比例排的画布，元素的位置和尺寸都是毫米；
 * 左边管理页面、添加元素，右边改选中元素的属性。保存时整份报表一次落库（PUT /reports/{id}/document），
 * 页面的增删改排序、元素的挪动都在这一个请求里。
 */
import { computed, nextTick, onBeforeUnmount, onMounted, provide, reactive, ref, watch } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import {
  ArrowDown, ArrowLeft, ArrowUp, CopyDocument, DataBoard, Delete, Document, Filter, FullScreen,
  Histogram, Picture, Plus, Printer, RefreshLeft, RefreshRight, Setting, ZoomIn, ZoomOut
} from '@element-plus/icons-vue'
import { getChartList, type Chart } from '@/api/chart'
import type { FilterCondition } from '@/api/chart'
import { getPanelList, type Panel } from '@/api/panel'
import { getReportDetail, saveReportDocument, type ReportDetail } from '@/api/report'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { applyParamDefaults } from '@/utils/chartParams'
import { useUserStore } from '@/stores/user'
import ReportPageShell from './components/ReportPageShell.vue'
import ReportElementBody, { type ReportItemBodyItem } from './components/ReportElementBody.vue'
import DesignItemPanel from './components/DesignItemPanel.vue'
import ReportSettingsDialog from './components/ReportSettingsDialog.vue'
import ReportFilterDialog from './components/ReportFilterDialog.vue'
import PickListDialog, { type PickRow } from './components/PickListDialog.vue'
import { REPORT_QUERY_KEY, queryChartInReport, useReportQueries } from './components/reportQuery'
import { cloneJson, createHistory } from './history'
import {
  DEFAULT_LAYOUT, DEFAULT_ITEM_STYLE, PAPER_SIZES, RESIZE_HANDLES, applyResize, clampRect, contentSizeMm, defaultRect,
  describeDesignItem, fromDesignDocument, itemFrameStyle, mm, newKey, pageSizeMm, pageVars, periodText, planReportPages,
  snapMove, snapResize, toDesignDocument,
  type DesignDocument, type DesignItem, type DesignItemType, type DesignPage, type Guide, type RectMm,
  type ReportLayout, type ResizeHandle, type ReportItemStyle, type TableRowsInfo
} from './reportConfig'
import type { TableShape } from '@/components/chart/tableModel'

const route = useRoute()
const router = useRouter()
const userStore = useUserStore()

const MAX_PAGES = 50
const MAX_ITEMS_PER_PAGE = 200
/** 96 像素 = 1 英寸 = 25.4 毫米 */
const PX_PER_MM = 96 / 25.4

const ITEM_TYPE_LABELS: Record<DesignItemType, string> = { chart: '图表', panel: '面板', text: '文字', image: '图片' }

const loading = ref(false)
const saving = ref(false)
const loadError = ref('')
const dirty = ref(false)
let suspendDirty = false

const doc = ref<DesignDocument | null>(null)
const pageIndex = ref(0)
const selectedKey = ref<string | null>(null)
const zoom = ref(1)
const fitMode = ref(true)
const snapEnabled = ref(true)

const settingsDialog = ref(false)
const filterDialog = ref(false)
const chartPicker = ref(false)
const panelPicker = ref(false)

const layout = computed<ReportLayout>(() => doc.value?.layout ?? DEFAULT_LAYOUT)
/** 当前页；下标万一越界时退回第一页 */
const page = computed<DesignPage | null>(() =>
  doc.value?.pages[pageIndex.value] ?? doc.value?.pages[0] ?? null
)
const content = computed(() => contentSizeMm(layout.value))
const selected = computed<DesignItem | null>(() => page.value?.items.find(i => i.key === selectedKey.value) ?? null)

/** 报表名称：还没载入时是空的，载入后直接改在工作副本上 */
const reportName = computed({
  get: () => doc.value?.name ?? '',
  set: (value: string) => {
    if (!doc.value) return
    willChange('修改名称', true)
    doc.value.name = value
  }
})

// ---------- 撤销 / 重做 ----------
// 快照式：文档每改一次存一份（见 history.ts）。文档的改动都汇到下面 watch(doc) 一处，
// 每个改动入口先说一句「这一步叫什么」，监听里取用；没说的（右侧属性面板直接改元素）记成「编辑属性」。

/** 一份快照：文档 + 当时停在第几页（撤销、重做以后回到那一页） */
interface Snapshot {
  doc: DesignDocument
  page: number
}

const history = createHistory<Snapshot>({ limit: 60 })
/** 接下来这次改动的名字；用一次就清 */
let pendingAction: { label: string; merge: boolean } | null = null
/** merge = true 表示和上一步同名的改动可以并成一步（打字、连续微调这类） */
function willChange(label: string, merge = false) {
  pendingAction = { label, merge }
}

/** 最近一次保存（或载入）时的文档内容：撤销回到这个内容就算「已保存」 */
let savedJson = ''
const serialize = () => (doc.value ? JSON.stringify(doc.value) : '')

const { canUndo, canRedo, undoLabel, redoLabel } = history
const undoTitle = computed(() => (canUndo.value ? `撤销：${undoLabel.value}（Ctrl+Z）` : '没有可撤销的操作'))
const redoTitle = computed(() => (canRedo.value ? `重做：${redoLabel.value}（Ctrl+Shift+Z）` : '没有可重做的操作'))

function restore(state: Snapshot | null) {
  if (!state) return
  // 取出来的是历史里的快照本身：复制一份再交给设计器，免得继续编辑把快照改掉
  const work = cloneJson(state.doc)
  withHold(() => { doc.value = work })
  pageIndex.value = Math.min(Math.max(state.page, 0), work.pages.length - 1)
  // 撤回到上次保存时的内容，「未保存」标记跟着去掉
  dirty.value = serialize() !== savedJson
}

function undo() {
  if (saving.value || !doc.value) return
  restore(history.undo())
}

function redo() {
  if (saving.value || !doc.value) return
  restore(history.redo())
}

/**
 * 保存以后：历史快照里当时还没有编号的页面、元素，按临时键对上正式编号。
 * 这样撤销回保存之前再保存，后端按更新处理，不会重复新建。
 */
function rebindHistoryIds() {
  const work = doc.value
  if (!work) return
  const ids = new Map<string, number>()
  for (const p of work.pages) {
    if (p.id !== undefined) ids.set(p.key, p.id)
    for (const i of p.items) if (i.id !== undefined) ids.set(i.key, i.id)
  }
  history.rewrite(state => {
    for (const p of state.doc.pages) {
      const pageId = ids.get(p.key)
      if (pageId !== undefined) p.id = pageId
      for (const i of p.items) {
        const id = ids.get(i.key)
        if (id !== undefined) i.id = id
      }
    }
    return state
  })
}

// ---------- 预览取数：画布里的图表按报表筛选器（预览筛选）取数，与查看页同一套 ----------

const filterRoles = computed(() => doc.value?.filterRoles ?? [])
const previewDraft = ref<Record<string, any>>({})
const previewValues = ref<Record<string, any>>({})

const { ctx } = useReportQueries(
  computed(() => queryChartInReport),
  filterRoles,
  computed(() => previewValues.value),
  computed<FilterCondition[]>(() => [])
)
provide(REPORT_QUERY_KEY, ctx)

function applyPreview() {
  previewValues.value = { ...previewDraft.value }
  ctx.version += 1
}

/** 预览筛选栏预填默认值（本月、当前用户组织等）：服务端查询时会按同一套来源兜底，这里填上是为了抬头里的统计期间看得到 */
function prefillPreview() {
  applyParamDefaults(filterRoles.value, previewDraft.value, userStore.orgId || undefined)
}

// 筛选器弹窗关掉以后（新加了带默认值的筛选器）再预填一次
watch(filterDialog, (open) => {
  if (open) {
    // 弹窗直接改工作副本里的筛选器：先备好这一步的名字，关窗时没用上就清掉
    willChange('编辑筛选器', true)
  } else {
    pendingAction = null
    prefillPreview()
  }
})

// ---------- 长表格自动跨页：画布上的表格只显示第一段，元素上标出预览、打印时会续几页 ----------

/**
 * 各张表最近一次报上来的行数形状。画布上只有当前页的元素在取数，切页以后它们的行数就撤掉了，
 * 所以另记一份（键带页面、元素、图表：换了图表的旧记录自然作废），别的页的续页数、总页数才算得出来。
 * 没打开过的页、或者刚换了筛选还没重查的表，按上次记的算。
 */
const knownShapes = reactive<Record<string, TableShape>>({})
watch(() => ({ ...ctx.tableRows }), (rows) => {
  for (const [key, shape] of Object.entries(rows)) {
    if (!shape) continue
    const [p, j] = key.split('.')
    const owner = doc.value?.pages[Number(p)]
    const item = owner?.items[Number(j)]
    if (owner && item) knownShapes[`${owner.key}/${item.key}:${item.chartId}`] = shape
  }
})

const shapeKey = (page: DesignPage, item: DesignItem) => `${page.key}/${item.key}:${item.chartId}`

/** 页面计划要的行数形状（按「页下标.元素下标」） */
const shapesByPath = computed<Record<string, TableRowsInfo>>(() => {
  const out: Record<string, TableRowsInfo> = {}
  doc.value?.pages.forEach((p, i) => p.items.forEach((item, j) => {
    const shape = knownShapes[shapeKey(p, item)]
    if (shape) out[`${i}.${j}`] = shape
  }))
  return out
})

/** 整份报表的页面计划：每一页的表格显示第几行到第几行、后面有几个续页（与查看页同一个函数） */
const plan = computed(() => (doc.value
  ? planReportPages(doc.value.pages.map(p => p.items.map(item => describeDesignItem(item, layout.value))), layout.value, shapesByPath.value)
  : { pages: [], extraPages: [] as number[], pageCount: 0 }))

/** 画布上第 j 个元素进不进固定行高模式：开了自动跨页、并且算出了分段才进 */
function frameRows(j: number): { rowHeightMm: number | null; rowRange: [number, number] | null } {
  const current = page.value
  const range = plan.value.pages[pageIndex.value]?.ranges[j]
  const described = current ? describeDesignItem(current.items[j]!, layout.value) : null
  return described && range ? { rowHeightMm: described.pagination.rowHeight, rowRange: range } : { rowHeightMm: null, rowRange: null }
}

/** 这个元素在预览、打印时会续几页 */
function itemContinuations(item: DesignItem): number {
  const j = page.value?.items.indexOf(item) ?? -1
  return j < 0 ? 0 : (plan.value.pages[pageIndex.value]?.continuations.filter(c => c.itemIndex === j).length ?? 0)
}

/** 开了自动跨页却分不了段（续页放不下表头加一行） */
function isBlocked(item: DesignItem): boolean {
  const j = page.value?.items.indexOf(item) ?? -1
  return j >= 0 && (plan.value.pages[pageIndex.value]?.blocked.includes(j) ?? false)
}

/** 画布上贴在长表格上的标注：续几页；或者提示分不了段 */
const continuationNotes = computed(() => {
  const current = page.value
  const currentPlan = plan.value.pages[pageIndex.value]
  if (!current || !currentPlan) return []
  const notes: { key: string; text: string; title: string; warning: boolean; style: Record<string, string> }[] = []
  current.items.forEach((item, j) => {
    const count = currentPlan.continuations.filter(c => c.itemIndex === j).length
    const blocked = currentPlan.blocked.includes(j)
    if (count === 0 && !blocked) return
    const r = rectOf(item)
    // 标在元素上方；元素贴着版心顶边时改到框里，免得被纸边裁掉
    const above = r.y >= 6
    notes.push({
      key: item.key,
      text: blocked ? '表头放不下一页，没法自动跨页' : `预览/打印时自动续 ${count} 页`,
      title: blocked ? '行高太大或者表头行数太多，一页的版心放不下表头加一行数据：把行高调小一点' : '画布上只显示放得下的前几行；预览、打印时其余的行接着排到后面的续页上，每页重复表头',
      warning: blocked,
      style: { left: mm(r.x), top: mm(above ? r.y : r.y + 1), ...(above ? { transform: 'translateY(-100%)', marginTop: '-1mm' } : {}) }
    })
  })
  return notes
})

const canvasVars = computed(() => pageVars({
  reportName: doc.value?.name || '',
  layout: layout.value,
  pageNumber: pageIndex.value + 1,
  // 总页数把长表格的续页算在内，和查看页、打印出来的一致
  pageCount: plan.value.pageCount || 1,
  period: periodText(filterRoles.value, previewValues.value)
}))

// ---------- 载入与保存 ----------

async function loadReport() {
  const id = Number(route.params.id)
  if (!id) {
    loadError.value = '缺少报表 ID'
    return
  }
  loading.value = true
  loadError.value = ''
  doc.value = null
  try {
    const res = await getReportDetail(id)
    if (res.code === 0 && res.data) {
      // 载入不算修改
      const loaded = toDesignDocument(res.data)
      withHold(() => { doc.value = loaded })
      // 换了一份报表：上一份各张表的行数不能带过来
      for (const key of Object.keys(knownShapes)) delete knownShapes[key]
      // 载入的内容就是撤销历史的起点，也是「上次保存」的内容
      history.reset({ doc: cloneJson(loaded), page: 0 })
      savedJson = JSON.stringify(loaded)
      pageIndex.value = 0
      selectedKey.value = null
      dirty.value = false
      fitMode.value = true
      // 预览筛选按默认值先查一遍：一打开设计器，画布里的图和抬头的统计期间就是带上筛选的样子
      previewDraft.value = {}
      prefillPreview()
      previewValues.value = { ...previewDraft.value }
      await nextTick()
      updateFit()
    } else {
      loadError.value = res.message || '报表加载失败'
    }
  } catch (e: any) {
    loadError.value = e?.response?.data?.message || '报表加载失败'
  } finally {
    loading.value = false
  }
}

// 文档的任何改动都从这里过：标「未保存」，并存一份快照给撤销用。
// 程序自己改的（载入、保存后记编号、撤销重做）由 withHold 拦下，不算用户的改动。
watch(doc, () => {
  if (suspendDirty) return
  const work = doc.value
  if (!work) return
  dirty.value = true
  const action = pendingAction ?? { label: '编辑属性', merge: true }
  pendingAction = null
  history.push({ doc: cloneJson(work), page: pageIndex.value }, action.label, action.merge)
}, { deep: true })

/**
 * 程序自己要改文档（载入、保存后记编号、撤销重做）：这些不算用户的改动。
 * 这里的监听是异步的，要等这一轮更新跑完才知道有没有触发，所以等一轮再恢复。
 * （早先是「跳过下一次」：保存一份已经保存过的报表时编号都没变、监听没触发，
 *   开关就一直开着，之后的修改既不标「未保存」也不提醒。）
 */
function withHold(run: () => void) {
  suspendDirty = true
  try {
    run()
  } finally {
    nextTick(() => { suspendDirty = false })
  }
}

/** 保存后把新建的页面、元素的 id 记回来：再次保存时按更新处理，不会重复新建 */
function mergeIds(saved: ReportDetail) {
  const work = doc.value
  if (!work) return
  // 记 id 不算修改：否则刚保存完又变成"未保存"
  withHold(() => {
    saved.pages.forEach((savedPage, i) => {
      const workPage = work.pages[i]
      if (!workPage) return
      workPage.id = savedPage.id
      savedPage.items.forEach((savedItem, j) => {
        if (workPage.items[j]) workPage.items[j]!.id = savedItem.id
      })
    })
  })
}

/** 保存整份报表；成功返回 true */
async function save(): Promise<boolean> {
  const work = doc.value
  if (!work || saving.value) return false
  if (!work.name.trim()) {
    ElMessage.warning('请填写报表名称')
    return false
  }
  if (work.pages.some(p => p.items.some(i => i.itemType === 'chart' && !i.chartId))) {
    ElMessage.warning('有图表元素还没有选图表：选中它后点"更换图表"，或者删掉它')
    return false
  }
  if (work.pages.some(p => p.items.some(i => i.itemType === 'panel' && !i.panelId))) {
    ElMessage.warning('有面板引用还没有选面板：选中它后点"更换面板"，或者删掉它')
    return false
  }
  saving.value = true
  try {
    const res = await saveReportDocument(work.id, fromDesignDocument(work))
    if (res.code === 0 && res.data) {
      mergeIds(res.data)
      dirty.value = false
      // 现在的内容 = 已保存的内容；历史快照里的临时键换成正式编号
      rebindHistoryIds()
      savedJson = serialize()
      return true
    }
    ElMessage.error(res.message || '保存失败')
    return false
  } catch (e: any) {
    // 内容不合法（名称、JSON、引用）时后端给 400 和原因，原因可以直接给用户看
    ElMessage.error(e?.response?.data?.message || '保存失败')
    return false
  } finally {
    saving.value = false
  }
}

async function preview() {
  if (await save()) window.open(`/report/view/${doc.value?.id}`, '_blank')
}

// ---------- 离开提醒 ----------

async function confirmLeave(): Promise<boolean> {
  if (!dirty.value) return true
  try {
    await ElMessageBox.confirm('这份报表有未保存的修改，离开后会丢失。', '未保存的修改', {
      type: 'warning', confirmButtonText: '不保存，离开', cancelButtonText: '留下'
    })
    return true
  } catch {
    return false
  }
}

onBeforeRouteLeave(() => confirmLeave())
onBeforeRouteUpdate(() => confirmLeave())

// 在应用内切到另一份报表（路由记录不变、只有 id 变了，组件会被复用）：重新载入
watch(() => route.params.id, () => {
  if (Number(route.params.id) !== doc.value?.id) loadReport()
})

function onBeforeUnload(e: BeforeUnloadEvent) {
  if (!dirty.value) return
  e.preventDefault()
  e.returnValue = ''
}
onMounted(() => window.addEventListener('beforeunload', onBeforeUnload))
onBeforeUnmount(() => window.removeEventListener('beforeunload', onBeforeUnload))

// ---------- 页面管理 ----------

function switchPage(index: number) {
  if (!doc.value || index < 0 || index >= doc.value.pages.length) return
  pageIndex.value = index
  selectedKey.value = null
}

function addPage() {
  const work = doc.value
  if (!work) return
  if (work.pages.length >= MAX_PAGES) {
    ElMessage.warning(`一份报表最多 ${MAX_PAGES} 页`)
    return
  }
  willChange('新增页面')
  work.pages.push({ key: newKey('page'), title: `第${work.pages.length + 1}页`, items: [] })
  pageIndex.value = work.pages.length - 1
  selectedKey.value = null
}

/** 当前页名称：输入框里连续打字并成一步 */
function setPageTitle(value: string) {
  const current = page.value
  if (!current || current.title === value) return
  willChange('修改页名', true)
  current.title = value
}

async function removePage() {
  const work = doc.value
  const current = page.value
  if (!work || !current) return
  if (work.pages.length <= 1) {
    ElMessage.warning('至少保留一页')
    return
  }
  try {
    await ElMessageBox.confirm(
      `删除「${current.title}」这一页${current.items.length ? `和里面的 ${current.items.length} 个元素` : ''}？保存后生效。`,
      '删除页面', { type: 'warning', confirmButtonText: '删除', cancelButtonText: '取消' }
    )
  } catch {
    return
  }
  // 弹窗确认期间文档可能变了（比如当前页换了）：再核对一次删的还是这一页
  const index = work.pages.indexOf(current)
  if (index < 0 || work.pages.length <= 1) return
  willChange('删除页面')
  work.pages.splice(index, 1)
  // 删完回到前一页（删的是第一页时停在第一页）
  pageIndex.value = Math.max(0, index - 1)
  selectedKey.value = null
}

function copyPage() {
  const work = doc.value
  const current = page.value
  if (!work || !current) return
  if (work.pages.length >= MAX_PAGES) {
    ElMessage.warning(`一份报表最多 ${MAX_PAGES} 页`)
    return
  }
  const copy: DesignPage = {
    key: newKey('page'),
    title: `${current.title} 副本`,
    items: current.items.map(item => ({
      ...item,
      key: newKey('item'),
      id: undefined,
      config: JSON.parse(JSON.stringify(item.config || {})),
      style: { ...item.style },
      rect: { ...item.rect }
    }))
  }
  willChange('复制页面')
  work.pages.splice(pageIndex.value + 1, 0, copy)
  pageIndex.value += 1
}

function movePage(delta: -1 | 1) {
  const work = doc.value
  const target = pageIndex.value + delta
  if (!work || target < 0 || target >= work.pages.length) return
  willChange('调整页序')
  const [moved] = work.pages.splice(pageIndex.value, 1)
  work.pages.splice(target, 0, moved!)
  pageIndex.value = target
}

// ---------- 元素 ----------

const librariesLoading = ref(false)
const charts = ref<Chart[]>([])
const panels = ref<Panel[]>([])
const chartRows = computed<PickRow[]>(() => charts.value.map(c => ({ id: c.id, name: c.name, note: c.chartType })))
const panelRows = computed<PickRow[]>(() => panels.value.map(p => ({ id: p.id, name: p.name, note: p.panelType === 'big_screen' ? '大屏' : '面板' })))

async function loadLibraries() {
  librariesLoading.value = true
  try {
    const [chartRes, panelRes] = await Promise.all([getChartList(), getPanelList()])
    charts.value = chartRes.data || []
    panels.value = panelRes.data || []
  } catch (e) {
    console.warn('加载图表、面板列表失败', e)
  } finally {
    librariesLoading.value = false
  }
}

/** 图表和表格默认带一圈细边框和白底，跟纸面区分开 */
const FRAMED_STYLE: Partial<ReportItemStyle> = { borderWidth: 0.5, background: '#ffffff' }

/** 加一个元素；action 是这一步在撤销历史里的名字 */
function addElement(partial: Pick<DesignItem, 'itemType'> & Partial<DesignItem>, action = '添加元素') {
  const current = page.value
  if (!current) return
  if (current.items.length >= MAX_ITEMS_PER_PAGE) {
    ElMessage.warning(`一页最多放 ${MAX_ITEMS_PER_PAGE} 个元素`)
    return
  }
  const item: DesignItem = {
    key: newKey('item'),
    config: {},
    style: { ...DEFAULT_ITEM_STYLE, ...(partial.itemType === 'chart' ? FRAMED_STYLE : {}) },
    rect: defaultRect(partial.itemType, content.value, current.items.length),
    ...partial
  }
  willChange(action)
  current.items.push(item)
  selectedKey.value = item.key
}

function addText() {
  addElement({ itemType: 'text', textContent: '<p>请输入文字内容</p>' }, '添加文字')
}

function addImage() {
  addElement({ itemType: 'image', imageUrl: '' }, '添加图片')
}

/** 选择器有两种用途：从元素库新加一个，或者给选中的元素换一个 */
const pickerMode = ref<'add' | 'replace'>('add')

function openPicker(mode: 'add' | 'replace', kind: 'chart' | 'panel') {
  pickerMode.value = mode
  if (kind === 'chart') chartPicker.value = true
  else panelPicker.value = true
}

function onPickChart(row: PickRow) {
  chartPicker.value = false
  const chart = charts.value.find(c => c.id === row.id)
  if (!chart) return
  if (pickerMode.value === 'replace' && selected.value) {
    const target = selected.value
    const { bindings: _drop, ...rest } = target.config
    // 换了图表，原来绑定的字段不一定还在新数据集里：清掉，回到自动匹配
    willChange('更换图表')
    target.config = rest
    target.chartId = chart.id
    target.chartName = chart.name
    target.chartType = chart.chartType
  } else {
    addElement({ itemType: 'chart', chartId: chart.id, chartName: chart.name, chartType: chart.chartType }, '添加图表')
  }
}

function onPickPanel(row: PickRow) {
  panelPicker.value = false
  const panel = panels.value.find(p => p.id === row.id)
  if (!panel) return
  if (pickerMode.value === 'replace' && selected.value) {
    const target = selected.value
    const { bindings: _drop, ...rest } = target.config
    willChange('更换面板')
    target.config = rest
    target.panelId = panel.id
    target.panelName = panel.name
  } else {
    addElement({ itemType: 'panel', panelId: panel.id, panelName: panel.name }, '添加面板')
  }
}

function removeItem(item: DesignItem) {
  const current = page.value
  if (!current) return
  const index = current.items.indexOf(item)
  if (index < 0) return
  willChange('删除元素')
  current.items.splice(index, 1)
  if (selectedKey.value === item.key) selectedKey.value = null
}

function duplicateItem(item: DesignItem) {
  const current = page.value
  if (!current) return
  if (current.items.length >= MAX_ITEMS_PER_PAGE) {
    ElMessage.warning(`一页最多放 ${MAX_ITEMS_PER_PAGE} 个元素`)
    return
  }
  const index = current.items.indexOf(item)
  if (index < 0) return
  const copy: DesignItem = {
    ...item,
    key: newKey('item'),
    id: undefined,
    config: JSON.parse(JSON.stringify(item.config || {})),
    style: { ...item.style },
    rect: clampRect({ ...item.rect, x: item.rect.x + 5, y: item.rect.y + 5 }, content.value)
  }
  willChange('复制元素')
  current.items.splice(index + 1, 0, copy)
  selectedKey.value = copy.key
}

/** 层级 = 在数组里的顺序（后面的盖在前面）。上移一层 = 往后挪一位 */
function moveLayer(item: DesignItem, action: 'up' | 'down' | 'top' | 'bottom') {
  const items = page.value?.items
  if (!items) return
  const index = items.indexOf(item)
  if (index < 0) return
  // 已经在最上/最下、再挪也不变时，不留撤销记录
  if ((action === 'top' || action === 'up') && index === items.length - 1) return
  if ((action === 'bottom' || action === 'down') && index === 0) return
  willChange('调整层级')
  items.splice(index, 1)
  if (action === 'up') items.splice(Math.min(index + 1, items.length), 0, item)
  else if (action === 'down') items.splice(Math.max(index - 1, 0), 0, item)
  else if (action === 'top') items.push(item)
  else items.unshift(item)
}

/** 设计器的工作副本 → 元素内容组件要的字段 */
function bodyOf(item: DesignItem): ReportItemBodyItem {
  return {
    itemType: item.itemType,
    chartId: item.chartId,
    chartType: item.chartType,
    chartConfig: undefined,
    panelId: item.panelId,
    panel: null,
    textContent: item.textContent,
    imageUrl: item.imageUrl,
    configJson: Object.keys(item.config || {}).length ? JSON.stringify(item.config) : undefined,
    styleJson: JSON.stringify(item.style)
  }
}

function itemName(item: DesignItem): string {
  if (item.itemType === 'chart') return item.chartName || `图表 #${item.chartId ?? '?'}`
  if (item.itemType === 'panel') return item.panelName || `面板 #${item.panelId ?? '?'}`
  if (item.itemType === 'text') return (item.textContent || '').replace(/<[^>]+>/g, '').trim().slice(0, 24) || '（空文字）'
  return item.imageUrl || item.config?.src ? '图片' : '（未选图片）'
}

function rectText(r: RectMm): string {
  return `${Math.round(r.x)},${Math.round(r.y)} · ${Math.round(r.width)}×${Math.round(r.height)}`
}

// ---------- 缩放 ----------

const canvasAreaRef = ref<HTMLElement>()
const fitZoom = ref(1)

const scalerStyle = computed(() => {
  const size = pageSizeMm(layout.value)
  return {
    width: `${size.width * PX_PER_MM * zoom.value}px`,
    height: `${size.height * PX_PER_MM * zoom.value}px`
  }
})

function updateFit() {
  const width = canvasAreaRef.value?.clientWidth || 0
  const pagePx = pageSizeMm(layout.value).width * PX_PER_MM
  // 画布两侧各留 24 像素，再多留一点给取整误差：刚好卡满会冒出横向滚动条
  fitZoom.value = pagePx ? Math.min(1.25, Math.max(0.3, (width - 60) / pagePx)) : 1
  if (fitMode.value) zoom.value = fitZoom.value
}

function setZoom(value: number) {
  fitMode.value = false
  zoom.value = Math.min(2, Math.max(0.3, Math.round(value * 10) / 10))
}

function fitWidth() {
  fitMode.value = true
  updateFit()
}

let areaObserver: ResizeObserver | null = null

/**
 * 画布区域的引用回调：报表载入以后这块才挂上来，那时才能量宽度（早一步量到的是 0，
 * 缩放会停在下限）。元素换了才重新挂观察器：每次更新这个回调都会被调用
 */
function onCanvasArea(el: unknown) {
  const area = (el as HTMLElement | null) ?? undefined
  if (area === canvasAreaRef.value) return
  canvasAreaRef.value = area
  areaObserver?.disconnect()
  if (!area) return
  if (!areaObserver && typeof ResizeObserver !== 'undefined') areaObserver = new ResizeObserver(() => updateFit())
  areaObserver?.observe(area)
  // 等这一轮更新提交完再量
  nextTick(updateFit)
}

onMounted(() => {
  loadReport()
  loadLibraries()
})
onBeforeUnmount(() => areaObserver?.disconnect())
watch(() => layout.value.paper + layout.value.orientation, updateFit)

// ---------- 报表设置：应用后把越界的元素收进新的版心 ----------

function applyLayout(next: ReportLayout) {
  const work = doc.value
  if (!work) return
  // 设置没变就不动文档，也不留撤销记录（元素的位置尺寸本来就都在版心以内）
  if (JSON.stringify(next) === JSON.stringify(work.layout)) return
  willChange('报表设置')
  work.layout = next
  const box = contentSizeMm(next)
  for (const p of work.pages) for (const item of p.items) item.rect = clampRect(item.rect, box)
}

/** 位置尺寸是否没变（四舍五入到 0.1 毫米以后比较） */
function sameRect(a: RectMm, b: RectMm): boolean {
  return round1(a.x) === round1(b.x) && round1(a.y) === round1(b.y)
    && round1(a.width) === round1(b.width) && round1(a.height) === round1(b.height)
}

// ---------- 画布：拖动移动、拖手柄调大小、吸附与参考线 ----------

interface DragState {
  key: string
  handle: ResizeHandle | 'move'
  startRect: RectMm
  preview: RectMm
  startX: number
  startY: number
  /** 页面在屏幕上的实际比例（像素 / 毫米），已含缩放 */
  pxPerMm: number
}

const drag = ref<DragState | null>(null)
const guides = ref<Guide[]>([])

const round1 = (n: number) => Math.round(n * 10) / 10

function isResizing(item: DesignItem): boolean {
  return drag.value?.key === item.key && drag.value.handle !== 'move'
}

/** 正在拖动时显示目标位置，松手才落回工作副本 */
function rectOf(item: DesignItem): RectMm {
  return drag.value?.key === item.key ? drag.value.preview : item.rect
}

/** 只有位置和尺寸：给盖在元素上面的手柄层用（带上元素自己的背景色会把内容盖住，一选中元素就变空白） */
function rectStyle(r: RectMm): Record<string, string> {
  return { left: mm(r.x), top: mm(r.y), width: mm(r.width), height: mm(r.height) }
}

function elementStyle(item: DesignItem): Record<string, string> {
  return { ...rectStyle(rectOf(item)), ...itemFrameStyle(item.style) }
}

const sizeLabel = computed(() => {
  const r = drag.value?.preview
  return r ? `${round1(r.width)} × ${round1(r.height)} 毫米` : ''
})
/** 尺寸提示贴在元素下方；元素贴着版心底边时改到上方，免得被纸边裁掉 */
const sizeLabelStyle = computed(() => {
  const r = drag.value?.preview
  if (!r) return {}
  const below = r.y + r.height <= content.value.height - 8
  return below
    ? { left: mm(r.x), top: mm(r.y + r.height) }
    : { left: mm(r.x), top: mm(r.y), transform: 'translateY(-100%)', marginTop: '-1mm' }
})

function onPointerDown(e: PointerEvent, item: DesignItem, handle: ResizeHandle | 'move') {
  if (e.button !== 0) return
  e.preventDefault()
  e.stopPropagation()
  selectedKey.value = item.key
  drag.value = {
    key: item.key,
    handle,
    startRect: { ...item.rect },
    preview: { ...item.rect },
    startX: e.clientX,
    startY: e.clientY,
    // 页面按毫米排、整体缩放 zoom 倍：屏幕上每毫米就是这么多像素（不要去量外层占位块，它不随缩放变）
    pxPerMm: PX_PER_MM * zoom.value
  }
  // 监听挂在 window 上：指针移出元素、移出画布都不会丢
  window.addEventListener('pointermove', onPointerMove)
  window.addEventListener('pointerup', endDrag)
  window.addEventListener('pointercancel', endDrag)
}

function onPointerMove(e: PointerEvent) {
  const d = drag.value
  const box = content.value
  if (!d) return
  const dx = (e.clientX - d.startX) / d.pxPerMm
  const dy = (e.clientY - d.startY) / d.pxPerMm
  const others = (page.value?.items || []).filter(i => i.key !== d.key).map(i => i.rect)
  // 先收进版心再吸附：这样才能吸到版心右边界、下边界
  let next = clampRect(
    d.handle === 'move' ? { ...d.startRect, x: d.startRect.x + dx, y: d.startRect.y + dy } : applyResize(d.startRect, d.handle, dx, dy),
    box
  )
  let lines: Guide[] = []
  if (snapEnabled.value) {
    const snapped = d.handle === 'move'
      ? snapMove(next, box, others)
      : snapResize(next, d.startRect, d.handle, box, others)
    next = clampRect(snapped.rect, box)
    lines = snapped.guides
  }
  d.preview = next
  guides.value = lines
}

function endDrag() {
  window.removeEventListener('pointermove', onPointerMove)
  window.removeEventListener('pointerup', endDrag)
  window.removeEventListener('pointercancel', endDrag)
  const d = drag.value
  drag.value = null
  guides.value = []
  if (!d) return
  const item = page.value?.items.find(i => i.key === d.key)
  if (!item) return
  const next: RectMm = {
    x: round1(d.preview.x), y: round1(d.preview.y), width: round1(d.preview.width), height: round1(d.preview.height)
  }
  // 只是点了一下、没真挪：不算改动，不留撤销记录
  if (sameRect(next, item.rect)) return
  willChange(d.handle === 'move' ? '移动元素' : '调整大小')
  item.rect = next
}

// ---------- 键盘：方向键微调、Delete 删除、Ctrl+D 复制、Ctrl+Z 撤销、Ctrl+S 保存 ----------

function isTypingTarget(target: EventTarget | null): boolean {
  const el = target as HTMLElement | null
  if (!el || !el.tagName) return false
  const tag = el.tagName.toLowerCase()
  return tag === 'input' || tag === 'textarea' || tag === 'select' || el.isContentEditable
}

function anyDialogOpen(): boolean {
  return settingsDialog.value || filterDialog.value || chartPicker.value || panelPicker.value
}

function onKeydown(e: KeyboardEvent) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
    e.preventDefault()
    save()
    return
  }
  // 输入框里（报表名称、文字内容）和弹窗开着时，按键交给它们自己
  if (isTypingTarget(e.target) || anyDialogOpen()) return
  const mod = e.ctrlKey || e.metaKey
  const key = e.key.toLowerCase()
  if (mod && key === 'z' && !e.shiftKey) {
    e.preventDefault()
    if (!drag.value) undo()
    return
  }
  if (mod && (key === 'y' || (key === 'z' && e.shiftKey))) {
    e.preventDefault()
    if (!drag.value) redo()
    return
  }
  const item = selected.value
  if (!item) return
  const step = e.shiftKey ? 5 : 1
  const moves: Record<string, [number, number]> = {
    ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step]
  }
  if (moves[e.key]) {
    e.preventDefault()
    const [mx, my] = moves[e.key]!
    const next = clampRect({ ...item.rect, x: item.rect.x + mx, y: item.rect.y + my }, content.value)
    // 已经顶到版心边、挪不动了：不算改动
    if (sameRect(next, item.rect)) return
    willChange('微调位置', true)
    item.rect = next
  } else if (e.key === 'Delete' || e.key === 'Backspace') {
    e.preventDefault()
    removeItem(item)
  } else if (e.key === 'Escape') {
    selectedKey.value = null
  } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'd') {
    e.preventDefault()
    duplicateItem(item)
  }
}
onMounted(() => window.addEventListener('keydown', onKeydown))
onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown))
</script>

<style scoped>
.report-design {
  height: 100%;
  min-height: 560px;
  display: flex;
  flex-direction: column;
  background: #f0f2f5;
  margin: -20px;
  overflow: hidden;
}

.rd-toolbar { background: #fff; border-bottom: 1px solid #e4e7ed; padding: 8px 12px; flex-shrink: 0; }
.rd-bar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.rd-sub { margin-top: 6px; padding-top: 6px; border-top: 1px dashed #ebeef5; }
.rd-sub-label { font-size: 13px; color: #606266; flex-shrink: 0; }
.rd-name { width: 220px; }
.rd-name :deep(.el-input__inner) { font-weight: 600; }
.rd-spacer { flex: 1; }
.rd-dirty { font-size: 12px; color: #e6a23c; }
.rd-page-pos { font-size: 13px; color: #606266; }
.rd-zoom .el-button + .el-button, .rd-history .el-button + .el-button { margin-left: 0; }

.rd-body { flex: 1; min-height: 0; display: flex; }

.rd-left {
  width: 220px; flex-shrink: 0; background: #fff; border-right: 1px solid #e4e7ed;
  padding: 12px; overflow-y: auto;
}
.rd-section h4 { margin: 0 0 8px; font-size: 14px; color: #303133; }
.rd-section + .rd-section { margin-top: 20px; padding-top: 16px; border-top: 1px solid #ebeef5; }
.rd-hint { margin: 0 0 8px; font-size: 12px; color: #909399; line-height: 1.6; }
.rd-page-list { display: flex; flex-direction: column; gap: 2px; margin-bottom: 8px; }
.rd-page-row {
  display: flex; align-items: center; gap: 6px; padding: 5px 8px; border-radius: 4px;
  font-size: 13px; cursor: pointer; color: #606266;
}
.rd-page-row:hover { background: #f5f7fa; }
.rd-page-row.is-active { background: #ecf5ff; color: #409eff; }
.rd-page-no { width: 18px; text-align: center; font-weight: 600; flex-shrink: 0; }
.rd-page-title { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.rd-page-count { font-size: 12px; color: #c0c4cc; }
.rd-page-extra { margin-left: auto; padding: 0 5px; border-radius: 3px; background: #fdf6ec; color: #e6a23c; font-size: 11px; line-height: 17px; }
.rd-add-page { width: 100%; }
.rd-page-tools { display: flex; flex-direction: column; gap: 6px; margin-top: 8px; }
.rd-library { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.rd-tile {
  display: flex; flex-direction: column; align-items: center; gap: 4px; padding: 10px 4px;
  border: 1px solid #dcdfe6; border-radius: 6px; font-size: 12px; color: #606266; cursor: pointer;
  transition: border-color 0.15s, color 0.15s, background 0.15s;
}
.rd-tile .el-icon { font-size: 20px; }
.rd-tile:hover { border-color: #409eff; color: #409eff; background: #ecf5ff; }

.rd-canvas {
  flex: 1; min-width: 0; overflow: auto; padding: 24px;
  background: #e9ebf0;
  background-image: linear-gradient(45deg, #f3f4f6 25%, transparent 25%, transparent 75%, #f3f4f6 75%),
    linear-gradient(45deg, #f3f4f6 25%, transparent 25%, transparent 75%, #f3f4f6 75%);
  background-size: 20px 20px;
  background-position: 0 0, 10px 10px;
}
.rd-canvas.is-dragging { cursor: grabbing; user-select: none; }
.rd-canvas.is-dragging * { cursor: grabbing !important; }
.rd-scaler { margin: 0 auto; position: relative; }
.rd-canvas-zoom { transform-origin: top left; }
.rd-page { box-shadow: 0 4px 16px rgba(0, 0, 0, 0.18); }

.design-element {
  position: absolute;
  box-sizing: border-box;
  overflow: hidden;
  cursor: move;
}
.design-element:hover { outline: 1px dashed #409eff; }
.design-element.is-selected { outline: 1.5px solid #409eff; }
.design-element.is-resizing .design-element-body { visibility: hidden; }
.design-element.is-resizing { outline: 1.5px dashed #409eff; }
.design-element-body { width: 100%; height: 100%; }

.design-handles {
  position: absolute;
  box-sizing: border-box;
  pointer-events: none;
}
.design-handles .handle {
  position: absolute;
  width: 8px; height: 8px;
  box-sizing: border-box;
  background: #fff;
  border: 1px solid #409eff;
  border-radius: 1px;
  pointer-events: auto;
}
.handle-nw { left: -5px; top: -5px; cursor: nwse-resize; }
.handle-n { left: 50%; top: -5px; margin-left: -4px; cursor: ns-resize; }
.handle-ne { right: -5px; top: -5px; cursor: nesw-resize; }
.handle-e { right: -5px; top: 50%; margin-top: -4px; cursor: ew-resize; }
.handle-se { right: -5px; bottom: -5px; cursor: nwse-resize; }
.handle-s { left: 50%; bottom: -5px; margin-left: -4px; cursor: ns-resize; }
.handle-sw { left: -5px; bottom: -5px; cursor: nesw-resize; }
.handle-w { left: -5px; top: 50%; margin-top: -4px; cursor: ew-resize; }

.design-guide { position: absolute; background: #f56c6c; pointer-events: none; }
.design-guide.is-v { top: 0; width: 0.4mm; height: 100%; }
.design-guide.is-h { left: 0; height: 0.4mm; width: 100%; }
.design-size {
  position: absolute;
  margin-top: 1mm;
  padding: 0 1.2mm;
  background: #409eff;
  color: #fff;
  font-size: 8pt;
  line-height: 4.4mm;
  white-space: nowrap;
  pointer-events: none;
}
/* 长表格自动跨页的标注：贴在表格上方，不挡拖动 */
.design-continuation {
  position: absolute;
  z-index: 3;
  padding: 0 1.2mm;
  background: #e6a23c;
  color: #fff;
  font-size: 8pt;
  line-height: 4.4mm;
  white-space: nowrap;
  pointer-events: none;
}
.design-continuation.is-warning { background: #f56c6c; }
.design-empty {
  position: absolute;
  left: 50%; top: 50%;
  transform: translate(-50%, -50%);
  color: #c0c4cc;
  font-size: 10pt;
  pointer-events: none;
}

.rd-right {
  width: 300px; flex-shrink: 0; background: #fff; border-left: 1px solid #e4e7ed;
  overflow-y: auto;
}
.rd-page-info { padding: 12px; }
.rd-page-info h4 { margin: 0 0 8px; font-size: 14px; color: #303133; }
.rd-page-info h4.rd-gap { margin-top: 20px; padding-top: 14px; border-top: 1px solid #ebeef5; }
.rd-item-row {
  display: flex; align-items: center; gap: 6px; padding: 6px 8px; border-radius: 4px;
  font-size: 13px; cursor: pointer; color: #606266;
}
.rd-item-row:hover { background: #f5f7fa; }
.rd-item-row.is-selected { background: #ecf5ff; color: #409eff; }
.rd-item-type { flex-shrink: 0; font-size: 12px; color: #909399; }
.rd-item-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.rd-item-pos { flex-shrink: 0; font-size: 12px; color: #c0c4cc; }
</style>
