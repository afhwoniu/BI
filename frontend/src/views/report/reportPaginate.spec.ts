/**
 * 长表格自动跨页（体验优化 R1）：
 * 分段怎么算、整份报表的页面计划怎么排，以及查看页把续页画出来的样子。
 */
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createPinia } from 'pinia'
import { ID_INJECTION_KEY, ZINDEX_INJECTION_KEY } from 'element-plus'
import ReportDocument from './components/ReportDocument.vue'
import {
  DEFAULT_TABLE_ROW_HEIGHT, PAGE_SAFETY_MM, contentSizeMm, describeDesignItem, describeItem, itemInnerHeightMm,
  paginateTable, parseReportLayout, parseTablePagination, planReportPages, withTablePagination,
  type ReportLayout, type TablePaginationInput
} from './reportConfig'

type RenderItem = Parameters<typeof describeItem>[0]

/** A4 纵向：版心 180 × 257 毫米 */
const layout: ReportLayout = parseReportLayout(JSON.stringify({ layout: { paper: 'A4', orientation: 'portrait' } }))
const A4_HEIGHT = contentSizeMm(layout).height

/** 一个表格元素：位置 (10, 20)，120 × 70 毫米，细边框、内边距 2 毫米 */
function item(extra: Partial<RenderItem> = {}): RenderItem {
  return {
    id: 11, itemType: 'chart', chartId: 5, chartType: 'table', sortOrder: 0,
    layoutJson: '{"unit":"mm","x":10,"y":20,"width":120,"height":70}',
    styleJson: '{"borderWidth":0.5,"padding":2}', configJson: '{}',
    ...extra
  }
}
const itemStyle = () => describeItem(item(), layout).style

describe('自动跨页的设置（存元素配置的 autoPaginate）', () => {
  it('默认关、行高 8 毫米；写坏的按默认值，行高夹在 5—20 之间', () => {
    expect(parseTablePagination(undefined)).toEqual({ enabled: false, rowHeight: DEFAULT_TABLE_ROW_HEIGHT })
    expect(parseTablePagination('{"bindings":{}}')).toEqual({ enabled: false, rowHeight: 8 })
    expect(parseTablePagination('{写坏的')).toEqual({ enabled: false, rowHeight: 8 })
    expect(parseTablePagination(JSON.stringify({ autoPaginate: { enabled: true, rowHeight: 6.5 } }))).toEqual({ enabled: true, rowHeight: 6.5 })
    expect(parseTablePagination(JSON.stringify({ autoPaginate: { enabled: true } }))).toEqual({ enabled: true, rowHeight: 8 })
    expect(parseTablePagination(JSON.stringify({ autoPaginate: { enabled: true, rowHeight: 99 } }))).toEqual({ enabled: true, rowHeight: 20 })
    expect(parseTablePagination(JSON.stringify({ autoPaginate: { enabled: true, rowHeight: 1 } }))).toEqual({ enabled: true, rowHeight: 5 })
  })

  it('改设置时不动原来的配置，别的键原样保留；关着时不留这个键', () => {
    const config = { bindings: { fr_time: 'charge_time' } }
    const on = withTablePagination(config, { enabled: true, rowHeight: 7.34 })
    expect(on).toEqual({ bindings: { fr_time: 'charge_time' }, autoPaginate: { enabled: true, rowHeight: 7.3 } })
    expect(config).toEqual({ bindings: { fr_time: 'charge_time' } })
    expect(withTablePagination({ ...on }, { enabled: false, rowHeight: 7.3 })).toEqual({ bindings: { fr_time: 'charge_time' } })
  })

  it('元素框里放内容的高度：去掉上下内边距和边框线', () => {
    expect(itemInnerHeightMm(70, itemStyle())).toBeCloseTo(70 - 4 - 0.5 * (25.4 / 72) * 2, 5)
    expect(itemInnerHeightMm(3, itemStyle())).toBe(0)
    // describeItem 里带的就是这个高度
    const described = describeItem(item({ configJson: JSON.stringify({ autoPaginate: { enabled: true } }) }), layout)
    expect(described.isTable).toBe(true)
    expect(described.innerHeight).toBeCloseTo(65.65, 2)
    // 框自己占掉的高度（续页上还要带着）：上下内边距 + 上下边框线
    expect(described.frameExtra).toBeCloseTo(4 + 0.5 * (25.4 / 72) * 2, 5)
    expect(described.innerHeight + described.frameExtra).toBeCloseTo(70, 5)
    expect(described.pagination).toEqual({ enabled: true, rowHeight: 8 })
    expect(describeItem(item({ itemType: 'text', chartType: 'bar' }), layout).isTable).toBe(false)
  })
})

