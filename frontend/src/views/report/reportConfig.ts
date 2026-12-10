/**
 * 多端方案阶段6：报表排版的纯函数，设计器、查看页、门户报表页共用。
 * 报表里的位置和尺寸一律用毫米（画布按真实纸张比例渲染，屏幕上看到的和打印出来的一致）。
 * 旧报表的元素位置是像素（画在 900 像素宽的画布上），读取时换算成毫米，保存一次后就落成毫米。
 * 这个模块只放纯函数（设计器、查看页、门户报表页共用，可以脱离浏览器做单元测试），不要从 api 层引入会发请求的东西。
 */
import type { FilterRole } from '@/api/panel'
import type {
  ReportDetail, ReportDocumentSave, ReportItem, ReportItemDocumentSave,
  ReportItemRender, ReportPage, ReportRenderData
} from '@/api/report'
import { hasValue } from '@/utils/chartParams'
import type { TableShape } from '@/components/chart/tableModel'

/** 报表级筛选角色（存报表 ConfigJson，形状与面板一致） */
export type ReportFilterRole = FilterRole

/** 解析报表 ConfigJson 的筛选角色；旧报表没有就返回空列表 */
export function parseReportConfig(configJson: string): { version: number; filterRoles: ReportFilterRole[] } {
  try {
    const obj = JSON.parse(configJson || '{}')
    return { version: obj?.version >= 2 ? 2 : 1, filterRoles: Array.isArray(obj?.filterRoles) ? obj.filterRoles : [] }
  } catch {
    return { version: 1, filterRoles: [] }
  }
}

/** 解析元素 ConfigJson 的筛选角色绑定（形状与面板一致） */
export function parseReportItemBindings(configJson: string | undefined | null): Record<string, string> {
  try {
    const obj = JSON.parse(configJson || '{}')
    return obj?.bindings || {}
  } catch {
    return {}
  }
}

// ---------- 纸张与页面 ----------

export type PaperSize = 'A4' | 'A3'
export type PaperOrientation = 'portrait' | 'landscape'

/** 纸张尺寸（毫米） */
export const PAPER_SIZES: Record<PaperSize, { width: number; height: number; label: string }> = {
  A4: { width: 210, height: 297, label: 'A4（210 × 297 毫米）' },
  A3: { width: 297, height: 420, label: 'A3（297 × 420 毫米）' }
}

export interface ReportMargins { top: number; right: number; bottom: number; left: number }

/** 抬头：占顶部页边距那一条，每页重复 */
export interface ReportHeader {
  show: boolean
  /** 抬头文字，可用变量；空 = 报表名 */
  text: string
  /** 副标题（小字） */
  subtitle: string
  /** 机构名：抬头小字里写 {机构名} 时带出 */
  orgName: string
  /** Logo：图片地址或内嵌的位图 */
  logo: string
  logoHeight: number
  /** 字号（磅） */
  fontSize: number
  align: 'left' | 'center' | 'right'
}

/** 页脚：占底部页边距那一条，每页重复 */
export interface ReportFooter {
  show: boolean
  /** 页脚文字，可用变量；留空时默认只写页码 */
  text: string
  pageNumbers: boolean
  printTime: boolean
  fontSize: number
}

export interface ReportLayout {
  unit: 'mm'
  paper: PaperSize
  orientation: PaperOrientation
  margins: ReportMargins
  header: ReportHeader
  footer: ReportFooter
}

export const DEFAULT_LAYOUT: ReportLayout = {
  unit: 'mm',
  paper: 'A4',
  orientation: 'portrait',
  margins: { top: 22, right: 15, bottom: 18, left: 15 },
  header: { show: true, text: '', subtitle: '', orgName: '', logo: '', logoHeight: 12, fontSize: 16, align: 'center' },
  footer: { show: true, text: '', pageNumbers: true, printTime: false, fontSize: 9 }
}

function num(v: unknown, fallback: number, min: number, max: number): number {
  const n = typeof v === 'number' ? v : (typeof v === 'string' && v.trim() !== '' ? Number(v) : NaN)
  return Number.isFinite(n) ? Math.min(max, Math.max(min, n)) : fallback
}
function flag(v: unknown, fallback: boolean): boolean {
  return typeof v === 'boolean' ? v : fallback
}
function text(v: unknown, max = 200): string {
  return typeof v === 'string' ? v.slice(0, max) : ''
}
function obj(v: unknown): Record<string, any> {
  return v && typeof v === 'object' && !Array.isArray(v) ? v as Record<string, any> : {}
}
function round1(n: number): number {
  return Math.round(n * 10) / 10
}

