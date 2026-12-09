import { describe, it, expect, vi } from 'vitest'
import {
  ALLOWED_HTML_TAGS, ALLOWED_HTML_ATTRS, ALLOWED_CSS_PROPS,
  escapeHtml, filterStyle, filterUrl, createSanitizer, safeHtml,
  type Purifier
} from './safeHtml'

/** 记下配置和钩子的替身（单元测试跑在 node 里，没有 DOM，真的 DOMPurify 用不了）。真的 sanitize 是一组重载，这里按最小接口断言 */
function fakePurifier(sanitize?: (html: string) => string) {
  const hooks: Record<string, (...args: any[]) => void> = {}
  const order: string[] = []
  const setConfig = vi.fn((_cfg: Record<string, any>) => { order.push('setConfig') })
  const addHook = vi.fn((name: string, fn: (...args: any[]) => void) => { order.push(`hook:${name}`); hooks[name] = fn })
  const sanitizeMock = vi.fn(sanitize || ((html: string) => html))
  const purifier = { isSupported: true, setConfig, addHook, sanitize: sanitizeMock } as unknown as Purifier
  return { purifier, setConfig, sanitizeMock, hooks, order }
}

function unsupportedPurifier(isSupported: boolean): Purifier {
  return { isSupported, setConfig: vi.fn(), addHook: vi.fn() } as unknown as Purifier
}

function fakeElement(attrs: Record<string, string>) {
  const element = {
    attributes: Object.entries(attrs).map(([name, value]) => ({ name, value })),
    removed: [] as string[],
    removeAttribute(name: string) { this.removed.push(name) }
  }
  return element
}

describe('前端二次清洗的纯函数', () => {
  it('样式只留白名单里的属性，值里不许有括号和转义符', () => {
    expect(filterStyle('color: #f00; font-size: 14pt; position: absolute; top: 0')).toBe('color: #f00; font-size: 14pt')
    expect(filterStyle('COLOR:red;text-align:center;;')).toBe('color: red; text-align: center')
    // url()、expression() 靠括号执行
    expect(filterStyle('background-color: url(javascript:alert(1)); color: red')).toBe('color: red')
    expect(filterStyle('color: expr\\65 ssion(alert(1))')).toBe('')
    expect(filterStyle('color: ' + 'a'.repeat(130))).toBe('')
    expect(filterStyle('')).toBe('')
    expect(filterStyle(undefined)).toBe('')
    expect(filterStyle(null)).toBe('')
  })

  it('地址只认 http / https / mailto 和站内相对地址', () => {
    expect(filterUrl('https://a.b/c?d=1')).toBe('https://a.b/c?d=1')
    expect(filterUrl('HTTP://a.b')).toBe('HTTP://a.b')
    expect(filterUrl('mailto:a@b.c')).toBe('mailto:a@b.c')
    expect(filterUrl('/files/a.png')).toBe('/files/a.png')
    expect(filterUrl('../a.png#x')).toBe('../a.png#x')
    expect(filterUrl('javascript:alert(1)')).toBe('')
    expect(filterUrl('JaVaScRiPt:alert(1)')).toBe('')
    expect(filterUrl('vbscript:msgbox(1)')).toBe('')
    expect(filterUrl('data:text/html;base64,PHNjcmlwdD4=')).toBe('')
    // 浏览器会忽略地址里的制表符和换行
    expect(filterUrl('java\tscript:alert(1)')).toBe('')
    expect(filterUrl('jav\nascript:alert(1)')).toBe('')
    expect(filterUrl('https://a.b/\npath')).toBe('https://a.b/path')
    // 引号、反斜杠、尖括号：不同解析器处理不一，直接不要
    expect(filterUrl('/a"b')).toBe('')
    expect(filterUrl('/a\\b')).toBe('')
    expect(filterUrl('/a<b>')).toBe('')
    expect(filterUrl('')).toBe('')
    expect(filterUrl(null)).toBe('')
  })

  it('没有清洗器时整段按文字显示', () => {
    expect(escapeHtml('<img src=x onerror="alert(1)"> & \'')).toBe('&lt;img src=x onerror=&quot;alert(1)&quot;&gt; &amp; &#39;')
  })

  it('白名单与后端一致', () => {
    expect(ALLOWED_HTML_TAGS).toContain('table')
    expect(ALLOWED_HTML_TAGS).not.toContain('font')
    expect(ALLOWED_HTML_ATTRS).not.toContain('class')
    expect(ALLOWED_CSS_PROPS).not.toContain('position')
  })
})

