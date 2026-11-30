<template>
  <div class="pagination-bar">
    <span class="pagination-info">共 {{ total }} 条</span>
    <select v-model.number="size" class="page-size-select" @change="emit('resize')">
      <option :value="10">10 条/页</option>
      <option :value="20">20 条/页</option>
      <option :value="50">50 条/页</option>
    </select>
    <button class="page-btn" :disabled="page <= 1" @click="emit('navigate', page - 1)">‹</button>
    <template v-for="p in displayPages" :key="p">
      <span v-if="p < 0" class="page-ellipsis">…</span>
      <button v-else class="page-btn" :class="{ active: p === page }" @click="emit('navigate', p)">{{ p }}</button>
    </template>
    <button class="page-btn" :disabled="page >= totalPages" @click="emit('navigate', page + 1)">›</button>
  </div>
</template>

<script setup lang="ts">
defineProps<{
  total: number
  page: number
  totalPages: number
  displayPages: number[]
}>()
const size = defineModel<number>('size', { required: true })
const emit = defineEmits<{
  resize: []
  navigate: [page: number]
}>()
</script>