/** 解析报表设置（存报表 ConfigJson 的 layout）。缺的、写坏的按默认值 */
export function parseReportLayout(configJson: string | null | undefined): ReportLayout {
  const src = obj(obj(safeParse(configJson)).layout)
  const d = DEFAULT_LAYOUT
  const header = obj(src.header)
  const footer = obj(src.footer)
  const margins = obj(src.margins)
  const align = header.align === 'left' || header.align === 'right' ? header.align : 'center'
  return {
    unit: 'mm',
    paper: src.paper === 'A3' ? 'A3' : 'A4',
    orientation: src.orientation === 'landscape' ? 'landscape' : 'portrait',
    margins: {
      top: num(margins.top, d.margins.top, 5, 60),
      right: num(margins.right, d.margins.right, 5, 60),
      bottom: num(margins.bottom, d.margins.bottom, 5, 60),
      left: num(margins.left, d.margins.left, 5, 60)
    },
    header: {
      show: flag(header.show, d.header.show),
      text: text(header.text),
      subtitle: text(header.subtitle),
      orgName: text(header.orgName, 100),
      logo: text(header.logo, 1_500_000),
      logoHeight: num(header.logoHeight, d.header.logoHeight, 4, 40),
      fontSize: num(header.fontSize, d.header.fontSize, 9, 36),
      align
    },
    footer: {
      show: flag(footer.show, d.footer.show),
      text: text(footer.text, 500),
      pageNumbers: flag(footer.pageNumbers, d.footer.pageNumbers),
      printTime: flag(footer.printTime, d.footer.printTime),
      fontSize: num(footer.fontSize, d.footer.fontSize, 6, 18)
    }
  }
}

function safeParse(json: string | null | undefined): unknown {
  try { return JSON.parse(json || '{}') } catch { return {} }
}

/** 写回报表配置：筛选角色与页面设置一起落库，其它键原样保留 */
export function buildReportConfig(previous: string | null | undefined, filterRoles: ReportFilterRole[], layout: ReportLayout): string {
  return JSON.stringify({ ...obj(safeParse(previous)), version: 2, filterRoles, layout })
}

/** 纸张尺寸，已按方向调换宽高 */
export function pageSizeMm(layout: ReportLayout): { width: number; height: number } {
  const paper = PAPER_SIZES[layout.paper]
  return layout.orientation === 'landscape'
    ? { width: paper.height, height: paper.width }
    : { width: paper.width, height: paper.height }
}

/** 版心：去掉页边距以后放元素的区域。元素坐标相对版心左上角 */
export function contentSizeMm(layout: ReportLayout): { width: number; height: number } {
  const size = pageSizeMm(layout)
  return {
    width: size.width - layout.margins.left - layout.margins.right,
    height: size.height - layout.margins.top - layout.margins.bottom
  }
}

/** 打印用的页面规则：页面盒子自己带页边距，所以纸张边距设为 0 */
export function pageRuleCss(layout: ReportLayout): string {
  return `@page { size: ${layout.paper} ${layout.orientation}; margin: 0; }`
}

export function mm(n: number): string {
  return `${round1(n)}mm`
}

// ---------- 元素的位置与尺寸 ----------

export interface RectMm { x: number; y: number; width: number; height: number }

/** 旧报表的画布宽 900 像素；A4 去掉默认页边距正好 180 毫米，所以 1 像素 = 0.2 毫米 */
export const LEGACY_MM_PER_PX = 0.2
export const MIN_ITEM_WIDTH = 10
export const MIN_ITEM_HEIGHT = 8

/**
 * 读元素的位置：带 unit:"mm" 的是新报表；没有的是旧报表的像素，按 0.2 毫米/像素换算。
 * 旧元素缺宽高时用旧查看页的默认值（300 × 200 像素）
 */
export function parseItemRect(layoutJson: string | null | undefined): { rect: RectMm; isMm: boolean } {
  const raw = obj(safeParse(layoutJson))
  const isMm = raw.unit === 'mm'
  // 换算结果保留一位小数：像素是整数，0.2 毫米一格正好落在一位小数上，顺便去掉浮点误差
  const read = (v: unknown, fallback: number) => (isMm ? num(v, fallback, 0, 5000) : Math.round(num(v, fallback, 0, 5000) * LEGACY_MM_PER_PX * 10) / 10)
  return {
    isMm,
    rect: {
      x: read(raw.x, 0),
      y: read(raw.y, 0),
      width: read(raw.width, isMm ? 100 : 300),
      height: read(raw.height, isMm ? 60 : 200)
    }
  }
}

export function itemLayoutJson(rect: RectMm): string {
  return JSON.stringify({ unit: 'mm', x: round1(rect.x), y: round1(rect.y), width: round1(rect.width), height: round1(rect.height) })
}

/** 把元素收进版心：位置不出界，尺寸不小于下限、不超过版心 */
export function clampRect(rect: RectMm, box: { width: number; height: number }): RectMm {
  const width = Math.min(Math.max(rect.width, MIN_ITEM_WIDTH), box.width)
  const height = Math.min(Math.max(rect.height, MIN_ITEM_HEIGHT), box.height)
  return {
    width, height,
    x: Math.min(Math.max(rect.x, 0), box.width - width),
    y: Math.min(Math.max(rect.y, 0), box.height - height)
  }
}

