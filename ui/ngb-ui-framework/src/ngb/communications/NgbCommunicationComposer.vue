<script setup lang="ts">
import { computed, ref } from 'vue'
import NgbDrawer from '../components/NgbDrawer.vue'
import NgbButton from '../primitives/NgbButton.vue'
import NgbIcon from '../primitives/NgbIcon.vue'
import NgbSelect from '../primitives/NgbSelect.vue'
import { historyPath } from './navigation'
import NgbCommunicationDateField from './NgbCommunicationDateField.vue'
import NgbMessagePreview from './NgbMessagePreview.vue'
import { useCommunicationComposer, type ComposerOptions } from './useCommunicationComposer'

const props = defineProps<ComposerOptions>()
const emit = defineEmits<{ close: []; navigate: [path: string]; attachmentsChanged: [] }>()
const fileInput = ref<HTMLInputElement>()
const {
  channels, channel, scenarios, code, scenario, from, to, prepared, drafts, attachments, fileCursor, selectedFiles,
  generated, preview, receipt, selected, busy, error, current, canPrepare, canPreview, uncertain,
  canAttach, count, size, overLimit, fileError, filesLoading, loadFiles, manual, upload, completionId,
  prepare, generate, review, send, download,
} = useCommunicationComposer(props, () => emit('attachmentsChanged'))

const scenarioOptions = computed(() => scenarios.value.map(item => ({
  value: item.code,
  label: item.label,
})))

const recipientOptions = computed(() => (preview.value?.recipients ?? []).map((recipient, index) => ({
  value: index,
  label: recipient.address || recipient.name || 'Recipient ' + (index + 1),
})))

function selectFile(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (file) void upload(file)
}
</script>

