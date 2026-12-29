import { beforeEach, describe, expect, it, vi } from 'vitest'

const transport = vi.hoisted(() => ({
  file: vi.fn(),
  original: vi.fn(),
  start: vi.fn(),
}))

vi.mock('../../../../src/ngb/api/http', () => ({
  httpGet: vi.fn(),
  httpPost: vi.fn(),
  httpPostFile: transport.file,
}))
vi.mock('../../../../src/ngb/business-objects/api', () => ({
  contentApi: { download: transport.original },
  startAttachmentDownload: transport.start,
}))

import { download } from '../../../../src/ngb/communications/download'

describe('communications downloads', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  it('does not open a storage link after the drawer has closed', async () => {
    const controller = new AbortController()
    transport.original.mockResolvedValueOnce({ url: 'https://storage.example.test/temporary' })
    const pending = download({ id: '42', name: 'Offer.pdf', size: 30, generated: false }, false, controller.signal)
    controller.abort()

    await expect(pending).rejects.toMatchObject({ name: 'AbortError' })
    expect(transport.start).not.toHaveBeenCalled()
    expect(transport.file).not.toHaveBeenCalled()
  })

  it('escapes the snapshot id and discards a late response without starting a download', async () => {
    const controller = new AbortController()
    transport.file.mockResolvedValueOnce({ blob: new Blob(['test']) })
    const pending = download({ id: 'a/b', name: 'Quote.xlsx', size: 4, generated: true }, true, controller.signal)
    controller.abort()

    await expect(pending).rejects.toMatchObject({ name: 'AbortError' })
    expect(transport.file).toHaveBeenCalledWith('/api/communications/attachments/a%2Fb/download',
      undefined, { signal: controller.signal })
    expect(transport.original).not.toHaveBeenCalled()
  })
})
