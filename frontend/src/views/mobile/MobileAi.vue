<template>
  <div class="mobile-ai">
    <div class="page-header">
      <span class="back-btn" @click="goBack">‹</span>
      <span class="page-title">智能分析</span>
      <!-- 问的是哪个业务库：默认用系统配置的，没配置就取第一个；有多个时可以在这里切换 -->
      <select
        v-if="datasources.length > 1"
        v-model="selectedDatasourceId"
        class="ds-select"
        :disabled="loading"
        @change="onDatasourceChange"
      >
        <option v-for="ds in datasources" :key="ds.id" :value="ds.id">{{ ds.name }}</option>
      </select>
      <span v-else class="ds-name">{{ currentDatasourceName }}</span>
    </div>

    <!-- 消息列表 -->
    <div class="message-list" ref="messageListRef">
      <div
        v-for="(msg, idx) in messages"
        :key="idx"
        class="message-item"
        :class="msg.role"
      >
        <div class="message-content">{{ msg.content }}</div>
        <div v-if="msg.chartData" class="message-chart" :ref="el => setChartRef(idx, el)"></div>
      </div>
    </div>

    <!-- 一个业务数据源都没有：先说明原因，发送时还会再提示一次 -->
    <div v-if="optionsLoaded && selectedDatasourceId === null" class="ds-empty">{{ NO_DATASOURCE_HINT }}</div>

    <!-- 输入区 -->
    <div class="input-area">
      <input
        v-model="inputText"
        placeholder="输入您的问题..."
        class="input-box"
        @keyup.enter="sendMessage"
      />
      <button class="send-btn" @click="sendMessage" :disabled="loading">
        {{ loading ? '...' : '发送' }}
      </button>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, nextTick, onMounted, onUnmounted } from 'vue'
import { useRouter } from 'vue-router'
import * as echarts from 'echarts'
import api from '@/api'
import type { AiOptions, AiOptionDatasource } from '@/api/ai'
import { NO_DATASOURCE_HINT, pickDefaultDatasource, toAssistantMessage, type MobileMessage } from './mobileAi'

const router = useRouter()
const messages = ref<MobileMessage[]>([
  { role: 'assistant', content: '您好！我是智能分析助手，请问有什么可以帮您？' }
])
const inputText = ref('')
const loading = ref(false)
const messageListRef = ref<HTMLElement>()
const chartInstances = new Map<number, echarts.ECharts>()
const chartRefs = new Map<number, HTMLElement>()

// 问数落在哪个业务库。以前这里写死成 1 号数据源，而 1 号正是 BI 自己的管理库。
const datasources = ref<AiOptionDatasource[]>([])
const selectedDatasourceId = ref<number | null>(null)
const optionsLoaded = ref(false)

const currentDatasourceName = computed(() => datasources.value.find(ds => ds.id === selectedDatasourceId.value)?.name || '')

const setChartRef = (idx: number, el: any) => {
  if (el) chartRefs.set(idx, el as HTMLElement)
}

// 取可选的业务数据源：和电脑端智能分析页走同一个接口，只要 AI 使用权限
const loadDatasources = async () => {
  try {
    const res = await api.get<AiOptions>('/ai/options')
    if (res.code === 0 && res.data) {
      datasources.value = res.data.datasources || []
      selectedDatasourceId.value = pickDefaultDatasource(res.data)
    }
  } catch {
    // 取不到列表就保持没有数据源：发送时会提示，不会带着不对的数据源去问
  } finally {
    optionsLoaded.value = true
  }
}

// 对话里已有的问答可能来自别的业务库，切换时说明一下，免得把两个库的答案混在一起看
const onDatasourceChange = () => {
  if (!currentDatasourceName.value) return
  messages.value.push({ role: 'assistant', content: `已切换到数据源「${currentDatasourceName.value}」，接下来的问题都基于它。` })
  nextTick(scrollToBottom)
}

