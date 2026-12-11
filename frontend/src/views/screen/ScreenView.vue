<template>
  <div class="screen-viewport" ref="viewportRef" :class="{ 'is-light': !appearance.dark }" @dblclick="toggleFullscreen">
    <!-- 顶部悬浮工具栏（平时半透明，悬停显现；轮播嵌入时隐藏） -->
    <div v-if="!embedded" class="screen-toolbar">
      <button v-if="!effectiveToken" type="button" class="tb-btn" title="返回分析面板" @click="goBack">
        <el-icon><Back /></el-icon><span>返回</span>
      </button>
      <!-- 从门户进来的免登录大屏：给一个回门户的按钮（登录态的用上面的返回） -->
      <button v-else-if="route.query.from === 'portal'" type="button" class="tb-btn" title="返回门户" @click="router.push('/portal')">
        <el-icon><Back /></el-icon><span>返回门户</span>
      </button>
      <button type="button" class="tb-btn" title="立即刷新" @click="viewerRef?.refresh()">
        <el-icon><Refresh /></el-icon><span>刷新</span>
      </button>
      <button type="button" class="tb-btn" :title="scaleMode === 'contain' ? '切换拉伸铺满' : '切换等比缩放'" @click="toggleScaleMode">
        <span>{{ scaleMode === 'contain' ? '等比缩放' : '拉伸铺满' }}</span>
      </button>
      <button type="button" class="tb-btn" title="全屏 / 退出全屏" @click="toggleFullscreen">
        <el-icon><FullScreen /></el-icon><span>全屏</span>
      </button>
    </div>

    <!-- 令牌模式需要访问密码 -->
    <div v-if="needPassword" class="screen-overlay">
      <div class="overlay-card">
        <h3>请输入访问密码</h3>
        <el-form @submit.prevent="submitPassword">
          <el-form-item>
            <el-input v-model="passwordInput" type="password" show-password placeholder="输入访问密码" size="large" />
          </el-form-item>
          <el-button type="primary" size="large" style="width: 100%" native-type="submit">进入大屏</el-button>
        </el-form>
      </div>
    </div>

    <!-- 错误态 -->
    <div v-else-if="errorMsg" class="screen-overlay">
      <div class="overlay-card">
        <h3>无法打开大屏</h3>
        <p class="overlay-msg">{{ errorMsg }}</p>
        <el-button v-if="!effectiveToken" type="primary" @click="goBack">返回分析面板</el-button>
      </div>
    </div>

    <!-- 固定设计稿画布（1920x1080 或 3840x2160），按窗口比例高清缩放 -->
    <div
      v-else
      class="screen-canvas"
      :class="{ 'is-light': !appearance.dark }"
      :style="canvasStyle"
    >
      <div class="screen-header" :class="`title-${appearance.titleStyle}`" :style="{ '--accent': appearance.accent }">
        <div v-if="appearance.titleStyle === 'tech'" class="tech-wing left"></div>
        <div class="title-inner">
          <h1 class="screen-title">{{ panelName || '数据大屏' }}</h1>
          <div class="screen-time">{{ currentTime }}</div>
        </div>
        <div v-if="appearance.titleStyle === 'tech'" class="tech-wing right"></div>
      </div>

      <div class="screen-body">
        <PanelViewer
          ref="viewerRef"
          :panel-id="effectivePanelId"
          :token="effectiveToken"
          :access-password="accessPassword"
          device="screen"
          variant="screen"
          header="none"
          :interactive="false"
          :refresh-seconds="screenCfg.refreshSeconds"
          :pixel-ratio="transform.dpr"
          embedded
          @loaded="onPanelLoaded"
          @need-password="onNeedPassword"
          @error="onPanelError"
        />
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Back, Refresh, FullScreen } from '@element-plus/icons-vue'
import { defaultPanelDevices, type PanelDevicesConfig } from '@/api/panel'
import PanelViewer from '@/components/panel/PanelViewer.vue'
import { computeScreenTransform, resolveDeviceAppearance } from '@/components/panel/panelTheme'