describe('paginateTable：一张表怎么分段', () => {
  // 行高 8 毫米、一层表头：A4 纵向的续页每页放 (257 − 1 − 8) / 8 = 31 行
  const base = { contentHeight: A4_HEIGHT, rowHeight: 8, headerRows: 1 }

  it('框里放得下：只有原页这一段，没有续页', () => {
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 5 })).toEqual({ segments: [{ start: 0, end: 5, page: 0 }], rowsPerPage: 31 })
  })

  it('框里放前几行，其余的按整页切开；每段的行数 = 每页放得下的行数', () => {
    // 框里放内容的高度 66 毫米：(66 − 8) / 8 = 7 行；剩 93 行 = 3 页 × 31 行
    const plan = paginateTable({ ...base, frameHeight: 66, totalRows: 100 })
    expect(plan.rowsPerPage).toBe(31)
    expect(plan.segments).toEqual([
      { start: 0, end: 7, page: 0 },
      { start: 7, end: 38, page: 1 },
      { start: 38, end: 69, page: 2 },
      { start: 69, end: 100, page: 3 }
    ])
  })

  it('最后一页只剩合计一行时，从前一页挪一行过来', () => {
    const plan = paginateTable({ ...base, frameHeight: 66, totalRows: 101, footerRows: 1 })
    expect(plan.segments.slice(1)).toEqual([
      { start: 7, end: 38, page: 1 },
      { start: 38, end: 69, page: 2 },
      { start: 69, end: 99, page: 3 },
      { start: 99, end: 101, page: 4 }
    ])
  })

  it('合计行前面那一页挪了就空了的不挪', () => {
    // 原页的框里只放得下 1 行，剩下的一行就是合计：不动
    const plan = paginateTable({ ...base, frameHeight: 16, totalRows: 2, footerRows: 1 })
    expect(plan.segments).toEqual([{ start: 0, end: 1, page: 0 }, { start: 1, end: 2, page: 1 }])
  })

  it('框里一行都放不下：原页只有表头，数据全部到续页', () => {
    const plan = paginateTable({ ...base, frameHeight: 5, totalRows: 3 })
    expect(plan.segments).toEqual([{ start: 0, end: 0, page: 0 }, { start: 0, end: 3, page: 1 }])
  })

  it('两层表头每页少放一行；按行高算，不按像素', () => {
    // (257 − 1 − 16) / 8 = 30
    expect(paginateTable({ ...base, frameHeight: 100, headerRows: 2, totalRows: 200 }).rowsPerPage).toBe(30)
    // 行高 6.5：(257 − 1 − 6.5) / 6.5 = 38.46 → 38
    expect(paginateTable({ ...base, rowHeight: 6.5, frameHeight: 100, totalRows: 200 }).rowsPerPage).toBe(38)
  })

  it('续页上这张表还带着自己的框：上下内边距和边框占的高度要扣掉', () => {
    // 内边距 2 毫米、边框 0.5 磅：框占 4 + 0.35 毫米 → (257 − 1 − 8 − 4.35) / 8 = 30.58 → 30 行
    const extra = 4 + 0.5 * (25.4 / 72) * 2
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 100, frameExtra: extra }).rowsPerPage).toBe(30)
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 100, frameExtra: extra }).segments.slice(1)).toEqual([
      { start: 7, end: 37, page: 1 },
      { start: 37, end: 67, page: 2 },
      { start: 67, end: 97, page: 3 },
      { start: 97, end: 100, page: 4 }
    ])
    // 边框比版心还厚：一行都放不下
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 10, frameExtra: 250 }).segments).toEqual([])
    // 负数、没给：按 0 算
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 100, frameExtra: -3 }).rowsPerPage).toBe(31)
  })

  it('哪一段都不从小计行开头：切口正好落在小计行前面时往前挪一行，小计跟着它上面那一行', () => {
    const cuts = (input: Omit<TablePaginationInput, keyof typeof base>) => paginateTable({ ...base, ...input }).segments.map(s => [s.start, s.end])

    // 框里放得下第 0—6 行，第 7 行是小计：原页只画到第 5 行，续页从第 6 行开始，后面跟着它的小计
    expect(cuts({ frameHeight: 66, totalRows: 60, footerRows: 1, subtotalRows: [7, 20] })).toEqual([[0, 6], [6, 37], [37, 60]])

    // 续页之间的切口也是一样：第 38 行是小计，这一页只放到第 37 行；后面的页仍然放满 31 行
    expect(cuts({ frameHeight: 66, totalRows: 70, footerRows: 1, subtotalRows: [38, 67] })).toEqual([[0, 7], [7, 37], [37, 68], [68, 70]])

    // 连着两行小计（多级分组）：一起挪到下一页
    expect(cuts({ frameHeight: 66, totalRows: 70, footerRows: 1, subtotalRows: [37, 38] })).toEqual([[0, 7], [7, 36], [36, 67], [67, 70]])

    // 切口不在小计行上：和没有这条规则时一模一样
    expect(cuts({ frameHeight: 66, totalRows: 60, footerRows: 1, subtotalRows: [20] })).toEqual([[0, 7], [7, 38], [38, 60]])
    expect(cuts({ frameHeight: 66, totalRows: 60, footerRows: 1 })).toEqual([[0, 7], [7, 38], [38, 60]])
  })

  it('最后一段只剩合计时挪一行过来，挪过来的是小计就连它上面那一行一起挪', () => {
    // 第 37 行是小计、第 38 行是合计：第二页本来到第 37 行为止（[7,38)），最后一段 [38,39) 只剩合计；
    // 挪过来的第 37 行是小计，再挪一行 → 第二页 [7,36)，最后一段 [36,39) = 数据行 + 小计 + 合计
    const plan = paginateTable({ ...base, frameHeight: 66, totalRows: 39, footerRows: 1, subtotalRows: [37] })
    expect(plan.segments.map(s => [s.start, s.end])).toEqual([[0, 7], [7, 36], [36, 39]])

    // 原页的框里只放得下 1 行：不能再让（让了原页就是空的），后面的小计只好到续页开头
    expect(paginateTable({ ...base, frameHeight: 16, totalRows: 3, footerRows: 1, subtotalRows: [1] }).segments.map(s => [s.start, s.end]))
      .toEqual([[0, 1], [1, 3]])
  })

  it('刚好整除时不因为浮点误差少算一行', () => {
    // 框里放内容 72 毫米：去掉表头 64 毫米 = 8 行
    expect(paginateTable({ ...base, frameHeight: 72, totalRows: 50 }).segments[0]).toEqual({ start: 0, end: 8, page: 0 })
    // 行高 7.3、去掉表头正好 73 毫米 = 10 行
    expect(paginateTable({ ...base, rowHeight: 7.3, frameHeight: 80.3, totalRows: 50 }).segments[0]).toEqual({ start: 0, end: 10, page: 0 })
  })

  it('表头比版心还高、或者一行数据都没有：分不了段（按原来的方式整张表显示）', () => {
    expect(paginateTable({ contentHeight: 30, frameHeight: 20, rowHeight: 8, headerRows: 3, totalRows: 10 })).toEqual({ segments: [], rowsPerPage: 0 })
    expect(paginateTable({ ...base, frameHeight: 66, totalRows: 0 })).toEqual({ segments: [], rowsPerPage: 31 })
    expect(PAGE_SAFETY_MM).toBe(1)
  })
})

