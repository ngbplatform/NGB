import {
  buildLookupFieldTargetUrl,
  getCatalogTypeMetadata,
  getDocumentTypeMetadata,
  searchResolvedLookupItems,
  normalizeLookupValue,
  useLookupStore,
  type MetadataFrameworkConfig,
  type MetadataFormBehavior,
} from '@ngbplatform/ui'

import { catalogCollectionTitle, documentCollectionTitle } from '../utils/entityCollectionTitles'

import { getLookupHint } from '../lookup/hints'
import { findDisplayField, isFieldHidden, isFieldReadonly, resolveFieldOptions } from './formBehavior'

export const pmMetadataFormBehavior: MetadataFormBehavior = {
  resolveFieldOptions: ({ entityTypeCode, field }) => resolveFieldOptions(entityTypeCode, field.key),
  resolveLookupHint: ({ entityTypeCode, field }) => getLookupHint(entityTypeCode, field.key, field.lookup),
  isFieldReadonly,
  isFieldHidden,
  findDisplayField,
  searchLookup: async ({ hint, query, signal }) => {
    const lookupStore = useLookupStore()
    return signal
      ? await searchResolvedLookupItems(lookupStore, hint, query, { signal })
      : await searchResolvedLookupItems(lookupStore, hint, query)
  },
  buildLookupTargetUrl: async ({ hint, value, routeFullPath }) =>
    await buildLookupFieldTargetUrl({
      hint,
      value: normalizeLookupValue(value),
      route: { fullPath: routeFullPath },
    }),
}

export function createPmMetadataConfig(): MetadataFrameworkConfig {
  return {
    catalogCollectionTitle,
    documentCollectionTitle,
    loadCatalogTypeMetadata: getCatalogTypeMetadata,
    loadDocumentTypeMetadata: getDocumentTypeMetadata,
    formBehavior: pmMetadataFormBehavior,
  }
}
