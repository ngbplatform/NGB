import type { BusinessObjectKind } from '../business-objects/types'
import type { CatalogTypeMetadata, DocumentTypeMetadata, MetadataFormBehavior } from './types'

export type MetadataFrameworkConfig = {
  loadCatalogTypeMetadata: (catalogType: string) => Promise<CatalogTypeMetadata>
  loadDocumentTypeMetadata: (documentType: string) => Promise<DocumentTypeMetadata>
  catalogCollectionTitle?: (typeCode: string, displayName: string) => string
  documentCollectionTitle?: (typeCode: string, displayName: string) => string
  formBehavior?: MetadataFormBehavior
}

let metadataFrameworkConfig: MetadataFrameworkConfig | null = null

export function configureNgbMetadata(config: MetadataFrameworkConfig): void {
  metadataFrameworkConfig = config
}

export function getConfiguredNgbMetadata(): MetadataFrameworkConfig {
  if (!metadataFrameworkConfig) {
    throw new Error('NGB metadata framework is not configured. Call configureNgbMetadata(...) during app bootstrap.')
  }

  return metadataFrameworkConfig
}

export function resolveNgbMetadataFormBehavior(override?: MetadataFormBehavior): MetadataFormBehavior {
  return {
    ...(metadataFrameworkConfig?.formBehavior ?? {}),
    ...(override ?? {}),
  }
}

export function resolveCollectionTitle(kind: BusinessObjectKind, typeCode: string, displayName: string): string {
  if (kind === 'GeneralJournalEntry') return 'General Journal Entries'
  const resolve = kind === 'CatalogItem'
    ? metadataFrameworkConfig?.catalogCollectionTitle
    : metadataFrameworkConfig?.documentCollectionTitle
  const title = resolve?.(typeCode, displayName)
  if (title && title !== displayName) return title
  if (/[^aeiou]y$/i.test(displayName)) return displayName.slice(0, -1) + 'ies'
  if (/(?:ch|sh|ss|x|z)$/i.test(displayName)) return displayName + 'es'
  return /s$/i.test(displayName) ? displayName : displayName + 's'
}
