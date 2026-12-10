import { describe, it, expect } from 'vitest'
import {
  PAPER_SIZES, DEFAULT_LAYOUT, parseReportLayout, buildReportConfig, pageSizeMm, contentSizeMm, pageRuleCss,
  parseItemRect, itemLayoutJson, clampRect, snapMove, applyResize, snapResize,
  parseItemStyle, itemFrameStyle, renderTemplate, periodText, filterNoteText, pageVars,
  imageSourceOf, isInlineImage, describeItem,
  toDesignDocument, fromDesignDocument, countTables, defaultRect, LEGACY_MM_PER_PX
} from './reportConfig'
import type { ReportDetail, ReportItemRender, ReportRenderData } from '@/api/report'
import type { FilterRole } from '@/api/panel'

const layout = (over: Record<string, any> = {}) => parseReportLayout(JSON.stringify({ layout: over }))

describe('报表设置', () => {
  it('没有配置或配置写坏了，按默认的 A4 纵向', () => {
    expect(parseReportLayout('')).toEqual(DEFAULT_LAYOUT)
    expect(parseReportLayout('{写坏的')).toEqual(DEFAULT_LAYOUT)
    expect(parseReportLayout(JSON.stringify({ version: 2, filterRoles: [] }))).toEqual(DEFAULT_LAYOUT)
  })

  it('读出纸张、方向、页边距和抬头页脚，并夹在合理范围内', () => {
    const l = parseReportLayout(JSON.stringify({
      layout: {
        paper: 'A3', orientation: 'landscape',
        margins: { top: 10, right: 12, bottom: 14, left: 16 },
        header: { show: false, text: '门诊月报', orgName: '县医院', fontSize: 999, align: 'right', logo: 'data:image/png;base64,AAAA' },
        footer: { text: '制表：信息科', pageNumbers: false, printTime: true, fontSize: 8 }
      }
    }))
    expect(l.paper).toBe('A3')
    expect(l.orientation).toBe('landscape')
    expect(l.margins).toEqual({ top: 10, right: 12, bottom: 14, left: 16 })
    expect(l.header).toMatchObject({ show: false, text: '门诊月报', orgName: '县医院', fontSize: 36, align: 'right', logo: 'data:image/png;base64,AAAA' })
    expect(l.footer).toMatchObject({ text: '制表：信息科', pageNumbers: false, printTime: true, fontSize: 8 })
    // 不认识的取值回到默认
    expect(parseReportLayout(JSON.stringify({ layout: { paper: 'B5', orientation: 'wide', header: { align: 'middle' } } })))
      .toMatchObject({ paper: 'A4', orientation: 'portrait', header: { align: 'center' } })
  })

  it('写回配置时保留报表里的其它键', () => {
    const out = JSON.parse(buildReportConfig('{"version":2,"other":"keep"}', [], DEFAULT_LAYOUT))
    expect(out.version).toBe(2)
    expect(out.other).toBe('keep')
    expect(out.layout.unit).toBe('mm')
    expect(out.filterRoles).toEqual([])
  })

  it('纸张尺寸按方向调换，版心是去掉页边距的部分', () => {
    expect(pageSizeMm(layout())).toEqual({ width: 210, height: 297 })
    expect(pageSizeMm(layout({ orientation: 'landscape' }))).toEqual({ width: 297, height: 210 })
    expect(pageSizeMm(layout({ paper: 'A3' }))).toEqual({ width: 297, height: 420 })
    expect(contentSizeMm(layout())).toEqual({ width: 180, height: 257 })
    expect(contentSizeMm(layout({ paper: 'A3', orientation: 'landscape' }))).toEqual({ width: 390, height: 257 })
    expect(PAPER_SIZES.A4.label).toContain('210')
  })

  it('打印规则用报表的纸张和方向，页边距为 0（页面盒子自己带）', () => {
    expect(pageRuleCss(layout())).toBe('@page { size: A4 portrait; margin: 0; }')
    expect(pageRuleCss(layout({ paper: 'A3', orientation: 'landscape' }))).toBe('@page { size: A3 landscape; margin: 0; }')
  })
})

