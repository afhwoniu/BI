import { ref, watch, onBeforeUnmount } from 'vue'

export interface SplitLayoutOptions {
  /** 本地存储键：各栏宽度与收起状态记在浏览器里，下次进来保持 */
  storageKey: string
  defaults: { left: number; right: number }
  limits: { left: { min: number; max: number }; right: { min: number; max: number } }
}

/**
 * 三栏工作台的布局：拖分隔条调宽、左右栏可收起、双击分隔条恢复默认。
 * 图表设计器和面板编辑器共用。中间一栏始终至少留 420px。
 */
export function useSplitLayout(options: SplitLayoutOptions) {
  const { storageKey, defaults, limits } = options
  const layout = ref({ ...defaults, hideLeft: false, hideRight: false })
  try {
    const saved = JSON.parse(localStorage.getItem(storageKey) || '{}')
    for (const side of ['left', 'right'] as const) {
      if (typeof saved[side] === 'number') layout.value[side] = Math.min(limits[side].max, Math.max(limits[side].min, saved[side]))
    }
    layout.value.hideLeft = saved.hideLeft === true
    layout.value.hideRight = saved.hideRight === true
  } catch { /* 本地存储坏了就用默认值 */ }
  watch(layout, (v) => localStorage.setItem(storageKey, JSON.stringify(v)), { deep: true })

  const resizing = ref<'' | 'left' | 'right'>('')
  let stopResizing: (() => void) | null = null

  // 左栏往右拖变宽，右栏往左拖变宽；拖之前先按当前窗口宽度算出上限，保证中间一栏不会被挤没
  function startResize(side: 'left' | 'right', e: MouseEvent) {
    e.preventDefault()
    stopResizing?.()
    const body = (e.currentTarget as HTMLElement).parentElement
    const bodyWidth = body?.clientWidth || 1200
    const otherWidth = side === 'left'
      ? (layout.value.hideRight ? 0 : layout.value.right)
      : (layout.value.hideLeft ? 0 : layout.value.left)
    const { min, max } = limits[side]
    const upper = Math.max(min, Math.min(max, bodyWidth - otherWidth - 420 - 60))
    const startX = e.clientX
    const startWidth = layout.value[side]
    const onMove = (ev: MouseEvent) => {
      const delta = side === 'left' ? ev.clientX - startX : startX - ev.clientX
      layout.value[side] = Math.round(Math.min(upper, Math.max(min, startWidth + delta)))
    }
    const onUp = () => {
      resizing.value = ''
      stopResizing = null
      document.removeEventListener('mousemove', onMove)
      document.removeEventListener('mouseup', onUp)
    }
    resizing.value = side
    document.addEventListener('mousemove', onMove)
    document.addEventListener('mouseup', onUp)
    stopResizing = onUp
  }

  function resetLayout() {
    layout.value = { ...defaults, hideLeft: layout.value.hideLeft, hideRight: layout.value.hideRight }
  }

  onBeforeUnmount(() => stopResizing?.())

  return { layout, resizing, startResize, resetLayout }
}
