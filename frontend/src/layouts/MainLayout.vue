<script setup lang="ts">
import { ref, computed } from 'vue'
import { useRouter, useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Document } from '@element-plus/icons-vue'
import { useUserStore } from '@/stores/user'
import { updateProfile, changeMyPassword } from '@/api/auth'
import DevNotesDialog from '@/components/DevNotesDialog.vue'

const router = useRouter()
const route = useRoute()
const userStore = useUserStore()

const isCollapse = ref(false)
const showDevNotes = ref(false) // 开发说明弹窗

/** permission：显示这个菜单需要的功能权限码（不写 = 登录即可见） */
const menuItems = [
  { path: '/dashboard', title: '工作台', icon: 'HomeFilled' },
  { path: '/datasource', title: '数据源管理', icon: 'Connection', permission: 'datasource.view' },
  { path: '/dataset', title: '数据集管理', icon: 'Grid', permission: 'dataset.view' },
  { path: '/chart', title: '图表管理', icon: 'PieChart', permission: 'chart.view' },
  { path: '/panel', title: '分析面板', icon: 'DataBoard', permission: 'panel.view' },
  { path: '/report', title: '报表管理', icon: 'Document', permission: 'report.view' },
  { path: '/ai-analysis', title: '智能分析', icon: 'ChatDotRound', permission: 'ai.use' },
  { path: '/kpi', title: '指标知识库', icon: 'Collection', permission: 'kpi.view' },
  { path: '/alert/rules', title: '预警规则', icon: 'Bell', permission: 'alert.manage' },
  { path: '/alert/events', title: '预警事件', icon: 'Warning', permission: 'alert.view' },
  { path: '/knowledge', title: '文档知识库', icon: 'Folder', permission: 'knowledge.view' },
  { path: '/admin/knowledge-test', title: '知识库检索', icon: 'Aim', permission: 'knowledge.view' },
  { path: '/admin/menu', title: '菜单管理', icon: 'Menu', permission: 'menu.manage' },
  { path: '/admin/publish', title: '发布管理', icon: 'Share', permission: 'publish.view' },
  { path: '/admin/users', title: '用户管理', icon: 'User', permission: 'user.manage' },
  { path: '/admin/roles', title: '角色管理', icon: 'Avatar', permission: 'user.manage' },
  { path: '/admin/orgs', title: '组织机构', icon: 'OfficeBuilding', permission: 'org.manage' },
  { path: '/system-config', title: '系统配置', icon: 'Setting', permission: 'system.manage' }
]

// 侧边栏按当前账号的功能权限显示
const visibleMenuItems = computed(() => menuItems.filter(item => !item.permission || userStore.can(item.permission)))

