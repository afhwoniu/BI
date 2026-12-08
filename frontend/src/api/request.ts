import axios, { type AxiosRequestConfig } from 'axios'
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
  (response) => response.data,
  (error) => {
    // 调用方自行处理失败（如降级为本地生效）时不弹通用提示；登录过期仍走统一登出
    if (error.config?.skipErrorToast && error.response?.status !== 401) {
      return Promise.reject(error)
    }
    if (error.response?.status === 401) {
      const url: string = error.config?.url || ''
      // 门户发布访问与菜单试探的 401（需登录/密码错误/令牌过期）：由门户自行降级或提示，不触发全局跳登录
      if (url.startsWith('/portal/view') || url.startsWith('/portal/query') || url.startsWith('/portal/user-menus')) {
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
  }
}

export default request

