import { describe, it, expect } from 'vitest'
import {
  PANEL_GRID, normalizePanelLayout, gridAreaStyle, panelGridVars, defaultItemSize,
  deriveMobileLayout, deriveScreenLayout, layoutForDevice,
  parseLayoutBox, serializeLayoutBox, resolveAllDeviceLayouts, resolveDeviceItems,
  screenContentHeight, isScreenOverflow,
  type PanelLayoutItem
} from './panelLayout'
import { parsePanelConfig } from './panelConfig'

/** 造一个布局项：默认 12 列网格里的位置 */
function item(i: string, x: number, y: number, w: number, h: number, chartType = 'bar'): PanelLayoutItem {
  return { i, x, y, w, h, chartType }
}

/** 布局合法：都在列数以内，且任意两项不重叠 */
function expectValidLayout(items: PanelLayoutItem[], cols: number) {
  for (const it of items) {
    expect(it.x).toBeGreaterThanOrEqual(0)
    expect(it.w).toBeGreaterThanOrEqual(1)
    expect(it.x + it.w).toBeLessThanOrEqual(cols)
    expect(it.y).toBeGreaterThanOrEqual(0)
    expect(it.h).toBeGreaterThanOrEqual(1)
  }
  for (let a = 0; a < items.length; a++) {
    for (let b = a + 1; b < items.length; b++) {
      const p = items[a], q = items[b]
      const overlap = p.x < q.x + q.w && q.x < p.x + p.w && p.y < q.y + q.h && q.y < p.y + p.h
      expect(overlap, `${p.i} 与 ${q.i} 重叠`).toBe(false)
    }
  }
}

describe('normalizePanelLayout / gridAreaStyle', () => {
  it('越界和缺省的布局被整理成合法值（旧数据缺 x/y、列数改过）', () => {
    const fixed = normalizePanelLayout([
      { i: 'a', x: 99, y: 5, w: 0, h: 0 },
      { i: 'b' } as PanelLayoutItem,
      { i: 'c', x: 11, y: 0, w: 6, h: 4 }
    ], 12)
    expectValidLayout(fixed, 12)
    const a = fixed.find(f => f.i === 'a')!
    const b = fixed.find(f => f.i === 'b')!
    const c = fixed.find(f => f.i === 'c')!
    // 宽 0 按 1 列算，最右一列是第 12 列（下标 11）；上方几行被 c 占着，向上紧凑到紧贴 c 的下面
    expect([a.w, a.x, a.y, a.h]).toEqual([1, 11, 4, 1])
    // 什么都没写的项落在左上角
    expect([b.x, b.y, b.w, b.h]).toEqual([0, 0, 1, 1])
    expect(c.x).toBe(6) // 宽 6 列的最右只能从第 7 列开始
  })

  it('CSS Grid 定位从 1 开始，跨 w 列 h 行', () => {
    expect(gridAreaStyle({ x: 2, y: 3, w: 4, h: 5 })).toEqual({ gridColumn: '3 / span 4', gridRow: '4 / span 5' })
  })

  it('三端的网格参数与 CSS 变量', () => {
    expect(PANEL_GRID).toEqual({
      pc_dashboard: { colNum: 12, rowHeight: 30, margin: [10, 10] },
      big_screen: { colNum: 24, rowHeight: 24, margin: [8, 8] },
      mobile: { colNum: 4, rowHeight: 40, margin: [8, 8] }
    })
    expect(panelGridVars(PANEL_GRID.mobile)).toEqual({ '--cols': '4', '--row-h': '40px', '--gap-x': '8px', '--gap-y': '8px' })
  })

  it('新加图表的默认尺寸：窄网格（手机 4 列）一律整行宽', () => {
    expect(defaultItemSize('kpi', 12)).toEqual({ w: 3, h: 6 })
    expect(defaultItemSize('table', 12)).toEqual({ w: 6, h: 14 })
    expect(defaultItemSize('line', 24)).toEqual({ w: 12, h: 9 })
    expect(defaultItemSize('line', 4)).toEqual({ w: 4, h: 8 })
  })
})

