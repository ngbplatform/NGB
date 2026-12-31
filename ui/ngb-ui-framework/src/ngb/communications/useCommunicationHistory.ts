import { computed, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { NGB_FEATURES } from '../features/types'
import { useFeatureStore } from '../features/useFeatureStore'
import { useAccessStore } from '../security/useAccessStore'
import { toErrorMessage } from '../utils/errorMessage'
import * as api from './api'
import { download } from './download'
import { historyTarget } from './navigation'
import { createPendingCommands } from './pendingCommands'
import type { CommunicationFile, DeliveryDetails, HistoryPage, Preview, Receipt } from './types'

export function useCommunicationHistory() {
  const access = useAccessStore()
  const features = useFeatureStore()
  const route = useRoute()
  const authorized = computed(() => features.isEnabled(NGB_FEATURES.communications) && access.isActive
    && (access.current?.isBootstrapAdmin || access.hasPermission('system.communications.view')))
  const emptyFilters = {
    search: '', channel: '', source: '', status: '', from: '', through: '',
    sender: '', typeCode: '', template: '', provider: '', files: '', ascending: false,
  }
  const filters = reactive({ ...emptyFilters })
  const page = ref<HistoryPage>({ items: [], nextCursor: null })
  const firstPage = { cursor: null, offset: 0 }
  const cursors = ref<{ cursor: string | null; offset: number }[]>([firstPage])
  const offset = computed(() => cursors.value.at(-1)?.offset ?? 0)
  const loading = ref(false)
  const busy = ref(false)
  const failure = ref('')
  const detailError = ref('')
  const selected = ref('')
  const delivery = ref<DeliveryDetails | null>(null)
  const preview = ref<Preview | null>(null)
  const receipt = ref<Receipt | null>(null)
  const pending = createPendingCommands()
  const uncertain = computed(() => !!preview.value && pending.has(preview.value.confirmation))
  let pageRequest: AbortController | undefined
  let detailRequest: AbortController | undefined
  let activeFilters = ''
  const target = computed(() => historyTarget(route.query))

  function instant(day: string, following: boolean) {
    if (!day) return null
    const date = new Date(day + 'T00:00:00')
    if (following) date.setDate(date.getDate() + 1)
    return date.toISOString()
  }

  async function load(direction: 'previous' | 'next' | 'refresh' = 'refresh') {
    if (!authorized.value || target.value === undefined) return
    const query = {
      target: target.value,
      channel: filters.channel || null,
      source: filters.source || null,
      status: filters.status || null,
      fromUtc: instant(filters.from, false),
      untilUtc: instant(filters.through, true),
      search: filters.search.trim() || null,
      sender: filters.sender.trim() || null,
      template: filters.template.trim() || null,
      typeCode: target.value ? null : filters.typeCode.trim() || null,
      provider: filters.provider.trim() || null,
      hasFiles: filters.files ? filters.files === 'yes' : null,
      ascending: filters.ascending,
    }
    const binding = JSON.stringify(query)
    const stack = activeFilters === binding ? [...cursors.value] : [firstPage]
    if (activeFilters === binding && direction === 'next' && page.value.nextCursor) {
      stack.push({ cursor: page.value.nextCursor, offset: offset.value + page.value.items.length })
    }
    if (direction === 'previous' && stack.length > 1) stack.pop()
    pageRequest?.abort()
    const controller = new AbortController()
    pageRequest = controller
    loading.value = true
    failure.value = ''
    try {
      const response = await api.search({ ...query, cursor: stack.at(-1)?.cursor ?? null }, controller.signal)
      if (controller.signal.aborted) return
      const previous = page.value.items.find(row => row.id === selected.value)
      page.value = response
      activeFilters = binding
      cursors.value = stack
      if (selected.value) {
        const updated = response.items.find(row => row.id === selected.value)
        if (!updated) close()
        else if (!previous || updated.status !== previous.status || updated.attempts !== previous.attempts) {
          void view(updated.id)
        }
      }
    } catch (error) {
      if (controller.signal.aborted) return
      failure.value = toErrorMessage(error, 'Could not load communications.')
      page.value = { items: [], nextCursor: null }
      close()
    } finally {
      if (!controller.signal.aborted) loading.value = false
    }
  }

  function close() {
    detailRequest?.abort()
    selected.value = ''
    delivery.value = null
    detailError.value = ''
    preview.value = null
    receipt.value = null
    busy.value = false
  }

  async function view(id: string) {
    if (!authorized.value || target.value === undefined) return
    close()
    selected.value = id
    detailRequest = new AbortController()
    const signal = detailRequest.signal
    try {
      const result = await api.details(id, signal)
      if (!signal.aborted) delivery.value = result
    } catch (error) {
      if (!signal.aborted) detailError.value = toErrorMessage(error, 'Could not load delivery.')
    }
  }

  async function act(action: 'preview' | 'confirm' | CommunicationFile) {
    const signal = detailRequest?.signal
    if (!signal || busy.value || !authorized.value || !delivery.value) return
    const id = selected.value
    const confirmation = preview.value?.confirmation
    if (typeof action === 'string' && (!delivery.value.canResend || receipt.value)) return
    if (action === 'confirm' && !confirmation) return
    if (action === 'preview' && confirmation) return
    busy.value = true
    detailError.value = ''
    try {
      if (typeof action !== 'string') {
        await download(action, true, signal)
      } else if (action === 'preview') {
        const result = await api.previewResend(id, signal)
        if (!signal.aborted) preview.value = result
      } else if (confirmation) {
        const result = await pending.execute(confirmation, signal, command => api.resend(id, command, signal))
        if (signal.aborted) return
        receipt.value = result
        preview.value = null
      }
    } catch (error) {
      if (!signal.aborted) detailError.value = toErrorMessage(error, 'Could not complete the request.')
    } finally {
      if (!signal.aborted) busy.value = false
    }
  }

  function reset() {
    pageRequest?.abort()
    page.value = { items: [], nextCursor: null }
    activeFilters = ''
    cursors.value = [firstPage]
    loading.value = false
    failure.value = ''
    close()
  }

  const initialized = ref(false)

  onMounted(async () => {
    await Promise.all([features.load(), access.load()])
    initialized.value = true
  })

  // The general view permission can survive a change to the scope of visible
  // objects, users or attachments. Scope every response to its access snapshot.
  const profile = computed(() => ({
    access: access.current,
    version: access.current?.accessVersion,
    user: access.current?.userId,
    subject: access.current?.authSubject,
  }))

  watch([initialized, authorized, profile, () => route.fullPath], ([ready, allowed, current], [, , previous]) => {
    if (!ready) return
    reset()
    if (!allowed || current !== previous) {
      pending.clear()
      Object.assign(filters, emptyFilters)
    }
    if (!allowed) failure.value = 'The Communications page is unavailable for this account.'
    else if (target.value === undefined) failure.value = 'Invalid communications history object filter.'
    else void load()
  })

  onUnmounted(() => {
    pageRequest?.abort()
    detailRequest?.abort()
  })

  return {
    authorized, target, filters, loading, page, cursors, offset, selected, failure, load,
    delivery, detailError, busy, preview, receipt, uncertain, view, act, close,
  }
}
