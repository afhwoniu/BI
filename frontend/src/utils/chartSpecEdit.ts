/**
 * 修改图表定义（ChartSpec v2）时需要「连带一起改」的操作。纯函数，直接改传入的定义，不碰界面。
 */
import type { ChartSpecMeasure, ChartSpecV2 } from '@/api/chart'

/** 度量在查询里的名字：别名，没有别名用字段名（与后端 ChartQueryEngine.ResolveAlias 一致） */
export const measureKey = (m: Pick<ChartSpecMeasure, 'alias' | 'field'>): string => m.alias || m.field

const escapeRegExp = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')

/**
 * 改度量的显示名称。
 * 表格的列设置、条件格式、排序依据都是按这个名字对应的，其它计算度量的公式里 [[名字]] 引用的也是它，
 * 所以改名时要一起改，不然那些设置就对不上了（列宽、数据条悄悄失效，公式报「找不到度量」）。
 * measure 必须是 spec.measures 里的那一个（按引用区分自己和别的度量）。
 */
export function renameMeasureAlias(
  spec: Pick<ChartSpecV2, 'measures' | 'table' | 'sort'>,
  measure: ChartSpecMeasure,
  alias: string
): void {
  const oldKey = measureKey(measure)
  measure.alias = alias
  const newKey = measureKey(measure)
  if (!oldKey || oldKey === newKey) return
  const table = spec.table
  if (table) {
    for (const c of table.columns || []) if (c.key === oldKey) c.key = newKey
    for (const r of table.rules || []) if (r.key === oldKey) r.key = newKey
  }
  if (spec.sort?.field === oldKey) spec.sort.field = newKey
  // 后端按不分大小写匹配 [[名字]]，这里也一样
  for (const other of spec.measures) {
    if (other === measure || other.agg !== 'formula' || !other.formula) continue
    const re = new RegExp(`\\[\\[${escapeRegExp(oldKey)}\\]\\]`, 'gi')
    if (re.test(other.formula)) other.formula = other.formula.replace(re, `[[${newKey}]]`)
  }
}
