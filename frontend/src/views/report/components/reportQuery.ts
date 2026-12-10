/**
 * 多端方案阶段6：报表里各元素取数的约定。
 * 报表自己的图表元素自己取数；面板引用交给 PanelViewer，由报表把筛选器的取值作为外部参数传给它。
 * 取数方式只有两种：登录态走图表查询接口，门户走发布令牌接口。页面通过 provide 把它和筛选器取值交给每个元素。
 */
import { reactive, shallowReactive, type ComputedRef, type InjectionKey } from 'vue'
import { ElMessage } from 'element-plus'
import { queryChart, type ChartParam, type ChartQueryResult, type FilterCondition } from '@/api/chart'
import type { ReportTableQuery } from '@/api/report'
import type { FilterRole } from '@/api/panel'
import { buildChartParams } from '@/utils/chartParams'
import type { TableShape } from '@/components/chart/tableModel'

export interface ChartQueryPayload {
  params: ChartParam[]
  filters: FilterCondition[]
}

/** 返回查询结果；必填参数没给、被拒绝时返回 null（原因已经提示过） */
export type ChartQueryFn = (chartId: number, payload: ChartQueryPayload) => Promise<ChartQueryResult | null>

/** 报表里的一张表：路径是 [页下标, 元素下标] 或 [页下标, 元素下标, 面板子项下标]，导出时按它排序 */
export interface TableQueryRecord {
  path: number[]
  chartId: number
  params: ChartParam[]
  filters: FilterCondition[]
}

export interface ReportQueryContext {
  query: ChartQueryFn
  /** 报表级筛选角色 */
  roles: FilterRole[]
  /** 当前生效的取值（点"查询"以后才更新） */
  values: Record<string, any>
  /** 旧 URL 字段参数（filter_<field>_<op>），兼容保留 */
  legacyFilters: FilterCondition[]
  /** 取值每应用一次加一：图表元素据此重查 */
  version: number
  /** 报表里的表格登记自己的查询参数（整份导出要带上） */
  registerTable(record: TableQueryRecord): void
  /** 元素卸载：撤掉以这个路径开头的表 */
  unregisterTable(path: number[]): void

  /** 表格元素取到数以后报上来的行数形状（键是元素路径，如 "0.2"）：页面层按它算长表格的续页 */
  tableRows: Record<string, TableShape>
  reportTableRows(path: number[], shape: TableShape | null): void
  /** 图表元素取数的结果（键是元素路径）：同一张表的续页共用这一份，不重复查 */
  results: Record<string, ElementResult>
  reportElementResult(path: number[], state: ElementResult): void
}

/** 一个图表元素这次取数的结果：成功是 result，必填参数没给是 pending，失败是 failed */
export interface ElementResult {
  result: ChartQueryResult | null
  pending: string[]
  failed: boolean
}

export const REPORT_QUERY_KEY: InjectionKey<ReportQueryContext> = Symbol('report-query')

/** 报表筛选器 → 某个元素的参数（按它的绑定矩阵；没填值的角色不发） */
export function roleParamsOf(ctx: Pick<ReportQueryContext, 'roles' | 'values'>, bindings: Record<string, string>): ChartParam[] {
  return buildChartParams(ctx.roles, ctx.values, bindings).params
}

/** 登录态取数：走图表查询接口（与面板、图表页同一个接口，行级数据权限在服务端生效） */
export const queryChartInReport: ChartQueryFn = async (chartId, payload) => {
  try {
    const res = await queryChart(chartId, { ...payload, skipCache: true })
    if (res.code === 0 && res.data) return res.data
    // 一份报表里多张图同时被拒时只出一条提示
    ElMessage.error({ message: res.message || '图表取数失败', grouping: true })
    return null
  } catch (e: any) {
    ElMessage.error({ message: e?.response?.data?.message || '图表取数失败', grouping: true })
    return null
  }
}

/**
 * 建一份取数上下文：页面 provide 给报表里的元素；表格的查询参数在这里登记，导出时按页面顺序取出来。
 * roles / values / legacyFilters 是页面上的响应式引用，取值应用后调用 bump() 让元素重查
 */
export function useReportQueries(
  query: ComputedRef<ChartQueryFn>,
  roles: ComputedRef<FilterRole[]>,
  values: ComputedRef<Record<string, any>>,
  legacyFilters: ComputedRef<FilterCondition[]>
) {
  const tables = new Map<string, TableQueryRecord>()
  const keyOf = (path: number[]) => path.join('.')
  /** 以这个路径开头的条目（自己，或面板引用里的子项）是不是该清了 */
  const under = (key: string, prefix: string) => key === prefix || key.startsWith(`${prefix}.`)
  // 只跟踪「哪个路径有值」：查询结果本身不做深层响应（一张表几千行，包成响应式对象只会变慢）
  const tableRows = shallowReactive<Record<string, TableShape>>({})
  const results = shallowReactive<Record<string, ElementResult>>({})
  const ctx: ReportQueryContext = reactive({
    query,
    roles,
    values,
    legacyFilters,
    version: 0,
    tableRows,
    results,
    registerTable: (record: TableQueryRecord) => { tables.set(keyOf(record.path), record) },
    unregisterTable: (path: number[]) => {
      const prefix = keyOf(path)
      for (const key of [...tables.keys()]) {
        if (under(key, prefix)) tables.delete(key)
      }
      for (const key of Object.keys(tableRows)) {
        if (under(key, prefix)) delete tableRows[key]
      }
      for (const key of Object.keys(results)) {
        if (under(key, prefix)) delete results[key]
      }
    },
    reportTableRows: (path: number[], shape: TableShape | null) => {
      const key = keyOf(path)
      if (shape) tableRows[key] = shape
      else delete tableRows[key]
    },
    reportElementResult: (path: number[], state: ElementResult) => { results[keyOf(path)] = state }
  }) as unknown as ReportQueryContext

  function bump() {
    ctx.version += 1
  }

  /** 按页面、元素、面板子项的顺序列出每张表的查询参数（与后端按出现顺序对应） */
  function collectTableQueries(): ReportTableQuery[] {
    const compare = (a: number[], b: number[]) => {
      for (let i = 0; i < Math.max(a.length, b.length); i++) {
        const diff = (a[i] ?? 0) - (b[i] ?? 0)
        if (diff !== 0) return diff
      }
      return 0
    }
    return [...tables.values()]
      .sort((x, y) => compare(x.path, y.path))
      .map(r => ({ chartId: r.chartId, params: r.params, filters: r.filters }))
  }

  return { ctx, bump, collectTableQueries }
}
