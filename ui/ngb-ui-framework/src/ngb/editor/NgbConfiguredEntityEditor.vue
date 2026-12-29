<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type {
  CatalogItemDto,
  CatalogTypeMetadataDto,
  DocumentDto,
  DocumentEffectsDto,
  DocumentStatus,
  DocumentTypeMetadataDto,
} from '../api/contracts'
import { useLookupStore } from '../lookup/store'
import type { EntityFormModel, RecordPayload } from '../metadata/types'
import { useMetadataStore } from '../metadata/store'
import { useToasts } from '../primitives/toast'
import { navigateBack } from '../router/backNavigation'
import { clonePlainData } from '../utils/clone'
import { stableStringify } from '../utils/stableValue'
import NgbEntityEditor from './NgbEntityEditor.vue'
import { buildCatalogFullPageUrl } from './catalogNavigation'
import type {
  ConfiguredEntityEditorConfiguration,
  ConfiguredEntityEditorDocumentPartErrors,
} from './configuredEntityEditor'
import { normalizeDocumentStatusValue } from './documentStatus'
import { buildDocumentFullPageUrl, resolveNavigateOnCreate } from './documentNavigation'
import {
  humanizeEntityEditorFieldKey,
  isEntityEditorFormIssuePath,
  normalizeEntityEditorError,
  type EditorErrorIssue,
  type EditorErrorState,
} from './entityEditorErrors'
import {
  useEntityEditorPersistence,
  type ConfiguredEntityEditorPersistenceContext,
} from './entityEditorPersistence'
import { runEntityEditorAction, type EntityEditorRenderExtension } from './extensions'
import type {
  EditorChangeReason,
  EditorKind,
  EditorMode,
  EntityEditorFlags,
  EntityEditorHandle,
} from './types'
import { useConfiguredEntityEditorDocumentActions } from './useConfiguredEntityEditorDocumentActions'
import { useEntityEditorBusinessContext } from './useEntityEditorBusinessContext'
import { useEntityEditorCapabilities } from './useEntityEditorCapabilities'
import { useEntityEditorCommandPalette } from './useEntityEditorCommandPalette'
import { useEntityEditorHeaderActions } from './useEntityEditorHeaderActions'
import { useEntityEditorLeaveGuard } from './useEntityEditorLeaveGuard'
import { useEntityEditorLifecycleConfirmations } from './useEntityEditorLifecycleConfirmations'
import { useEntityEditorNavigationActions } from './useEntityEditorNavigationActions'
import { useEntityEditorOutputs } from './useEntityEditorOutputs'
import { useEntityEditorPageActions } from './useEntityEditorPageActions'

const props = withDefaults(
  defineProps<{
    kind: EditorKind
    typeCode: string
    id?: string | null
    mode?: EditorMode
    canBack?: boolean
    initialFields?: EntityFormModel | null
    initialParts?: RecordPayload['parts'] | null
    expandTo?: string | null
    compactTo?: string | null
    closeTo?: string | null
    navigateOnCreate?: boolean
    configuration: ConfiguredEntityEditorConfiguration
  }>(),
  {
    mode: 'page',
    canBack: true,
    initialFields: null,
    initialParts: null,
    expandTo: null,
    compactTo: null,
    closeTo: null,
    navigateOnCreate: undefined,
  },
)

const emit = defineEmits<{
  (e: 'created', id: string): void
  (e: 'saved'): void
  (e: 'changed', reason?: EditorChangeReason): void
  (e: 'deleted'): void
  (e: 'state', value: { title: string; subtitle?: string }): void
  (e: 'flags', value: EntityEditorFlags): void
  (e: 'close'): void
}>()

const route = useRoute()
const router = useRouter()
const metaStore = useMetadataStore()
const lookupStore = useLookupStore()
const toasts = useToasts()

