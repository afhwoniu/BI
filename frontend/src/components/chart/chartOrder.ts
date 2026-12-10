import type { ChartQueryResult, ChartSpecDimension, ChartSpecSort } from '@/api/chart'

/** 排序兜底用到的图表定义部分 */
export interface OrderSpec {
  dimensions?: (ChartSpecDimension | null | undefined)[] | null
  seriesDimension?: ChartSpecDimension | null
  sort?: ChartSpecSort | null
}

/**
 * 类别顺序兜底，规则与后端 SortRows 一致：未指定排序时，日期粒度维度按时间升序（趋势图）、其余按第一个度量降序
 * （有系列维度时按各系列合计）；指定了排序则按维度或按对应度量，"其他"固定在最后，空值排最后。
 * 度量相同的类别按类别名排（方向同主排序），否则并列项每次查询的先后都可能不同（Doris 不保证并列顺序）。
 * 后端已排序时结果相同；旧后端或外部数据源返回乱序时，图上顺序仍然正确、稳定。
 *
 * 三个数据组（本期、同比、环比）按同一个顺序重排，下标互相对得上。
 */
export function orderChartResult(r: ChartQueryResult, spec: OrderSpec | null | undefined): Pick<ChartQueryResult, 'categories' | 'series' | 'yoySeries' | 'momSeries'> {
  const categories = r.categories || []
  const series = r.series || []
  const keep = () => ({ categories, series, yoySeries: r.yoySeries, momSeries: r.momSeries })
  if (categories.length < 2) return keep()

  const dim = spec?.dimensions?.[0]
  const grain = dim?.granularity
  const sortField: string = spec?.sort?.field || ''
  const desc: boolean = (spec?.sort?.dir || 'desc').toLowerCase() !== 'asc'
  const byMeasure = !sortField || sortField === 'measure'
  const cmp = (a: any, b: any) => String(a).localeCompare(String(b))
  // 并列时的次序键按字符编码比较（与后端一致），不用 localeCompare：它随浏览器语言变，和后端、导出的顺序会对不上
  const cmpOrdinal = (a: any, b: any) => {
    const x = String(a)
    const y = String(b)
    return x < y ? -1 : x > y ? 1 : 0
  }
  const positions = categories.map((_, i) => i)
  // TOP N 合并出来的「其他」不是一个真实的类别，不参与排序，固定排在最后
  const isOther = (i: number) => categories[i] === '其他'

  let order: number[]
  if (grain && byMeasure) {
    // 粒度格式 YYYY / YYYY-Qn / YYYY-MM / YYYY-Wnn / YYYY-MM-DD 可直接按字符串比较。
    // 取前 N 个时间段的图表末尾有「其他」：它不是时间，不能混进去排
    order = positions.filter(i => !isOther(i)).sort((a, b) => cmp(categories[a], categories[b]))
    order.push(...positions.filter(isOther))
  } else if (sortField === 'dimension' || (dim?.field && sortField === dim.field)) {
    order = positions.filter(i => !isOther(i)).sort((a, b) => (desc ? cmp(categories[b], categories[a]) : cmp(categories[a], categories[b])))
    order.push(...positions.filter(isOther))
  } else if (byMeasure || series.some(s => s.name === sortField)) {
    const target = byMeasure ? null : series.find(s => s.name === sortField)
    const source = target ? [target] : series
    const value = (i: number) => {
      if (target) return Number(target.data[i]) || 0
      if (spec?.seriesDimension) return series.reduce((acc, s) => acc + (Number(s.data[i]) || 0), 0)
      return Number(series[0]?.data[i]) || 0
    }
    const empty = (i: number) => source.length > 0 && source.every(s => s.data[i] === null || s.data[i] === undefined)
    const byCat = (a: number, b: number) => (desc ? cmpOrdinal(categories[b], categories[a]) : cmpOrdinal(categories[a], categories[b]))
    order = positions.filter(i => !isOther(i))
      .sort((a, b) => (Number(empty(a)) - Number(empty(b))) || (desc ? value(b) - value(a) : value(a) - value(b)) || byCat(a, b))
    order.push(...positions.filter(isOther))
  } else {
    return keep()
  }

  const reorder = (arr: any[]) => order.map(i => arr[i])
  return {
    categories: reorder(categories),
    series: series.map(s => ({ ...s, data: reorder(s.data) })),
    yoySeries: (r.yoySeries || []).map(s => ({ ...s, data: reorder(s.data) })),
    momSeries: (r.momSeries || []).map(s => ({ ...s, data: reorder(s.data) }))
  }
}
