<script setup lang="ts">
/**
 * 面板里的一个图表卡片：标题栏 + 统一渲染器（带图表定义里的样式、排序、小数位等）。
 * 面板编辑器、电脑预览页、大屏页、手机页、门户都用它。
 *
 * variant：
 *  - card   常规卡片（支持浅色和深色）
 *  - screen 大屏卡片（支持 tech / plain / glow 三种边框样式，深浅色均可）
 */
import { computed } from 'vue'
import { Download } from '@element-plus/icons-vue'
import type { ChartQueryResult, TableExportFormat } from '@/api/chart'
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
  /** 深浅色（不传时大屏默认深色、其余浅色） */
  dark?: boolean
  /** 面板配色色板（图表手动配色优先） */
  palette?: string[] | null
  /** 强调色（用于大屏标题与科技边框） */
  accent?: string
  /** 大屏卡片样式：tech 科技框 / plain 简洁 / glow 微光 */
  cardStyle?: 'tech' | 'plain' | 'glow'
  /** ECharts 清晰度倍率（大屏放大时防发虚） */
  pixelRatio?: number
  /** 编辑模式：卡片头部是拖动区域 */
  editable?: boolean
  /** 编辑模式下已锁定位置：不再提示可拖动 */
  locked?: boolean
  /** 图表的 id：导出表格用 */
  chartId?: number | null
  /** 表格卡片右上角显示「导出 Excel / CSV」（仅已保存的表格图表） */
  exportable?: boolean
}>(), {
  spec: null,
  pending: () => [],
  hints: () => [],
  variant: 'card',
  dark: undefined,
  palette: null,
  accent: '#00d4ff',
  cardStyle: 'tech',
  pixelRatio: 0,
  editable: false,
  locked: false,
  chartId: null,
  exportable: false
})

const emit = defineEmits<{
  (e: 'chart-click', payload: { category: string; seriesName: string; value: any; dataIndex: number }): void
  /** 导出表格：由 PanelViewer 带上当前的筛选、联动条件去调导出接口 */
  (e: 'export', format: TableExportFormat, title: string): void
}>()

const isDark = computed(() => (props.dark !== undefined ? props.dark : props.variant === 'screen'))
const cardVars = computed(() => ({ '--accent': props.accent || '#00d4ff' }))
// 导出按已保存的图表查询：还没保存的图表没有 id；必填筛选器没给值时没有数据可导出
const canExport = computed(() =>
  props.exportable && props.chartType === 'table' && !!props.chartId && !!props.result?.table && props.pending.length === 0
)
const onExportCommand = (format: string) => emit('export', format as TableExportFormat, props.title)
</script>

