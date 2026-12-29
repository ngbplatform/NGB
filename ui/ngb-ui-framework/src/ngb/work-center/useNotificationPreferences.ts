import { computed, onMounted, onScopeDispose, ref } from 'vue'
import type { NotificationDeliveryPreference } from './types'
import { useWorkCenterPreferences } from './useWorkCenter'

const maxUpdates = 500

type Preferences = {
  mode: 'delivery' | 'legacy'
  items: NotificationDeliveryPreference[]
  initial: Map<string, boolean>
}

function key(item: NotificationDeliveryPreference) {
  return item.code + ':' + item.channel
}

function message(cause: unknown) {
  return cause instanceof Error ? cause.message : 'Unable to update Work Center preferences.'
}

export function useNotificationPreferences() {
  const gateway = useWorkCenterPreferences()
  const state = ref<Preferences | null>(null)
  const loading = ref(false)
  const saving = ref(false)
  const error = ref('')
  const reloadRequired = ref(false)
  let generation = 0

  async function read(current: number, previous?: Preferences) {
    loading.value = true
    error.value = ''
    try {
      const delivery = gateway.loadDelivery && gateway.saveDelivery
        && (!gateway.deliveryEnabled || await gateway.deliveryEnabled())
      if (current !== generation) return

      const mode = delivery ? 'delivery' : 'legacy'
      const rows = delivery
        ? await gateway.loadDelivery!()
        : (await gateway.load()).map(item => ({ ...item, version: 0 }))
      if (current !== generation) return

      const items: NotificationDeliveryPreference[] = rows.map(item => ({ ...item }))
      const initial = new Map(items.map(item => [key(item), item.isEnabled]))
      // Reapply only edits that have not been acknowledged by a successful batch.
      if (previous?.mode === mode) {
        const edits = new Map(previous.items
          .filter(item => item.isEnabled !== previous.initial.get(key(item)))
          .map(item => [key(item), item.isEnabled]))
        for (const item of items) {
          const edit = edits.get(key(item))
          if (edit === undefined || item.isMandatory || !item.userCanDisable) continue
          if (!edit || !item.unavailableReason) item.isEnabled = edit
        }
      }
      state.value = { mode, items, initial }
      reloadRequired.value = false
    } catch (cause) {
      if (current !== generation) return
      error.value = message(cause)
      reloadRequired.value = true
    } finally {
      if (current === generation) loading.value = false
    }
  }

  async function reload() {
    if (loading.value || saving.value) return
    await read(generation, state.value ?? undefined)
  }

  async function save() {
    const snapshot = state.value
    if (!snapshot || saving.value || loading.value || reloadRequired.value) return
    const current = generation
    const changed = snapshot.items.filter(item => item.isEnabled !== snapshot.initial.get(key(item)))
    saving.value = true
    error.value = ''
    try {
      for (let offset = 0; offset < changed.length; offset += maxUpdates) {
        const batch = changed.slice(offset, offset + maxUpdates)
        if (snapshot.mode === 'delivery') {
          await gateway.saveDelivery!(batch.map(({ code, channel, isEnabled, version }) => ({
            code,
            channel,
            isEnabled,
            version,
          })))
        } else {
          await gateway.save(batch.map(({ code, isEnabled }) => ({ code, channel: 'InApp', isEnabled })))
        }
        if (current !== generation) return
        for (const item of batch) snapshot.initial.set(key(item), item.isEnabled)
      }
      await read(current)
    } catch (cause) {
      if (current !== generation) return
      error.value = message(cause)
      reloadRequired.value = true
    } finally {
      if (current === generation) saving.value = false
    }
  }

  let session = gateway.session?.getSnapshot()
  const unsubscribe = gateway.session?.subscribe(next => {
    if (session?.subject === next.subject && session?.authenticated === next.authenticated) return
    session = next
    generation++
    state.value = null
    loading.value = false
    saving.value = false
    reloadRequired.value = false
    error.value = ''
    if (next.authenticated) void reload()
  })

  onScopeDispose(() => {
    generation++
    unsubscribe?.()
  })

  onMounted(() => {
    if (session?.authenticated !== false) void reload()
  })

  return {
    preferences: computed(() => state.value?.items ?? []),
    expanded: computed(() => state.value?.mode === 'delivery'),
    loading, saving, error, reloadRequired, reload, save,
  }
}
