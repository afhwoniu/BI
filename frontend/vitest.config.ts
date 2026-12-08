import { defineConfig, mergeConfig } from 'vitest/config'
import viteConfig from './vite.config'

// 单元测试沿用 vite.config.ts 的插件和 @ 别名；目前只测纯函数（布局派生、参数组装），用 node 环境
export default mergeConfig(
  viteConfig,
  defineConfig({
    test: {
      environment: 'node',
      include: ['src/**/*.spec.ts']
    }
  })
)
