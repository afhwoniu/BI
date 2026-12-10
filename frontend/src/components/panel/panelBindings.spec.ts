/**
 * 筛选绑定矩阵（面板设计器「筛选器」页签里的 图表 × 筛选器 表格）用到的两段纯逻辑。
 */
import { describe, expect, it } from 'vitest'
import { bindingCellState, countMissingBindings } from './panelConfig'

const time = { id: 'time', role: 'time' as const }
const org = { id: 'org', role: 'org' as const }
const custom = { id: 'fr_1', role: 'custom' as const }

describe('筛选绑定单元格的状态', () => {
  it('指定了字段就是已绑定，不管什么角色', () => {
    expect(bindingCellState(time, 'visit_date')).toBe('bound')
    expect(bindingCellState(custom, 'ward')).toBe('bound')
  })

  it('时间/机构/科室/医生这类标准角色没指定字段：自动匹配，不算漏绑', () => {
    expect(bindingCellState(time, undefined)).toBe('auto')
    expect(bindingCellState(org, '')).toBe('auto')
  })

  it('自定义角色没指定字段：这个筛选器对该图不生效，要提醒', () => {
    expect(bindingCellState(custom, undefined)).toBe('missing')
    expect(bindingCellState(custom, '')).toBe('missing')
  })
})

describe('未生效的格数', () => {
  it('只数自定义角色里没绑定字段的格', () => {
    const roles = [time, org, custom]
    const charts: Array<{ bindings: Record<string, string> }> = [
      { bindings: { fr_1: 'ward' } },       // 已绑定
      { bindings: {} },                     // 自定义角色没绑定：算 1 处；time、org 是自动匹配，不算
      { bindings: { time: 'visit_date' } }  // 仍然算 1 处
    ]
    expect(countMissingBindings(roles, charts)).toBe(2)
  })

  it('没有自定义角色或没有图表时是 0', () => {
    expect(countMissingBindings([time, org], [{ bindings: {} }])).toBe(0)
    expect(countMissingBindings([custom], [])).toBe(0)
  })
})