/**
 * 大屏展示页：
 *  - 支持 /screen/:id（登录态）、/screen/t/:token（免登录发布令牌通道）以及嵌入 ScreenCarousel 轮播；
 *  - 按 1920x1080 / 3840x2160 固定设计稿渲染并随窗口等比缩放（默认 contain 留黑边不变形，可切 stretch 铺满）；
 *  - 透传 DPR 倍率给 ECharts，放大到 100 寸 4K 屏时线条文字依然清晰。
 */
const props = withDefaults(defineProps<{
  panelId?: number
  token?: string
  embedded?: boolean
}>(), {
  panelId: 0,
  token: '',
  embedded: false
})

const route = useRoute()
const router = useRouter()

const effectiveToken = computed(() => props.token || (route.name === 'ScreenToken' ? String(route.params.token || '') : ''))
const effectivePanelId = computed(() => {
  if (effectiveToken.value) return 0
  return props.panelId || Number(route.params.id || 0)
})

const viewportRef = ref<HTMLDivElement>()
const viewerRef = ref<InstanceType<typeof PanelViewer>>()

const panelName = ref('')
const devices = ref<PanelDevicesConfig>(defaultPanelDevices())
const scaleOverride = ref<'contain' | 'stretch' | null>(null)
const currentTime = ref(new Date().toLocaleString('zh-CN'))

const needPassword = ref(false)
const passwordInput = ref('')
const accessPassword = ref('')
const errorMsg = ref('')

const screenCfg = computed(() => devices.value.screen)
const appearance = computed(() => resolveDeviceAppearance(devices.value, 'screen'))
const scaleMode = computed(() => scaleOverride.value || screenCfg.value.scaleMode || 'contain')

// 视口尺寸监听
const viewport = ref({ w: window.innerWidth, h: window.innerHeight })
let ro: ResizeObserver | null = null
let clockTimer: any = null

const transform = computed(() =>
  computeScreenTransform(
    viewport.value.w,
    viewport.value.h,
    screenCfg.value.designWidth,
    screenCfg.value.designHeight,
    scaleMode.value,
    window.devicePixelRatio || 1
  )
)

const canvasStyle = computed(() => ({
  width: `${screenCfg.value.designWidth}px`,
  height: `${screenCfg.value.designHeight}px`,
  background: appearance.value.background,
  transform: `translate(${transform.value.offsetX}px, ${transform.value.offsetY}px) scale(${transform.value.scaleX}, ${transform.value.scaleY})`,
  transformOrigin: 'top left'
}))

function onPanelLoaded(info: { name: string; devices: PanelDevicesConfig }) {
  panelName.value = info.name
  devices.value = info.devices
  needPassword.value = false
  errorMsg.value = ''
}

function onNeedPassword() {
  needPassword.value = true
  errorMsg.value = ''
}

function onPanelError(msg: string) {
  errorMsg.value = msg
}

function submitPassword() {
  if (!passwordInput.value.trim()) return
  accessPassword.value = passwordInput.value.trim()
  needPassword.value = false
}

function toggleScaleMode() {
  scaleOverride.value = scaleMode.value === 'contain' ? 'stretch' : 'contain'
}

function toggleFullscreen() {
  if (!document.fullscreenElement) viewportRef.value?.requestFullscreen?.()
  else document.exitFullscreen?.()
}

function goBack() {
  const back = (window.history.state as { back?: string | null } | null)?.back
  if (back && !back.startsWith('/login')) router.back()
  else router.push({ name: 'Panel' })
}

watch([effectivePanelId, effectiveToken], () => {
  needPassword.value = false
  errorMsg.value = ''
  scaleOverride.value = null
})

