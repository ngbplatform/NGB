<script setup lang="ts">
import { computed, defineAsyncComponent, ref, toRef, useId, watch } from 'vue'
import NgbDrawer from '../components/NgbDrawer.vue'
import { historyPath } from '../communications/navigation'
import { useObjectCommunications } from '../communications/useObjectCommunications'
import NgbReferenceUsageSidebar from '../business-objects/NgbReferenceUsageSidebar.vue'
import NgbButton from '../primitives/NgbButton.vue'
import NgbIcon from '../primitives/NgbIcon.vue'
import { useAccessStore } from '../security/useAccessStore'
import { NGB_FEATURES } from '../features/types'
import { useFeatureStore } from '../features/useFeatureStore'
import { useObjectContent } from '../business-objects/useObjectContent'
import type { BusinessObjectRef, Note } from '../business-objects/types'
import type { DocumentHeaderActionGroup } from '../editor/types'

const Composer = defineAsyncComponent(() => import('../communications/NgbCommunicationComposer.vue'))
const props = withDefaults(defineProps<{
  target: BusinessObjectRef
  title?: string
  showActions?: boolean
  dirty?: boolean
  objectBusy?: boolean
  revision?: unknown
}>(), {
  showActions: true,
})
const emit = defineEmits<{ navigate: [path: string] }>()
const usageOpen = ref(false)
const access = useAccessStore()
const canViewUsage = computed(() => {
  const kind = props.target.kind === 'CatalogItem' ? 'catalog' : 'document'
  const prefix = `${kind}.${props.target.typeCode}.`
  return access.isActive && (access.current?.isBootstrapAdmin ||
    (access.hasPermission(prefix + 'view') && access.hasPermission(prefix + 'view_where_used')))
})
const features = useFeatureStore()
const capabilities = computed(() => ({
  attachments: features.isEnabled(NGB_FEATURES.attachments),
  notes: features.isEnabled(NGB_FEATURES.notes),
}))
const visibleCapabilities = computed(() => (['attachments', 'notes'] as const).filter(code => capabilities.value[code]))
const state = useObjectContent(toRef(props, 'target'), capabilities)
watch([
  () => props.target.kind,
  () => props.target.typeCode,
  () => props.target.id,
], () => {
  void features.load()
}, { immediate: true })
const { summary, drawer, attachments, notes, cursor, loading, busy, error, summaryError, completionId, uploadPhase } = state
const noteTextId = useId()
const text = ref('')
const editing = ref<Note | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)
const allowed = (capability: string, action: string) => access.current?.isActive === true
  && (access.current.isBootstrapAdmin || access.hasPermission(`system.${capability}.${action}`))

const { communications, composing, pending } = useObjectCommunications(props)

const actionGroups = computed<DocumentHeaderActionGroup[]>(() => {
  const items: DocumentHeaderActionGroup['items'] = visibleCapabilities.value.map(capability => ({
    key: `content.${capability}`,
    title: capability === 'attachments' ? 'Attachments' : 'Notes',
    icon: capability === 'attachments' ? 'paperclip' : 'sticky-note',
    disabled: !allowed(capability, 'read'),
    badge: summary.value[capability],
    ariaLabel: `${capability === 'attachments' ? 'Attachments' : 'Notes'} (${summary.value[capability] ?? 0})`,
  }))

  if (summaryError.value) {
    items.push({ key: 'content.retrySummary', title: 'Retry content counts', icon: 'refresh' })
  }

  if (features.error) {
    items.push({ key: 'content.retryFeatures', title: 'Retry available features', icon: 'refresh' })
  }

  const groups: DocumentHeaderActionGroup[] = []
  if (canViewUsage.value) {
    groups.push({ key: 'related-views', label: 'Related views', items: [
      { key: 'where-used', title: 'Where used', icon: 'search' },
    ] })
  }
  const actions: DocumentHeaderActionGroup['items'] = []
  const channels = new Map(communications.value?.scenarios.map(item => [item.channel, item.channelLabel ?? item.channel]))
  for (const [channel, label] of channels) {
    actions.push({
      key: 'communications.' + channel,
      title: 'Send ' + label + (props.dirty ? ' (save changes first)' : ''),
      disabled: props.dirty === true,
      icon: 'mail',
    })
  }
  if (communications.value?.canViewHistory) {
    actions.push({ key: 'communications.history', title: 'Communications History', icon: 'history' })
  }
  if (actions.length) groups.push({ key: 'communications', label: 'Communications', items: actions })
  if (items.length) groups.push({ key: 'attachments-and-notes', label: 'Attachments & Notes', items })
  return groups
})

