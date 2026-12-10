/**
 * 面板设计器「电脑端画布」的参考宽度与缩放（纯计算，不碰浏览器，单测直接引入）。
 *
 * 实际页面（运行时）的宽度跟着窗口变。设计器里如果也跟着变，中间区域被两侧面板和窗口宽度一挤，
 * 卡片就被压成细条，和真正打开的面板对不上。所以设计器里改成：
 * 先按一个固定的「参考宽度」把卡片排好，再把整块画布等比缩放到中间区域能放下的大小——
 * 和大屏画布、报表设计器是同一个思路。「自适应」= 以前的做法（画布跟着中间区域变）。
 */

/** 参考宽度：数字 = 按这个宽度排；'auto' = 跟着中间区域变 */
export type PcCanvasWidth = number | 'auto'

export const PC_DEFAULT_WIDTH = 1280
/** 上次选的参考宽度记在浏览器本地的这个键里 */
export const PC_WIDTH_STORAGE_KEY = 'bi.panel.designer.pcWidth'
export const PC_WIDTH_PRESETS: readonly number[] = [1280, 1440, 1640]

export const PC_WIDTH_OPTIONS: Array<{ label: string; value: PcCanvasWidth }> = [
  { label: '1280 宽', value: 1280 },
  { label: '1440 宽', value: 1440 },
  { label: '1640 宽', value: 1640 },
  { label: '自适应', value: 'auto' }
]

/**
 * 比例的下限和上限。下限只用来防止比例小到没意义：按它算，参考宽度 1640 的画布缩到 82 像素宽就不再缩了，
 * 更窄的中间区域（实际上遇不到）才会出现横向滚动条。上限防止手动放得过大。
 */
export const PC_MIN_SCALE = 0.05
export const PC_MAX_SCALE = 1.5
const ZOOM_STEP = 0.1
/** 中间区域两侧各留的空白 */
const SIDE_GAP = 16
/** 中间区域最窄按这个宽度算 */
const MIN_AVAIL = 100

/** 读上次的选择：没有、坏了或者是不认识的值，都用默认的 1280 */
export function parsePcCanvasWidth(raw: string | null | undefined): PcCanvasWidth {
  if (raw === 'auto') return 'auto'
  const n = Number(raw)
  return PC_WIDTH_PRESETS.includes(n) ? n : PC_DEFAULT_WIDTH
}

/** 比例收在合理范围内，只保留两位小数（四舍五入） */
export function clampPcScale(scale: number): number {
  if (!Number.isFinite(scale)) return 1
  return Math.min(PC_MAX_SCALE, Math.max(PC_MIN_SCALE, Math.round(scale * 100) / 100))
}

/**
 * 「适应中间区域」的比例：放得下就是 1（不放大，卡片按真实大小显示），
 * 放不下就按比例缩小。containerWidth 是中间滚动区域的宽度（两侧各留一点空白）。
 * 缩小时只舍不入：四舍五入可能进位，页面就比区域宽出一两个像素、冒出横向滚动条。
 */
export function pcFitScale(containerWidth: number, referenceWidth: number): number {
  if (!(referenceWidth > 0)) return 1
  const avail = Math.max(MIN_AVAIL, containerWidth - 2 * SIDE_GAP)
  const ratio = avail / referenceWidth
  const fit = ratio >= 1 ? 1 : Math.floor(ratio * 100) / 100
  // 下限只防 0：正常宽度下到这里之前就已经放得下了
  return Math.max(PC_MIN_SCALE, fit)
}

/** 放大 / 缩小一档：手动调过的比例可以超过适应比例（这时中间区域会出现滚动条） */
export function pcZoomStep(scale: number, direction: 1 | -1): number {
  return clampPcScale(Math.round((clampPcScale(scale) + direction * ZOOM_STEP) * 100) / 100)
}

/** 比例的显示文字：0.92 → 92% */
export function formatScale(scale: number): string {
  return `${Math.round(scale * 100)}%`
}
