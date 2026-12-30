<template>
  <div class="min-h-0 flex-1 overflow-auto bg-ngb-bg p-4 md:p-6">
    <div class="mx-auto max-w-[820px]">
      <h1 class="text-2xl font-semibold text-ngb-text">Work Center preferences</h1>
      <p class="mt-1 text-sm text-ngb-muted">
        <template v-if="expanded">Choose which tasks and notifications you receive and where you receive them.</template>
        <template v-else>Choose which tasks and informational notifications appear in your Work Center.</template>
      </p>

      <div v-if="loading" class="mt-6 text-sm text-ngb-muted">Loading…</div>
      <div v-if="error" class="mt-6 rounded-[var(--ngb-radius)] border border-ngb-danger/30 bg-ngb-danger/5 p-4 text-sm text-ngb-danger">{{ error }}</div>
      <button v-if="reloadRequired && !loading" type="button" class="mt-3 text-ngb-blue underline"
        :disabled="saving" @click="reload()">Reload preferences</button>
      <div v-if="!loading && preferences.length" class="mt-6 space-y-5">
        <section v-for="[category, items] in grouped" :key="category" class="rounded-[var(--ngb-radius)] border border-ngb-border bg-ngb-card">
          <div class="border-b border-ngb-border px-4 py-3 text-sm font-semibold text-ngb-text">{{ category }}</div>
          <label v-for="item in items" :key="`${item.code}:${item.channel}`" class="flex items-start gap-3 border-b border-ngb-border px-4 py-4 last:border-b-0">
            <input v-model="item.isEnabled" type="checkbox" class="mt-1 rounded border-ngb-border"
              :disabled="saving || reloadRequired || item.isMandatory || !item.userCanDisable || (!!item.unavailableReason && !item.isEnabled)">
            <span class="min-w-0">
              <span class="block text-sm font-semibold text-ngb-text">{{ item.displayName }}</span>
              <span v-if="expanded" class="mt-1 block text-xs font-medium text-ngb-text">
                {{ item.channelLabel ?? (item.channel === 'InApp' ? 'In-app' : item.channel) }}
                <template v-if="item.isMandatory"> · Required</template>
                <template v-else-if="!item.userCanDisable"> · Managed by administrator</template>
                <template v-if="item.unavailableReason === 'missing_email'"> · No valid email address on your profile</template>
              </span>
              <span class="mt-1 block text-xs text-ngb-muted">
                {{ item.description ?? (item.isMandatory ? `Required ${item.kind.toLowerCase()}` : 'Enabled in Work Center') }}
              </span>
            </span>
          </label>
        </section>
        <div class="flex justify-end">
          <button type="button" class="rounded-[var(--ngb-radius)] bg-ngb-blue px-4 py-2 text-sm font-semibold text-white ngb-focus"
            :disabled="saving || reloadRequired" @click="save">{{ saving ? 'Saving…' : 'Save preferences' }}</button>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { NotificationDeliveryPreference } from './types'
import { useNotificationPreferences } from './useNotificationPreferences'

const { preferences, expanded, loading, saving, error, reloadRequired, reload, save } = useNotificationPreferences()

const grouped = computed(() => {
  const groups = new Map<string, NotificationDeliveryPreference[]>()
  const ordered = [...preferences.value].sort((left, right) => {
    if (left.kind !== right.kind) return left.kind === 'Task' ? -1 : 1
    return left.category.localeCompare(right.category) || left.displayName.localeCompare(right.displayName)
  })
  for (const preference of ordered) {
    const heading = expanded.value ? preference.category + ' · ' + preference.kind : preference.category
    const items = groups.get(heading) ?? []
    items.push(preference)
    groups.set(heading, items)
  }
  return Array.from(groups.entries())
})
</script>
