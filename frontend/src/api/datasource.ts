import request from './request'

export interface Datasource {
  id: number
  name: string
  type: string
  isEnabled: boolean
  remark?: string
  createdAt: string
  updatedAt: string
}

/**
 * 数据权限（智能分析用）：业务库里的机构字段、科室字段的物理列名，
 * 以及不含这两列的字典表等豁免表（不做行过滤）。
 */
export interface DatasourcePermissionFields {
  org?: string | null
  dept?: string | null
  exemptTables?: string[]
}

export interface DatasourceDetail extends Datasource {
  connString: string
  /** 旧版本后端不返回 */
  permissionFields?: DatasourcePermissionFields | null
}

export interface DatasourceCreate {
  name: string
  type: string
  connString: string
  remark?: string
  permissionFields?: DatasourcePermissionFields | null
}

export interface DatasourceUpdate {
  name: string
  type: string
  connString?: string
  isEnabled: boolean
  remark?: string
  /** 传 null / 不传表示不改 */
  permissionFields?: DatasourcePermissionFields | null
}

export interface DatasourceTest {
  type: string
  connString: string
}

// 获取数据源列表
export function getDatasourceList() {
  return request.get<Datasource[]>('/datasource')
}

// 获取数据源详情
export function getDatasourceDetail(id: number) {
  return request.get<DatasourceDetail>(`/datasource/${id}`)
}

// 创建数据源
export function createDatasource(data: DatasourceCreate) {
  return request.post<number>('/datasource', data)
}

// 更新数据源
export function updateDatasource(id: number, data: DatasourceUpdate) {
  return request.put<boolean>(`/datasource/${id}`, data)
}

// 删除数据源
export function deleteDatasource(id: number) {
  return request.delete<boolean>(`/datasource/${id}`)
}

// 测试连接
export function testDatasourceConnection(data: DatasourceTest) {
  return request.post<string>('/datasource/test', data)
}