export interface Guide { axis: 'v' | 'h'; pos: number }
export interface SnapResult { rect: RectMm; guides: Guide[] }

/** 几条线里离哪条参考线最近（在吸附范围内）：返回要平移的距离和参考线位置 */
function snapLines(lines: number[], candidates: number[], threshold: number): { delta: number; guide: number | null } {
  let best: { delta: number; guide: number } | null = null
  for (const line of lines) {
    for (const c of candidates) {
      const delta = c - line
      if (Math.abs(delta) <= threshold && (!best || Math.abs(delta) < Math.abs(best.delta))) best = { delta, guide: c }
    }
  }
  return best ? { delta: best.delta, guide: best.guide } : { delta: 0, guide: null }
}

function guidesOf(box: { width: number; height: number }, others: RectMm[]): { v: number[]; h: number[] } {
  const v = [0, box.width / 2, box.width]
  const h = [0, box.height / 2, box.height]
  for (const o of others) {
    v.push(o.x, o.x + o.width / 2, o.x + o.width)
    h.push(o.y, o.y + o.height / 2, o.y + o.height)
  }
  return { v, h }
}

function result(rect: RectMm, x: { guide: number | null }, y: { guide: number | null }): SnapResult {
  const guides: Guide[] = []
  if (x.guide !== null) guides.push({ axis: 'v', pos: x.guide })
  if (y.guide !== null) guides.push({ axis: 'h', pos: y.guide })
  return { rect, guides }
}

/**
 * 拖动吸附：元素的左、中、右对齐版心边线、中线或其它元素的边线、中线（上下同理）。
 * threshold 是吸附范围（毫米）
 */
export function snapMove(rect: RectMm, box: { width: number; height: number }, others: RectMm[], threshold = 2): SnapResult {
  const { v, h } = guidesOf(box, others)
  const x = snapLines([rect.x, rect.x + rect.width / 2, rect.x + rect.width], v, threshold)
  const y = snapLines([rect.y, rect.y + rect.height / 2, rect.y + rect.height], h, threshold)
  return result({ ...rect, x: rect.x + x.delta, y: rect.y + y.delta }, x, y)
}

export type ResizeHandle = 'n' | 's' | 'e' | 'w' | 'ne' | 'nw' | 'se' | 'sw'

export const RESIZE_HANDLES: ResizeHandle[] = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w']

/** 调大小：按拖动的方向改对应的边，另一头不动；不小于下限尺寸 */
export function applyResize(start: RectMm, handle: ResizeHandle, dx: number, dy: number): RectMm {
  let { x, y, width, height } = start
  if (handle.includes('e')) width = start.width + dx
  if (handle.includes('s')) height = start.height + dy
  if (handle.includes('w')) { x = start.x + dx; width = start.width - dx }
  if (handle.includes('n')) { y = start.y + dy; height = start.height - dy }
  if (width < MIN_ITEM_WIDTH) {
    if (handle.includes('w')) x -= MIN_ITEM_WIDTH - width
    width = MIN_ITEM_WIDTH
  }
  if (height < MIN_ITEM_HEIGHT) {
    if (handle.includes('n')) y -= MIN_ITEM_HEIGHT - height
    height = MIN_ITEM_HEIGHT
  }
  return { x, y, width, height }
}

/** 调大小吸附：只吸附被拖动的那（几）条边 */
export function snapResize(
  rect: RectMm, start: RectMm, handle: ResizeHandle, box: { width: number; height: number }, others: RectMm[], threshold = 2
): SnapResult {
  const { v, h } = guidesOf(box, others)
  let x: { delta: number; guide: number | null } = { delta: 0, guide: null }
  let y: { delta: number; guide: number | null } = { delta: 0, guide: null }
  if (handle.includes('e')) x = snapLines([rect.x + rect.width], v, threshold)
  if (handle.includes('w')) x = snapLines([rect.x], v, threshold)
  if (handle.includes('s')) y = snapLines([rect.y + rect.height], h, threshold)
  if (handle.includes('n')) y = snapLines([rect.y], h, threshold)
  // 结果 = 从起点拖到这里，再加吸附的修正
  const dx = handle.includes('w') ? rect.x - start.x + x.delta : (rect.x + rect.width) - (start.x + start.width) + x.delta
  const dy = handle.includes('n') ? rect.y - start.y + y.delta : (rect.y + rect.height) - (start.y + start.height) + y.delta
  return result(applyResize(start, handle, dx, dy), x, y)
}

// ---------- 元素样式 ----------