const editorKind = computed(() => props.kind)
const editorTypeCode = computed(() => props.typeCode)
const editorMode = computed(() => props.mode)
const editorInitialFields = computed(() => props.initialFields)
const editorInitialParts = computed(() => props.initialParts)
const editorExpandTo = computed(() => props.expandTo)
const editorCompactTo = computed(() => props.compactTo)
const editorCloseTo = computed(() => props.closeTo)
const editorNavigateOnCreate = computed(() => props.navigateOnCreate)

const currentId = ref<string | null>(props.id ?? null)
watch(
  () => props.id,
  (value) => {
    currentId.value = value ?? null
  },
)

const isNew = computed(() => !currentId.value)
const loading = ref(false)
const saving = ref(false)
const editorShellRef = ref<{
  focusField?: (path: string) => boolean
  focusFirstError?: (keys: string[]) => boolean
  getContentActionGroups?: EntityEditorHandle['getContentActionGroups']
  handleContentAction?: EntityEditorHandle['handleContentAction']
} | null>(null)

const catalogMeta = ref<CatalogTypeMetadataDto | null>(null)
const docMeta = ref<DocumentTypeMetadataDto | null>(null)
const metadata = computed<CatalogTypeMetadataDto | DocumentTypeMetadataDto | null>(() =>
  editorKind.value === 'catalog' ? catalogMeta.value : docMeta.value,
)

const catalogItem = ref<CatalogItemDto | null>(null)
const doc = ref<DocumentDto | null>(null)
const docEffects = ref<DocumentEffectsDto | null>(null)
const model = ref<EntityFormModel>({})
const partsModel = ref<RecordPayload['parts'] | null>(clonePlainData(props.initialParts ?? null))
const currentIdValue = computed(() => currentId.value)

const status = computed<DocumentStatus>(() => normalizeDocumentStatusValue(doc.value?.status ?? 1))
const isDraft = computed(() => status.value === 1)
const isDeletedStatus = computed(() => status.value === 3)

const isMarkedForDeletion = computed(() => {
  if (editorKind.value === 'catalog') {
    return !!(catalogItem.value?.isMarkedForDeletion || catalogItem.value?.isDeleted)
  }

  return !!doc.value?.isMarkedForDeletion || isDeletedStatus.value
})

const { currentEditorContext } = useEntityEditorBusinessContext({
  kind: editorKind,
  typeCode: editorTypeCode,
  model,
  docMeta,
  loading,
  isNew,
  isDraft,
  isMarkedForDeletion,
})

const {
  canOpenAudit,
  canShareLink,
  canOpenEffectsPage,
  canOpenDocumentFlowPage,
  canPrintDocument,
  canMarkForDeletion,
  canUnmarkForDeletion,
  canDelete,
  canSave,
  documentStatusLabel,
  documentStatusTone,
  title,
  subtitle,
  auditEntityKind,
  auditEntityId,
  auditEntityTitle,
  isReadOnly,
} = useEntityEditorCapabilities({
  kind: editorKind,
  currentId,
  metadata,
  model,
  loading,
  saving,
  isNew,
  isDraft,
  isMarkedForDeletion,
  status,
})

const fieldLabels = computed<Record<string, string>>(() => {
  const labels: Record<string, string> = {}

  for (const section of metadata.value?.form?.sections ?? []) {
    for (const row of section.rows) {
      for (const field of row.fields) {
        if (field.key && typeof field.label === 'string' && field.label.trim().length > 0) {
          labels[field.key] = field.label
        }
      }
    }
  }

  return labels
})

const error = ref<EditorErrorState | null>(null)

function resolveIssueLabel(path: string): string {
  const raw = path.trim()
  if (isEntityEditorFormIssuePath(raw)) return 'Validation'
  return fieldLabels.value[raw] ?? humanizeEntityEditorFieldKey(raw)
}

function normalizeEditorError(cause: unknown): EditorErrorState {
  return normalizeEntityEditorError(cause, { resolveIssueLabel })
}

const displayedError = computed(() => error.value)

