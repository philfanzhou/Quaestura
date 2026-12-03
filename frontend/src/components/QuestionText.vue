<template>
  <span class="question-text">
    <template v-for="(part, i) in parts" :key="i">
      <img v-if="part.kind === 'image'" :src="pictures[part.index]" :alt="imageLabel" />
      <span v-else-if="part.kind === 'formula'" v-html="part.html"></span>
      <template v-else>{{ part.value }}</template>
    </template>
  </span>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import katex from 'katex'
import 'katex/dist/katex.min.css'
import { questionSegments } from '../utils/questionText'

const props = defineProps<{ text: string; pictures: string[]; imageLabel: string }>()
const parts = computed(() => questionSegments(props.text).map(part => {
  if (part.kind !== 'formula') return part
  return { ...part, html: katex.renderToString(part.value, {
    displayMode: part.display, throwOnError: false, trust: false,
  }) }
}))
</script>

<style scoped>
.question-text { white-space: pre-wrap; overflow-wrap: anywhere; }
.question-text img { max-width: 100%; height: auto; vertical-align: middle; }
</style>