export interface ReportItemStyle {
  /** 边框线宽（磅），0 = 无边框 */
  borderWidth: number
  borderStyle: 'solid' | 'dashed' | 'dotted'
  borderColor: string
  /** 圆角（毫米） */
  radius: number
  /** 背景色，空 = 透明 */
  background: string
  /** 内边距（毫米） */
  padding: number
  /** 字号（磅）：文字元素和表格类元素用 */
  fontSize: number
  color: string
  align: 'left' | 'center' | 'right'
  lineHeight: number
  /** 图片：contain 等比缩放留白；cover 裁切铺满 */
  fit: 'contain' | 'cover'
}

export const DEFAULT_ITEM_STYLE: ReportItemStyle = {
  borderWidth: 0, borderStyle: 'solid', borderColor: '#dcdfe6', radius: 0, background: '', padding: 2,
  fontSize: 10.5, color: '#303133', align: 'left', lineHeight: 1.6, fit: 'contain'
}

export function parseItemStyle(styleJson: string | null | undefined): ReportItemStyle {
  const raw = obj(safeParse(styleJson))
  const d = DEFAULT_ITEM_STYLE
  return {
    borderWidth: num(raw.borderWidth, d.borderWidth, 0, 6),
    borderStyle: raw.borderStyle === 'dashed' || raw.borderStyle === 'dotted' ? raw.borderStyle : 'solid',
    borderColor: text(raw.borderColor, 40) || d.borderColor,
    radius: num(raw.radius, d.radius, 0, 30),
    background: text(raw.background, 40),
    padding: num(raw.padding, d.padding, 0, 20),
    fontSize: num(raw.fontSize, d.fontSize, 6, 48),
    color: text(raw.color, 40) || d.color,
    align: raw.align === 'center' || raw.align === 'right' ? raw.align : 'left',
    lineHeight: num(raw.lineHeight, d.lineHeight, 1, 3),
    fit: raw.fit === 'cover' ? 'cover' : 'contain'
  }
}

/** 元素外框的样式（边框、背景、圆角、内边距），内容区按它排 */
export function itemFrameStyle(style: ReportItemStyle): Record<string, string> {
  const border = style.borderWidth > 0
    ? `${style.borderWidth}pt ${style.borderStyle} ${style.borderColor}`
    : 'none'
  return {
    borderWidth: border === 'none' ? '0' : `${style.borderWidth}pt`,
    borderStyle: border === 'none' ? 'none' : style.borderStyle,
    borderColor: border === 'none' ? 'transparent' : style.borderColor,
    borderRadius: mm(style.radius),
    background: style.background || 'transparent',
    padding: mm(style.padding)
  }
}

// ---------- 抬头与页脚的文字 ----------

export type TemplateVars = Record<string, string>

/** 抬头、页脚文字里可用的变量（按钮点一下插进输入框） */
export const TEMPLATE_TOKENS: { token: string; label: string }[] = [
  { token: '{报表名}', label: '报表名' },
  { token: '{机构名}', label: '机构名' },
  { token: '{统计期间}', label: '统计期间' },
  { token: '{页码}', label: '页码' },
  { token: '{总页数}', label: '总页数' },
  { token: '{打印时间}', label: '打印时间' }
]

export const DEFAULT_FOOTER_TEXT = '第 {页码} 页 / 共 {总页数} 页'

/** 把文字里的 {变量} 换成取值；不认识的变量原样保留 */
export function renderTemplate(textValue: string, vars: TemplateVars): string {
  return (textValue || '').replace(/\{([^{}]{1,12})\}/g, (m, name: string) => (name in vars ? vars[name] : m))
}

function pad(n: number): string { return String(n).padStart(2, '0') }

export function formatDateTime(d: Date): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/**
 * 统计期间：取报表筛选器里第一个有值的时间角色。"开始 至 结束"或单个日期；没有就返回空
 */
export function periodText(roles: FilterRole[] | null | undefined, values: Record<string, any> | null | undefined): string {
  for (const fr of roles || []) {
    const isTime = fr.type === 'date' || fr.type === 'daterange' || (fr.role || '').toLowerCase() === 'time'
    if (!isTime) continue
    const val = values?.[fr.id]
    if (!hasValue(val, fr)) continue
    if (Array.isArray(val)) {
      const parts = val.map(v => String(v ?? '').trim()).filter(Boolean)
      if (parts.length === 0) continue
      return parts.length >= 2 ? `${parts[0]} 至 ${parts[1]}` : parts[0]
    }
    return String(val)
  }
  return ''
}

/** 导出文件上方的筛选条件说明："统计期间：…；机构：…" */
export function filterNoteText(roles: FilterRole[], values: Record<string, any>): string {
  const parts: string[] = []
  for (const fr of roles || []) {
    const val = values?.[fr.id]
    if (!hasValue(val, fr)) continue
    parts.push(`${fr.label}：${Array.isArray(val) ? val.join(' 至 ') : String(val)}`)
  }
  return parts.join('；')
}

export interface PageVarsArgs {
  reportName: string
  layout: ReportLayout
  /** 从 1 开始 */
  pageNumber: number
  pageCount: number
  period: string
  now?: Date
}