const inlineFieldErrors = computed<Record<string, string>>(() => {
  const result: Record<string, string> = {}

  for (const issue of displayedError.value?.issues ?? []) {
    if (isEntityEditorFormIssuePath(issue.path)) continue
    if (issue.scope !== 'field') continue
    if (!(issue.path in fieldLabels.value)) continue
    if (result[issue.path]) continue

    const first = issue.messages.find((message) => typeof message === 'string' && message.trim().length > 0)
    if (first) result[issue.path] = first
  }

  return result
})

const partErrors = computed<ConfiguredEntityEditorDocumentPartErrors>(() => {
  const result: ConfiguredEntityEditorDocumentPartErrors = {}

  for (const issue of displayedError.value?.issues ?? []) {
    const match = /^parts\.([^.]+)\.rows\[(\d+)\]\.([^.]+)$/.exec(issue.path)
    if (!match) continue

    const [, partCode, rowIndexRaw, fieldKey] = match
    const rowIndex = Number.parseInt(rowIndexRaw, 10)
    const message = issue.messages.find((entry) => typeof entry === 'string' && entry.trim().length > 0)
    if (!Number.isFinite(rowIndex) || !message) continue

    result[partCode] ??= {}
    result[partCode][rowIndex] ??= {}
    result[partCode][rowIndex][fieldKey] ??= message
  }

  return result
})

const bannerIssues = computed<EditorErrorIssue[]>(() => displayedError.value?.issues ?? [])

function focusFirstValidationError(state: EditorErrorState) {
  for (const issue of state.issues) {
    if (isEntityEditorFormIssuePath(issue.path)) continue
    if (editorShellRef.value?.focusField?.(issue.path)) return
  }

  const keys = Object.keys(inlineFieldErrors.value)
  if (keys.length > 0) {
    void editorShellRef.value?.focusFirstError?.(keys)
  }
}

function setEditorError(value: EditorErrorState | null) {
  error.value = value
  if (!value) return

  void nextTick(() => {
    focusFirstValidationError(value)
  })
}

const initialSnapshot = ref('')
const currentSnapshot = computed(() =>
  stableStringify({
    fields: model.value,
    parts: partsModel.value,
  }),
)
const isDirty = computed(() => initialSnapshot.value !== '' && currentSnapshot.value !== initialSnapshot.value)

const {
  leaveOpen,
  requestNavigate,
  requestClose,
  confirmLeave,
  cancelLeave,
} = useEntityEditorLeaveGuard({
  isDirty,
  loading,
  saving,
  router,
  onClose: () => emit('close'),
})

function resetInitialSnapshot() {
  initialSnapshot.value = stableStringify({
    fields: model.value,
    parts: partsModel.value,
  })
}

const persistenceContext: ConfiguredEntityEditorPersistenceContext = {
  kind: editorKind,
  typeCode: editorTypeCode,
  currentId,
  isNew,
  metadata,
  catalogMeta,
  docMeta,
  catalogItem,
  doc,
  docEffects,
  model,
  partsModel,
  lookupStore,
  initialFields: editorInitialFields,
  initialParts: editorInitialParts,
  currentEditorContext,
  resetInitialSnapshot,
  setEditorError,
  ensureCatalogMetadata: (typeCode) => metaStore.ensureCatalogType(typeCode),
  ensureDocumentMetadata: (typeCode) => metaStore.ensureDocumentType(typeCode),
  onCreated: async (id) => {
    emit('created', id)
    if (!resolveNavigateOnCreate(editorNavigateOnCreate.value, editorMode.value)) return
    const url = editorKind.value === 'catalog'
      ? buildCatalogFullPageUrl(editorTypeCode.value, id)
      : buildDocumentFullPageUrl(editorTypeCode.value, id)
    await router.replace(url)
  },
  onSaved: async () => {
    if (editorKind.value === 'document') await refreshDocumentActions()
    emit('saved')
  },
}

