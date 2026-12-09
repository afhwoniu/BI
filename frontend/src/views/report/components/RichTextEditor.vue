<script setup lang="ts">
/**
 * 报表文字元素的编辑器：一行工具栏 + 可编辑区，可切换到 HTML 源码。
 * 输出的标签和样式都在后端白名单里：粗体、斜体、下划线、删除线、颜色、对齐、列表用 execCommand 的 styleWithCSS 模式，
 * 生成的是 <b>/<i>/<u>/<span style="...">，不带 class、id 和定位样式；字号是指定磅数的 span。
 * 内容变化时先按白名单清洗再交给外面，预览和存库的都是清洗后的。
 */
import { nextTick, onMounted, ref, watch } from 'vue'
import { Delete } from '@element-plus/icons-vue'
import { safeHtml } from '@/utils/safeHtml'

const props = defineProps<{ modelValue?: string }>()
const emit = defineEmits<{ (e: 'update:modelValue', value: string): void }>()

const editorRef = ref<HTMLDivElement>()
const sourceMode = ref(false)
const source = ref('')

const FONT_SIZES = ['9', '10.5', '12', '14', '18', '22', '26']
const ALIGNMENTS = [
  { label: '左', value: 'justifyLeft', title: '左对齐' },
  { label: '中', value: 'justifyCenter', title: '居中' },
  { label: '右', value: 'justifyRight', title: '右对齐' }
]

/** 编辑区里有没有实际内容（空段落、只剩 <br> 的当作空） */
function editorContent(): string {
  const el = editorRef.value
  if (!el) return ''
  const hasContent = !!el.textContent?.trim() || el.querySelectorAll('img').length > 0
  return hasContent ? safeHtml(el.innerHTML) : ''
}

function run(command: string, value?: string) {
  if (sourceMode.value) return
  editorRef.value?.focus()
  // 样式用 style 属性表达（默认的 <font>、<strike> 不在白名单里）
  document.execCommand('styleWithCSS', false, 'true')
  document.execCommand(command, false, value)
  syncFromEditor()
}

/** 字号：把选中的文字包进一个带 font-size 的 span（execCommand 的 fontSize 只认 1–7 档） */
function setFontSize(size: string) {
  if (sourceMode.value) return
  editorRef.value?.focus()
  const selection = document.getSelection()
  if (selection?.rangeCount && !selection.getRangeAt(0).collapsed) {
    try {
      const span = document.createElement('span')
      span.style.fontSize = `${size}pt`
      selection.getRangeAt(0).surroundContents(span)
      syncFromEditor()
      return
    } catch {
      // 选区跨了半个节点：退回整段设置字号
    }
  }
  run('fontSize', '7')
  // 把刚加上的 xx-large 换成指定的磅数
  editorRef.value?.querySelectorAll<HTMLElement>('span[style*="xx-large"]').forEach(el => { el.style.fontSize = `${size}pt` })
  syncFromEditor()
}

/** 插入表格不走 execCommand（它生成的表格带无边框等属性）：直接插入一段干净的 HTML */
function insertTable() {
  if (sourceMode.value) return
  editorRef.value?.focus()
  let rows = ''
  for (let r = 0; r < 3; r++) rows += `<tr>${'<td> </td>'.repeat(3)}</tr>`
  document.execCommand('insertHTML', false, `<table style="width: 100%"><tbody>${rows}</tbody></table><p> </p>`)
  syncFromEditor()
}

/** 当前选区的状态：工具栏按钮高亮用 */
const state = ref({ bold: false, italic: false, underline: false, strikeThrough: false, justifyCenter: false, justifyRight: false })

function readState() {
  const q = (c: string) => document.queryCommandState(c)
  state.value = {
    bold: q('bold'), italic: q('italic'), underline: q('underline'), strikeThrough: q('strikeThrough'),
    justifyCenter: q('justifyCenter'), justifyRight: q('justifyRight')
  }
}

function syncFromEditor() {
  emit('update:modelValue', editorContent())
  readState()
}

// ---------- 源码模式 ----------

function toggleSource() {
  if (sourceMode.value) applySource()
  else {
    source.value = props.modelValue || ''
    sourceMode.value = true
  }
}

function applySource() {
  const html = safeHtml(source.value)
  sourceMode.value = false
  emit('update:modelValue', html)
  nextTick(() => { if (editorRef.value) editorRef.value.innerHTML = html })
}

// 外部换了内容（载入报表、换了选中的元素）：编辑区跟着换。
// 自己刚发出去的不重设，否则光标会跳
watch(() => props.modelValue, (value) => {
  if (sourceMode.value) return
  if (editorRef.value && editorContent() !== (value || '')) editorRef.value.innerHTML = value || ''
})

onMounted(() => {
  if (editorRef.value) editorRef.value.innerHTML = props.modelValue || ''
  readState()
})
</script>

