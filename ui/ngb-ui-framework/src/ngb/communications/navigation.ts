import type { LocationQuery } from 'vue-router'
import type { BusinessObjectRef } from '../business-objects/types'

export function historyPath(target: BusinessObjectRef) {
  const query = new URLSearchParams({ kind: target.kind, typeCode: target.typeCode, id: target.id })
  return '/communications?' + query.toString()
}

// A partial or repeated target must never fall back to the unscoped history.
export function historyTarget(query: LocationQuery): BusinessObjectRef | null | undefined {
  const { kind, typeCode, id } = query
  if (kind === undefined && typeCode === undefined && id === undefined) return null
  if (kind !== 'Document' && kind !== 'CatalogItem' && kind !== 'GeneralJournalEntry') return undefined
  if (typeof typeCode !== 'string' || !typeCode.trim() || typeof id !== 'string' || !id.trim()) return undefined
  return { kind, typeCode, id }
}
