<template>
  <div
    class="screen-header"
    :class="[`title-${titleStyle}`, { 'is-light': !dark, 'has-title-filters': filtersInTitle }]"
    :style="{ '--accent': accent }"
  >
    <div class="sh-row">
      <div class="sh-side sh-side--left">
        <i v-if="titleStyle === 'tech'" class="tech-wing"></i>
      </div>

      <div class="sh-title">
        <h1 class="screen-title">{{ title }}</h1>
        <div class="screen-time">{{ timeText }}</div>
      </div>

      <div class="sh-side sh-side--right">
        <i v-if="titleStyle === 'tech'" class="tech-wing"></i>
        <!-- 筛选栏在标题栏右侧：控件窄一些、只留"重置"（取值一变就自动重新取数）。
             双击不冒泡：大屏页面双击是切换全屏，在日期框里双击选字不该触发 -->
        <div v-if="filtersInTitle" class="sh-filters" @dblclick.stop>
          <ParamFilterBar
            :roles="filterRoles"
            :model-value="filterValues"
            compact
            :dark="dark"
            :accent="accent"
            :token="token"
            :access-password="accessPassword"
            @update:model-value="(v) => emit('update:filterValues', v)"
            @apply="emit('apply')"
          >
            <el-button size="small" link type="primary" @click="emit('reset')">重置</el-button>
          </ParamFilterBar>
        </div>
      </div>
    </div>

    <!-- 筛选栏在标题下方单独一行：筛选器多、标题栏右侧放不下时用 -->
    <div v-if="filtersBelow" class="sh-filters sh-filters--below" @dblclick.stop>
      <ParamFilterBar
        :roles="filterRoles"
        :model-value="filterValues"
        :dark="dark"
        :accent="accent"
        :token="token"
        :access-password="accessPassword"
        @update:model-value="(v) => emit('update:filterValues', v)"
        @apply="emit('apply')"
      >
        <el-button type="primary" size="small" :icon="RefreshRight" @click="emit('apply')">查询</el-button>
        <el-button size="small" link type="primary" @click="emit('reset')">重置</el-button>
      </ParamFilterBar>
    </div>
  </div>
</template>

<script setup lang="ts">
/**
 * 大屏页面的标题栏：标题 + 时间 + 筛选控件。大屏展示页和面板设计器的大屏画布共用，
 * 保证设计器里看到的就是实际页面上的样子。
 * 筛选栏位置三种（面板设置里选）：
 *  - title：标题栏右侧，不占额外高度（标题两侧的装饰线缩短，给筛选控件让地方）；
 *  - below：标题下方单独一行，筛选器多、右侧放不下时用；
 *  - none：不显示（只按默认值或地址参数取数）。
 * 取值状态由使用方持有（展示页在面板查看器里、设计器在页面里），这里只负责画和转发。
 */
import { computed } from 'vue'
import { RefreshRight } from '@element-plus/icons-vue'
import type { FilterRole } from '@/api/panel'
import type { ScreenFilterPosition } from '@/components/panel/panelConfig'
import ParamFilterBar from '@/components/params/ParamFilterBar.vue'
import { renderedFilterRoles } from '@/utils/filterControls'

const props = withDefaults(defineProps<{
  title: string
  timeText: string
  titleStyle: 'simple' | 'tech' | 'center'
  accent: string
  dark: boolean
  /** 筛选栏位置 */
  filterPosition?: ScreenFilterPosition
  /** 面板的筛选器（没有筛选器就不画筛选栏） */
  filterRoles?: FilterRole[]
  filterValues?: Record<string, any>
  /** 匿名访问（发布令牌）：筛选控件的下拉选项走门户接口 */
  token?: string
  accessPassword?: string
}>(), {
  filterPosition: 'title',
  filterRoles: () => [],
  filterValues: () => ({}),
  token: '',
  accessPassword: ''
})

const emit = defineEmits<{
  (e: 'update:filterValues', value: Record<string, any>): void
  /** 取值变了，按新取值重新取数 */
  (e: 'apply'): void
  /** 清空取值（使用方决定要不要回到默认值） */
  (e: 'reset'): void
}>()

// 引用已被删除/停用的条目不画控件；全都不用画时等同于没有筛选器
const hasFilters = computed(() => renderedFilterRoles(props.filterRoles).length > 0)
const filtersInTitle = computed(() => hasFilters.value && props.filterPosition === 'title')
const filtersBelow = computed(() => hasFilters.value && props.filterPosition === 'below')
</script>

<style scoped lang="scss">
.screen-header {
  flex-shrink: 0;
  padding: 6px 16px 10px;
  // 一行三块：左侧留白 / 标题 / 右侧（筛选控件靠最右）；两侧等宽，标题始终居中
  .sh-row {
    display: grid;
    grid-template-columns: minmax(0, 1fr) auto minmax(0, 1fr);
    align-items: center;
    gap: 20px;
  }
  .sh-title { text-align: center; }
  .screen-title {
    margin: 0; color: var(--accent, #00d4ff);
    font-size: 28px; font-weight: 700; letter-spacing: 4px;
  }
  .screen-time { font-size: 13px; color: rgba(203, 213, 225, 0.65); margin-top: 4px; }

  .sh-side { display: flex; align-items: center; min-width: 0; }
  .sh-side--left { justify-content: flex-end; }
  .sh-side--right { justify-content: flex-start; }

  // 科技装饰标题栏：标题两侧的装饰线
  .tech-wing {
    display: block; flex-shrink: 0;
    width: min(360px, 100%);
    height: 2px;
    background: linear-gradient(90deg, transparent, var(--accent, #00d4ff));
  }
  .sh-side--right .tech-wing { background: linear-gradient(90deg, var(--accent, #00d4ff), transparent); }
  // 筛选控件进了标题行：装饰线缩短，给控件让地方
  &.has-title-filters .tech-wing { width: 120px; max-width: 100%; }

  // 居中大标题横幅
  &.title-center {
    border-bottom: 1px solid color-mix(in srgb, var(--accent, #00d4ff) 35%, transparent);
    margin-bottom: 6px;
    .screen-title { font-size: 32px; letter-spacing: 6px; }
  }

  // 浅色大屏
  &.is-light {
    .screen-title { color: #1e293b; }
    .screen-time { color: #64748b; }
  }
}

.sh-filters {
  display: flex; align-items: center;
  min-width: 0;
  margin-left: auto;           // 在右侧区域里靠最右
  // 放不下就在这个区域里折行（标题栏随之变高），不会压到标题上
  :deep(.param-filter-bar) { flex-wrap: wrap; justify-content: flex-end; row-gap: 8px; }
}
.sh-filters--below {
  margin-left: 0;
  padding-top: 8px;
  justify-content: center;
  :deep(.param-filter-bar) { justify-content: center; }
}
</style>