/** 某一页抬头、页脚里各变量的取值 */
export function pageVars(args: PageVarsArgs): TemplateVars {
  return {
    报表名: args.reportName || '',
    机构名: args.layout.header.orgName || '',
    统计期间: args.period || '',
    页码: String(args.pageNumber),
    总页数: String(args.pageCount),
    打印时间: formatDateTime(args.now || new Date())
  }
}

// ---------- 元素配置 ----------

/** 元素的配置对象：筛选角色绑定、内嵌图片 */
export function parseItemConfig(configJson: string | null | undefined): Record<string, any> {
  return obj(safeParse(configJson))
}

/** 图片元素显示用的地址：内嵌图片（configJson.src）优先，其次是地址列 */
export function imageSourceOf(item: { imageUrl?: string | null; configJson?: string | null }): string {
  const src = parseItemConfig(item.configJson).src
  return typeof src === 'string' && src ? src : (item.imageUrl || '')
}

const INLINE_IMAGE = /^data:image\/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=\s]+$/

/** 内嵌图片的规则（与后端一致）：只认位图格式，大小有上限（存进报表配置里） */
export function isInlineImage(src: string): boolean {
  return INLINE_IMAGE.test(src)
}
export const MAX_INLINE_IMAGE_CHARS = 1_500_000

/** 渲染端读一个元素：位置换算成毫米并收进版心，带上样式、绑定和图片地址 */
export interface DescribedItem {
  rect: RectMm
  style: ReportItemStyle
  bindings: Record<string, string>
  imageSrc: string
  /** 是不是表格类型的图表元素（只有这种元素能自动跨页） */
  isTable: boolean
  /** 长表格自动跨页的设置 */
  pagination: TablePagination
  /** 元素框里放内容的高度（毫米）：去掉内边距和边框 */
  innerHeight: number
  /** 元素框自己占掉的高度（毫米）：上下内边距和边框线。续页上的框同样占这么多 */
  frameExtra: number
}

export function describeItem(item: ReportItemRender, layout: ReportLayout): DescribedItem {
  const box = contentSizeMm(layout)
  const rect = clampRect(parseItemRect(item.layoutJson).rect, box)
  const style = parseItemStyle(item.styleJson)
  return {
    rect,
    style,
    bindings: parseReportItemBindings(item.configJson),
    imageSrc: imageSourceOf(item),
    isTable: item.itemType === 'chart' && String(item.chartType) === 'table',
    pagination: parseTablePagination(item.configJson),
    innerHeight: itemInnerHeightMm(rect.height, style),
    frameExtra: itemFrameExtraMm(style)
  }
}

/** 设计器工作副本里的元素 → 同一份描述（画布上的元素位置已经在版心里） */
export function describeDesignItem(item: DesignItem, layout: ReportLayout): DescribedItem {
  const style = item.style
  return {
    rect: clampRect(item.rect, contentSizeMm(layout)),
    style,
    bindings: item.config?.bindings || {},
    imageSrc: item.itemType === 'image' ? (item.config?.src || item.imageUrl || '') : '',
    isTable: item.itemType === 'chart' && String(item.chartType) === 'table',
    pagination: tablePaginationOf(item.config),
    innerHeight: itemInnerHeightMm(item.rect.height, style),
    frameExtra: itemFrameExtraMm(style)
  }
}

// ---------- 长表格自动跨页 ----------

/**
 * 表格元素的「自动跨页」设置（存元素 ConfigJson 的 autoPaginate）。默认关：不打开的报表一个字都不用改。
 * 打开以后预览、打印时：这张表在它原来的框里只显示放得下的前几行（框内不再滚动），
 * 剩下的行接到原页后面的续页上，每页顶部重复表头。
 */
export interface TablePagination {
  enabled: boolean
  /** 行高（毫米）。打开后每一行都固定是这个高度：算出来的分页位置和画出来的才一致 */
  rowHeight: number
}

/** 默认行高 8 毫米，和表格现在的行高（约 30 像素）相当 */
export const DEFAULT_TABLE_ROW_HEIGHT = 8
export const MIN_TABLE_ROW_HEIGHT = 5
export const MAX_TABLE_ROW_HEIGHT = 20

export function parseTablePagination(configJson: string | null | undefined): TablePagination {
  const raw = obj(obj(safeParse(configJson)).autoPaginate)
  return {
    enabled: flag(raw.enabled, false),
    rowHeight: num(raw.rowHeight, DEFAULT_TABLE_ROW_HEIGHT, MIN_TABLE_ROW_HEIGHT, MAX_TABLE_ROW_HEIGHT)
  }
}

/** 设计器工作副本里的元素配置 → 这份设置 */
export function tablePaginationOf(config: Record<string, any> | null | undefined): TablePagination {
  return parseTablePagination(JSON.stringify(config || {}))
}

