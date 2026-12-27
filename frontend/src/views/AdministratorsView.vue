<script setup lang="ts">
import { onMounted, ref } from 'vue'
import http from '../services/httpClient'

interface Roster { revision: string; userIds: string[]; actor: string }
const roster = ref<Roster>()
const candidate = ref('')
const notice = ref('')
const busy = ref(false)
const endpoint = '/admin/administrators'

async function load() {
  busy.value = true
  notice.value = ''
  try {
    roster.value = (await http.get<Roster>(endpoint)).data
  } catch {
    roster.value = undefined
    notice.value = '无法读取名单，请确认当前登录账号有管理权限后重试。'
  } finally { busy.value = false }
}

async function change(userId: string, grant: boolean) {
  if (!roster.value || busy.value || !userId) return
  if (!window.confirm((grant ? '确认授权给 ' : '确认移除 ') + userId + '？')) return
  busy.value = true
  try {
    roster.value = (await http.post<Roster>(endpoint, {
      revision: roster.value.revision, userId, grant,
    })).data
    candidate.value = ''
    notice.value = '名单已保存。新的授权会在下次签发身份时生效。'
  } catch {
    notice.value = '未确认保存结果，请刷新名单，核对用户 ID 和当前授权后重试。'
  } finally { busy.value = false }
}
onMounted(load)
</script>

<template>
  <section class="roster">
    <h2>管理员授权</h2>
    <p>使用 SignaCore 用户 ID 授予题库管理员角色。移除授权后，已签发的会话仍可能有效至过期。</p>
    <button v-if="roster && !roster.userIds.length" :disabled="busy" @click="change(roster.actor, true)">
      将当前账号设为首位管理员
    </button>
    <form v-else @submit.prevent="change(candidate.trim(), true)">
      <input v-model="candidate" aria-label="SignaCore 用户 ID" placeholder="SignaCore 用户 ID" maxlength="256" required />
      <button type="submit" :disabled="!roster || busy || !candidate.trim()">添加管理员</button>
      <button type="button" :disabled="busy" @click="load">刷新</button>
    </form>
    <p role="status">{{ notice }}</p>
    <template v-if="roster">
      <h3>已授权账号（{{ roster.userIds.length }}）</h3>
      <p v-if="roster.userIds.length === 1">最后一位管理员无法移除。</p>
      <ul>
        <li v-for="id in roster.userIds" :key="id">
          <code>{{ id }}</code>
          <button :disabled="busy || roster.userIds.length === 1" @click="change(id, false)">移除</button>
        </li>
      </ul>
    </template>
  </section>
</template>

<style scoped>
.roster { max-width: 48rem; padding: 1.5rem; background: white; border-radius: 12px; }
.roster p { line-height: 1.6; margin: 1rem 0; color: #475569; }
form, li { display: flex; gap: .75rem; align-items: center; flex-wrap: wrap; }
li { justify-content: space-between; border-bottom: 1px solid #e2e8f0; padding: .8rem 0; }
ul { padding: 0; }
input, button { padding: .6rem .9rem; border: 1px solid #cbd5e1; border-radius: 6px; background: white; }
input { flex: 1; min-width: 10rem; }
code { overflow-wrap: anywhere; }
button { cursor: pointer; }
button[type=submit] { background: #1d4ed8; color: white; }
li button { color: #b91c1c; }
button:disabled { opacity: .55; cursor: not-allowed; }
</style>
