import request from './request'

export interface DatasetField {
  id?: number
  fieldName: string
  fieldAlias?: string
  dataType: string
  role: 'dim' | 'measure' | 'date'
  aggType: string
  sortOrder: number
  /** 数值格式JSON：{"type":"number|percent","decimals":0,"unit":""} */
  valueFormat?: string | null
  /** 字段说明（业务口径） */
  description?: string | null
  /** 是否可作为筛选字段 */
  isFilterable?: boolean
}

/** 解析字段的数值格式（容错） */
export function parseFieldFormat(f: DatasetField): { type: string; decimals: number; unit: string } {
  try {
    if (f.valueFormat) {
      const parsed = JSON.parse(f.valueFormat)
      return { type: parsed.type || 'number', decimals: parsed.decimals ?? 0, unit: parsed.unit || '' }
    }
  } catch { /* fallthrough */ }
  return { type: 'number', decimals: 0, unit: '' }
}

export function serializeFieldFormat(fmt: { type: string; decimals: number; unit: string }): string {
  return JSON.stringify(fmt)
}

export interface Dataset {
  id: number
  name: string
  datasourceId: number
  datasourceName?: string
  remark?: string
  /** 声明了 SQL 参数的数据集只能当下拉值域用（参数中心） */
  hasSqlParams?: boolean
  createdAt: string
  updatedAt: string
}

/** 数据权限：哪个输出列是机构列、哪个是科室列（行级过滤用） */
export interface PermissionFields {
  org?: string | null
  dept?: string | null
}

export interface DatasetDetail {
  id: number
  name: string
  datasourceId: number
  sqlText: string
  paramSchema?: string
  remark?: string
  fields: DatasetField[]
  /** 旧版本后端不返回 */
  permissionFields?: PermissionFields | null
  calcFields?: string
  /** SQL 参数定义（参数中心·值域级联用）JSON：[{"name","type","defaultValue","description"}]；旧版本后端不返回 */
  sqlParams?: string | null
  /** 允许匿名门户取值 */
  isPublicOptions?: boolean
}

export interface DatasetCreate {
  name: string
  datasourceId: number
  sqlText: string
  paramSchema?: string
  remark?: string
  fields?: DatasetField[]
  permissionFields?: PermissionFields | null
  /** 行级计算字段 JSON（阶段7）：[{"name","expr"}] */
  calcFields?: string | null
  /** SQL 参数定义 JSON（参数中心·值域级联用）；声明了参数的数据集只能当值域 */
  sqlParams?: string | null
  /** 允许匿名门户取值 */
  isPublicOptions?: boolean
}

export interface DatasetUpdate extends DatasetCreate {}

export interface DatasetPreview {
  datasourceId: number
  sqlText: string
  maxRows?: number
  /** 表单里当前选择的机构/科室列：受数据范围限制的账号预览时按它过滤行 */
  permissionFields?: PermissionFields
  /** 表单里当前配置的 SQL 参数（草稿）：预览时按默认值绑定 */
  sqlParams?: string | null
}

export interface ColumnInfo {
  name: string
  dataType: string
}

export interface PreviewResult {
  columns: ColumnInfo[]
  rows: Record<string, any>[]
  totalRows: number
}

// 获取数据集列表
export function getDatasetList() {
  return request.get<Dataset[]>('/dataset')
}

// 获取数据集详情
export function getDatasetDetail(id: number) {
  return request.get<DatasetDetail>(`/dataset/${id}`)
}

// 创建数据集
export function createDataset(data: DatasetCreate) {
  return request.post<number>('/dataset', data)
}

// 更新数据集
export function updateDataset(id: number, data: DatasetUpdate) {
  return request.put<boolean>(`/dataset/${id}`, data)
}

// 删除数据集
export function deleteDataset(id: number) {
  return request.delete<boolean>(`/dataset/${id}`)
}

