import { defineConfig, mergeConfig } from 'vitest/config'
import viteConfig from './vite.config'

// 单元测试沿用 vite.config.ts 的插件和 @ 别名；测纯函数（布局派生、参数组装）和页面渲染冒烟，用 node 环境。
// element-plus 交给 Vite 转换：它的组件按需引入时带着 .css，Node 直接加载会报"Unknown file extension .css"
export default mergeConfig(
  viteConfig,
  defineConfig({
    test: {
      environment: 'node',
      include: ['src/**/*.spec.ts'],
      server: { deps: { inline: ['element-plus'] } }
    }
  })
)
