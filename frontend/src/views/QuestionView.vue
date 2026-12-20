<template>
  <div class="question-view">
    <div class="card">
      <div class="card-header">
        <span>题目管理</span>
      </div>
      <div class="card-body">
        <div class="form-row">
          <div class="form-group">
            <label>学科</label>
            <div class="select-wrap input-narrow">
              <select v-model.number="searchForm.subject">
                <option v-for="s in subjectOptions" :key="s.value" :value="s.value">{{ s.label }}</option>
              </select>
            </div>
          </div>
          <div class="form-group">
            <label>年级</label>
            <div class="select-wrap input-narrow">
              <select v-model.number="searchForm.grade">
                <option v-for="g in 12" :key="g" :value="g">{{ g }}年级</option>
              </select>
            </div>
          </div>
          <div class="form-group">
            <label>难度</label>
            <div class="select-wrap input-narrow">
              <select v-model="searchForm.level">
                <option :value="undefined">全部</option>
                <option v-for="l in levelOptions" :key="l.value" :value="l.value">{{ l.label }}</option>
              </select>
            </div>
          </div>
          <div class="form-group">
            <label>题型</label>
            <div class="select-wrap input-narrow">
              <select v-model="searchForm.type">
                <option :value="undefined">全部</option>
                <option v-for="t in typeOptions" :key="t.value" :value="t.value">{{ t.label }}</option>
              </select>
            </div>
          </div>
          <div class="form-group">
            <label>关键字</label>
            <div class="input-wrap input-wide">
              <input v-model="searchForm.keyword" placeholder="题干关键字" />
            </div>
          </div>
          <div class="form-group">
            <label>标签</label>
            <div class="input-wrap input-wide">
              <input v-model="searchForm.tagId" placeholder="Tag UUID" />
            </div>
          </div>
          <div class="form-group">
            <button class="btn btn-primary" @click="firstPage">搜索</button>
            <button class="btn btn-secondary btn-gap" @click="resetSearch">重置</button>
          </div>
        </div>

        <div class="table-scroll">
          <div v-if="loading" class="loading-spinner">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M21 12a9 9 0 1 1-6.219-8.56" />
            </svg>
            <span>加载中...</span>
          </div>
          <table v-else class="data-table">
            <thead>
              <tr>
                <th style="width: 200px">ID</th>
                <th style="width: 70px">学科</th>
                <th style="width: 70px">年级</th>
                <th style="width: 70px">难度</th>
                <th style="width: 70px">题型</th>
                <th>题干</th>
                <th style="width: 170px">创建时间</th>
                <th style="width: 150px">操作</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="row in list" :key="row.id">
                <td><span class="id-cell text-ellipsis" :title="row.id">{{ row.id }}</span></td>
                <td>{{ subjectLabel(row.subject) }}</td>
                <td>{{ row.grade }}</td>
                <td>{{ row.level }}</td>
                <td>{{ row.type }}</td>
                <td class="text-ellipsis" :title="row.content">{{ row.content || '(空)' }}</td>
                <td class="text-muted-sm">{{ row.createdAt }}</td>
                <td>
                  <div class="table-actions">
                    <button class="btn btn-secondary btn-small" @click="viewDetail(row)">查看</button>
                    <button class="btn btn-danger btn-small" @click="askDelete(row)">删除</button>
                  </div>
                </td>
              </tr>
              <tr v-if="!loading && list.length === 0">
                <td colspan="8">
                  <div class="empty-state">
                    <div class="empty-state-text">暂无数据</div>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>

        <PaginationBar
          v-model:size="searchForm.size"
          :total="total"
          :page="searchForm.page"
          :total-pages="totalPages"
          :display-pages="displayPages"
          @resize="firstPage"
          @navigate="goPage"
        />
      </div>
    </div>

    <!-- Details dialog -->
    <div v-if="detailVisible" class="modal-overlay" @click.self="detailVisible = false">
      <div class="modal modal-lg">
        <div class="modal-header">
          <span class="modal-title">题目详情</span>
          <button class="modal-close" @click="detailVisible = false">×</button>
        </div>
        <div class="modal-body">
          <div v-if="detail">
            <div class="detail-field">
              <div class="detail-label">ID</div>
              <div class="detail-value id-cell">{{ detail.id }}</div>
            </div>
            <div class="detail-field">
              <div class="detail-label">学科 / 年级</div>
              <div class="detail-value">{{ subjectLabel(detail.subject) }} / {{ detail.grade }}</div>
            </div>
            <div class="detail-field">
              <div class="detail-label">难度 / 题型</div>
              <div class="detail-value">{{ detail.level }} / {{ detail.type }}</div>
            </div>
            <div class="detail-field">
              <label>作答留白（毫米） <input type="number" min="0" step="any" v-model.number="spacing" /></label>
              <button :disabled="savingSpace || typeof spacing !== 'number' || spacing < 0" @click="saveSpace(false)">保存留白</button>
              <button :disabled="savingSpace" @click="saveSpace(true)">恢复题型默认值</button>
            </div>
            <div v-if="detail.pictures?.length" class="detail-field">
              <div class="detail-label">配图打印宽度（毫米）</div>
              <div class="picture-widths">
                <label v-for="(picture, i) in detail.pictures" :key="picture.key">
                  <img :src="picture.path" alt="" referrerpolicy="no-referrer" />
                  图 {{ i + 1 }}
                  <input type="number" min="1" max="182" step="any" v-model.number="widths[i]"
                    :disabled="savingWidths" :aria-label="'图 ' + (i + 1) + ' 打印宽度毫米'" />
                </label>
              </div>
              <button class="btn btn-secondary" :disabled="savingWidths || !widthsValid" @click="saveWidths">
                保存打印宽度
              </button>
              <span class="width-note">1–182 毫米，高度等比缩放</span>
            </div>
            <div class="detail-field">
              <div class="detail-label">题干</div>
              <QuestionText v-if="detail.contentFormat === 'rich'" :text="detail.content"
                :pictures="detail.picturePaths" image-label="题干插图" />
              <pre v-else class="content-pre">{{ detail.content || '(空)' }}</pre>
            </div>
            <div v-if="detail.options?.length" class="detail-field">
              <div class="detail-label">选项</div>
              <ol type="A" class="question-options">
                <li v-for="(option, index) in detail.options" :key="index">
                  <QuestionText :text="option" :pictures="detail.picturePaths" image-label="选项插图" />
                </li>
              </ol>
            </div>
            <div v-if="detail.sources?.length" class="detail-field">
              <div class="detail-label">出处</div>
              <ul><li v-for="(source, index) in detail.sources" :key="index">{{ source }}</li></ul>
            </div>
            <div class="detail-field">
              <div class="detail-label">正确答案</div>
              <pre class="content-pre">{{ detail.correctAnswer || '(空)' }}</pre>
            </div>
            <div class="detail-field">
              <div class="detail-label">解析</div>
              <pre class="content-pre">{{ detail.analysis || '(空)' }}</pre>
            </div>
            <div v-if="otherPictures.length > 0" class="detail-field">
              <div class="detail-label">图片</div>
              <div class="image-grid">
                <img
                  v-for="(url, idx) in otherPictures"
                  :key="idx"
                  :src="url"
                  alt="题目图片"
                  @click="openImage(url)"
                />
              </div>
            </div>
          </div>
          <div v-else class="loading-spinner">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M21 12a9 9 0 1 1-6.219-8.56" />
            </svg>
            <span>加载中...</span>
          </div>
        </div>
        <div class="modal-footer">
          <button class="btn btn-secondary" @click="detailVisible = false">关闭</button>
        </div>
      </div>
    </div>

    <!-- Delete confirmation dialog -->
    <div v-if="deleteTarget" class="modal-overlay" @click.self="deleteTarget = null">
      <div class="modal">
        <div class="modal-header">
          <span class="modal-title">确认删除</span>
          <button class="modal-close" @click="deleteTarget = null">×</button>
        </div>
        <div class="modal-body">
          <div class="detail-value">确定删除题目 <span class="id-cell">{{ deleteTarget.id }}</span> 吗？此操作不可恢复。</div>
        </div>
        <div class="modal-footer">
          <button class="btn btn-secondary" :disabled="deleting" @click="deleteTarget = null">取消</button>
          <button class="btn btn-danger" :disabled="deleting" @click="confirmDelete">
            <svg v-if="deleting" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" class="spinner">
              <path d="M21 12a9 9 0 1 1-6.219-8.56" />
            </svg>
            确认删除
          </button>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, ref, reactive, onMounted } from 'vue'
