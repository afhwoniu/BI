<script setup lang="ts">
/**
 * 报表设置：纸张（A4 / A3）、方向、页边距、抬头与页脚。改完点"应用"才生效，点"取消"不动。
 * 抬头占顶部页边距那一条、页脚占底部那一条，每页重复；文字里可以用变量（报表名、统计期间、页码等）。
 */
import { computed, ref, watch } from 'vue'
import { Plus, Upload } from '@element-plus/icons-vue'
import { ElMessage } from 'element-plus'
import {
  TEMPLATE_TOKENS, PAPER_SIZES, contentSizeMm, pageSizeMm, isInlineImage,
  type ReportLayout, type PaperSize
} from '@/views/report/reportConfig'

const props = defineProps<{
  modelValue: boolean
  layout: ReportLayout
}>()
const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'apply', layout: ReportLayout): void
}>()

function clone(layout: ReportLayout): ReportLayout {
  return JSON.parse(JSON.stringify(layout)) as ReportLayout
}

/** 打开弹窗时拷一份来改，应用时才交回去 */
const draft = ref<ReportLayout>(clone(props.layout))
watch(() => props.modelValue, (open) => {
  if (open) draft.value = clone(props.layout)
})

const content = computed(() => contentSizeMm(draft.value))
const page = computed(() => pageSizeMm(draft.value))
const paperOptions = (Object.keys(PAPER_SIZES) as PaperSize[]).map(key => ({ value: key, label: PAPER_SIZES[key].label }))

// ---------- 变量：插进指定的文字框（抬头的两个框按最后点过的那个） ----------

type TextField = 'headerText' | 'subtitle' | 'footerText'
const lastField = ref<TextField>('headerText')
const FIELD_LABELS: Record<TextField, string> = { headerText: '抬头文字', subtitle: '副标题', footerText: '页脚说明' }
const headerTarget = computed<TextField>(() => (lastField.value === 'footerText' ? 'headerText' : lastField.value))

function insertToken(token: string, target: TextField) {
  const append = (text: string) => (text && !text.endsWith(' ') ? `${text} ` : text) + token
  lastField.value = target
  if (target === 'headerText') draft.value.header.text = append(draft.value.header.text).slice(0, 200)
  else if (target === 'subtitle') draft.value.header.subtitle = append(draft.value.header.subtitle).slice(0, 200)
  else draft.value.footer.text = append(draft.value.footer.text).slice(0, 500)
}

// ---------- Logo：上传的图片内嵌在报表设置里 ----------

const logoInput = ref<HTMLInputElement>()

function pickLogo() {
  logoInput.value?.click()
}

function onLogoFile(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  // base64 以后大约膨胀三分之一：1 MB 的文件刚好在报表配置的上限以内
  if (file.size > 1_048_576) {
    ElMessage.warning('Logo 请不超过 1 MB')
    return
  }
  const reader = new FileReader()
  reader.onload = () => {
    const dataUrl = String(reader.result || '')
    if (!isInlineImage(dataUrl)) {
      ElMessage.warning('Logo 只支持 PNG / JPEG / GIF / WebP')
      return
    }
    draft.value.header.logo = dataUrl
  }
  reader.readAsDataURL(file)
}

function apply() {
  emit('apply', clone(draft.value))
  emit('update:modelValue', false)
}
</script>

