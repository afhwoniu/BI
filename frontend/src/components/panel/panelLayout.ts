import { compact, correctBounds } from 'grid-layout-plus/es/helpers/common.mjs'

/**
 * 面板网格参数。面板编辑器、预览页、大屏页、手机页共用这一份，
 * 在编辑器里排成什么样，保存后各端实际页面就是什么样。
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

/** 展示端：pc 电脑、screen 大屏、mobile 手机 */
export type PanelDevice = 'pc' | 'screen' | 'mobile'

const DEVICE_TO_PANEL_TYPE: Record<PanelDevice, string> = {
  pc: 'pc_dashboard',
  screen: 'big_screen',
  mobile: 'mobile'
}

export const getPanelGrid = (panelTypeOrDevice?: string | null): PanelGridConfig => {
  if (!panelTypeOrDevice) return PANEL_GRID.pc_dashboard
  if (panelTypeOrDevice in PANEL_GRID) return PANEL_GRID[panelTypeOrDevice]
  const mapped = DEVICE_TO_PANEL_TYPE[panelTypeOrDevice as PanelDevice]
  return mapped ? PANEL_GRID[mapped] : PANEL_GRID.pc_dashboard
}

export interface PanelLayoutItem {
  i: string
  x: number
  y: number
  w: number
  h: number
  static?: boolean
  hidden?: boolean
  [key: string]: any
}

