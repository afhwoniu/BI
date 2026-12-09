import DOMPurify, { type DOMPurify as PurifierInstance } from 'dompurify'

/**
 * 报表文本元素输出前的第二次清洗（第一次在后端：保存时和输出时各按白名单清洗一遍）。
 * 白名单与后端 RichTextSanitizer 保持一致：这里只放行文字排版要用的标签、属性和样式，
 * class / id 不放行（能盖住页面样式、能冒名页面全局变量），地址只认 http / https / mailto 和站内相对地址。
 */

/** 与后端 AllowedTags 一致 */
export const ALLOWED_HTML_TAGS = [
  'p', 'div', 'span', 'br', 'hr', 'b', 'strong', 'i', 'em', 'u', 's', 'del', 'sub', 'sup',
  'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'ul', 'ol', 'li', 'blockquote', 'pre', 'code',
  'a', 'table', 'thead', 'tbody', 'tfoot', 'tr', 'td', 'th', 'img'
]

/** 与后端 TagAttributes 一致（"*" 的 style、title 加上各标签自己的） */
export const ALLOWED_HTML_ATTRS = ['style', 'title', 'href', 'src', 'alt', 'width', 'height', 'colspan', 'rowspan']

/** 与后端 CssProperties 一致：只留文字外观，定位、层级、尺寸不放行 */
export const ALLOWED_CSS_PROPS = [
  'color', 'background-color', 'font-size', 'font-weight', 'font-style', 'font-family',
  'text-align', 'text-decoration', 'text-decoration-line', 'line-height', 'white-space'
]

/** 样式值：与后端同一套限制——不许出现括号（挡住 url()、expression()）、转义符和引号以外的符号 */
const CSS_VALUE = /^[A-Za-z0-9 #,.%\-]+$/

/**
 * 地址协议：http / https / mailto，或者不带协议的相对地址（data: 等一律不要）。
 * 第三种写法照搬 DOMPurify 的默认规则：协议名后面必须紧跟冒号才算协议，否则是相对地址
 */
const SAFE_URL = /^(?:https?:|mailto:)|^[^a-z]|^[a-z+.\-]+(?:[^a-z+.\-:]|$)/i

/** 没有可用的清洗器时（非浏览器环境）：整段按文字显示，不输出任何标签 */
export function escapeHtml(html: string): string {
  return html
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

/** 只保留白名单里的样式属性 */
export function filterStyle(style: string | null | undefined): string {
  if (!style) return ''
  const kept: string[] = []
  for (const part of style.split(';')) {
    const idx = part.indexOf(':')
    if (idx < 0) continue
    const prop = part.slice(0, idx).trim().toLowerCase()
    const value = part.slice(idx + 1).trim()
    if (!ALLOWED_CSS_PROPS.includes(prop)) continue
    if (!value || value.length > 120 || !CSS_VALUE.test(value)) continue
    kept.push(`${prop}: ${value}`)
  }
  return kept.join('; ')
}

/** 地址可用时返回它，否则返回空串（属性会被去掉） */
export function filterUrl(url: string | null | undefined): string {
  if (!url) return ''
  // 与后端一致：浏览器会忽略地址里的制表符和换行（"java\tscript:" 在它眼里就是 "javascript:"），先去掉再判断
  const text = url.replace(/[\t\n\r]/g, '').trim()
  if (!text || text.length > 4000) return ''
  if (/^[a-z][a-z0-9+.\-]*:/i.test(text)) return SAFE_URL.test(text) ? text : ''
  // 不带协议：相对地址。反斜杠会被某些服务器当成斜杠，不要
  return /[\\<>"'`\s]/.test(text) ? '' : text
}

export interface HtmlSanitizer {
  sanitize(html: string): string
}

/** 最小接口：只用到 isSupported、setConfig、addHook、sanitize，便于替身测试 */
export type Purifier = Pick<PurifierInstance, 'isSupported' | 'setConfig' | 'addHook'> & Partial<Pick<PurifierInstance, 'sanitize'>>

let shared: HtmlSanitizer | null | undefined

/** 把白名单策略配到 DOMPurify 上：标签、属性、地址协议在配置里，样式和地址再用钩子按后端规则过滤一遍 */
export function createSanitizer(purifier: Purifier | null | undefined): HtmlSanitizer | null {
  if (!purifier || !purifier.isSupported || typeof purifier.sanitize !== 'function') return null
  purifier.setConfig({
    ALLOWED_TAGS: ALLOWED_HTML_TAGS,
    ALLOWED_ATTR: ALLOWED_HTML_ATTRS,
    ALLOW_DATA_ATTR: false,
    ALLOWED_URI_REGEXP: SAFE_URL,
    FORBID_TAGS: ['style', 'script', 'iframe', 'object', 'embed', 'form', 'input', 'button', 'textarea', 'select'],
    FORBID_ATTR: ['class', 'id', 'name', 'target'],
    KEEP_CONTENT: true
  })
  // setConfig 会清掉钩子，所以钩子在它之后加
  purifier.addHook('uponSanitizeAttribute', (_node, data) => {
    if (data.attrName === 'style') data.attrValue = filterStyle(data.attrValue)
  })
  purifier.addHook('afterSanitizeAttributes', node => {
    for (const attr of Array.from(node.attributes)) {
      if (attr.name !== 'href' && attr.name !== 'src') continue
      const safe = filterUrl(attr.value)
      if (safe) attr.value = safe
      else node.removeAttribute(attr.name)
    }
  })
  return { sanitize: (html: string) => purifier.sanitize!(html) }
}

function defaultSanitizer(): HtmlSanitizer | null {
  if (shared !== undefined) return shared
  try {
    shared = createSanitizer(DOMPurify)
  } catch {
    shared = null
  }
  return shared
}

/**
 * 文本元素输出前清洗。拿不到可用的清洗器时（没有 DOM 的环境）不冒险输出原文，整段按文字显示。
 */
export function safeHtml(html: string | null | undefined, sanitizer: HtmlSanitizer | null = defaultSanitizer()): string {
  if (!html) return ''
  return sanitizer ? sanitizer.sanitize(html) : escapeHtml(html)
}