describe('元素位置', () => {
  it('毫米坐标原样读出', () => {
    expect(parseItemRect('{"unit":"mm","x":10.5,"y":20,"width":120,"height":70}'))
      .toEqual({ isMm: true, rect: { x: 10.5, y: 20, width: 120, height: 70 } })
    expect(JSON.parse(itemLayoutJson({ x: 10.04, y: 20.06, width: 100, height: 60.04 })))
      .toEqual({ unit: 'mm', x: 10, y: 20.1, width: 100, height: 60 })
  })

  it('旧报表的像素坐标按 0.2 毫米/像素换算；缺宽高用旧默认值', () => {
    // 旧查看页画布 900 像素宽，正好铺满 A4 版心
    expect(900 * LEGACY_MM_PER_PX).toBe(contentSizeMm(DEFAULT_LAYOUT).width)
    expect(parseItemRect('{"x":50,"y":100,"width":300,"height":200}'))
      .toEqual({ isMm: false, rect: { x: 10, y: 20, width: 60, height: 40 } })
    expect(parseItemRect('{}')).toEqual({ isMm: false, rect: { x: 0, y: 0, width: 60, height: 40 } })
    expect(parseItemRect('{写坏的').rect.width).toBe(60)
  })

  it('收进版心：不出界、不小于下限', () => {
    const box = { width: 180, height: 257 }
    expect(clampRect({ x: -5, y: 300, width: 400, height: 3 }, box)).toEqual({ x: 0, y: 249, width: 180, height: 8 })
    expect(clampRect({ x: 10, y: 10, width: 100, height: 50 }, box)).toEqual({ x: 10, y: 10, width: 100, height: 50 })
  })

  it('新元素按类型给默认尺寸，并落在版心内', () => {
    const box = { width: 180, height: 257 }
    expect(defaultRect('panel', box, 0)).toEqual({ x: 0, y: 0, width: 180, height: 100 })
    // 第 5 个以后重新从头错开，不会越界
    expect(defaultRect('chart', box, 4).x).toBe(20)
    expect(defaultRect('text', box, 9)).toMatchObject({ width: 120, height: 22 })
  })

  it('拖动吸附到版心中线、其它元素的边，并报出参考线', () => {
    const box = { width: 180, height: 257 }
    // 左边缘离中线 1.5 毫米：吸过去
    const toCenter = snapMove({ x: 88.5, y: 10, width: 60, height: 40 }, box, [])
    expect(toCenter.rect).toEqual({ x: 90, y: 10, width: 60, height: 40 })
    expect(toCenter.guides).toEqual([{ axis: 'v', pos: 90 }])
    // 超出吸附范围不动
    expect(snapMove({ x: 80, y: 10, width: 60, height: 40 }, box, [])).toEqual({ rect: { x: 80, y: 10, width: 60, height: 40 }, guides: [] })
    // 上边对齐另一个元素的下边
    const other = { x: 0, y: 50, width: 80, height: 40 }
    const toOther = snapMove({ x: 25, y: 89.6, width: 60, height: 40 }, box, [other])
    expect(toOther.rect).toEqual({ x: 25, y: 90, width: 60, height: 40 })
    expect(toOther.guides).toEqual([{ axis: 'h', pos: 90 }])
    // 优先选更近的那条：顶边 0 比中线近
    const toTop = snapMove({ x: 0, y: 1, width: 60, height: 40 }, box, [])
    expect(toTop.rect.y).toBe(0)
  })

  it('调大小：拖哪个方向改哪条边，另一头不动，不小于下限', () => {
    const start = { x: 20, y: 30, width: 100, height: 60 }
    expect(applyResize(start, 'se', 10, -10)).toEqual({ x: 20, y: 30, width: 110, height: 50 })
    expect(applyResize(start, 'nw', -10, -10)).toEqual({ x: 10, y: 20, width: 110, height: 70 })
    // 往回拖过头：停在下限尺寸
    expect(applyResize(start, 'w', 150, 0)).toEqual({ x: 110, y: 30, width: 10, height: 60 })
    expect(applyResize(start, 'n', 0, 150)).toEqual({ x: 20, y: 82, width: 100, height: 8 })
  })

  it('调大小只吸附被拖动的边', () => {
    const box = { width: 180, height: 257 }
    const start = { x: 20, y: 30, width: 100, height: 60 }
    // 右边拖到离版心右边 1 毫米处：吸到版心右边
    const r = snapResize({ x: 20, y: 30, width: 159, height: 60 }, start, 'e', box, [])
    expect(r.rect).toEqual({ x: 20, y: 30, width: 160, height: 60 })
    expect(r.guides).toEqual([{ axis: 'v', pos: 180 }])
    // 拖右边时上边不参与吸附
    const r2 = snapResize({ x: 20, y: 29.5, width: 150, height: 60 }, start, 'e', box, [])
    expect(r2.guides).toEqual([])
    expect(r2.rect).toEqual({ x: 20, y: 30, width: 150, height: 60 })
    // 拖左上角：右下角不动，左边吸到另一个元素的右边、上边吸到版心顶边；拖动量不能丢
    const r3 = snapResize({ x: 29, y: 1.5, width: 91, height: 88.5 }, start, 'nw', box, [{ x: 0, y: 0, width: 30, height: 300 }])
    expect(r3.rect).toEqual({ x: 30, y: 0, width: 90, height: 90 })
    expect(r3.guides).toEqual([{ axis: 'v', pos: 30 }, { axis: 'h', pos: 0 }])
  })
})

