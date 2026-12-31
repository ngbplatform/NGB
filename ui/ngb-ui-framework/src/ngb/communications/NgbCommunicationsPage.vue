<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import NgbDrawer from '../components/NgbDrawer.vue'
import NgbPageHeader from '../layout/NgbPageHeader.vue'
import NgbBadge from '../primitives/NgbBadge.vue'
import NgbButton from '../primitives/NgbButton.vue'
import NgbIcon from '../primitives/NgbIcon.vue'
import NgbInput from '../primitives/NgbInput.vue'
import NgbSelect from '../primitives/NgbSelect.vue'
import { historyLabels, legacyHistoryOptions, statusTone } from './historyPresentation'
import NgbCommunicationDateField from './NgbCommunicationDateField.vue'
import NgbCommunicationHistoryTable from './NgbCommunicationHistoryTable.vue'
import NgbMessagePreview from './NgbMessagePreview.vue'
import { useCommunicationHistory } from './useCommunicationHistory'

const router = useRouter()
const content = ref<HTMLElement>()
const {
  authorized, target, filters, loading, page, cursors, offset, selected, failure, load,
  delivery, detailError, busy, preview, receipt, uncertain, view, act, close,
} = useCommunicationHistory()

const options = computed(() => page.value.options ?? legacyHistoryOptions(page.value.items, filters.channel))
const labels = computed(() => historyLabels(options.value))
const orderOptions = [
  { value: false, label: 'Newest first' },
  { value: true, label: 'Oldest first' },
]
const attachmentOptions = [
  { value: '', label: 'Any attachments' },
  { value: 'yes', label: 'With files' },
  { value: 'no', label: 'Without files' },
]

async function navigate(direction: 'previous' | 'next' | 'refresh') {
  await load(direction)
  if (content.value) content.value.scrollTop = 0
}

function sort(ascending: boolean) {
  if (filters.ascending === ascending) return
  filters.ascending = ascending
  void navigate('refresh')
}
</script>

