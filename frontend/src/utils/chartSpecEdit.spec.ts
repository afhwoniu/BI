/**
 * 改度量显示名称时的连带修改：表格的列设置、条件格式、排序、公式里的引用。
 */
import { describe, expect, it } from 'vitest'
import type { ChartSpecV2 } from '@/api/chart'
import { measureKey, renameMeasureAlias } from './chartSpecEdit'

function fixture() {
  return {
    measures: [
      { field: 'cost', alias: '总费用', agg: 'sum' },
      { field: 'visits', alias: '就诊人次', agg: 'sum' },
      { field: '', alias: '人均费用', agg: 'formula', formula: '[[总费用]] / NULLIF([[就诊人次]], 0)' }
    ],
    table: {
      columns: [{ key: '总费用', width: 120 }, { key: '就诊人次' }],
      rules: [{ key: '总费用', type: 'dataBar' }, { key: '就诊人次', type: 'highlight' }]
    },
    sort: { field: '总费用', dir: 'desc' }
  } as unknown as ChartSpecV2
}

describe('改度量的显示名称', () => {
  it('列设置、条件格式、排序依据、别的公式里的引用都跟着改名', () => {
    const spec = fixture()
    renameMeasureAlias(spec, spec.measures[0], '费用合计')
    expect(spec.measures[0].alias).toBe('费用合计')
    expect(spec.table?.columns?.map(c => c.key)).toEqual(['费用合计', '就诊人次'])
    expect(spec.table?.rules?.map(r => r.key)).toEqual(['费用合计', '就诊人次'])
    expect(spec.sort?.field).toBe('费用合计')
    // 列宽这些设置还在
    expect(spec.table?.columns?.[0]?.width).toBe(120)
    expect(spec.measures[2].formula).toBe('[[费用合计]] / NULLIF([[就诊人次]], 0)')
  })

  it('只改引用了这个度量的公式；公式里对大小写不敏感', () => {
    const spec = {
      measures: [
        { field: 'a', alias: 'Cost', agg: 'sum' },
        { field: 'b', alias: 'Visits', agg: 'sum' },
        { field: '', alias: 'PerVisit', agg: 'formula', formula: '[[cost]] / NULLIF([[Visits]], 0) + [[COST]]' }
      ],
      table: null,
      sort: null
    } as unknown as ChartSpecV2
    renameMeasureAlias(spec, spec.measures[0], 'Fee')
    expect(spec.measures[2].formula).toBe('[[Fee]] / NULLIF([[Visits]], 0) + [[Fee]]')
  })

  it('名称清空后用字段名；名称没变时什么都不动', () => {
    const spec = fixture()
    renameMeasureAlias(spec, spec.measures[0], '')
    expect(measureKey(spec.measures[0])).toBe('cost')
    expect(spec.table?.columns?.[0]?.key).toBe('cost')
    expect(spec.measures[2].formula).toBe('[[cost]] / NULLIF([[就诊人次]], 0)')

    const before = JSON.stringify(spec)
    renameMeasureAlias(spec, spec.measures[1], '就诊人次')
    expect(JSON.stringify(spec)).toBe(before)
  })

  it('没有表格配置、没有排序的图表也能改', () => {
    const spec = { measures: [{ field: 'x', alias: '甲', agg: 'count' }], table: null, sort: null } as unknown as ChartSpecV2
    expect(() => renameMeasureAlias(spec, spec.measures[0], '乙')).not.toThrow()
    expect(spec.measures[0].alias).toBe('乙')
  })
})