/** 改了设置以后的新元素配置：关着时不留这个键 */
export function withTablePagination(config: Record<string, any>, pagination: TablePagination): Record<string, any> {
  const next = { ...config }
  if (pagination.enabled) next.autoPaginate = { enabled: true, rowHeight: round1(pagination.rowHeight) }
  else delete next.autoPaginate
  return next
}

/** 1 磅 = 25.4 / 72 毫米 */
const MM_PER_PT = 25.4 / 72

/** 元素框自己占掉的高度：上下内边距和边框线 */
export function itemFrameExtraMm(style: ReportItemStyle): number {
  return style.padding * 2 + style.borderWidth * MM_PER_PT * 2
}

/** 元素框里放内容的高度：去掉上下内边距和边框线 */
export function itemInnerHeightMm(height: number, style: ReportItemStyle): number {
  return Math.max(0, height - itemFrameExtraMm(style))
}

export interface TablePaginationInput {
  /** 版心的高度（毫米）：续页整页放这张表 */
  contentHeight: number
  /** 元素框里放内容的高度（毫米）：原页上这张表在自己的框里放得下几行 */
  frameHeight: number
  /** 元素框自己占掉的高度（毫米）：上下内边距和边框线。续页上还是同一个框，能放行的高度要扣掉它 */
  frameExtra?: number
  rowHeight: number
  /** 表头有几行（两层表头是 2）：每一段顶上都要重复 */
  headerRows: number
  /** 表体一共多少行（含小计、合计） */
  totalRows: number
  /** 表体最后几行是合计行：只出现在最后一段的末尾，不单独占一页 */
  footerRows?: number
  /** 小计行排在表体的第几行（从 0 起，按先后）：分组表每个分组后面一行。哪一段都不从小计行开头——它跟着它上面那一行 */
  subtotalRows?: number[]
}

export interface TableSegment {
  /** 表体的第几行到第几行（不含末尾） */
  start: number
  end: number
  /** 放在第几页：0 = 原来那一页（元素自己的框里），1 起 = 原页后面的第几个续页 */
  page: number
}

export interface TablePaginationPlan {
  /** 分成的几段；空 = 分不了段（见表体说明），按原来的方式整张表显示 */
  segments: TableSegment[]
  /** 每个续页放几行；0 = 放不下（表头比版心还高） */
  rowsPerPage: number
}

/** 算续页时给版心底部留的余量（毫米）：浏览器把毫米换算成像素有舍入，顶格算的话最后一行的底线可能被裁掉 */
export const PAGE_SAFETY_MM = 1

/** 高度里放得下几整行（留 0.01 毫米容忍浮点误差） */
function rowsFit(height: number, rowHeight: number): number {
  return Math.max(0, Math.floor((height + 0.01) / rowHeight))
}

/**
 * 一张表怎么分段：原页的框里放得下的前几行，其余的按整页版心切成若干续页。
 * 哪一段都不从小计行开头：切口正好落在小计行前面时往前挪一行，小计跟着它上面那一行走（原页的框里因此可能空出一行）。
 * 合计行只出现在最后一段的末尾——最后一段只剩合计一行时，从前一段挪一行过来，
 * 不让它孤零零占一页（前一段挪完就空了的不挪）。
 * 分不了段（表头比版心还高、或者一行数据都没有）时 segments 是空的：调用方按原来的方式整张表显示。
 */
export function paginateTable(input: TablePaginationInput): TablePaginationPlan {
  const { rowHeight, headerRows, totalRows } = input
  const headerHeight = headerRows * rowHeight
  // 续页上这张表还带着自己的框（内边距、边框）：框占的高度要扣掉，否则最后一行被框边裁掉
  const frameExtra = Math.max(input.frameExtra ?? 0, 0)
  const rowsPerPage = rowsFit(input.contentHeight - PAGE_SAFETY_MM - headerHeight - frameExtra, rowHeight)
  if (!(rowHeight > 0) || totalRows <= 0 || rowsPerPage <= 0) return { segments: [], rowsPerPage }

  // 小计行不当一段的第一行：从 from 到 to 的一段，to 正好是（连着的）小计行时往前挪；这一段至少留一行
  const keepWithPrev = new Set((input.subtotalRows ?? []).filter(i => Number.isInteger(i) && i >= 0 && i < totalRows))
  const cutBefore = (from: number, to: number) => {
    while (to > from + 1 && to < totalRows && keepWithPrev.has(to)) to--
    return to
  }

  // 第一段在原来的框里（放得下几行画几行），其余的按整页版心切
  const segments: TableSegment[] = []
  let start = 0
  let page = 0
  while (start < totalRows) {
    const capacity = page === 0 ? rowsFit(input.frameHeight - headerHeight, rowHeight) : rowsPerPage
    const end = cutBefore(start, Math.min(totalRows, start + capacity))
    segments.push({ start, end, page })
    start = end
    page++
  }

  const footerRows = Math.min(Math.max(input.footerRows ?? 0, 0), totalRows)
  const last = segments[segments.length - 1]!
  if (footerRows > 0 && segments.length > 1 && last.end - last.start <= footerRows) {
    const prev = segments[segments.length - 2]!
    if (prev.end - prev.start > 1) {
      // 挪过来的那一行是小计的话，把它上面那一行也挪过来：最后一段同样不从小计行开头
      prev.end = cutBefore(prev.start, last.start - 1)
      last.start = prev.end
    }
  }
  return { segments, rowsPerPage }
}

