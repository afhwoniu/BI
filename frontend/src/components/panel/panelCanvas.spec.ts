/**
 * 面板设计器电脑端画布：参考宽度与缩放比例的纯计算。
 */
import { describe, expect, it } from 'vitest'
import { PC_MAX_SCALE, PC_MIN_SCALE, clampPcScale, formatScale, parsePcCanvasWidth, pcFitScale, pcZoomStep } from './panelCanvas'

describe('读上次的参考宽度', () => {
  it('没存过、存坏了、不认识的值：都用 1280', () => {
    expect(parsePcCanvasWidth(null)).toBe(1280)
    expect(parsePcCanvasWidth('')).toBe(1280)
    expect(parsePcCanvasWidth('{坏的')).toBe(1280)
    expect(parsePcCanvasWidth('1000')).toBe(1280)
    expect(parsePcCanvasWidth('1280.5')).toBe(1280)
  })

  it('认识的宽度和「自适应」原样读回', () => {
    expect(parsePcCanvasWidth('1280')).toBe(1280)
    expect(parsePcCanvasWidth('1440')).toBe(1440)
    expect(parsePcCanvasWidth('1640')).toBe(1640)
    expect(parsePcCanvasWidth('auto')).toBe('auto')
  })
})

describe('适应中间区域的比例', () => {
  it('放得下就是 1：不放大，卡片按真实大小显示', () => {
    expect(pcFitScale(1800, 1280)).toBe(1)
    expect(pcFitScale(1312, 1280)).toBe(1)
  })

  it('放不下就按比例缩小（两侧各留 16 像素），只舍不入', () => {
    // (1180 - 32) / 1280 = 0.896875 → 0.89
    expect(pcFitScale(1180, 1280)).toBe(0.89)
    // (600 - 32) / 1640 = 0.346… → 0.34
    expect(pcFitScale(600, 1640)).toBe(0.34)
  })

  it('算出来的比例乘回参考宽度，不会超过可用宽度（否则会冒出横向滚动条）', () => {
    for (const width of [1280, 1440, 1640]) {
      for (let area = 100; area <= 2000; area += 7) {
        const used = pcFitScale(area, width) * width
        expect(used).toBeLessThanOrEqual(Math.max(100, area - 32) + 0.001)
      }
    }
  })

  it('中间区域特别窄（1280 宽的窗口两侧面板都展开）：照样放得下', () => {
    // 1280 窗口时中间区域约 315 像素：(315 - 32) / 1440 = 0.196 → 0.19
    expect(pcFitScale(315, 1440)).toBe(0.19)
    expect(pcFitScale(300, 1280)).toBe(0.2)
    // 区域被量成 0 或负数：按 100 算
    expect(pcFitScale(0, 1640)).toBe(0.06)
    expect(pcFitScale(0, 1280)).toBe(0.07)
  })

  it('参考宽度不合法时不缩放', () => {
    expect(pcFitScale(1000, 0)).toBe(1)
    expect(pcFitScale(1000, Number.NaN)).toBe(1)
  })
})

describe('手动缩放', () => {
  it('一档 10%，可以超过适应比例（最大 1.5），也可以缩到下限 0.05', () => {
    expect(pcZoomStep(1, 1)).toBe(1.1)
    expect(pcZoomStep(1.45, 1)).toBe(1.5)
    expect(pcZoomStep(0.9, -1)).toBe(0.8)
    expect(pcZoomStep(0.2, -1)).toBe(0.1)
    expect(pcZoomStep(0.1, -1)).toBe(0.05)
    expect(pcZoomStep(0.05, -1)).toBe(PC_MIN_SCALE)
    expect(pcZoomStep(1.45, 1)).toBe(PC_MAX_SCALE)
  })

  it('非法的比例当成 1 再算', () => {
    expect(clampPcScale(Number.NaN)).toBe(1)
    expect(pcZoomStep(Number.POSITIVE_INFINITY, -1)).toBe(0.9)
  })

  it('显示成百分比', () => {
    expect(formatScale(0.92)).toBe('92%')
    expect(formatScale(1)).toBe('100%')
  })
})
