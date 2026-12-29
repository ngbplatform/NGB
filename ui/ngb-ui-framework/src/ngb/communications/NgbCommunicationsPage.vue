<script setup lang="ts">
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import NgbDrawer from '../components/NgbDrawer.vue'
import NgbRegisterGrid from '../components/register/NgbRegisterGrid.vue'
import type { RegisterColumn } from '../components/register/registerTypes'
import NgbButton from '../primitives/NgbButton.vue'
import NgbMessagePreview from './NgbMessagePreview.vue'
import { useCommunicationHistory } from './useCommunicationHistory'

const router = useRouter()
const {
  authorized, target, filters, loading, page, cursors, selected, failure, load,
  delivery, detailError, busy, preview, receipt, uncertain, view, act, close,
} = useCommunicationHistory()

const columns: RegisterColumn[] = [
  { key: 'created', title: 'Created', width: 184 },
  { key: 'status', title: 'Status', width: 144 },
  { key: 'source', title: 'Source', width: 154 },
  { key: 'object', title: 'Object', width: 176 },
  { key: 'channel', title: 'Channel', width: 112 },
  { key: 'destination', title: 'Recipient', width: 236 },
  { key: 'subject', title: 'Subject', width: 288 },
  { key: 'sender', title: 'Sender', width: 196 },
  { key: 'attachments', title: 'Files', width: 82 },
  { key: 'attempts', title: 'Attempts', width: 106 },
].map(column => ({ ...column, sortable: false }))
const rows = computed(() => page.value.items.map(row => ({
  ...row,
  key: row.id,
  created: new Date(row.createdAtUtc).toLocaleString(),
  destination: [row.recipient, row.address].filter(Boolean).join(' · '),
  object: row.target?.typeCode ?? '—',
})))
</script>

