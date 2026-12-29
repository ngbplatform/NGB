import { shallowReactive } from 'vue'
import type { Confirmation, Receipt } from './types'

// The server confirmation identifies the exact preview, including its original
// delivery for resends. Retain only unresolved keys for this editor or page.
export function createPendingCommands() {
  const keys = shallowReactive(new Map<string, string>())

  async function execute(
    confirmation: string,
    signal: AbortSignal,
    submit: (command: Confirmation) => Promise<Receipt>,
  ) {
    signal.throwIfAborted()
    const requestId = keys.get(confirmation) ?? crypto.randomUUID()
    keys.set(confirmation, requestId)
    const receipt = await submit({ confirmation, requestId })
    signal.throwIfAborted()
    if (keys.get(confirmation) === requestId) keys.delete(confirmation)
    return receipt
  }

  return {
    execute,
    has: (confirmation: string) => keys.has(confirmation),
    clear: () => keys.clear(),
  }
}

export type PendingCommands = ReturnType<typeof createPendingCommands>
