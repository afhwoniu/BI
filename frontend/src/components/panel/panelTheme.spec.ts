import { describe, it, expect } from 'vitest'
import { computeScreenTransform, getPalettePreset, resolveDeviceAppearance, PALETTE_PRESETS } from './panelTheme'
import { defaultPanelDevices } from './panelConfig'

describe('panelTheme：配色与大屏缩放计算', () => {
  it('未知配色回落到默认商务配色', () => {
    expect(PALETTE_PRESETS.length).toBeGreaterThanOrEqual(3)
    expect(getPalettePreset('techBlue').id).toBe('techBlue')
    expect(getPalettePreset('unknown').id).toBe('default')
  })

  it('三端外观独立解析（支持电脑深色、大屏浅色）', () => {
    const devices = defaultPanelDevices()
    expect(resolveDeviceAppearance(devices, 'pc')).toMatchObject({ dark: false, paletteId: 'default' })
    expect(resolveDeviceAppearance(devices, 'screen')).toMatchObject({ dark: true, paletteId: 'techBlue' })

    devices.pc.theme = 'dark'
    devices.pc.palette = 'warmGold'
    devices.screen.theme = 'light'
    expect(resolveDeviceAppearance(devices, 'pc')).toMatchObject({ dark: true, paletteId: 'warmGold', background: '#0f172a' })
    expect(resolveDeviceAppearance(devices, 'screen')).toMatchObject({ dark: false, background: '#f0f2f5' })
  })

  it('contain：1080P 设计稿放到 100 寸 4K 屏上整数 2 倍铺满、无黑边，且提高绘制清晰度', () => {
    const t = computeScreenTransform(3840, 2160, 1920, 1080, 'contain', 1)
    expect(t).toEqual({ scaleX: 2, scaleY: 2, offsetX: 0, offsetY: 0, dpr: 2 })
  })

  it('contain：非 16:9 窗口保持比例并居中留边', () => {
    const t = computeScreenTransform(1600, 1200, 1920, 1080, 'contain', 1)
    expect(t.scaleX).toBeCloseTo(1600 / 1920, 4)
    expect(t.scaleY).toBe(t.scaleX)
    expect(t.offsetX).toBe(0)
    expect(t.offsetY).toBe(150) // (1200 - 900) / 2
  })

  it('stretch：拉伸铺满且不留边，DPR 上限钳在 3', () => {
    const t = computeScreenTransform(3840, 1080, 1920, 1080, 'stretch', 2)
    expect(t).toEqual({ scaleX: 2, scaleY: 1, offsetX: 0, offsetY: 0, dpr: 3 })
  })
})