describe('把白名单策略配到 DOMPurify 上', () => {
  it('配置先行，钩子后加（setConfig 会清掉之前加的钩子），标签、属性、协议都收紧', () => {
    const { purifier, setConfig, order } = fakePurifier()
    const sanitizer = createSanitizer(purifier)
    expect(sanitizer).not.toBeNull()
    expect(setConfig).toHaveBeenCalledTimes(1)
    const config = setConfig.mock.calls[0]![0]
    expect(config.ALLOWED_TAGS).toEqual(ALLOWED_HTML_TAGS)
    expect(config.ALLOWED_ATTR).toEqual(ALLOWED_HTML_ATTRS)
    expect(config.ALLOW_DATA_ATTR).toBe(false)
    expect(config.FORBID_ATTR).toEqual(['class', 'id', 'name', 'target'])
    expect(config.FORBID_TAGS).toContain('script')
    expect(order.slice(0, 2)).toEqual(['setConfig', 'hook:uponSanitizeAttribute'])
    expect(order[2]).toBe('hook:afterSanitizeAttributes')
  })

  it('样式钩子按后端规则再过滤一遍，地址钩子去掉不该有的地址', () => {
    const { purifier, hooks } = fakePurifier()
    createSanitizer(purifier)

    const styleData = { attrName: 'style', attrValue: 'color: red; position: fixed' }
    hooks.uponSanitizeAttribute(null, styleData)
    expect(styleData.attrValue).toBe('color: red')
    const other = { attrName: 'title', attrValue: 'x' }
    hooks.uponSanitizeAttribute(null, other)
    expect(other.attrValue).toBe('x')

    const bad = fakeElement({ href: 'javascript:alert(1)', src: 'https://a.b/x.png', title: 't' })
    hooks.afterSanitizeAttributes(bad)
    expect(bad.removed).toEqual(['href'])
    expect(bad.attributes.find(a => a.name === 'src')!.value).toBe('https://a.b/x.png')

    const spaced = fakeElement({ href: ' https://a.b/x\t' })
    hooks.afterSanitizeAttributes(spaced)
    expect(spaced.attributes[0]!.value).toBe('https://a.b/x')
  })

  it('没有可用的清洗器时返回 null：不支持的、没有 sanitize 方法的', () => {
    expect(createSanitizer(null)).toBeNull()
    expect(createSanitizer(undefined)).toBeNull()
    expect(createSanitizer(unsupportedPurifier(false))).toBeNull()
    expect(createSanitizer(unsupportedPurifier(true))).toBeNull()
  })
})

describe('safeHtml', () => {
  it('用传入的清洗器；空内容直接给空串，不经过清洗器', () => {
    const { purifier, sanitizeMock } = fakePurifier(html => html.replace(/<script>/g, ''))
    const sanitizer = createSanitizer(purifier)
    expect(sanitizer).not.toBeNull()
    expect(safeHtml('<script>x', sanitizer)).toBe('x')
    expect(sanitizeMock).toHaveBeenCalledTimes(1)
    expect(safeHtml('', sanitizer)).toBe('')
    expect(safeHtml(null, sanitizer)).toBe('')
    expect(safeHtml(undefined, sanitizer)).toBe('')
    expect(sanitizeMock).toHaveBeenCalledTimes(1)
  })

  it('没有清洗器时按文字显示，不输出原文', () => {
    expect(safeHtml('<b>x</b>', null)).toBe('&lt;b&gt;x&lt;/b&gt;')
  })
})
