<template>
  <div class="portal-view">
    <!-- 需要密码 -->
    <div v-if="needPassword" class="password-form">
      <el-card style="width: 400px;">
        <template #header>访问验证</template>
        <el-form @submit.prevent="submitPassword">
          <el-form-item label="访问密码">
            <el-input v-model="password" type="password" placeholder="请输入访问密码" />
          </el-form-item>
          <el-form-item>
            <el-button type="primary" @click="submitPassword" :loading="loading">确认</el-button>
          </el-form-item>
        </el-form>
      </el-card>
    </div>

    <!-- 错误信息 -->
    <div v-else-if="errorMsg" class="error-view">
      <el-result icon="error" :title="errorMsg">
        <template #extra>
          <el-button @click="$router.push('/portal')">返回门户</el-button>
        </template>
      </el-result>
    </div>

    <!-- 内容展示 -->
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
        <!-- 面板 -->
        <div v-else-if="content.objectType === 'panel'" class="panel-content">
          <div class="panel-grid">
            <el-card v-for="item in content.content?.items" :key="item.id" class="panel-card">
              <template #header>{{ item.chartName }}</template>
              <ChartRenderer
                :type="item.chartType || 'bar'"
                :result="chartData.get(item.chartId) || null"
                :spec="chartSpec.get(item.chartId) || null"
                :height="260"
              />
            </el-card>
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
import { useRoute } from 'vue-router'
import { viewByToken, queryByToken } from '@/api/menu'
import type { ChartParam, ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const route = useRoute()
// 取计算值：应用内从一个分享直接切到另一个分享时路由记录不变、只有 token 变化，组件会被复用
const token = computed(() => String(route.params.token || ''))

// ---------- 阶段5 参数统一：URL 语义参数（?f.time=…&f.org=<节点ID>&f.dept=<节点ID>…） ----------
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
const password = ref('')
const errorMsg = ref('')
const content = ref<any>(null)

const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpec = ref<Map<number, any>>(new Map())
const chartTypeById = ref<Map<number, string>>(new Map())

async function fetchChartData(chartId: number, chartType?: string) {
  if (chartData.value.has(chartId)) return
  try {
    const res = await queryByToken(token.value, chartId, undefined, password.value || undefined, collectUrlParams())
    if (res.code === 0 && res.data) {
      if (res.data.pendingParams?.length) return // 门户的 URL 参数不带必填，防御性处理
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
  if (data.objectType === 'panel' && data.content?.items) {
    for (const item of data.content.items) {
      if (item.chartId) fetchChartData(item.chartId, item.chartType)
    }
  } else if (data.objectType === 'chart' && data.content?.id) {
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

// token 变化（切到另一个分享）时清掉上一个分享的密码与内容，重新加载
watch(() => route.params.token, () => {
  password.value = ''
  needPassword.value = false
  content.value = null
  loadContent()
})

async function loadContent() {
  loading.value = true
  errorMsg.value = ''
  try {
    const res = await viewByToken(token.value, password.value || undefined)
    content.value = res.data
    needPassword.value = false
    prefetchCharts(res.data)
  } catch (e: any) {
    if (e.response?.data?.needPassword) {
      needPassword.value = true
    } else {
      errorMsg.value = e.response?.data?.message || '加载失败'
    }
  } finally {
    loading.value = false
  }
}

function submitPassword() {
  loadContent()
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
.panel-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(350px, 1fr)); gap: 20px; }
.chart-placeholder { height: 200px; display: flex; align-items: center; justify-content: center; background: #f5f5f5; color: #999; }
.chart-placeholder.large { height: 400px; }
</style>

