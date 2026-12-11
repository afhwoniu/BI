import axios, { type AxiosRequestConfig, type AxiosResponse } from 'axios'
import { ElMessage } from 'element-plus'
import { useUserStore } from '@/stores/user'
import router from '@/router'

// API响应结构
export interface ApiResponse<T = any> {
  code: number
  message: string
  data: T
}

declare module 'axios' {
  export interface AxiosRequestConfig {
    /** 请求失败时不弹全局错误提示，由调用方自行处理 */
    skipErrorToast?: boolean
  }
}

// 创建axios实例
const instance = axios.create({
  baseURL: '/api/v1',
  timeout: 30000
})

// 请求拦截器
instance.interceptors.request.use(
  (config) => {
    const userStore = useUserStore()
    if (userStore.token) {
      config.headers.Authorization = `Bearer ${userStore.token}`
    }
    return config
  },
  (error) => Promise.reject(error)
)

// 响应拦截器
instance.interceptors.response.use(
  (response) => {
    // 文件下载：把完整响应交给调用方（文件名在响应头里）
    if (response.config.responseType === 'blob') return response
    return response.data
  },
  async (error) => {
    // 文件下载失败时，后端返回的仍是 JSON（包在二进制里）：解开，下面才能读出原因
    if (error.response?.data instanceof Blob) {
      try {
        const text = await error.response.data.text()
        error.response.data = text ? JSON.parse(text) : {}
      } catch { /* 不是 JSON（如网关的错误页）：保持原样 */ }
    }
    // 调用方自行处理失败（如降级为本地生效）时不弹通用提示；登录过期仍走统一登出
    if (error.config?.skipErrorToast && error.response?.status !== 401) {
      return Promise.reject(error)
    }
    if (error.response?.status === 401) {
      const url: string = error.config?.url || ''
      // 门户发布访问与菜单试探的 401（需登录/密码错误/令牌过期）：由门户自行降级或提示，不触发全局跳登录
      if (url.startsWith('/portal/view') || url.startsWith('/portal/query') || url.startsWith('/portal/user-menus') || url.startsWith('/portal/params')) {
        return Promise.reject(error)
      }
      const userStore = useUserStore()
      userStore.logout()
      // 带上原地址，登录后回到原来的页面（从公众号菜单点进来的面板链接、带参数的地址都不能丢）。
      // 冷启动进页面时首次路由还没提交，router.currentRoute 还是起始空路由 "/"，这时取浏览器地址栏里的真实路径
      const current = router.currentRoute.value
      const currentPath = current.matched.length
        ? current.fullPath
        : `${window.location.pathname}${window.location.search}${window.location.hash}`
      const redirect = current.name === 'Login' || currentPath.startsWith('/login') ? undefined : currentPath
      router.push({ name: 'Login', query: redirect ? { redirect } : undefined })
      // 一个页面同时发多个请求会一起过期，同样的提示只出一条
      ElMessage.error({ message: '登录已过期，请重新登录', grouping: true })
    } else {
      ElMessage.error(error.response?.data?.message || '请求失败')
    }
    return Promise.reject(error)
  }
)

// 封装请求方法，返回正确的类型
const request = {
  get<T = any>(url: string, config?: AxiosRequestConfig): Promise<ApiResponse<T>> {
    return instance.get(url, config)
  },
  post<T = any>(url: string, data?: any, config?: AxiosRequestConfig): Promise<ApiResponse<T>> {
    return instance.post(url, data, config)
  },
  put<T = any>(url: string, data?: any, config?: AxiosRequestConfig): Promise<ApiResponse<T>> {
    return instance.put(url, data, config)
  },
  delete<T = any>(url: string, config?: AxiosRequestConfig): Promise<ApiResponse<T>> {
    return instance.delete(url, config)
  },
  /**
   * 文件下载：返回完整响应（文件在 data 里，文件名在响应头里），配合 saveDownload 使用。
   * 失败不弹全局提示，由调用方读出后端返回的原因
   */
  download(url: string, data?: any, config?: AxiosRequestConfig): Promise<AxiosResponse<Blob>> {
    return instance.post(url, data, { ...config, responseType: 'blob', skipErrorToast: true, timeout: 120000 })
  }
}

/**
 * 把下载响应存成文件。文件名取响应头 Content-Disposition 里的（后端按 UTF-8 编码），
 * 取不到或为空时用 fallbackName
 */
export function saveDownload(response: AxiosResponse<Blob>, fallbackName: string) {
  const disposition: string = response.headers?.['content-disposition'] || ''
  // filename*=UTF-8''%E7%A7%91...；老的写法只有 filename=...
  const star = /filename\*\s*=\s*[^']*'[^']*'([^;]+)/i.exec(disposition)
  const plain = /filename\s*=\s*"?([^";]+)"?/i.exec(disposition)
  let name = ''
  if (star) {
    try { name = decodeURIComponent(star[1]) } catch { name = star[1] }
  } else if (plain) name = plain[1]
  const safe = (name || '').replace(/[\\/:*?"<>|]/g, '').trim()
  const url = URL.createObjectURL(response.data)
  const link = document.createElement('a')
  link.href = url
  link.download = safe || fallbackName
  document.body.appendChild(link)
  link.click()
  document.body.removeChild(link)
  URL.revokeObjectURL(url)
}

export default request