/** 一张表取到数以后报上来的行数（见 reportQuery.ts 的 reportTableRows），就是 tableShape 的形状 */
export type TableRowsInfo = TableShape

export interface ContinuationPlan {
  /** 元素在它那一页里的序号 */
  itemIndex: number
  /** 续页上这张表的位置：左右和宽度沿用原元素，从版心顶部开始，高度 = 表头 + 这一段的行 + 框自己的内边距和边框。坐标相对版心左上角 */
  rect: RectMm
  /** 显示表体的第几行到第几行 */
  range: [number, number]
  /** 在整份报表里是第几页（从 1 起，续页算页） */
  pageNumber: number
}

export interface PagePlan {
  index: number
  /** 这一页里每个元素显示表体的第几行到第几行（没有的元素 = 整张表） */
  ranges: Record<number, [number, number]>
  /** 紧接在这一页后面的续页 */
  continuations: ContinuationPlan[]
  /** 这一页（不含续页）在整份报表里是第几页 */
  pageNumber: number
  /** 开了自动跨页却分不了段的表格元素（表头比版心还高、行高太大）：设计器里要给出提示 */
  blocked: number[]
}

export interface ReportPlan {
  pages: PagePlan[]
  /** 每一页后面有几个续页（下标与页对齐） */
  extraPages: number[]
  /** 整份报表的页数（续页算在内） */
  pageCount: number
}

/**
 * 整份报表的页面计划：普通页原样；开了「自动跨页」的表格按行数算出续页，紧接在它原来那一页后面。
 * rowsInfo 里没有的表（还没取到数、或者不是表格）不跨页，原样显示。
 */
export function planReportPages(
  described: DescribedItem[][], layout: ReportLayout, rowsInfo: Record<string, TableRowsInfo>
): ReportPlan {
  const content = contentSizeMm(layout)
  const plans: PagePlan[] = []
  const extraPages: number[] = []
  let pageNumber = 0
  described.forEach((items, index) => {
    const own = ++pageNumber
    const ranges: Record<number, [number, number]> = {}
    const continuations: ContinuationPlan[] = []
    const blocked: number[] = []
    items.forEach((item, j) => {
      if (!item.isTable || !item.pagination.enabled) return
      const info = rowsInfo[`${index}.${j}`]
      if (!info) return
      const rowHeight = item.pagination.rowHeight
      const plan = paginateTable({
        contentHeight: content.height,
        frameHeight: item.innerHeight,
        frameExtra: item.frameExtra,
        rowHeight,
        headerRows: info.head,
        totalRows: info.rows,
        footerRows: info.footer,
        subtotalRows: info.subtotals
      })
      // 有数据却一段都分不出来：续页连表头都放不下
      if (plan.segments.length === 0) blocked.push(j)
      for (const s of plan.segments) {
        if (s.page === 0) {
          ranges[j] = [s.start, s.end]
          continue
        }
        continuations.push({
          itemIndex: j,
          // 高度 = 表头 + 这一段的行 + 框自己的内边距和边框（与原元素同一个框）
          rect: { x: item.rect.x, y: 0, width: item.rect.width, height: (info.head + s.end - s.start) * rowHeight + item.frameExtra },
          range: [s.start, s.end],
          pageNumber: ++pageNumber
        })
      }
    })
    plans.push({ index, ranges, continuations, pageNumber: own, blocked })
    extraPages.push(continuations.length)
  })
  return { pages: plans, extraPages, pageCount: pageNumber }
}

// ---------- 设计器的工作副本 ----------

export type DesignItemType = 'chart' | 'panel' | 'text' | 'image'

export interface DesignItem {
  /** 前端的临时键（还没保存的元素没有 id） */
  key: string
  id?: number
  itemType: DesignItemType
  chartId?: number
  chartName?: string
  chartType?: string
  panelId?: number
  panelName?: string
  textContent?: string
  imageUrl?: string
  config: Record<string, any>
  style: ReportItemStyle
  rect: RectMm
}

export interface DesignPage {
  key: string
  id?: number
  title: string
  items: DesignItem[]
}

export interface DesignDocument {
  id: number
  name: string
  reportType: string
  coverImage?: string
  remark?: string
  /** 报表配置里的其它键，保存时原样带回 */
  config: Record<string, any>
  filterRoles: ReportFilterRole[]
  layout: ReportLayout
  pages: DesignPage[]
}