describe('元素样式', () => {
  it('没有边框时外框不画线；有边框按设置的线型', () => {
    expect(parseItemStyle('{}')).toMatchObject({ borderWidth: 0, padding: 2, fontSize: 10.5, align: 'left', fit: 'contain' })
    const none = itemFrameStyle(parseItemStyle('{}'))
    expect(none.borderStyle).toBe('none')
    expect(none.background).toBe('transparent')
    expect(none.padding).toBe('2mm')
    const framed = itemFrameStyle(parseItemStyle('{"borderWidth":1.5,"borderStyle":"dashed","borderColor":"#f00","background":"#fffbe6","radius":2}'))
    expect(framed).toMatchObject({ borderWidth: '1.5pt', borderStyle: 'dashed', borderColor: '#f00', background: '#fffbe6', borderRadius: '2mm' })
  })

  it('图片地址：内嵌图片优先，其次是地址列', () => {
    expect(imageSourceOf({ imageUrl: '/a.png' })).toBe('/a.png')
    expect(imageSourceOf({ imageUrl: '/a.png', configJson: '{"src":"data:image/png;base64,AAAA"}' })).toBe('data:image/png;base64,AAAA')
    expect(imageSourceOf({ configJson: '{写坏的' })).toBe('')
    expect(isInlineImage('data:image/png;base64,iVBORw0KGgo=')).toBe(true)
    expect(isInlineImage('data:image/svg+xml;base64,PHN2Zz4=')).toBe(false)
    expect(isInlineImage('javascript:alert(1)')).toBe(false)
  })

  it('渲染端读元素：位置收进版心，带上绑定', () => {
    const item: ReportItemRender = {
      id: 1, itemType: 'chart', chartId: 5, sortOrder: 0, layoutJson: '{"x":1000,"y":10,"width":300,"height":200}',
      styleJson: '{"fontSize":12}', configJson: '{"bindings":{"fr_time":"visit_time"},"src":"data:image/png;base64,AAAA"}'
    }
    const d = describeItem(item, DEFAULT_LAYOUT)
    // 旧像素 x 1000 → 200 毫米，超出 A4 版心（180 毫米）的部分被收回
    expect(d.rect).toEqual({ x: 120, y: 2, width: 60, height: 40 })
    expect(d.bindings).toEqual({ fr_time: 'visit_time' })
    expect(d.style.fontSize).toBe(12)
    expect(d.imageSrc).toBe('data:image/png;base64,AAAA')
  })
})

