<template>
  <div v-for="item in items" :key="item.id" class="pnav__item">
    <div
      class="pnav__row"
      :class="{ 'pnav__row--active': item.id === activeId }"
      @click="onRow(item)"
    >
      <el-icon v-if="item.icon" class="pnav__icon"><component :is="item.icon" /></el-icon>
      <span v-else class="pnav__dot" />
      <span class="pnav__name" :title="item.name">{{ item.name }}</span>
      <el-icon v-if="item.children?.length" class="pnav__arrow" :class="{ 'pnav__arrow--open': openIds.has(item.id) }">
        <ArrowRight />
      </el-icon>
    </div>
    <!-- 有子菜单：展开后递归渲染下一层（层数不限） -->
    <div v-if="item.children?.length && openIds.has(item.id)" class="pnav__children">
      <PortalNav
        :items="item.children"
        :active-id="activeId"
        :open-ids="openIds"
        @select="(id: number) => emit('select', id)"
        @toggle="(id: number) => emit('toggle', id)"
      />
    </div>
  </div>
</template>

<script setup lang="ts">
/**
 * 门户左侧菜单（递归，层数不限）。
 * 有子菜单的行点了是展开/收起；没有子菜单的行点了交给父级去选中并跳转。
 */
import { ArrowRight } from '@element-plus/icons-vue'
import type { MenuItem } from '@/api/menu'

defineOptions({ name: 'PortalNav' })

defineProps<{
  items: MenuItem[]
  activeId: number
  openIds: Set<number>
}>()

const emit = defineEmits<{
  select: [id: number]
  toggle: [id: number]
}>()

function onRow(item: MenuItem) {
  if (item.children?.length) emit('toggle', item.id)
  else emit('select', item.id)
}
</script>

<style scoped>
.pnav__item { margin: 2px 8px; }
.pnav__row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 10px 12px;
  border-radius: 6px;
  color: #bfcbd9;
  cursor: pointer;
  user-select: none;
}
.pnav__row:hover { background: rgba(255, 255, 255, 0.06); color: #fff; }
.pnav__row--active { background: #1d7dfa; color: #fff; }
.pnav__icon { flex-shrink: 0; font-size: 15px; }
.pnav__dot { width: 5px; height: 5px; border-radius: 50%; background: currentColor; opacity: 0.5; flex-shrink: 0; margin: 0 5px; }
.pnav__name { flex: 1; min-width: 0; font-size: 14px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.pnav__arrow { flex-shrink: 0; font-size: 12px; transition: transform 0.2s; transform: rotate(0deg); }
.pnav__arrow--open { transform: rotate(90deg); }
.pnav__children { margin-left: 14px; border-left: 1px solid rgba(255, 255, 255, 0.1); padding-left: 2px; }
</style>
