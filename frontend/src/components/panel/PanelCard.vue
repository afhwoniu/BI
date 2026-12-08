<script setup lang="ts">
/**
 * 面板里的一个图表卡片：标题栏 + 统一渲染器（带图表定义里的样式、排序、小数位等）。
 * 面板预览页、大屏页、面板编辑器都用它——编辑器里看到的就是实际页面的样子。
 *
 * variant：
 *  - card   PC 面板的白色卡片
 *  - screen 大屏的深色边框
 * 图表高度填满卡片，不再按"行数×行高-60"算固定像素（那样小卡片会溢出、大卡片会留白）。
 */
import { computed } from 'vue'
import type { ChartQueryResult } from '@/api/chart'
import ChartRenderer from '@/components/chart/ChartRenderer.vue'

const props = withDefaults(defineProps<{
  title: string
  chartType: string
  result: ChartQueryResult | null
  /** 图表定义 v2（渲染器读取样式、排序等） */
  spec?: any
  /** 必填筛选器没给值：服务端没有查询，显示"请选择" */
  pending?: string[]
  /** 提示（如未绑定的筛选器），显示在标题右侧 */
  hints?: string[]
  variant?: 'card' | 'screen'
  /** 编辑模式：卡片头部是拖动区域 */
  editable?: boolean
  /** 编辑模式下已锁定位置：不再提示可拖动 */
  locked?: boolean
}>(), {
  spec: null,
  pending: () => [],
  hints: () => [],
  variant: 'card',
  editable: false,
  locked: false
})

const emit = defineEmits<{
  (e: 'chart-click', payload: { category: string; seriesName: string; value: any; dataIndex: number }): void
}>()

const dark = computed(() => props.variant === 'screen')
</script>

<template>
  <el-card v-if="variant === 'card'" class="panel-card" :class="{ 'is-editable': editable, 'is-locked': locked }" shadow="never">
    <template #header>
      <div class="panel-card__head">
        <span class="panel-card__title" :title="title">{{ title }}</span>
        <span v-if="pending.length" class="panel-card__pending">请选择：{{ pending.join('、') }}</span>
        <span v-else-if="hints.length" class="panel-card__hint" :title="hints.join('；')">{{ hints[0] }}</span>
      </div>
      <slot name="header-extra" />
    </template>
    <div v-if="pending.length" class="panel-card__pending-box">
      <el-empty :image-size="60" :description="`请选择${pending.join('、')}后再查看`" />
    </div>
    <div v-else class="panel-card__body">
      <ChartRenderer
        :type="chartType"
        :result="result"
        :spec="spec"
        :dark="dark"
        height="100%"
        @chart-click="(p: any) => emit('chart-click', p)"
      />
    </div>
    <slot name="overlay" />
  </el-card>

  <div v-else class="panel-card panel-card--screen" :class="{ 'is-editable': editable, 'is-locked': locked }">
    <div class="panel-card__head screen-head">
      <span class="panel-card__title" :title="title">{{ title }}</span>
      <span v-if="pending.length" class="panel-card__pending">请选择：{{ pending.join('、') }}</span>
      <span v-else-if="hints.length" class="panel-card__hint" :title="hints.join('；')">{{ hints[0] }}</span>
    </div>
    <div v-if="pending.length" class="panel-card__pending-box">
      <el-empty :image-size="60" :description="`请选择${pending.join('、')}后再查看`" />
    </div>
    <div v-else class="panel-card__body">
      <ChartRenderer
        :type="chartType"
        :result="result"
        :spec="spec"
        dark
        height="100%"
        @chart-click="(p: any) => emit('chart-click', p)"
      />
    </div>
    <slot name="overlay" />
  </div>
</template>

<style scoped>
.panel-card {
  height: 100%;
  min-width: 0;
  overflow: hidden;
  position: relative;
  display: flex;
  flex-direction: column;
}
.panel-card :deep(.el-card__header) {
  padding: 8px 12px;
}
.panel-card :deep(.el-card__body) {
  flex: 1;
  min-height: 0;
  padding: 10px;
  display: flex;
  flex-direction: column;
}
.panel-card__head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  min-width: 0;
}
.panel-card__title {
  font-size: 14px;
  font-weight: 600;
  color: #303133;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.panel-card__hint {
  font-size: 11px;
  color: #e6a23c;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.panel-card__pending {
  font-size: 12px;
  color: #e6a23c;
  font-weight: 600;
  white-space: nowrap;
}
.panel-card__pending-box {
  flex: 1;
  min-height: 0;
  display: flex;
  align-items: center;
  justify-content: center;
}
.panel-card__body {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
/* 编辑模式：标题栏是拖动区域，鼠标移上去提示可拖；锁定后不提示。拖动过程中不要选中标题文字 */
.panel-card.is-editable :deep(.el-card__header) {
  cursor: move;
  user-select: none;
}
.panel-card.is-editable.is-locked :deep(.el-card__header) {
  cursor: default;
}

/* 大屏的深色边框卡片 */
.panel-card--screen {
  border: 1px solid rgba(0, 212, 255, 0.2);
  border-radius: 4px;
  background: rgba(0, 40, 80, 0.3);
  padding: 8px;
}
.screen-head {
  margin-bottom: 4px;
}
.screen-head .panel-card__title {
  font-size: 13px;
  font-weight: 500;
  color: #00d4ff;
}
.screen-head .panel-card__hint {
  color: #fac858;
}
.panel-card--screen.is-editable .screen-head {
  cursor: move;
  user-select: none;
}
.panel-card--screen.is-editable.is-locked .screen-head {
  cursor: default;
}
</style>
