import { contentApi, startAttachmentDownload } from '../business-objects/api'
import { downloadBlob } from '../utils/downloadBlob'
import { downloadSnapshot } from './api'
import type { CommunicationFile } from './types'

export async function download(file: CommunicationFile, committed: boolean, signal: AbortSignal) {
  if (!file.generated && !committed) {
    const target = await contentApi.download(file.id, signal)
    signal.throwIfAborted()
    startAttachmentDownload(target.url)
    return
  }
  const response = await downloadSnapshot(file.id, signal)
  signal.throwIfAborted()
  downloadBlob(response.blob, file.name)
}
