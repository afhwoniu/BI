<script setup lang="ts">
import { ref, computed, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { getPanelList, deletePanel, copyPanel, parsePanelConfig, type Panel } from '@/api/panel'
import { getDatasetList } from '@/api/dataset'
import { getPublishList, type PublishItem } from '@/api/menu'
import { aiDatasetPanel } from '@/api/ai'
import { formatDateTime } from '@/utils/format'
import { useUserStore } from '@/stores/user'
import MobileLinkDialog from '@/components/panel/MobileLinkDialog.vue'

const router = useRouter()
// ---------- AI 生成面板（阶段9） ----------
const aiPanelVisible = ref(false)
const aiPanelLoading = ref(false)
const aiPanelDatasetId = ref<number | null>(null)
const aiPanelQuestion = ref('')
const aiPanelTitle = ref('')
const aiPanelDatasets = ref<Array<{ id: number; name: string }>>([])

watch(aiPanelVisible, async v => {
  if (v && aiPanelDatasets.value.length === 0) {
    try {
      const res = await getDatasetList()
      if (res.code === 0) aiPanelDatasets.value = (res.data || []).map(d => ({ id: d.id, name: d.name }))
    } catch (e) { console.error(e) }
  }
})

async function handleAiPanel() {
  if (!aiPanelDatasetId.value || !aiPanelQuestion.value.trim()) return
  aiPanelLoading.value = true
  try {
    const res = await aiDatasetPanel(aiPanelDatasetId.value, aiPanelQuestion.value.trim(), aiPanelTitle.value.trim() || undefined)
    if (res.code === 0 && res.data) {
      ElMessage.success(`已生成面板「${res.data.panelName}」（${res.data.chartIds.length} 个图表）`)
      aiPanelVisible.value = false
      loadList()
    } else {
      ElMessage.error(res.message || 'AI 生成面板失败')
    }
  } catch (e) {
    console.error(e)
    ElMessage.error('AI 生成面板失败')
  } finally {
    aiPanelLoading.value = false
  }
}

// 新建/设计/删除是设计动作，没有面板设计权限的账号（查看者）不显示入口
const userStore = useUserStore()
const canDesign = computed(() => userStore.can('panel.design'))
const loading = ref(false)
const list = ref<Panel[]>([])

function enabledDevicesOf(row: Panel) {
  return parsePanelConfig(row.configJson).devices
}

function goScreen(id: number) {
  window.open(router.resolve({ name: 'Screen', params: { id } }).href, '_blank')
}

onMounted(() => {
  loadList()
})

async function loadList() {
  loading.value = true
  try {
    const res = await getPanelList()
    if (res.code === 0) {
      list.value = res.data || []
    }
  } catch (e) {
    console.error(e)
  } finally {
    loading.value = false
  }
}

function goDesign(id?: number) {
  router.push({ name: 'PanelDesign', params: id ? { id } : {} })
}

function goPreview(id: number) {
  router.push({ name: 'PanelPreview', params: { id } })
}

// 手机端访问二维码：链接指向 /m/panel/:id，扫码后在手机浏览器里登录查看
const mobileQr = ref<{ visible: boolean; panel: Panel | null }>({ visible: false, panel: null })

function openMobileQr(row: Panel) {
  mobileQr.value = { visible: true, panel: row }
}

// 大屏轮播链接生成（支持登录态按面板 ID，或免登录按已发布面板令牌）
const carouselVisible = ref(false)
const carouselMode = ref<'id' | 'token'>('id')
const carouselPanelIds = ref<number[]>([])
const carouselTokens = ref<string[]>([])
const carouselInterval = ref(30)
const panelPublishes = ref<PublishItem[]>([])

async function openCarouselDialog() {
  carouselVisible.value = true
  carouselMode.value = 'id'
  carouselPanelIds.value = list.value.filter(p => enabledDevicesOf(p).screen.enabled).slice(0, 3).map(p => p.id)
  carouselTokens.value = []
  try {
    const res = await getPublishList('panel')
    if (res.code === 0) panelPublishes.value = (res.data || []).filter(p => p.isEnabled && p.accessToken)
  } catch { /* 无发布查看权限时仅用面板 ID 轮播 */ }
}

const carouselUrl = computed(() => {
  const sec = Math.max(5, Number(carouselInterval.value) || 30)
  if (carouselMode.value === 'token') {
    if (carouselTokens.value.length === 0) return ''
    return `${window.location.origin}/screen/carousel?tokens=${carouselTokens.value.join(',')}&interval=${sec}`
  }
  if (carouselPanelIds.value.length === 0) return ''
  return `${window.location.origin}/screen/carousel?ids=${carouselPanelIds.value.join(',')}&interval=${sec}`
})

async function copyCarouselUrl() {
  if (!carouselUrl.value) return
  try {
    await navigator.clipboard.writeText(carouselUrl.value)
    ElMessage.success('轮播链接已复制')
  } catch {
    ElMessage.info('请手动复制输入框里的链接')
  }
}

function openCarouselUrl() {
  if (carouselUrl.value) window.open(carouselUrl.value, '_blank')
}

async function handleDelete(row: Panel) {
  await ElMessageBox.confirm('确定删除该面板吗？', '提示')
  try {
    const res = await deletePanel(row.id)
    if (res.code === 0) {
      ElMessage.success('删除成功')
      loadList()
    } else {
      ElMessage.error(res.message || '删除失败')
    }
  } catch (e) {
    console.error(e)
  }
}

// 复制面板：三端布局、筛选绑定都带过去；新面板是新编号，发布记录、门户菜单不会跟过来
async function handleCopy(row: Panel) {
  let name = ''
  try {
    const { value } = await ElMessageBox.prompt('新面板的名称，留空则用「原名 副本」', '复制面板', {
      inputValue: `${row.name} 副本`,
      inputPattern: /^.{0,100}$/,
      inputErrorMessage: '名称不能超过 100 个字符',
      confirmButtonText: '复制',
      cancelButtonText: '取消'
    })
    name = (value || '').trim()
  } catch {
    return // 点了取消
  }

  try {
    const res = await copyPanel(row.id, name)
    if (res.code === 0 && res.data) {
      ElMessage.success(res.data.skippedItems > 0
        ? `已复制为「${res.data.name}」，带过来 ${res.data.itemCount} 张卡片；另有 ${res.data.skippedItems} 张的图已被删除，没有带过来`
        : `已复制为「${res.data.name}」（${res.data.itemCount} 张卡片）`)
      loadList()
    } else {
      ElMessage.error(res.message || '复制失败')
    }
  } catch (e) {
    console.error(e)
  }
}
</script>

<template>
  <div class="page-container">
    <el-card>
      <template #header>
        <div class="card-header">
          <span>分析面板</span>
          <div class="header-actions">
            <el-button @click="openCarouselDialog">大屏轮播</el-button>
            <el-button v-if="canDesign" @click="aiPanelVisible = true">AI 生成面板</el-button>
            <el-button v-if="canDesign" type="primary" @click="goDesign()">新建面板</el-button>
          </div>
        </div>
      </template>
      <!-- AI 生成面板（阶段9） -->
      <el-dialog v-model="aiPanelVisible" title="AI 生成分析面板" width="520px">
        <el-form label-position="top" size="small">
          <el-form-item label="数据集" required>
            <el-select v-model="aiPanelDatasetId" filterable placeholder="选择数据集" style="width:100%">
              <el-option v-for="d in aiPanelDatasets" :key="d.id" :label="d.name" :value="d.id" />
            </el-select>
          </el-form-item>
          <el-form-item label="想要的分析" required>
            <el-input v-model="aiPanelQuestion" type="textarea" :rows="3" placeholder="例如：门诊费用的科室构成、月度趋势和Top医生" />
          </el-form-item>
          <el-form-item label="面板名称（可选）">
            <el-input v-model="aiPanelTitle" placeholder="不填按主题自动命名" />
          </el-form-item>
        </el-form>
        <template #footer>
          <el-button @click="aiPanelVisible = false">取消</el-button>
          <el-button type="primary" :loading="aiPanelLoading" :disabled="!aiPanelDatasetId || !aiPanelQuestion.trim()" @click="handleAiPanel">
            {{ aiPanelLoading ? 'AI 生成中…' : '生成面板' }}
          </el-button>
        </template>
      </el-dialog>

      <el-table :data="list" v-loading="loading" stripe>
        <el-table-column prop="name" label="名称" min-width="180" />
        <el-table-column label="展示端" width="180">
          <template #default="{ row }">
            <div class="device-tags">
              <el-tag v-if="enabledDevicesOf(row).pc.enabled" size="small" effect="plain">电脑</el-tag>
              <el-tag v-if="enabledDevicesOf(row).screen.enabled" size="small" type="warning" effect="plain">大屏</el-tag>
              <el-tag v-if="enabledDevicesOf(row).mobile.enabled" size="small" type="success" effect="plain">手机</el-tag>
            </div>
          </template>
        </el-table-column>
        <el-table-column prop="remark" label="备注" min-width="180" show-overflow-tooltip />
        <el-table-column prop="createdAt" label="创建时间" width="180">
          <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
        </el-table-column>
        <el-table-column label="操作" width="330" fixed="right">
          <template #default="{ row }">
            <el-button v-if="canDesign" link type="primary" @click="goDesign(row.id)">设计</el-button>
            <el-button v-if="canDesign" link type="primary" @click="handleCopy(row)">复制</el-button>
            <el-button v-if="enabledDevicesOf(row).pc.enabled" link type="success" @click="goPreview(row.id)">预览</el-button>
            <el-button v-if="enabledDevicesOf(row).screen.enabled" link type="warning" @click="goScreen(row.id)">大屏</el-button>
            <el-button v-if="enabledDevicesOf(row).mobile.enabled" link type="info" @click="openMobileQr(row)">手机</el-button>
            <el-button v-if="canDesign" link type="danger" @click="handleDelete(row)">删除</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>

    <MobileLinkDialog
      v-if="mobileQr.panel"
      v-model="mobileQr.visible"
      :panel-id="mobileQr.panel.id"
      :panel-name="mobileQr.panel.name"
    />

    <!-- 大屏轮播链接生成弹窗 -->
    <el-dialog v-model="carouselVisible" title="生成大屏轮播链接" width="520px">
      <el-form label-position="top" size="small">
        <el-form-item label="播放方式">
          <el-radio-group v-model="carouselMode">
            <el-radio value="id">登录态（按面板列表）</el-radio>
            <el-radio value="token" :disabled="panelPublishes.length === 0">免登录令牌（适合 7×24 电视挂屏）</el-radio>
          </el-radio-group>
        </el-form-item>
        <el-form-item v-if="carouselMode === 'id'" label="选择要轮播的面板（可多选，按选择顺序播放）">
          <el-select v-model="carouselPanelIds" multiple filterable placeholder="选择 2 个以上面板" style="width: 100%">
            <el-option v-for="p in list" :key="p.id" :label="p.name" :value="p.id" />
          </el-select>
        </el-form-item>
        <el-form-item v-else label="选择已发布的面板（仅已启用发布）">
          <el-select v-model="carouselTokens" multiple filterable placeholder="选择已发布的面板" style="width: 100%">
            <el-option
              v-for="pub in panelPublishes"
              :key="pub.id"
              :label="`${pub.title}（${pub.accessScope === 'public' ? '公开免登' : pub.accessScope}）`"
              :value="pub.accessToken!"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="切换间隔（秒）">
          <el-input-number v-model="carouselInterval" :min="5" :max="600" :step="5" />
        </el-form-item>
        <el-form-item v-if="carouselUrl" label="生成的轮播地址">
          <el-input :model-value="carouselUrl" readonly>
            <template #append>
              <el-button @click="copyCarouselUrl">复制</el-button>
            </template>
          </el-input>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="carouselVisible = false">关闭</el-button>
        <el-button type="primary" :disabled="!carouselUrl" @click="openCarouselUrl">打开轮播</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-header { display: flex; justify-content: space-between; align-items: center; }
.header-actions { display: flex; gap: 8px; }
.device-tags { display: flex; flex-wrap: wrap; gap: 4px; }
</style>

