import { describe, it, expect } from 'vitest'
import { cellText, formatMeasure, numOf } from './chartFormat'

describe('chartFormat：表格单元格的显示文字（与后端导出的 Excel/CSV 一致）', () => {
  it('空值为空串，不是数字的按原样', () => {
    expect(formatMeasure(null)).toBe('')
    expect(formatMeasure(undefined)).toBe('')
    expect(formatMeasure('abc')).toBe('abc')
    expect(cellText(0)).toBe('0')
    expect(numOf(' 12 ')).toBe(12)
    expect(numOf('')).toBeNull()
    expect(numOf(' x ')).toBeNull()
    expect(numOf('12.5')).toBe(12.5)
  })

  it('小数位自动：最多 2 位，带千分位，去掉末尾的 0', () => {
    expect(formatMeasure(0)).toBe('0')
    expect(formatMeasure(1234567.891)).toBe('1,234,567.89')
    expect(formatMeasure(2.5)).toBe('2.5')
    expect(formatMeasure(1000)).toBe('1,000')
    expect(formatMeasure('12.50', null)).toBe('12.5')
    expect(formatMeasure(-1234.5)).toBe('-1,234.5')
  })

  it('按十进制四舍五入：恰好一半时进位（toFixed 按二进制的值取舍，结果不一样）', () => {
    expect((1.005).toFixed(2)).toBe('1.00')   // 1.005 在内存里是 1.0049999…
    expect(formatMeasure(2.345)).toBe('2.35')
    expect(formatMeasure(1.005)).toBe('1.01')
    expect(formatMeasure(2.344)).toBe('2.34')
    expect(formatMeasure(-2.345)).toBe('-2.35')
    expect(formatMeasure(-0.5)).toBe('-0.5')
    expect(formatMeasure(-0.004)).toBe('0')
  })

  it('进位可能一路进到整数', () => {
    expect(formatMeasure(9.999)).toBe('10')
    expect(formatMeasure(0.995)).toBe('1')
    expect(formatMeasure(999.995)).toBe('1,000')
  })

  it('指定了小数位：固定那么多位', () => {
    expect(formatMeasure(1234.5, { decimals: 0 })).toBe('1,235')
    expect(formatMeasure(1234.4, { decimals: 0 })).toBe('1,234')
    expect(formatMeasure(2.5, { decimals: 3 })).toBe('2.500')
    expect(formatMeasure(12, { decimals: 2 })).toBe('12.00')
  })

  it('百分比与单位：数值本身就是百分数（不再乘 100），百分比不带千分位', () => {
    expect(formatMeasure(12.5678, { type: 'percent' })).toBe('12.57%')
    expect(formatMeasure(12.5678, { type: 'percent', decimals: 1 })).toBe('12.6%')
    expect(formatMeasure(12345.678, { type: 'percent' })).toBe('12345.68%')
    expect(formatMeasure(12.5, { unit: '万元' })).toBe('12.5万元')
    expect(formatMeasure(1234.5, { decimals: 0, unit: '元' })).toBe('1,235元')
  })
})
