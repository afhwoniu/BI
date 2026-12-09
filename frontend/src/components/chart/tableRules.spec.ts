import { describe, it, expect } from 'vitest'
import { DEFAULT_HIGHLIGHT, DEFAULT_RULE_COLOR, DEFAULT_SCALE_LOW, decorateCells, matches, normalizeRuleType, ruleAppliesTo, scalePosition } from './tableRules'
import type { ChartTableColumn, ChartTableCell, ChartTableResult, TableSpecRule } from '@/api/chart'

const dim: ChartTableColumn = { key: 'dim:0', label: '科室', kind: 'dim' }
const cnt: ChartTableColumn = { key: '人次', label: '人次', kind: 'measure', measureKey: '人次' }
const fee: ChartTableColumn = { key: '费用', label: '费用', kind: 'measure', measureKey: '费用' }
const cell = (c: number, key: string, value: any, extra: Partial<ChartTableCell> = {}): ChartTableCell =>
  ({ col: c, key, value, rowSpan: 1, colSpan: 1, isLabel: false, ...extra })

// 内科 甲 30、内科 乙 20、小计 50、合计 95；费用 100 / 300
const [r1c, r2c, r3c, r4c] = [cell(1, '人次', 30), cell(1, '人次', 20), cell(1, '人次', 50), cell(1, '人次', 95)]
const [f1, f2] = [cell(2, '费用', 100), cell(2, '费用', 300)]
const table: ChartTableResult = {
  mode: 'group', dataRowCount: 2, columns: [dim, cnt, fee],
  rows: [
    { kind: 'data', level: 0, category: '内科', cells: [cell(0, 'dim:0', '内科'), r1c, f1] },
    { kind: 'data', level: 0, category: '内科', cells: [cell(0, 'dim:0', '内科'), r2c, f2] },
    { kind: 'subtotal', level: 1, cells: [cell(0, 'dim:0', '小计', { isLabel: true }), r3c] },
    { kind: 'total', level: 0, cells: [cell(0, 'dim:0', '合计', { isLabel: true }), r4c] }
  ]
}

describe('tableRules：条件格式的判定（与后端导出同一套规则）', () => {
  it('类型与作用列：按度量别名，忽略大小写和首尾空格；维度列、没填别名的规则不算', () => {
    expect(['ColorScale', 'highlight', 'xyz', null, ''].map(normalizeRuleType)).toEqual(['colorScale', 'highlight', 'dataBar', 'dataBar', 'dataBar'])
    expect(ruleAppliesTo({ key: ' 人次 ' }, cnt)).toBe(true)
    expect(ruleAppliesTo({ key: '费用' }, cnt)).toBe(false)
    expect(ruleAppliesTo({ key: '科室' }, dim)).toBe(false)
    expect(ruleAppliesTo({ key: '' }, cnt)).toBe(false)
  })

  it('阈值比较：没填阈值的不命中，between 含两端', () => {
    const r = (operator: string, value: any, value2: any = null): TableSpecRule => ({ key: '人次', type: 'highlight', operator, value, value2 })
    expect(matches(r('<', 0), -0.5)).toBe(true)
    expect(matches(r('<', 0), 0)).toBe(false)
    expect(matches(r('<=', 0), 0)).toBe(true)
    expect(matches(r('>=', 10), 10)).toBe(true)
    expect(matches(r('=', 0.1), 0.1)).toBe(true)
    expect(matches(r('!=', 0.1), 0.1)).toBe(false)
    expect(matches(r('between', 10, 20), 20)).toBe(true)
    expect(matches(r('between', 10, 20), 20.01)).toBe(false)
    expect(matches(r('>', null), 100)).toBe(false)
  })

  it('色阶位置：按最小值到最大值算，全部相同按满格', () => {
    expect(scalePosition(15, 10, 20)).toBe(0.5)
    expect(scalePosition(25, 10, 20)).toBe(1)
    expect(scalePosition(5, 5, 5)).toBe(1)
  })

  it('高亮优先于数据条和色阶，并且对小计、合计行同样生效', () => {
    const rules: TableSpecRule[] = [
      { key: '人次', type: 'highlight', operator: '>', value: 40, color: '#FF0000' },
      { key: '人次', type: 'dataBar' },
      { key: '费用', type: 'colorScale', color: '#5470C6' }
    ]
    const deco = decorateCells(table, table.columns, rules, false)
    expect(deco.get(r3c)).toEqual({ color: '#FF0000' })
    expect(deco.get(r4c)).toEqual({ color: '#FF0000' })
    // 数据行没到阈值：画数据条，刻度是数据行里的 20 到 30
    const tint = 'color-mix(in srgb, #5470C6 60%, transparent)'
    // 条的长短跟 Excel 的数据条一致：最小的 10%、最大的 90%
    expect(deco.get(r1c)).toEqual({ background: `linear-gradient(90deg, ${tint} 90%, transparent 90%)` })
    expect(deco.get(r2c)).toEqual({ background: `linear-gradient(90deg, ${tint} 10%, transparent 10%)` })
    // 小计、合计行不画数据条、色阶
    expect(deco.has(f1)).toBe(true)
    expect(deco.size).toBe(6)   // 合计行、小计行各 1 格高亮，数据行 2 格数据条、2 格色阶
  })

  it('色阶：浅色卡片向默认的浅蓝过渡，深色卡片向背景过渡', () => {
    const scale: TableSpecRule[] = [{ key: '费用', type: 'colorScale' }]
    const tint = `color-mix(in srgb, ${DEFAULT_RULE_COLOR} 60%, transparent)`
    expect(decorateCells(table, table.columns, scale, false).get(f1)).toEqual({ background: `color-mix(in srgb, ${tint} 0%, ${DEFAULT_SCALE_LOW})` })
    expect(decorateCells(table, table.columns, scale, true).get(f2)).toEqual({ background: `color-mix(in srgb, ${tint} 100%, transparent)` })
    // 自己填的浅端颜色优先
    const custom = decorateCells(table, table.columns, [{ key: '费用', type: 'colorScale', bgColor: '#FFF4E5' }], false).get(f1)
    expect(custom).toEqual({ background: `color-mix(in srgb, ${tint} 0%, #FFF4E5)` })
  })

  it('高亮的默认颜色：都没填时文字用红色；只填了背景就不改文字颜色', () => {
    const none = decorateCells(table, table.columns, [{ key: '人次', type: 'highlight', operator: '>', value: 40 }], false)
    expect(none.get(r3c)).toEqual({ color: DEFAULT_HIGHLIGHT })
    const bgOnly = decorateCells(table, table.columns, [{ key: '人次', type: 'highlight', operator: '>', value: 40, bgColor: '#FFF4E5' }], false)
    expect(bgOnly.get(r4c)).toEqual({ background: '#FFF4E5' })
    expect(bgOnly.has(r1c)).toBe(false)
  })

  it('隐藏列、维度列不参与；没有规则时什么都不画', () => {
    expect(decorateCells(table, [dim, cnt, { ...fee, hidden: true }], [{ key: '费用', type: 'dataBar' }], false).size).toBe(0)
    expect(decorateCells(table, table.columns, [{ key: '科室', type: 'dataBar' }], false).size).toBe(0)
    expect(decorateCells(table, table.columns, undefined, false).size).toBe(0)
    expect(decorateCells(null, table.columns, [{ key: '人次', type: 'dataBar' }], false).size).toBe(0)
  })
})