<template>
  <NgbDrawer :open="true" title="Send Message" panel-class="max-w-[660px]" @update:open="emit('close')">
    <div class="space-y-4 p-5 text-sm text-ngb-text">
      <p v-if="error" role="alert" class="text-ngb-danger">{{ error }}</p>
      <p v-if="uncertain && !busy" class="text-ngb-danger">The previous request was not confirmed. Retry with the same request ID or check history.</p>
      <div v-if="receipt" role="status" class="space-y-4">
        <p class="text-lg font-semibold">Queued for sending</p>
        <p>{{ receipt.deliveryIds.length }} individual messages queued.</p>
        <NgbButton v-if="capabilities.canViewHistory" @click="emit('navigate', historyPath(target))">
          <NgbIcon name="mail" :size="16" />
          Communications
        </NgbButton>
      </div>
      <template v-else-if="preview && current">
        <NgbSelect
          v-if="preview.recipients.length > 1"
          v-model="selected"
          label="Recipient"
          :options="recipientOptions"
        />
        <p class="text-ngb-muted">
          To {{ current.name || current.address || 'Linked recipient' }}
          <span v-if="current.name && current.address">&lt;{{ current.address }}&gt;</span>
          <span v-if="channels.length > 1"> · {{ scenario?.channelLabel ?? channel }}</span>
        </p>
        <h3 v-if="scenario?.subjectLabel && current.subject" class="text-lg font-semibold">{{ current.subject }}</h3>
        <NgbMessagePreview :html="current.html" :text="current.message" />
        <button
          v-for="file in preview.files"
          :key="file.id"
          type="button"
          class="block max-w-full break-words text-left text-[color:var(--ngb-logo)] underline ngb-focus"
          @click="download(file)"
        >
          {{ file.name }} · {{ file.size.toLocaleString() }} bytes
        </button>
      </template>
      <fieldset v-else :disabled="busy" class="space-y-4">
        <NgbSelect
          v-if="channels.length > 1"
          v-model="channel"
          label="Channel"
          :options="channels"
          :disabled="busy"
        />
        <NgbSelect
          v-model="code"
          label="Scenario"
          :options="scenarioOptions"
          :disabled="busy || !scenarios.length"
        />
        <div v-if="scenario?.requiresPeriod" class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <NgbCommunicationDateField v-model="from" label="From" :disabled="busy" />
          <NgbCommunicationDateField v-model="to" label="Through" :disabled="busy" />
        </div>
        <template v-if="prepared">
          <div v-for="(row, index) in drafts" :key="index" class="space-y-3 rounded-[var(--ngb-radius)] border border-ngb-border p-4">
            <label class="flex gap-2 font-medium">
              <input v-model="row.selected" type="checkbox" :disabled="!!row.recipientId && !row.valid" />
              {{ row.recipientId ? row.name || 'Linked recipient' : 'Custom recipient' }}
            </label>
            <p v-if="row.recipientId && (!row.valid || row.address)" :class="row.valid ? 'text-ngb-muted' : 'text-ngb-danger'">
              {{ row.valid ? row.address : 'No valid contact address' }}
            </p>
            <template v-if="!row.recipientId">
              <label class="block">Name<input v-model="row.name" class="field" maxlength="256" /></label>
              <label class="block">Address<input v-model="row.address" class="field" :type="scenario?.addressInputType ?? 'text'" /></label>
            </template>
            <template v-if="row.selected">
              <label v-if="scenario?.subjectLabel" class="block">
                {{ scenario.subjectLabel }}<input v-model="row.subject" class="field" />
              </label>
              <label class="block">Message<textarea v-model="row.message" class="field" rows="6" /></label>
            </template>
          </div>
          <p v-if="!drafts.length" class="text-ngb-muted">No linked recipient available.</p>
          <NgbButton v-if="prepared.manual" @click="manual">Add recipient</NgbButton>
          <div v-if="scenario?.generatedFile || canAttach" class="space-y-3">
            <p class="font-semibold">Attachments · {{ count }} / {{ capabilities.maxAttachments }}</p>
            <p :class="overLimit ? 'text-ngb-danger' : 'text-ngb-muted'">{{ (capabilities.maxBytes - size).toLocaleString() }} bytes remaining</p>
            <p v-if="canAttach && fileError" role="alert" class="text-ngb-danger">{{ fileError }}</p>
            <NgbButton v-if="canAttach && fileError" :disabled="filesLoading" @click="loadFiles">Retry attachments</NgbButton>
            <label v-for="file in canAttach ? attachments : []" :key="file.id" class="flex items-center gap-2">
              <input v-model="selectedFiles" type="checkbox" :value="file.id" />
              {{ file.fileName }} · {{ file.sizeBytes.toLocaleString() }} bytes
            </label>
            <NgbButton v-if="canAttach && fileCursor && !fileError" :disabled="filesLoading" @click="loadFiles">Show more attachments</NgbButton>
            <div v-if="scenario?.generatedFile">
              <NgbButton @click="generate">{{ generated ? 'Regenerate XLSX' : 'Generate XLSX' }}</NgbButton>
              <span v-if="generated" class="ml-2">{{ generated.name }}</span>
            </div>
            <template v-if="canAttach && uploadAllowed">
              <p class="text-xs text-ngb-muted">Uploads stay attached to this object even if you close this window.</p>
              <input ref="fileInput" type="file" hidden @change="selectFile" />
              <NgbButton v-if="completionId" @click="upload()">Retry verification</NgbButton>
              <NgbButton v-else @click="fileInput?.click()">Upload and Attach</NgbButton>
            </template>
          </div>
        </template>
      </fieldset>
    </div>
    <template #footer>
      <div class="flex items-center justify-end gap-3">
        <span v-if="busy" role="status" class="mr-auto text-sm text-ngb-muted">Working…</span>
        <NgbButton v-if="receipt" @click="emit('close')">Done</NgbButton>
        <template v-else-if="preview">
          <NgbButton :disabled="busy" @click="preview = null">Edit</NgbButton>
          <NgbButton variant="primary" :disabled="busy" @click="send">Confirm and queue</NgbButton>
        </template>
        <NgbButton v-else-if="prepared" variant="primary" :disabled="busy || !canPreview" @click="review">Preview</NgbButton>
        <NgbButton v-else variant="primary" :disabled="busy || !canPrepare" @click="prepare">Prepare</NgbButton>
      </div>
    </template>
  </NgbDrawer>
</template>

<style scoped>
.field {
  display: block;
  width: 100%;
  margin-top: 0.375rem;
  padding: 0.5rem 0.75rem;
  border: 1px solid var(--ngb-border);
  border-radius: var(--ngb-radius);
  background: var(--ngb-bg);
  color: inherit;
}
</style>
