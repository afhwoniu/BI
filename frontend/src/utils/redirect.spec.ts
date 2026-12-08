import { describe, it, expect } from 'vitest'
import { safeRedirect } from './redirect'

describe('safeRedirect：只认站内相对路径', () => {
  it('保留合法的站内地址和查询参数', () => {
    expect(safeRedirect('/m')).toBe('/m')
    expect(safeRedirect('/m/panel/2?f.time=2025-02-01,2025-02-28')).toBe('/m/panel/2?f.time=2025-02-01,2025-02-28')
    expect(safeRedirect('/panel/preview/2')).toBe('/panel/preview/2')
  })

  it('拒绝外部链接、双斜杠、反斜杠与空值', () => {
    expect(safeRedirect('https://evil.example/a')).toBeUndefined()
    expect(safeRedirect('//evil.example/a')).toBeUndefined()
    expect(safeRedirect('/\\evil.example')).toBeUndefined()
    expect(safeRedirect('/foo?next=https://evil.example')).toBeUndefined()
    expect(safeRedirect('/')).toBeUndefined()
    expect(safeRedirect('')).toBeUndefined()
    expect(safeRedirect(undefined)).toBeUndefined()
  })
})
