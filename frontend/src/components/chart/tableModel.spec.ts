import { describe, it, expect } from 'vitest'
import { applyColumnSettings, bodyRows, headerRows } from './tableModel'
import type { ChartTableColumn, ChartTableCell, ChartTableResult } from '@/api/chart'

const col = (key: string, extra: Partial<ChartTableColumn> = {}): ChartTableColumn =>
  ({ key, label: key, kind: 'measure', measureKey: key, ...extra })
const dim = (i: number): ChartTableColumn => ({ key: `dim:${i}`, label: '维度', kind: 'dim' })
const cell = (c: number, key: string, value: any, extra: Partial<ChartTableCell> = {}): ChartTableCell =>
  ({ col: c, key, value, rowSpan: 1, colSpan: 1, isLabel: false, ...extra })

describe('tableModel：表头、隐藏列与列设置（与后端导出同一套规则）', () => {
  it('单层表头：维度左对齐、度量右对齐、序号居中；设置了对齐的用设置', () => {
    const head = headerRows([dim(0), col('人次'), col('rownum', { kind: 'rownum' }), col('费用', { align: 'Center' })])
    expect(head).toHaveLength(1)
    expect(head[0].map(h => [h.label, h.colStart, h.colSpan, h.rowSpan, h.align])).toEqual([
      ['维度', 0, 1, 1, 'left'], ['人次', 1, 1, 1, 'right'], ['rownum', 2, 1, 1, 'center'], ['费用', 3, 1, 1, 'center']
    ])
  })

  it('两层表头：分组名横跨相邻的同组列，没有分组的列纵向占两行', () => {
    const [top, second] = headerRows([dim(0), col('人次'), col('药费', { group: '费用' }), col('检查费', { group: '费用' }), col('占比', { group: '' })])
    expect(top.map(h => [h.label, h.colStart, h.colSpan, h.rowSpan, h.align])).toEqual([
      ['维度', 0, 1, 2, 'left'], ['人次', 1, 1, 2, 'right'], ['费用', 2, 2, 1, 'center'], ['占比', 4, 1, 2, 'right']
    ])
    expect(second.map(h => [h.label, h.colStart, h.colSpan, h.rowSpan])).toEqual([['药费', 2, 1, 1], ['检查费', 3, 1, 1]])
  })

  it('表体：隐藏列上的格不画；斑马纹按数据行交替，小计、合计行不参与；数据行序号单独数', () => {
    const table: ChartTableResult = {
      mode: 'group', dataRowCount: 2, zebra: true,
      columns: [dim(0), dim(1), col('人次'), col('均价', { hidden: true })],
      rows: [
        { kind: 'data', level: 0, category: '内科', cells: [cell(0, 'dim:0', '内科', { rowSpan: 2 }), cell(1, 'dim:1', '甲'), cell(2, '人次', 30), cell(3, '均价', 100)] },
        { kind: 'data', level: 0, category: '内科', cells: [cell(1, 'dim:1', '乙'), cell(2, '人次', 20), cell(3, '均价', 200)] },
        { kind: 'subtotal', level: 1, cells: [cell(1, 'label', '小计', { isLabel: true }), cell(2, '人次', 50)] },
        { kind: 'total', level: 0, cells: [cell(0, 'label', '合计', { colSpan: 2, isLabel: true }), cell(2, '人次', 50)] }
      ]
    }
    const shape = (r: ReturnType<typeof bodyRows>[number]) => [r.kind, r.dataIndex, r.zebra, r.cells.map(c => [c.cell.col, c.colSpan, c.rowSpan])]
    expect(bodyRows(table, table.columns, true).map(shape)).toEqual([
      ['data', 0, false, [[0, 1, 2], [1, 1, 1], [2, 1, 1]]],
      ['data', 1, true, [[1, 1, 1], [2, 1, 1]]],
      ['subtotal', -1, false, [[1, 1, 1], [2, 1, 1]]],
      ['total', -1, false, [[0, 2, 1], [2, 1, 1]]]
    ])
    expect(bodyRows(table, table.columns, false).map(r => r.zebra)).toEqual([false, false, false, false])
  })

  it('列设置按定义里最新的算（设计器里改了设置还没重新查询）：隐藏、宽度、对齐、上级表头', () => {
    const [a, b, c] = applyColumnSettings(
      [col('人次', { hidden: true, width: 100 }), col('费用', { group: '收入', align: 'right' }), col('占比', { width: 80 })],
      [{ key: '人次', hidden: false, width: 140, align: ' LEFT ' }, { key: ' 费用', group: '', align: '' }]
    )
    expect(a).toMatchObject({ hidden: false, width: 140, align: 'left' })
    // 设置了这一列但留空 = 改回默认
    expect(b).toMatchObject({ group: null, align: null })
    // 没有设置的列保持查询结果里的
    expect(c).toMatchObject({ width: 80 })
    expect(applyColumnSettings([col('人次')], undefined)).toEqual([col('人次')])
  })
})
