/**
 * 表格的行切片与行数形状（报表长表格自动跨页用）：每一页只画自己那一段，段与段拼起来就是整张表。
 */
import { describe, it, expect } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import TableChart from './TableChart.vue'
import { bodyRows, sliceBodyRows, tableFontSizePt, tableShape } from './tableModel'
import type { ChartQueryResult, ChartTableColumn, ChartTableCell, ChartTableResult } from '@/api/chart'

const columns: ChartTableColumn[] = [{ key: 'dim:0', label: '科室', kind: 'dim' }, { key: 'dim:1', label: '医生', kind: 'dim' }, { key: '人次', label: '人次', kind: 'measure', measureKey: '人次' }]
const c = (col: number, key: string, value: any, rowSpan = 1): ChartTableCell => ({ col, key, value, rowSpan, colSpan: 1, isLabel: false })

/** 分组表：两个科室各两个医生、每个医生一行；科室纵向合并 3 行（两行数据 + 一行小计），最后是合计 */
const group: ChartTableResult = {
  mode: 'group', dataRowCount: 4, zebra: false, columns,
  rows: [
    { kind: 'data', level: 0, category: '内科', cells: [c(0, 'dim:0', '内科', 3), c(1, 'dim:1', '甲'), c(2, '人次', 30)] },
    { kind: 'data', level: 0, category: '内科', cells: [c(1, 'dim:1', '乙'), c(2, '人次', 20)] },
    { kind: 'subtotal', level: 1, cells: [c(1, 'label', '小计'), c(2, '人次', 50)] },
    { kind: 'data', level: 0, category: '外科', cells: [c(0, 'dim:0', '外科', 3), c(1, 'dim:1', '丙'), c(2, '人次', 5)] },
    { kind: 'data', level: 0, category: '外科', cells: [c(1, 'dim:1', '丁'), c(2, '人次', 8)] },
    { kind: 'subtotal', level: 1, cells: [c(1, 'label', '小计'), c(2, '人次', 13)] },
    { kind: 'total', level: 0, cells: [c(0, 'label', '合计'), c(2, '人次', 63)] }
  ]
}
const rows = bodyRows(group, columns, false)
const resultOf = (table: ChartTableResult): ChartQueryResult => ({ table, categories: [], series: [], rawData: [] })
/** 每行画的格：[列, 值, 纵向跨几行] */
const line = (r: ReturnType<typeof sliceBodyRows>[number]) => r.cells.map(x => [x.cell.col, x.cell.value, x.rowSpan])

describe('sliceBodyRows：按最终显示的行切片', () => {
  it('整张表原样；越界的区间自动收住', () => {
    expect(sliceBodyRows(rows, 0, rows.length).map(line)).toEqual(rows.map(line))
    expect(sliceBodyRows(rows, -5, 999).map(line)).toEqual(rows.map(line))
    expect(sliceBodyRows(rows, 3, 3)).toEqual([])
    expect(sliceBodyRows(rows, 5, 2)).toEqual([])
  })

  it('切口落在纵向合并的格中间：后一段的第一行补上这个格，只占本段内的行数', () => {
    // 第 2、3 行：内科的合并格从第 1 行开始、本来跨 3 行——切出来只剩 2 行，并且补到第 2 行上
    expect(sliceBodyRows(rows, 1, 3).map(line)).toEqual([
      [[0, '内科', 2], [1, '乙', 1], [2, 20, 1]],
      [[1, '小计', 1], [2, 50, 1]]
    ])
    // 段的末尾截断了合并格：只占本段内的行数
    expect(sliceBodyRows(rows, 3, 4).map(line)).toEqual([[[0, '外科', 1], [1, '丙', 1], [2, 5, 1]]])
  })

  it('每一段拼起来还是整张表：行的顺序、种类、斑马纹都不变', () => {
    const cuts = [0, 1, 3, 5, 7]
    const put = cuts.slice(0, -1).flatMap((from, i) => sliceBodyRows(rows, from, cuts[i + 1]!))
    expect(put.map(r => [r.index, r.kind, r.dataIndex, r.zebra])).toEqual(rows.map(r => [r.index, r.kind, r.dataIndex, r.zebra]))
    // 切片不改原来的行
    expect(rows[0]!.cells[0]!.rowSpan).toBe(3)
  })

  it('只有一段里自己开始的合并格不受影响', () => {
    // 第 4—6 行是一整组（外科跨 3 行）：原样
    expect(sliceBodyRows(rows, 3, 6).map(line)).toEqual([3, 4, 5].map(i => line(rows[i]!)))
  })
})