import QuestionText from '../components/QuestionText.vue'
import { questionSegments } from '../utils/questionText'
import { questionApi } from '../services/questionApi'
import { getApiErrorMessage } from '../components/ApiErrorHandler'
import PaginationBar from '../components/PaginationBar.vue'
import { usePagination } from '../utils/pagination'
import { showToast } from '../utils/toast'
import type { Question } from '../types'

const subjectOptions = [
  { value: 1, label: '语文' },
  { value: 2, label: '数学' },
  { value: 3, label: '英语' },
  { value: 4, label: '物理' },
  { value: 5, label: '化学' },
  { value: 6, label: '生物' },
  { value: 7, label: '历史' },
  { value: 8, label: '地理' },
  { value: 9, label: '政治' },
]

const levelOptions = [
  { value: 1, label: '1-简单' },
  { value: 2, label: '2-中等' },
  { value: 3, label: '3-困难' },
]

const typeOptions = [
  { value: 1, label: '1-单选' },
  { value: 2, label: '2-多选' },
  { value: 3, label: '3-判断' },
  { value: 4, label: '4-填空' },
  { value: 5, label: '5-问答' },
  { value: 6, label: '6-计算' },
]

function subjectLabel(value: number): string {
  return subjectOptions.find((s) => s.value === value)?.label ?? String(value)
}

