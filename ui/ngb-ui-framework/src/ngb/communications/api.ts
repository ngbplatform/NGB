import { httpGet, httpPost, httpPostFile } from '../api/http'
import type { BusinessObjectRef } from '../business-objects/types'
import type {
  CommunicationCapabilities,
  CommunicationFile,
  Confirmation,
  DeliveryDetails,
  HistoryPage,
  HistorySearch,
  Preparation,
  Prepared,
  Preview,
  PreviewRequest,
  Receipt,
} from './types'

const root = '/api/communications'

export function capabilities(target: BusinessObjectRef, signal: AbortSignal) {
  return httpGet<CommunicationCapabilities>(root + '/capabilities', {
    kind: target.kind,
    typeCode: target.typeCode,
    objectId: target.id,
  }, { signal })
}

export function prepare(parameters: Preparation, signal: AbortSignal) {
  return httpPost<Prepared>(root + '/prepare', parameters, { signal })
}

export function generate(parameters: Preparation, signal: AbortSignal) {
  return httpPost<CommunicationFile>(root + '/attachments/generate', parameters, { signal })
}

export function preview(request: PreviewRequest, signal: AbortSignal) {
  return httpPost<Preview>(root + '/preview', request, { signal })
}

export function send(command: Confirmation & { request: PreviewRequest }, signal: AbortSignal) {
  return httpPost<Receipt>(root + '/send', command, { signal })
}

export function search(query: HistorySearch, signal: AbortSignal) {
  return httpPost<HistoryPage>(root + '/history/search', query, { signal })
}

function deliveryPath(id: string) {
  return root + '/deliveries/' + encodeURIComponent(id)
}

export function details(id: string, signal: AbortSignal) {
  return httpGet<DeliveryDetails>(deliveryPath(id), {}, { signal })
}

export function previewResend(id: string, signal: AbortSignal) {
  return httpPost<Preview>(deliveryPath(id) + '/resend-preview', {}, { signal })
}

export function resend(id: string, command: Confirmation, signal: AbortSignal) {
  return httpPost<Receipt>(deliveryPath(id) + '/resend', command, { signal })
}

export function downloadSnapshot(id: string, signal: AbortSignal) {
  return httpPostFile(root + '/attachments/' + encodeURIComponent(id) + '/download', undefined, { signal })
}
