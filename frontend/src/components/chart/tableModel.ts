/**
 * 表格的展示结构（纯函数）。表头、列设置折算的规则与后端 TableExporter 相同：
 * 页面上画的表头、隐藏列的效果，就是导出的 Excel 里的样子。
 */
import type { ChartTableColumn, ChartTableCell, ChartTableRow, ChartTableResult, TableSpecColumn } from '@/api/chart'

/** 这一列表头和单元格的对齐：设置了的用设置；否则序号居中、维度左对齐、度量右对齐 */
export function alignOf(column: ChartTableColumn): 'left' | 'center' | 'right' {
  const a = String(column.align || '').toLowerCase()
  if (a === 'left' || a === 'center' || a === 'right') return a
  if (column.kind === 'rownum') return 'center'
  return column.kind === 'dim' ? 'left' : 'right'
}

export interface HeaderCell {
  key: string
  label: string
  /** 从显示列的第几列开始 */
  colStart: number
  colSpan: number
  rowSpan: number
  align: 'left' | 'center' | 'right'
}

/**
 * 表头行（与后端 BuildHeaderRows 同样的规则）：
 * 有上级分组时是两层：上层是分组名，横跨它下面的各个列；没有分组的列在上一层纵向占两行。否则只有一层。
 * 传入的是露出来的列（隐藏的已去掉）。
 */
export function headerRows(columns: ChartTableColumn[]): HeaderCell[][] {
  if (!columns.some(c => c.group)) {
    return [columns.map((c, i) => ({ key: c.key, label: c.label, colStart: i, colSpan: 1, rowSpan: 1, align: alignOf(c) }))]
  }
  const top: HeaderCell[] = []
  const second: HeaderCell[] = []
  let i = 0
  while (i < columns.length) {
    const group = columns[i].group
    if (!group) {
      top.push({ key: columns[i].key, label: columns[i].label, colStart: i, colSpan: 1, rowSpan: 2, align: alignOf(columns[i]) })
      i++
      continue
    }
    let j = i
    while (j < columns.length && columns[j].group === group) j++
    top.push({ key: `group:${i}`, label: group, colStart: i, colSpan: j - i, rowSpan: 1, align: 'center' })
    for (let k = i; k < j; k++) second.push({ key: columns[k].key, label: columns[k].label, colStart: k, colSpan: 1, rowSpan: 1, align: alignOf(columns[k]) })
    i = j
  }
  return [top, second]
}

export interface BodyCell {
  cell: ChartTableCell
  colSpan: number
  rowSpan: number
}

export interface BodyRow {
  /** 在 table.rows 里的序号 */
  index: number
  row: ChartTableRow
  kind: string
  /** 在数据行里的序号（从 0 起）；小计、合计行为 -1 */
  dataIndex: number
  cells: BodyCell[]
  zebra: boolean
}

/**
 * 表体各行要画的单元格。后端只给"从左到右不重复的格"（被上方纵向合并覆盖的位置不占位，与 HTML 的 rowspan 一致），
 * 这里再按隐藏的列折算：整段都在隐藏列上的格不画，横跨几列的格只按露出来的列数占位。
 * 斑马纹按数据行交替（第 2、4…个数据行），小计、合计行不参与，与导出一致。
 */
export function bodyRows(table: ChartTableResult, columns: ChartTableColumn[], zebra: boolean): BodyRow[] {
  const shown = columns.map(c => !c.hidden)
  let dataNo = 0
  return table.rows.map((row, index) => {
    const isData = row.kind === 'data'
    if (isData) dataNo++
    const cells: BodyCell[] = []
    for (const cell of row.cells) {
      let colSpan = 0
      for (let c = cell.col; c < cell.col + cell.colSpan && c < shown.length; c++) if (shown[c]) colSpan++
      if (colSpan > 0) cells.push({ cell, colSpan, rowSpan: cell.rowSpan })
    }
    return { index, row, kind: row.kind, dataIndex: isData ? dataNo - 1 : -1, cells, zebra: zebra && isData && dataNo % 2 === 0 }
  })
}

const has = (v: any) => v !== undefined && v !== null

/**
 * 设计器里改了列设置（隐藏 / 宽度 / 对齐 / 上级表头）后，定义变了但查询结果还没重新取：
 * 按定义里最新的设置显示，改一下立刻能看到效果，不用等重新查询。折算规则与后端 TableModelBuilder 一致。
 */
export function applyColumnSettings(columns: ChartTableColumn[], settings?: TableSpecColumn[] | null): ChartTableColumn[] {
  if (!settings?.length) return columns
  const byKey = new Map<string, TableSpecColumn>()
  for (const s of settings) if (s?.key) byKey.set(String(s.key).trim(), s)
  return columns.map(c => {
    const key = c.measureKey ? c.measureKey.trim() : ''
    const s = key ? byKey.get(key) : undefined
    if (!s) return c
    return {
      ...c,
      hidden: has(s.hidden) ? !!s.hidden : c.hidden,
      width: has(s.width) ? s.width : c.width,
      // 设置了这一列但留空 = 改回默认（与后端一致：空的对齐、分组名按"没有"算）
      align: has(s.align) ? (String(s.align).trim().toLowerCase() || null) : c.align,
      group: has(s.group) ? (String(s.group).trim() || null) : c.group
    }
  })
}
