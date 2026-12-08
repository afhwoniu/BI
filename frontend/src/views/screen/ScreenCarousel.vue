<template>
  <div class="carousel-container" ref="containerRef">
    <div v-if="slides.length === 0" class="carousel-empty">
      <p>未指定轮播面板（参数 ids 或 tokens 为空）</p>
      <el-button type="primary" @click="router.push({ name: 'Panel' })">返回分析面板</el-button>
    </div>

    <template v-else>
      <div class="carousel-slide" :class="{ 'is-fading': fading }">
        <ScreenView
          v-if="currentSlide"
          :key="`${currentIndex}-${currentSlide.mode}-${currentSlide.value}`"
          :panel-id="currentSlide.mode === 'id' ? Number(currentSlide.value) : 0"
          :token="currentSlide.mode === 'token' ? currentSlide.value : ''"
          embedded
        />
      </div>

      <!-- 底部悬浮控制栏 -->
      <div v-if="slides.length > 1" class="carousel-controls">
        <button type="button" class="ctrl-btn" title="上一个" @click="step(-1)">‹</button>
        <div class="carousel-dots">
          <span
            v-for="(s, idx) in slides"
            :key="`${idx}-${s.mode}-${s.value}`"
            class="dot"
            :class="{ active: idx === currentIndex }"
            @click="goTo(idx)"
          ></span>
        </div>
        <button type="button" class="ctrl-btn" title="下一个" @click="step(1)">›</button>
        <span class="carousel-info">{{ currentIndex + 1 }} / {{ slides.length }}</span>
        <button type="button" class="ctrl-btn" :title="isPaused ? '继续' : '暂停'" @click="isPaused = !isPaused">
          {{ isPaused ? '▶' : '⏸' }}
        </button>
        <button type="button" class="ctrl-btn" title="全屏" @click="toggleFullscreen">⛶</button>
      </div>

      <!-- 底部进度条 -->
      <div v-if="!isPaused && slides.length > 1" class="progress-bar">
        <div class="progress" :style="{ width: `${progress}%` }"></div>
      </div>
    </template>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import ScreenView from './ScreenView.vue'

/**
 * 大屏轮播页：统一复用新版 ScreenView（支持等比缩放、三端布局和深浅色）。
 * 支持两种来源：
 *  - ?ids=1,2,3&interval=30       登录态按面板 ID 轮播
 *  - ?tokens=tok1,tok2&interval=30 免登录发布令牌轮播（适合 7×24 挂电视）
 */
const route = useRoute()
const router = useRouter()
const containerRef = ref<HTMLElement>()

interface SlideRef { mode: 'id' | 'token'; value: string }

const slides = computed<SlideRef[]>(() => {
  const rawTokens = String(route.query.tokens || '').trim()
  if (rawTokens) {
    return rawTokens.split(',').map(s => s.trim()).filter(Boolean).map(value => ({ mode: 'token', value }))
  }
  const rawIds = String(route.query.ids || '').trim()
  if (rawIds) {
    return rawIds.split(',').map(s => s.trim()).filter(s => /^\d+$/.test(s)).map(value => ({ mode: 'id', value }))
  }
  return []
})

const intervalSec = computed(() => Math.max(5, Number(route.query.interval) || 30))

const currentIndex = ref(0)
const isPaused = ref(false)
const fading = ref(false)
const progress = ref(0)
const currentSlide = computed(() => slides.value[currentIndex.value] || null)

let tickTimer: number | null = null

function goTo(idx: number) {
  if (slides.value.length <= 1 || idx === currentIndex.value) return
  fading.value = true
  window.setTimeout(() => {
    currentIndex.value = (idx + slides.value.length) % slides.value.length
    progress.value = 0
    fading.value = false
  }, 220)
}

function step(delta: number) {
  goTo((currentIndex.value + delta + slides.value.length) % slides.value.length)
}

function toggleFullscreen() {
  if (!document.fullscreenElement) containerRef.value?.requestFullscreen?.()
  else document.exitFullscreen?.()
}

onMounted(() => {
  tickTimer = window.setInterval(() => {
    if (isPaused.value || slides.value.length <= 1 || document.hidden) return
    progress.value += 100 / (intervalSec.value * 5) // 每 200ms 步进一次
    if (progress.value >= 100) step(1)
  }, 200)
})

onUnmounted(() => {
  if (tickTimer !== null) clearInterval(tickTimer)
})
</script>

<style scoped>
.carousel-container {
  position: fixed; inset: 0;
  background: #020617;
  overflow: hidden;
}
.carousel-empty {
  height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center;
  gap: 16px; color: #94a3b8;
}
.carousel-slide {
  width: 100%; height: 100%;
  transition: opacity 0.22s ease;
}
.carousel-slide.is-fading { opacity: 0; }

.carousel-controls {
  position: fixed; bottom: 18px; left: 50%; transform: translateX(-50%); z-index: 40;
  display: flex; align-items: center; gap: 12px;
  padding: 6px 16px; border-radius: 20px;
  background: rgba(2, 6, 23, 0.72); border: 1px solid rgba(148, 163, 184, 0.25);
  opacity: 0.35; transition: opacity 0.2s;
}
.carousel-controls:hover { opacity: 1; }
.carousel-dots { display: flex; gap: 8px; align-items: center; }
.dot {
  width: 9px; height: 9px; border-radius: 50%;
  background: rgba(255, 255, 255, 0.3); cursor: pointer; transition: all 0.2s;
}
.dot.active { background: #00d4ff; transform: scale(1.25); }
.carousel-info { color: #cbd5e1; font-size: 12px; }
.ctrl-btn {
  border: 0; background: transparent; color: #cbd5e1; cursor: pointer;
  font-size: 14px; padding: 2px 4px;
}
.ctrl-btn:hover { color: #fff; }

.progress-bar {
  position: fixed; left: 0; right: 0; bottom: 0; height: 3px; z-index: 40;
  background: rgba(255, 255, 255, 0.1);
}
.progress {
  height: 100%; background: linear-gradient(90deg, #00d4ff, #34d399); transition: width 0.2s linear;
}
</style>