const activeMenu = computed(() => {
  // 设计器页（/chart/design/3）保持所属菜单高亮
  const designMatch = route.path.match(/^\/(chart|panel|report)\/(design|preview)\//)
  return designMatch ? `/${designMatch[1]}` : route.path
})

// ---------- 个人资料 / 修改密码 ----------
const profileVisible = ref(false)
const profileSaving = ref(false)
const profileForm = ref({ realName: '', email: '', phone: '' })

const passwordVisible = ref(false)
const passwordSaving = ref(false)
const passwordForm = ref({ oldPassword: '', newPassword: '', confirm: '' })

function handleCommand(command: string) {
  if (command === 'logout') {
    userStore.logout()
    router.push('/login')
  } else if (command === 'profile') {
    profileForm.value = { realName: userStore.realName, email: userStore.email, phone: userStore.phone }
    profileVisible.value = true
  } else if (command === 'password') {
    passwordForm.value = { oldPassword: '', newPassword: '', confirm: '' }
    passwordVisible.value = true
  }
}

async function saveProfile() {
  profileSaving.value = true
  try {
    const res = await updateProfile(profileForm.value)
    if (res.code === 0) {
      ElMessage.success(res.message || '资料已更新')
      profileVisible.value = false
      await userStore.fetchUserInfo()
    } else {
      ElMessage.error(res.message || '保存失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    profileSaving.value = false
  }
}

async function savePassword() {
  const { oldPassword, newPassword, confirm } = passwordForm.value
  if (!oldPassword || !newPassword) {
    ElMessage.warning('请填写原密码和新密码')
    return
  }
  if (newPassword !== confirm) {
    ElMessage.warning('两次输入的新密码不一致')
    return
  }
  passwordSaving.value = true
  try {
    const res = await changeMyPassword(oldPassword, newPassword)
    if (res.code === 0) {
      ElMessage.success(res.message || '密码修改成功')
      passwordVisible.value = false
    } else {
      ElMessage.error(res.message || '修改失败')
    }
  } catch (e) {
    console.error(e)
  } finally {
    passwordSaving.value = false
  }
}
</script>

<template>
  <el-container class="layout-container">
    <!-- 侧边栏 -->
    <el-aside :width="isCollapse ? '64px' : '220px'" class="sidebar">
      <div class="logo">
        <span v-if="!isCollapse">智能BI平台</span>
        <span v-else>BI</span>
      </div>
      <el-menu
        :default-active="activeMenu"
        :collapse="isCollapse"
        router
        background-color="#304156"
        text-color="#bfcbd9"
        active-text-color="#409eff"
      >
        <el-menu-item v-for="item in visibleMenuItems" :key="item.path" :index="item.path">
          <el-icon><component :is="item.icon" /></el-icon>
          <template #title>{{ item.title }}</template>
        </el-menu-item>
      </el-menu>
    </el-aside>

    <!-- 主内容区 -->
    <el-container>
      <el-header class="header">
        <el-icon class="collapse-btn" @click="isCollapse = !isCollapse">
          <component :is="isCollapse ? 'Expand' : 'Fold'" />
        </el-icon>
        <div class="header-right">
          <!-- 开发说明按钮（开发/运维用的说明，保存需要系统管理权限） -->
          <el-tooltip v-if="userStore.can('system.manage')" content="开发说明" placement="bottom">
            <el-button
              class="dev-notes-btn"
              :icon="Document"
              circle
              @click="showDevNotes = true"
            />
          </el-tooltip>

          <el-dropdown @command="handleCommand">
            <span class="user-info">
              <el-avatar :size="32" :src="userStore.avatar || undefined">
                {{ userStore.realName?.charAt(0) || userStore.username?.charAt(0) || 'U' }}
              </el-avatar>
              <span class="username">{{ userStore.realName || userStore.username }}</span>
            </span>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item command="profile">个人资料</el-dropdown-item>
                <el-dropdown-item command="password">修改密码</el-dropdown-item>
                <el-dropdown-item command="logout" divided>退出登录</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
        </div>
      </el-header>
      <el-main class="main-content">
        <router-view />
      </el-main>
    </el-container>
  </el-container>

  <!-- 开发说明弹窗 -->
  <DevNotesDialog v-model="showDevNotes" />

  <el-dialog v-model="profileVisible" title="个人资料" width="420px">
    <el-form :model="profileForm" label-width="80px">
      <el-form-item label="用户名">
        <el-input :model-value="userStore.username" disabled />
      </el-form-item>
      <el-form-item label="姓名">
        <el-input v-model="profileForm.realName" maxlength="32" placeholder="姓名" />
      </el-form-item>
      <el-form-item label="邮箱">
        <el-input v-model="profileForm.email" maxlength="100" placeholder="邮箱" />
      </el-form-item>
      <el-form-item label="电话">
        <el-input v-model="profileForm.phone" maxlength="30" placeholder="电话" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button @click="profileVisible = false">取消</el-button>
      <el-button type="primary" :loading="profileSaving" @click="saveProfile">保存</el-button>
    </template>
  </el-dialog>

  <el-dialog v-model="passwordVisible" title="修改密码" width="420px">
    <el-form :model="passwordForm" label-width="80px">
      <el-form-item label="原密码">
        <el-input v-model="passwordForm.oldPassword" type="password" show-password />
      </el-form-item>
      <el-form-item label="新密码">
        <el-input v-model="passwordForm.newPassword" type="password" show-password placeholder="至少 6 位，不能是常见弱口令" />
      </el-form-item>
      <el-form-item label="确认新密码">
        <el-input v-model="passwordForm.confirm" type="password" show-password @keyup.enter="savePassword" />
      </el-form-item>
    </el-form>
    <template #footer>
      <el-button @click="passwordVisible = false">取消</el-button>
      <el-button type="primary" :loading="passwordSaving" @click="savePassword">确定</el-button>
    </template>
  </el-dialog>
</template>

<style scoped lang="scss">
.layout-container {
  height: 100%;
}
.sidebar {
  background: #304156;
  transition: width 0.3s;
  .logo {
    height: 60px; display: flex; align-items: center; justify-content: center;
    color: #fff; font-size: 18px; font-weight: bold; background: #263445;
  }
  .el-menu { border-right: none; }
}
.header {
  display: flex; align-items: center; justify-content: space-between;
  background: #fff; border-bottom: 1px solid #e6e6e6; padding: 0 20px;
  .collapse-btn { font-size: 20px; cursor: pointer; }
  .header-right { display: flex; align-items: center; gap: 16px; }
  .dev-notes-btn { margin-right: 8px; }
  .user-info { display: flex; align-items: center; cursor: pointer; }
  .username { margin-left: 8px; }
}
.main-content { background: #f5f7fa; padding: 20px; }
</style>
