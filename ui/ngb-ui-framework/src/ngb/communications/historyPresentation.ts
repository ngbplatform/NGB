import type { BusinessObjectRef } from '../business-objects/types'
import type { FieldOption } from '../metadata/types'
import type { HistoryItem, HistoryOptions } from './types'

// Older API hosts do not include metadata in search results.
function fallbackOptions(values: string[]): FieldOption[] {
  return values.map(value => ({
    value,
    label: value.replace(/([a-z])([A-Z])/g, '$1 $2'),
  }))
}

export function legacyHistoryOptions(items: HistoryItem[], selectedChannel: string): HistoryOptions {
  const channels = new Set(items.map(item => item.channel))
  if (selectedChannel) channels.add(selectedChannel)

  return {
    channels: fallbackOptions([...channels]),
    statuses: fallbackOptions(['Queued', 'Processing', 'RetryScheduled', 'Accepted', 'Failed', 'Unknown']),
    sources: fallbackOptions(['BusinessObject', 'WorkCenter', 'PlatformJob', 'Task']),
    recordTypes: [],
  }
}

function labels(options: FieldOption[]) {
  return new Map(options.map(option => [option.value, option.label]))
}

export function historyLabels(options: HistoryOptions) {
  const statuses = labels(options.statuses)
  const channels = labels(options.channels)
  const sources = labels(options.sources)
  const types = labels(options.recordTypes)

  function record(target: BusinessObjectRef) {
    return types.get(target.typeCode) ?? 'Selected record'
  }

  function origin(item: HistoryItem) {
    if (item.source === 'BusinessObject' && item.target) {
      const label = types.get(item.target.typeCode)
      if (label) return label
    }
    return sources.get(item.source) ?? '—'
  }

  return {
    record,
    origin,
    channel: (item: HistoryItem) => channels.get(item.channel) ?? '—',
    status: (item: HistoryItem) => statuses.get(item.status) ?? '—',
  }
}

export function statusTone(status: string) {
  switch (status) {
    case 'Accepted':
      return 'success'
    case 'RetryScheduled':
    case 'Unknown':
      return 'warn'
    case 'Failed':
      return 'danger'
    default:
      return 'neutral'
  }
}
