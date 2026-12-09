/**
 * 表格的条件格式（纯函数）。判定与取色的规则和后端 TableRules / TableExporter 一致：
 * 按度量别名作用到列上（交叉表里一个度量的各个列都算）；
 * 数据条、色阶只看数据行（合计不应撑大刻度），每一列按自己的最小值到最大值算；
 * 阈值高亮对小计、合计行同样生效，并且优先于数据条、色阶。
 */
import type { ChartTableColumn, ChartTableCell, ChartTableResult, TableSpecRule } from '@/api/chart'
import { numOf } from './chartFormat'

export type RuleType = 'dataBar' | 'colorScale' | 'highlight'

/** 数据条、色阶的默认主色（渲染器默认色板的首色） */
export const DEFAULT_RULE_COLOR = '#5470C6'
/** 色阶默认的浅端颜色 */
export const DEFAULT_SCALE_LOW = '#EEF3FF'
/** 高亮没有填任何颜色时的默认文字颜色 */
export const DEFAULT_HIGHLIGHT = '#F56C6C'
/** 数据条、色阶只用 60% 的主色：纯色压在数字上，字看不清。导出的 Excel 按同样的比例调 */
export const TINT_RATIO = 0.6

export function normalizeRuleType(type?: string | null): RuleType {
  const t = (type || '').trim().toLowerCase()
  if (t === 'colorscale') return 'colorScale'
  if (t === 'highlight') return 'highlight'
  return 'dataBar'
}

/** 规则是否作用在这一列上（按度量别名，忽略大小写和首尾空格；维度列、序号列没有度量别名） */
export function ruleAppliesTo(rule: TableSpecRule, column: ChartTableColumn): boolean {
  const key = String(rule?.key || '').trim()
  return !!key && !!column?.measureKey && key.toLowerCase() === column.measureKey.trim().toLowerCase()
}

/** 阈值是否命中（没填阈值的规则不命中） */
export function matches(rule: TableSpecRule, value: number): boolean {
  const a = rule?.value
  const b = rule?.value2
  const num = (v: any) => (v === null || v === undefined || v === '' ? NaN : Number(v))
  const lo = num(a)
  const hi = num(b)
  switch (String(rule?.operator || '').trim().toLowerCase()) {
    case '>':
    case 'gt': return !Number.isNaN(lo) && value > lo
    case '>=':
    case 'gte': return !Number.isNaN(lo) && value >= lo
    case '<':
    case 'lt': return !Number.isNaN(lo) && value < lo
    case '<=':
    case 'lte': return !Number.isNaN(lo) && value <= lo
    case '=':
    case '==':
    case 'eq': return !Number.isNaN(lo) && value === lo
    case '!=':
    case '<>':
    case 'ne': return !Number.isNaN(lo) && value !== lo
    case 'between': return !Number.isNaN(lo) && !Number.isNaN(hi) && value >= lo && value <= hi
    default: return false
  }
}

/** 在色阶上的位置（0 到 1）：按最小值、最大值算；全部相同按满格 */
export function scalePosition(value: number, min: number, max: number): number {
  if (!(max > min)) return 1
  return Math.min(1, Math.max(0, (value - min) / (max - min)))
}

export type CellDecoration = {
  /** 文字颜色 */
  color?: string
  /** 背景图层（CSS background 的值） */
  background?: string
}

/**
 * 算出每个单元格的条件格式。键是后端给的单元格对象，渲染时按它取。
 * 颜色用 color-mix 向背景调淡：浅色卡片上等于向白色调淡，与导出一致；深色卡片上向深色调淡，数字仍然看得清。
 */
export function decorateCells(
  table: ChartTableResult | null | undefined,
  columns: ChartTableColumn[],
  rules: TableSpecRule[] | null | undefined,
  dark: boolean
): Map<ChartTableCell, CellDecoration> {
  const result = new Map<ChartTableCell, CellDecoration>()
  const list = (rules || []).filter(r => r?.key && String(r.key).trim())
  if (!table || !list.length) return result

  // 参与条件格式的数值格（"小计""合计"这类文字不算）
  const hits: { cell: ChartTableCell; column: ChartTableColumn; number: number; isData: boolean }[] = []
  for (const row of table.rows) {
    for (const cell of row.cells) {
      const column = columns[cell.col]
      const number = numOf(cell.value)
      if (cell.isLabel || !column || column.hidden || !column.measureKey || number === null) continue
      hits.push({ cell, column, number, isData: row.kind === 'data' })
    }
  }

  const highlighted = new Set<ChartTableCell>()
  for (const h of hits) {
    const rule = list.find(r => normalizeRuleType(r.type) === 'highlight' && ruleAppliesTo(r, h.column) && matches(r, h.number))
    if (!rule) continue
    const color = rule.color || undefined
    const background = rule.bgColor || undefined
    result.set(h.cell, { color: color || (background ? undefined : DEFAULT_HIGHLIGHT), background })
    highlighted.add(h.cell)
  }

  const isVisual = (r: TableSpecRule) => normalizeRuleType(r.type) !== 'highlight'
  const scales = new Map<ChartTableColumn, [number, number]>()
  for (const h of hits) {
    if (!h.isData || !list.some(r => isVisual(r) && ruleAppliesTo(r, h.column))) continue
    const cur = scales.get(h.column)
    scales.set(h.column, cur ? [Math.min(cur[0], h.number), Math.max(cur[1], h.number)] : [h.number, h.number])
  }
  for (const h of hits) {
    if (!h.isData || highlighted.has(h.cell)) continue
    const rule = list.find(r => isVisual(r) && ruleAppliesTo(r, h.column))
    const range = scales.get(h.column)
    if (!rule || !range) continue
    const position = Math.round(scalePosition(h.number, range[0], range[1]) * 100)
    const tint = `color-mix(in srgb, ${rule.color || DEFAULT_RULE_COLOR} ${Math.round(TINT_RATIO * 100)}%, transparent)`
    if (normalizeRuleType(rule.type) === 'dataBar') {
      // 条的长短跟 Excel 的数据条一致（最小的 10%、最大的 90%）：导出的文件和页面上一个样
      const bar = 10 + Math.round(position * 0.8)
      result.set(h.cell, { background: `linear-gradient(90deg, ${tint} ${bar}%, transparent ${bar}%)` })
    } else {
      const low = rule.bgColor || (dark ? 'transparent' : DEFAULT_SCALE_LOW)
      result.set(h.cell, { background: `color-mix(in srgb, ${tint} ${position}%, ${low})` })
    }
  }
  return result
}