function handleAction(action: string): boolean {
  switch (action) {
    case 'communications.history':
      if (communications.value?.canViewHistory) emit('navigate', historyPath(props.target))
      return true
    case 'communications.Email':
    case 'communications.Sms': {
      const channel = action.split('.')[1]
      if (!props.dirty && communications.value?.scenarios.some(item => item.channel === channel)) composing.value = channel
      return true
    }
    case 'where-used':
      usageOpen.value = canViewUsage.value === true
      return true
    case 'content.attachments':
    case 'content.notes': {
      const capability = action === 'content.attachments' ? 'attachments' : 'notes'
      if (allowed(capability, 'read')) state.open(capability)
      return true
    }
    case 'content.retrySummary':
      void state.refreshSummary()
      return true
    case 'content.retryFeatures':
      void features.load(true)
      return true
    default:
      return false
  }
}

defineExpose({ actionGroups, handleAction })

function selectFile(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (file) void state.upload(file)
}

async function saveNote() {
  const saved = await state.saveNote(text.value, editing.value)
  if (saved) {
    text.value = ''
    editing.value = null
  }
}

function edit(note: Note) {
  editing.value = note
  text.value = note.text
}

function cancelEdit() {
  editing.value = null
  text.value = ''
}

watch(() => `${props.target.kind}:${props.target.typeCode}:${props.target.id}`, cancelEdit)

const date = (value: string) => new Date(value).toLocaleString()

