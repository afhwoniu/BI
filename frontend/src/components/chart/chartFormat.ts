/**
 * 表格单元格的显示文字。与后端 TableModelBuilder.FormatCell 是同一套规则：
 * 页面上显示的数字必须和导出的 Excel / CSV 里的一模一样，所以两边不各写一份。
 */

/** 度量的数值格式（图表定义 v2 的 measures[].format） */
export interface MeasureFormat {
  /** number=数值, percent=百分比 */
  type?: string | null
  /** 小数位（0-4）；空 = 自动（最多 2 位） */
  decimals?: number | null
  /** 单位后缀（如 "万元"） */
  unit?: string | null
}

/** 单元格里的文字：空值为空串，其余按原样 */
export function cellText(v: any): string {
  return v === null || v === undefined ? '' : String(v)
}

/** 数值（不能转成数字的为 null） */
export function numOf(v: any): number | null {
  if (v === null || v === undefined) return null
  const s = String(v).trim()
  if (!s) return null
  const n = Number(s)
  return Number.isFinite(n) ? n : null
}

const group = (digits: string) => digits.replace(/\B(?=(\d{3})+(?!\d))/g, ',')

/**
 * 按十进制四舍五入（恰好一半时进位），保留 digits 位小数，返回绝对值的整数部分与小数部分。
 * 不用 toFixed：它按二进制存储的值取舍，(1.005).toFixed(2) 得到 "1.00"，而后端按十进制算出 1.01，页面和导出会对不上。
 */
function roundDecimal(n: number, digits: number): [string, string] {
  // 先取 10 位小数，抹掉二进制表示带来的误差（2.345 在内存里是 2.3449999…）
  const [int0, frac0 = ''] = Math.abs(n).toFixed(10).split('.')
  let int = int0
  let frac = frac0.slice(0, digits)
  if (frac0.length > digits && frac0[digits] >= '5') {
    // 进位可能一路进到整数
    const width = int0.length + digits
    const bumped = (BigInt(int0 + frac) + 1n).toString().padStart(width, '0')
    int = bumped.slice(0, bumped.length - digits)
    frac = bumped.slice(bumped.length - digits)
  }
  return [int, frac]
}

/** 绝对值的文字：grouped = 带千分位，strip = 去掉小数末尾的 0 */
function digitsText(n: number, digits: number, grouped: boolean, strip: boolean): string {
  const [int, frac0] = roundDecimal(n, digits)
  const frac = strip ? frac0.replace(/0+$/, '') : frac0
  const sign = n < 0 && (int !== '0' || Number(frac0) !== 0) ? '-' : ''
  return `${sign}${grouped ? group(int) : int}${frac ? '.' + frac : ''}`
}

/**
 * 度量值的显示文字（后端 FormatCell 的前端版）：
 * 空值为空串，不是数字的按原样；小数位留空 = 最多 2 位并带千分位，指定了 = 固定那么多位；
 * 百分比 = 数值 + %（没指定小数位时固定 2 位、不带千分位）；单位跟在最后。
 */
export function formatMeasure(v: any, format?: MeasureFormat | null): string {
  const n = numOf(v)
  if (n === null) return cellText(v)
  const unit = format?.unit ?? ''
  if ((format?.type || '').toLowerCase() === 'percent') {
    const decimals = format!.decimals == null ? 2 : format!.decimals
    return `${digitsText(n, decimals, false, false)}%${unit}`
  }
  const decimals = format?.decimals == null ? 2 : format.decimals
  return digitsText(n, decimals, true, format?.decimals == null) + unit
}
