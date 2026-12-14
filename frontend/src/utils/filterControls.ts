/**
 * 筛选栏的三件纯逻辑（面板/报表/大屏/门户的筛选栏共用，无浏览器依赖，可直接单测）：
 *  - 某个筛选器该画成什么控件、下拉选项从服务端哪里取；
 *  - 级联：父级取值要变时，下游已填的取值一并清掉；
 *  - 匿名页面（发布令牌）不能调登录接口——否则会被当成登录过期踢到登录页。
 */
import { reactive } from 'vue'
import type { FilterRole } from '@/api/panel'

/** 筛选器在页面上画成什么控件 */
export type FilterControlKind = 'tree' | 'remote-select' | 'static-select' | 'date' | 'daterange' | 'input'

/** 下拉选项从服务端哪里取 */
export type RemoteOptionSource =
  /** 参数中心按参数编码取（组织树/数据集/级联都在服务端解析） */
  | { kind: 'param'; code: string }
  /** 旧式：数据集字段去重值（只有登录接口，匿名页面取不到） */
  | { kind: 'dataset'; datasetId: number; field: string }

/**
 * 这个筛选器的下拉选项从服务端哪里取；不用从服务端取返回 null。
 * 引用式参数（参数中心）一律按编码取，登录和匿名同一套；匿名页面没有登录接口，
 * 旧式的机构/科室筛选器借用参数中心同名预置参数的值域（取值仍是组织节点编号）。
 */
export function remoteOptionSource(fr: FilterRole, anonymous = false): RemoteOptionSource | null {
  const code = paramCodeOf(fr)
  if (code) return { kind: 'param', code }
  if (!anonymous) {
    if (fr.optionsSource === 'datasetField' && fr.optionsDatasetId && fr.optionsField) {
      return { kind: 'dataset', datasetId: fr.optionsDatasetId, field: fr.optionsField }
    }
    return null
  }
  return fr.role === 'org' || fr.role === 'dept' ? { kind: 'param', code: fr.role } : null
}

/**
 * 筛选器该画成什么控件。
 *  - 引用式参数：按参数中心的定义画下拉（按角色过滤过的选项 + 级联）；
 *  - 旧式的机构/科室筛选器：登录态画组织树选择，匿名画下拉；
 *  - 其余按控件类型。
 */
export function filterControlKind(fr: FilterRole, anonymous = false): FilterControlKind {
  const remote = remoteOptionSource(fr, anonymous)
  if (remote && (fr.type === 'select' || fr.role === 'org' || fr.role === 'dept')) return 'remote-select'
  if (!anonymous && (fr.role === 'org' || fr.role === 'dept' || fr.optionsSource === 'orgTree')) return 'tree'
  switch (fr.type) {
    case 'select': return 'static-select'
    case 'date': return 'date'
    case 'daterange': return 'daterange'
    default: return 'input'
  }
}

/**
 * 引用式条目的参数编码。服务端读取时补全出来放在 param 上（保存回写成 {"id","param"}），
 * 设计器里刚引用、还没保存的条目放在 paramCode 上——两个都要认。
 */
export function paramCodeOf(fr: { paramCode?: string; param?: string }): string {
  return fr.paramCode || fr.param || ''
}

/** 值是否已填（数组要有元素；日期范围要有两段） */
function filled(val: any, fr: { type?: string }): boolean {
  if (Array.isArray(val)) return fr.type === 'daterange' ? val.length === 2 : val.length > 0
  return val !== undefined && val !== null && val !== ''
}

/** 级联清值只需要这几项（门户筛选栏传的是参数定义，和筛选器形状不同，但都有这几项） */
export interface CascadeNode {
  /** 取值的键 */
  id: string
  /** 参数中心的参数编码（服务端补全出来的条目在这里；条目的编号通常就是它） */
  param?: string
  /** 参数中心的参数编码（设计器里刚引用、还没保存的条目在这里） */
  paramCode?: string
  /** 级联父参数编码 */
  parentParam?: string
  multi?: boolean
  type?: string
}

/**
 * 级联清值：编号为 changedId 的筛选器取值要变了，以它为父参数的下游筛选器如果已填了值，一并清掉，
 * 再下游同理（院区变了 → 科室、医生都清）。不清的话会出现"院区 B + 甲医院的内科"这种对不上的组合。
 * 没有要清的返回 null（调用方沿用原取值对象）。
 */
export function clearCascadeChildren(
  nodes: CascadeNode[], values: Record<string, any>, changedId: string
): Record<string, any> | null {
  const changed = new Set<string>([changedId])
  const changedFilter = nodes.find(r => r.id === changedId)
  const changedCode = changedFilter ? paramCodeOf(changedFilter) : ''
  if (changedCode) changed.add(changedCode)

  let next: Record<string, any> | null = null
  // 一轮轮往下找，直到没有新的下游为止
  for (let grew = true; grew;) {
    grew = false
    for (const fr of nodes) {
      if (!fr.parentParam || changed.has(fr.id)) continue
      if (!changed.has(fr.parentParam)) continue
      changed.add(fr.id)
      const code = paramCodeOf(fr)
      if (code) changed.add(code)
      grew = true
      const current: Record<string, any> = next ?? values
      if (filled(current[fr.id], fr)) {
        next = { ...current, [fr.id]: fr.multi ? [] : undefined }
      }
    }
  }
  return next
}

// ---------- 选项的显示名 ----------

/** 筛选器编号 + 取值 → 显示名。下拉选项加载后记下来，"当前生效的筛选"标签上显示名称而不是节点编号 */
const optionLabels = reactive(new Map<string, string>())
/** 键 = 筛选器编号 + 换行 + 取值：不同筛选器的同一个取值（比如都叫"47"）不会串 */
const labelKey = (filterId: string, value: unknown): string => `${filterId}\n${String(value ?? '')}`

/** 记下一批选项的显示名（筛选栏每次取到选项后调用；组织树选择器记节点编号 → 节点名称） */
export function rememberOptionLabels(filterId: string, options: { value: string; label: string }[]): void {
  for (const o of options || []) {
    if (o.value !== undefined && o.value !== null && o.label) optionLabels.set(labelKey(filterId, o.value), o.label)
  }
}

/** 取值的显示文字：这个筛选器的选项加载过就显示名称，没加载过（或输入框、日期）原样显示 */
export function optionLabelOf(filterId: string, value: unknown): string {
  return optionLabels.get(labelKey(filterId, value)) || String(value ?? '')
}

/** 筛选栏里要画出来的筛选器：引用的参数已被删除/停用的不画（画出来也没有可用控件） */
export function renderedFilterRoles(roles: FilterRole[]): FilterRole[] {
  return (roles || []).filter(fr => !fr.disabled)
}
