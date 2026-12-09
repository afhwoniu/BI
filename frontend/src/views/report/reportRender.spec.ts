/**
 * 报表页面的渲染冒烟测试。
 *
 * 报表的渲染数据来自接口（类型检查管不到里面的形状），模板最容易在数据还没到位或者旧报表的
 * 各种缺字段上抛错，在浏览器里的表现是整页空白。这里用服务端渲染把查看页、页面外壳和四种元素的模板
 * 完整求值一遍；不依赖 DOM 环境。
 */
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createPinia } from 'pinia'
import { ID_INJECTION_KEY, ZINDEX_INJECTION_KEY } from 'element-plus'
import ReportDocument from './components/ReportDocument.vue'
import ReportPageShell from './components/ReportPageShell.vue'
import { parseReportLayout, pageVars, DEFAULT_LAYOUT } from './reportConfig'
import type { ReportRenderData } from '@/api/report'
import type { FilterRole } from '@/api/panel'

// 接口模块都经过 request；它引入的路由用浏览器 history，这里用不到，整块换掉
vi.mock('@/api/request', () => ({ default: vi.fn(), saveDownload: vi.fn() }))

beforeAll(async () => {
  await vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
})

async function render(component: any, props: Record<string, any>) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/:pathMatch(.*)*', component: { render: () => null } }]
  })
  await router.push('/report/view/1')
  const app = createSSRApp({ render: () => h(component, props) })
  app.use(router)
  app.use(createPinia())
  app.provide(ID_INJECTION_KEY, { prefix: 1024, current: 0 })
  app.provide(ZINDEX_INJECTION_KEY, { current: 0 })
  const errors: unknown[] = []
  app.config.errorHandler = (e) => { errors.push(e) }
  // 服务端渲染下用不到的浏览器能力会有提示，这里只关心有没有抛错
  app.config.warnHandler = () => {}
  const html = await renderToString(app)
  return { html, errors }
}

const timeRole: FilterRole = { id: 'fr_time', label: '统计期间', role: 'custom', type: 'daterange', options: [] }

/** 一份两页的报表：新旧两种坐标写法都有，四种元素都有，还带着不完整的旧数据 */
const report: ReportRenderData = {
  id: 7,
  name: '门诊月报',
  reportType: 'report',
  configJson: JSON.stringify({
    version: 2,
    filterRoles: [timeRole],
    layout: { paper: 'A4', header: { text: '{报表名}（{机构名}）', orgName: '县医院', logo: 'data:image/png;base64,AAAA' }, footer: { text: '制表：信息科', printTime: true } }
  }),
  pages: [
    {
      id: 1, title: '概况', sortOrder: 0, configJson: '{}',
      items: [
        { id: 11, itemType: 'chart', chartId: 5, chartType: 'table', layoutJson: '{"unit":"mm","x":10,"y":20,"width":120,"height":70}', styleJson: '{"borderWidth":0.5,"background":"#fff"}', sortOrder: 0 },
        { id: 12, itemType: 'text', textContent: '<p>说明文字</p>', layoutJson: '{"x":50,"y":100,"width":300,"height":100}', styleJson: '{}', sortOrder: 1 },
        { id: 13, itemType: 'image', imageUrl: '/a.png', layoutJson: '{}', styleJson: '{写坏的', sortOrder: 2 },
        { id: 14, itemType: 'chart', layoutJson: '{}', styleJson: '{}', sortOrder: 3 }
      ]
    },
    {
      id: 2, title: '明细', sortOrder: 1, configJson: '{}',
      items: [
        {
          id: 21, itemType: 'panel', panelId: 9, layoutJson: '{"unit":"mm","x":0,"y":0,"width":180,"height":200}', styleJson: '{}', sortOrder: 0,
          panel: {
            id: 9, name: '门诊面板', panelType: 'pc_dashboard', configJson: '{}',
            items: [{ id: 91, chartId: 8, chartName: '科室人次', chartType: 'table', layoutJson: '{"x":0,"y":0,"w":12,"h":12}', sortOrder: 0 }]
          }
        }
      ]
    }
  ]
}

describe('报表页面外壳', () => {
  it('抬头带出变量，页脚有说明、打印时间和页码', async () => {
    const layout = parseReportLayout(report.configJson)
    const { html, errors } = await render(ReportPageShell, {
      layout,
      vars: pageVars({ reportName: '门诊月报', layout, pageNumber: 2, pageCount: 3, period: '2025-02-01 至 2025-02-28', now: new Date(2025, 2, 5, 9, 7) })
    })
    expect(errors.map(String)).toEqual([])
    expect(html).toContain('门诊月报（县医院）')
    expect(html).toContain('src="data:image/png;base64,AAAA"')
    expect(html).toContain('制表：信息科')
    expect(html).toContain('2025-03-05 09:07')
    expect(html).toContain('第 2 页 / 共 3 页')
    expect(html).toContain('width:210mm')
    expect(html).toContain('height:297mm')
  })

  it('关掉抬头页脚就不渲染那两条；横向 A3 的纸张尺寸跟着换', async () => {
    const layout = parseReportLayout(JSON.stringify({ layout: { paper: 'A3', orientation: 'landscape', header: { show: false }, footer: { show: false } } }))
    const { html, errors } = await render(ReportPageShell, { layout, vars: pageVars({ reportName: '月报', layout, pageNumber: 1, pageCount: 1, period: '' }) })
    expect(errors.map(String)).toEqual([])
    expect(html).not.toContain('rp-header')
    expect(html).not.toContain('rp-footer')
    expect(html).toContain('width:420mm')
    expect(html).toContain('height:297mm')
  })
})

describe('整份报表', () => {
  it('新旧坐标、四种元素、缺字段的旧数据都能渲染，不抛错', async () => {
    const { html, errors } = await render(ReportDocument, {
      report,
      filterRoles: [timeRole],
      filterValues: { fr_time: ['2025-02-01', '2025-02-28'] }
    })
    expect(errors.map(String)).toEqual([])
    // 抬头：报表名 + 统计期间；两页的页码
    expect(html).toContain('门诊月报（县医院）')
    expect((html.match(/2025-02-01 至 2025-02-28/g) || []).length).toBeGreaterThanOrEqual(2)
    expect(html).toContain('第 1 页 / 共 2 页')
    expect(html).toContain('第 2 页 / 共 2 页')
    // 元素：位置是毫米，旧像素坐标已经换算
    expect(html).toContain('left:10mm')
    expect(html).toContain('top:20mm')
    expect((html.match(/class="report-element"/g) || []).length).toBe(5)
    expect(html).toContain('chart-renderer')
    expect(html).toContain('说明文字')
    expect(html).toContain('src="/a.png"')
    // 第二页的面板引用（服务端渲染不取数，面板区域是空的，但元素框在）
    expect(html).toContain('is-panel')
    // 写坏的样式按默认值处理
    expect(html).not.toContain('undefined')
    expect(html).not.toContain('NaN')
  })

  it('没有页面的报表给出提示；没有筛选器时抬头不显示统计期间', async () => {
    const empty: ReportRenderData = { ...report, configJson: '{}', pages: [] }
    const { html, errors } = await render(ReportDocument, { report: empty })
    expect(errors.map(String)).toEqual([])
    expect(html).toContain('这份报表还没有页面')
    const single: ReportRenderData = { ...report, pages: [report.pages[0]!], configJson: '{}' }
    const one = await render(ReportDocument, { report: single })
    expect(one.errors.map(String)).toEqual([])
    expect(one.html).toContain(DEFAULT_LAYOUT.header.fontSize + 'pt')
    expect(one.html).not.toContain('至')
  })
})