const list = ref<Question[]>([])
const total = ref(0)
const loading = ref(false)
const detailVisible = ref(false)
const detail = ref<Question | null>(null)
const otherPictures = computed(() => {
  const question = detail.value
  if (!question) return []
  const texts = [...(question.options ?? [])]
  if (question.contentFormat === 'rich') texts.push(question.content)
  const used = new Set<number>()
  for (const text of texts) {
    for (const part of questionSegments(text)) {
      if (part.kind === 'image') used.add(part.index)
    }
  }
  return question.picturePaths.filter((_, index) => !used.has(index))
})
const deleteTarget = ref<Question | null>(null)
const deleting = ref(false)

const searchForm = reactive({
  subject: 1,
  grade: 7,
  level: undefined as number | undefined,
  type: undefined as number | undefined,
  keyword: '',
  tagId: '',
  page: 1,
  size: 10,
})

const { totalPages, displayPages, firstPage, goPage } = usePagination(searchForm, total, loadList)

async function loadList() {
  if (!searchForm.subject || !searchForm.grade) {
    showToast('请填写学科和年级', 'warning')
    return
  }
  loading.value = true
  try {
    const result = await questionApi.search({
      subject: searchForm.subject,
      grade: searchForm.grade,
      level: searchForm.level,
      type: searchForm.type,
      keyword: searchForm.keyword || undefined,
      tagId: searchForm.tagId || undefined,
      page: searchForm.page,
      size: searchForm.size,
    })
    list.value = result.data
    total.value = result.total
  } catch (e) {
    showToast(getApiErrorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}

function resetSearch() {
  searchForm.level = undefined
  searchForm.type = undefined
  searchForm.keyword = ''
  searchForm.tagId = ''
  firstPage()
}

const widths = ref<number[]>([])
const savingWidths = ref(false)
const widthsValid = computed(() => widths.value.every(n => Number.isFinite(n) && n >= 1 && n <= 182))
async function saveWidths() {
  const row = detail.value
  if (!row || savingWidths.value || !widthsValid.value) return
  savingWidths.value = true
  const edits = row.pictures.map(({ key }, i) => ({ key, printWidthMm: widths.value[i]! }))
  try {
    await questionApi.setPictureWidths(row.id, edits)
    row.pictures.forEach((picture, i) => { picture.printWidthMm = edits[i]!.printWidthMm })
    showToast('配图打印宽度已保存', 'success')
  } catch (e) {
    showToast(getApiErrorMessage(e), 'error')
  } finally {
    savingWidths.value = false
  }
}

const spacing = ref(0)
const savingSpace = ref(false)
async function saveSpace(reset: boolean) {
  const row = detail.value
  if (!row || savingSpace.value) return
  savingSpace.value = true
  try {
    const value = await questionApi.setSpacing(row.id, reset ? null : spacing.value)
    if (detail.value === row) spacing.value = row.answerSpaceMm = value
    showToast('留白已保存', 'success')
  } catch (e) {
    showToast(getApiErrorMessage(e), 'error')
  } finally {
    savingSpace.value = false
  }
}

async function viewDetail(row: Question) {
  detail.value = null
  detailVisible.value = true
  try {
    detail.value = await questionApi.getById(row.id)
    spacing.value = detail.value.answerSpaceMm
    widths.value = (detail.value.pictures ?? []).map(p => p.printWidthMm)
  } catch (e) {
    showToast(getApiErrorMessage(e), 'error')
    detailVisible.value = false
  }
}

function openImage(url: string) {
  window.open(url, '_blank')
}

function askDelete(row: Question) {
  deleteTarget.value = row
}

async function confirmDelete() {
  if (!deleteTarget.value) return
  deleting.value = true
  try {
    await questionApi.delete(deleteTarget.value.id)
    showToast('删除成功', 'success')
    deleteTarget.value = null
    loadList()
  } catch (e) {
    showToast(getApiErrorMessage(e), 'error')
  } finally {
    deleting.value = false
  }
}

onMounted(loadList)
</script>

<style scoped>
.picture-widths { display: flex; flex-wrap: wrap; gap: 12px; margin-bottom: 10px; }
.picture-widths label { display: flex; align-items: center; gap: 8px; }
.picture-widths img { width: 64px; height: 48px; object-fit: contain; }
.picture-widths input { width: 76px; padding: 5px; }
.width-note { margin-left: 8px; font-size: 12px; }
.question-view {
  max-width: 1400px;
}
</style>
