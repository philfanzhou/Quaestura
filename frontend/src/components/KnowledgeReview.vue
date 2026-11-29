<template>
  <section class="review-panel" aria-label="知识点修改审核">
    <div class="card-header">
      <strong>知识点修改审核</strong>
      <button class="btn btn-secondary btn-small" :disabled="busy" @click="load(page)">刷新</button>
    </div>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-else-if="loading">正在读取申请…</p>
    <p v-else-if="!items.length">暂无待审核申请</p>
    <article v-for="item in items" :key="item.request.id" class="review-item">
      <h3>{{ item.request.originalName }}</h3>
      <p class="text-muted-sm">
        {{ item.request.submittedBy }} · {{ new Date(item.request.submittedAt).toLocaleString() }} · {{ item.referenceCount }} 道题引用
      </p>
      <p v-if="item.isStale" role="status">{{ item.currentName === null ? '知识点已删除' : '提交后知识点已有改动' }}，此申请已过期。</p>
      <div class="table-scroll">
        <table class="data-table">
          <thead><tr><th>字段</th><th>提交时</th><th>申请修改为</th><th v-if="item.isStale">现在</th></tr></thead>
          <tbody>
            <tr>
              <th>名称</th><td>{{ item.request.originalName }}</td>
              <td :class="{ changed: item.request.originalName !== item.request.proposedName }">{{ item.request.proposedName }}</td>
              <td v-if="item.isStale">{{ item.currentName ?? '—' }}</td>
            </tr>
            <tr>
              <th>描述</th><td>{{ item.request.originalDescription || '（空）' }}</td>
              <td :class="{ changed: item.request.originalDescription !== item.request.proposedDescription }">{{ item.request.proposedDescription || '（空）' }}</td>
              <td v-if="item.isStale">{{ item.currentDescription || '（空）' }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div class="table-actions">
        <button class="btn btn-primary" :disabled="busy" @click="decide(item, true)">{{ item.isStale ? '确认过期' : '通过' }}</button>
        <input v-model="reasons[item.request.id]" aria-label="驳回理由" placeholder="驳回理由" maxlength="1000" />
        <button class="btn btn-danger" :disabled="busy || !reasons[item.request.id]?.trim()" @click="decide(item, false)">驳回</button>
      </div>
    </article>
    <div v-if="page > 1 || hasMore" class="pagination-bar">
      <button class="page-btn" :disabled="busy || page === 1" @click="load(page - 1)">上一页</button>
      <span>第 {{ page }} 页</span>
      <button class="page-btn" :disabled="busy || !hasMore" @click="load(page + 1)">下一页</button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import axios from 'axios'
import { knowledgeApi, type ReviewItem } from '../services/knowledgeApi'
import { getApiErrorMessage } from './ApiErrorHandler'
import { showToast } from '../utils/toast'

const emit = defineEmits<{ reviewed: [] }>()
const items = ref<ReviewItem[]>([])
const reasons = reactive<Record<string, string>>({})
const page = ref(1)
const hasMore = ref(false)
const loading = ref(false)
const deciding = ref(false)
const busy = computed(() => loading.value || deciding.value)
const error = ref('')

async function load(target: number) {
  loading.value = true
  error.value = ''
  try {
    const result = await knowledgeApi.pending(target)
    items.value = result.data
    hasMore.value = result.hasMore
    page.value = target
  } catch (e) {
    items.value = []
    error.value = getApiErrorMessage(e)
  } finally {
    loading.value = false
  }
}

async function decide(item: ReviewItem, approve: boolean) {
  deciding.value = true
  const id = item.request.id
  try {
    if (approve) await knowledgeApi.approve(id)
    else await knowledgeApi.reject(id, reasons[id]!.trim())
    delete reasons[id]
    showToast(approve ? '已通过，知识点已更新' : '已驳回申请', 'success')
    emit('reviewed')
  } catch (e) {
    const code = axios.isAxiosError(e) ? e.response?.data?.quaesturaErrorCode : null
    if (code === 'QUAESTURA_CHANGE_STALE') showToast('申请已过期，当前知识点已保留', 'warning')
    else if (code === 'QUAESTURA_KNOWLEDGE_DUPLICATE') showToast('同学科、同年级已有此名称，请驳回并说明原因', 'warning')
    else showToast(getApiErrorMessage(e), 'error')
  } finally {
    await load(items.value.length === 1 && page.value > 1 ? page.value - 1 : page.value)
    deciding.value = false
  }
}

onMounted(() => load(1))
</script>

<style scoped>
.review-panel { margin-bottom: 2rem; }
.review-item { padding: 1rem 0; border-bottom: 1px solid var(--border-color); }
.review-item h3 { margin: 0; }
.review-item td { white-space: pre-wrap; overflow-wrap: anywhere; }
.changed { font-weight: 700; }
.review-item .table-actions { margin-top: .75rem; flex-wrap: wrap; }
</style>