describe('deriveMobileLayout：电脑布局派生手机布局', () => {
  it('一排 4 张 KPI 在手机上两张一排，图表整行宽、排在下面', () => {
    const pc = [
      item('k1', 0, 0, 3, 6, 'kpi'), item('k2', 3, 0, 3, 6, 'kpi'),
      item('k3', 6, 0, 3, 6, 'kpi'), item('k4', 9, 0, 3, 6, 'kpi'),
      item('line', 0, 6, 8, 9, 'line'), item('pie', 8, 6, 4, 9, 'pie')
    ]
    const m = deriveMobileLayout(pc, 12)
    expectValidLayout(m, 4)
    const byId = Object.fromEntries(m.map(x => [x.i, x]))
    expect([byId.k1.x, byId.k1.y, byId.k1.w]).toEqual([0, 0, 2])
    expect([byId.k2.x, byId.k2.y, byId.k2.w]).toEqual([2, 0, 2])
    expect([byId.k3.x, byId.k3.y]).toEqual([0, 5]) // 第二排 KPI，紧接第一排（KPI 6 行×30px ÷ 40px ≈ 5 行）
    expect([byId.k4.x, byId.k4.y]).toEqual([2, 5])
    expect([byId.line.x, byId.line.y, byId.line.w, byId.line.h]).toEqual([0, 10, 4, 8]) // 9 行×30px÷40px≈7，图表下限 8
    expect([byId.pie.x, byId.pie.y, byId.pie.w]).toEqual([0, 18, 4])
  })

  it('宽的 KPI 卡（电脑上不到一排 4 张）保持整行宽', () => {
    const m = deriveMobileLayout([item('k', 0, 0, 6, 6, 'kpi'), item('t', 6, 0, 6, 9, 'table')], 12)
    expectValidLayout(m, 4)
    expect(m[0]).toMatchObject({ x: 0, y: 0, w: 4, h: 5 })
    // 表格下限 10 行，保证手机上能看出几行数据
    expect(m[1]).toMatchObject({ x: 0, y: 5, w: 4, h: 10 })
  })

  it('图表后面紧跟的 KPI 另起一行，不会挤在图表右边', () => {
    const pc = [item('bar', 0, 0, 9, 9), item('k', 9, 0, 3, 6, 'kpi')]
    const m = deriveMobileLayout(pc, 12)
    expectValidLayout(m, 4)
    expect(m.find(x => x.i === 'k')).toMatchObject({ x: 0, y: 8, w: 2 })
  })

  it('大屏面板（24 列、行高 24px）同样派生，行高按比例换算', () => {
    const screen = [
      item('k1', 0, 0, 6, 6, 'kpi'), item('k2', 6, 0, 6, 6, 'kpi'),
      item('g', 0, 6, 12, 10, 'gauge')
    ]
    const m = deriveMobileLayout(screen, 24, 24)
    expectValidLayout(m, 4)
    expect(m.find(x => x.i === 'k1')).toMatchObject({ x: 0, y: 0, w: 2, h: 5 }) // 6 行×24px÷40px≈4，KPI 下限 5
    expect(m.find(x => x.i === 'g')).toMatchObject({ x: 0, y: 5, w: 4, h: 8 })
  })

  it('保留图表编号等其它属性，但不继承电脑端的锁定与隐藏状态', () => {
    const m = deriveMobileLayout([{ ...item('a', 0, 0, 12, 9), chartId: 15, chartName: '门诊人次', static: true, hidden: true }], 12)
    expect(m[0]).toMatchObject({ i: 'a', chartId: 15, chartName: '门诊人次', static: false, hidden: false })
  })

  it('空布局返回空', () => {
    expect(deriveMobileLayout([], 12)).toEqual([])
  })

  it('随机布局：派生结果永远合法（不越界、不重叠）', () => {
    const types = ['kpi', 'bar', 'line', 'pie', 'table', 'gauge']
    let seed = 20261208
    const rand = (n: number) => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed % n }
    for (let round = 0; round < 200; round++) {
      const count = 1 + rand(14)
      const pc = Array.from({ length: count }, (_, k) =>
        item(`c${k}`, rand(12), rand(20), 1 + rand(12), 3 + rand(14), types[rand(types.length)]))
      expectValidLayout(deriveMobileLayout(pc, 12), 4)
    }
  })
})

