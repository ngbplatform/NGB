import { describe, expect, it, vi } from 'vitest'

import { createPendingCommands } from '../../../../src/ngb/communications/pendingCommands'
import type { Confirmation } from '../../../../src/ngb/communications/types'

describe('unconfirmed communication commands', () => {
  const receipt = { deliveryIds: ['delivery'], operationId: 'operation', status: 'Queued' }

  it('keeps each unresolved confirmation independent and releases the key after success', async () => {
    const pending = createPendingCommands()
    const signal = new AbortController().signal
    const submit = vi.fn(async (_: Confirmation) => receipt)
      .mockRejectedValueOnce(new Error('Offline'))

    await expect(pending.execute('first', signal, submit)).rejects.toThrow('Offline')
    await pending.execute('changed', signal, submit)
    await pending.execute('first', signal, submit)
    await pending.execute('first', signal, submit)

    const keys = submit.mock.calls.map(([command]) => command.requestId)
    expect(keys[0]).toBe(keys[2])
    expect(new Set(keys).size).toBe(3)
    expect(pending.has('first')).toBe(false)
  })

  it('ignores late success after closing and clears identity-scoped state', async () => {
    const pending = createPendingCommands()
    const controller = new AbortController()
    const response = pending.execute('first', controller.signal, async () => receipt)
    controller.abort()
    await expect(response).rejects.toMatchObject({ name: 'AbortError' })
    expect(pending.has('first')).toBe(true)
    pending.clear()
    expect(pending.has('first')).toBe(false)
  })
})
