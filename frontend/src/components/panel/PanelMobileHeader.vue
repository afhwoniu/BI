<template>
  <div class="mobile-header" :class="{ 'is-dark': dark, 'is-sticky': sticky }">
    <div class="m-bar">
      <slot name="title-prefix" />
      <span class="m-title">{{ title }}</span>
      <!-- 筛选收在这个按钮里：点开是底部抽屉，不占页面高度 -->
      <button v-if="roles.length" type="button" class="m-btn" @click="drawer = true">
        <el-icon><Filter /></el-icon>
        <span>筛选</span>
        <span v-if="tags.length" class="m-count">{{ tags.length }}</span>
      </button>
      <button type="button" class="m-btn" title="刷新" @click="emit('refresh')">
        <el-icon><Refresh /></el-icon>
      </button>
      <slot name="actions" />
    </div>
    <div v-if="(roles.length && tags.length) || hasExtraTags" class="m-tags">
      <template v-if="roles.length">
        <el-tag v-for="p in tags" :key="p.id" size="small" type="info" effect="plain" class="m-tag"
                @click="drawer = true">{{ p.label }}：{{ p.text }}</el-tag>
      </template>
      <slot name="tags-extra" />
    </div>

    <!-- 筛选抽屉：每个筛选器一整行 -->
    <el-drawer v-model="drawer" direction="btt" size="auto" class="m-filter-drawer">
      <template #header><span class="m-drawer-title">筛选条件</span></template>
      <ParamFilterBar
        :roles="roles"
        :model-value="modelValue"
        stacked
        :token="token"
        :access-password="accessPassword"
        @update:model-value="(v) => emit('update:modelValue', v)"
        @apply="emit('apply')"
      />
      <template #footer>
        <div class="m-drawer-footer">
          <el-button @click="emit('reset')">重置</el-button>
          <el-button type="primary" @click="drawer = false">完成</el-button>
        </div>
      </template>
    </el-drawer>
  </div>
</template>

<script setup lang="ts">
/**
 * 手机端面板的顶栏：标题 + 「筛选」按钮 + 刷新，下面一行是当前生效的筛选条件；筛选控件在底部抽屉里。
 * 手机面板页和面板设计器的手机画布共用——设计器里看到的就是实际页面上的样子。
 * 取值状态由使用方持有，这里只负责画和转发。
 */
import { ref } from 'vue'
import { Filter, Refresh } from '@element-plus/icons-vue'
import type { FilterRole } from '@/api/panel'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'

withDefaults(defineProps<{
  title: string
  /** 要画出来的筛选器（没有就不显示筛选按钮） */
  roles: FilterRole[]
  modelValue: Record<string, any>
  /** 当前生效的筛选条件（标签 + 文字），点标签也能打开抽屉 */
  tags: { id: string; label: string; text: string }[]
  dark?: boolean
  /** 吸顶（实际页面用）；设计器画布里不用，否则会粘在设计器滚动区顶上 */
  sticky?: boolean
  /** 抽屉外还要显示别的标签（联动状态）：决定标签那一行画不画 */
  hasExtraTags?: boolean
  /** 匿名访问（发布令牌）：筛选控件的下拉选项走门户接口 */
  token?: string
  accessPassword?: string
}>(), {
  dark: false,
  sticky: true,
  hasExtraTags: false,
  token: '',
  accessPassword: ''
})

const emit = defineEmits<{
  (e: 'update:modelValue', value: Record<string, any>): void
  /** 取值变了，按新取值重新取数 */
  (e: 'apply'): void
  (e: 'refresh'): void
  /** 清空取值（使用方决定要不要回到默认值） */
  (e: 'reset'): void
}>()

const drawer = ref(false)
</script>

<style scoped lang="scss">
.mobile-header {
  background: #fff; border-bottom: 1px solid #ebeef5;
  &.is-sticky { position: sticky; top: 0; z-index: 20; }
  &.is-dark {
    background: #1e293b; border-bottom-color: #334155;
    .m-title, .m-btn { color: #f1f5f9; }
  }
}
.m-bar {
  display: flex; align-items: center; gap: 8px;
  height: 44px; padding: 0 10px;
}
.m-title {
  flex: 1; min-width: 0;
  font-size: 16px; font-weight: 600; color: #303133;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.m-btn {
  flex-shrink: 0;
  display: inline-flex; align-items: center; gap: 3px;
  height: 32px; min-width: 32px; padding: 0 6px;
  border: 0; border-radius: 4px; background: transparent;
  color: #606266; font-size: 13px; cursor: pointer;
}
.m-btn:active { background: #f0f2f5; }
.m-count {
  display: inline-flex; align-items: center; justify-content: center;
  min-width: 16px; height: 16px; padding: 0 4px; border-radius: 8px;
  background: #409eff; color: #fff; font-size: 11px; line-height: 1;
}
.m-tags {
  display: flex; gap: 6px;
  padding: 0 10px 8px;
  overflow-x: auto; white-space: nowrap;
  scrollbar-width: none;
}
.m-tags::-webkit-scrollbar { display: none; }
.m-tag { max-width: 240px; cursor: pointer; }

/* 筛选抽屉 */
.m-drawer-title { font-size: 15px; font-weight: 600; }
.m-drawer-footer { display: flex; gap: 12px; }
.m-drawer-footer .el-button { flex: 1; }
:deep(.m-filter-drawer) { max-height: 80vh; }
:deep(.m-filter-drawer .el-drawer__body) {
  padding: 12px 16px;
  overflow-y: auto;
}
</style>
