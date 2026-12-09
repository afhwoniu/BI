/**
 * 多端方案阶段6：报表打印。把页面规则和打印样式注入到文档里（@page 规则不能写在 scoped 样式里），
 * 组件卸载时移除。查看页和门户报表页用；以 Chrome / Edge 为准。
 */
import { onBeforeUnmount, watch, type Ref } from 'vue'
import { pageRuleCss, type ReportLayout } from '@/views/report/reportConfig'

const STYLE_ID = 'report-print-style'

/**
 * 只打印 .report-print-area 里的内容：工具栏、导航等页面上的其它东西一律隐藏。
 * 页面盒子自己带着页边距，一张纸一页，页与页之间强制分页。
 */
const PRINT_CSS = `@media print {
  html, body { margin: 0 !important; padding: 0 !important; background: #fff !important; }
  body * { visibility: hidden !important; }
  .report-print-area, .report-print-area * { visibility: visible !important; }
  .report-print-area {
    position: absolute !important;
    left: 0 !important;
    top: 0 !important;
    width: 100% !important;
    margin: 0 !important;
    padding: 0 !important;
  }
  .report-document-page { break-after: page; page-break-after: always; }
  .report-document-page:last-child { break-after: auto; page-break-after: auto; }
  .no-print { display: none !important; }
}`

let styleEl: HTMLStyleElement | null = null
let users = 0

function apply(layout: ReportLayout | undefined) {
  if (typeof document === 'undefined' || !layout) return
  if (!styleEl) {
    styleEl = document.createElement('style')
    styleEl.id = STYLE_ID
    document.head.appendChild(styleEl)
  }
  styleEl.textContent = `${pageRuleCss(layout)}\n${PRINT_CSS}`
}

/** layout 变化（换了纸张、方向）时样式跟着换 */
export function useReportPrint(layout: Ref<ReportLayout | undefined>) {
  watch(layout, value => apply(value), { immediate: true })
  users += 1
  onBeforeUnmount(() => {
    users -= 1
    if (users <= 0) {
      styleEl?.remove()
      styleEl = null
      users = 0
    }
  })
}
