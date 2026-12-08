import { compact, correctBounds } from 'grid-layout-plus/es/helpers/common.mjs'

/**
 * 面板网格参数。面板编辑器、预览页、大屏共用这一份——
 * 以前三处各写一套（同一个"大屏"面板，编辑器按 20px 行高、预览页按 20px、大屏页按 24px），
 * 编辑时看到的和实际显示的对不上。
 */
export interface PanelGridConfig {
  colNum: number
  rowHeight: number
  /** [水平间距, 垂直间距] */
  margin: [number, number]
}

export const PANEL_GRID: Record<string, PanelGridConfig> = {
  pc_dashboard: { colNum: 12, rowHeight: 30, margin: [10, 10] },
  big_screen: { colNum: 24, rowHeight: 24, margin: [8, 8] },
  mobile: { colNum: 4, rowHeight: 40, margin: [8, 8] }
}

export const getPanelGrid = (panelType?: string | null): PanelGridConfig =>
  PANEL_GRID[panelType || ''] || PANEL_GRID.pc_dashboard

export interface PanelLayoutItem {
  i: string
  x: number
  y: number
  w: number
  h: number
  static?: boolean
  [key: string]: any
}

const clamp = (v: number, min: number, max: number) => Math.min(max, Math.max(min, v))

/**
 * 把保存的布局整理成合法、不越界、不重叠、向上紧凑的排布。
 * 用的是网格组件自己的 correctBounds / compact：编辑器加载时就是这样处理的，
 * 展示页面按同一规则定位，所见即所得（旧数据缺 x/y、面板类型改过列数的也能正常显示）。
 */
export function normalizePanelLayout<T extends PanelLayoutItem>(items: T[], colNum: number): T[] {
  const fixed = items.map((item) => {
    const w = clamp(Math.round(Number(item.w) || 1), 1, colNum)
    return {
      ...item,
      x: clamp(Math.round(Number(item.x) || 0), 0, colNum - w),
      y: Math.max(0, Math.round(Number(item.y) || 0)),
      w,
      h: Math.max(1, Math.round(Number(item.h) || 1))
    }
  })
  return compact(correctBounds(fixed, { cols: colNum }), true) as T[]
}

/**
 * CSS Grid 的显式定位。与网格组件的几何完全一致：
 * 列宽 = (容器宽 - (列数-1)×水平间距) / 列数，行高固定，跨 w 列 = w×列宽 + (w-1)×间距。
 */
export function gridAreaStyle(item: { x: number; y: number; w: number; h: number }) {
  return {
    gridColumn: `${item.x + 1} / span ${item.w}`,
    gridRow: `${item.y + 1} / span ${item.h}`
  }
}

/** 网格容器的 CSS 变量：grid-template-columns: repeat(var(--cols), 1fr); grid-auto-rows: var(--row-h); gap: var(--gap-y) var(--gap-x) */
export function panelGridVars(grid: PanelGridConfig) {
  return {
    '--cols': String(grid.colNum),
    '--row-h': `${grid.rowHeight}px`,
    '--gap-x': `${grid.margin[0]}px`,
    '--gap-y': `${grid.margin[1]}px`
  }
}

/** 新加的图表放在最下面一行（不留空隙） */
export function nextLayoutY(items: PanelLayoutItem[]): number {
  return items.reduce((max, it) => Math.max(max, it.y + it.h), 0)
}

/** 新加图表的默认尺寸：按图表类型给合适的宽高（以 12 列为基准，其它列数按比例换算） */
export function defaultItemSize(chartType: string, colNum: number): { w: number; h: number } {
  if (colNum <= 4) return { w: colNum, h: 8 }
  const unit = colNum / 12
  switch (chartType) {
    case 'kpi':
      return { w: Math.round(3 * unit), h: 6 }
    case 'gauge':
    case 'pie':
    case 'donut':
    case 'funnel':
      return { w: Math.round(4 * unit), h: 9 }
    case 'table':
    case 'heatmap':
      return { w: Math.round(6 * unit), h: 14 }
    default:
      return { w: Math.round(6 * unit), h: 9 }
  }
}