// 预览数据集
export function previewDataset(data: DatasetPreview) {
  return request.post<PreviewResult>('/dataset/preview', data)
}

// 按数据集 SQL 真实输出列同步字段（保留人工设置的别名/角色/聚合）；
// reinfer=true 为"重新识别"：已有字段的角色/默认聚合也按当前规则重置，中文名/格式/说明保留
export function syncDatasetFields(id: number, reinfer = false) {
  return request.post<DatasetField[]>(`/dataset/${id}/sync-fields`, undefined, { params: reinfer ? { reinfer: true } : undefined })
}

export interface DatasetFieldPatch {
  role?: 'dim' | 'measure' | 'date'
  aggType?: string
  fieldAlias?: string
}

/**
 * 修改单个字段设置（角色/聚合/别名），不影响数据集的其他字段。
 * 失败时不弹全局提示，返回 code=HTTP状态码，由调用方决定是否降级。
 */
export async function updateDatasetField(datasetId: number, fieldId: number, patch: DatasetFieldPatch) {
  try {
    return await request.put<boolean>(`/dataset/${datasetId}/fields/${fieldId}`, patch, { skipErrorToast: true })
  } catch (e: any) {
    return { code: e?.response?.status || -1, message: e?.response?.data?.message || '请求失败', data: false } as const
  }
}


/**
 * 数据集某输出列的去重取值（阶段5 参数统一：筛选器"取值来源=数据集字段"用）。
 * 受数据范围限制的账号按数据集声明的机构/科室列过滤后再取值。
 */
/** 行级计算字段（阶段7）：表达式与数据源方言相关，保存时服务端试运行校验 */
export interface CalcField {
  name: string
  expr: string
}

export function getDatasetValues(id: number, field: string, max = 200) {
  return request.get<string[]>(`/dataset/${id}/values/${encodeURIComponent(field)}`, { params: { max } })
}

// ---------- 可视化表关联（阶段8） ----------
export interface JoinRelationInput {
  joinType: 'inner' | 'left'
  leftTable: string
  leftColumn: string
  rightTable: string
  rightColumn: string
}

export interface JoinOutputInput {
  table: string
  column: string
  alias?: string
}

export interface JoinPreviewResult {
  sql: string
  columns: string[]
  warnings: string[]
  rows: Record<string, any>[]
  totalRows: number
}

export function getJoinTables(datasourceId: number) {
  return request.get<Array<{ name: string; comment?: string }>>(`/dataset/join/tables`, { params: { datasourceId } })
}

export function getJoinColumns(datasourceId: number, table: string) {
  return request.get<Array<{ name: string; dataType: string }>>(`/dataset/join/columns`, { params: { datasourceId, table } })
}

export function joinPreview(datasourceId: number, body: { tables: string[]; relations: JoinRelationInput[]; outputs: JoinOutputInput[] }) {
  return request.post<JoinPreviewResult>(`/dataset/join/preview`, { datasourceId, ...body })
}

/** 同名列推荐（忽略大小写；跳过 id/时间戳等通用审计列）——与后端 JoinSqlBuilder.RecommendRelations 同一套规则 */
export function joinRecommend(leftColumns: string[], rightColumns: string[]): Array<{ left: string; right: string }> {
  const generic = new Set(['id', 'created_at', 'updated_at', 'isdeleted', 'is_deleted', 'createdby', 'created_by', 'remark', 'sortorder', 'sort_order'])
  const result: Array<{ left: string; right: string }> = []
  const used = new Set<string>()
  for (const lc of leftColumns) {
    if (generic.has(lc.toLowerCase())) continue
    const rc = rightColumns.find(c => c.toLowerCase() === lc.toLowerCase() && !generic.has(c.toLowerCase()))
    if (rc !== undefined && !used.has(lc.toLowerCase())) {
      result.push({ left: lc, right: rc })
      used.add(lc.toLowerCase())
    }
  }
  return result
}