describe('planReportPages：整份报表的页面计划', () => {
  const table = item({ configJson: JSON.stringify({ autoPaginate: { enabled: true, rowHeight: 8 } }) })
  const plainTable = item({ id: 31 })
  const text = item({ id: 12, itemType: 'text', chartId: null, chartType: null, textContent: '说明', layoutJson: '{"unit":"mm","x":0,"y":0,"width":80,"height":20}' })
  // 框 70 毫米，去掉内边距和边框以后放内容 65.6 毫米：(65.6 − 8) / 8 = 7 行
  const rows100 = { rows: 100, head: 1, footer: 1, subtotals: [] as number[] }
  // 续页上还是这个框：内边距 2 毫米 + 边框 0.5 磅，每页能放行的高度再扣掉 4.35 毫米 → (257 − 1 − 8 − 4.35) / 8 = 30 行
  const frameExtra = 4 + 0.5 * (25.4 / 72) * 2
  /** 页面计划吃的是 describeItem 读出来的描述（查看页、设计器都是先读再排） */
  const planOf = (pages: RenderItem[][], rows: Record<string, typeof rows100> = {}, l: ReportLayout = layout) =>
    planReportPages(pages.map(items => items.map(i => describeItem(i, l))), l, rows)

  it('开了自动跨页的表格：原页显示第一段，续页紧接在后面，页码连续', () => {
    const plan = planOf([[table, text], [plainTable]], { '0.0': rows100 })

    expect(plan.pages[0]!.ranges).toEqual({ 0: [0, 7] })
    // 续页上的框：表头 + 这一段的行 + 框自己的内边距和边框
    const block = (rows: number) => ({ x: 10, y: 0, width: 120, height: (1 + rows) * 8 + frameExtra })
    expect(plan.pages[0]!.continuations).toEqual([
      { itemIndex: 0, rect: block(30), range: [7, 37], pageNumber: 2 },
      { itemIndex: 0, rect: block(30), range: [37, 67], pageNumber: 3 },
      { itemIndex: 0, rect: block(30), range: [67, 97], pageNumber: 4 },
      { itemIndex: 0, rect: block(3), range: [97, 100], pageNumber: 5 }
    ])
    // 最高的续页也没有超过版心（257 毫米）
    expect(block(30).height).toBeLessThan(A4_HEIGHT)
    expect(plan.pages[0]!.pageNumber).toBe(1)
    expect(plan.pages[0]!.blocked).toEqual([])
    // 第二页原样，页码接在续页后面
    expect(plan.pages[1]!.ranges).toEqual({})
    expect(plan.pages[1]!.continuations).toEqual([])
    expect(plan.pages[1]!.pageNumber).toBe(6)
    expect(plan.extraPages).toEqual([4, 0])
    expect(plan.pageCount).toBe(6)
  })

  it('切口落在小计行前面时按规则挪：原页少画一行，续页从它上面那一行开始', () => {
    // 小计在第 7、36、65 行：原页的框里放得下 7 行，但第 7 行是小计 → 原页只画 6 行；
    // 续页之间的切口也一样（每页本来到第 36、65 行）
    const plan = planOf([[table]], { '0.0': { ...rows100, subtotals: [7, 36, 65] } })
    expect(plan.pages[0]!.ranges).toEqual({ 0: [0, 6] })
    expect(plan.pages[0]!.continuations.map(c => c.range)).toEqual([[6, 35], [35, 64], [64, 94], [94, 100]])
    expect(plan.pageCount).toBe(5)
  })

  it('没开自动跨页、不是表格、还没取到数：都不跨页，页数就是报表的页面数', () => {
    expect(planOf([[item(), text], [plainTable]], { '0.0': rows100 })).toMatchObject({ extraPages: [0, 0], pageCount: 2 })
    // 行数还没报上来
    expect(planOf([[table]]).pages[0]!.ranges).toEqual({})
    expect(planOf([[table]])).toMatchObject({ extraPages: [0], pageCount: 1 })
    // 框里放得下
    expect(planOf([[table]], { '0.0': { rows: 7, head: 1, footer: 0, subtotals: [] } })).toMatchObject({ extraPages: [0], pageCount: 1 })
    // 文字元素即使有行数也不算
    expect(planOf([[text]], { '0.0': rows100 })).toMatchObject({ extraPages: [0], pageCount: 1 })
  })

  it('分不了段的表格记下来（设计器里提示），不算续页', () => {
    const tiny: ReportLayout = { ...layout, margins: { ...layout.margins, top: 150, bottom: 150 } }
    const plan = planOf([[table]], { '0.0': rows100 }, tiny)
    expect(plan.pages[0]!.blocked).toEqual([0])
    expect(plan.pages[0]!.ranges).toEqual({})
    expect(plan.extraPages).toEqual([0])
  })

  it('设计器工作副本里的元素：读出来的是同一份描述', () => {
    const fromRender = describeItem(table, layout)
    const fromDesign = describeDesignItem({
      key: 'item-11', id: 11, itemType: 'chart', chartId: 5, chartType: 'table',
      config: { autoPaginate: { enabled: true, rowHeight: 8 } },
      style: fromRender.style, rect: fromRender.rect
    }, layout)
    expect(fromDesign).toEqual(fromRender)
  })
})