function size(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1048576) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1048576).toFixed(1)} MB`
}
</script>

<template>
  <Composer
    v-if="composing && communications && !dirty"
    :target="target"
    :channel="composing"
    :capabilities="communications"
    :upload-allowed="allowed('attachments', 'create')"
    :pending="pending"
    @attachments-changed="state.attachmentsChanged()"
    @close="composing = null"
    @navigate="(path) => { composing = null; emit('navigate', path) }"
  />
  <NgbReferenceUsageSidebar
    v-if="usageOpen && canViewUsage"
    :target="target"
    :title="title || target.typeCode"
    @close="usageOpen = false"
    @navigate="(path) => { usageOpen = false; emit('navigate', path) }"
  />
  <div v-if="showActions && (visibleCapabilities.length || features.error)" class="flex shrink-0 items-center gap-2" data-testid="object-content-actions">
    <button v-for="capability in visibleCapabilities" :key="capability"
      class="ngb-iconbtn relative" :disabled="!allowed(capability, 'read')"
      :aria-label="`${capability === 'attachments' ? 'Attachments' : 'Notes'} (${summary[capability] ?? 0})`"
      :title="capability === 'attachments' ? 'Attachments' : 'Notes'" @click="state.open(capability)">
      <NgbIcon :name="capability === 'attachments' ? 'paperclip' : 'sticky-note'" />
      <span v-if="(summary[capability] ?? 0) > 0" class="absolute -right-1 -top-1 min-w-4 rounded-full bg-ngb-primary px-1 text-center text-[10px] leading-4 text-white" aria-hidden="true">{{ summary[capability] }}</span>
    </button>
    <NgbButton
      v-if="summaryError"
      size="sm"
      :title="summaryError"
      aria-label="Retry content counts"
      @click="state.refreshSummary()"
    >
      <NgbIcon name="refresh" />
      Retry counts
    </NgbButton>
    <NgbButton
      v-if="features.error"
      size="sm"
      :title="features.error"
      aria-label="Retry available features"
      @click="features.load(true)"
    >
      <NgbIcon name="refresh" />
      Retry features
    </NgbButton>
  </div>
  <NgbDrawer :open="drawer !== null" :title="drawer === 'attachments' ? 'Attachments' : 'Notes'" @update:open="state.close()">
    <div class="space-y-4 text-sm text-ngb-text">
      <div v-if="error" role="alert" class="rounded border border-ngb-danger p-3 text-ngb-danger">
        <p>{{ error }}</p>
        <NgbButton v-if="completionId" class="mt-2" size="sm" :disabled="busy" @click="state.retryCompletion()">
          <NgbIcon name="refresh" />
          Retry completion
        </NgbButton>
        <NgbButton v-else class="mt-2" size="sm" :disabled="busy || loading" @click="state.load()">
          <NgbIcon name="refresh" />
          Reload list
        </NgbButton>
      </div>
      <template v-if="drawer === 'attachments'">
        <input ref="fileInput" type="file" class="sr-only" aria-label="Choose attachment" :disabled="busy || !allowed('attachments', 'create')" @change="selectFile" />
        <NgbButton
          variant="primary"
          size="sm"
          :disabled="busy || !allowed('attachments', 'create')"
          @click="fileInput?.click()"
        >
          <NgbIcon name="paperclip" />
          Upload file
        </NgbButton>
        <div v-if="uploadPhase" role="status" class="flex flex-wrap items-center gap-3">
          {{ uploadPhase }}
          <NgbButton size="sm" @click="state.cancelUpload()">Cancel upload</NgbButton>
        </div>
        <ul class="space-y-3">
          <li v-for="attachment in attachments" :key="attachment.id" class="rounded border border-ngb-border p-3">
            <div class="break-all font-medium">{{ attachment.fileName }}</div>
            <div class="mt-1 break-all text-xs text-ngb-muted">{{ size(attachment.sizeBytes) }} · {{ attachment.contentType }}</div>
            <div class="mt-1 text-xs text-ngb-muted">{{ attachment.createdByDisplayName || attachment.createdByUserId }} · {{ date(attachment.createdAtUtc) }}</div>
            <div class="mt-3 flex flex-wrap gap-2">
              <NgbButton size="sm" :disabled="busy" @click="state.download(attachment.id)">
                <NgbIcon name="download" />
                Download
              </NgbButton>
              <NgbButton
                variant="danger"
                size="sm"
                :disabled="busy || !allowed('attachments', 'delete')"
                @click="state.deleteAttachment(attachment.id)"
              >
                <NgbIcon name="trash" />
                Mark for deletion
              </NgbButton>
            </div>
          </li>
        </ul>
        <p v-if="!loading && !attachments.length && !error" class="text-ngb-muted">No attachments yet.</p>
      </template>
      <template v-else-if="drawer === 'notes'">
        <form class="space-y-2" @submit.prevent="saveNote">
          <label :for="noteTextId" class="block font-medium">{{ editing ? 'Edit note' : 'Add note' }}</label>
          <textarea :id="noteTextId" v-model="text" rows="4" maxlength="100000" class="w-full rounded border border-ngb-border bg-ngb-bg p-3 text-ngb-text"
            :disabled="busy || !allowed('notes', editing ? 'update' : 'create')" />
          <div class="flex flex-wrap gap-2">
            <NgbButton
              type="submit"
              variant="primary"
              size="sm"
              :disabled="busy || !text.trim() || !allowed('notes', editing ? 'update' : 'create')"
            >
              <NgbIcon :name="editing ? 'save' : 'plus'" />
              {{ editing ? 'Save note' : 'Add note' }}
            </NgbButton>
            <NgbButton v-if="editing" size="sm" :disabled="busy" @click="cancelEdit">Cancel edit</NgbButton>
          </div>
        </form>
        <ul class="space-y-3">
          <li v-for="note in notes" :key="note.id" class="rounded border border-ngb-border p-3">
            <div class="text-xs text-ngb-muted">{{ note.createdByDisplayName || note.createdByUserId }} · {{ date(note.createdAtUtc) }}</div>
            <p class="my-3 whitespace-pre-wrap break-words">{{ note.text }}</p>
            <div v-if="note.updatedAtUtc" class="mb-2 text-xs text-ngb-muted">Edited {{ date(note.updatedAtUtc) }}</div>
            <div class="flex flex-wrap gap-2">
              <NgbButton size="sm" :disabled="busy || !allowed('notes', 'update')" @click="edit(note)">
                <NgbIcon name="edit" />
                Edit
              </NgbButton>
              <NgbButton
                variant="danger"
                size="sm"
                :disabled="busy || !allowed('notes', 'delete')"
                @click="state.deleteNote(note)"
              >
                <NgbIcon name="trash" />
                Mark for deletion
              </NgbButton>
            </div>
          </li>
        </ul>
        <p v-if="!loading && !notes.length && !error" class="text-ngb-muted">No notes yet.</p>
      </template>
      <p v-if="loading" role="status" class="text-ngb-muted">Loading…</p>
      <NgbButton v-if="cursor" size="sm" :disabled="loading || busy" @click="state.load(true)">Load more</NgbButton>
    </div>
  </NgbDrawer>
</template>
