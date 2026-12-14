/**
 * 阶段5 参数统一：面板/报表/大屏/门户/图表页共用的参数收集与组装。
 * 页面只负责收集"哪个筛选角色填了什么值"，解析成字段筛选在服务端一处完成：
 *  - 机构、科室传组织节点ID，服务端展开下级、翻译成业务取值并核对数据范围；
 *  - 时间传 "开始,结束" 或 [开始,结束]，服务端落成 between；
 *  - "当前用户"类默认值只按登录令牌解析，URL 传不进去。
 */
import type { ChartParam, FilterCondition } from '@/api/chart'
import type { FilterRole } from '@/api/panel'
import { optionLabelOf } from './filterControls'

/** 语义角色（与后端 ChartParamInput 一致） */
const STANDARD_ROLES = ['time', 'org', 'dept', 'doctor', 'patient']

function effectiveRole(fr: FilterRole): string {
  // 日期/日期范围一律按时间角色解析（旧面板的"自定义角色 + 日期范围 + 绑定字段"保持 between 行为）
  if (fr.type === 'daterange' || fr.type === 'date') return 'time'
  const role = (fr.role || 'custom').toLowerCase()
  return STANDARD_ROLES.includes(role) ? role : 'custom'
}

export interface ParsedUrlParams {
  /** ?f.<roleId>=value（日期范围逗号分隔） */
  values: Record<string, any>
  /** 旧参数 filter_<field>[_<op>]（兼容：继续按字段筛选传给服务端） */
  legacyFilters: FilterCondition[]
}

/** 解析 URL 查询参数。?f.<roleId>=v 驱动筛选角色；编号对不上时按语义角色兜底（?f.time 也能驱动报表里的 fr_time）；旧 filter_<field>_<op> 继续可用 */
export function parseParamUrlQuery(query: Record<string, any>, roles: FilterRole[]): ParsedUrlParams {
  const result: ParsedUrlParams = { values: {}, legacyFilters: [] }
  const opMap: Record<string, string> = { eq: '=', ne: '!=', gt: '>', lt: '<', gte: '>=', lte: '<=', like: 'like', in: 'in' }
  for (const [key, val] of Object.entries(query || {})) {
    if (typeof val !== 'string' || !val) continue
    if (key.startsWith('f.')) {
      const roleId = key.slice(2)
      // 先按筛选器编号找（引用式参数的编号就是参数编码），再按语义角色兜底
      const fr = roles.find(x => x.id === roleId)
        ?? roles.find(x => x.role === roleId)
      if (fr?.type === 'daterange') {
        const parts = val.split(',')
        if (parts.length === 2) result.values[fr.id] = parts
      } else if (fr?.multi) {
        result.values[fr.id] = val.split(',').filter(Boolean)
      } else if (fr) {
        result.values[fr.id] = val
      }
    } else if (key.startsWith('filter_')) {
      const rest = key.substring(7)
      const parts = rest.split('_')
      let field = rest
      let operator = '='
      const lastPart = parts[parts.length - 1]
      if (opMap[lastPart]) {
        operator = opMap[lastPart]
        field = parts.slice(0, -1).join('_')
      }
      let value: any = val
      if (operator === 'in' && typeof val === 'string') value = val.split(',')
      if (field && value !== '') result.legacyFilters.push({ field, operator, value })
    }
  }
  return result
}

/** 值是否已填（数组：日期范围要有两个；多选要有元素） */
export function hasValue(val: any, fr?: FilterRole): boolean {
  if (Array.isArray(val)) {
    if (fr?.type === 'daterange') return val.length === 2
    return val.length > 0
  }
  return val !== undefined && val !== null && val !== ''
}

