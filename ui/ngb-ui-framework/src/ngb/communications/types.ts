import type { BusinessObjectRef } from '../business-objects/types'
import type { FieldOption } from '../metadata/types'

export type CommunicationScenario = {
  code: string
  label: string
  channel: string
  channelLabel?: string | null
  subjectLabel?: string | null
  addressInputType?: string | null
  customRecipient: boolean
  generatedFile: boolean
  generatedFileRequired?: boolean
  allowsAttachments?: boolean
  requiresPeriod: boolean
}

export type CommunicationCapabilities = {
  scenarios: CommunicationScenario[]
  canViewHistory: boolean
  canAttach: boolean
  maxAttachments: number
  maxBytes: number
}

export type CommunicationFile = { id: string; name: string; size: number; generated: boolean }
export type Recipient = {
  recipientId: string | null
  name: string | null
  address: string | null
  subject: string
  message: string
}
export type Draft = Recipient & { valid: boolean }
export type Prepared = { version: string; recipients: Draft[]; manual: Draft | null }
export type Preview = {
  confirmation: string
  recipients: (Recipient & { html: string | null })[]
  files: CommunicationFile[]
  previousAddress: string | null
  previousSender: string | null
}
export type Receipt = { operationId: string; deliveryIds: string[]; status: string }
export type HistoryItem = {
  id: string
  createdAtUtc: string
  source: string
  target: BusinessObjectRef | null
  channel: string
  status: string
  recipient: string | null
  address: string | null
  subject: string
  sender: string | null
  attachments: number
  attempts: number
  provider: string
  template: string
}
export type HistoryOptions = {
  channels: FieldOption[]
  statuses: FieldOption[]
  sources: FieldOption[]
  recordTypes: FieldOption[]
}
export type HistoryPage = {
  items: HistoryItem[]
  nextCursor: string | null
  options?: HistoryOptions | null
  targetDisplay?: string | null
}
export type DeliveryDetails = {
  item: HistoryItem
  text: string
  html: string | null
  reason: string | null
  attemptedAtUtc: string | null
  completedAtUtc: string | null
  resendOf: string | null
  canResend: boolean
  files: CommunicationFile[]
}

export type Preparation = {
  target: BusinessObjectRef
  definition: string
  from: string | null
  to: string | null
}

export type PreviewRequest = {
  scenario: Preparation
  version: string
  recipients: Recipient[]
  attachments: string[]
  generatedFileId: string | null
}

export type Confirmation = {
  confirmation: string
  requestId: string
}

export type HistorySearch = {
  target: BusinessObjectRef | null
  cursor: string | null
  channel: string | null
  source: string | null
  status: string | null
  fromUtc: string | null
  untilUtc: string | null
  search: string | null
  sender: string | null
  template: string | null
  typeCode: string | null
  provider: string | null
  hasFiles: boolean | null
  ascending: boolean
}
