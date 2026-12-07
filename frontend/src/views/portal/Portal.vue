<template>
  <div class="portal-layout">
    <!-- 侧边菜单 -->
    <div class="portal-sidebar">
      <div class="portal-logo">
        <h2>数据门户</h2>
      </div>
      <el-menu
        :default-active="activeMenu"
        background-color="#1f2d3d"
        text-color="#bfcbd9"
        active-text-color="#409eff"
        @select="handleMenuSelect"
      >
        <template v-for="menu in menuTree" :key="menu.id">
          <el-sub-menu v-if="menu.children?.length" :index="String(menu.id)">
            <template #title>
              <el-icon v-if="menu.icon"><component :is="menu.icon" /></el-icon>
              <span>{{ menu.name }}</span>
            </template>
            <el-menu-item v-for="child in menu.children" :key="child.id" :index="String(child.id)">
              {{ child.name }}
            </el-menu-item>
          </el-sub-menu>
          <el-menu-item v-else :index="String(menu.id)">
            <el-icon v-if="menu.icon"><component :is="menu.icon" /></el-icon>
            <span>{{ menu.name }}</span>
          </el-menu-item>
        </template>
      </el-menu>
    </div>

    <!-- 主内容区 -->
    <div class="portal-main">
      <div class="portal-header">
        <h3>{{ currentTitle }}</h3>
      </div>
      <div class="portal-content" v-loading="loading">
        <div v-if="!currentContent" class="welcome">
          <el-empty description="请从左侧菜单选择内容" />
        </div>
        <div v-else>
          <!-- 报表内容 -->
          <div v-if="currentType === 'report'" class="report-view">
            <div v-for="page in currentContent.pages" :key="page.id" class="report-page">
              <h4>{{ page.title }}</h4>
              <div class="page-items">
                <div v-for="item in page.items" :key="item.id" class="report-item" :style="getItemStyle(item)">
                  <div v-if="item.itemType === 'text'" v-html="item.textContent"></div>
                  <div v-else-if="item.itemType === 'image'"><img :src="item.imageUrl" /></div>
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
          <!-- 面板内容 -->
          <div v-else-if="currentType === 'panel'" class="panel-view">
            <div v-for="item in currentContent.items" :key="item.id" class="panel-item">
              <el-card>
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
          <!-- 图表内容 -->
          <div v-else-if="currentType === 'chart'" class="chart-view">
            <el-card>
              <template #header>{{ currentContent.name }}</template>
              <ChartRenderer
                :type="currentContent.chartType || 'bar'"
                :result="chartData.get(currentContent.id) || null"
                :spec="chartSpec.get(currentContent.id) || null"
                :height="380"
              />
            </el-card>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { ElMessage } from 'element-plus'
