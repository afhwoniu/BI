<template>
  <div class="portal-view">
    <!-- 需要密码 -->
    <div v-if="needPassword" class="password-form">
      <el-card style="width: min(400px, 92vw);">
        <template #header>访问验证</template>
        <el-form @submit.prevent="submitPassword">
          <el-form-item label="访问密码">
            <el-input v-model="password" type="password" show-password placeholder="请输入访问密码" />
          </el-form-item>
          <el-form-item>
            <el-button type="primary" native-type="submit" :loading="loading" style="width: 100%">确认</el-button>
          </el-form-item>
        </el-form>
      </el-card>
    </div>

    <!-- 错误信息 -->
    <div v-else-if="errorMsg" class="error-view">
      <el-result icon="error" :title="errorMsg">
        <template #extra>
          <el-button v-if="needLogin" type="primary" @click="goLogin">去登录</el-button>
          <el-button @click="router.push('/portal')">返回门户</el-button>
        </template>
      </el-result>
    </div>

    <!-- 内容渲染统一走 PortalContent（与门户菜单页同一个出口） -->
    <div v-else-if="content" class="content-view">
      <PortalContent
        :key="contentKey"
        mode="token"
        :object-type="content.objectType"
        :token="token"
        :access-password="password"
        :content-data="content"
      />
    </div>

    <!-- 加载中 -->
    <div v-else class="loading-view" v-loading="loading">
      <div style="height: 300px;"></div>
    </div>
  </div>
</template>

<script setup lang="ts">
/**
 * 分享链接页（不带门户菜单框架）：密码验证 + viewByToken 取一次内容，
 * 渲染交给 PortalContent（面板/报表/图表三种内容，与门户菜单页同一个出口）。
 */
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { viewByToken } from '@/api/menu'
import PortalContent from '@/components/portal/PortalContent.vue'

const route = useRoute()
const router = useRouter()
// 取计算值：应用内从一个分享直接切到另一个分享时路由记录不变、只有 token 变化，组件会被复用
const token = computed(() => String(route.params.token || ''))
const contentKey = computed(() => `share-${token.value}-${password.value}`)

const loading = ref(false)
const needPassword = ref(false)
const needLogin = ref(false)
const password = ref('')
const errorMsg = ref('')
const content = ref<any>(null)

onMounted(() => loadContent())

watch(() => route.params.token, () => {
  password.value = ''
  needPassword.value = false
  needLogin.value = false
  content.value = null
  loadContent()
})

async function loadContent() {
  loading.value = true
  errorMsg.value = ''
  needLogin.value = false
  try {
    const res = await viewByToken(token.value, password.value || undefined)
    content.value = res.data
    needPassword.value = false
  } catch (e: any) {
    const status = e.response?.status
    if (e.response?.data?.needPassword) {
      needPassword.value = true
    } else {
      needLogin.value = status === 401
      errorMsg.value = e.response?.data?.message || '加载失败'
    }
  } finally {
    loading.value = false
  }
}

function submitPassword() {
  loadContent()
}

function goLogin() {
  router.push({ name: 'Login', query: { redirect: route.fullPath } })
}
</script>

<style scoped>
.portal-view { min-height: 100vh; background: #f5f7fa; }
.password-form, .error-view, .loading-view { display: flex; align-items: center; justify-content: center; min-height: 100vh; }
.content-view { padding: 20px; }
</style>