const {
  load,
  save,
  markForDeletion: persistMarkForDeletion,
  unmarkForDeletion: persistUnmarkForDeletion,
  deleteEntity,
  loadDocumentEffectsSnapshot,
} = useEntityEditorPersistence({
  kind: editorKind,
  typeCode: editorTypeCode,
  metadata,
  loading,
  saving,
  canSave,
  canMarkForDeletion,
  canUnmarkForDeletion,
  canDelete,
  isNew,
  setEditorError,
  normalizeEditorError,
  emitChanged: (reason) => emit('changed', reason),
  emitDeleted: () => emit('deleted'),
  onMarkedForDeletion: () => toasts.push({ title: 'Deleted', message: 'Record marked for deletion.', tone: 'warn' }),
  onUnmarkedForDeletion: () => toasts.push({ title: 'Restored', message: 'Record restored.', tone: 'success' }),
  adapters: {
    catalog: props.configuration.createCatalogPersistence(persistenceContext),
    document: props.configuration.createDocumentPersistence(persistenceContext),
  },
})

const {
  markConfirmOpen,
  markConfirmMessage,
  requestMarkForDeletion,
  cancelMarkForDeletion,
  confirmMarkForDeletion,
} = useEntityEditorLifecycleConfirmations({
  kind: editorKind,
  isDirty,
  canMarkForDeletion,
  onMarkForDeletion: persistMarkForDeletion,
})

const {
  auditOpen,
  fallbackCloseTarget,
  copyShareLink,
  copyDocument,
  openDocumentPrintPage,
  openAuditLog,
  closeAuditLog,
  openDocumentEffectsPage,
  openDocumentFlowPage,
  openFullPage,
  openCompactPage,
  closePage,
} = useEntityEditorNavigationActions({
  kind: editorKind,
  typeCode: editorTypeCode,
  mode: editorMode,
  compactTo: editorCompactTo,
  expandTo: editorExpandTo,
  closeTo: editorCloseTo,
  currentId,
  metadata,
  docMeta,
  model,
  loading,
  saving,
  canOpenAudit,
  canPrintDocument,
  canOpenDocumentFlowPage,
  canOpenEffectsPage,
  requestNavigate,
  requestClose,
  router,
  route,
  toasts,
  buildCopyParts: () => clonePlainData(partsModel.value ?? null),
})

function toggleMarkForDeletion() {
  if (editorKind.value === 'document') {
    if (isDocumentActionAllowed('unmark_for_deletion')) requestDocumentAction('unmark_for_deletion')
    else requestDocumentAction('mark_for_deletion')
    return
  }
  if (canUnmarkForDeletion.value) void persistUnmarkForDeletion()
  else if (canMarkForDeletion.value) requestMarkForDeletion()
}

function togglePost() {
  if (isDocumentActionAllowed('unpost')) requestDocumentAction('unpost')
  else requestDocumentAction('post')
}

const {
  documentLifecycleActions,
  extraPrimaryActions: configuredDocumentPrimaryActions,
  extraMoreActionGroups: configuredDocumentMoreActionGroups,
  handleConfiguredAction,
  requestDocumentAction,
  isDocumentActionAllowed,
  confirmation: documentActionConfirmation,
  cancelDocumentActionConfirmation,
  confirmDocumentAction,
  executingDocumentAction,
  refreshDocumentActions,
} = useConfiguredEntityEditorDocumentActions({
  kind: editorKind,
  typeCode: editorTypeCode,
  currentId: currentIdValue,
  loading: computed(() => loading.value),
  saving: computed(() => saving.value),
  requestNavigate,
  setEditorError,
  normalizeEditorError,
  localActionHandlers: {
    view_effects: openDocumentEffectsPage,
    view_flow: openDocumentFlowPage,
    view_audit: openAuditLog,
    print: openDocumentPrintPage,
  },
  beforeExecute: async (actionCode) => {
    if (!isDirty.value) return true
    if (actionCode !== 'post') {
      setEditorError({ summary: 'Save your changes before running this action.', issues: [] })
      return false
    }
    await save()
    return { proceed: !error.value && !isDirty.value, refreshState: true }
  },
  applyActionDocument: (document) => {
    doc.value = document
    model.value = { ...(document.payload?.fields ?? {}) }
    if (document.payload?.parts !== undefined) partsModel.value = clonePlainData(document.payload.parts)
    resetInitialSnapshot()
    emit('changed')
  },
  onCommandCompleted: (label) => toasts.push({ title: label, message: 'Action completed.', tone: 'success' }),
})

