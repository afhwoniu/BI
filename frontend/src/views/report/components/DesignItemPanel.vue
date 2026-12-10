<script setup lang="ts">
/**
 * 设计器右侧的元素属性：位置尺寸、层级、按类型的设置（换图表/面板、筛选绑定、文字内容、图片）、样式。
 * 直接改在设计器的工作副本上，点"保存"时随整份报表落库。
 */
import { computed, ref, watch } from 'vue'
import { Bottom, CopyDocument, Delete, Top, Upload } from '@element-plus/icons-vue'
import { ElMessage } from 'element-plus'
import { getChartDetail } from '@/api/chart'
import { getDatasetDetail, type DatasetField } from '@/api/dataset'
import RichTextEditor from './RichTextEditor.vue'
import {
  MIN_ITEM_WIDTH, MIN_ITEM_HEIGHT, MIN_TABLE_ROW_HEIGHT, MAX_TABLE_ROW_HEIGHT, clampRect, contentSizeMm, isInlineImage,
  tablePaginationOf, withTablePagination,
  type DesignItem, type ReportFilterRole, type ReportLayout, type TablePagination
} from '@/views/report/reportConfig'

const props = defineProps<{
  item: DesignItem
  layout: ReportLayout
  filterRoles: ReportFilterRole[]
  /** 这张长表格预览、打印时会续几页（按当前取到的数据算） */
  continuationPages?: number
  /** 开了自动跨页却分不了段（续页放不下表头加一行） */
  blocked?: boolean
}>()
const emit = defineEmits<{
  /** 改元素之前先说一声这一步叫什么：设计器用它给撤销记录起名 */
  (e: 'will-change', label: string): void
  (e: 'pick-chart'): void
  (e: 'pick-panel'): void
  (e: 'duplicate'): void
  (e: 'remove'): void
  (e: 'move-layer', action: 'up' | 'down' | 'top' | 'bottom'): void
}>()

const TYPE_LABELS: Record<DesignItem['itemType'], string> = { chart: '图表 / 表格', panel: '面板引用', text: '文字', image: '图片' }
const typeLabel = computed(() => TYPE_LABELS[props.item.itemType] ?? '元素')

// ---------- 位置与尺寸：数字框改完收进版心 ----------

type RectField = 'x' | 'y' | 'width' | 'height'

const box = computed(() => contentSizeMm(props.layout))

function setRect(field: RectField, value: number | undefined) {
  if (value === undefined || value === null || Number.isNaN(value)) return
  const next = clampRect({ ...props.item.rect, [field]: value }, box.value)
  // 没真变（比如本来就是 0 又输了 0）：不动，免得多出一步空的撤销记录
  if (next.x === props.item.rect.x && next.y === props.item.rect.y
    && next.width === props.item.rect.width && next.height === props.item.rect.height) return
  emit('will-change', field === 'x' || field === 'y' ? '调整位置' : '调整尺寸')
  props.item.rect = next
}

/** 文字内容：富文本编辑器里连续输入并成一步撤销 */
function setTextContent(value: string) {
  if (value === props.item.textContent) return
  emit('will-change', '编辑文字')
  props.item.textContent = value
}

/** 数字框的双向绑定：框里显示的始终是收进版心以后的值（单向绑定加事件处理时，数字框的显示不会跟着回来） */
function rectModel(field: RectField) {
  return computed({
    get: () => props.item.rect[field],
    set: (value: number | undefined) => setRect(field, value)
  })
}
const rectX = rectModel('x')
const rectY = rectModel('y')
const rectWidth = rectModel('width')
const rectHeight = rectModel('height')

// ---------- 图表的数据集字段（筛选绑定下拉用，按图表缓存） ----------

const fields = ref<DatasetField[]>([])
const fieldsLoading = ref(false)
const fieldsCache = new Map<number, DatasetField[]>()

async function loadFields(chartId?: number) {
  fields.value = []
  if (!chartId) return
  const cached = fieldsCache.get(chartId)
  if (cached) {
    fields.value = cached
    return
  }
  fieldsLoading.value = true
  try {
    const chart = await getChartDetail(chartId)
    const datasetId = chart.data?.datasetId
    const list = datasetId ? ((await getDatasetDetail(datasetId)).data?.fields || []) : []
    fieldsCache.set(chartId, list)
    fields.value = list
  } catch (e) {
    console.warn('加载图表字段失败', e)
  } finally {
    fieldsLoading.value = false
  }
}

watch(() => props.item.chartId, id => loadFields(id), { immediate: true })

