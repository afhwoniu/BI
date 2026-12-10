/**
 * 报表设计器的撤销 / 重做（快照式）。
 * 文档每改一次存一份完整快照：撤销 = 回到上一份，重做 = 往前再走一份。
 * 同一种连续改动（比如在输入框里打字）在很短时间内并成一步，否则按一下键就是一步，撤销起来太碎。
 * 只依赖 Vue 的响应式，不碰浏览器，可以单独测。
 */
import { computed, ref, shallowRef } from 'vue'

/**
 * 深拷贝 JSON 形状的数据：数组和普通对象各复制一份，字符串、数字这些原始值直接共用。
 * 内嵌图片的 base64 是很长的字符串，共用而不是复制，快照多了也不占内存。
 * 传进来的是 Vue 的响应式代理也可以，拷出来的是不含代理的普通对象。
 */
export function cloneJson<T>(value: T): T {
  if (Array.isArray(value)) return value.map(item => cloneJson(item)) as T
  if (value && typeof value === 'object') {
    const copy: Record<string, any> = {}
    for (const key of Object.keys(value)) copy[key] = cloneJson((value as Record<string, any>)[key])
    return copy as T
  }
  return value
}

interface HistoryEntry<T> {
  /** 这一步做了什么，给「撤销：移动元素」这样的提示用；最初那份没有动作，是空串 */
  label: string
  state: T
  /** 这一步发生的时间：用来判断前后两步算不算「连续」 */
  at: number
}

export interface HistoryOptions {
  /** 最多留多少份快照，超了丢最早的 */
  limit?: number
  /** 同一种改动在这个时间（毫秒）内并成一步 */
  mergeWindowMs?: number
  /** 取当前时间；测试里换成可控的 */
  now?: () => number
}

/**
 * 建一份撤销历史。用法：
 * - 载入文档后 reset(初始状态)；
 * - 文档每改一次 push(改完的状态, 这一步的名字, 是否并入上一步)；
 * - undo() / redo() 返回要回到的状态。注意返回的是存着的快照本身，用之前要先 cloneJson 一份，
 *   不然改文档会把快照一起改掉。
 */
export function createHistory<T>(options: HistoryOptions = {}) {
  const limit = Math.max(2, Math.floor(options.limit ?? 60))
  const mergeWindowMs = options.mergeWindowMs ?? 800
  const now = options.now ?? (() => Date.now())

  // shallowRef：快照里是完整文档，不需要再变成响应式（也免得取出来的是代理、一改就把快照改了）
  const entries = shallowRef<HistoryEntry<T>[]>([])
  /** 当前停在哪一份上（下标） */
  const cursor = ref(0)

  const canUndo = computed(() => cursor.value > 0)
  const canRedo = computed(() => cursor.value < entries.value.length - 1)
  /** 撤销会撤掉哪一步 */
  const undoLabel = computed(() => (canUndo.value ? entries.value[cursor.value]!.label : ''))
  /** 重做会重做哪一步 */
  const redoLabel = computed(() => (canRedo.value ? entries.value[cursor.value + 1]!.label : ''))

  /** 重新开始（载入了另一份文档）：这一份就是起点，之前的历史都不要了 */
  function reset(state: T) {
    entries.value = [{ label: '', state, at: now() }]
    cursor.value = 0
  }

  /**
   * 文档改了，记一份快照。
   * merge = true：和上一步是同一种改动、而且隔得很近，就并进上一步（只更新它的状态）。
   * 撤销过之后再改，原来「往后」的那段就作废了。
   */
  function push(state: T, label: string, merge = false) {
    // 截掉当前之后的部分
    const list = entries.value.slice(0, cursor.value + 1)
    const last = list[list.length - 1]
    const at = now()
    if (merge && last && last.label === label && at - last.at <= mergeWindowMs) {
      list[list.length - 1] = { label: last.label, state, at }
    } else {
      list.push({ label, state, at })
    }
    if (list.length > limit) list.splice(0, list.length - limit)
    cursor.value = list.length - 1
    entries.value = list
  }

  /** 回到上一步；已经在最早的状态时返回 null */
  function undo(): T | null {
    if (!canUndo.value) return null
    cursor.value -= 1
    return entries.value[cursor.value]!.state
  }

  /** 往前走一步；没有可重做的时返回 null */
  function redo(): T | null {
    if (!canRedo.value) return null
    cursor.value += 1
    return entries.value[cursor.value]!.state
  }

  /** 批量改写所有快照（保存后把元素的临时键换成正式编号用） */
  function rewrite(transform: (state: T) => T) {
    entries.value = entries.value.map(entry => ({ ...entry, state: transform(entry.state) }))
  }

  return { canUndo, canRedo, undoLabel, redoLabel, reset, push, undo, redo, rewrite }
}