<template>
  <el-card
    v-if="variant === 'card'"
    class="panel-card"
    :class="{ 'is-editable': editable, 'is-locked': locked, 'is-dark': isDark }"
    :style="cardVars"
    shadow="never"
  >
    <template #header>
      <div class="panel-card__head">
        <span class="panel-card__title" :title="title">{{ title }}</span>
        <span v-if="pending.length" class="panel-card__pending">请选择：{{ pending.join('、') }}</span>
        <span v-else-if="hints.length" class="panel-card__hint" :title="hints.join('；')">{{ hints[0] }}</span>
        <!-- 导出入口放在标题行最右；阻止冒泡，编辑模式下头部是拖动区域 -->
        <span v-if="canExport" class="panel-card__export" @click.stop>
          <el-dropdown trigger="click" @command="onExportCommand">
            <el-button link size="small" :icon="Download" class="panel-card__export-btn" title="导出当前看到的表格（Excel / CSV）">导出</el-button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item command="xlsx">导出 Excel</el-dropdown-item>
                <el-dropdown-item command="csv">导出 CSV</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
        </span>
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
        :dark="isDark"
        :palette="palette"
        :pixel-ratio="pixelRatio"
        height="100%"
        @chart-click="(p: any) => emit('chart-click', p)"
      />
    </div>
    <slot name="overlay" />
  </el-card>

  <div
    v-else
    class="panel-card panel-card--screen"
    :class="[`style-${cardStyle}`, { 'is-editable': editable, 'is-locked': locked, 'is-light': !isDark }]"
    :style="cardVars"
  >
    <div class="panel-card__head screen-head">
      <span class="panel-card__title" :title="title">{{ title }}</span>
      <span v-if="pending.length" class="panel-card__pending">请选择：{{ pending.join('、') }}</span>
      <span v-else-if="hints.length" class="panel-card__hint" :title="hints.join('；')">{{ hints[0] }}</span>
      <span v-if="canExport" class="panel-card__export" @click.stop>
        <el-dropdown trigger="click" @command="onExportCommand">
          <el-button link size="small" :icon="Download" class="panel-card__export-btn" title="导出当前看到的表格（Excel / CSV）">导出</el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item command="xlsx">导出 Excel</el-dropdown-item>
              <el-dropdown-item command="csv">导出 CSV</el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </span>
    </div>
    <div v-if="pending.length" class="panel-card__pending-box">
      <el-empty :image-size="60" :description="`请选择${pending.join('、')}后再查看`" />
    </div>
    <div v-else class="panel-card__body">
      <ChartRenderer
        :type="chartType"
        :result="result"
        :spec="spec"
        :dark="isDark"
        :palette="palette"
        :pixel-ratio="pixelRatio"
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
.panel-card.is-dark {
  background: #1e293b;
  border-color: #334155;
  color: #e2e8f0;
}
.panel-card.is-dark :deep(.el-card__header) {
  border-bottom-color: #334155;
}
.panel-card.is-dark .panel-card__title {
  color: #f1f5f9;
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
/* 导出入口：在标题行最右（auto 外边距吸收剩余宽度，提示文字仍挨着标题），颜色跟着卡片主题走 */
.panel-card__export {
  flex-shrink: 0;
  margin-left: auto;
  line-height: 1;
}
.panel-card__export-btn {
  color: #909399;
}
.panel-card__export-btn:hover {
  color: #409eff;
}
.panel-card.is-dark .panel-card__export-btn,
.panel-card--screen .panel-card__export-btn {
  color: #cbd5e1;
}
.panel-card--screen.is-light .panel-card__export-btn {
  color: #909399;
}
.panel-card__body {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
.panel-card.is-editable :deep(.el-card__header) {
  cursor: move;
  user-select: none;
}
.panel-card.is-editable.is-locked :deep(.el-card__header) {
  cursor: default;
}

/* 大屏卡片（支持 tech / plain / glow 三种样式，及浅色大屏） */
.panel-card--screen {
  border-radius: 6px;
  padding: 10px;
  box-sizing: border-box;
}
.panel-card--screen.style-tech {
  border: 1px solid color-mix(in srgb, var(--accent) 32%, transparent);
  background: rgba(8, 28, 56, 0.52);
  box-shadow: inset 0 0 18px color-mix(in srgb, var(--accent) 10%, transparent);
}
.panel-card--screen.style-plain {
  border: 1px solid rgba(148, 163, 184, 0.22);
  background: rgba(15, 23, 42, 0.65);
}
.panel-card--screen.style-glow {
  border: 1px solid color-mix(in srgb, var(--accent) 55%, transparent);
  background: linear-gradient(180deg, rgba(12, 34, 68, 0.72) 0%, rgba(6, 18, 40, 0.78) 100%);
  box-shadow: 0 0 16px color-mix(in srgb, var(--accent) 18%, transparent), inset 0 1px 0 color-mix(in srgb, var(--accent) 35%, transparent);
}
.panel-card--screen.is-light {
  background: #fff;
  border: 1px solid #e4e7ed;
  box-shadow: 0 1px 4px rgba(0, 0, 0, 0.05);
}
.screen-head {
  margin-bottom: 6px;
}
.screen-head .panel-card__title {
  font-size: 14px;
  font-weight: 600;
  color: var(--accent);
}
.panel-card--screen.is-light .screen-head .panel-card__title {
  color: #303133;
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