<template>
  <div class="rich-editor">
    <div class="re-toolbar">
      <el-button-group size="small">
        <el-button size="small" :disabled="sourceMode" :class="{ 'is-active': state.bold }" title="粗体" @mousedown.prevent @click="run('bold')"><b>B</b></el-button>
        <el-button size="small" :disabled="sourceMode" :class="{ 'is-active': state.italic }" title="斜体" @mousedown.prevent @click="run('italic')"><i>I</i></el-button>
        <el-button size="small" :disabled="sourceMode" :class="{ 'is-active': state.underline }" title="下划线" @mousedown.prevent @click="run('underline')"><u>U</u></el-button>
        <el-button size="small" :disabled="sourceMode" :class="{ 'is-active': state.strikeThrough }" title="删除线" @mousedown.prevent @click="run('strikeThrough')"><s>S</s></el-button>
      </el-button-group>
      <el-color-picker
        size="small"
        :disabled="sourceMode"
        color-format="hex"
        title="文字颜色"
        @change="(c: string | null) => c && run('foreColor', c)"
      />
      <el-select size="small" :disabled="sourceMode" placeholder="字号" style="width: 80px" @change="(v: string) => setFontSize(v)">
        <el-option v-for="s in FONT_SIZES" :key="s" :label="`${s} 磅`" :value="s" />
      </el-select>
      <el-button-group size="small">
        <el-button v-for="a in ALIGNMENTS" :key="a.value" size="small" :disabled="sourceMode" :title="a.title" @mousedown.prevent @click="run(a.value)">{{ a.label }}</el-button>
        <el-button size="small" :disabled="sourceMode" title="项目符号列表" @mousedown.prevent @click="run('insertUnorderedList')">• 列表</el-button>
        <el-button size="small" :disabled="sourceMode" title="编号列表" @mousedown.prevent @click="run('insertOrderedList')">1. 列表</el-button>
        <el-button size="small" :disabled="sourceMode" title="插入 3 × 3 的表格" @mousedown.prevent @click="insertTable">表格</el-button>
      </el-button-group>
      <el-button-group size="small">
        <el-button size="small" :disabled="sourceMode" title="撤销" @mousedown.prevent @click="run('undo')">撤销</el-button>
        <el-button size="small" :disabled="sourceMode" title="清除选中文字的样式" @mousedown.prevent @click="run('removeFormat')">清除格式</el-button>
      </el-button-group>
      <el-button
        size="small"
        :type="sourceMode ? 'primary' : 'default'"
        :title="sourceMode ? '回到可视化编辑（先应用源码）' : '直接改 HTML 源码'"
        @click="toggleSource"
      >HTML 源码</el-button>
    </div>

    <textarea v-if="sourceMode" v-model="source" class="re-source" spellcheck="false"></textarea>
    <div
      v-else
      ref="editorRef"
      class="re-editable"
      contenteditable="true"
      spellcheck="false"
      data-placeholder="请输入文字"
      @input="syncFromEditor"
      @keyup="readState"
      @mouseup="readState"
      @focus="readState"
    ></div>
    <div v-if="sourceMode" class="re-hint">
      只保留白名单里的标签和样式（段落、标题、列表、表格、文字外观），保存前服务端还会再清洗一遍。
      <el-button type="primary" size="small" style="margin-left: 8px" @click="applySource">应用</el-button>
    </div>
    <div v-else class="re-hint">
      选中文字后用工具栏设置样式；工具栏的样式只作用于选中的文字，整段的字号、颜色在下面"样式"里设。
      <el-button v-if="modelValue" link type="danger" size="small" :icon="Delete" @click="emit('update:modelValue', '')">清空</el-button>
    </div>
  </div>
</template>

<style scoped>
.rich-editor { display: flex; flex-direction: column; gap: 6px; width: 100%; }
.re-toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.re-toolbar :deep(.el-button) { padding: 5px 8px; }
.re-toolbar :deep(.el-button.is-active) { color: #409eff; background: #ecf5ff; border-color: #b3d8ff; }
.re-editable {
  min-height: 160px;
  max-height: 360px;
  overflow-y: auto;
  padding: 8px 10px;
  border: 1px solid #dcdfe6;
  border-radius: 4px;
  font-size: 12px;
  line-height: 1.6;
  outline: none;
  background: #fff;
}
.re-editable:focus { border-color: #409eff; }
.re-editable:empty::before { content: attr(data-placeholder); color: #c0c4cc; pointer-events: none; }
.re-editable :deep(table) { border-collapse: collapse; margin: 4px 0; }
.re-editable :deep(td), .re-editable :deep(th) { border: 0.5pt solid #909399; padding: 2px 6px; min-width: 24px; }
.re-editable :deep(p) { margin: 0 0 0.4em; }
.re-source {
  min-height: 200px;
  padding: 8px 10px;
  border: 1px solid #dcdfe6;
  border-radius: 4px;
  font-family: Consolas, "Courier New", monospace;
  font-size: 12px;
  line-height: 1.5;
  outline: none;
  resize: vertical;
  background: #fff;
}
.re-hint { font-size: 12px; color: #909399; line-height: 1.5; }
</style>