<template>
  <section class="flex h-full min-h-0 min-w-0 flex-1 flex-col bg-ngb-bg text-ngb-text">
    <NgbPageHeader title="Communications" can-back @back="router.back()">
      <template #secondary>
        <div class="truncate text-xs text-ngb-muted">History</div>
      </template>
      <template v-if="authorized && target !== undefined" #actions>
        <div class="flex flex-wrap items-center justify-end gap-2">
          <div
            role="group"
            aria-label="Date order"
            class="inline-flex items-center overflow-hidden rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card"
          >
            <button
              v-for="order in orderOptions"
              :key="order.label"
              type="button"
              class="px-2.5 py-1 text-xs font-medium ngb-focus"
              :class="filters.ascending === order.value
                ? 'bg-[var(--ngb-row-selected)] text-ngb-text'
                : 'text-ngb-muted hover:bg-[var(--ngb-row-hover)]'"
              :aria-pressed="filters.ascending === order.value"
              :disabled="loading"
              @click="sort(order.value)"
            >
              {{ order.label }}
            </button>
          </div>
          <div class="mx-1 h-6 w-px bg-ngb-border" aria-hidden="true" />
          <button type="button" class="ngb-iconbtn" :disabled="loading" title="Refresh" aria-label="Refresh" @click="load()">
            <NgbIcon name="refresh" />
          </button>
        </div>
      </template>
    </NgbPageHeader>

    <div ref="content" class="min-h-0 flex-1 space-y-4 overflow-auto p-4 sm:p-6">
      <p v-if="failure" role="alert" class="text-sm text-ngb-danger">{{ failure }}</p>
      <template v-if="authorized && target !== undefined">
        <form
          class="space-y-3 rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card p-4 text-sm shadow-card"
          @submit.prevent="navigate('refresh')"
        >
          <div v-if="target" class="flex flex-wrap items-center gap-3">
            <NgbBadge>{{ labels.record(target) }}</NgbBadge>
            <span v-if="page.targetDisplay" class="min-w-0 font-medium [overflow-wrap:anywhere]">{{ page.targetDisplay }}</span>
            <button
              type="button"
              class="text-xs font-medium text-[color:var(--ngb-logo)] hover:underline ngb-focus"
              @click="router.replace('/communications')"
            >
              Clear record filter
            </button>
          </div>

          <div class="flex flex-wrap items-center gap-2">
            <input
              v-model="filters.search"
              class="h-9 min-w-0 flex-[2_1_16rem] rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card px-3 placeholder:text-ngb-muted/70 ngb-focus"
              aria-label="Recipient or subject"
              placeholder="Recipient or subject"
              maxlength="256"
            />
            <NgbSelect
              v-model="filters.channel"
              class="min-w-0 flex-[1_1_10rem]"
              aria-label="Channel"
              :options="[{ value: '', label: 'All channels' }, ...options.channels]"
            />
            <NgbSelect
              v-model="filters.status"
              class="min-w-0 flex-[1_1_11rem]"
              aria-label="Status"
              :options="[{ value: '', label: 'All statuses' }, ...options.statuses]"
            />
            <NgbSelect
              v-model="filters.source"
              class="min-w-0 flex-[1_1_11rem]"
              aria-label="Sent from"
              :options="[{ value: '', label: 'All sources' }, ...options.sources]"
            />
            <NgbButton type="submit" variant="primary" :disabled="loading">Apply</NgbButton>
          </div>

          <details>
            <summary class="w-fit cursor-pointer text-ngb-muted">More filters</summary>
            <div class="mt-3 grid grid-cols-[repeat(auto-fit,minmax(min(100%,18rem),1fr))] gap-3 2xl:grid-cols-4">
              <NgbCommunicationDateField v-model="filters.from" label="From" />
              <NgbCommunicationDateField v-model="filters.through" label="Through" />
              <NgbInput v-model="filters.sender" label="Sender" aria-label="Sender" />
              <NgbSelect
                v-if="!target && options.recordTypes.length"
                v-model="filters.typeCode"
                label="Record type"
                :options="[{ value: '', label: 'All record types' }, ...options.recordTypes]"
              />
              <NgbInput v-model="filters.provider" label="Provider" aria-label="Provider" />
              <NgbInput v-model="filters.template" label="Template" aria-label="Template" />
              <NgbSelect v-model="filters.files" label="Attachments" :options="attachmentOptions" />
            </div>
          </details>
        </form>

        <NgbCommunicationHistoryTable
          v-if="!failure"
          :items="page.items"
          :labels="labels"
          :selected="selected"
          :loading="loading"
          :page-number="cursors.length"
          :offset="offset"
          :has-next="!!page.nextCursor"
          @navigate="navigate"
          @view="view"
        />
      </template>
    </div>

    <NgbDrawer :open="!!selected" title="Delivery details" @update:open="close">
      <div class="space-y-4 break-words text-sm">
        <p v-if="detailError" role="alert" class="text-ngb-danger">{{ detailError }}</p>
        <p v-else-if="!delivery" role="status">Loading…</p>
        <template v-if="delivery">
          <h2 class="text-lg font-semibold">{{ delivery.item.subject }}</h2>
          <div class="flex flex-wrap items-center gap-2">
            <NgbBadge :tone="statusTone(delivery.item.status)">{{ labels.status(delivery.item) }}</NgbBadge>
            <span>{{ labels.channel(delivery.item) }} · {{ labels.origin(delivery.item) }}</span>
            <span class="text-ngb-muted">
              {{ delivery.item.attempts }} {{ delivery.item.attempts === 1 ? 'attempt' : 'attempts' }}
            </span>
          </div>
          <p v-if="delivery.item.status === 'Unknown'" class="text-ngb-danger">The provider may have accepted this message. Sending it again may create a duplicate.</p>
          <p v-if="delivery.item.status === 'Accepted'">The provider accepted the message. Inbox delivery is unconfirmed.</p>
          <details v-if="delivery.item.provider || delivery.reason" class="text-ngb-muted">
            <summary class="cursor-pointer">Delivery diagnostics</summary>
            <p v-if="delivery.item.provider">Provider: {{ delivery.item.provider }}</p>
            <p v-if="delivery.reason">Reason: {{ delivery.reason }}</p>
          </details>
          <p v-if="delivery.item.sender">From {{ delivery.item.sender }}</p>
          <p v-if="delivery.item.recipient || delivery.item.address">To {{ delivery.item.recipient }} {{ delivery.item.address }}</p>
          <p v-if="delivery.completedAtUtc">Completed {{ new Date(delivery.completedAtUtc).toLocaleString() }}</p>
          <button v-if="delivery.resendOf" class="text-[color:var(--ngb-logo)] underline ngb-focus" @click="view(delivery.resendOf)">
            Original communication
          </button>
          <NgbMessagePreview :html="delivery.html" :text="delivery.text" />
          <button
            v-for="file in delivery.files"
            :key="file.id"
            type="button"
            class="block max-w-full break-words text-left text-[color:var(--ngb-logo)] underline ngb-focus"
            @click="act(file)"
          >
            {{ file.name }} · {{ file.size.toLocaleString() }} bytes
          </button>
          <p v-if="receipt" role="status">A new copy was queued.</p>
          <div v-else-if="preview" class="space-y-3 rounded-[var(--ngb-radius)] border border-ngb-border p-4">
            <p v-if="uncertain && !busy" class="text-ngb-danger">The previous request was not confirmed. Retry with the same request ID or check history.</p>
            <p>Send the original message and files to {{ preview.recipients[0]?.address || preview.recipients[0]?.name || 'the linked recipient' }}?</p>
            <p v-if="preview.previousAddress && preview.previousAddress !== preview.recipients[0]?.address" class="text-ngb-danger">The recipient address has changed.</p>
            <NgbButton :loading="busy" variant="primary" @click="act('confirm')">Confirm resend</NgbButton>
          </div>
          <NgbButton v-else-if="delivery.canResend" :loading="busy" @click="act('preview')">Resend</NgbButton>
        </template>
      </div>
    </NgbDrawer>
  </section>
</template>
