/**
 * 报表设计器撤销 / 重做历史的单元测试。
 */
import { describe, expect, it } from 'vitest'
import { cloneJson, createHistory } from './history'

interface Doc {
  name: string
  items: Array<{ key: string; x: number; tags?: string[] }>
}

const doc = (name: string, x = 0): Doc => ({ name, items: [{ key: 'a', x, tags: ['t'] }] })

describe('cloneJson', () => {
  it('数组、嵌套对象都复制一份，字符串和数字直接共用', () => {
    const source = doc('甲', 3)
    const copy = cloneJson(source)
    expect(copy).toEqual(source)
    expect(copy).not.toBe(source)
    expect(copy.items).not.toBe(source.items)
    expect(copy.items[0]).not.toBe(source.items[0])
    expect(copy.items[0]!.tags).not.toBe(source.items[0]!.tags)
    // 改副本不影响原件
    copy.items[0]!.x = 9
    copy.items[0]!.tags!.push('u')
    expect(source.items[0]!.x).toBe(3)
    expect(source.items[0]!.tags).toEqual(['t'])
  })

  it('undefined、数字这些非对象原样返回', () => {
    expect(cloneJson(undefined)).toBeUndefined()
    expect(cloneJson(3)).toBe(3)
    expect(cloneJson(null)).toBeNull()
  })
})

describe('撤销 / 重做', () => {
  it('刚重置时没有可撤销、可重做的', () => {
    const h = createHistory<Doc>()
    h.reset(doc('起点'))
    expect(h.canUndo.value).toBe(false)
    expect(h.canRedo.value).toBe(false)
    expect(h.undo()).toBeNull()
    expect(h.redo()).toBeNull()
  })

  it('改一步就能撤销：回到起点；撤销以后能重做', () => {
    const h = createHistory<Doc>()
    h.reset(doc('起点'))
    h.push(doc('第一步'), '添加元素')
    expect(h.canUndo.value).toBe(true)
    expect(h.undoLabel.value).toBe('添加元素')

    const back = h.undo()
    expect(back!.name).toBe('起点')
    expect(h.canUndo.value).toBe(false)
    expect(h.canRedo.value).toBe(true)
    expect(h.redoLabel.value).toBe('添加元素')

    const again = h.redo()
    expect(again!.name).toBe('第一步')
    expect(h.canRedo.value).toBe(false)
  })

  it('一步一步往回走，顺序是反的', () => {
    const h = createHistory<Doc>()
    h.reset(doc('起点'))
    h.push(doc('一'), '一')
    h.push(doc('二'), '二')
    expect(h.undo()!.name).toBe('一')
    expect(h.undo()!.name).toBe('起点')
    expect(h.undo()).toBeNull()
  })

  it('撤销以后改了新东西，原来往后的那一段作废（不能再重做回去）', () => {
    const h = createHistory<Doc>()
    h.reset(doc('起点'))
    h.push(doc('一'), '一')
    h.push(doc('二'), '二')
    h.undo()
    h.push(doc('三分支'), '三')
    expect(h.canRedo.value).toBe(false)
    expect(h.undo()!.name).toBe('一')
    expect(h.redo()!.name).toBe('三分支')
  })

  it('历史里存的就是传进去的那个对象：所以调用方要先 cloneJson 再存', () => {
    const h = createHistory<Doc>()
    h.reset(cloneJson(doc('起点')))
    const live = doc('一', 1)
    // 正确用法：存拷贝
    h.push(cloneJson(live), '一')
    live.items[0]!.x = 100
    live.name = '被改了'
    h.undo()
    const restored = h.redo()!
    expect(restored.name).toBe('一')
    expect(restored.items[0]!.x).toBe(1)
  })

  it('只留最近的几份：再往前没有历史了', () => {
    const h = createHistory<Doc>({ limit: 3 })
    h.reset(doc('起点'))
    for (let i = 1; i <= 5; i++) h.push(doc(`第${i}步`), `第${i}步`)
    expect(h.undo()!.name).toBe('第4步')
    expect(h.undo()!.name).toBe('第3步')
    expect(h.canUndo.value).toBe(false)
    expect(h.undo()).toBeNull()
  })
})

describe('连续改动并成一步', () => {
  it('同一种改动、间隔很短：并成一步，撤销一次回到这两步之前', () => {
    let clock = 1000
    const h = createHistory<Doc>({ now: () => clock })
    h.reset(doc('起点'))
    clock += 100
    h.push(doc('打字1'), '修改名称', true)
    clock += 100
    h.push(doc('打字2'), '修改名称', true)
    expect(h.undo()!.name).toBe('起点')
    expect(h.canUndo.value).toBe(false)
  })

  it('隔得太久就算新的一步', () => {
    let clock = 1000
    const h = createHistory<Doc>({ mergeWindowMs: 800, now: () => clock })
    h.reset(doc('起点'))
    clock += 100
    h.push(doc('一'), '修改名称', true)
    clock += 801
    h.push(doc('二'), '修改名称', true)
    expect(h.undo()!.name).toBe('一')
    expect(h.undo()!.name).toBe('起点')
  })

  it('名字不同（换了别的操作）不合并；没说要合并的也不合并', () => {
    let clock = 1000
    const h = createHistory<Doc>({ now: () => clock })
    h.reset(doc('起点'))
    h.push(doc('一'), '添加元素')
    h.push(doc('二'), '移动元素', true)
    h.push(doc('三'), '删除元素', false)
    expect(h.undo()!.name).toBe('二')
    expect(h.undo()!.name).toBe('一')
    expect(h.undo()!.name).toBe('起点')
  })

  it('合并的间隔从上一次同种改动算起：一直在打字就一直并成一步', () => {
    let clock = 0
    const h = createHistory<Doc>({ now: () => clock })
    h.reset(doc('起点'))
    for (let i = 1; i <= 10; i++) {
      clock += 700
      h.push(doc(`打字${i}`), '修改名称', true)
    }
    expect(h.undo()!.name).toBe('起点')
  })
})

describe('rewrite', () => {
  it('每一份快照都被改写', () => {
    const h = createHistory<Doc>()
    h.reset(doc('起点'))
    h.push(doc('一'), '一')
    h.undo()
    h.rewrite(state => ({ ...state, name: `${state.name}!` }))
    expect(h.redo()!.name).toBe('一!')
    expect(h.undo()!.name).toBe('起点!')
  })
})
