<template>
  <el-dialog
    :model-value="modelValue"
    title="手机上查看"
    width="min(380px, calc(100vw - 24px))"
    align-center
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div class="qr-wrap">
      <img v-if="qrDataUrl" :src="qrDataUrl" alt="手机访问二维码" class="qr" />
      <div v-else class="qr qr-placeholder">二维码生成中…</div>
      <p class="name">{{ panelName }}</p>
    </div>
    <el-input :model-value="url" readonly size="small">
      <template #append><el-button @click="copy">复制</el-button></template>
    </el-input>
    <p class="hint">{{ hint }}</p>
  </el-dialog>
</template>

<script setup lang="ts">
import { ref, computed, watch } from 'vue'
import { ElMessage } from 'element-plus'
import QRCode from 'qrcode'

/**
 * 手机端访问二维码：链接指向手机面板页，扫码（或复制链接）后在手机浏览器里登录查看。
 * 二维码在浏览器本地生成，不经过任何外部服务。
 */
const props = defineProps<{
  modelValue: boolean
  panelId: number
  panelName?: string
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
}>()

const qrDataUrl = ref('')

const url = computed(() => `${window.location.origin}/m/panel/${props.panelId}`)

const hint = computed(() => {
  const host = window.location.hostname
  if (host === '127.0.0.1' || host === 'localhost' || host === '::1') {
    return '当前是本机开发地址（' + host + '），手机打不开。手机实测时，电脑端要用局域网 IP 访问，并让开发服务监听局域网。'
  }
  return '手机扫码或打开链接，登录后查看。手机要能访问本系统（同一局域网或院内网）。'
})

async function generate() {
  qrDataUrl.value = ''
  try {
    qrDataUrl.value = await QRCode.toDataURL(url.value, { width: 440, margin: 1, errorCorrectionLevel: 'M' })
  } catch (e) {
    console.error('生成二维码失败', e)
    ElMessage.error('生成二维码失败，可以直接复制链接')
  }
}

// 弹窗首次随 v-if 挂载且 modelValue 已为 true 时，el-dialog 的 @open 不会触发；用 immediate watch 兜住
watch([() => props.modelValue, url], ([open]) => {
  if (open && props.panelId) generate()
}, { immediate: true })

async function copy() {
  try {
    await navigator.clipboard.writeText(url.value)
    ElMessage.success('链接已复制')
  } catch {
    // 不是 HTTPS 或浏览器不允许访问剪贴板时，选中输入框让用户自己复制
    ElMessage.info('请选中上面的链接复制')
  }
}
</script>

<style scoped>
.qr-wrap { text-align: center; margin-bottom: 12px; }
.qr { width: 220px; height: 220px; display: block; margin: 0 auto; }
.qr-placeholder {
  display: flex; align-items: center; justify-content: center;
  background: #f5f7fa; border-radius: 4px; color: #909399; font-size: 13px;
}
.name {
  margin: 10px 0 0; font-size: 14px; font-weight: 600; color: #303133;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.hint { margin: 10px 0 0; font-size: 12px; line-height: 1.6; color: #909399; }
</style>
