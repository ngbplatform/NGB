<script setup lang="ts">
import { computed, ref, watch } from 'vue'

const props = defineProps<{ html?: string | null; text: string }>()
const frame = ref<HTMLIFrameElement | null>(null)
const colors = ref('')

// The sandboxed document cannot inherit theme tokens from the drawer.
watch(frame, (element, _, onCleanup) => {
  if (!element) return

  const syncColors = () => {
    const style = getComputedStyle(element)
    colors.value = `color-scheme:${style.colorScheme};color:${style.color};background:${style.backgroundColor}`
  }

  syncColors()
  const observer = new MutationObserver(syncColors)
  observer.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
  onCleanup(() => observer.disconnect())
})

const previewDocument = computed(() =>
  `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
   <style>html{${colors.value}}body{font:15px/1.6 system-ui;margin:20px;overflow-wrap:anywhere}</style>` + props.html)
</script>

<template>
  <iframe v-if="html" ref="frame" title="Message preview" sandbox="" referrerpolicy="no-referrer"
    class="h-60 w-full rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card text-ngb-text dark:bg-ngb-bg"
    :srcdoc="colors ? previewDocument : undefined" />
  <p v-else class="whitespace-pre-wrap break-words">{{ text }}</p>
</template>
