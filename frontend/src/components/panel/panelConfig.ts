/**
 * 面板配置 v2 纯数据结构与解析（无浏览器/路由依赖，单测直接引入）。
 * 面板 config_json 存：筛选器角色、联动开关、三端（电脑/大屏/手机）展示设置。
 */

export type PanelThemeMode = 'light' | 'dark'

/**
 * 大屏页面里筛选栏的位置：
 *  - title：标题栏右侧（默认，不占额外高度）；
 *  - below：标题下方单独一行（筛选器多时用，会占一行高度）；
 *  - none：不显示（只按默认值或地址参数取数）。
 */
export type ScreenFilterPosition = 'title' | 'below' | 'none'

export const SCREEN_FILTER_POSITIONS: { value: ScreenFilterPosition; label: string }[] = [
  { value: 'title', label: '标题栏右侧' },
  { value: 'below', label: '标题下方' },
  { value: 'none', label: '不显示' }
]

/** 解析保存的筛选栏位置；没存过或存了认不出的值一律按"标题栏右侧" */
export function resolveScreenFilterPosition(raw: unknown): ScreenFilterPosition {
  return raw === 'below' || raw === 'none' ? raw : 'title'
}

export interface PcDeviceConfig {
  enabled: boolean
  theme: PanelThemeMode
  palette: string
}

export interface ScreenDeviceConfig {
  enabled: boolean
  theme: PanelThemeMode
  palette: string
  /** 大屏设计稿尺寸（16:9 标准 1920x1080 或 4K 3840x2160） */
  designWidth: number
  designHeight: number
  scaleMode: 'contain' | 'stretch'
  titleStyle: 'simple' | 'tech' | 'center'
  cardStyle: 'tech' | 'plain' | 'glow'
  background: string
  /** 自动刷新间隔（秒，0 = 关闭） */
  refreshSeconds: number
  /** 筛选栏位置（面板有筛选器时，大屏页面里显示筛选控件） */
  filterPosition: ScreenFilterPosition
}

export interface MobileDeviceConfig {
  enabled: boolean
  theme: PanelThemeMode
  palette: string
}

export interface PanelDevicesConfig {
  pc: PcDeviceConfig
  screen: ScreenDeviceConfig
  mobile: MobileDeviceConfig
}

/** 筛选器角色：面板级逻辑筛选（时间/机构/科室/医生/自定义），子项绑定物理字段 */
export interface FilterRole {
  id: string
  label: string
  /** 角色语义：time/org/dept/doctor/custom。org/dept 的取值是组织节点ID，服务端翻译成业务取值并核对数据范围 */
  role: string
  type: 'input' | 'select' | 'date' | 'daterange'
  options?: string[]
  /** 必填：没有值（含默认值）时服务端不查询，返回"待选择" */
  required?: boolean
  /** 多选（仅 select / 组织树） */
  multi?: boolean
  /** 默认值来源：fixed / today / yesterday / thisWeek / last7Days / last30Days / thisMonth / currentMonth / lastMonth / thisQuarter / thisYear / lastYear / currentUserOrg / currentUserDept */
  defaultSource?: string
  /** defaultSource=fixed 时的默认值（多值逗号分隔） */
  defaultValue?: string
  /** 选项来源：static（用 options）/ orgTree（组织树）/ datasetField（数据集字段去重值；引用式参数可能带 labelField 两列取值） */
  optionsSource?: 'static' | 'orgTree' | 'datasetField'
  optionsDatasetId?: number
  optionsField?: string
  // ---------- 以下为引用式参数（参数中心）在读取时补全出来的字段 ----------
  /** 参数中心的参数编码（引用式筛选器才有；本地筛选器没有）。落库的原始键名就是 param */
  param?: string
  /** 参数中心的参数编码（补全后与 param 同值） */
  paramCode?: string
  /** 来自参数中心（保存时会被服务端还原成纯引用 {"id","param"}） */
  isGlobal?: boolean
  /** datasetColumns 来源的显示名字段（下拉显示 label、取值用 value） */
  labelField?: string
  /** 级联父参数编码（父参数变化时重新加载自己的选项） */
  parentParam?: string
  /** 引用的参数已被删除/停用：置灰不渲染控件 */
  disabled?: boolean
}

export function defaultPanelDevices(legacyRefreshSeconds = 0): PanelDevicesConfig {
  return {
    pc: { enabled: true, theme: 'light', palette: 'default' },
    screen: {
      enabled: true,
      theme: 'dark',
      palette: 'techBlue',
      designWidth: 1920,
      designHeight: 1080,
      scaleMode: 'contain',
      titleStyle: 'simple',
      cardStyle: 'tech',
      background: '#0a1628',
      refreshSeconds: legacyRefreshSeconds,
      filterPosition: 'title'
    },
    mobile: { enabled: true, theme: 'light', palette: 'default' }
  }
}

