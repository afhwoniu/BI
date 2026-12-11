<script setup lang="ts">
import { ref, reactive, computed } from 'vue'
import { useRouter, useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import { useUserStore } from '@/stores/user'
import { safeRedirect } from '@/utils/redirect'
import { landingPath } from '@/utils/entry'

const router = useRouter()
const route = useRoute()
const userStore = useUserStore()

const loading = ref(false)
const form = reactive({
  username: '',
  password: ''
})

/** 登录后去的地址：带了的回到原页面（只认站内地址）；没带的按角色决定去门户还是工作台（utils/entry）。
 *  这个计算属性在登录成功后才取值：那时权限已写进 store，按角色判断才是准的 */
const redirectTarget = computed<string>(() =>
  safeRedirect(route.query.redirect) || landingPath()
)

async function handleLogin() {
  if (!form.username || !form.password) {
    ElMessage.warning('请输入用户名和密码')
    return
  }
  loading.value = true
  try {
    const success = await userStore.login(form.username, form.password)
    if (success) {
      ElMessage.success('登录成功')
      // replace 掉登录页历史：登录后点"返回"不会退回登录页再被弹回原页面
      router.replace(redirectTarget.value)
    } else {
      ElMessage.error('用户名或密码错误')
    }
  } catch (e) {
    ElMessage.error('登录失败')
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="login-container">
    <div class="login-box">
      <h2>智能BI可视化平台</h2>
      <el-form :model="form" @submit.prevent="handleLogin">
        <el-form-item>
          <el-input v-model="form.username" placeholder="用户名" prefix-icon="User" size="large" autocomplete="username" />
        </el-form-item>
        <el-form-item>
          <el-input v-model="form.password" type="password" placeholder="密码" prefix-icon="Lock" size="large" show-password autocomplete="current-password" />
        </el-form-item>
        <el-form-item>
          <el-button type="primary" :loading="loading" size="large" style="width: 100%" native-type="submit">
            登 录
          </el-button>
        </el-form-item>
      </el-form>
    </div>
  </div>
</template>

<style scoped lang="scss">
.login-container {
  min-height: 100%; display: flex; align-items: center; justify-content: center;
  padding: 16px;
  background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
}
// 宽度随屏幕收：手机（360–430 宽）上不再撑出横向滚动条
.login-box {
  width: min(400px, 100%); padding: 40px; background: #fff; border-radius: 8px; box-shadow: 0 4px 20px rgba(0,0,0,0.15);
  h2 { text-align: center; margin-bottom: 30px; color: #333; font-size: 22px; }
}
@media (max-width: 480px) {
  .login-box {
    padding: 28px 20px;
    h2 { font-size: 18px; margin-bottom: 22px; }
  }
}
</style>