// ---------- 查看页把续页画出来 ----------

// 接口模块都经过 request；这里用不到，整块换掉
vi.mock('@/api/request', () => ({ default: vi.fn(), saveDownload: vi.fn() }))

/** 一张 40 行的表（没有合计行）：行高 8 毫米时框里放 7 行，续页每页放 30 行（框的内边距和边框也占高度） */
const NAMES = Array.from({ length: 40 }, (_, i) => `科室${String(i + 1).padStart(2, '0')}`)
const tableResult = {
  categories: [], series: [], rawData: [],
  table: {
    mode: 'matrix', dataRowCount: NAMES.length, zebra: false,
    columns: [{ key: 'dim:0', label: '科室', kind: 'dim' }, { key: '人次', label: '人次', kind: 'measure', measureKey: '人次' }],
    rows: NAMES.map((name, i) => ({
      kind: 'data', level: 0, category: name,
      cells: [
        { col: 0, key: 'dim:0', value: name, rowSpan: 1, colSpan: 1, isLabel: false },
        { col: 1, key: '人次', value: i + 1, rowSpan: 1, colSpan: 1, isLabel: false }
      ]
    }))
  }
}
const paginated = item({ configJson: JSON.stringify({ autoPaginate: { enabled: true, rowHeight: 8 } }) })

