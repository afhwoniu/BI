/**
 * 功能权限码与判定（与后端 PermissionCatalog 同一套规则）：
 *  - "*" 表示全部；
 *  - 同一模块的 *.manage / *.design 隐含 *.view；
 *  - 跨模块蕴含见 CROSS_MODULE_IMPLICATIONS（与后端 CrossModuleImplications 保持一致）。
 */
export const PERMISSIONS = {
  DatasourceView: 'datasource.view',
  DatasourceManage: 'datasource.manage',
  DatasetView: 'dataset.view',
  DatasetDesign: 'dataset.design',
  ChartView: 'chart.view',
  ChartDesign: 'chart.design',
  PanelView: 'panel.view',
  PanelDesign: 'panel.design',
  ReportView: 'report.view',
  ReportDesign: 'report.design',
  AiUse: 'ai.use',
  KpiView: 'kpi.view',
  KpiManage: 'kpi.manage',
  AlertView: 'alert.view',
  AlertManage: 'alert.manage',
  KnowledgeView: 'knowledge.view',
  KnowledgeManage: 'knowledge.manage',
  PortalView: 'portal.view',
  PublishView: 'publish.view',
  PublishManage: 'publish.manage',
  UserManage: 'user.manage',
  OrgManage: 'org.manage',
  MenuManage: 'menu.manage',
  SystemManage: 'system.manage',
  // 参数中心（参数统一定义；取值接口只要登录，不然只读账号看面板时下拉会是空的）
  ParamView: 'param.view',
  ParamManage: 'param.manage'
} as const

/**
 * 跨模块的蕴含关系（被蕴含的权限码 → 蕴含它的权限码）。
 * 设计数据集要能选数据源，设计图表/面板/报表要能选数据集，设计面板/报表、配置预警规则要能选图表。
 */
export const CROSS_MODULE_IMPLICATIONS: Readonly<Record<string, readonly string[]>> = {
  'datasource.view': ['dataset.design', 'alert.manage'],
  'dataset.view': ['chart.design', 'panel.design', 'report.design'],
  'chart.view': ['panel.design', 'report.design', 'alert.manage']
}

/** 满足某个权限码的全部权限码：它本身、同模块的 *.manage / *.design（当它是 *.view 时）、跨模块蕴含它的权限码 */
export function permissionsImpliedBy(required: string): string[] {
  const result = [required.toLowerCase()]
  const dot = required.lastIndexOf('.')
  const module = dot > 0 ? required.slice(0, dot).toLowerCase() : ''
  if (dot > 0 && required.slice(dot + 1).toLowerCase() === 'view') {
    result.push(`${module}.manage`, `${module}.design`)
  }
  if (CROSS_MODULE_IMPLICATIONS[required.toLowerCase()]) result.push(...CROSS_MODULE_IMPLICATIONS[required.toLowerCase()])
  return result
}

/** 判断已授予的权限码是否满足某个要求 */
export function permissionSatisfies(granted: readonly (string | undefined)[], required: string): boolean {
  if (!required) return true
  const impliedBy = permissionsImpliedBy(required)
  return granted.some(item => {
    const code = (item ?? '').trim()
    if (!code) return false
    if (code === '*') return true
    return impliedBy.includes(code.toLowerCase())
  })
}

/**
 * 一份权限码是不是「只读账号」：全都在查看类（*.view 和 ai.use）里（门户与菜单方案 3.7，
 * 登录后先进门户还是工作台就按它判断）。'*'（全部权限）不算只读；
 * 权限列表拿不到（旧后端）或为空时按不是只读处理（进工作台最安全）。
 */
export function isViewOnlyPermissionList(list: readonly (string | null | undefined)[] | null): boolean {
  if (!list || list.length === 0) return false
  return list.every(p => !p ? false : p === '*' ? false : p.toLowerCase().endsWith('.view') || p.toLowerCase() === 'ai.use')
}