onMounted(() => {
  const measure = () => {
    const el = viewportRef.value
    if (el && el.clientWidth > 0 && el.clientHeight > 0) {
      viewport.value = { w: el.clientWidth, h: el.clientHeight }
    } else {
      viewport.value = { w: window.innerWidth, h: window.innerHeight }
    }
  }
  measure()
  if (viewportRef.value) {
    ro = new ResizeObserver(measure)
    ro.observe(viewportRef.value)
  }
  clockTimer = setInterval(() => {
    currentTime.value = new Date().toLocaleString('zh-CN')
  }, 1000)
})

onBeforeUnmount(() => {
  ro?.disconnect()
  if (clockTimer) clearInterval(clockTimer)
})
</script>

<style scoped>
.screen-viewport {
  position: relative;
  width: 100%;
  height: 100%;
  min-height: 100vh;
  background: #020617;
  overflow: hidden;
}
.screen-viewport.is-light {
  background: #e5e7eb;
}
.screen-toolbar {
  position: fixed; left: 12px; top: 12px; z-index: 30;
  display: inline-flex; gap: 6px;
  opacity: 0.25; transition: opacity 0.2s;
}
.screen-toolbar:hover { opacity: 1; }
.tb-btn {
  display: inline-flex; align-items: center; gap: 4px;
  padding: 5px 10px; border-radius: 4px; cursor: pointer; font-size: 12px;
  color: #cfe9ff; background: rgba(4, 24, 52, 0.78); border: 1px solid rgba(0, 212, 255, 0.35);
}
.tb-btn:hover { background: rgba(8, 44, 92, 0.95); color: #fff; }

.screen-canvas {
  position: absolute; top: 0; left: 0;
  display: flex; flex-direction: column;
  padding: 12px;
  box-sizing: border-box;
  overflow: hidden;
}
.screen-header {
  flex-shrink: 0;
  display: flex; align-items: center; justify-content: center; gap: 20px;
  padding: 6px 16px 10px;
}
.title-inner { text-align: center; }
.screen-title {
  margin: 0; color: var(--accent, #00d4ff); font-size: 28px; font-weight: 700; letter-spacing: 4px;
}
.screen-canvas.is-light .screen-title { color: #1e293b; }
.screen-time {
  font-size: 13px; color: rgba(203, 213, 225, 0.65); margin-top: 4px;
}
.screen-canvas.is-light .screen-time { color: #64748b; }

/* 科技装饰标题栏 */
.screen-header.title-tech .tech-wing {
  flex: 1; height: 2px; max-width: 360px;
  background: linear-gradient(90deg, transparent, var(--accent, #00d4ff));
}
.screen-header.title-tech .tech-wing.right {
  background: linear-gradient(90deg, var(--accent, #00d4ff), transparent);
}
/* 居中大标题横幅 */
.screen-header.title-center {
  border-bottom: 1px solid color-mix(in srgb, var(--accent, #00d4ff) 35%, transparent);
  margin-bottom: 6px;
}
.screen-header.title-center .screen-title {
  font-size: 32px; letter-spacing: 6px;
}

.screen-body {
  flex: 1; min-height: 0; overflow: auto;
}
.screen-body::-webkit-scrollbar { width: 4px; height: 4px; }
.screen-body::-webkit-scrollbar-thumb { background: rgba(148, 163, 184, 0.25); border-radius: 2px; }

.screen-overlay {
  position: absolute; inset: 0; display: flex; align-items: center; justify-content: center;
  background: #0a1628; color: #e2e8f0;
}
.overlay-card {
  width: 360px; padding: 28px 24px; border-radius: 10px;
  background: #132238; border: 1px solid rgba(0, 212, 255, 0.28); text-align: center;
}
.overlay-card h3 { margin: 0 0 18px; color: #f8fafc; font-size: 18px; }
.overlay-msg { margin: 0 0 18px; color: #94a3b8; font-size: 14px; }
</style>
