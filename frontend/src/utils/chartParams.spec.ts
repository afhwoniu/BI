import { describe, it, expect } from 'vitest'
import { parseParamUrlQuery, buildChartParams, applyParamDefaults, describeActiveParams, expandGranularityValue, dateRangeShortcuts } from './chartParams'
import type { FilterRole } from '@/api/panel'

const time: FilterRole = { id: 'fr_time', label: '时间', role: 'time', type: 'daterange' }
const org: FilterRole = { id: 'fr_org', label: '机构', role: 'org', type: 'select', optionsSource: 'orgTree' }
const dept: FilterRole = { id: 'fr_dept', label: '科室', role: 'dept', type: 'select', multi: true }
const custom: FilterRole = { id: 'fr_c', label: '医生', role: 'custom', type: 'input' }
const roles = [time, org, dept, custom]

describe('parseParamUrlQuery', () => {
  it('?f.<角色>=值 按筛选角色解析：日期范围拆成两段、多选拆成数组、其余原样', () => {
    const r = parseParamUrlQuery({ 'f.fr_time': '2025-02-01,2025-02-28', 'f.fr_dept': '内科,外科', 'f.fr_c': '张三' }, roles)
    expect(r.values).toEqual({ fr_time: ['2025-02-01', '2025-02-28'], fr_dept: ['内科', '外科'], fr_c: '张三' })
    expect(r.legacyFilters).toEqual([])
  })

  it('日期范围只给一段时不生效', () => {
    expect(parseParamUrlQuery({ 'f.fr_time': '2025-02-01' }, roles).values).toEqual({})
  })

  it('旧写法 filter_<字段>_<操作符> 继续按字段筛选传给服务端', () => {
    const r = parseParamUrlQuery({ filter_dept_name: '内科', filter_fee_gte: '100', filter_tags_in: 'a,b', filter_reg_like: '^x' }, roles)
    expect(r.legacyFilters).toEqual([
      { field: 'dept_name', operator: '=', value: '内科' },
      { field: 'fee', operator: '>=', value: '100' },
      { field: 'tags', operator: 'in', value: ['a', 'b'] },
      { field: 'reg', operator: 'like', value: '^x' }
    ])
  })

  it('参数中心：地址编码对不上编号时按语义角色兜底（?f.time 驱动报表里的 fr_time）', () => {
    const r = parseParamUrlQuery({ 'f.time': '2025-01-01,2025-03-31', 'f.dept': '内科,外科' }, roles)
    expect(r.values).toEqual({ fr_time: ['2025-01-01', '2025-03-31'], fr_dept: ['内科', '外科'] })
  })

  it('参数中心：编号能对上时优先按编号（不落到角色兜底）', () => {
    const byId: FilterRole[] = [{ id: 'dept', label: '科室', role: 'org', type: 'select' }]
    const r = parseParamUrlQuery({ 'f.dept': '内科' }, byId)
    expect(r.values).toEqual({ dept: '内科' })
  })

  it('空值和未知参数忽略', () => {
    expect(parseParamUrlQuery({ 'f.fr_c': '', other: 'x' }, roles).values).toEqual({})
  })
})

describe('buildChartParams', () => {
  it('有值的角色进参数；没值、不必填、没默认值来源的角色不发', () => {
    const { params, unbound } = buildChartParams(roles, { fr_time: ['2025-02-01', '2025-02-28'], fr_dept: ['内科'] }, { fr_dept: 'dept_name' })
    expect(unbound).toEqual([])
    expect(params.map(p => [p.key, p.role, p.field, p.value])).toEqual([
      ['fr_time', 'time', undefined, ['2025-02-01', '2025-02-28']],
      ['fr_dept', 'dept', 'dept_name', ['内科']]
    ])
  })

  it('必填角色没值也要发给服务端（由服务端返回"待选择"）', () => {
    const required = { ...org, required: true }
    const { params } = buildChartParams([required], {})
    expect(params).toHaveLength(1)
    expect(params[0]).toMatchObject({ key: 'fr_org', role: 'org', required: true })
  })

  it('自定义角色没绑定字段：填了值也不生效，并提示未绑定', () => {
    const { params, unbound } = buildChartParams(roles, { fr_c: '张三' })
    expect(params).toEqual([])
    expect(unbound).toEqual(['医生'])
    // 绑定了字段就按字段筛选
    const bound = buildChartParams(roles, { fr_c: '张三' }, { fr_c: 'doctor_name' })
    expect(bound.unbound).toEqual([])
    expect(bound.params[0]).toMatchObject({ role: 'custom', field: 'doctor_name', value: '张三' })
  })

  it('日期类角色一律按时间角色解析（旧面板的自定义角色 + 日期范围）', () => {
    const legacy: FilterRole = { id: 'fr_old', label: '日期', role: 'custom', type: 'daterange' }
    const { params } = buildChartParams([legacy], { fr_old: ['2025-01-01', '2025-01-31'] }, { fr_old: 'visit_date' })
    expect(params[0]).toMatchObject({ role: 'time', field: 'visit_date' })
  })
})

