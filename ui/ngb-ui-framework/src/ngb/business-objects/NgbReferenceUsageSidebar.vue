<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { httpGet } from '../api/http'
import NgbDrawer from '../components/NgbDrawer.vue'
import { resolveNgbNavigationTarget } from '../navigation/config'
import { documentStatusTone } from '../editor/documentStatus'
import { resolveCollectionTitle } from '../metadata/config'
import NgbBadge from '../primitives/NgbBadge.vue'
import NgbIcon from '../primitives/NgbIcon.vue'
import NgbButton from '../primitives/NgbButton.vue'
import { withBackTarget } from '../router/backNavigation'
import { toErrorMessage } from '../utils/errorMessage'
import type { BusinessObjectRef, ContentPage } from './types'

type Usage = {
  source: BusinessObjectRef
  typeLabel: string
  display: string
  status: string
}

type UsageGroup = Pick<BusinessObjectRef, 'kind' | 'typeCode'> & {
  typeLabel: string
  count: number
}

const props = defineProps<{ target: BusinessObjectRef; title: string }>()
const emit = defineEmits<{ close: []; navigate: [path: string] }>()
const route = useRoute()
const items = ref<Usage[]>([])
const summary = ref<UsageGroup[]>([])
const total = ref<number | null>(null)
const collapsed = ref(new Set<string>())
const search = ref('')
const cursor = ref<string | null>(null)
const loading = ref(true)
const error = ref('')
let request: AbortController | undefined
let timer: ReturnType<typeof setTimeout> | undefined

const groups = computed(() => {
  const byType = new Map<string, Usage[]>()
  for (const item of items.value) {
    const key = item.source.kind + '/' + item.source.typeCode
    const group = byType.get(key)
    if (group) group.push(item)
    else byType.set(key, [item])
  }
  return summary.value.flatMap(group => {
    const key = group.kind + '/' + group.typeCode
    const owners = byType.get(key)
    return owners ? [{ key, owners, count: group.count, title: resolveCollectionTitle(group.kind, group.typeCode, group.typeLabel) }] : []
  })
})

function toggle(key: string) {
  if (!collapsed.value.delete(key)) collapsed.value.add(key)
}

function resetPage() {
  items.value = []
  summary.value = []
  total.value = null
  cursor.value = null
}

function cancel() {
  clearTimeout(timer)
  request?.abort()
}

async function load(append = false) {
  cancel()
  const controller = new AbortController()
  request = controller
  if (!append) resetPage()
  loading.value = true
  error.value = ''
  try {
    const page = await httpGet<ContentPage<Usage> & { groups: UsageGroup[]; total: number }>('/api/business-objects/where-used', {
      kind: props.target.kind,
      typeCode: props.target.typeCode,
      objectId: props.target.id,
      search: search.value.trim() || undefined,
      cursor: cursor.value,
      limit: 25,
    }, { signal: controller.signal })
    if (controller.signal.aborted) return
    const owners = new Map<string, Usage>()
    for (const item of [...items.value, ...page.items]) {
      const { kind, typeCode, id } = item.source
      owners.set(JSON.stringify([kind, typeCode, id]), item)
    }
    items.value = [...owners.values()]
    summary.value = page.groups
    total.value = page.total
    cursor.value = page.nextCursor
  } catch (cause) {
    if (!controller.signal.aborted) error.value = toErrorMessage(cause, 'Could not load object references.')
  } finally {
    if (!controller.signal.aborted) loading.value = false
  }
}

watch(search, () => {
  cancel()
  loading.value = true
  resetPage()
  collapsed.value.clear()
  error.value = ''
  timer = setTimeout(() => void load(), 250)
}, { flush: 'sync' })

watch(() => [props.target.kind, props.target.typeCode, props.target.id], () => {
  search.value = ''
  collapsed.value.clear()
  void load()
}, { immediate: true })
onBeforeUnmount(cancel)

function openSource(source: BusinessObjectRef) {
  const code = {
    CatalogItem: 'catalog.editor',
    Document: 'document.editor',
    GeneralJournalEntry: 'generalJournalEntry.editor',
  }[source.kind]
  const path = resolveNgbNavigationTarget({ code, parameters: {} }, {
    resourceCode: source.typeCode,
    entityId: source.id,
  })
  if (path) emit('navigate', withBackTarget(path, route.fullPath))
}
</script>

<template>
  <NgbDrawer :open="true" title="Where used" :subtitle="title" @update:open="emit('close')">
    <template #actions>
      <button type="button" class="ngb-iconbtn" aria-label="Refresh" title="Refresh" @click="load()">
        <NgbIcon name="refresh" />
      </button>
    </template>
    <div class="space-y-4">
      <input v-model="search" type="search" aria-label="Search references" placeholder="Search by name or number"
        class="w-full rounded border border-ngb-border bg-ngb-card px-3 py-2 text-ngb-text" />
      <p v-if="total !== null" class="text-sm font-medium text-ngb-muted">Total: {{ total }}</p>
      <section v-for="group in groups" :key="group.key">
        <h3>
          <button type="button" class="ngb-focus flex w-full items-center gap-2 text-left font-semibold"
            :aria-expanded="!collapsed.has(group.key)" @click="toggle(group.key)">
            <span aria-hidden="true">{{ collapsed.has(group.key) ? '›' : '⌄' }}</span>
            {{ group.title }} ({{ group.count }})
          </button>
        </h3>
        <ul v-if="!collapsed.has(group.key)" class="divide-y divide-ngb-border">
          <li v-for="item in group.owners" :key="item.source.id" class="flex items-center justify-between gap-3 py-2">
            <button type="button" class="min-w-0 break-words text-left font-medium text-ngb-primary hover:underline"
              @click="openSource(item.source)">
              {{ item.display }}
            </button>
            <NgbBadge class="shrink-0 whitespace-nowrap" :tone="item.status === 'Active' ? 'success' : documentStatusTone(item.status)">
              {{ item.status }}
            </NgbBadge>
          </li>
        </ul>
      </section>
      <p v-if="loading" role="status">Loading references…</p>
      <div v-else-if="error" role="alert">
        <p>{{ error }}</p>
        <NgbButton size="sm" @click="load(!!cursor)">Retry</NgbButton>
      </div>
      <p v-else-if="!items.length">{{ search.trim() ? 'No matching references.' : 'No references found.' }}</p>
      <NgbButton v-else-if="cursor" size="sm" @click="load(true)">Load more</NgbButton>
    </div>
  </NgbDrawer>
</template>
