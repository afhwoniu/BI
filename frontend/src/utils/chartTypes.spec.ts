/**
 * 图表类型的公共表，以及按图表类型决定「样式」面板显示哪些开关。
 */
import { describe, expect, it } from 'vitest'
import { CHART_TYPES, chartTypeLabel, isValidSpecAlias, styleCaps } from './chartTypes'

/** 只列出打开的样式项，便于断言 */
function on(type?: string | null): string[] {
  const caps = styleCaps(type)
  return (Object.keys(caps) as (keyof typeof caps)[]).filter(k => caps[k])
}

describe('样式面板按图表类型显示', () => {
  it('每种类型都在公共表里，中文名不重复', () => {
    const values = CHART_TYPES.map(t => t.value)
    expect(new Set(values).size).toBe(values.length)
    expect(chartTypeLabel('pie')).toBe('饼图')
    expect(chartTypeLabel('不认识的')).toBe('不认识的')
    // 验收用到的几张图都要有类型代码
    for (const t of ['bar', 'pie', 'donut', 'gauge', 'heatmap', 'table', 'kpi']) expect(values).toContain(t)
  })

  it('柱状图：六项样式都能用', () => {
    expect(on('bar')).toEqual(['legend', 'label', 'stack', 'xAxisRotate', 'yAxisName', 'animation'])
  })

  it('饼图、环形图：只有图例、数值标签、动效（不再显示 X 轴旋转、堆叠、Y 轴名称）', () => {
    expect(on('pie')).toEqual(['legend', 'label', 'animation'])
    expect(on('donut')).toEqual(['legend', 'label', 'animation'])
  })

  it('条形图的类别在竖轴上：没有 X 轴旋转和 Y 轴名称', () => {
    expect(on('hbar')).toEqual(['legend', 'label', 'animation'])
  })

  it('仪表盘：只有量程上限；漏斗图的标签一直显示，没有开关', () => {
    expect(on('gauge')).toEqual(['gaugeMax', 'animation'])
    expect(on('funnel')).toEqual(['animation'])
  })

  it('热力矩阵：有图例和 X 轴旋转，不能堆叠、没有数值轴名称', () => {
    expect(on('heatmap')).toEqual(['legend', 'xAxisRotate', 'animation'])
  })

  it('表格、KPI 卡、不认识的类型：没有任何样式开关', () => {
    expect(on('table')).toEqual([])
    expect(on('kpi')).toEqual([])
    // 不认识的类型：只剩动效（渲染器对所有 ECharts 图表都认它）
    expect(on('')).toEqual(['animation'])
    expect(on(null)).toEqual(['animation'])
  })
})

describe('度量显示名称是否合法（与后端规则一致）', () => {
  it('中英文、数字、下划线可以', () => {
    expect(isValidSpecAlias('总费用')).toBe(true)
    expect(isValidSpecAlias('avg_cost_2')).toBe(true)
    expect(isValidSpecAlias('人均费用_元')).toBe(true)
  })

  it('空格、括号、横杠、百分号都不行；空名称也不行', () => {
    expect(isValidSpecAlias('总 费用')).toBe(false)
    expect(isValidSpecAlias('费用(元)')).toBe(false)
    expect(isValidSpecAlias('同比-环比')).toBe(false)
    expect(isValidSpecAlias('占比%')).toBe(false)
    expect(isValidSpecAlias('')).toBe(false)
    expect(isValidSpecAlias(null)).toBe(false)
    expect(isValidSpecAlias(undefined)).toBe(false)
  })
})
