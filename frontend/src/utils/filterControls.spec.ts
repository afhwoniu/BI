import { describe, it, expect } from 'vitest'
import {
  filterControlKind, remoteOptionSource, clearCascadeChildren, renderedFilterRoles, rememberOptionLabels, optionLabelOf
} from './filterControls'
import { describeActiveParams } from './chartParams'
import { parsePanelConfig, resolveScreenFilterPosition, SCREEN_FILTER_POSITIONS } from '@/components/panel/panelConfig'
import type { FilterRole } from '@/api/panel'

// 引用式筛选器（编号 = 参数编码；param 和 paramCode 都带着）
const time: FilterRole = { id: 'time', label: '统计期间', role: 'time', type: 'daterange', param: 'time', paramCode: 'time', isGlobal: true }
const org: FilterRole = {
  id: 'org', label: '院区', role: 'org', type: 'select', param: 'org', paramCode: 'org', isGlobal: true,
  optionsSource: 'orgTree'
}
const dept: FilterRole = {
  id: 'dept', label: '科室', role: 'dept', type: 'select', multi: true, param: 'dept', paramCode: 'dept', isGlobal: true,
  optionsSource: 'orgTree', parentParam: 'org'
}
const doctor: FilterRole = {
  id: 'doctor', label: '医生', role: 'doctor', type: 'select', param: 'doctor', paramCode: 'doctor', isGlobal: true,
  optionsSource: 'datasetField', parentParam: 'dept'
}
// 服务端读取时补全出来的形状（面板详情、门户内容）：参数编码放在 param 上，没有 paramCode。
// 实开时抓到过只认 paramCode 的问题——科室被画成了组织树。
const serverOrg: FilterRole = { id: 'org', label: '院区', role: 'org', type: 'select', param: 'org', isGlobal: true, optionsSource: 'orgTree' }
const serverDept: FilterRole = {
  id: 'dept', label: '科室', role: 'dept', type: 'select', multi: true, param: 'dept', isGlobal: true,
  optionsSource: 'orgTree', parentParam: 'org'
}
// 面板里自己建的旧式筛选器（没有参数编码）
const legacyOrg: FilterRole = { id: 'fr_org', label: '机构', role: 'org', type: 'select', optionsSource: 'orgTree' }
const legacyDept: FilterRole = { id: 'fr_dept', label: '科室', role: 'dept', type: 'select', multi: true }
const legacyDs: FilterRole = { id: 'fr_ds', label: '病房', role: 'custom', type: 'select', optionsSource: 'datasetField', optionsDatasetId: 7, optionsField: 'ward' }
const staticSel: FilterRole = { id: 'fr_s', label: '性别', role: 'custom', type: 'select', optionsSource: 'static', options: ['男', '女'] }
const text: FilterRole = { id: 'fr_t', label: '备注', role: 'custom', type: 'input' }
const singleDate: FilterRole = { id: 'fr_d', label: '日期', role: 'time', type: 'date' }
const gone: FilterRole = { id: 'ward', param: 'ward', disabled: true } as FilterRole

describe('filterControlKind', () => {
  it('引用式的时间参数仍画日期范围（不会因为"有参数编码"被画成下拉）', () => {
    expect(filterControlKind(time, false)).toBe('daterange')
    expect(filterControlKind(time, true)).toBe('daterange')
  })

  it('引用式的院区/科室/医生：按参数中心取选项的下拉（登录、匿名一样，级联在服务端解析）', () => {
    expect(filterControlKind(org, false)).toBe('remote-select')
    expect(filterControlKind(dept, false)).toBe('remote-select')
    expect(filterControlKind(doctor, true)).toBe('remote-select')
    expect(remoteOptionSource(dept, true)).toEqual({ kind: 'param', code: 'dept' })
  })

  it('旧式机构/科室筛选器：登录态画组织树选择；匿名页面借用同名预置参数画下拉', () => {
    expect(filterControlKind(legacyOrg, false)).toBe('tree')
    expect(filterControlKind(legacyDept, false)).toBe('tree')
    expect(filterControlKind(legacyOrg, true)).toBe('remote-select')
    expect(filterControlKind(legacyDept, true)).toBe('remote-select')
    expect(remoteOptionSource(legacyDept, true)).toEqual({ kind: 'param', code: 'dept' })
    // 组织树来源没有登录接口可调：匿名时不能再去取
    expect(remoteOptionSource(legacyOrg, true)).toEqual({ kind: 'param', code: 'org' })
  })

  it('服务端补全的引用条目（编码在 param 上）：按参数中心取选项的下拉，不画组织树', () => {
    expect(filterControlKind(serverOrg, false)).toBe('remote-select')
    expect(filterControlKind(serverDept, false)).toBe('remote-select')
    expect(remoteOptionSource(serverDept, true)).toEqual({ kind: 'param', code: 'dept' })
  })

  it('旧式"数据集字段去重值"只在登录态取；匿名取不到，退成没有选项的下拉', () => {
    expect(filterControlKind(legacyDs, false)).toBe('remote-select')
    expect(remoteOptionSource(legacyDs, false)).toEqual({ kind: 'dataset', datasetId: 7, field: 'ward' })
    expect(filterControlKind(legacyDs, true)).toBe('static-select')
    expect(remoteOptionSource(legacyDs, true)).toBeNull()
  })

  it('其余按控件类型', () => {
    expect(filterControlKind(staticSel, false)).toBe('static-select')
    expect(filterControlKind(text, false)).toBe('input')
    expect(filterControlKind(singleDate, true)).toBe('date')
  })
})

