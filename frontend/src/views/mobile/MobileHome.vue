<template>
  <div class="mobile-home">
    <!-- 顶部：系统名 + 当前用户 + 退出 -->
    <div class="home-header">
      <div class="brand">
        <h1>智能BI</h1>
        <span class="sub">数据分析</span>
      </div>
      <div class="user">
        <span class="user-name">{{ userStore.realName || userStore.username }}</span>
        <button type="button" class="logout" @click="handleLogout">退出</button>
      </div>
    </div>

    <!-- 搜索 -->
    <div class="search-bar">
      <el-icon class="search-icon"><Search /></el-icon>
      <input v-model="keyword" type="search" placeholder="搜索面板" class="search-input" />
    </div>

    <!-- 面板列表 -->
    <div class="panel-list">
      <div
        v-for="panel in filteredPanels"
        :key="panel.id"
        class="panel-card"
        role="button"
        @click="openPanel(panel)"
      >
        <div class="panel-icon"><el-icon><DataBoard /></el-icon></div>
        <div class="panel-info">
          <div class="panel-name">{{ panel.name }}</div>
          <div class="panel-desc">{{ panel.remark || `${panel.itemCount || 0} 张图` }}</div>
        </div>
        <el-icon class="panel-arrow"><ArrowRight /></el-icon>
      </div>

      <div v-if="!loading && filteredPanels.length === 0" class="empty-tip">
        {{ panels.length === 0 ? '暂无可用面板' : `没有匹配“${keyword}”的面板` }}
      </div>
    </div>

    <!-- 底部导航 -->
    <div class="mobile-nav">
      <div class="nav-item active">
        <el-icon class="nav-icon"><DataBoard /></el-icon>
        <span class="nav-text">面板</span>
      </div>
      <div class="nav-item" @click="router.push('/m/charts')">
        <el-icon class="nav-icon"><TrendCharts /></el-icon>
        <span class="nav-text">图表</span>
      </div>
      <div class="nav-item" @click="router.push('/m/ai')">
        <el-icon class="nav-icon"><ChatDotRound /></el-icon>
        <span class="nav-text">智能分析</span>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Search, DataBoard, ArrowRight, TrendCharts, ChatDotRound } from '@element-plus/icons-vue'
import { getPanelList, parsePanelConfig, type Panel } from '@/api/panel'
import { useUserStore } from '@/stores/user'

/** 手机端首页：登录后的面板列表（挂在公众号菜单 / 企业微信工作台里的入口） */
const router = useRouter()
const userStore = useUserStore()

const loading = ref(false)
const panels = ref<Panel[]>([])
const keyword = ref('')

const filteredPanels = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  const enabled = panels.value.filter(p => parsePanelConfig(p.configJson).devices.mobile.enabled)
  const list = kw ? enabled.filter(p => (p.name || '').toLowerCase().includes(kw)) : enabled
  // 专门为手机设计的面板排在前面
  return [...list].sort((a, b) => Number(b.panelType === 'mobile') - Number(a.panelType === 'mobile'))
})

async function loadPanels() {
  loading.value = true
  try {
    const res = await getPanelList()
    if (res.code === 0) panels.value = res.data || []
    else ElMessage.error(res.message || '加载面板失败')
  } catch (e) {
    console.error('加载面板失败', e)
  } finally {
    loading.value = false
  }
}

function openPanel(panel: Panel) {
  router.push({ name: 'MobilePanel', params: { id: panel.id } })
}

function handleLogout() {
  userStore.logout()
  router.push({ name: 'Login', query: { redirect: '/m' } })
}

onMounted(loadPanels)
</script>

<style scoped>
.mobile-home {
  min-height: 100vh;
  background: #f5f6f8;
  padding-bottom: calc(60px + env(safe-area-inset-bottom, 0px));
}
.home-header {
  display: flex; align-items: center; justify-content: space-between;
  padding: 14px 16px;
  background: linear-gradient(135deg, #3a8ee6, #409eff);
  color: #fff;
}
.brand { display: flex; align-items: baseline; gap: 8px; }
.brand h1 { margin: 0; font-size: 20px; font-weight: 600; }
.brand .sub { font-size: 12px; opacity: .85; }
.user { display: flex; align-items: center; gap: 10px; max-width: 55%; }
.user-name {
  font-size: 13px; opacity: .95;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.logout {
  flex-shrink: 0;
  padding: 4px 10px; border-radius: 14px;
  border: 1px solid rgba(255, 255, 255, .6); background: transparent;
  color: #fff; font-size: 12px; cursor: pointer;
}
.search-bar {
  display: flex; align-items: center; gap: 8px;
  margin: 10px 12px; padding: 0 12px;
  background: #fff; border-radius: 18px;
}
.search-icon { color: #909399; font-size: 16px; flex-shrink: 0; }
.search-input {
  flex: 1; min-width: 0; height: 36px;
  border: 0; outline: none; background: transparent;
  font-size: 14px; color: #303133;
}
.panel-list { padding: 0 12px; }
.panel-card {
  display: flex; align-items: center;
  padding: 14px; margin-bottom: 10px;
  background: #fff; border-radius: 10px;
  box-shadow: 0 2px 8px rgba(0, 0, 0, .05);
  cursor: pointer;
}
.panel-card:active { background: #f5f7fa; }
.panel-icon {
  flex-shrink: 0;
  display: flex; align-items: center; justify-content: center;
  width: 40px; height: 40px; margin-right: 12px;
  border-radius: 10px;
  background: #ecf5ff; color: #409eff; font-size: 22px;
}
.panel-info { flex: 1; min-width: 0; }
.panel-name {
  font-size: 15px; font-weight: 600; color: #303133;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.panel-desc {
  margin-top: 4px; font-size: 12px; color: #909399;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.panel-arrow { flex-shrink: 0; color: #c0c4cc; font-size: 16px; }
.empty-tip { text-align: center; color: #909399; padding: 60px 0; font-size: 14px; }
.mobile-nav {
  position: fixed; left: 0; right: 0; bottom: 0;
  display: flex;
  padding: 6px 0 calc(6px + env(safe-area-inset-bottom, 0px));
  background: #fff; border-top: 1px solid #ebeef5;
}
.nav-item {
  flex: 1;
  display: flex; flex-direction: column; align-items: center; gap: 2px;
  color: #909399; font-size: 12px; cursor: pointer;
}
.nav-item.active { color: #409eff; }
.nav-icon { font-size: 20px; }
</style>
