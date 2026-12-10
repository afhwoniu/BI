/**
 * 设计器的渲染冒烟测试。
 *
 * 图表定义加载之前的那一帧最容易出错：模板读到还不存在的节点（spec 是 any，类型检查查不出来），
 * 在浏览器里的表现是打开设计器整页空白。这里用服务端渲染把模板完整求值一遍——
 * v-show 的面板照常求值、与浏览器一致；不依赖 DOM 环境。
 */
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import { createPinia } from 'pinia'
import { ID_INJECTION_KEY, ZINDEX_INJECTION_KEY } from 'element-plus'
import Designer from './index.vue'
// 源码原文：用来检查「按编号打开图表」的几行顺序（见文件末尾的说明）
import designerSource from './index.vue?raw'

// 接口模块都经过 request；它引入的路由用浏览器 history，这里用不到，整块换掉
vi.mock('@/api/request', () => ({ default: vi.fn(), saveDownload: vi.fn() }))

beforeAll(async () => {
  // 用户状态和分栏布局在建立时读 localStorage
  await vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
})

async function renderDesigner(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/chart/design/:id?', component: Designer }]
  })
  await router.push(path)
  const app = createSSRApp({ render: () => h(RouterView) })
  app.use(router)
  app.use(createPinia())
  // Element Plus 的弹窗在服务端渲染时要求有这两个 provider（它的文档里给的写法）
  app.provide(ID_INJECTION_KEY, { prefix: 1024, current: 0 })
  app.provide(ZINDEX_INJECTION_KEY, { current: 0 })
  const errors: unknown[] = []
  app.config.errorHandler = (e) => { errors.push(e) }
  // 服务端渲染下用不到的浏览器能力会有提示，这里只关心有没有抛错
  app.config.warnHandler = () => {}
  const html = await renderToString(app)
  return { html, errors }
}

describe('图表设计器渲染', () => {
  it('打开已有图表：定义还没加载时就能渲染，不抛错', async () => {
    const { html, errors } = await renderDesigner('/chart/design/96')
    expect(errors.map(String)).toEqual([])
    // 没有表格配置节点时不出现表格面板；此时画的是空定义的柱图
    expect(html).not.toContain('表格形态')
    expect(html).toContain('度量')
  })

  it('新建图表：同样能渲染', async () => {
    const { html, errors } = await renderDesigner('/chart/design')
    expect(errors.map(String)).toEqual([])
    expect(html).toContain('度量')
  })
})

describe('按编号打开已有图表', () => {
  // 载入在挂载以后才发生，服务端渲染走不到；这里直接检查源码里的顺序。
  // 出过的问题：打开函数先把编号清空、载入后没记回来，结果改已有的图再保存会被存成一张新图。
  const source = designerSource.slice(designerSource.indexOf('async function openChart('), designerSource.indexOf('async function loadDatasets('))

  it('先把编号记上，再去载入图表', () => {
    expect(source).toMatch(/chartId\.value = id > 0 \? id : null/)
    expect(source.indexOf('chartId.value = id > 0')).toBeLessThan(source.indexOf('await loadChart(id)'))
  })

  it('图表不存在时退回空白的新建状态，不留一个没有对应图表的编号', () => {
    expect(source).toMatch(/await loadChart\(id\)\)\) chartId\.value = null/)
  })
})