const canPost = computed(() => isDocumentActionAllowed('post'))
const canUnpost = computed(() => isDocumentActionAllowed('unpost'))

async function markForDeletion() {
  if (editorKind.value === 'document') {
    requestDocumentAction('mark_for_deletion')
    return
  }
  await persistMarkForDeletion()
}

async function unmarkForDeletion() {
  if (editorKind.value === 'document') {
    requestDocumentAction('unmark_for_deletion')
    return
  }
  await persistUnmarkForDeletion()
}

async function post() {
  requestDocumentAction('post')
}

async function unpost() {
  requestDocumentAction('unpost')
}

watch(status, () => {
  if (editorKind.value !== 'document' || !currentId.value) return
  void refreshDocumentActions().catch((cause) => {
    setEditorError(normalizeEditorError(cause))
  })
})

const {
  documentPrimaryActions,
  documentMoreActionGroups,
  handleDocumentHeaderAction,
} = useEntityEditorHeaderActions({
  kind: editorKind,
  mode: editorMode,
  compactTo: editorCompactTo,
  expandTo: editorExpandTo,
  currentId: currentIdValue,
  loading: computed(() => loading.value),
  saving: computed(() => saving.value || executingDocumentAction.value),
  isNew,
  isMarkedForDeletion,
  canSave,
  canShareLink,
  onOpenCompactPage: openCompactPage,
  onOpenFullPage: openFullPage,
  onCopyDocument: copyDocument,
  onSave: save,
  onCopyShareLink: copyShareLink,
  documentLifecycleActions,
  extraPrimaryActions: configuredDocumentPrimaryActions,
  extraMoreActionGroups: configuredDocumentMoreActionGroups,
  onUnhandledAction: (action) => {
    handleConfiguredAction(action)
  },
})

useEntityEditorCommandPalette({
  mode: editorMode,
  kind: editorKind,
  typeCode: editorTypeCode,
  currentId: currentIdValue,
  title,
  isDocumentActionAllowed,
  requestDocumentAction,
})

const pageActions = useEntityEditorPageActions({
  kind: editorKind,
  mode: editorMode,
  compactTo: editorCompactTo,
  loading: computed(() => loading.value),
  saving: computed(() => saving.value),
  isNew,
  isMarkedForDeletion,
  canSave,
  canShareLink,
  canOpenAudit,
  canMarkForDeletion,
  canUnmarkForDeletion,
})

const pageActionHandlers = {
  openCompactPage,
  copyShareLink: async () => {
    await copyShareLink()
  },
  openAuditLog,
  toggleMarkForDeletion,
  save: async () => {
    await save()
  },
}

function handleHeaderAction(action: string) {
  if (editorKind.value === 'document') {
    handleDocumentHeaderAction(action)
    return
  }

  runEntityEditorAction(action, pageActionHandlers)
}

const { flags } = useEntityEditorOutputs({
  emit,
  title,
  subtitle,
  isDirty,
  loading: computed(() => loading.value),
  saving: computed(() => saving.value),
  canExpand: computed(() => !!props.expandTo),
  canDelete,
  canMarkForDeletion,
  canUnmarkForDeletion,
  canPost,
  canUnpost,
  canOpenAudit,
  canShareLink,
  canSave,
})

watch(
  () => [editorKind.value, editorTypeCode.value, currentId.value],
  () => void load(),
  { immediate: true },
)