describe('tableShape：这张表画出来有多少行', () => {
  it('表体行数含小计、合计；表头几行跟着列设置；最后是合计行记 1；小计行记下排在第几行', () => {
    expect(tableShape({ table: group } as ChartQueryResult, null)).toEqual({ rows: 7, head: 1, footer: 1, subtotals: [2, 5] })
    // 后两列带了上级表头：两层表头
    const two: ChartTableResult = {
      ...group,
      columns: [columns[0]!, { ...columns[1]!, measureKey: '医生数', group: '门诊' }, { ...columns[2]!, group: '门诊' }]
    }
    expect(tableShape({ table: two } as ChartQueryResult, null)).toEqual({ rows: 7, head: 2, footer: 1, subtotals: [2, 5] })
    // 设计器里把带上级表头的列都隐藏了：表头变回一层（设置按度量的键匹配）
    const hidden = { table: { columns: [{ key: '医生数', hidden: true }, { key: '人次', hidden: true }] } }
    expect(tableShape({ table: two } as ChartQueryResult, hidden)!.head).toBe(1)
    // 只隐藏其中一个：另一列还带着上级表头，还是两层
    expect(tableShape({ table: two } as ChartQueryResult, { table: { columns: [{ key: '人次', hidden: true }] } })!.head).toBe(2)
    // 没有合计行
    expect(tableShape({ table: { ...group, rows: group.rows.slice(0, 6) } } as ChartQueryResult, null)).toEqual({ rows: 6, head: 1, footer: 0, subtotals: [2, 5] })
  })

  it('旧后端没有表格模型：按「类别 × 度量」的简单表算（没有小计行）；没有结果返回 null', () => {
    expect(tableShape({ categories: ['甲', '乙'], series: [{ name: '人次', data: [1, 2] }], kpi: { current: 3 } } as ChartQueryResult, null)).toEqual({ rows: 3, head: 1, footer: 1, subtotals: [] })
    expect(tableShape({ categories: ['甲'], series: [{ name: '人次', data: [1] }] } as ChartQueryResult, null)).toEqual({ rows: 1, head: 1, footer: 0, subtotals: [] })
    expect(tableShape(null, null)).toBeNull()
  })
})

describe('tableFontSizePt：固定行高时的字号', () => {
  it('放得下用元素上的字号；放不下压到行高放得下为止，最小 6 磅', () => {
    // 8 毫米 ≈ 30 像素：10.5 磅（14 像素）放得下
    expect(tableFontSizePt(10.5, 8)).toBe(10.5)
    // 行高 5 毫米 ≈ 19 像素：最多 (19 − 4) × 0.75 ≈ 11.2 磅
    expect(tableFontSizePt(18, 5)).toBe(11)
    // 怎么压都放不下：不小于 6 磅
    expect(tableFontSizePt(18, 1)).toBe(6)
  })
})

describe('固定行高模式下画出来的一段', () => {
  it('只画这一段的行，每行都是行高；表头照常', async () => {
    const html = await renderToString(createSSRApp({
      render: () => h(TableChart, { result: resultOf(group), rowHeightMm: 8, rowRange: [1, 3], fontSizePt: 10.5 })
    }))
    expect(html).toContain('is-fixed-rows')
    expect(html).toContain('--tc-row-h:8mm')
    expect(html).toContain('font-size:10.5pt')
    // 表头
    expect(html).toContain('医生')
    // 第 2、3 行：补上的「内科」、乙、小计
    expect(html).toContain('内科')
    expect(html).toContain('乙')
    expect(html).toContain('小计')
    expect(html).not.toContain('甲')
    expect(html).not.toContain('外科')
    expect(html).not.toContain('合计')
    expect((html.match(/<tr/g) || []).length).toBe(3)
  })

  it('一行都不放的段只有表头；没给行区间时还是整张表', async () => {
    const empty = await renderToString(createSSRApp({ render: () => h(TableChart, { result: resultOf(group), rowHeightMm: 8, rowRange: [0, 0] }) }))
    expect((empty.match(/<tr/g) || []).length).toBe(1)
    const whole = await renderToString(createSSRApp({ render: () => h(TableChart, { result: resultOf(group), rowHeightMm: 8 }) }))
    expect(whole).not.toContain('is-fixed-rows')
    expect((whole.match(/<tr/g) || []).length).toBe(8)
  })
})
