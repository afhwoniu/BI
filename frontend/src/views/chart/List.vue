<script setup lang="ts">
import { ref, computed, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Search, Edit, Delete, Plus, List, Grid, Folder, FolderAdd, FolderOpened, EditPen, Close, Tickets } from '@element-plus/icons-vue'
import {
  getChartList, deleteChart, getChartUsages, queryChart, assignChartCategory, renameChartCategory,
  type Chart, type ChartQueryResult, type ChartUsage
} from '@/api/chart'
import { formatDateTime } from '@/utils/format'
import { chartTypeLabel, CHART_TYPES } from '@/utils/chartTypes'
import { useUserStore } from '@/stores/user'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const router = useRouter()
// 新建/设计/归类/删除是设计动作，没有图表设计权限的账号（查看者）不显示入口
const userStore = useUserStore()
const canDesign = computed(() => userStore.can('chart.design'))
const loading = ref(false)
const list = ref<Chart[]>([])

// ---------- 筛选 ----------
const keyword = ref('')
const typeFilter = ref('')
const datasetFilter = ref<number | ''>('')
/** '' = 全部；UNCATEGORIZED = 未分类；其余 = 分类名 */
const categoryFilter = ref('')
const UNCATEGORIZED = '__none__'

const categoryOf = (c: Chart) => (c.category || '').trim()

/** 分类清单：分类就是图表上填过的名称（没有单独的分类表），按名称排序并带数量 */
const categories = computed(() => {
  const counts = new Map<string, number>()
  for (const c of list.value) {
    const name = categoryOf(c)
    if (name) counts.set(name, (counts.get(name) || 0) + 1)
  }
  return [...counts.entries()]
    .map(([name, count]) => ({ name, count }))
    .sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'))
})
const uncategorizedCount = computed(() => list.value.filter(c => !categoryOf(c)).length)

const datasetOptions = computed(() => {
  const seen = new Map<number, string>()
  for (const c of list.value) if (c.datasetId && c.datasetName && !seen.has(c.datasetId)) seen.set(c.datasetId, c.datasetName)
  return [...seen.entries()].map(([id, name]) => ({ id, name }))
})

const filteredList = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  return list.value.filter(c => {
    if (categoryFilter.value === UNCATEGORIZED && categoryOf(c)) return false
    if (categoryFilter.value && categoryFilter.value !== UNCATEGORIZED && categoryOf(c) !== categoryFilter.value) return false
    if (typeFilter.value && c.chartType !== typeFilter.value) return false
    if (datasetFilter.value !== '' && c.datasetId !== datasetFilter.value) return false
    if (kw && !`${c.name} ${c.datasetName || ''} ${c.remark || ''} ${categoryOf(c)}`.toLowerCase().includes(kw)) return false
    return true
  })
})

// ---------- 视图：列表 / 卡片（记住上次的选择） ----------
const VIEW_KEY = 'bi.chart.list.view'
const view = ref<'list' | 'cards'>(localStorage.getItem(VIEW_KEY) === 'cards' ? 'cards' : 'list')
watch(view, (v) => localStorage.setItem(VIEW_KEY, v))

onMounted(() => {
  loadList()
})

