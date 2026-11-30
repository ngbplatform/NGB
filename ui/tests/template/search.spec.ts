import { beforeEach, expect, it, vi } from 'vitest'
import { searchApplication } from '../../../packaging/templates/content/web/src/search'

const { httpGet } = vi.hoisted(() => ({ httpGet: vi.fn() }))
vi.mock('@ngbplatform/ui', () => ({ httpGet }))

beforeEach(() => {
  httpGet.mockReset()
})

it.each(['commands', 'pages'] as const)('keeps %s searches local', async scope => {
  await expect(searchApplication({ query: 'invoice', scope })).resolves.toEqual({ groups: [] })
  expect(httpGet).not.toHaveBeenCalled()
})

it.each([
  { scope: 'catalogs', kind: 'Catalog', limit: 0, expectedLimit: 1 },
  { scope: 'reports', kind: 'Report', limit: 70, expectedLimit: 50 },
] as const)('requests the matching kind and bounds the limit for $scope', async ({ scope, kind, limit, expectedLimit }) => {
  const signal = new AbortController().signal
  httpGet.mockResolvedValue({ items: [], unavailableSources: [] })
  await expect(searchApplication({ query: 'a & b', scope, limit }, signal)).resolves.toEqual({ groups: [] })
  expect(httpGet).toHaveBeenCalledWith(
    `/api/application-search?query=a+%26+b&limit=${expectedLimit}&kind=${kind}`, null, { signal },
  )
})

it('groups available hits and builds routes for documents, journals, catalogs and reports', async () => {
  httpGet.mockResolvedValue({
    items: [
      { kind: 'document', typeCode: 'order/draft', id: 'a b', title: 'Order' },
      { kind: 'generalJournalEntry', typeCode: 'entry', id: '1', title: 'Journal entry' },
      { kind: 'catalog', typeCode: 'items', id: '2', title: 'Item' },
      { kind: 'report', typeCode: 'monthly', id: null, title: 'Monthly report' },
      { kind: 'document', typeCode: 'order', id: null, title: 'Missing ID' },
      { kind: 'unknown', typeCode: 'other', id: '3', title: 'Unknown kind' },
    ],
    unavailableSources: ['other'],
  })
  const { groups } = await searchApplication({ query: 'month' })
  expect(httpGet).toHaveBeenCalledWith('/api/application-search?query=month&limit=20', null, { signal: undefined })
  expect(groups.map(group => group.code)).toEqual(['documents', 'catalogs', 'reports'])
  expect(groups.flatMap(group => group.items.map(item => [item.key, item.kind, item.route]))).toEqual([
    ['document:order/draft:a b', 'document', '/documents/order%2Fdraft/a%20b'],
    ['generalJournalEntry:entry:1', 'document', '/accounting/general-journal-entries/1'],
    ['catalog:items:2', 'catalog', '/catalogs/items/2'],
    ['report:monthly:', 'report', '/reports/monthly'],
  ])
})

it('applies one result limit across both document sources', async () => {
  httpGet
    .mockResolvedValueOnce({
      items: [{ kind: 'document', typeCode: 'order', id: '1', title: 'Order' }],
      unavailableSources: [],
    })
    .mockResolvedValueOnce({
      items: [{ kind: 'generalJournalEntry', typeCode: 'entry', id: '2', title: 'Journal' }],
      unavailableSources: [],
    })
  const { groups } = await searchApplication({ query: 'posted', scope: 'documents', limit: 1 })
  expect(httpGet.mock.calls.map(([url]) => url)).toEqual([
    '/api/application-search?query=posted&limit=1&kind=Document',
    '/api/application-search?query=posted&limit=1&kind=GeneralJournalEntry',
  ])
  expect(groups.flatMap(group => group.items.map(item => item.title))).toEqual(['Order'])
})

it('reports an unavailable source when no results can be displayed', async () => {
  httpGet.mockResolvedValue({ items: [], unavailableSources: ['catalogs'] })
  await expect(searchApplication({ query: 'item' })).rejects.toThrow('Search is temporarily unavailable. Please retry.')
})