/** 组装某图表的参数。bindings 是手动绑定矩阵（roleId → 物理字段）；返回 unbound 提示未绑定的必选自定义角色 */
export function buildChartParams(
  roles: FilterRole[],
  values: Record<string, any>,
  bindings: Record<string, string> = {}
): { params: ChartParam[]; unbound: string[] } {
  const params: ChartParam[] = []
  const unbound: string[] = []
  for (const fr of roles || []) {
    const role = effectiveRole(fr)
    const binding = bindings[fr.id]
    const val = values[fr.id]
    const filled = hasValue(val, fr)

    if (role === 'custom' && !binding) {
      // 自定义角色必须手动绑定字段；没绑定的按未生效提示（必填的交给服务端返回"待选择"更准确，但没有字段连"待选择"都无法定位）
      if (filled) unbound.push(fr.label)
      continue
    }
    if (!filled && !fr.required && !fr.defaultSource) continue // 没值也没默认值来源：不必发

    params.push({
      key: fr.id,
      role,
      field: binding || undefined,
      value: filled ? val : undefined,
      required: fr.required,
      defaultSource: fr.defaultSource,
      defaultValue: fr.defaultValue,
      label: fr.label
    })
  }
  return { params, unbound }
}

/** 客户端预填默认值（仅为了让界面上看得到当前筛选；服务端会按同一套来源兜底解析，规则与后端 ParamDefaultValue 一致） */
export function applyParamDefaults(roles: FilterRole[], values: Record<string, any>, userOrgId?: number): void {
  const today = new Date()
  for (const fr of roles || []) {
    if (hasValue(values[fr.id], fr)) continue
    const role = effectiveRole(fr)
    switch ((fr.defaultSource || '').toLowerCase()) {
      case 'currentmonth':
      case 'thismonth':
        if (role === 'time') values[fr.id] = [`${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-01`, formatDay(today)]
        break
      case 'today':
        if (role === 'time') values[fr.id] = [formatDay(today), formatDay(today)]
        break
      case 'yesterday': {
        if (role !== 'time') break
        const y = new Date(today); y.setDate(y.getDate() - 1)
        values[fr.id] = [formatDay(y), formatDay(y)]
        break
      }
      case 'thisweek': {
        if (role !== 'time') break
        const dow = today.getDay()                       // 周日=0
        const monday = new Date(today); monday.setDate(today.getDate() + (dow === 0 ? -6 : 1 - dow))
        values[fr.id] = [formatDay(monday), formatDay(today)]
        break
      }
      case 'last7days':
      case 'last30days': {
        if (role !== 'time') break
        const days = fr.defaultSource!.toLowerCase() === 'last7days' ? 6 : 29
        const start = new Date(today); start.setDate(today.getDate() - days)
        values[fr.id] = [formatDay(start), formatDay(today)]
        break
      }
      case 'lastmonth': {
        if (role !== 'time') break
        const first = new Date(today.getFullYear(), today.getMonth() - 1, 1)
        const last = new Date(today.getFullYear(), today.getMonth(), 0)
        values[fr.id] = [formatDay(first), formatDay(last)]
        break
      }
      case 'thisquarter': {
        if (role !== 'time') break
        const quarterMonth = Math.floor(today.getMonth() / 3) * 3
        values[fr.id] = [`${today.getFullYear()}-${String(quarterMonth + 1).padStart(2, '0')}-01`, formatDay(today)]
        break
      }
      case 'thisyear':
        if (role === 'time') values[fr.id] = [`${today.getFullYear()}-01-01`, formatDay(today)]
        break
      case 'lastyear':
        if (role === 'time') values[fr.id] = [`${today.getFullYear() - 1}-01-01`, `${today.getFullYear() - 1}-12-31`]
        break
      case 'currentuserorg':
      case 'currentuserdept':
        if ((role === 'org' || role === 'dept') && userOrgId) values[fr.id] = fr.multi ? [userOrgId] : userOrgId
        break
      case 'fixed': {
        const raw = (fr.defaultValue || '').trim()
        if (!raw) break
        if (role === 'time') {
          const parts = raw.split(',').map(x => x.trim()).filter(Boolean)
          if (parts.length === 2) values[fr.id] = parts
        } else if (fr.multi || role === 'org' || role === 'dept') {
          const parts = raw.split(',').map(x => x.trim()).filter(Boolean)
          values[fr.id] = fr.multi ? parts : (parts[0] ?? '')
          if (role === 'org' || role === 'dept') {
            const num = Number(parts[0])
            values[fr.id] = Number.isInteger(num) && num > 0 ? (fr.multi ? parts.map(p => Number(p)) : num) : values[fr.id]
          }
        } else {
          values[fr.id] = raw
        }
        break
      }
    }
  }
}

