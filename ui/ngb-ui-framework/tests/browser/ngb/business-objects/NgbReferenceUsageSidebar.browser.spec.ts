import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'

import NgbReferenceUsageSidebar from '../../../../src/ngb/business-objects/NgbReferenceUsageSidebar.vue'
import type { BusinessObjectRef } from '../../../../src/ngb/business-objects/types'
import { withBackTarget } from '../../../../src/ngb/router/backNavigation'

const mocks = vi.hoisted(() => ({ get: vi.fn(), resolve: vi.fn() }))
vi.mock('../../../../src/ngb/api/http', () => ({ httpGet: mocks.get }))
vi.mock('../../../../src/ngb/navigation/config', () => ({ resolveNgbNavigationTarget: mocks.resolve }))
vi.mock('vue-router', () => ({ useRoute: () => ({ fullPath: '/catalogs/items/item' }) }))

const target: BusinessObjectRef = { kind: 'CatalogItem', typeCode: 'items', id: 'item' }
const source: BusinessObjectRef = { kind: 'Document', typeCode: 'invoices', id: 'first' }
const invoice = {
  source, typeLabel: 'Invoice', display: 'Invoice 12', status: 'Posted',
  locations: [{ label: 'Lines / Item', occurrences: 2 }, { label: 'Original item', occurrences: 1 }],
}
const another = { ...invoice, source: { ...source, id: 'second' }, display: 'Invoice 19' }
const summary = { groups: [{ ...source, typeLabel: 'Invoice', count: 2 }], total: 2 }
const usage = { ...summary, items: [invoice], nextCursor: 'next' }
const empty = { groups: [], total: 0, items: [], nextCursor: null }

beforeEach(() => {
  vi.resetAllMocks()
  mocks.resolve.mockReturnValue('/documents/invoices/first')
})

test('counts matches on later pages and shows catalog lifecycle statuses as chips', async () => {
  const catalog = { kind: 'CatalogItem' as const, typeCode: 'warehouse' }
  const summaries = [
    { ...catalog, typeLabel: 'Warehouse', count: 2 },
    { kind: 'Document', typeCode: 'order', typeLabel: 'Order', count: 1 },
  ]
  mocks.get.mockResolvedValueOnce({
    groups: summaries, total: 3, nextCursor: 'more',
    items: [
      { source: { ...catalog, id: 'one' }, display: 'Main', status: 'Active' },
      { source: { ...catalog, id: 'two' }, display: 'Overflow', status: 'Marked for deletion' },
    ],
  })
  render(NgbReferenceUsageSidebar, { props: { target, title: 'Depot' } })
  await expect.element(page.getByText('Total: 3')).toBeVisible()
  await expect.element(page.getByRole('button', { name: 'Warehouses (2)' })).toBeVisible()
  await expect.element(page.getByText('Active')).toHaveClass('text-ngb-success')
  await expect.element(page.getByText('Marked for deletion')).toHaveClass('text-ngb-warn')
})

test('groups owners across pages, retries a failed page and drills down with Back', async () => {
  const navigate = vi.fn()
  const close = vi.fn()
  mocks.get.mockResolvedValueOnce(usage).mockRejectedValueOnce(new Error('Page unavailable'))
    .mockResolvedValueOnce({ ...summary, items: [invoice, another], nextCursor: null })
  render(NgbReferenceUsageSidebar, { props: { target, title: 'Widget', onNavigate: navigate, onClose: close } })
  await expect.element(page.getByRole('heading', { name: 'Where used' })).toBeVisible()
  await expect.element(page.getByText('Widget')).toBeVisible()
  await expect.element(page.getByText('Total: 2')).toBeVisible()
  const group = page.getByRole('button', { name: 'Invoices (2)' })
  await expect.element(group).toHaveAttribute('aria-expanded', 'true')
  await group.click()
  await expect.element(page.getByText('Invoice 12')).not.toBeInTheDocument()
  await group.click()
  await expect.element(page.getByText('Posted')).toBeVisible()
  await expect.element(page.getByText('Lines / Item', { exact: false })).not.toBeInTheDocument()
  await page.getByRole('button', { name: 'Load more' }).click()
  await expect.element(page.getByRole('alert')).toHaveTextContent('Page unavailable')
  await page.getByRole('button', { name: 'Retry' }).click()
  await expect.element(page.getByRole('button', { name: 'Invoice 19' })).toBeVisible()
  expect(document.querySelectorAll('h3')).toHaveLength(1)
  await expect.element(page.getByRole('button', { name: 'Invoice 12', exact: true })).toBeVisible()
  expect(mocks.get).toHaveBeenLastCalledWith('/api/business-objects/where-used',
    { kind: target.kind, typeCode: target.typeCode, objectId: target.id, limit: 25, search: undefined, cursor: 'next' },
    { signal: expect.any(AbortSignal) })
  await page.getByRole('button', { name: 'Invoice 12' }).click()
  expect(navigate).toHaveBeenCalledExactlyOnceWith(withBackTarget('/documents/invoices/first', '/catalogs/items/item'))
  await page.getByRole('button', { name: 'Close' }).click()
  expect(close).toHaveBeenCalledOnce()
})

test('search cancels obsolete requests, clears paging and refreshes from the beginning', async () => {
  let finish!: (value: typeof usage) => void
  mocks.get.mockImplementationOnce(() => new Promise(resolve => { finish = resolve })).mockResolvedValue(empty)
  const view = render(NgbReferenceUsageSidebar, { props: { target, title: 'Widget' } })
  await expect.element(page.getByRole('status')).toHaveTextContent('Loading references')
  const pending: AbortSignal = mocks.get.mock.calls[0][2].signal
  await page.getByRole('searchbox').fill(' Invoice 19 ')
  await expect.element(page.getByText('No matching references.')).toBeVisible()
  await expect.element(page.getByText('Total: 0')).toBeVisible()
  expect(pending.aborted).toBe(true)
  finish(usage)
  await page.getByRole('button', { name: 'Refresh' }).click()
  expect(mocks.get).toHaveBeenLastCalledWith(expect.any(String),
    expect.objectContaining({ search: 'Invoice 19', cursor: null }), expect.any(Object))
  await expect.element(page.getByText('Invoice 12')).not.toBeInTheDocument()
  await view.rerender({ target: { ...target, id: 'another' }, title: 'Another widget' })
  await expect.element(page.getByText('No references found.')).toBeVisible()
  await expect.element(page.getByRole('searchbox')).toHaveValue('')
  expect(mocks.get).toHaveBeenLastCalledWith(expect.any(String),
    expect.objectContaining({ objectId: 'another', search: undefined }), expect.any(Object))
})

test('ignores an obsolete failure and keeps the sidebar open when a source has no route', async () => {
  let rejectFirst!: (cause: Error) => void
  mocks.get.mockImplementationOnce(() => new Promise((_resolve, reject) => { rejectFirst = reject }))
    .mockResolvedValueOnce(usage)
  mocks.resolve.mockReturnValue(null)
  const navigate = vi.fn()
  const view = render(NgbReferenceUsageSidebar, { props: { target, title: 'First item', onNavigate: navigate } })
  await view.rerender({ target: { ...target, id: 'latest' }, title: 'Latest item' })
  await expect.element(page.getByRole('button', { name: 'Invoice 12' })).toBeVisible()
  rejectFirst(new Error('Obsolete load'))
  await page.getByRole('button', { name: 'Invoice 12' }).click()
  await expect.element(page.getByRole('alert')).not.toBeInTheDocument()
  expect(navigate).not.toHaveBeenCalled()
})
