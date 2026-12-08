<template>
  <div class="mobile-panel">
    <PanelViewer :panel-id="panelId" device="mobile" header="mobile">
      <template #title-prefix>
        <button type="button" class="m-back" title="返回" @click="goBack">
          <el-icon><ArrowLeft /></el-icon>
        </button>
      </template>
    </PanelViewer>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ArrowLeft } from '@element-plus/icons-vue'
import PanelViewer from '@/components/panel/PanelViewer.vue'

/**
 * 手机端面板页（公众号 / 企业微信里打开，需要登录）。
 * 展示、筛选、联动、下钻都在共用组件里；这一页只加返回按钮。
 */
const route = useRoute()
const router = useRouter()
const panelId = computed(() => Number(route.params.id))

/** 返回：从手机首页点进来的直接后退（保留搜索词和滚动位置）；直接从链接/登录进来的回手机首页 */
function goBack() {
  const back = (window.history.state as { back?: string | null } | null)?.back
  if (back && !back.startsWith('/login')) router.back()
  else router.push({ name: 'MobileHome' })
}
</script>

<style scoped>
.mobile-panel { min-height: 100vh; background: #f5f6f8; }
.m-back {
  flex-shrink: 0;
  display: inline-flex; align-items: center; justify-content: center;
  width: 32px; height: 32px; margin-left: -4px;
  border: 0; border-radius: 4px; background: transparent;
  color: #303133; font-size: 20px; cursor: pointer;
}
.m-back:active { background: #f0f2f5; }
</style>