/**
 * 服务端渲染等不到异步的查询结果：把取数上下文换成事先填好的——这张表已经取到数、行数也报上来了。
 * 原页上的那个元素这时还没有结果（它会画成空的），续页上的几份读的就是这份结果。
 */
vi.mock('./components/reportQuery', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./components/reportQuery')>()
  return {
    ...actual,
    useReportQueries: (...args: Parameters<typeof actual.useReportQueries>) => {
      const state = actual.useReportQueries(...args)
      state.ctx.tableRows['0.0'] = { rows: NAMES.length, head: 1, footer: 0, subtotals: [] }
      state.ctx.results['0.0'] = { result: tableResult, pending: [], failed: false }
      // 原页上的元素会报一个空上来：别让它把填好的行数冲掉
      const report = state.ctx.reportTableRows
      state.ctx.reportTableRows = (path, shape) => { if (shape) report(path, shape) }
      return state
    }
  }
})

beforeAll(async () => {
  await vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
})

const name = (i: number) => NAMES[i]!

describe('查看页的续页', () => {
  it('续页紧接在原页后面，每页重复表头，只画自己那一段的行；页码连续，每页都记着属于报表的第几页', async () => {
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:pathMatch(.*)*', component: { render: () => null } }] })
    await router.push('/report/view/1')
    const app = createSSRApp({
      render: () => h(ReportDocument, {
        report: {
          id: 7, name: '门诊月报', reportType: 'report', configJson: '{}',
          pages: [{ id: 1, title: '明细', sortOrder: 0, configJson: '{}', items: [paginated] }]
        }
      })
    })
    app.use(router)
    app.use(createPinia())
    app.provide(ID_INJECTION_KEY, { prefix: 1024, current: 0 })
    app.provide(ZINDEX_INJECTION_KEY, { current: 0 })
    const errors: unknown[] = []
    app.config.errorHandler = (e) => { errors.push(e) }
    app.config.warnHandler = () => {}
    const html = await renderToString(app)

    expect(errors.map(String)).toEqual([])
    // 每个页面盒子的 class 都是「report-page report-document-page」（组件自己的一类，外面传进来的一类）
    const pages = html.split('class="report-page report-document-page').slice(1)
    // 原页 + 两个续页（第 8—37 行、第 38—40 行）
    expect(pages.length).toBe(3)
    expect(pages[0]).toContain('data-page="0"')
    expect(pages[0]).toContain('第 1 页 / 共 3 页')
    expect(pages[1]).toContain('is-continuation')
    expect(pages[1]).toContain('data-page="0"')
    expect(pages[1]).toContain('第 2 页 / 共 3 页')
    // 续页上的表从版心顶部开始，高度 = 表头 1 行 + 30 行 + 框自己的内边距和边框（4.35 毫米）
    expect(pages[1]).toContain('top:0mm')
    expect(pages[1]).toContain('height:252.4mm')
    expect(pages[2]).toContain('第 3 页 / 共 3 页')
    expect(pages[2]).toContain('height:36.4mm')
    // 每一页只画自己那一段的行
    expect(pages[1]).toContain('科室')
    expect(pages[1]).toContain(name(7))
    expect(pages[1]).toContain(name(36))
    expect(pages[1]).not.toContain(name(6))
    expect(pages[1]).not.toContain(name(37))
    expect(pages[2]).toContain(name(37))
    expect(pages[2]).toContain(name(39))
    expect(pages[2]).not.toContain(name(36))
    // 固定行高：每一行 8 毫米
    expect(pages[1]).toContain('--tc-row-h:8mm')
  })
})
