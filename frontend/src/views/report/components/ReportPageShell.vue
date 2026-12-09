<script setup lang="ts">
/**
 * 报表的一页：按真实纸张尺寸（毫米）排的页面盒子，带抬头、版心和页脚。
 * 设计器画布和查看页共用：屏幕上看到的位置和打印出来的一致。抬头、页脚在这里渲染，元素由插槽放进版心。
 */
import { computed } from 'vue'
import { mm, pageSizeMm, contentSizeMm, renderTemplate, type ReportLayout, type TemplateVars } from '@/views/report/reportConfig'

const props = defineProps<{
  layout: ReportLayout
  /** 抬头、页脚里各变量的取值 */
  vars: TemplateVars
}>()

const pageStyle = computed(() => {
  const size = pageSizeMm(props.layout)
  return { width: mm(size.width), height: mm(size.height) }
})

const headerStyle = computed(() => {
  const m = props.layout.margins
  return { left: mm(m.left), right: mm(m.right), height: mm(m.top) }
})

const footerStyle = computed(() => {
  const m = props.layout.margins
  return { left: mm(m.left), right: mm(m.right), height: mm(m.bottom) }
})

const contentStyle = computed(() => {
  const m = props.layout.margins
  const size = contentSizeMm(props.layout)
  return { left: mm(m.left), top: mm(m.top), width: mm(size.width), height: mm(size.height) }
})

/** 抬头文字留空时用报表名 */
const title = computed(() => renderTemplate(props.layout.header.text.trim() || '{报表名}', props.vars))
/** 副标题默认带出统计期间；报表没有时间筛选器时这一行不显示 */
const subtitle = computed(() => renderTemplate(props.layout.header.subtitle || '{统计期间}', props.vars))
const footerText = computed(() => renderTemplate(props.layout.footer.text, props.vars))
</script>

<template>
  <div class="report-page" :style="pageStyle">
    <!-- 抬头：占顶部页边距那一条 -->
    <div
      v-if="layout.header.show"
      class="rp-header"
      :class="`is-${layout.header.align}`"
      :style="{ ...headerStyle, fontSize: `${layout.header.fontSize}pt` }"
    >
      <img v-if="layout.header.logo" class="rp-logo" :src="layout.header.logo" alt="" :style="{ height: mm(layout.header.logoHeight) }" />
      <div class="rp-header-text">
        <div class="rp-title">{{ title }}</div>
        <div v-if="subtitle" class="rp-subtitle">{{ subtitle }}</div>
      </div>
    </div>

    <!-- 版心：元素放这里，坐标相对版心左上角 -->
    <div class="rp-content" :style="contentStyle">
      <slot />
    </div>

    <!-- 页脚：占底部页边距那一条。左边自定义说明，中间打印时间，右边页码 -->
    <div
      v-if="layout.footer.show"
      class="rp-footer"
      :style="{ ...footerStyle, fontSize: `${layout.footer.fontSize}pt` }"
    >
      <span class="rp-footer-text">{{ footerText }}</span>
      <span v-if="layout.footer.printTime" class="rp-footer-time">{{ vars.打印时间 }}</span>
      <span v-if="layout.footer.pageNumbers" class="rp-footer-page">第 {{ vars.页码 }} 页 / 共 {{ vars.总页数 }} 页</span>
    </div>
  </div>
</template>

<style scoped>
.report-page {
  position: relative;
  overflow: hidden;
  box-sizing: border-box;
  background: #fff;
  color: #303133;
  font-family: "Microsoft YaHei", "PingFang SC", "Helvetica Neue", Arial, sans-serif;
  /* 表格条纹、抬头底线这些背景色，打印时要印出来 */
  -webkit-print-color-adjust: exact;
  print-color-adjust: exact;
}

.rp-header {
  position: absolute;
  top: 0;
  display: flex;
  align-items: center;
  gap: 3mm;
  border-bottom: 0.5pt solid #303133;
  line-height: 1.25;
}
.rp-header.is-center { justify-content: center; text-align: center; }
.rp-header.is-left { justify-content: flex-start; text-align: left; }
.rp-header.is-right { justify-content: flex-end; text-align: right; }
.rp-logo { flex-shrink: 0; width: auto; object-fit: contain; }
.rp-title {
  font-weight: 600;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.rp-subtitle { margin-top: 1mm; font-size: 9pt; color: #606266; }

.rp-content {
  position: absolute;
}

.rp-footer {
  position: absolute;
  bottom: 0;
  display: flex;
  align-items: center;
  gap: 4mm;
  border-top: 0.5pt solid #dcdfe6;
  color: #606266;
  line-height: 1.2;
}
/* 说明文字占住左边（没有说明时也占位），打印时间和页码靠右 */
.rp-footer-text { flex: 1; min-width: 0; white-space: pre-wrap; }
.rp-footer-time { white-space: nowrap; }
.rp-footer-page { white-space: nowrap; }
</style>