// ---------- 筛选绑定（configJson.bindings） ----------

const bindings = computed<Record<string, string>>(() => props.item.config?.bindings || {})

function setBinding(roleId: string, field: string | undefined | null) {
  const next: Record<string, any> = { ...props.item.config }
  const map = { ...(next.bindings || {}) }
  if (field) map[roleId] = field
  else delete map[roleId]
  if (Object.keys(map).length > 0) next.bindings = map
  else delete next.bindings
  emit('will-change', '修改筛选绑定')
  props.item.config = next
}

// ---------- 图片：上传的图片内嵌在元素配置里，或者填一个地址 ----------

const imageInput = ref<HTMLInputElement>()
const INLINE_SRC = 'data:image'

function pickImage() {
  imageInput.value?.click()
}

function onImageFile(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  // base64 以后大约膨胀三分之一：1 MB 的文件刚好在元素配置的上限以内
  if (file.size > 1_048_576) {
    ElMessage.warning('图片请不超过 1 MB；更大的图片请填图片地址')
    return
  }
  const reader = new FileReader()
  reader.onload = () => {
    const dataUrl = String(reader.result || '')
    if (!isInlineImage(dataUrl)) {
      ElMessage.warning('只支持 PNG / JPEG / GIF / WebP')
      return
    }
    // 内嵌图片优先于地址：两个只留一个
    emit('will-change', '更换图片')
    props.item.imageUrl = ''
    props.item.config = { ...props.item.config, src: dataUrl }
  }
  reader.readAsDataURL(file)
}

function setImageUrl(url: string) {
  if (url === (props.item.imageUrl || '') && !props.item.config?.src) return
  emit('will-change', '更换图片')
  props.item.imageUrl = url
  if (props.item.config?.src) {
    const { src: _drop, ...rest } = props.item.config
    props.item.config = rest
  }
}

const usesInlineImage = computed(() => String(props.item.config?.src || '').startsWith(INLINE_SRC))

// ---------- 长表格自动跨页（表格类型的图表元素，存 configJson.autoPaginate） ----------

const isTable = computed(() => props.item.itemType === 'chart' && String(props.item.chartType) === 'table')
const pagination = computed<TablePagination>(() => tablePaginationOf(props.item.config))

function setPagination(next: TablePagination) {
  if (next.enabled === pagination.value.enabled && next.rowHeight === pagination.value.rowHeight) return
  emit('will-change', '修改自动跨页')
  props.item.config = withTablePagination(props.item.config, next)
}

function setRowHeight(value: number | undefined) {
  if (value === undefined || value === null || Number.isNaN(value)) return
  setPagination({ ...pagination.value, rowHeight: value })
}
</script>