<template>
  <el-dialog :model-value="modelValue" title="报表设置" width="640px" top="6vh" @update:model-value="emit('update:modelValue', $event)">
    <div class="rs-body">
      <h4>纸张与页边距</h4>
      <el-form label-width="90px" size="small" @submit.prevent>
        <el-form-item label="纸张">
          <el-radio-group v-model="draft.paper">
            <el-radio-button v-for="o in paperOptions" :key="o.value" :value="o.value">{{ o.label }}</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item label="方向">
          <el-radio-group v-model="draft.orientation">
            <el-radio-button value="portrait">纵向</el-radio-button>
            <el-radio-button value="landscape">横向</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item label="页边距">
          <div class="rs-margins">
            <span>上</span><el-input-number v-model="draft.margins.top" :min="5" :max="60" :step="1" controls-position="right" style="width: 84px" />
            <span>下</span><el-input-number v-model="draft.margins.bottom" :min="5" :max="60" :step="1" controls-position="right" style="width: 84px" />
            <span>左</span><el-input-number v-model="draft.margins.left" :min="5" :max="60" :step="1" controls-position="right" style="width: 84px" />
            <span>右</span><el-input-number v-model="draft.margins.right" :min="5" :max="60" :step="1" controls-position="right" style="width: 84px" />
          </div>
        </el-form-item>
      </el-form>
      <p class="rs-hint">
        纸张 {{ page.width }} × {{ page.height }} 毫米，版心（放元素的区域）{{ content.width }} × {{ content.height }} 毫米。
        抬头占顶部页边距那一条、页脚占底部那一条；页边距改小以后，超出版心的元素会被收回来。
      </p>

      <h4>
        抬头
        <el-switch v-model="draft.header.show" size="small" active-text="每页显示" />
      </h4>
      <template v-if="draft.header.show">
        <div class="rs-tokens">
          <span class="rs-tokens-label">插入变量：</span>
          <el-button v-for="t in TEMPLATE_TOKENS.filter(t => t.token !== '{页码}' && t.token !== '{总页数}')" :key="t.token" size="small" :icon="Plus" @click="insertToken(t.token, headerTarget)">{{ t.label }}</el-button>
          <span class="rs-tokens-target">→ {{ FIELD_LABELS[headerTarget] }}</span>
        </div>
        <el-form label-width="90px" size="small" @submit.prevent>
          <el-form-item label="抬头文字">
            <el-input v-model="draft.header.text" maxlength="200" placeholder="留空用报表名" @focus="lastField = 'headerText'" />
          </el-form-item>
          <el-form-item label="副标题">
            <el-input v-model="draft.header.subtitle" maxlength="200" placeholder="默认显示统计期间（时间筛选器的取值）" @focus="lastField = 'subtitle'" />
          </el-form-item>
          <el-form-item label="机构名">
            <el-input v-model="draft.header.orgName" maxlength="100" placeholder="写 {机构名} 的地方显示它" />
          </el-form-item>
          <el-form-item label="Logo">
            <div class="rs-logo">
              <img v-if="draft.header.logo" :src="draft.header.logo" alt="" />
              <el-button size="small" :icon="Upload" @click="pickLogo">{{ draft.header.logo ? '更换' : '上传' }}</el-button>
              <el-input v-model="draft.header.logo" placeholder="或填图片地址" style="width: 200px" />
              <el-button v-if="draft.header.logo" link type="danger" @click="draft.header.logo = ''">去掉</el-button>
              <input ref="logoInput" type="file" accept="image/png,image/jpeg,image/gif,image/webp" style="display: none" @change="onLogoFile" />
            </div>
          </el-form-item>
          <el-form-item label="抬头样式">
            <el-input-number v-model="draft.header.fontSize" :min="9" :max="36" :step="1" controls-position="right" style="width: 90px" />
            <span class="rs-unit">磅</span>
            <el-radio-group v-model="draft.header.align" style="margin-left: 16px">
              <el-radio-button value="left">靠左</el-radio-button>
              <el-radio-button value="center">居中</el-radio-button>
              <el-radio-button value="right">靠右</el-radio-button>
            </el-radio-group>
          </el-form-item>
        </el-form>
      </template>

      <h4>
        页脚
        <el-switch v-model="draft.footer.show" size="small" active-text="每页显示" />
      </h4>
      <template v-if="draft.footer.show">
        <div class="rs-tokens">
          <span class="rs-tokens-label">插入变量：</span>
          <el-button v-for="t in TEMPLATE_TOKENS" :key="t.token" size="small" :icon="Plus" @click="insertToken(t.token, 'footerText')">{{ t.label }}</el-button>
        </div>
        <el-form label-width="90px" size="small" @submit.prevent>
          <el-form-item label="页脚说明">
            <el-input v-model="draft.footer.text" type="textarea" :rows="2" maxlength="500" placeholder="左边显示的说明，如：制表人：＿＿＿　审核人：＿＿＿" @focus="lastField = 'footerText'" />
          </el-form-item>
          <el-form-item label="显示">
            <el-checkbox v-model="draft.footer.pageNumbers">页码（第 N 页 / 共 M 页）</el-checkbox>
            <el-checkbox v-model="draft.footer.printTime">打印时间</el-checkbox>
            <el-input-number v-model="draft.footer.fontSize" :min="6" :max="18" :step="0.5" controls-position="right" style="width: 84px; margin-left: 16px" />
            <span class="rs-unit">磅</span>
          </el-form-item>
        </el-form>
      </template>
    </div>
    <template #footer>
      <el-button @click="emit('update:modelValue', false)">取消</el-button>
      <el-button type="primary" @click="apply">应用</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.rs-body { max-height: 70vh; overflow-y: auto; padding-right: 6px; }
.rs-body h4 {
  display: flex;
  align-items: center;
  gap: 12px;
  margin: 4px 0 12px;
  font-size: 14px;
  color: #303133;
}
.rs-body h4:not(:first-child) { margin-top: 22px; padding-top: 16px; border-top: 1px dashed #e4e7ed; }
.rs-margins { display: flex; align-items: center; gap: 6px; font-size: 13px; color: #606266; }
.rs-hint { margin: -4px 0 0; font-size: 12px; color: #909399; line-height: 1.6; }
.rs-tokens { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-bottom: 12px; }
.rs-tokens-label { font-size: 12px; color: #606266; }
.rs-tokens-target { font-size: 12px; color: #409eff; }
.rs-logo { display: flex; align-items: center; gap: 8px; }
.rs-logo img { height: 32px; max-width: 120px; object-fit: contain; }
.rs-unit { margin-left: 6px; font-size: 13px; color: #909399; }
</style>
