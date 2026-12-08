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

// ---------- 手机端布局派生 ----------

/** 展示端：pc 电脑（面板自己的布局）；mobile 手机 */
export type PanelDevice = 'pc' | 'mobile'

/** 手机上各图表类型的最小高度（行数，手机一行 40px），保证看得清 */
const MOBILE_MIN_ROWS: Record<string, number> = { kpi: 5, table: 10, heatmap: 10 }

/**
 * 电脑布局 → 手机布局的起始布局。手机只有 4 列，不能直接按比例缩：
 * 电脑上一排 4 张 KPI（各 3 列）缩到手机每张不到 1 列，数字放不下。
 * 规则：窄的 KPI 卡两张一排（各 2 列），其余图表整行宽；按阅读顺序（先上后下、先左后右）依次排，排满换行。
 * 高度按行高换算（电脑一行 30px、手机一行 40px），并按图表类型给下限。
 * 这只是起始布局，手机端拖动过之后用的是单独保存的布局。
 */
export function deriveMobileLayout<T extends PanelLayoutItem>(items: T[], fromCols: number, fromRowHeight = 30): T[] {
  const mobile = PANEL_GRID.mobile
  const source = normalizePanelLayout(items, fromCols)
  const ordered = [...source].sort((a, b) => (a.y - b.y) || (a.x - b.x))

  const result: T[] = []
  let cursorY = 0
  let cursorX = 0
  let rowH = 0
  for (const item of ordered) {
    const type = String(item.chartType || '')
    // 电脑上宽度不超过三成的 KPI 卡（一排 4 张那种）→ 手机上两张一排；其余都整行宽
    const w = type === 'kpi' && item.w / fromCols <= 0.3 ? 2 : mobile.colNum
    const h = Math.max(MOBILE_MIN_ROWS[type] || 8, Math.round(item.h * fromRowHeight / mobile.rowHeight))
    if (cursorX + w > mobile.colNum) {
      cursorY += rowH
      cursorX = 0
      rowH = 0
    }
    result.push({ ...item, x: cursorX, y: cursorY, w, h })
    cursorX += w
    rowH = Math.max(rowH, h)
  }
  return normalizePanelLayout(result, mobile.colNum)
}

/**
 * 某个展示端用的布局。电脑端用面板自己的布局；
 * 手机端：面板类型本身就是"移动端"的，布局已经是 4 列、原样用；其余面板按电脑布局派生。
 */
export function layoutForDevice<T extends PanelLayoutItem>(
  items: T[], panelType: string | null | undefined, device: PanelDevice
): T[] {
  if (device !== 'mobile') return items
  const grid = getPanelGrid(panelType)
  if (grid.colNum === PANEL_GRID.mobile.colNum) return items
  return deriveMobileLayout(items, grid.colNum, grid.rowHeight)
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
