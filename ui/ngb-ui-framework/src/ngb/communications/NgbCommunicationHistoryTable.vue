<script setup lang="ts">
import { computed } from 'vue'
import NgbBadge from '../primitives/NgbBadge.vue'
import NgbIcon from '../primitives/NgbIcon.vue'
import { type historyLabels, statusTone } from './historyPresentation'
import type { HistoryItem } from './types'

const props = defineProps<{
  items: HistoryItem[]
  labels: ReturnType<typeof historyLabels>
  selected: string
  loading: boolean
  pageNumber: number
  offset: number
  hasNext: boolean
}>()

const emit = defineEmits<{
  view: [id: string]
  navigate: [direction: 'previous' | 'next']
}>()

const rows = computed(() => props.items.map(item => {
  const created = new Date(item.createdAtUtc)
  return {
    item,
    date: created.toLocaleDateString(),
    time: created.toLocaleTimeString(),
  }
}))
</script>

<template>
  <div class="overflow-hidden rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card shadow-card">
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-ngb-border px-4 py-3 text-sm">
      <div>
        <h2 class="font-semibold">Deliveries</h2>
        <p class="text-ngb-muted">Select a delivery to view the message and its attachments.</p>
      </div>
      <span v-if="items.length" class="text-ngb-muted">
        {{ items.length }} {{ items.length === 1 ? 'row' : 'rows' }} shown
      </span>
    </div>

    <p v-if="!items.length" role="status" class="px-4 py-8 text-sm text-ngb-muted">
      {{ loading ? 'Loading…' : 'No communications match these filters.' }}
    </p>
    <div v-else class="overflow-auto">
      <table class="min-w-full text-sm" aria-label="Deliveries" :aria-busy="loading">
        <thead>
          <tr class="border-b border-ngb-border bg-[var(--ngb-grid-header)] text-left text-ngb-muted">
            <th class="px-4 py-3 font-medium">Created</th>
            <th class="px-4 py-3 font-medium">Status</th>
            <th class="px-4 py-3 font-medium">Sent from</th>
            <th class="px-4 py-3 font-medium">Channel</th>
            <th class="px-4 py-3 font-medium">Recipient</th>
            <th class="px-4 py-3 font-medium">Subject</th>
            <th class="px-4 py-3 text-right font-medium">Files</th>
            <th class="px-4 py-3 text-right font-medium">Action</th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="{ item, date, time } in rows"
            :key="item.id"
            class="cursor-pointer border-b border-ngb-border align-top last:border-b-0 hover:bg-[var(--ngb-row-hover)]"
            :class="{ 'bg-[var(--ngb-row-selected)]': selected === item.id }"
            @click="emit('view', item.id)"
          >
            <td class="whitespace-nowrap px-4 py-3">
              <time :datetime="item.createdAtUtc">
                {{ date }}
                <span class="block text-xs text-ngb-muted">{{ time }}</span>
              </time>
            </td>
            <td class="px-4 py-3">
              <NgbBadge :tone="statusTone(item.status)">{{ labels.status(item) }}</NgbBadge>
            </td>
            <td class="px-4 py-3">{{ labels.origin(item) }}</td>
            <td class="px-4 py-3">{{ labels.channel(item) }}</td>
            <td class="min-w-40 px-4 py-3 [overflow-wrap:anywhere]">
              {{ item.recipient || item.address || '—' }}
              <span v-if="item.recipient && item.address && item.recipient !== item.address" class="block text-xs text-ngb-muted">
                {{ item.address }}
              </span>
            </td>
            <td class="min-w-40 px-4 py-3 [overflow-wrap:anywhere]">{{ item.subject || '—' }}</td>
            <td class="px-4 py-3 text-right">{{ item.attachments }}</td>
            <td class="px-4 py-3 text-right">
              <button
                type="button"
                class="ngb-iconbtn ml-auto"
                title="View delivery"
                :aria-label="'View delivery for ' + (item.recipient || item.address || item.subject)"
                @click.stop="emit('view', item.id)"
              >
                <NgbIcon name="open-in-new" />
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div
      v-if="hasNext || pageNumber > 1"
      class="flex flex-wrap items-center justify-between gap-2 border-t border-ngb-border px-4 py-2 text-xs text-ngb-muted"
    >
      <span v-if="items.length">Rows {{ offset + 1 }}–{{ offset + items.length }}</span>
      <div class="ml-auto flex items-center gap-2">
        <button
          type="button"
          class="rounded-[var(--ngb-radius)] border border-ngb-border px-3 py-1 hover:bg-ngb-bg disabled:cursor-not-allowed disabled:opacity-50"
          :disabled="loading || pageNumber === 1"
          @click="emit('navigate', 'previous')"
        >
          Previous
        </button>
        <span>Page {{ pageNumber }}</span>
        <button
          type="button"
          class="rounded-[var(--ngb-radius)] border border-ngb-border px-3 py-1 hover:bg-ngb-bg disabled:cursor-not-allowed disabled:opacity-50"
          :disabled="loading || !hasNext"
          @click="emit('navigate', 'next')"
        >
          Next
        </button>
      </div>
    </div>
  </div>
</template>
