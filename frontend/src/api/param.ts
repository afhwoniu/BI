/**
 * 参数中心（参数统一定义）的前端接口。
 * 面板/报表的筛选器按编码引用参数，读取时服务端补全成完整定义；
 * 下拉选项按来源（固定列表/组织树/数据集）在这里取，级联父参数取值用 f.编码=值 传。
 */
import request from './request'

/** 值域来源配置（后端 ParamOptionsConfig 的结构） */
export interface ParamOptionsConfig {
  source: 'static' | 'orgTree' | 'datasetField' | 'datasetColumns'
  options?: { value: string; label?: string }[]
  datasetId?: number
  valueField?: string
  labelField?: string
  /** 级联：父参数编码（同时是值域数据集 SQL 里的参数名） */
  parentParam?: string
}

/** 参数定义（读取） */
export interface ParamDef {
  id: number
  code: string
  name: string
  /** 语义角色：time/org/dept/doctor/patient/custom */
  role: string
  /** 控件类型：input/select/date/daterange */
  controlType: string
  required: boolean
  multi: boolean
  defaultSource?: string | null
  defaultValue?: string | null
  options: ParamOptionsConfig | null
  sortOrder: number
  isEnabled: boolean
  isPreset: boolean
  /** 是否被面板/报表/门户引用（引用中的不可删） */
  referenced: boolean
  remark?: string | null
}

/** 参数定义（保存） */
export interface ParamDefSave {
  code: string
  name: string
  role: string
  controlType: string
  required: boolean
  multi: boolean
  defaultSource?: string | null
  defaultValue?: string | null
  optionsConfig?: string | null
  sortOrder: number
  isEnabled: boolean
  remark?: string | null
}

export interface ParamOption {
  value: string
  label: string
}

/** 对照表里一个数据集 × 一个参数的落点 */
export interface FieldMatrixCell {
  code: string
  field?: string | null
  /** 自动来源：paramMap/org/dept/date；null = 无自动来源（标红） */
  auto?: string | null
}

export interface FieldMatrixRow {
  datasetId: number
  datasetName: string
  fields: { name: string; alias?: string; role: string }[]
  hasSqlParams: boolean
  cells: FieldMatrixCell[]
}

export function getParams() {
  return request.get<ParamDef[]>('/params')
}

export function createParam(data: ParamDefSave) {
  return request.post<number>('/params', data)
}

export function updateParam(id: number, data: ParamDefSave) {
  return request.put<boolean>(`/params/${id}`, data)
}

export function deleteParam(id: number) {
  return request.delete<boolean>(`/params/${id}`)
}

/** 参数取值。parentValues：父参数编码 → 取值列表（级联），以 ?f.编码=值1,值2 的形式带上 */
export function getParamOptions(code: string, parentValues: Record<string, string[]> = {}) {
  const params: Record<string, string> = { code }
  for (const [k, v] of Object.entries(parentValues)) if (v.length) params[`f.${k}`] = v.join(',')
  return request.get<ParamOption[]>('/params/options', { params })
}

/** 对照表 */
export function getFieldMatrix() {
  return request.get<FieldMatrixRow[]>('/params/field-matrix')
}

export function saveFieldMatrix(datasetId: number, mappings: FieldMatrixCell[]) {
  return request.put<boolean>(`/params/field-matrix/${datasetId}`, { mappings })
}

// ---------- 门户侧（匿名） ----------

/** 门户筛选栏用的参数定义（匿名可读；只有启用参数） */
export function getPortalParams() {
  return request.get<ParamDef[]>('/portal/params')
}

/** 门户参数取值（匿名）：要发布令牌；数据集来源的值域还要求该数据集开了"允许公开取值" */
export function getPortalParamOptions(code: string, token: string, password?: string, parentValues: Record<string, string[]> = {}) {
  const params: Record<string, string> = { code, token }
  for (const [k, v] of Object.entries(parentValues)) if (v.length) params[`f.${k}`] = v.join(',')
  return request.get<ParamOption[]>('/portal/params/options', { params, headers: password ? { 'X-Access-Password': password } : undefined })
}