const afterFormExtensions = computed<EntityEditorRenderExtension[]>(() => {
  if (!(editorKind.value === 'document' && (docMeta.value?.parts?.length ?? 0) > 0 && !loading.value)) {
    return []
  }

  return [{
    key: props.configuration.documentPartsExtensionKey,
    component: props.configuration.documentPartsEditor,
    props: {
      entityTypeCode: editorTypeCode.value,
      parts: docMeta.value!.parts!,
      modelValue: partsModel.value,
      documentModel: model.value,
      'onUpdate:modelValue': (value: RecordPayload['parts'] | null) => {
        partsModel.value = value
      },
      readonly: isReadOnly.value || executingDocumentAction.value,
      behavior: props.configuration.metadataFormBehavior,
      errors: partErrors.value,
    },
  }]
})

const exposedHandle = {
  save,
  load,
  openFullPage,
  openCompactPage,
  closePage,
  toggleMarkForDeletion,
  togglePost,
  markForDeletion,
  unmarkForDeletion,
  deleteEntity,
  post,
  unpost,
  getDocumentEffects: () => docEffects.value,
  reloadDocumentEffects: async () => {
    if (editorKind.value !== 'document' || !currentId.value) return null
    await loadDocumentEffectsSnapshot(editorTypeCode.value, currentId.value)
    return docEffects.value
  },
  copyShareLink,
  copyDocument,
  printDocument: openDocumentPrintPage,
  openAuditLog,
  openAudit: openAuditLog,
  closeAuditLog,
  getIsDirty: () => isDirty.value,
  getCanSave: () => canSave.value,
  getFlags: () => flags.value,
  getContentActionGroups: () => editorShellRef.value?.getContentActionGroups?.() ?? [],
  handleContentAction: (action: string) => editorShellRef.value?.handleContentAction?.(action) ?? false,
} satisfies EntityEditorHandle<DocumentEffectsDto | null>

defineExpose(exposedHandle)
</script>

<template>
  <NgbEntityEditor
    ref="editorShellRef"
    :kind="kind"
    :mode="mode"
    :can-back="canBack"
    :title="title"
    :object-display="(kind === 'catalog' ? catalogItem : doc)?.display"
    :subtitle="subtitle"
    :document-status-label="documentStatusLabel"
    :document-status-tone="documentStatusTone"
    :loading="loading"
    :saving="saving || executingDocumentAction"
    :page-actions="pageActions"
    :document-primary-actions="documentPrimaryActions"
    :document-more-action-groups="documentMoreActionGroups"
    :is-new="isNew"
    :is-marked-for-deletion="isMarkedForDeletion"
    :displayed-error="displayedError"
    :banner-issues="bannerIssues"
    :form="metadata?.form ?? null"
    :model="model"
    :entity-type-code="typeCode"
    :status="kind === 'document' ? status : undefined"
    :is-read-only="isReadOnly || executingDocumentAction"
    :errors="inlineFieldErrors"
    :after-form-extensions="afterFormExtensions"
    :dialog-extensions="[]"
    :audit-open="auditOpen"
    :audit-entity-kind="auditEntityKind"
    :audit-entity-id="auditEntityId"
    :is-dirty="isDirty"
    :audit-entity-title="auditEntityTitle"
    :leave-open="leaveOpen"
    :mark-confirm-open="markConfirmOpen"
    :mark-confirm-message="markConfirmMessage"
    :document-action-confirmation="documentActionConfirmation"
    @back="navigateBack(router, route, props.closeTo ?? fallbackCloseTarget)"
    @close="closePage"
    @action="handleHeaderAction"
    @navigate="requestNavigate"
    @closeAuditLog="closeAuditLog"
    @cancelLeave="cancelLeave"
    @confirmLeave="confirmLeave"
    @cancelMarkForDeletion="cancelMarkForDeletion"
    @confirmMarkForDeletion="confirmMarkForDeletion"
    @cancelDocumentAction="cancelDocumentActionConfirmation"
    @confirmDocumentAction="confirmDocumentAction"
  />
</template>