<template>
  <div class="item-panel">
    <div class="ip-head">
      <div class="ip-title">
        <span class="ip-type">{{ typeLabel }}</span>
        <span class="ip-name" :title="item.chartName || item.panelName">
          {{ item.itemType === 'chart' ? (item.chartName || `图表 #${item.chartId}`) : item.itemType === 'panel' ? (item.panelName || `面板 #${item.panelId}`) : '' }}
        </span>
      </div>
      <div class="ip-actions">
        <el-button v-if="item.itemType === 'chart'" size="small" @click="emit('pick-chart')">更换图表</el-button>
        <el-button v-if="item.itemType === 'panel'" size="small" @click="emit('pick-panel')">更换面板</el-button>
        <el-button size="small" :icon="CopyDocument" title="复制一份" @click="emit('duplicate')">复制</el-button>
        <el-button size="small" type="danger" plain :icon="Delete" title="删除（Delete 键）" @click="emit('remove')">删除</el-button>
      </div>
    </div>

    <el-form label-width="64px" size="small" @submit.prevent>
      <el-divider content-position="left">位置与尺寸（毫米）</el-divider>
      <div class="ip-grid">
        <el-form-item label="横坐标"><el-input-number v-model="rectX" :min="0" :max="box.width" :step="1" :precision="1" controls-position="right" /></el-form-item>
        <el-form-item label="纵坐标"><el-input-number v-model="rectY" :min="0" :max="box.height" :step="1" :precision="1" controls-position="right" /></el-form-item>
        <el-form-item label="宽度"><el-input-number v-model="rectWidth" :min="MIN_ITEM_WIDTH" :max="box.width" :step="1" :precision="1" controls-position="right" /></el-form-item>
        <el-form-item label="高度"><el-input-number v-model="rectHeight" :min="MIN_ITEM_HEIGHT" :max="box.height" :step="1" :precision="1" controls-position="right" /></el-form-item>
      </div>
      <p class="ip-hint">版心 {{ box.width }} × {{ box.height }} 毫米。方向键微调 1 毫米，按住 Shift 为 5 毫米。</p>

      <el-form-item label="层级">
        <el-button-group>
          <el-button :icon="Top" title="移到最上层" @click="emit('move-layer', 'top')" />
          <el-button title="上移一层" @click="emit('move-layer', 'up')">上移</el-button>
          <el-button title="下移一层" @click="emit('move-layer', 'down')">下移</el-button>
          <el-button :icon="Bottom" title="移到最下层" @click="emit('move-layer', 'bottom')" />
        </el-button-group>
      </el-form-item>

      <template v-if="item.itemType === 'chart' || item.itemType === 'panel'">
        <el-divider content-position="left">筛选绑定</el-divider>
        <template v-if="filterRoles.length === 0">
          <p class="ip-hint">这份报表还没有筛选器。在工具栏"筛选器"里添加后，这里的图表会跟着筛选。</p>
        </template>
        <el-form-item v-for="fr in filterRoles" :key="fr.id" :label="fr.label">
          <el-select
            v-if="item.itemType === 'chart'"
            :model-value="bindings[fr.id] || ''"
            placeholder="自动（按数据集参数映射）"
            clearable
            filterable
            allow-create
            default-first-option
            :loading="fieldsLoading"
            @update:model-value="(v: string) => setBinding(fr.id, v)"
          >
            <el-option v-for="f in fields" :key="f.fieldName" :label="f.fieldAlias || f.fieldName" :value="f.fieldName" />
          </el-select>
          <el-input
            v-else
            :model-value="bindings[fr.id] || ''"
            placeholder="自动：面板里每张图按自己数据集的参数映射匹配"
            clearable
            @update:model-value="(v: string) => setBinding(fr.id, v)"
          />
        </el-form-item>
        <p v-if="item.itemType === 'panel' && filterRoles.length" class="ip-hint">面板里各张图的数据集可能不同：填了字段名就对面板里所有图生效，不填则各图按自己的数据集匹配。</p>
        <p v-else-if="filterRoles.length" class="ip-hint">时间、机构、科室这类标准角色不绑定也能按数据集的参数字段映射自动匹配；绑定后以绑定为准。</p>
      </template>

      <template v-if="isTable">
        <el-divider content-position="left">长表格跨页</el-divider>
        <el-form-item label="自动跨页">
          <el-switch :model-value="pagination.enabled" @update:model-value="(v: string | number | boolean) => setPagination({ ...pagination, enabled: !!v })" />
        </el-form-item>
        <el-form-item v-if="pagination.enabled" label="行高">
          <el-input-number
            :model-value="pagination.rowHeight"
            :min="MIN_TABLE_ROW_HEIGHT"
            :max="MAX_TABLE_ROW_HEIGHT"
            :step="0.5"
            :precision="1"
            controls-position="right"
            style="width: 90px"
            @update:model-value="setRowHeight"
          />
          <span class="ip-unit">毫米</span>
        </el-form-item>
        <p v-if="!pagination.enabled" class="ip-hint">
          行数多的表可以打开：这张表在框里只显示放得下的前几行，其余的行接到后面的续页上，每页重复表头。预览和打印时生效。
        </p>
        <p v-else-if="blocked" class="ip-hint">
          行高太大或者表头行数太多，一页放不下表头加一行数据，没法自动跨页。把行高调小一点。
        </p>
        <p v-else-if="continuationPages" class="ip-hint">
          按当前的数据，预览、打印时这张表后面会续 {{ continuationPages }} 页。行高越小，每页放的行越多。
        </p>
        <p v-else class="ip-hint">当前的数据在框里放得下，不会续页。</p>
      </template>

      <template v-if="item.itemType === 'text'">
        <el-divider content-position="left">内容</el-divider>
        <RichTextEditor :model-value="item.textContent || ''" @update:model-value="setTextContent" />
      </template>

      <template v-if="item.itemType === 'image'">
        <el-divider content-position="left">图片</el-divider>
        <el-form-item label="上传">
          <el-button :icon="Upload" @click="pickImage">{{ usesInlineImage ? '更换图片' : '选择图片' }}</el-button>
          <span class="ip-hint" style="margin-left: 8px">不超过 1 MB，存在报表里</span>
          <input ref="imageInput" type="file" accept="image/png,image/jpeg,image/gif,image/webp" style="display: none" @change="onImageFile" />
        </el-form-item>
        <el-form-item label="地址">
          <el-input :model-value="item.imageUrl || ''" maxlength="500" placeholder="或填图片地址 https://…" clearable @update:model-value="setImageUrl" />
        </el-form-item>
        <el-form-item label="铺放">
          <el-radio-group v-model="item.style.fit">
            <el-radio-button value="contain">等比缩放</el-radio-button>
            <el-radio-button value="cover">裁切铺满</el-radio-button>
          </el-radio-group>
        </el-form-item>
      </template>

      <el-divider content-position="left">样式</el-divider>
      <el-form-item v-if="item.itemType === 'text' || item.itemType === 'chart' || item.itemType === 'panel'" label="字号">
        <el-input-number v-model="item.style.fontSize" :min="6" :max="48" :step="0.5" controls-position="right" style="width: 90px" />
        <span class="ip-unit">磅</span>
      </el-form-item>
      <el-form-item v-if="item.itemType === 'text'" label="文字颜色">
        <el-color-picker :model-value="item.style.color || null" @change="(v: string | null) => item.style.color = v || '#303133'" />
        <el-radio-group v-model="item.style.align" style="margin-left: 12px">
          <el-radio-button value="left">左</el-radio-button>
          <el-radio-button value="center">中</el-radio-button>
          <el-radio-button value="right">右</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <el-form-item v-if="item.itemType === 'text'" label="行距">
        <el-input-number v-model="item.style.lineHeight" :min="1" :max="3" :step="0.1" controls-position="right" style="width: 90px" />
        <span class="ip-unit">倍</span>
      </el-form-item>
      <el-form-item label="边框">
        <el-input-number v-model="item.style.borderWidth" :min="0" :max="6" :step="0.5" :precision="1" controls-position="right" style="width: 90px" />
        <span class="ip-unit">磅</span>
        <el-select v-model="item.style.borderStyle" style="width: 84px; margin-left: 8px" :disabled="item.style.borderWidth === 0">
          <el-option label="实线" value="solid" />
          <el-option label="虚线" value="dashed" />
          <el-option label="点线" value="dotted" />
        </el-select>
        <el-color-picker v-model="item.style.borderColor" :disabled="item.style.borderWidth === 0" style="margin-left: 8px" />
      </el-form-item>
      <el-form-item label="圆角">
        <el-input-number v-model="item.style.radius" :min="0" :max="30" :step="1" :precision="1" controls-position="right" style="width: 90px" />
        <span class="ip-unit">毫米</span>
        <span class="ip-unit" style="margin-left: 12px">内边距</span>
        <el-input-number v-model="item.style.padding" :min="0" :max="20" :step="0.5" :precision="1" controls-position="right" style="width: 90px; margin-left: 6px" />
        <span class="ip-unit">毫米</span>
      </el-form-item>
      <el-form-item label="背景色">
        <el-color-picker :model-value="item.style.background || null" @change="(v: string | null) => item.style.background = v || ''" />
        <el-button v-if="item.style.background" link type="info" style="margin-left: 8px" @click="item.style.background = ''">透明</el-button>
      </el-form-item>
    </el-form>
  </div>
</template>

<style scoped>
.item-panel { padding: 12px; }
.ip-head { display: flex; flex-direction: column; gap: 8px; margin-bottom: 8px; }
.ip-title { display: flex; align-items: baseline; gap: 8px; min-width: 0; }
.ip-type { flex-shrink: 0; padding: 1px 6px; border-radius: 3px; background: #ecf5ff; color: #409eff; font-size: 12px; }
.ip-name { font-size: 14px; font-weight: 600; color: #303133; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ip-actions { display: flex; flex-wrap: wrap; gap: 6px; }
.ip-actions .el-button { margin-left: 0; }
.ip-grid { display: grid; grid-template-columns: 1fr 1fr; column-gap: 8px; }
.ip-grid :deep(.el-form-item) { margin-bottom: 8px; }
.ip-grid :deep(.el-input-number) { width: 100%; }
.ip-hint { margin: 0 0 8px; font-size: 12px; color: #909399; line-height: 1.5; }
.ip-unit { margin-left: 6px; font-size: 12px; color: #909399; }
.item-panel :deep(.el-divider--horizontal) { margin: 14px 0 12px; }
.item-panel :deep(.el-divider__text) { font-size: 12px; color: #909399; }
</style>