import { getPortalMenus, viewByToken, queryByToken, type MenuItem } from '@/api/menu'
import type { ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const menuTree = ref<MenuItem[]>([])
const activeMenu = ref('')
const currentTitle = ref('欢迎')
const currentType = ref('')
const currentContent = ref<any>(null)
const loading = ref(false)
/** 当前发布内容的访问密码（查看与取数都要带） */
const accessPassword = ref('')

/** 图表查询结果缓存（chartId → result/spec/type） */
const chartData = ref<Map<number, ChartQueryResult>>(new Map())
const chartSpec = ref<Map<number, any>>(new Map())
const chartTypeById = ref<Map<number, string>>(new Map())

/** 用发布 token 拉取某图表数据（匿名通道） */
async function fetchChartData(token: string, chartId: number, chartType?: string) {
  if (chartData.value.has(chartId)) return
  try {
    const res = await queryByToken(token, chartId, undefined, accessPassword.value || undefined)
    if (res.code === 0 && res.data) {
      chartData.value.set(chartId, res.data)
      if (res.data.specJson) chartSpec.value.set(chartId, JSON.parse(res.data.specJson))
      if (chartType) chartTypeById.value.set(chartId, chartType)
    }
  } catch (e) {
    console.warn('门户图表取数失败:', chartId, e)
  }
}

function prefetchCharts(token: string, data: any) {
  chartData.value = new Map()
  chartSpec.value = new Map()
  if (data.objectType === 'panel' && data.content?.items) {
    for (const item of data.content.items) {
      if (item.chartId) fetchChartData(token, item.chartId, item.chartType)
    }
  } else if (data.objectType === 'chart' && data.content?.id) {
    fetchChartData(token, data.content.id, data.content.chartType)
  } else if (data.objectType === 'report' && data.content?.pages) {
    for (const page of data.content.pages) {
      for (const item of page.items || []) {
        if (item.chartId) fetchChartData(token, item.chartId)
      }
    }
  }
}

// 扁平化菜单用于查找
const menuMap = ref<Map<number, MenuItem>>(new Map())

onMounted(async () => {
  const res = await getPortalMenus()
  menuTree.value = res.data || []
  buildMenuMap(menuTree.value)
})

function buildMenuMap(menus: MenuItem[]) {
  for (const m of menus) {
    menuMap.value.set(m.id, m)
    if (m.children) buildMenuMap(m.children)
  }
}

async function handleMenuSelect(index: string) {
  const menu = menuMap.value.get(Number(index))
  if (!menu) return

  activeMenu.value = index
  currentTitle.value = menu.name

  if (menu.menuType === 'link' && menu.linkUrl) {
    window.open(menu.linkUrl, '_blank')
    return
  }

  if (menu.menuType === 'publish' && (menu as any).publishToken) {
    loading.value = true
    try {
      await openPublish((menu as any).publishToken)
    } finally {
      loading.value = false
    }
  }
}

/** 打开发布内容；设了访问密码的先提示输入再重试一次 */
async function openPublish(token: string) {
  accessPassword.value = ''
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      const res = await viewByToken(token, accessPassword.value || undefined)
      currentType.value = res.data.objectType
      currentContent.value = res.data.content
      prefetchCharts(token, res.data)
      return
    } catch (e: any) {
      if (!e.response?.data?.needPassword || attempt > 0) {
        if (e.response?.data?.message) ElMessage.warning(e.response.data.message)
        else console.error(e)
        return
      }
      try {
        const { value } = await ElMessageBox.prompt('该内容设置了访问密码，请输入', '访问密码', {
          inputType: 'password',
          inputPattern: /\S+/,
          inputErrorMessage: '请输入访问密码'
        })
        accessPassword.value = value
      } catch {
        return // 取消输入
      }
    }
  }
}

function getItemStyle(item: any): Record<string, string> {
  try {
    const layout = JSON.parse(item.layoutJson || '{}')
    return { left: `${layout.x}px`, top: `${layout.y}px`, width: `${layout.width}px`, height: `${layout.height}px`, position: 'absolute' }
  } catch { return {} }
}
</script>

<style scoped>
.portal-layout { display: flex; height: 100vh; }
.portal-sidebar { width: 240px; background: #1f2d3d; }
.portal-logo { height: 60px; display: flex; align-items: center; justify-content: center; color: #fff; border-bottom: 1px solid #304156; }
.portal-logo h2 { margin: 0; font-size: 18px; }
.portal-main { flex: 1; display: flex; flex-direction: column; background: #f5f7fa; }
.portal-header { height: 50px; background: #fff; border-bottom: 1px solid #e6e6e6; display: flex; align-items: center; padding: 0 20px; }
.portal-header h3 { margin: 0; font-size: 16px; }
.portal-content { flex: 1; padding: 20px; overflow: auto; }
.welcome { height: 100%; display: flex; align-items: center; justify-content: center; }
.report-page { margin-bottom: 20px; }
.page-items { position: relative; min-height: 400px; background: #fff; border: 1px solid #e0e0e0; }
.report-item { background: #fafafa; border: 1px solid #ddd; }
.panel-view { display: grid; grid-template-columns: repeat(auto-fill, minmax(300px, 1fr)); gap: 16px; }
.chart-placeholder { height: 200px; display: flex; align-items: center; justify-content: center; color: #999; background: #f5f5f5; }
</style>