<template>
  <section class="flex min-h-0 flex-1 flex-col gap-4 overflow-auto bg-ngb-bg p-4 text-ngb-text md:p-6">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <h1 class="text-2xl font-semibold">Communications History</h1>
      <NgbButton v-if="authorized && target !== undefined" :loading="loading" @click="load()">Refresh</NgbButton>
    </div>
    <p v-if="failure" role="alert" class="text-sm text-ngb-danger">{{ failure }}</p>
    <template v-if="authorized && target !== undefined">
      <form class="filters flex flex-wrap items-center gap-2 text-sm" @submit.prevent="load()">
        <input v-model="filters.search" aria-label="Recipient or subject" placeholder="Recipient or subject" maxlength="256" />
        <select v-model="filters.channel" aria-label="Channel">
          <option value="">All channels</option>
          <option v-for="channel in ['Email', 'Sms', 'Push', 'Messenger']" :key="channel">{{ channel }}</option>
        </select>
        <select v-model="filters.status" aria-label="Status">
          <option value="">All statuses</option>
          <option v-for="status in ['Queued', 'Processing', 'RetryScheduled', 'Accepted', 'Failed', 'Unknown']" :key="status">{{ status }}</option>
        </select>
        <select v-model="filters.source" aria-label="Source">
          <option value="">All sources</option>
          <option v-for="source in ['BusinessObject', 'WorkCenter', 'PlatformJob', 'Task']" :key="source">{{ source }}</option>
        </select>
        <select v-model="filters.ascending" aria-label="Date order">
          <option :value="false">Newest first</option>
          <option :value="true">Oldest first</option>
        </select>
        <NgbButton type="submit" variant="primary" :disabled="loading">Apply</NgbButton>
        <details class="w-full">
          <summary class="cursor-pointer text-ngb-muted">More filters</summary>
          <div class="mt-3 flex flex-wrap items-center gap-2">
            <label>From <input v-model="filters.from" type="date" /></label>
            <label>Through <input v-model="filters.through" type="date" /></label>
            <input v-model="filters.sender" aria-label="Sender" placeholder="Sender" />
            <input v-if="!target" v-model="filters.typeCode" aria-label="Type code" placeholder="Type code" />
            <input v-model="filters.provider" aria-label="Provider" placeholder="Provider" />
            <input v-model="filters.template" aria-label="Template" placeholder="Template" />
            <select v-model="filters.files" aria-label="Attachments">
              <option value="">Any attachments</option>
              <option value="yes">With files</option>
              <option value="no">Without files</option>
            </select>
          </div>
        </details>
        <NgbButton v-if="target" size="sm" @click="router.replace('/communications')">{{ target.typeCode }} · Clear object filter</NgbButton>
      </form>
      <p v-if="!failure && !rows.length" role="status" class="py-10 text-center text-ngb-muted">
        {{ loading ? 'Loading…' : 'No communications match these filters.' }}
      </p>
      <div v-else-if="rows.length" class="min-h-64 flex-1">
        <NgbRegisterGrid fill-height class="h-full" :columns="columns" :rows="rows" :show-panel="false"
          :show-status-column="false" :show-totals="false" activate-on-row-click :selected-keys="selected ? [selected] : []"
          @row-activate="view" />
      </div>
      <div class="flex items-center justify-end gap-3 text-sm">
        <NgbButton :disabled="loading || cursors.length === 1" @click="load('previous')">Previous</NgbButton>
        <span>Page {{ cursors.length }}</span>
        <NgbButton :disabled="loading || !page.nextCursor" @click="load('next')">Next</NgbButton>
      </div>
    </template>
    <NgbDrawer :open="!!selected" title="Delivery details" @update:open="close">
      <div class="space-y-4 break-words p-5 text-sm">
        <p v-if="detailError" role="alert" class="text-ngb-danger">{{ detailError }}</p>
        <p v-else-if="!delivery" role="status">Loading…</p>
        <template v-if="delivery">
          <h2 class="text-lg font-semibold">{{ delivery.item.subject }}</h2>
          <p>{{ delivery.item.status }} · {{ delivery.item.provider }} · {{ delivery.item.attempts }} attempts</p>
          <p v-if="delivery.item.status === 'Unknown'" class="text-ngb-danger">The provider may have accepted this message. Sending it again may create a duplicate.</p>
          <p v-if="delivery.item.status === 'Accepted'">The provider accepted the message. Inbox delivery is unconfirmed.</p>
          <p v-if="delivery.reason">{{ delivery.reason }}</p>
          <p v-if="delivery.item.sender">From {{ delivery.item.sender }}</p>
          <p v-if="delivery.item.address">To {{ delivery.item.recipient }} {{ delivery.item.address }}</p>
          <p v-if="delivery.completedAtUtc">Completed {{ new Date(delivery.completedAtUtc).toLocaleString() }}</p>
          <button v-if="delivery.resendOf" class="text-ngb-blue underline" @click="view(delivery.resendOf)">Original communication</button>
          <NgbMessagePreview :html="delivery.html" :text="delivery.text" />
          <button v-for="file in delivery.files" :key="file.id" type="button" class="block text-ngb-blue underline"
            @click="act(file)">{{ file.name }} · {{ file.size.toLocaleString() }} bytes</button>
          <p v-if="receipt" role="status">A new copy was queued.</p>
          <div v-else-if="preview" class="space-y-3 rounded-[var(--ngb-radius)] border border-ngb-border p-4">
            <p v-if="uncertain && !busy" class="text-ngb-danger">The previous request was not confirmed. Retry with the same request ID or check history.</p>
            <p>Send the original message and files to {{ preview.recipients[0]?.address }}?</p>
            <p v-if="preview.previousAddress !== preview.recipients[0]?.address" class="text-ngb-danger">The recipient address has changed.</p>
            <NgbButton :loading="busy" variant="primary" @click="act('confirm')">Confirm resend</NgbButton>
          </div>
          <NgbButton v-else-if="delivery.canResend" :loading="busy" @click="act('preview')">Resend</NgbButton>
        </template>
      </div>
    </NgbDrawer>
  </section>
</template>

<style scoped>
.filters input, .filters select {
  background: var(--ngb-card);
  border: 1px solid var(--ngb-border);
  border-radius: var(--ngb-radius);
  padding: 0.5rem 0.75rem;
  max-width: 100%;
}
</style>
