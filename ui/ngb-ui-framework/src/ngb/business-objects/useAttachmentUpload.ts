import { ref } from 'vue'
import { contentApi, uploadBytes } from './api'
import type { BusinessObjectRef } from './types'

export function useAttachmentUpload() {
  const completionId = ref<string | null>(null)
  const uploadPhase = ref('')

  async function complete(signal: AbortSignal) {
    const id = completionId.value
    if (!id) return
    uploadPhase.value = 'Verifying upload…'
    const attachment = await contentApi.complete(id, signal)
    signal.throwIfAborted()
    completionId.value = null
    return attachment
  }

  async function upload(target: BusinessObjectRef, file: File, signal: AbortSignal) {
    completionId.value = null
    uploadPhase.value = 'Preparing upload…'
    const destination = await contentApi.requestUpload(target, file, signal)
    signal.throwIfAborted()
    uploadPhase.value = 'Uploading…'
    await uploadBytes(destination, file, signal)
    signal.throwIfAborted()
    completionId.value = destination.attachmentId
    return complete(signal)
  }

  return { completionId, uploadPhase, upload, complete }
}
