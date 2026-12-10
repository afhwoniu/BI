/**
 * 报表设计器的渲染冒烟测试。
 *
 * 接口模块换成空桩以后载入走不到，这里渲染的是「文档还没到」的那一帧：工具栏照常求值，
 * 页面区域等文档到了才出现。模板在这时候抛错的话，浏览器里是打开设计器整页空白。
 * 不依赖 DOM 环境。
 */
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import { createPinia } from 'pinia'
import { ID_INJECTION_KEY, ZINDEX_INJECTION_KEY } from 'element-plus'
import Designer from './Design.vue'

// 接口模块都经过 request；它引入的路由用浏览器 history，这里用不到，整块换掉
vi.mock('@/api/request', () => ({ default: vi.fn(), saveDownload: vi.fn() }))

beforeAll(async () => {
  // 用户状态在建立时读 localStorage
  await vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
})

async function renderDesigner(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/report/design/:id?', component: Designer }]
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

describe('报表设计器渲染', () => {
  it('文档还没载入时就能渲染：工具栏在，撤销和重做还没有可操作的', async () => {
    const { html, errors } = await renderDesigner('/report/design/6')
    expect(errors.map(String)).toEqual([])
    expect(html).toContain('报表设置')
    expect(html).toContain('没有可撤销的操作')
    expect(html).toContain('没有可重做的操作')
    // 文档没到，页面区域和「未保存」标记都不出现
    expect(html).not.toContain('未保存')
    expect(html).not.toContain('添加元素')
  })

  it('没有报表编号也能渲染（不会因为缺参数抛错）', async () => {
    const { errors } = await renderDesigner('/report/design/0')
    expect(errors.map(String)).toEqual([])
  })
})