const sendMessage = async () => {
  if (!inputText.value.trim() || loading.value) return
  // 问数必须落在某个业务数据源上：一个都没有时直接说明原因，不发请求
  if (selectedDatasourceId.value === null) {
    messages.value.push({ role: 'assistant', content: NO_DATASOURCE_HINT })
    nextTick(scrollToBottom)
    return
  }

  const question = inputText.value.trim()
  // 用发送那一刻选中的数据源：等待回答期间用户可能切换了
  const datasourceId = selectedDatasourceId.value
  messages.value.push({ role: 'user', content: question })
  inputText.value = ''
  loading.value = true

  await nextTick()
  scrollToBottom()

  try {
    const res = await api.post('/ai/chat', { question, datasourceId })
    const msg = toAssistantMessage(res)
    messages.value.push(msg)
    await nextTick()

    if (msg.chartData) {
      renderChart(messages.value.length - 1, msg)
    }
  } catch (e: any) {
    messages.value.push({ role: 'assistant', content: '请求失败：' + (e.message || '未知错误') })
  } finally {
    loading.value = false
    scrollToBottom()
  }
}

const renderChart = (idx: number, msg: MobileMessage) => {
  const el = chartRefs.get(idx)
  // 没有数据行就没有图可画
  const data = msg.chartData
  if (!el || !data) return

  const chart = echarts.init(el)
  chartInstances.set(idx, chart)

  const config = msg.chartConfig || {}
  const xField = config.xField || 'name'
  const yField = config.yField || 'value'

  let option: any
  if (msg.chartType === 'pie') {
    option = {
      series: [{ type: 'pie', radius: '60%', data: data.map((d: any) => ({ name: d[xField], value: d[yField] })) }]
    }
  } else {
    option = {
      grid: { left: 40, right: 10, top: 20, bottom: 30 },
      xAxis: { type: 'category', data: data.map((d: any) => d[xField]) },
      yAxis: { type: 'value' },
      series: [{ type: msg.chartType || 'bar', data: data.map((d: any) => d[yField]) }]
    }
  }
  chart.setOption(option)
}

const scrollToBottom = () => {
  if (messageListRef.value) {
    messageListRef.value.scrollTop = messageListRef.value.scrollHeight
  }
}

const goBack = () => router.back()

onMounted(loadDatasources)
onUnmounted(() => chartInstances.forEach(c => c.dispose()))
</script>

<style scoped>
.mobile-ai {
  display: flex;
  flex-direction: column;
  height: 100vh;
  background: #f5f5f5;
}

.page-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  background: #409eff;
  color: #fff;
  padding: 15px;
  flex-shrink: 0;
}

.back-btn { font-size: 24px; padding: 5px 10px; }
.page-title { font-size: 18px; font-weight: bold; }

/* 标题栏右侧的数据源：多个时是下拉框，只有一个时只显示名称 */
.ds-select {
  max-width: 40vw;
  padding: 4px 8px;
  border: 1px solid rgba(255, 255, 255, 0.6);
  border-radius: 14px;
  background: rgba(255, 255, 255, 0.18);
  color: #fff;
  font-size: 13px;
}

/* 展开后的选项列表是白底，字要用深色才看得清 */
.ds-select option { color: #333; background: #fff; }

.ds-name {
  max-width: 40vw;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 13px;
}

.ds-empty {
  margin: 0 10px;
  padding: 10px 15px;
  border-radius: 10px;
  background: #fdf6ec;
  color: #e6a23c;
  font-size: 13px;
  line-height: 1.5;
  flex-shrink: 0;
}

.message-list {
  flex: 1;
  overflow-y: auto;
  padding: 10px;
}

.message-item {
  margin-bottom: 15px;
}

.message-item.user .message-content {
  background: #409eff;
  color: #fff;
  margin-left: 50px;
}

.message-item.assistant .message-content {
  background: #fff;
  margin-right: 50px;
}

.message-content {
  padding: 12px 15px;
  border-radius: 10px;
  font-size: 14px;
  line-height: 1.5;
}

.message-chart {
  height: 200px;
  background: #fff;
  border-radius: 10px;
  margin-top: 10px;
  margin-right: 50px;
}

.input-area {
  display: flex;
  padding: 10px;
  background: #fff;
  border-top: 1px solid #eee;
  flex-shrink: 0;
}

.input-box {
  flex: 1;
  padding: 10px 15px;
  border: 1px solid #ddd;
  border-radius: 20px;
  font-size: 14px;
}

.send-btn {
  margin-left: 10px;
  padding: 10px 20px;
  background: #409eff;
  color: #fff;
  border: none;
  border-radius: 20px;
  font-size: 14px;
}

.send-btn:disabled {
  background: #ccc;
}
</style>

