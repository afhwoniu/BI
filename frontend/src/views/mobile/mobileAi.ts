/**
 * 手机端智能分析页的两段纯逻辑：选业务数据源、整理问数结果。
 * 单独拿出来是为了能直接写单元测试——页面本身依赖浏览器和图表库，测起来重。
 */
import type { AiOptionDatasource } from '@/api/ai'
import type { ApiResponse } from '@/api/request'

/** 对话里的一条消息 */
export interface MobileMessage {
  role: 'user' | 'assistant'
  content: string
  /** 问数返回了数据行时带上，页面据此画图 */
  chartData?: any[]
  chartType?: string
  chartConfig?: Record<string, string>
}

/** /ai/options 的返回里与选数据源有关的部分（列表拿不到时按没有处理） */
export interface AiOptionsLike {
  datasources?: AiOptionDatasource[] | null
  defaultDatasourceId?: number | null
}

/** 一个业务数据源都没有时的提示 */
export const NO_DATASOURCE_HINT = '现在没有可用的业务数据源，暂时不能提问。请联系管理员在「数据源管理」里添加并启用。'

/**
 * 问数该落在哪个业务库：系统配置的默认数据源还在可选列表里就用它，否则取第一个；一个都没有返回 null。
 * 与电脑端智能分析页是同一套规则。
 */
export function pickDefaultDatasource(options: AiOptionsLike | null | undefined): number | null {
  const list = options?.datasources || []
  const configured = list.find(ds => ds.id === options?.defaultDatasourceId)
  return (configured ?? list[0])?.id ?? null
}

/**
 * 把 /ai/chat 的返回整理成一条助手消息。
 * 请求封装已经把响应拆成 { code, message, data }，这里读到的是最外层的 code（以前多取了一层，
 * 结果成功也被当成失败）；失败时把服务端给的原因原样显示出来。
 */
export function toAssistantMessage(res: Partial<ApiResponse<any>> | null | undefined): MobileMessage {
  if (res && res.code === 0 && res.data) {
    const data = res.data
    const message: MobileMessage = { role: 'assistant', content: data.answer || '分析完成' }
    if (Array.isArray(data.data) && data.data.length > 0) {
      message.chartData = data.data
      message.chartType = data.chartType
      message.chartConfig = data.chartConfig
    }
    return message
  }
  return { role: 'assistant', content: (res && res.message) || '分析失败' }
}
