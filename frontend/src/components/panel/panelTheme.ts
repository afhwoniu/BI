/**
 * 多端面板主题、配色预设与大屏等比缩放计算（纯函数，无浏览器/路由依赖，可直接单测）。
 * 配色同时作用于页面色调与图表默认色板；图表自身手动指定的颜色优先。
 */
import type { PanelDevicesConfig, PanelThemeMode } from './panelConfig'
import type { PanelDevice } from './panelLayout'

export interface PalettePreset {
  id: string
  label: string
  accent: string
  colors: string[]
}

export const PALETTE_PRESETS: PalettePreset[] = [
  {
    id: 'default',
    label: '默认商务',
    accent: '#409eff',
    colors: ['#5470c6', '#91cc75', '#fac858', '#ee6666', '#73c0de', '#3ba272', '#fc8452', '#9a60b4']
  },
  {
    id: 'techBlue',
    label: '深海科技蓝',
    accent: '#00d4ff',
    colors: ['#00d4ff', '#38bdf8', '#22d3ee', '#34d399', '#fbbf24', '#f87171', '#a78bfa', '#60a5fa']
  },
  {
    id: 'warmGold',
    label: '暖金暗夜',
    accent: '#f59e0b',
    colors: ['#f59e0b', '#fb923c', '#f43f5e', '#10b981', '#38bdf8', '#eab308', '#c084fc', '#fb7185']
  }
]

export interface BackgroundPreset {
  label: string
  value: string
  dark: boolean
}

export const SCREEN_BACKGROUNDS: BackgroundPreset[] = [
  { label: '深海蓝（纯色）', value: '#0a1628', dark: true },
  { label: '星夜蓝（渐变）', value: 'radial-gradient(circle at 50% 15%, #123163 0%, #071122 100%)', dark: true },
  { label: '曜石黑（纯色）', value: '#111827', dark: true },
  { label: '暖金夜（渐变）', value: 'linear-gradient(160deg, #211711 0%, #0e0b0a 100%)', dark: true },
  { label: '浅灰白（浅色大屏）', value: '#f0f2f5', dark: false }
]

export function getPalettePreset(id?: string | null): PalettePreset {
  return PALETTE_PRESETS.find(p => p.id === id) || PALETTE_PRESETS[0]
}

export interface ResolvedDeviceAppearance {
  theme: PanelThemeMode
  dark: boolean
  paletteId: string
  colors: string[]
  accent: string
  background: string
  titleStyle: 'simple' | 'tech' | 'center'
  cardStyle: 'tech' | 'plain' | 'glow'
}

export function resolveDeviceAppearance(
  devices: PanelDevicesConfig,
  device: PanelDevice
): ResolvedDeviceAppearance {
  if (device === 'screen') {
    const s = devices.screen
    const dark = s.theme !== 'light'
    const pal = getPalettePreset(s.palette)
    const bg = s.background || (dark ? '#0a1628' : '#f0f2f5')
    return {
      theme: dark ? 'dark' : 'light',
      dark,
      paletteId: pal.id,
      colors: pal.colors,
      accent: pal.accent,
      background: dark ? bg : (bg === '#0a1628' ? '#f0f2f5' : bg),
      titleStyle: s.titleStyle || 'simple',
      cardStyle: s.cardStyle || 'tech'
    }
  }
  const d = devices[device]
  const dark = d.theme === 'dark'
  const pal = getPalettePreset(d.palette)
  return {
    theme: dark ? 'dark' : 'light',
    dark,
    paletteId: pal.id,
    colors: pal.colors,
    accent: pal.accent,
    background: dark ? '#0f172a' : (device === 'mobile' ? '#f5f6f8' : '#f0f2f5'),
    titleStyle: 'simple',
    cardStyle: 'plain'
  }
}

export interface ScreenTransform {
  scaleX: number
  scaleY: number
  offsetX: number
  offsetY: number
  /** 给 ECharts 的清晰度倍率（防 1080P 设计稿放大到 4K 屏发虚，上限 3） */
  dpr: number
}

/**
 * 计算大屏播放页的窗口缩放参数。
 *  - contain（默认）：按宽高较小比等比缩放并居中（16:9 屏上铺满无黑边，非 16:9 窗口留黑边不变形）；
 *  - stretch：分别按宽高拉伸铺满。
 */
export function computeScreenTransform(
  viewportW: number,
  viewportH: number,
  designW: number,
  designH: number,
  mode: 'contain' | 'stretch' = 'contain',
  devicePixelRatio = 1
): ScreenTransform {
  const vw = Math.max(1, viewportW)
  const vh = Math.max(1, viewportH)
  const dw = Math.max(1, designW)
  const dh = Math.max(1, designH)
  const baseDpr = Math.max(1, devicePixelRatio || 1)

  if (mode === 'stretch') {
    const scaleX = vw / dw
    const scaleY = vh / dh
    return {
      scaleX,
      scaleY,
      offsetX: 0,
      offsetY: 0,
      dpr: Math.min(3, Math.max(baseDpr, baseDpr * Math.max(scaleX, scaleY)))
    }
  }

  const scale = Math.min(vw / dw, vh / dh)
  return {
    scaleX: scale,
    scaleY: scale,
    offsetX: Math.round((vw - dw * scale) / 2),
    offsetY: Math.round((vh - dh * scale) / 2),
    dpr: Math.min(3, Math.max(baseDpr, baseDpr * scale))
  }
}