describe('layoutForDevice：按展示端取布局', () => {
  const pc = [item('a', 0, 0, 12, 9)]

  it('电脑端原样返回', () => {
    expect(layoutForDevice(pc, 'pc_dashboard', 'pc')).toBe(pc)
    expect(layoutForDevice(pc, 'big_screen', 'pc')).toBe(pc)
  })

  it('面板类型本身是移动端的，布局已经是 4 列，原样用', () => {
    expect(layoutForDevice(pc, 'mobile', 'mobile')).toBe(pc)
  })

  it('其它面板在手机上按电脑布局派生', () => {
    const m = layoutForDevice([...pc, item('k', 0, 9, 3, 6, 'kpi')], 'pc_dashboard', 'mobile')
    expect(m).not.toBe(pc)
    expect(m[1]).toMatchObject({ w: 2 })
  })

  it('缺面板类型按电脑面板处理', () => {
    expect(layoutForDevice(pc, undefined, 'pc')).toBe(pc)
    expect(layoutForDevice([...pc, item('k', 0, 9, 3, 6, 'kpi')], null, 'mobile')[1]).toMatchObject({ w: 2 })
  })
})

describe('三端独立布局解析与兼容（阶段2）', () => {
  it('deriveScreenLayout：电脑 12 列乘 2 变成大屏 24 列，行数不变', () => {
    const screen = deriveScreenLayout([item('a', 0, 0, 4, 8), item('b', 4, 0, 8, 8)])
    expectValidLayout(screen, 24)
    expect(screen[0]).toMatchObject({ i: 'a', x: 0, y: 0, w: 8, h: 8 })
    expect(screen[1]).toMatchObject({ i: 'b', x: 8, y: 0, w: 16, h: 8 })
  })

  it('parseLayoutBox / serializeLayoutBox：支持仅写 hidden，序列化去掉 false 标记', () => {
    expect(parseLayoutBox('')).toBeNull()
    expect(parseLayoutBox('{"hidden":true}', { x: 1, y: 2, w: 4, h: 6 })).toEqual({ x: 1, y: 2, w: 4, h: 6, hidden: true })
    expect(serializeLayoutBox({ x: 0, y: 0, w: 6, h: 8, static: false, hidden: false })).toBe('{"x":0,"y":0,"w":6,"h":8}')
    expect(serializeLayoutBox({ x: 0, y: 0, w: 6, h: 8, static: true, hidden: true })).toBe('{"x":0,"y":0,"w":6,"h":8,"static":true,"hidden":true}')
  })

  it('常规面板未排过大屏/手机时自动派生，排过后各端独立且支持单端隐藏', () => {
    const raw = [
      { i: 'a', chartType: 'kpi', layoutJson: '{"x":0,"y":0,"w":3,"h":6}' },
      { i: 'b', chartType: 'line', layoutJson: '{"x":3,"y":0,"w":9,"h":9}' }
    ]
    const auto = resolveAllDeviceLayouts(raw, 'pc_dashboard')
    expect(auto.customized).toEqual({ screen: false, mobile: false })
    expect(auto.screen.get('a')).toMatchObject({ x: 0, w: 6, h: 6 })
    expect(auto.mobile.get('a')).toMatchObject({ x: 0, w: 2, h: 5 })

    // 给大屏和手机独立布局，并在手机隐藏 b、新增一个尚未排大屏坐标的 c
    const custom = [
      { i: 'a', chartType: 'kpi', layoutJson: '{"x":0,"y":0,"w":3,"h":6}', screenLayoutJson: '{"x":0,"y":0,"w":8,"h":8}', mobileLayoutJson: '{"x":0,"y":0,"w":4,"h":5}' },
      { i: 'b', chartType: 'line', layoutJson: '{"x":3,"y":0,"w":9,"h":9}', screenLayoutJson: '{"x":8,"y":0,"w":16,"h":8}', mobileLayoutJson: '{"hidden":true}' },
      { i: 'c', chartType: 'bar', layoutJson: '{"x":0,"y":9,"w":12,"h":8}', screenLayoutJson: null, mobileLayoutJson: null }
    ]
    const mobileRes = resolveDeviceItems(custom, 'pc_dashboard', 'mobile')
    expect(mobileRes.isDerived).toBe(false)
    expect(mobileRes.hidden.map(x => x.i)).toEqual(['b'])
    expect(mobileRes.visible.map(x => x.i)).toEqual(['a', 'c'])
    expect(mobileRes.visible[1].y).toBe(5) // 新图表 c 追加在 a 的下面

    const screenRes = resolveDeviceItems(custom, 'pc_dashboard', 'screen')
    expect(screenRes.isDerived).toBe(false)
    expect(screenRes.hidden).toEqual([])
    expect(screenRes.visible.find(x => x.i === 'c')!.y).toBe(8)
  })

  it('旧大屏面板（无 screenLayoutJson）：原 layoutJson 归大屏，电脑与手机自动派生', () => {
    const legacy = [
      { i: 'a', chartType: 'kpi', layoutJson: '{"x":0,"y":0,"w":6,"h":6}' },
      { i: 'b', chartType: 'line', layoutJson: '{"x":6,"y":0,"w":18,"h":10}' }
    ]
    const all = resolveAllDeviceLayouts(legacy, 'big_screen')
    expect(all.customized).toEqual({ screen: true, mobile: false })
    expect(all.screen.get('b')).toMatchObject({ x: 6, w: 18, h: 10 })
    expect(all.pc.get('b')).toMatchObject({ x: 3, w: 9, h: 10 })
    expect(all.mobile.get('a')).toMatchObject({ w: 2 })
  })

  it('旧手机面板（无 mobileLayoutJson）：原 layoutJson 归手机，电脑与大屏自动派生', () => {
    const legacy = [{ i: 'a', chartType: 'bar', layoutJson: '{"x":0,"y":0,"w":4,"h":8}' }]
    const all = resolveAllDeviceLayouts(legacy, 'mobile')
    expect(all.customized).toEqual({ screen: false, mobile: true })
    expect(all.mobile.get('a')).toMatchObject({ x: 0, w: 4, h: 8 })
    expect(all.pc.get('a')).toMatchObject({ x: 0, w: 12, h: 8 })
    expect(all.screen.get('a')).toMatchObject({ x: 0, w: 24, h: 8 })
  })

  it('大屏超出一屏判定：1080P 下约 30 行内放得下，40 行提示超屏', () => {
    expect(screenContentHeight([{ y: 0, h: 28 }])).toBeLessThan(1080)
    expect(isScreenOverflow([{ y: 0, h: 28 }], 1080)).toBe(false)
    expect(isScreenOverflow([{ y: 0, h: 40 }], 1080)).toBe(true)
    expect(isScreenOverflow([{ y: 0, h: 40 }], 2160)).toBe(false)
  })

  it('parsePanelConfig：旧配置自动补三端默认设置，继承旧 refreshSeconds', () => {
    const legacy = parsePanelConfig('{"version":2,"refreshSeconds":60}')
    expect(legacy.devices.pc).toMatchObject({ enabled: true, theme: 'light' })
    expect(legacy.devices.screen).toMatchObject({ enabled: true, theme: 'dark', designWidth: 1920, designHeight: 1080, refreshSeconds: 60 })
    expect(legacy.devices.mobile).toMatchObject({ enabled: true, theme: 'light' })

    const custom = parsePanelConfig('{"version":2,"devices":{"mobile":{"enabled":false,"theme":"dark"},"screen":{"designWidth":3840,"designHeight":2160}}}')
    expect(custom.devices.mobile).toMatchObject({ enabled: false, theme: 'dark' })
    expect(custom.devices.screen).toMatchObject({ enabled: true, designWidth: 3840, designHeight: 2160 })
  })
})