describe('抬头与页脚的文字', () => {
  it('替换认识的变量，不认识的原样保留', () => {
    expect(renderTemplate('{报表名}（{机构名}）第 {页码} 页 / 共 {总页数} 页', { 报表名: '月报', 机构名: '县医院', 页码: '2', 总页数: '3' }))
      .toBe('月报（县医院）第 2 页 / 共 3 页')
    expect(renderTemplate('说明：{未知的变量} 与 {统计期间}', {})).toBe('说明：{未知的变量} 与 {统计期间}')
    expect(renderTemplate('', { 报表名: '月报' })).toBe('')
  })

  const role = (over: Partial<FilterRole>): FilterRole => ({ id: over.id || 'fr', label: '时间', role: 'custom', type: 'input', options: [], ...over })

  it('统计期间取第一个有值的时间角色', () => {
    const time = role({ id: 't', type: 'daterange' })
    expect(periodText([time], { t: ['2025-02-01', '2025-02-28'] })).toBe('2025-02-01 至 2025-02-28')
    expect(periodText([time], { t: ['2025-02-28', '2025-02-01'] })).toBe('2025-02-28 至 2025-02-01')
    expect(periodText([role({ id: 'd', type: 'date' })], { d: '2025-02-01' })).toBe('2025-02-01')
    expect(periodText([role({ id: 'y', role: 'time', type: 'input' })], { y: '2025' })).toBe('2025')
    // 第一个没有值就往后找；都没有返回空
    expect(periodText([time, role({ id: 'm', type: 'date' })], { m: '2025-03-01' })).toBe('2025-03-01')
    expect(periodText([time], { t: [] })).toBe('')
    expect(periodText([role({ id: 'o', role: 'org' })], { o: 3 })).toBe('')
    expect(periodText(null, null)).toBe('')
  })

  it('导出说明按筛选器逐项列出', () => {
    expect(filterNoteText([role({ id: 't', type: 'daterange' }), role({ id: 'o', label: '机构', role: 'org' })], { t: ['2025-02-01', '2025-02-28'], o: 3 }))
      .toBe('时间：2025-02-01 至 2025-02-28；机构：3')
    expect(filterNoteText([role({ id: 't', type: 'daterange' })], {})).toBe('')
  })

  it('每一页的变量取值', () => {
    const l = { ...DEFAULT_LAYOUT, header: { ...DEFAULT_LAYOUT.header, orgName: '县医院' } }
    const vars = pageVars({ reportName: '门诊月报', layout: l, pageNumber: 2, pageCount: 3, period: '2025-02-01 至 2025-02-28', now: new Date(2025, 2, 5, 9, 7) })
    expect(vars).toEqual({
      报表名: '门诊月报', 机构名: '县医院', 统计期间: '2025-02-01 至 2025-02-28', 页码: '2', 总页数: '3', 打印时间: '2025-03-05 09:07'
    })
  })
})

