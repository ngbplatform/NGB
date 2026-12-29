<script setup lang="ts">
import { computed } from 'vue'

const props = defineProps<{ html?: string | null; text: string }>()
const document = computed(() =>
  `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
   <style>body{font:15px/1.6 system-ui;margin:20px;color:#162032;overflow-wrap:anywhere}</style>` + props.html)
</script>

<template>
  <iframe v-if="html" title="Message preview" sandbox="" referrerpolicy="no-referrer"
    class="h-60 w-full rounded-[var(--ngb-radius)] border border-ngb-border bg-white" :srcdoc="document" />
  <p v-else class="whitespace-pre-wrap break-words">{{ text }}</p>
</template>
