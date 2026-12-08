<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Back } from '@element-plus/icons-vue'
import PanelViewer from '@/components/panel/PanelViewer.vue'

const route = useRoute()
const router = useRouter()
const panelId = computed(() => Number(route.params.id))

/** 返回：在应用里点进来的直接后退（保留列表的滚动位置和筛选）；新标签页或登录后进来的回面板列表 */
function goBack() {
  const back = (window.history.state as { back?: string | null } | null)?.back
  if (back && !back.startsWith('/login')) router.back()
  else router.push({ name: 'Panel' })
}
</script>

<template>
  <div class="panel-preview">
    <!-- 筛选、联动、下钻、明细都在共用组件里；这一页只加返回按钮 -->
    <PanelViewer :panel-id="panelId" device="pc" header="page">
      <template #title-prefix>
        <el-button text size="small" :icon="Back" class="back-btn" @click="goBack">返回</el-button>
      </template>
    </PanelViewer>
  </div>
</template>

<style scoped>
.panel-preview { min-height: 100vh; background: #f0f2f5; }
.back-btn { flex-shrink: 0; margin-left: -8px; }
</style>