/**
 * 日期范围控件的快捷项（与后端默认值规则同一套区间语义：含首尾两天）。
 * ParamFilterBar 的日期范围控件直接 :shortcuts 绑它——今日/本月这类不用再手选。
 */
export function dateRangeShortcuts(): { text: string; value: () => [Date, Date] }[] {
  const today = () => new Date()
  const day = (offset: number) => { const d = today(); d.setDate(d.getDate() + offset); return d }
  return [
    { text: '今日', value: () => [day(0), day(0)] },
    { text: '昨日', value: () => [day(-1), day(-1)] },
    { text: '近 7 天', value: () => [day(-6), day(0)] },
    { text: '近 30 天', value: () => [day(-29), day(0)] },
    {
      text: '本周', value: () => {
        const t = today(); const dow = t.getDay()
        const monday = new Date(t); monday.setDate(t.getDate() + (dow === 0 ? -6 : 1 - dow))
        return [monday, t]
      }
    },
    {
      text: '本月', value: () => [new Date(today().getFullYear(), today().getMonth(), 1), today()]
    },
    {
      text: '上月', value: () => {
        const t = today()
        return [new Date(t.getFullYear(), t.getMonth() - 1, 1), new Date(t.getFullYear(), t.getMonth(), 0)]
      }
    },
    {
      text: '今年', value: () => [new Date(today().getFullYear(), 0, 1), today()]
    },
    {
      text: '去年', value: () => {
        const y = today().getFullYear() - 1
        return [new Date(y, 0, 1), new Date(y, 11, 31)]
      }
    },
    {
      text: '本季度', value: () => {
        const t = today()
        return [new Date(t.getFullYear(), Math.floor(t.getMonth() / 3) * 3, 1), t]
      }
    },
  ]
}

function formatDay(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

/** 当前生效的参数描述（筛选标签用） */
export function describeActiveParams(roles: FilterRole[], values: Record<string, any>): { id: string; label: string; text: string }[] {
  const result: { id: string; label: string; text: string }[] = []
  for (const fr of roles || []) {
    const val = values[fr.id]
    if (!hasValue(val, fr)) continue
    // 下拉类取值显示选项的名称而不是节点编号（院区：医共体医院A，而不是院区：47）
    const text = Array.isArray(val) ? val.map(v => optionLabelOf(fr.id, v)).join(' ~ ') : optionLabelOf(fr.id, val)
    result.push({ id: fr.id, label: fr.label, text })
  }
  return result
}

// ---------- 阶段6 下钻 ----------

function pad(n: number): string { return String(n).padStart(2, '0') }

/**
 * 粒度类目值 → 当期日期范围（下钻时上层类目值作为时间筛选）。
 * year "2025"；quarter "2025-Q1"；month "2025-02"；day "2025-02-03"。week 类目不做展开（各数据库周口径不一）。
 */
export function expandGranularityValue(granularity: string | undefined, value: string): [string, string] | null {
  const v = String(value ?? '').trim()
  const g = (granularity || '').toLowerCase()
  const ymd = (y: number, m: number, d: number) => `${y}-${pad(m)}-${pad(d)}`
  try {
    if (g === 'year' && /^\d{4}$/.test(v)) {
      return [`${v}-01-01`, `${v}-12-31`]
    }
    if (g === 'quarter') {
      const m = /^(\d{4})-Q([1-4])$/i.exec(v)
      if (!m) return null
      const startMonth = (Number(m[2]) - 1) * 3 + 1
      const endMonth = startMonth + 2
      const endDay = new Date(Number(m[1]), endMonth, 0).getDate()
      return [ymd(Number(m[1]), startMonth, 1), ymd(Number(m[1]), endMonth, endDay)]
    }
    if (g === 'month' && /^\d{4}-\d{2}$/.test(v)) {
      const [y, mo] = v.split('-').map(Number)
      const endDay = new Date(y, mo, 0).getDate()
      return [ymd(y, mo, 1), ymd(y, mo, endDay)]
    }
    if (g === 'day' && /^\d{4}-\d{2}-\d{2}$/.test(v)) {
      return [v, v]
    }
  } catch { /* 落到 null */ }
  return null
}
