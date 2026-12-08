<template>
  <div class="portal-view">
    <!-- 需要密码 -->
    <div v-if="needPassword" class="password-form">
      <el-card style="width: min(400px, 92vw);">
        <template #header>访问验证</template>
        <el-form @submit.prevent="submitPassword">
          <el-form-item label="访问密码">
            <el-input v-model="password" type="password" show-password placeholder="请输入访问密码" />
          </el-form-item>
          <el-form-item>
            <el-button type="primary" native-type="submit" :loading="loading" style="width: 100%">确认</el-button>
          </el-form-item>
        </el-form>
      </el-card>
    </div>

    <!-- 错误信息 -->
    <div v-else-if="errorMsg" class="error-view">
      <el-result icon="error" :title="errorMsg">
        <template #extra>
          <el-button v-if="needLogin" type="primary" @click="goLogin">去登录</el-button>
          <el-button @click="router.push('/portal')">返回门户</el-button>
        </template>
      </el-result>
    </div>

    <!-- 面板：直接交给 PanelViewer 渲染（完整保留布局、深浅色、配色、筛选栏与 URL 参数） -->
    <PanelViewer
      v-else-if="content && content.objectType === 'panel'"
      :key="`${token}-${password}`"
      :token="token"
      :access-password="password"
      :initial-panel="panelInitialData"
      device="pc"
      header="page"
    />

    <!-- 报表 / 单图表内容展示 -->
    <div v-else-if="content" class="content-view">
      <div class="view-header">
        <h2>{{ content.title }}</h2>
      </div>
      <div class="view-body">
        <!-- 报表 -->
        <div v-if="content.objectType === 'report'" class="report-content">
          <div v-for="page in content.content?.pages" :key="page.id" class="report-page">
            <h3>{{ page.title }}</h3>
            <div class="page-items">
              <div v-for="item in page.items" :key="item.id" class="report-item">
                <div v-if="item.itemType === 'text'" v-html="item.textContent"></div>
                <div v-else-if="item.itemType === 'image'"><img :src="item.imageUrl" style="max-width: 100%;" /></div>
                <div v-else-if="item.chartId" class="chart-real">
                  <ChartRenderer
                    :type="chartTypeById.get(item.chartId) || 'bar'"
                    :result="chartData.get(item.chartId) || null"
                    :spec="chartSpec.get(item.chartId) || null"
                    :height="240"
                  />
                </div>
              </div>
            </div>
          </div>
        </div>
        <!-- 图表 -->
        <div v-else-if="content.objectType === 'chart'" class="chart-content">
          <el-card>
            <template #header>{{ content.content?.name }}</template>
            <ChartRenderer
              :type="content.content?.chartType || 'bar'"
              :result="chartData.get(content.content?.id) || null"
              :spec="chartSpec.get(content.content?.id) || null"
              :height="380"
            />
          </el-card>
        </div>
      </div>
    </div>

    <!-- 加载中 -->
    <div v-else class="loading-view" v-loading="loading">
      <div style="height: 300px;"></div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, watch, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { viewByToken, queryByToken } from '@/api/menu'
import type { ChartParam, ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'
import PanelViewer from '@/components/panel/PanelViewer.vue'

const route = useRoute()
const router = useRouter()
// 取计算值：应用内从一个分享直接切到另一个分享时路由记录不变、只有 token 变化，组件会被复用
const token = computed(() => String(route.params.token || ''))

// URL 语义参数（?f.time=…&f.org=<节点ID>&f.dept=<节点ID>…）用于报表和单图表取数；面板由 PanelViewer 自行解析
const urlParamKeys = ['time', 'org', 'dept', 'doctor', 'patient'] as const

function collectUrlParams(): ChartParam[] {
  const result: ChartParam[] = []
  for (const key of urlParamKeys) {
    const raw = route.query[`f.${key}`]
    if (typeof raw === 'string' && raw) {
      result.push({
        key: `f_${key}`,
        role: key,
        value: key === 'time' ? raw.split(',') : (raw.includes(',') ? raw.split(',').filter(Boolean) : raw),
        label: key
      })
    }
  }
  return result
}

const loading = ref(false)
const needPassword = ref(false)
const needLogin = ref(false)
const password = ref('')
const errorMsg = ref('')
const content = ref<any>(null)

const panelInitialData = computed(() => {
  if (!content.value || content.value.objectType !== 'panel' || !content.value.content) return null
  return {
    ...content.value.content,
    name: content.value.title || content.value.content.name
  }
})

const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpec = ref<Map<number, any>>(new Map())
const chartTypeById = ref<Map<number, string>>(new Map())

async function fetchChartData(chartId: number, chartType?: string) {
  if (chartData.value.has(chartId)) return
  try {
    const res = await queryByToken(token.value, chartId, undefined, password.value || undefined, collectUrlParams())
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) return
      chartData.value.set(chartId, res.data)
      if (res.data.specJson) chartSpec.value.set(chartId, JSON.parse(res.data.specJson))
      if (chartType) chartTypeById.value.set(chartId, chartType)
    } else if ((res as any).needPassword) {
      needPassword.value = true
    }
  } catch (e: any) {
    if (e.response?.data?.needPassword) needPassword.value = true
    else console.warn('门户图表取数失败:', chartId, e)
  }
}

function prefetchCharts(data: any) {
  chartData.value = new Map()
  chartSpec.value = new Map()
  if (data.objectType === 'chart' && data.content?.id) {
    fetchChartData(data.content.id, data.content.chartType)
  } else if (data.objectType === 'report' && data.content?.pages) {
    for (const page of data.content.pages) {
      for (const item of page.items || []) {
        if (item.chartId) fetchChartData(item.chartId)
      }
    }
  }
}

onMounted(() => loadContent())

watch(() => route.params.token, () => {
  password.value = ''
  needPassword.value = false
  needLogin.value = false
  content.value = null
  loadContent()
})

async function loadContent() {
  loading.value = true
  errorMsg.value = ''
  needLogin.value = false
  try {
    const res = await viewByToken(token.value, password.value || undefined)
    content.value = res.data
    needPassword.value = false
    if (res.data.objectType !== 'panel') {
      prefetchCharts(res.data)
    }
  } catch (e: any) {
    const status = e.response?.status
    if (e.response?.data?.needPassword) {
      needPassword.value = true
    } else {
      needLogin.value = status === 401
      errorMsg.value = e.response?.data?.message || '加载失败'
    }
  } finally {
    loading.value = false
  }
}

function submitPassword() {
  loadContent()
}

function goLogin() {
  router.push({ name: 'Login', query: { redirect: route.fullPath } })
}
</script>

<style scoped>
.portal-view { min-height: 100vh; background: #f5f7fa; }
.password-form, .error-view, .loading-view { display: flex; align-items: center; justify-content: center; min-height: 100vh; }
.content-view { padding: 20px; }
.view-header { background: #fff; padding: 20px; margin-bottom: 20px; border-radius: 4px; }
.view-header h2 { margin: 0; }
.view-body { background: #fff; padding: 20px; border-radius: 4px; }
.report-page { margin-bottom: 30px; }
.report-page h3 { margin-bottom: 15px; }
.page-items { display: flex; flex-wrap: wrap; gap: 16px; }
.report-item { padding: 10px; background: #fafafa; border: 1px solid #e0e0e0; border-radius: 4px; }
</style>