let keyCounter = 0

export function newKey(prefix: string): string {
  return `${prefix}-${Date.now().toString(36)}-${++keyCounter}`
}

/** 新元素的默认位置：版心左上角，按添加顺序错开一点 */
const DEFAULT_ITEM_SIZE: Record<DesignItemType, { width: number; height: number }> = {
  chart: { width: 120, height: 70 },
  panel: { width: 180, height: 100 },
  text: { width: 120, height: 22 },
  image: { width: 80, height: 60 }
}

export function defaultRect(type: DesignItemType, box: { width: number; height: number }, index: number): RectMm {
  const size = DEFAULT_ITEM_SIZE[type]
  const step = (index % 5) * 5
  return clampRect({ x: step, y: step, width: size.width, height: size.height }, box)
}

function toDesignItem(item: ReportItem, box: { width: number; height: number }): DesignItem {
  const type = (['chart', 'panel', 'text', 'image'] as const).includes(item.itemType as DesignItemType)
    ? item.itemType as DesignItemType
    : 'text'
  return {
    key: item.id ? `item-${item.id}` : newKey('item'),
    id: item.id || undefined,
    itemType: type,
    chartId: item.chartId || undefined,
    chartName: item.chartName,
    // 图表类型要带过来：不带的话画布按柱图画，表格类型的元素就成了柱状图
    chartType: item.chartType || undefined,
    panelId: item.panelId || undefined,
    panelName: item.panelName,
    textContent: item.textContent || '',
    imageUrl: item.imageUrl || '',
    config: parseItemConfig(item.configJson),
    style: parseItemStyle(item.styleJson),
    // 旧报表的像素坐标在这里换算成毫米
    rect: clampRect(parseItemRect(item.layoutJson).rect, box)
  }
}

function pageKey(page: ReportPage, index: number): string {
  return page.id ? `page-${page.id}` : `page-${index}`
}

/** 报表详情 → 设计器的工作副本。没有页面的旧报表给一页空白的 */
export function toDesignDocument(detail: ReportDetail): DesignDocument {
  const layout = parseReportLayout(detail.configJson)
  const box = contentSizeMm(layout)
  const source: ReportPage[] = detail.pages?.length ? detail.pages : [{ id: 0, title: '第1页', sortOrder: 0, configJson: '{}', items: [] } as ReportPage]
  return {
    id: detail.id,
    name: detail.name || '',
    reportType: detail.reportType || 'report',
    coverImage: detail.coverImage || undefined,
    remark: detail.remark || undefined,
    config: obj(safeParse(detail.configJson)),
    filterRoles: parseReportConfig(detail.configJson).filterRoles,
    layout,
    pages: source.map((page, index) => ({
      key: pageKey(page, index),
      id: page.id || undefined,
      title: page.title || `第${index + 1}页`,
      items: (page.items || []).map(item => toDesignItem(item, box))
    }))
  }
}

/** 工作副本 → 保存请求：位置写成毫米，元素按画布上的顺序编号 */
export function fromDesignDocument(doc: DesignDocument): ReportDocumentSave {
  return {
    name: doc.name.trim(),
    reportType: doc.reportType || 'report',
    coverImage: doc.coverImage,
    configJson: buildReportConfig(JSON.stringify(doc.config), doc.filterRoles, doc.layout),
    remark: doc.remark,
    pages: doc.pages.map(page => ({
      id: page.id,
      title: page.title.trim() || '未命名页',
      configJson: '{}',
      items: page.items.map((item, index): ReportItemDocumentSave => ({
        id: item.id,
        itemType: item.itemType,
        chartId: item.itemType === 'chart' ? item.chartId : undefined,
        panelId: item.itemType === 'panel' ? item.panelId : undefined,
        textContent: item.itemType === 'text' ? item.textContent : undefined,
        imageUrl: item.itemType === 'image' ? item.imageUrl || undefined : undefined,
        layoutJson: itemLayoutJson(clampRect(item.rect, contentSizeMm(doc.layout))),
        styleJson: JSON.stringify(item.style),
        configJson: Object.keys(item.config || {}).length > 0 ? JSON.stringify(item.config) : undefined,
        sortOrder: index
      }))
    }))
  }
}

/** 渲染数据里有多少张表（图表元素里表格类型的图，加面板引用里的表格图）；导出入口按它决定显示与否 */
export function countTables(data: ReportRenderData | null | undefined): number {
  let count = 0
  for (const page of data?.pages || []) {
    for (const item of page.items || []) {
      if (item.itemType === 'chart' && item.chartId && String(item.chartType) === 'table') count++
      if (item.itemType === 'panel') {
        for (const child of item.panel?.items || []) {
          if (child.chartId && String(child.chartType) === 'table') count++
        }
      }
    }
  }
  return count
}
