/**
 * 图表类别顺序的兜底排序：后端已经排好时结果不变；乱序进来（旧后端、外部数据源）时按和后端一样的规则排。
 * 重点盯 TOP N 的「其他」：它不是一个真实的类别，不论按什么排都固定在最后。
 */
import { describe, expect, it } from 'vitest'
import { orderChartResult } from './chartOrder'
import type { ChartQueryResult, SeriesData } from '@/api/chart'

const series = (...rows: [string, ...(number | null)[]][]): SeriesData[] => rows.map(([name, ...data]) => ({ name, data }))

function result(categories: string[], main: SeriesData[], extra?: Partial<ChartQueryResult>): ChartQueryResult {
  return { categories, series: main, rawData: [], ...extra }
}

describe('orderChartResult', () => {
  it('日期粒度按时间先后排，取前 N 个时间段的「其他」留在最后', () => {
    const r = result(['2025-03', '其他', '2025-01', '2025-02'], series(['女', 3, 9, 1, 2], ['男', 4, 10, 2, 3]), {
      yoySeries: series(['去年同期', 30, 90, 10, 20]),
      momSeries: series(['上期', 31, 91, 11, 21])
    })

    const out = orderChartResult(r, { dimensions: [{ field: 'd', granularity: 'month' }], seriesDimension: { field: 's' } })

    expect(out.categories).toEqual(['2025-01', '2025-02', '2025-03', '其他'])
    // 本期、同比、环比三组按同一个下标顺序重排
    expect(out.series.map(s => s.data)).toEqual([[1, 2, 3, 9], [2, 3, 4, 10]])
    expect(out.yoySeries?.[0].data).toEqual([10, 20, 30, 90])
    expect(out.momSeries?.[0].data).toEqual([11, 21, 31, 91])
    // 不改传进来的对象
    expect(r.categories).toEqual(['2025-03', '其他', '2025-01', '2025-02'])
  })

  it('按类别名称排：「其他」排在最后，不按拼音混在中间', () => {
    const asc = orderChartResult(result(['其他', '内科', '外科'], series(['人次', 90, 50, 13])), { sort: { field: 'dimension', dir: 'asc' } })
    expect(asc.categories).toEqual(['内科', '外科', '其他'])

    const desc = orderChartResult(result(['其他', '内科', '外科'], series(['人次', 90, 50, 13])), { sort: { field: 'dimension', dir: 'desc' } })
    expect(desc.categories).toEqual(['外科', '内科', '其他'])
  })

  it('带系列维度按各系列相加的合计排；并列按名称（方向同主排序）；全空的排最后；「其他」不参与', () => {
    const r = result(['丁', '其他', '甲', '丙', '乙'], series(['女', 1, 70, 5, 3, null], ['男', 1, 30, 5, 3, null]))
    const spec = { dimensions: [{ field: 'd' }], seriesDimension: { field: 's' } }

    expect(orderChartResult(r, spec).categories).toEqual(['甲', '丙', '丁', '乙', '其他'])
    // 升序：丁的合计 2 最小，丙、甲并列（名称升序），乙全空——不管升降，全空的都排最后
    const asc = orderChartResult(r, { ...spec, sort: { dir: 'asc' } })
    expect(asc.categories).toEqual(['丁', '丙', '甲', '乙', '其他'])
    expect(asc.series.map(s => s.data)).toEqual([[1, 3, 5, null, 70], [1, 3, 5, null, 30]])
  })

  it('按指定的那个度量（系列）排', () => {
    const r = result(['甲', '乙', '丙', '其他'], series(['女', 1, 9, 5, 70], ['男', 9, 1, 5, 30]))

    const out = orderChartResult(r, { dimensions: [{ field: 'd' }], seriesDimension: { field: 's' }, sort: { field: '男', dir: 'desc' } })

    expect(out.categories).toEqual(['甲', '丙', '乙', '其他'])
    expect(out.series[1].data).toEqual([9, 5, 1, 30])
  })

  it('排序依据对不上任何度量、或类别不足两个：原样返回', () => {
    const r = result(['乙', '甲'], series(['人次', 1, 2]))

    // 返回的是另一个对象，但类别和系列还是原来那两份（没有重排，也没有复制）
    const out = orderChartResult(r, { sort: { field: '不存在的度量' } })
    expect(out.categories).toBe(r.categories)
    expect(out.series).toBe(r.series)
    expect(orderChartResult(result(['甲'], series(['人次', 1])), null).categories).toEqual(['甲'])
  })
})