async function loadList() {
  loading.value = true
  try {
    const res = await getChartList()
    if (res.code === 0) list.value = res.data || []
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

function goDesign(id?: number) {
  router.push({ name: 'ChartDesign', params: id ? { id } : {} })
}

// ---------- 勾选与批量操作 ----------
const tableRef = ref()
const selected = ref<Chart[]>([])

function onSelectionChange(rows: Chart[]) {
  selected.value = rows
}

function clearSelection() {
  tableRef.value?.clearSelection()
  selected.value = []
}

// 换筛选条件后表格里的行变了，勾选状态一并清掉
watch([keyword, typeFilter, datasetFilter, categoryFilter, view], clearSelection)

// ---------- 归类 ----------
const moveVisible = ref(false)
/** 从"移动到分类"进来时事先选中的图表 */
const movePreset = ref<number[]>([])
const moveCategory = ref('')
const moveChartIds = ref<number[]>([])

function openMove(ids: number[]) {
  movePreset.value = ids
  moveChartIds.value = [...ids]
  moveCategory.value = ''
  moveVisible.value = true
}

/** 归类/改名接口在旧后端上不存在（404）：提示重启后端，而不是只弹"请求失败" */
async function callCategoryApi(fn: () => Promise<{ code: number; message?: string }>, okMessage?: string): Promise<boolean> {
  try {
    const res = await fn()
    if (res.code !== 0) {
      ElMessage.error(res.message || '操作失败')
      return false
    }
    if (okMessage) ElMessage.success(okMessage)
    return true
  } catch (e: any) {
    ElMessage.info(e?.response?.status === 404
      ? '后端还是旧版本，重启后端后才能使用分类'
      : (e?.response?.data?.message || '操作失败'))
    return false
  }
}

async function doAssign(ids: number[], category: string | null): Promise<boolean> {
  const ok = await callCategoryApi(() => assignChartCategory(ids, category), category ? '已归类' : '已移出分类')
  if (ok) await loadList()
  return ok
}

async function confirmMove() {
  if (moveChartIds.value.length === 0) {
    ElMessage.warning('请选择要归入的图表')
    return
  }
  const name = moveCategory.value.trim()
  if (!name) {
    ElMessage.warning('请选择或输入分类名称')
    return
  }
  if (await doAssign(moveChartIds.value, name)) moveVisible.value = false
}

async function moveOut() {
  if (moveChartIds.value.length === 0) {
    ElMessage.warning('请先选择图表')
    return
  }
  if (await doAssign(moveChartIds.value, null)) moveVisible.value = false
}

async function renameCategory(cat: { name: string; count: number }) {
  try {
    const { value } = await ElMessageBox.prompt(
      `把分类「${cat.name}」改名为（该分类下的 ${cat.count} 个图表会一起改过去）`,
      '分类改名',
      {
        inputValue: cat.name,
        inputValidator: (v: string) => (!v || !v.trim() ? '请输入新名称' : (v.trim().length > 50 ? '分类名称最多 50 个字' : true))
      }
    )
    const to = value.trim()
    if (to === cat.name) return
    if (await callCategoryApi(() => renameChartCategory(cat.name, to), '已改名')) {
      if (categoryFilter.value === cat.name) categoryFilter.value = to
      await loadList()
    }
  } catch (e: any) {
    if (e !== 'cancel' && e !== 'close') console.error(e)
  }
}

async function removeCategory(cat: { name: string; count: number }) {
  try {
    await ElMessageBox.confirm(
      `移除分类「${cat.name}」？该分类下的 ${cat.count} 个图表会变为"未分类"，图表本身不受影响。`,
      '移除分类',
      { type: 'warning' }
    )
  } catch {
    return
  }
  const ids = list.value.filter(c => categoryOf(c) === cat.name).map(c => c.id)
  if (await doAssign(ids, null) && categoryFilter.value === cat.name) categoryFilter.value = ''
}

// ---------- 预览 / 引用 ----------
const previewVisible = ref(false)
const previewChart = ref<Chart | null>(null)
const previewResult = ref<ChartQueryResult | null>(null)
const previewLoading = ref(false)

async function openPreview(row: Chart) {
  previewChart.value = row
  previewResult.value = null
  previewVisible.value = true
  previewLoading.value = true
  try {
    const res = await queryChart(row.id)
    if (res.code === 0) previewResult.value = res.data
    else ElMessage.error(res.message || '预览失败')
  } finally {
    previewLoading.value = false
  }
}

const usagesVisible = ref(false)
const usagesChart = ref<Chart | null>(null)
const usages = ref<ChartUsage[]>([])
const usagesLoading = ref(false)
const usageTypeLabel: Record<string, string> = { panel: '分析面板', report: '报表', alert: '预警规则' }

async function openUsages(row: Chart) {
  usagesChart.value = row
  usages.value = []
  usagesLoading.value = true
  usagesVisible.value = true
  try {
    const res = await getChartUsages(row.id)
    if (res.code === 0) usages.value = res.data || []
  } finally {
    usagesLoading.value = false
  }
}

/** 图表是否被面板/报表/预警引用 */
async function usedBy(row: Chart): Promise<ChartUsage[]> {
  const res = await getChartUsages(row.id)
  return res.code === 0 ? (res.data || []) : []
}

async function handleDelete(row: Chart) {
  try {
    const usagesList = await usedBy(row)
    if (usagesList.length > 0) {
      await ElMessageBox.confirm(
        `该图表被 ${usagesList.length} 处引用（${usagesList.map(u => `${usageTypeLabel[u.type] || u.type}「${u.name}」`).join('、')}），删除会失败。仍要尝试删除吗？`,
        '无法删除', { type: 'warning', confirmButtonText: '知道了', showCancelButton: false }
      )
      return
    }
    await ElMessageBox.confirm(`确定删除图表「${row.name}」吗？`, '提示', { type: 'warning' })
  } catch {
    return
  }
  const res = await deleteChart(row.id)
  if (res.code === 0) {
    ElMessage.success('删除成功')
    loadList()
  } else {
    ElMessage.error(res.message || '删除失败')
  }
}

async function batchDelete() {
  const rows = selected.value
  try {
    await ElMessageBox.confirm(`确定删除选中的 ${rows.length} 个图表吗？被面板/报表/预警规则引用的会自动跳过。`, '批量删除', { type: 'warning' })
  } catch {
    return
  }
  let deleted = 0
  const skipped: string[] = []
  for (const row of rows) {
    if ((await usedBy(row)).length > 0) {
      skipped.push(row.name)
      continue
    }
    const res = await deleteChart(row.id)
    if (res.code === 0) deleted++
  }
  ElMessage({
    type: skipped.length ? 'warning' : 'success',
    message: `已删除 ${deleted} 个${skipped.length ? `；${skipped.length} 个因被引用未删除：${skipped.slice(0, 3).join('、')}${skipped.length > 3 ? '…' : ''}` : ''}`
  })
  clearSelection()
  loadList()
}
</script>

<template>
  <div class="page-container chart-list">
    <el-card>
      <template #header>
        <div class="card-header">
          <span class="page-title">图表管理<span class="total">{{ list.length }} 个</span></span>
          <div class="header-actions">
            <el-input v-model="keyword" placeholder="搜索名称/数据集/分类/备注" clearable style="width: 230px" :prefix-icon="Search" />
            <el-select v-model="typeFilter" placeholder="全部类型" clearable style="width: 124px">
              <el-option v-for="t in CHART_TYPES" :key="t.value" :label="t.label" :value="t.value" />
            </el-select>
            <el-select v-model="datasetFilter" placeholder="全部数据集" clearable filterable style="width: 180px">
              <el-option v-for="d in datasetOptions" :key="d.id" :label="d.name" :value="d.id" />
            </el-select>
            <el-radio-group v-model="view" class="view-toggle">
              <el-radio-button value="list" title="列表视图"><el-icon><List /></el-icon></el-radio-button>
              <el-radio-button value="cards" title="卡片视图"><el-icon><Grid /></el-icon></el-radio-button>
            </el-radio-group>
            <el-button v-if="canDesign" type="primary" :icon="Plus" @click="goDesign()">新建图表</el-button>
          </div>
        </div>
      </template>

      <div v-loading="loading" class="list-body">
        <!-- 左：分类导航 -->
        <aside class="cat-side">
          <div class="cat-item" :class="{ active: categoryFilter === '' }" @click="categoryFilter = ''">
            <el-icon><Tickets /></el-icon>
            <span class="cat-name">全部图表</span>
            <span class="cnt">{{ list.length }}</span>
          </div>
          <div class="cat-item" :class="{ active: categoryFilter === UNCATEGORIZED }" @click="categoryFilter = UNCATEGORIZED">
            <el-icon><Folder /></el-icon>
            <span class="cat-name">未分类</span>
            <span class="cnt">{{ uncategorizedCount }}</span>
          </div>

          <template v-if="categories.length > 0">
            <div class="cat-group-title">分类</div>
            <div
              v-for="cat in categories"
              :key="cat.name"
              class="cat-item"
              :class="{ active: categoryFilter === cat.name }"
              @click="categoryFilter = cat.name"
            >
              <el-icon><FolderOpened v-if="categoryFilter === cat.name" /><Folder v-else /></el-icon>
              <span class="cat-name" :title="cat.name">{{ cat.name }}</span>
              <span class="cnt">{{ cat.count }}</span>
              <span v-if="canDesign" class="cat-ops" @click.stop>
                <el-icon title="改名" @click="renameCategory(cat)"><EditPen /></el-icon>
                <el-icon title="移除分类（图表变为未分类）" @click="removeCategory(cat)"><Close /></el-icon>
              </span>
            </div>
          </template>

          <el-button v-if="canDesign" link type="primary" size="small" :icon="FolderAdd" class="new-cat" @click="openMove([])">新建分类</el-button>
          <div class="cat-tip">在设计器里填"分类"，或在这里勾选图表后"移动到分类"。</div>
        </aside>

        <!-- 右：列表 / 卡片 -->
        <div class="list-main">
          <div v-if="canDesign && selected.length > 0" class="batch-bar">
            <span>已选 <b>{{ selected.length }}</b> 项</span>
            <el-button size="small" type="primary" plain :icon="FolderAdd" @click="openMove(selected.map(c => c.id))">移动到分类</el-button>
            <el-button size="small" type="danger" plain :icon="Delete" @click="batchDelete">删除</el-button>
            <el-button size="small" link @click="clearSelection">取消选择</el-button>
          </div>

          <el-empty v-if="filteredList.length === 0" :description="list.length === 0 ? '暂无图表' : '没有符合条件的图表'" />

          <el-table
            v-else-if="view === 'list'"
            ref="tableRef"
            :data="filteredList"
            row-key="id"
            @selection-change="onSelectionChange"
          >
            <el-table-column v-if="canDesign" type="selection" width="44" />
            <el-table-column label="名称" min-width="260">
              <template #default="{ row }">
                <a class="name-link" :title="`${row.name}（点击预览）`" @click="openPreview(row)">{{ row.name }}</a>
                <div v-if="row.remark" class="remark" :title="row.remark">{{ row.remark }}</div>
              </template>
            </el-table-column>
            <el-table-column label="类型" width="96">
              <template #default="{ row }">
                <el-tag size="small" effect="plain">{{ chartTypeLabel(row.chartType) }}</el-tag>
              </template>
            </el-table-column>
            <el-table-column label="分类" min-width="130">
              <template #default="{ row }">
                <span
                  v-if="canDesign"
                  class="cat-cell"
                  :class="{ empty: !categoryOf(row) }"
                  title="点击归类"
                  @click="openMove([row.id])"
                >
                  <el-icon><Folder v-if="categoryOf(row)" /><FolderAdd v-else /></el-icon>{{ categoryOf(row) || '未分类' }}
                </span>
                <span v-else>{{ categoryOf(row) || '未分类' }}</span>
              </template>
            </el-table-column>
            <el-table-column label="数据集" min-width="170" show-overflow-tooltip>
              <template #default="{ row }">{{ row.datasetName || '-' }}</template>
            </el-table-column>
            <el-table-column label="更新时间" width="158">
              <template #default="{ row }">{{ formatDateTime(row.updatedAt) }}</template>
            </el-table-column>
            <el-table-column label="操作" width="180" fixed="right">
              <template #default="{ row }">
                <el-button v-if="canDesign" link type="primary" :icon="Edit" @click="goDesign(row.id)">设计</el-button>
                <el-button link type="primary" @click="openPreview(row)">预览</el-button>
                <el-button link type="primary" @click="openUsages(row)">引用</el-button>
                <el-button v-if="canDesign" link type="danger" :icon="Delete" @click="handleDelete(row)">删除</el-button>
              </template>
            </el-table-column>
          </el-table>

          <div v-else class="cards">
            <el-card v-for="row in filteredList" :key="row.id" shadow="hover" class="chart-card">
              <div class="chart-name" :title="row.name">{{ row.name }}</div>
              <div class="chart-meta">
                <el-tag size="small" effect="plain">{{ chartTypeLabel(row.chartType) }}</el-tag>
                <span
                  class="cat-tag"
                  :class="{ empty: !categoryOf(row), clickable: canDesign }"
                  :title="canDesign ? '点击归类' : ''"
                  @click="canDesign && openMove([row.id])"
                >
                  <el-icon><Folder v-if="categoryOf(row)" /><FolderAdd v-else /></el-icon>{{ categoryOf(row) || '未分类' }}
                </span>
              </div>
              <div class="chart-meta">
                <span class="meta-item" :title="row.datasetName">{{ row.datasetName || '-' }}</span>
              </div>
              <div class="chart-time">更新于 {{ formatDateTime(row.updatedAt) }}</div>
              <div class="chart-actions">
                <el-button v-if="canDesign" size="small" type="primary" plain :icon="Edit" @click="goDesign(row.id)">设计</el-button>
                <el-button size="small" @click="openPreview(row)">预览</el-button>
                <el-button size="small" @click="openUsages(row)">引用</el-button>
                <el-button v-if="canDesign" size="small" type="danger" plain :icon="Delete" @click="handleDelete(row)">删除</el-button>
              </div>
            </el-card>
          </div>
        </div>
      </div>
    </el-card>

    <!-- 归类 / 新建分类 -->
    <el-dialog v-model="moveVisible" :title="movePreset.length > 0 ? '移动到分类' : '新建分类'" width="540px">
      <el-form label-position="top" @submit.prevent>
        <el-form-item label="分类名称（可以直接输入新名称）">
          <el-select v-model="moveCategory" filterable allow-create default-first-option clearable placeholder="选择已有分类，或输入新分类名" style="width: 100%">
            <el-option v-for="cat in categories" :key="cat.name" :label="cat.name" :value="cat.name" />
          </el-select>
        </el-form-item>
        <el-form-item label="归入这个分类的图表">
          <el-select v-model="moveChartIds" multiple filterable collapse-tags collapse-tags-tooltip placeholder="选择图表" style="width: 100%">
            <el-option v-for="c in list" :key="c.id" :label="c.name" :value="c.id" />
          </el-select>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="moveVisible = false">取消</el-button>
        <el-button v-if="canDesign && moveChartIds.some(id => list.find(c => c.id === id && categoryOf(c)))" link type="info" @click="moveOut">移出分类</el-button>
        <el-button type="primary" @click="confirmMove">确定</el-button>
      </template>
    </el-dialog>

    <!-- 预览弹窗 -->
    <el-dialog v-model="previewVisible" :title="`预览：${previewChart?.name || ''}`" width="760px" destroy-on-close>
      <div v-loading="previewLoading" style="min-height: 300px">
        <ChartRenderer v-if="previewResult" :type="previewChart?.chartType || 'bar'" :result="previewResult" :height="380" />
      </div>
    </el-dialog>

    <!-- 引用弹窗 -->
    <el-dialog v-model="usagesVisible" :title="`引用位置：${usagesChart?.name || ''}`" width="520px">
      <div v-loading="usagesLoading" style="min-height: 80px">
        <el-empty v-if="usages.length === 0" description="未被引用，可以安全删除" :image-size="60" />
        <ul v-else class="usage-list">
          <li v-for="u in usages" :key="u.type + u.id">
            <el-tag size="small" effect="plain">{{ usageTypeLabel[u.type] || u.type }}</el-tag>
            <span style="margin-left: 8px">{{ u.name }}</span>
          </li>
        </ul>
      </div>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; }
.page-title { font-size: 16px; font-weight: 600; }
.page-title .total { margin-left: 8px; font-size: 12px; font-weight: 400; color: #909399; }
.header-actions { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
.view-toggle :deep(.el-radio-button__inner) { padding: 7px 11px; }

.list-body { display: flex; gap: 18px; align-items: flex-start; min-height: 360px; }

/* 左侧分类导航 */
.cat-side {
  flex: 0 0 208px;
  display: flex;
  flex-direction: column;
  padding-right: 14px;
  border-right: 1px solid #ebeef5;
  min-height: 420px;
}
.cat-item {
  display: flex; align-items: center; gap: 8px;
  padding: 8px 8px; margin-bottom: 2px; border-radius: 6px;
  font-size: 13px; color: #303133; cursor: pointer; user-select: none;
}
.cat-item .el-icon { color: #909399; flex-shrink: 0; }
.cat-item:hover { background: #f5f7fa; }
.cat-item.active { background: #ecf5ff; color: #409eff; font-weight: 600; }
.cat-item.active .el-icon { color: #409eff; }
.cat-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.cnt { font-size: 12px; color: #a8abb2; }
.cat-item.active .cnt { color: #409eff; }
.cat-ops { display: none; align-items: center; gap: 2px; }
.cat-item:hover .cat-ops { display: inline-flex; }
.cat-item:hover .cnt { display: none; }
.cat-ops .el-icon { padding: 2px; color: #909399; }
.cat-ops .el-icon:hover { color: #409eff; }
.cat-group-title { margin: 12px 0 4px; padding: 0 8px; font-size: 12px; color: #909399; }
.new-cat { align-self: flex-start; margin: 10px 0 0 4px; }
.cat-tip { margin-top: 10px; padding: 0 4px; font-size: 12px; line-height: 1.6; color: #a8abb2; }

/* 右侧列表 */
.list-main { flex: 1; min-width: 0; }
.batch-bar {
  display: flex; align-items: center; gap: 10px;
  margin-bottom: 10px; padding: 8px 12px;
  background: #ecf5ff; border: 1px solid #d9ecff; border-radius: 6px; font-size: 13px; color: #606266;
}
.batch-bar b { color: #409eff; }
.name-link { color: #303133; font-weight: 500; cursor: pointer; }
.name-link:hover { color: #409eff; }
.remark { font-size: 12px; color: #a8abb2; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.cat-cell {
  display: inline-flex; align-items: center; gap: 4px; cursor: pointer; color: #606266;
}
.cat-cell:hover { color: #409eff; }
.cat-cell.empty { color: #a8abb2; }

.cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); gap: 16px; }
.chart-card :deep(.el-card__body) { padding: 16px; }
.chart-name { font-size: 15px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; margin-bottom: 8px; }
.chart-meta { display: flex; align-items: center; gap: 8px; margin-bottom: 6px; }
.meta-item { font-size: 12px; color: #909399; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.cat-tag { display: inline-flex; align-items: center; gap: 3px; font-size: 12px; color: #606266; }
.cat-tag.empty { color: #a8abb2; }
.cat-tag.clickable { cursor: pointer; }
.cat-tag.clickable:hover { color: #409eff; }
.chart-time { font-size: 12px; color: #c0c4cc; margin-bottom: 12px; }
.chart-actions { display: flex; gap: 4px; flex-wrap: wrap; }
.usage-list { list-style: none; margin: 0; padding: 0; }
.usage-list li { padding: 6px 0; }
</style>
