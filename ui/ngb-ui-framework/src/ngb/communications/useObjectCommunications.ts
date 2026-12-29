import { ref, watch } from 'vue'
import type { BusinessObjectRef } from '../business-objects/types'
import { NGB_FEATURES } from '../features/types'
import { useFeatureStore } from '../features/useFeatureStore'
import { useAccessStore } from '../security/useAccessStore'
import { capabilities } from './api'
import { createPendingCommands } from './pendingCommands'
import type { CommunicationCapabilities } from './types'

type ObjectContext = {
  target: BusinessObjectRef
  dirty?: boolean
  objectBusy?: boolean
  revision?: unknown
}

export function useObjectCommunications(props: ObjectContext) {
  const access = useAccessStore()
  const features = useFeatureStore()
  const communications = ref<CommunicationCapabilities | null>(null)
  const composing = ref<string | null>(null)
  const pending = createPendingCommands()

  watch(() => props.dirty, dirty => {
    if (dirty) composing.value = null
  })

  const context = [
    () => features.isEnabled(NGB_FEATURES.communications),
    () => access.current,
    () => access.current?.accessVersion,
    () => access.current?.authSubject,
    () => access.current?.userId,
    () => props.target.kind,
    () => props.target.typeCode,
    () => props.target.id,
  ]

  watch(context, () => pending.clear())

  watch([
    ...context,
    () => props.revision,
    () => props.objectBusy,
  ], async (_, __, cleanup) => {
    composing.value = null
    communications.value = null
    if (props.objectBusy || !features.isEnabled(NGB_FEATURES.communications) || !access.isActive) return
    const kind = props.target.kind === 'CatalogItem' ? 'catalog' : 'document'
    const prefix = kind + '.' + props.target.typeCode + '.'
    if (!access.current?.isBootstrapAdmin
      && !access.hasPermission(prefix + 'send_communication')
      && !access.hasPermission(prefix + 'view_communications')) return

    const request = new AbortController()
    cleanup(() => request.abort())
    try {
      const result = await capabilities(props.target, request.signal)
      if (!request.signal.aborted) communications.value = result
    } catch {
      // Optional actions stay hidden when the object cannot be resolved.
    }
  }, { immediate: true })

  return { communications, composing, pending }
}
