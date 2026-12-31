import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { contentApi } from '../business-objects/api'
import type { Attachment, BusinessObjectRef } from '../business-objects/types'
import { useAttachmentUpload } from '../business-objects/useAttachmentUpload'
import { toErrorMessage } from '../utils/errorMessage'
import * as api from './api'
import { download } from './download'
import { createPendingCommands, type PendingCommands } from './pendingCommands'
import type { CommunicationCapabilities, CommunicationFile, Draft, Prepared, Preview, PreviewRequest, Receipt } from './types'

export type ComposerOptions = {
  target: BusinessObjectRef
  capabilities: CommunicationCapabilities
  uploadAllowed: boolean
  pending?: PendingCommands
}

type EditableRecipient = Draft & { selected: boolean }

export function useCommunicationComposer(options: ComposerOptions, attachmentsChanged: () => void) {
  // A host can recreate its target prop on every render. The editor remounts
  // this composer when the actual object identity changes.
  const target = { ...options.target }
  const channels = computed(() => {
    const labels = new Map(options.capabilities.scenarios.map(item => [item.channel, item.channelLabel ?? item.channel]))
    return Array.from(labels, ([value, label]) => ({ value, label }))
  })
  const channel = ref(channels.value[0]?.value ?? '')
  const scenarios = computed(() => options.capabilities.scenarios.filter(item => item.channel === channel.value))
  const code = ref(scenarios.value[0]?.code ?? '')
  const scenario = computed(() => scenarios.value.find(item => item.code === code.value))
  const from = ref('')
  const to = ref('')
  const prepared = ref<Prepared | null>(null)
  const drafts = ref<EditableRecipient[]>([])
  const attachments = ref<Attachment[]>([])
  const fileCursor = ref<string | null>(null)
  const filesLoaded = ref(false)
  const filesLoading = ref(false)
  const fileError = ref('')
  const selectedFiles = ref<string[]>([])
  const generated = ref<CommunicationFile | null>(null)
  const preview = ref<Preview | null>(null)
  const receipt = ref<Receipt | null>(null)
  const selected = ref(0)
  const busy = ref(false)
  const error = ref('')
  const pending = options.pending ?? createPendingCommands()
  const uncertain = computed(() => !!preview.value && pending.has(preview.value.confirmation))
  const controller = new AbortController()
  const signal = controller.signal
  const transfer = useAttachmentUpload()
  const canAttach = computed(() => options.capabilities.canAttach && scenario.value?.allowsAttachments === true)
  const parameters = computed(() => ({
    target,
    definition: code.value,
    from: scenario.value?.requiresPeriod ? from.value || null : null,
    to: scenario.value?.requiresPeriod ? to.value || null : null,
  }))
  const size = computed(() => {
    const ids = new Set(selectedFiles.value)
    return attachments.value.reduce((sum, file) => ids.has(file.id) ? sum + file.sizeBytes : sum, generated.value?.size ?? 0)
  })
  const count = computed(() => selectedFiles.value.length + Number(!!generated.value))
  const overLimit = computed(() => size.value > options.capabilities.maxBytes || count.value > options.capabilities.maxAttachments)
  const request = computed<PreviewRequest | null>(() => {
    if (!prepared.value) return null
    return {
      scenario: parameters.value,
      version: prepared.value.version,
      recipients: drafts.value.filter(row => row.selected).map(({ recipientId, address, name, subject, message }) =>
        ({ recipientId, address, name, subject, message })),
      attachments: [...selectedFiles.value],
      generatedFileId: generated.value?.id ?? null,
    }
  })
  const current = computed(() => preview.value?.recipients[selected.value])
  const canPrepare = computed(() => !!scenario.value
    && (!scenario.value.requiresPeriod || (!!from.value && !!to.value && from.value <= to.value)))
  const canPreview = computed(() => !!request.value?.recipients.length && !overLimit.value
    && (!scenario.value?.generatedFileRequired || !!generated.value))

  watch(channel, () => {
    code.value = scenarios.value[0]?.code ?? ''
    from.value = ''
    to.value = ''
    transfer.completionId.value = null
  }, { flush: 'sync' })

  watch([channel, code, from, to], () => {
    prepared.value = null
    generated.value = null
    drafts.value = []
    selectedFiles.value = []
    error.value = ''
  }, { flush: 'sync' })

  watch(request, () => {
    preview.value = null
    selected.value = 0
  }, { flush: 'sync' })

  async function perform(action: () => Promise<void>) {
    if (busy.value || signal.aborted || receipt.value) return
    busy.value = true
    error.value = ''
    try {
      await action()
    } catch (cause) {
      if (!signal.aborted) error.value = toErrorMessage(cause, 'Could not complete the communication request.')
    } finally {
      busy.value = false
      transfer.uploadPhase.value = ''
    }
  }

  async function loadFiles() {
    if (!canAttach.value || filesLoading.value || signal.aborted) return
    filesLoading.value = true
    fileError.value = ''
    try {
      const page = await contentApi.attachments(target, fileCursor.value, signal)
      signal.throwIfAborted()
      const existing = new Set(attachments.value.map(file => file.id))
      attachments.value.push(...page.items.filter(file => !existing.has(file.id)))
      fileCursor.value = page.nextCursor
      filesLoaded.value = true
    } catch (cause) {
      if (!signal.aborted) fileError.value = toErrorMessage(cause, 'Could not load attachments.')
    } finally {
      filesLoading.value = false
    }
  }

  async function prepare() {
    if (!canPrepare.value || prepared.value) return
    const scenario = parameters.value
    const result = await api.prepare(scenario, signal)
    if (signal.aborted || parameters.value !== scenario) return
    drafts.value = result.recipients.map(item => ({ ...item, selected: item.valid }))
    prepared.value = result
    if (canAttach.value && !filesLoaded.value) void loadFiles()
  }

  function manual() {
    if (!prepared.value?.manual || busy.value) return
    drafts.value.push({ ...prepared.value.manual, selected: true })
  }

  function upload(file?: File) {
    if (!canAttach.value || !options.uploadAllowed) return
    return perform(async () => {
      if (file && (file.size + size.value > options.capabilities.maxBytes || count.value >= options.capabilities.maxAttachments)) {
        throw new Error('This file exceeds the remaining attachment allowance.')
      }
      const attachment = file
        ? await transfer.upload(target, file, signal)
        : await transfer.complete(signal)
      if (!attachment || signal.aborted) return
      if (!attachments.value.some(item => item.id === attachment.id)) attachments.value.push(attachment)
      if (!selectedFiles.value.includes(attachment.id)) selectedFiles.value.push(attachment.id)
      attachmentsChanged()
    })
  }

  async function generate() {
    if (!scenario.value?.generatedFile || !prepared.value) return
    const scenarioParameters = parameters.value
    const file = await api.generate(scenarioParameters, signal)
    if (!signal.aborted && parameters.value === scenarioParameters) generated.value = file
  }

  async function review() {
    const draft = request.value
    if (!draft || !canPreview.value || preview.value) return
    const result = await api.preview(draft, signal)
    if (signal.aborted || request.value !== draft) return
    preview.value = result
    selected.value = 0
  }

  async function send() {
    const draft = request.value
    if (!preview.value || !draft) return
    const result = await pending.execute(preview.value.confirmation, signal, command =>
      api.send({ request: draft, ...command }, signal))
    if (!signal.aborted) receipt.value = result
  }

  onBeforeUnmount(() => controller.abort())

  return {
    channels, channel, scenarios, code, scenario, from, to, prepared, drafts, attachments, fileCursor, selectedFiles,
    generated, preview, receipt, selected, busy, error, current, canPrepare, canPreview, uncertain,
    canAttach, count, size, overLimit, fileError, filesLoading, loadFiles, manual, upload,
    completionId: transfer.completionId,
    prepare: () => perform(prepare),
    generate: () => perform(generate),
    review: () => perform(review),
    send: () => perform(send),
    download: (file: CommunicationFile) => perform(() => download(file, false, signal)),
  }
}
