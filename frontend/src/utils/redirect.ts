/**
 * 登录后要去的地址：只认站内的相对路径（以 / 开头，且不是 // 开头、不含协议或反斜杠）。
 * 登录页的 redirect 参数来自 URL，谁都能拼，不能拿它把人导向别的网站。
 * 不是合法的站内地址返回 undefined，由调用方给默认页。
 */
export function safeRedirect(raw: unknown): string | undefined {
  if (typeof raw !== 'string' || raw.length < 2) return undefined
  if (!raw.startsWith('/') || raw.startsWith('//') || raw.includes('://') || raw.includes('\\')) return undefined
  return raw
}