describe('clearCascadeChildren', () => {
  const roles = [time, org, dept, doctor]

  it('院区变了：下游的科室、医生都清掉（多选清成空数组，单选清成未填）；时间不受影响', () => {
    const values = { time: ['2025-01-01', '2025-03-31'], org: '47', dept: ['64', '65'], doctor: '何磊' }
    const next = clearCascadeChildren(roles, values, 'org')
    expect(next).toEqual({ time: ['2025-01-01', '2025-03-31'], org: '47', dept: [], doctor: undefined })
  })

  it('科室变了：只清医生的，院区不动', () => {
    const values = { org: '47', dept: '64', doctor: '何磊' }
    expect(clearCascadeChildren(roles, values, 'dept')).toEqual({ org: '47', dept: '64', doctor: undefined })
  })

  it('下游本来就没填值：返回 null，调用方沿用原对象', () => {
    const values = { org: '47' }
    expect(clearCascadeChildren(roles, values, 'org')).toBeNull()
    expect(clearCascadeChildren(roles, {}, 'time')).toBeNull()
  })

  it('没有级联关系的筛选器互不影响', () => {
    expect(clearCascadeChildren([legacyOrg, legacyDept, legacyDs], { fr_org: 47, fr_dept: [64], fr_ds: '一病区' }, 'fr_org')).toBeNull()
  })

  it('服务端补全的引用条目（编码在 param 上）同样按父参数编码找下游', () => {
    expect(clearCascadeChildren([serverOrg, serverDept], { org: '47', dept: ['64'] }, 'org')).toEqual({ org: '47', dept: [] })
    expect(clearCascadeChildren([serverOrg, serverDept], { org: '47', dept: ['64'] }, 'dept')).toBeNull()
  })

  it('编号和参数编码不同的引用条目也能按父参数编码找到上游', () => {
    const parent: FilterRole = { ...org, id: 'fr_org', paramCode: 'org' }
    expect(clearCascadeChildren([parent, dept], { fr_org: 47, dept: '64' }, 'fr_org')).toEqual({ fr_org: 47, dept: [] })
  })
})

describe('renderedFilterRoles', () => {
  it('引用的参数已被删除/停用的条目不画控件', () => {
    expect(renderedFilterRoles([time, gone, org]).map(r => r.id)).toEqual(['time', 'org'])
  })
})

describe('大屏筛选栏位置', () => {
  it('没存过或存了认不出的值按"标题栏右侧"', () => {
    expect(resolveScreenFilterPosition(undefined)).toBe('title')
    expect(resolveScreenFilterPosition('whatever')).toBe('title')
    expect(resolveScreenFilterPosition('below')).toBe('below')
    expect(resolveScreenFilterPosition('none')).toBe('none')
  })

  it('旧面板配置读出来带默认位置；新位置能存能读', () => {
    const legacy = parsePanelConfig('{"version":2,"filterRoles":[]}')
    expect(legacy.devices.screen.filterPosition).toBe('title')
    const saved = parsePanelConfig('{"version":2,"devices":{"screen":{"filterPosition":"below"}}}')
    expect(saved.devices.screen.filterPosition).toBe('below')
  })

  it('三个选项都有中文名，设置面板直接用', () => {
    expect(SCREEN_FILTER_POSITIONS.map(o => o.value)).toEqual(['title', 'below', 'none'])
    expect(SCREEN_FILTER_POSITIONS.every(o => o.label.length > 0)).toBe(true)
  })
})

describe('选项显示名', () => {
  it('下拉选项加载过：生效筛选的文字显示名称；没加载过的原样显示；不同筛选器的取值互不串', () => {
    rememberOptionLabels('org', [{ value: '47', label: '医共体医院A' }, { value: '48', label: '医共体医院B' }])
    expect(describeActiveParams([serverOrg, serverDept], { org: '47', dept: ['内科', '外科'] })).toEqual([
      { id: 'org', label: '院区', text: '医共体医院A' },
      { id: 'dept', label: '科室', text: '内科 ~ 外科' }
    ])
    // 同一个取值"47"在别的筛选器上没有记过名称：不会被 org 的名称串过去
    expect(optionLabelOf('ward', '47')).toBe('47')
    expect(optionLabelOf('time', '2025-01-01')).toBe('2025-01-01')
    expect(optionLabelOf('time', undefined)).toBe('')
  })

  it('日期范围没有选项，文字保持"开始 ~ 结束"', () => {
    expect(describeActiveParams([time], { time: ['2025-01-01', '2025-03-31'] })[0].text).toBe('2025-01-01 ~ 2025-03-31')
  })
})