describe('设计器的工作副本', () => {
  const detail: ReportDetail = {
    id: 7, name: '门诊月报', reportType: 'report', configJson: '{"version":2,"filterRoles":[{"id":"fr_1","label":"时间","role":"custom","type":"daterange","options":[]}],"layout":{"paper":"A3"},"keep":"me"}',
    isPublished: false, createdAt: '',
    pages: [
      {
        id: 11, title: '概况', sortOrder: 0, configJson: '{}',
        items: [
          { id: 21, itemType: 'chart', chartId: 5, chartName: '门诊人次', chartType: 'table', layoutJson: '{"unit":"mm","x":10,"y":20,"width":120,"height":70}', styleJson: '{"borderWidth":1}', sortOrder: 0, configJson: '{"bindings":{"fr_1":"visit_time"}}' },
          { id: 22, itemType: 'image', imageUrl: '/old.png', layoutJson: '{"x":960,"y":100,"width":300,"height":200}', styleJson: '{}', sortOrder: 1 },
          { id: 23, itemType: 'shape', layoutJson: '{"x":0,"y":0,"width":10,"height":10}', styleJson: '{}', sortOrder: 2 }
        ]
      }
    ]
  }

  it('从详情读出：旧像素换算成毫米并收进版心，报表配置里的其它键留着', () => {
    const doc = toDesignDocument(detail)
    expect(doc.id).toBe(7)
    expect(doc.layout.paper).toBe('A3')
    expect(doc.filterRoles).toHaveLength(1)
    expect(doc.config.keep).toBe('me')
    expect(doc.pages).toHaveLength(1)
    const [chart, image, shape] = doc.pages[0].items
    expect(chart).toMatchObject({ id: 21, key: 'item-21', itemType: 'chart', chartId: 5, rect: { x: 10, y: 20, width: 120, height: 70 } })
    expect(chart!.config).toEqual({ bindings: { fr_1: 'visit_time' } })
    expect(chart!.style.borderWidth).toBe(1)
    // 图表类型也带过来：服务端给的是表格就是表格（不带的话画布上会按柱图画）
    expect(chart!.chartType).toBe('table')
    // 旧像素：x 960 像素换算成 192 毫米，宽度 300 像素换算成 60 毫米；越界的部分收进版心
    expect(image!.rect).toEqual({ x: 192, y: 20, width: 60, height: 40 })
    expect(toDesignDocument({ ...detail, configJson: '{}' }).pages[0].items[1]!.rect.x).toBe(120)
    // 不认识的元素类型按文字元素处理，不丢
    expect(shape!.itemType).toBe('text')
  })

  it('没有页面的旧报表给一页空白的', () => {
    const doc = toDesignDocument({ ...detail, pages: [], configJson: '{}' })
    expect(doc.pages).toHaveLength(1)
    expect(doc.pages[0].items).toEqual([])
    expect(doc.pages[0].id).toBeUndefined()
  })

  it('保存请求：位置写成毫米，按顺序编号，只带该类型自己的引用', () => {
    const doc = toDesignDocument(detail)
    doc.pages[0].items[0]!.rect = { x: 1.234, y: 2, width: 100.555, height: 60 }
    doc.pages.push({ key: 'page-new', title: ' 新页 ', items: [
      { key: 'item-new', itemType: 'panel', panelId: 3, panelName: '面板', config: {}, style: parseItemStyle('{}'), rect: { x: 0, y: 0, width: 100, height: 50 } }
    ] })
    const save = fromDesignDocument(doc)
    expect(save.name).toBe('门诊月报')
    const cfg = JSON.parse(save.configJson)
    expect(cfg.keep).toBe('me')
    expect(cfg.version).toBe(2)
    expect(cfg.layout.paper).toBe('A3')
    expect(cfg.filterRoles).toHaveLength(1)
    expect(save.pages).toHaveLength(2)
    const first = save.pages[0].items[0]!
    expect(first.id).toBe(21)
    expect(first.chartId).toBe(5)
    expect(first.panelId).toBeUndefined()
    expect(JSON.parse(first.layoutJson)).toEqual({ unit: 'mm', x: 1.2, y: 2, width: 100.6, height: 60 })
    expect(first.sortOrder).toBe(0)
    expect(first.configJson).toBe('{"bindings":{"fr_1":"visit_time"}}')
    expect(save.pages[0].items[1]!.imageUrl).toBe('/old.png')
    expect(save.pages[0].items[1]!.configJson).toBeUndefined()
    expect(save.pages[0].items[1]!.sortOrder).toBe(1)
    const added = save.pages[1]
    expect(added!.id).toBeUndefined()
    expect(added!.title).toBe('新页')
    expect(added!.items[0]).toMatchObject({ itemType: 'panel', panelId: 3, chartId: undefined, sortOrder: 0 })
    // 没填标题的页面不能存成空名字
    doc.pages[1].title = '   '
    expect(fromDesignDocument(doc).pages[1]!.title).toBe('未命名页')
  })

  it('毫米坐标的报表读写一轮后位置不变', () => {
    const once = toDesignDocument(detail)
    const detail2: ReportDetail = { ...detail, pages: [{ ...detail.pages[0]!, items: [{ ...detail.pages[0]!.items[0]!, layoutJson: fromDesignDocument(once).pages[0]!.items[0]!.layoutJson }] }] }
    expect(toDesignDocument(detail2).pages[0].items[0]!.rect).toEqual({ x: 10, y: 20, width: 120, height: 70 })
  })
})

describe('导出入口', () => {
  it('数出报表里有多少张表：图表元素里的表格图，加面板引用里的表格图', () => {
    const data: ReportRenderData = {
      id: 1, name: '月报', reportType: 'report', configJson: '{}',
      pages: [{ id: 1, title: '甲', sortOrder: 0, configJson: '{}', items: [
        { id: 1, itemType: 'chart', chartId: 1, chartType: 'table', layoutJson: '{}', styleJson: '{}', sortOrder: 0 },
        { id: 2, itemType: 'chart', chartId: 2, chartType: 'bar', layoutJson: '{}', styleJson: '{}', sortOrder: 1 },
        { id: 3, itemType: 'panel', panelId: 9, layoutJson: '{}', styleJson: '{}', sortOrder: 2, panel: {
          id: 9, name: '面板', panelType: 'pc_dashboard', configJson: '{}', items: [
            { id: 91, chartId: 3, chartType: 'table', layoutJson: '{}', sortOrder: 0 },
            { id: 92, chartId: 4, chartType: 'line', layoutJson: '{}', sortOrder: 1 }
          ]
        } }
      ] }]
    }
    expect(countTables(data)).toBe(2)
    expect(countTables(null)).toBe(0)
  })
})
