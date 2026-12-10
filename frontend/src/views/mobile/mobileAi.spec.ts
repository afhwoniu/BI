/**
 * 手机端智能分析页：选业务数据源、整理问数结果两段逻辑的单元测试，外加页面渲染冒烟。
 *
 * 这一页以前把数据源写死成 1 号（恰好是 BI 自己的管理库），又把返回值多拆了一层，
 * 成功也显示成「分析失败」。这里把这两处钉住。
 */
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import MobileAi from './MobileAi.vue'
import pageSource from './MobileAi.vue?raw'
import { NO_DATASOURCE_HINT, pickDefaultDatasource, toAssistantMessage } from './mobileAi'

// 接口模块都经过 request；它引入的路由用浏览器 history，这里用不到，整块换掉
vi.mock('@/api/request', () => ({ default: vi.fn(), saveDownload: vi.fn() }))

const options = (ids: number[], defaultDatasourceId: number | null = null) => ({
  datasources: ids.map(id => ({ id, name: `数据源${id}`, type: 'MySQL' })),
  defaultDatasourceId
})

describe('选问数用的业务数据源', () => {
  it('配置了默认数据源且它还在可选列表里：用它', () => {
    expect(pickDefaultDatasource(options([3, 2], 2))).toBe(2)
  })

  it('没有配置默认数据源：取第一个', () => {
    expect(pickDefaultDatasource(options([3, 2]))).toBe(3)
  })

  it('配置的默认数据源已经被删掉：退回第一个，不会带着一个不存在的编号去问', () => {
    expect(pickDefaultDatasource(options([3, 2], 1))).toBe(3)
  })

  it('一个业务数据源都没有：返回 null，由页面提示', () => {
    expect(pickDefaultDatasource(options([]))).toBeNull()
    expect(pickDefaultDatasource(null)).toBeNull()
    expect(pickDefaultDatasource(undefined)).toBeNull()
    expect(pickDefaultDatasource({ datasources: null, defaultDatasourceId: 3 })).toBeNull()
  })
})

describe('整理问数结果', () => {
  it('成功且有数据行：带上回答和图表数据', () => {
    const rows = [{ name: '内科', value: 12 }]
    const msg = toAssistantMessage({
      code: 0,
      message: '操作成功',
      data: { answer: '内科 12 人次', data: rows, chartType: 'bar', chartConfig: { xField: 'name', yField: 'value' } }
    })
    expect(msg).toEqual({
      role: 'assistant', content: '内科 12 人次', chartData: rows, chartType: 'bar', chartConfig: { xField: 'name', yField: 'value' }
    })
  })

  it('成功但没有数据行：只显示回答', () => {
    expect(toAssistantMessage({ code: 0, message: '操作成功', data: { answer: '没有查到数据', data: [] } }))
      .toEqual({ role: 'assistant', content: '没有查到数据' })
    expect(toAssistantMessage({ code: 0, message: '操作成功', data: {} }).content).toBe('分析完成')
  })

  it('失败：原样显示服务端给的原因', () => {
    expect(toAssistantMessage({ code: 1, message: '数据源不存在', data: null }).content).toBe('数据源不存在')
    expect(toAssistantMessage({ code: 500, message: '', data: null }).content).toBe('分析失败')
    expect(toAssistantMessage(null).content).toBe('分析失败')
    expect(toAssistantMessage(undefined).content).toBe('分析失败')
  })
})

describe('手机端智能分析页', () => {
  beforeAll(async () => {
    await vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
  })

  it('数据源还没加载出来时就能渲染，不抛错', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/m/ai', component: MobileAi }]
    })
    await router.push('/m/ai')
    const app = createSSRApp({ render: () => h(RouterView) })
    app.use(router)
    const errors: unknown[] = []
    app.config.errorHandler = (e) => { errors.push(e) }
    app.config.warnHandler = () => {}
    const html = await renderToString(app)

    expect(errors).toEqual([])
    expect(html).toContain('智能分析')
    // 「没有数据源」的提示要等加载完才出现，刚打开时不能先闪一下
    expect(html).not.toContain(NO_DATASOURCE_HINT)
  })

  it('页面源码里没有写死的数据源编号，判断结果用的是最外层的 code', () => {
    // 以前是 datasourceId: 1——1 号正是 BI 自己的管理库
    expect(pageSource).not.toMatch(/datasourceId:\s*\d/)
    // 以前判断的是 res.data.code，成功也被当成失败
    expect(pageSource).not.toContain('res.data.code')
    expect(pageSource).toContain('toAssistantMessage(res)')
  })
})