/** 单张图在某一端保存的几何位置 + 锁定/隐藏状态 */
export interface DeviceLayoutBox {
  x: number
  y: number
  w: number
  h: number
  static?: boolean
  hidden?: boolean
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

/** CSS Grid 的显式定位。与网格组件的几何完全一致 */
export function gridAreaStyle(item: { x: number; y: number; w: number; h: number }) {
  return {
    gridColumn: `${item.x + 1} / span ${item.w}`,
    gridRow: `${item.y + 1} / span ${item.h}`
  }
}

/** 网格容器的 CSS 变量 */
export function panelGridVars(grid: PanelGridConfig) {
  return {
    '--cols': String(grid.colNum),
    '--row-h': `${grid.rowHeight}px`,
    '--gap-x': `${grid.margin[0]}px`,
    '--gap-y': `${grid.margin[1]}px`
  }
}

/** 新加的图表放在最下面一行（不留空隙） */
export function nextLayoutY(items: Array<{ y: number; h: number }>): number {
  return items.reduce((max, it) => Math.max(max, it.y + it.h), 0)
}

/** 解析单个端布局 JSON；空串或非对象返回 null，支持仅写 {"hidden":true} */
export function parseLayoutBox(json: string | null | undefined, fallback?: Partial<DeviceLayoutBox>): DeviceLayoutBox | null {
  if (!json || !json.trim()) return null
  try {
    const o = JSON.parse(json)
    if (!o || typeof o !== 'object' || Array.isArray(o)) return null
    const hasCoords = o.x !== undefined || o.y !== undefined || o.w !== undefined || o.h !== undefined
    if (!hasCoords && o.hidden !== true) return null
    return {
      x: Number.isFinite(Number(o.x)) ? Number(o.x) : (fallback?.x ?? 0),
      y: Number.isFinite(Number(o.y)) ? Number(o.y) : (fallback?.y ?? 0),
      w: Number.isFinite(Number(o.w)) && Number(o.w) > 0 ? Number(o.w) : (fallback?.w ?? 6),
      h: Number.isFinite(Number(o.h)) && Number(o.h) > 0 ? Number(o.h) : (fallback?.h ?? 8),
      ...(o.static === true ? { static: true } : {}),
      ...(o.hidden === true ? { hidden: true } : {})
    }
  } catch {
    return null
  }
}

/** 序列化单个端布局：去掉 false 的 static / hidden 保持干净 */
export function serializeLayoutBox(box: DeviceLayoutBox): string {
  const out: Record<string, any> = { x: box.x, y: box.y, w: box.w, h: box.h }
  if (box.static) out.static = true
  if (box.hidden) out.hidden = true
  return JSON.stringify(out)
}

// ---------- 跨端布局派生 ----------

/** 手机上各图表类型的最小高度（行数，手机一行 40px），保证看得清 */
const MOBILE_MIN_ROWS: Record<string, number> = { kpi: 5, table: 10, heatmap: 10 }

/**
 * 电脑（或大屏）布局 → 手机布局的起始布局。
 * 手机 4 列：电脑上宽度不超过三成的 KPI 卡（一排 4 张那种）两张一排（各 2 列），其余图表整行宽；
 * 按阅读顺序（先上后下、先左后右）依次排，高度按行高换算并给下限。
 */
export function deriveMobileLayout<T extends PanelLayoutItem>(items: T[], fromCols = 12, fromRowHeight = 30): T[] {
  const mobile = PANEL_GRID.mobile
  const source = normalizePanelLayout(items, fromCols)
  const ordered = [...source].sort((a, b) => (a.y - b.y) || (a.x - b.x))

  const result: T[] = []
  let cursorY = 0
  let cursorX = 0
  let rowH = 0
  for (const item of ordered) {
    const type = String(item.chartType || '')
    const w = type === 'kpi' && item.w / fromCols <= 0.3 ? 2 : mobile.colNum
    const h = Math.max(MOBILE_MIN_ROWS[type] || 8, Math.round(item.h * fromRowHeight / mobile.rowHeight))
    if (cursorX + w > mobile.colNum) {
      cursorY += rowH
      cursorX = 0
      rowH = 0
    }
    result.push({ ...item, x: cursorX, y: cursorY, w, h, hidden: false, static: false })
    cursorX += w
    rowH = Math.max(rowH, h)
  }
  return normalizePanelLayout(result, mobile.colNum)
}

/**
 * 电脑布局（12 列）→ 大屏布局（24 列）：x、w 乘 2，行数不变。
 */
export function deriveScreenLayout<T extends PanelLayoutItem>(pcItems: T[]): T[] {
  const screenCols = PANEL_GRID.big_screen.colNum
  const scaled = pcItems.map(it => ({
    ...it,
    x: Math.round(it.x * 2),
    w: Math.max(2, Math.round(it.w * 2)),
    hidden: false,
    static: false
  }))
  return normalizePanelLayout(scaled, screenCols)
}

/** 兼容旧版大屏面板（24 列）→ 电脑布局（12 列） */
export function derivePcFromScreen<T extends PanelLayoutItem>(screenItems: T[]): T[] {
  const pcCols = PANEL_GRID.pc_dashboard.colNum
  const scaled = screenItems.map(it => ({
    ...it,
    x: Math.round(it.x / 2),
    w: Math.max(1, Math.round(it.w / 2)),
    hidden: false,
    static: false
  }))
  return normalizePanelLayout(scaled, pcCols)
}

/** 兼容旧版手机面板（4 列）→ 电脑布局（12 列） */
export function derivePcFromMobile<T extends PanelLayoutItem>(mobileItems: T[]): T[] {
  const pcCols = PANEL_GRID.pc_dashboard.colNum
  const scaled = mobileItems.map(it => ({
    ...it,
    x: Math.round(it.x * 3),
    w: Math.max(3, Math.round(it.w * 3)),
    hidden: false,
    static: false
  }))
  return normalizePanelLayout(scaled, pcCols)
}

/**
 * 兼容阶段 1 的简化调用：没有独立端布局时按 panelType 换算。
 * 阶段 2 起优先用 resolveDeviceItems / resolveAllDeviceLayouts。
 */
export function layoutForDevice<T extends PanelLayoutItem>(
  items: T[], panelType: string | null | undefined, device: PanelDevice
): T[] {
  if (device === 'pc') return items
  const grid = getPanelGrid(panelType)
  if (device === 'screen') {
    if (grid.colNum === PANEL_GRID.big_screen.colNum) return items
    return deriveScreenLayout(items)
  }
  if (grid.colNum === PANEL_GRID.mobile.colNum) return items
  return deriveMobileLayout(items, grid.colNum, grid.rowHeight)
}

// ---------- 三端布局统一解析（含旧面板兼容与单端隐藏） ----------

export interface RawPanelItemLike {
  i: string
  chartType?: string
  layoutJson?: string | null
  screenLayoutJson?: string | null
  mobileLayoutJson?: string | null
}

export interface ResolvedAllDeviceLayouts {
  pc: Map<string, DeviceLayoutBox>
  screen: Map<string, DeviceLayoutBox>
  mobile: Map<string, DeviceLayoutBox>
  /** 大屏/手机是否已有独立保存的布局（false 表示按电脑布局自动派生） */
  customized: { screen: boolean; mobile: boolean }
}

/**
 * 把后端返回的面板子项解析成三套完整布局（每端包含全部图表，单端隐藏的带 hidden: true）。
 * 兼容规则：
 *  - 旧大屏面板（panelType=big_screen 且所有子项都没有 screenLayoutJson）：layoutJson 归大屏，电脑和手机由它派生；
 *  - 旧手机面板（panelType=mobile 且所有子项都没有 mobileLayoutJson）：layoutJson 归手机，电脑和大屏由它派生；
 *  - 其余面板：layoutJson 归电脑；有任意子项带 screenLayoutJson/mobileLayoutJson 时，该端视为已独立排布，
 *    新增但尚无该端坐标的子项自动追加在底部。
 */
export function resolveAllDeviceLayouts(
  items: RawPanelItemLike[],
  panelType?: string | null
): ResolvedAllDeviceLayouts {
  const hasAnyScreen = items.some(it => parseLayoutBox(it.screenLayoutJson) !== null)
  const hasAnyMobile = items.some(it => parseLayoutBox(it.mobileLayoutJson) !== null)

  const legacyScreen = panelType === 'big_screen' && !hasAnyScreen
  const legacyMobile = panelType === 'mobile' && !hasAnyMobile

  const makeBoxMap = (list: PanelLayoutItem[]) => {
    const map = new Map<string, DeviceLayoutBox>()
    for (const it of list) {
      map.set(it.i, {
        x: it.x, y: it.y, w: it.w, h: it.h,
        ...(it.static ? { static: true } : {}),
        ...(it.hidden ? { hidden: true } : {})
      })
    }
    return map
  }

  /** 对单个端：可见项按网格整理，隐藏项保留原坐标（重新显示时能回到原处） */
  const normalizeWithHidden = (list: PanelLayoutItem[], cols: number): Map<string, DeviceLayoutBox> => {
    const visible = list.filter(x => !x.hidden)
    const hidden = list.filter(x => x.hidden)
    const normVisible = normalizePanelLayout(visible, cols)
    return makeBoxMap([...normVisible, ...hidden])
  }

  const primaryList = (defaultCols: number): PanelLayoutItem[] =>
    items.map((it, idx) => {
      const defSize = defaultItemSize(it.chartType || 'bar', defaultCols)
      const parsed = parseLayoutBox(it.layoutJson, { x: 0, y: idx * 4, w: defSize.w, h: defSize.h })
      return {
        i: it.i,
        chartType: it.chartType || 'bar',
        x: parsed?.x ?? 0,
        y: parsed?.y ?? idx * 4,
        w: parsed?.w ?? defSize.w,
        h: parsed?.h ?? defSize.h,
        ...(parsed?.static ? { static: true } : {}),
        ...(parsed?.hidden ? { hidden: true } : {})
      }
    })

  if (legacyScreen) {
    const screenRaw = primaryList(PANEL_GRID.big_screen.colNum)
    const screen = normalizeWithHidden(screenRaw, PANEL_GRID.big_screen.colNum)
    const pcList = derivePcFromScreen(screenRaw)
    const pc = makeBoxMap(pcList)
    const mobile = makeBoxMap(deriveMobileLayout(screenRaw, PANEL_GRID.big_screen.colNum, PANEL_GRID.big_screen.rowHeight))
    return { pc, screen, mobile, customized: { screen: true, mobile: false } }
  }

  if (legacyMobile) {
    const mobileRaw = primaryList(PANEL_GRID.mobile.colNum)
    const mobile = normalizeWithHidden(mobileRaw, PANEL_GRID.mobile.colNum)
    const pcList = derivePcFromMobile(mobileRaw)
    const pc = makeBoxMap(pcList)
    const screen = makeBoxMap(deriveScreenLayout(pcList))
    return { pc, screen, mobile, customized: { screen: false, mobile: true } }
  }

  // 标准情况：layoutJson 属于电脑端
  const pcRaw = primaryList(PANEL_GRID.pc_dashboard.colNum)
  const pc = normalizeWithHidden(pcRaw, PANEL_GRID.pc_dashboard.colNum)
  const pcNormalizedList: PanelLayoutItem[] = items.map(it => ({
    i: it.i,
    chartType: it.chartType || 'bar',
    ...(pc.get(it.i) || { x: 0, y: 0, w: 6, h: 8 })
  }))

  // 解析已独立排布的端（对缺失坐标的新图表补在底部）
  const buildCustomDevice = (
    field: 'screenLayoutJson' | 'mobileLayoutJson',
    cols: number
  ): Map<string, DeviceLayoutBox> => {
    const parsed: PanelLayoutItem[] = []
    const missing: RawPanelItemLike[] = []
    for (const it of items) {
      const defSize = defaultItemSize(it.chartType || 'bar', cols)
      const box = parseLayoutBox(it[field], { x: 0, y: 0, w: defSize.w, h: defSize.h })
      if (box) parsed.push({ i: it.i, chartType: it.chartType || 'bar', ...box })
      else missing.push(it)
    }
    const map = normalizeWithHidden(parsed, cols)
    let y = nextLayoutY([...map.values()].filter(b => !b.hidden))
    for (const it of missing) {
      const defSize = defaultItemSize(it.chartType || 'bar', cols)
      map.set(it.i, { x: 0, y, w: defSize.w, h: defSize.h })
      y += defSize.h
    }
    return map
  }

  const screen = hasAnyScreen
    ? buildCustomDevice('screenLayoutJson', PANEL_GRID.big_screen.colNum)
    : makeBoxMap(deriveScreenLayout(pcNormalizedList))

  const mobile = hasAnyMobile
    ? buildCustomDevice('mobileLayoutJson', PANEL_GRID.mobile.colNum)
    : makeBoxMap(deriveMobileLayout(pcNormalizedList, PANEL_GRID.pc_dashboard.colNum, PANEL_GRID.pc_dashboard.rowHeight))

  return {
    pc,
    screen,
    mobile,
    customized: { screen: hasAnyScreen, mobile: hasAnyMobile }
  }
}

/** 展示页面专用：返回某一端应该显示的项（带整理后的位置）和被该端隐藏的项 */
export function resolveDeviceItems<T extends RawPanelItemLike>(
  items: T[],
  panelType: string | null | undefined,
  device: PanelDevice
): { visible: Array<T & DeviceLayoutBox>; hidden: T[]; isDerived: boolean } {
  const all = resolveAllDeviceLayouts(items, panelType)
  const map = all[device]
  const visible: Array<T & DeviceLayoutBox> = []
  const hidden: T[] = []
  for (const it of items) {
    const box = map.get(it.i)
    if (!box || box.hidden) hidden.push(it)
    else visible.push({ ...it, ...box })
  }
  const isDerived = device === 'screen' ? !all.customized.screen : device === 'mobile' ? !all.customized.mobile : false
  return { visible, hidden, isDerived }
}

/**
 * 计算大屏画布当前排版的总高度（像素）：页头 + 网格行高与间距。
 * 用于编辑器提示"当前布局超出一屏高度，建议精简或隐藏部分图表"。
 */
export function screenContentHeight(items: Array<{ y: number; h: number }>, headerHeight = 84): number {
  const grid = PANEL_GRID.big_screen
  const rows = nextLayoutY(items)
  if (rows <= 0) return headerHeight
  const [, gapY] = grid.margin
  // 外层上下 padding 各 12 + 网格四周留 gapY + rows 行高 + (rows - 1) 个行间距
  return headerHeight + 24 + rows * grid.rowHeight + (rows + 1) * gapY
}

export function isScreenOverflow(
  items: Array<{ y: number; h: number }>,
  designHeight = 1080,
  headerHeight = 84
): boolean {
  return screenContentHeight(items, headerHeight) > designHeight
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