describe('applyParamDefaults / describeActiveParams', () => {
  it('固定值、本月、当前用户机构分别预填；已有值的不覆盖', () => {
    const fixed: FilterRole = { id: 'fr_t', label: '时间', role: 'time', type: 'daterange', defaultSource: 'fixed', defaultValue: '2025-01-01, 2025-01-31' }
    const month: FilterRole = { id: 'fr_m', label: '时间', role: 'time', type: 'daterange', defaultSource: 'currentMonth' }
    const myOrg: FilterRole = { ...org, defaultSource: 'currentUserOrg' }
    const values: Record<string, any> = { fr_t: ['2024-05-01', '2024-05-31'] }
    applyParamDefaults([fixed, month, myOrg], values, 7)
    // 固定值角色已有值：保持不变
    expect(values.fr_t).toEqual(['2024-05-01', '2024-05-31'])
    // 本月：1 日到今天
    const now = new Date()
    const pad = (n: number) => String(n).padStart(2, '0')
    expect(values.fr_m).toEqual([`${now.getFullYear()}-${pad(now.getMonth() + 1)}-01`, `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`])
    expect(values.fr_org).toBe(7)
  })

  it('固定值两头的空格被去掉', () => {
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...time, defaultSource: 'fixed', defaultValue: ' 2025-01-01 , 2025-01-31 ' }], values)
    expect(values.fr_time).toEqual(['2025-01-01', '2025-01-31'])
  })

  it('没有登录用户机构时不预填机构', () => {
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...org, defaultSource: 'currentUserOrg' }], values)
    expect(values).toEqual({})
  })

  it('生效参数的文字：数组用 ~ 连接', () => {
    const list = describeActiveParams(roles, { fr_time: ['2025-02-01', '2025-02-28'], fr_c: '张三', fr_dept: [] })
    expect(list).toEqual([
      { id: 'fr_time', label: '时间', text: '2025-02-01 ~ 2025-02-28' },
      { id: 'fr_c', label: '医生', text: '张三' }
    ])
  })
})

describe('expandGranularityValue', () => {
  it('年 / 季度 / 月 / 日展开成当期区间', () => {
    expect(expandGranularityValue('year', '2025')).toEqual(['2025-01-01', '2025-12-31'])
    expect(expandGranularityValue('quarter', '2025-Q1')).toEqual(['2025-01-01', '2025-03-31'])
    expect(expandGranularityValue('quarter', '2025-Q2')).toEqual(['2025-04-01', '2025-06-30'])
    expect(expandGranularityValue('month', '2025-02')).toEqual(['2025-02-01', '2025-02-28'])
    expect(expandGranularityValue('month', '2024-02')).toEqual(['2024-02-01', '2024-02-29'])
    expect(expandGranularityValue('day', '2025-02-03')).toEqual(['2025-02-03', '2025-02-03'])
  })

  it('周、非日期粒度、对不上的值不展开（按原值筛选）', () => {
    expect(expandGranularityValue('week', '2025-W06')).toBeNull()
    expect(expandGranularityValue(undefined, '内科')).toBeNull()
    expect(expandGranularityValue('month', '2025-2')).toBeNull()
    expect(expandGranularityValue('year', '')).toBeNull()
  })
})

describe('参数中心的默认值规则（与后端 ParamDefaultValue 同一套语义）', () => {
  const t: FilterRole = { id: 'fr_time', label: '时间', role: 'time', type: 'daterange' }
  const day = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`

  it('今日 / 近 7 天：含首尾两天', () => {
    const today = new Date()
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...t, defaultSource: 'today' }], values)
    expect(values.fr_time).toEqual([day(today), day(today)])

    const v7: Record<string, any> = {}
    applyParamDefaults([{ ...t, defaultSource: 'last7Days' }], v7)
    const start7 = new Date(); start7.setDate(start7.getDate() - 6)
    expect(v7.fr_time).toEqual([day(start7), day(today)])
  })

  it('去年：完整的一整年', () => {
    const y = new Date().getFullYear() - 1
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...t, defaultSource: 'lastYear' }], values)
    expect(values.fr_time).toEqual([`${y}-01-01`, `${y}-12-31`])
  })

  it('上月：从上月 1 号到上月末', () => {
    const t0 = new Date()
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...t, defaultSource: 'lastMonth' }], values)
    expect(values.fr_time).toEqual([
      day(new Date(t0.getFullYear(), t0.getMonth() - 1, 1)),
      day(new Date(t0.getFullYear(), t0.getMonth(), 0))
    ])
  })

  it('旧写法 currentMonth 继续按本月预填', () => {
    const t0 = new Date()
    const values: Record<string, any> = {}
    applyParamDefaults([{ ...t, defaultSource: 'currentMonth' }], values)
    expect(values.fr_time).toEqual([day(new Date(t0.getFullYear(), t0.getMonth(), 1)), day(t0)])
  })

  it('日期快捷项：区间都是含首尾两天且开始不晚于结束', () => {
    const ms = (d: Date) => d.getTime()
    for (const s of dateRangeShortcuts()) {
      const [start, end] = s.value()
      expect(ms(start)).toBeLessThanOrEqual(ms(end))
      expect(s.text.length).toBeGreaterThan(0)
    }
    expect(dateRangeShortcuts().map(s => s.text)).toEqual(
      expect.arrayContaining(['今日', '本月', '上月', '今年', '去年'])
    )
  })
})