function mergeDevices(raw: any, legacyRefreshSeconds: number): PanelDevicesConfig {
  const base = defaultPanelDevices(legacyRefreshSeconds)
  if (!raw || typeof raw !== 'object') return base
  const theme = (v: any, fallback: PanelThemeMode): PanelThemeMode => (v === 'dark' || v === 'light' ? v : fallback)
  return {
    pc: {
      enabled: raw.pc?.enabled !== false,
      theme: theme(raw.pc?.theme, base.pc.theme),
      palette: typeof raw.pc?.palette === 'string' && raw.pc.palette ? raw.pc.palette : base.pc.palette
    },
    screen: {
      enabled: raw.screen?.enabled !== false,
      theme: theme(raw.screen?.theme, base.screen.theme),
      palette: typeof raw.screen?.palette === 'string' && raw.screen.palette ? raw.screen.palette : base.screen.palette,
      designWidth: Number(raw.screen?.designWidth) > 0 ? Number(raw.screen.designWidth) : base.screen.designWidth,
      designHeight: Number(raw.screen?.designHeight) > 0 ? Number(raw.screen.designHeight) : base.screen.designHeight,
      scaleMode: raw.screen?.scaleMode === 'stretch' ? 'stretch' : 'contain',
      titleStyle: raw.screen?.titleStyle === 'tech' || raw.screen?.titleStyle === 'center' ? raw.screen.titleStyle : 'simple',
      cardStyle: raw.screen?.cardStyle === 'plain' || raw.screen?.cardStyle === 'glow' ? raw.screen.cardStyle : 'tech',
      background: typeof raw.screen?.background === 'string' && raw.screen.background ? raw.screen.background : base.screen.background,
      refreshSeconds: Number(raw.screen?.refreshSeconds) >= 0 ? Number(raw.screen.refreshSeconds) : base.screen.refreshSeconds,
      filterPosition: resolveScreenFilterPosition(raw.screen?.filterPosition)
    },
    mobile: {
      enabled: raw.mobile?.enabled !== false,
      theme: theme(raw.mobile?.theme, base.mobile.theme),
      palette: typeof raw.mobile?.palette === 'string' && raw.mobile.palette ? raw.mobile.palette : base.mobile.palette
    }
  }
}

/** 解析面板 configJson：自动迁移 v1 globalFilters → v2 filterRoles，并补全三端展示设置 */
export function parsePanelConfig(configJson?: string | null): {
  version: number
  filterRoles: FilterRole[]
  linkageEnabled: boolean
  devices: PanelDevicesConfig
} {
  try {
    const obj = JSON.parse(configJson || '{}')
    const legacyRefresh = Number(obj?.refreshSeconds) > 0 ? Number(obj.refreshSeconds) : 0
    const devices = mergeDevices(obj?.devices, legacyRefresh)
    if (obj && obj.version >= 2) {
      return {
        version: 2,
        filterRoles: obj.filterRoles || [],
        linkageEnabled: obj.linkageEnabled !== false,
        devices
      }
    }
    // v1 迁移
    const gf = obj.globalFilters || []
    return {
      version: 2,
      filterRoles: gf.map((g: any) => ({
        id: g.id || `fr_${g.field}_${Math.random().toString(36).slice(2, 6)}`,
        label: g.label || g.field || '筛选器',
        role: 'custom',
        type: g.type || 'input',
        options: g.options || []
      })),
      linkageEnabled: true,
      devices
    }  } catch {
    return { version: 2, filterRoles: [], linkageEnabled: true, devices: defaultPanelDevices() }
  }
}

/** 解析子项 configJson：绑定映射 */
export function parseItemBindings(configJson: string | undefined | null): Record<string, string> {
  try {
    const obj = JSON.parse(configJson || '{}')
    return obj.bindings || {}
  } catch {
    return {}
  }
}

/** 筛选绑定矩阵里一个单元格的状态 */
export type BindingCellState = 'auto' | 'bound' | 'missing'

/**
 * 筛选绑定矩阵的一个单元格该怎么显示：
 * - bound：这张图给这个筛选器指定了字段；
 * - missing：自定义角色没有指定字段——服务端不会按名字替它自动匹配，这个筛选器对该图不生效；
 * - auto：时间/机构/科室/医生这类标准角色没指定字段，由服务端按数据集的参数字段映射自动匹配。
 */
export function bindingCellState(role: Pick<FilterRole, 'role'>, binding: string | undefined | null): BindingCellState {
  if (binding) return 'bound'
  return role.role === 'custom' ? 'missing' : 'auto'
}

/**
 * 统计「筛选器对这张图不生效」的格数（自定义角色没绑定字段的），给页签上的提醒用。
 */
export function countMissingBindings(
  roles: Pick<FilterRole, 'id' | 'role'>[],
  charts: Array<{ bindings: Record<string, string> }>
): number {
  let missing = 0
  for (const role of roles) {
    if (role.role !== 'custom') continue
    for (const chart of charts) {
      if (bindingCellState(role, chart.bindings[role.id]) === 'missing') missing++
    }
  }
  return missing
}
