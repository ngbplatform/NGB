import { createPinia } from 'pinia'
import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { createMemoryHistory, createRouter } from 'vue-router'

import { ApiError, httpGet } from '../../../../src/ngb/api/http'
import { contentApi } from '../../../../src/ngb/business-objects/api'
import { useFeatureStore } from '../../../../src/ngb/features/useFeatureStore'
import { useAccessStore } from '../../../../src/ngb/security/useAccessStore'
import {
  StubBadge,
  StubCheckbox,
  StubDatePicker,
  StubDrawer,
  StubEntityAuditSidebar,
  StubFormLayout,
  StubFormRow,
  StubFormSection,
  StubGeneralJournalEntryLinesEditor,
  StubIcon,
  StubInput,
  StubPageHeader,
  StubSelect,
  StubTabs,
  StubValidationSummary,
} from './stubs'

const gjeEditMocks = vi.hoisted(() => ({
  approve: vi.fn(),
  auth: {
    userName: 'QA Owner',
  },
  copyAppLink: vi.fn(),
  createDraft: vi.fn(),
  getAccountContext: vi.fn(),
  getEntry: vi.fn(),
  lookupState: {
    coaLabels: {
      'cash-id': '1100 Cash',
      'revenue-id': '4100 Revenue',
      'posted-cash-id': '1110 Posted Cash',
      'posted-accrual-id': '2100 Accrued Liability',
    } as Record<string, string>,
    documentLabels: {
      'general_journal_entry': {
        'source-doc-1': 'JE-0005',
        'gje-posted-1': 'JE-POSTED-1',
      },
    } as Record<string, Record<string, string>>,
  },
  lookupStore: {
    ensureAnyDocumentLabels: vi.fn(),
    ensureCatalogLabels: vi.fn(),
    ensureCoaLabels: vi.fn(),
    ensureDocumentLabels: vi.fn(),
    labelForAnyDocument: vi.fn(),
    labelForCatalog: vi.fn(),
    labelForCoa: vi.fn(),
    labelForDocument: vi.fn(),
  },
  markForDeletion: vi.fn(),
  navigateBack: vi.fn(),
  post: vi.fn(),
  reject: vi.fn(),
  replaceLines: vi.fn(),
  reverse: vi.fn(),
  submit: vi.fn(),
  toasts: {
    push: vi.fn(),
  },
  unmarkForDeletion: vi.fn(),
  updateHeader: vi.fn(),
}))

vi.mock('../../../../src/ngb/auth', () => ({
  useAuthStore: () => gjeEditMocks.auth,
}))

vi.mock('../../../../src/ngb/lookup/store', () => ({
  useLookupStore: () => gjeEditMocks.lookupStore,
}))

vi.mock('../../../../src/ngb/primitives/toast', () => ({
  useToasts: () => gjeEditMocks.toasts,
}))

vi.mock('../../../../src/ngb/router/backNavigation', async importOriginal => ({
  ...await importOriginal<typeof import('../../../../src/ngb/router/backNavigation')>(),
  navigateBack: gjeEditMocks.navigateBack,
}))

vi.mock('../../../../src/ngb/router/shareLink', () => ({
  copyAppLink: gjeEditMocks.copyAppLink,
}))

vi.mock('../../../../src/ngb/accounting/generalJournalEntryApi', () => ({
  approveGeneralJournalEntry: gjeEditMocks.approve,
  createGeneralJournalEntryDraft: gjeEditMocks.createDraft,
  getGeneralJournalEntry: gjeEditMocks.getEntry,
  getGeneralJournalEntryAccountContext: gjeEditMocks.getAccountContext,
  markGeneralJournalEntryForDeletion: gjeEditMocks.markForDeletion,
  postGeneralJournalEntry: gjeEditMocks.post,
  rejectGeneralJournalEntry: gjeEditMocks.reject,
  replaceGeneralJournalEntryLines: gjeEditMocks.replaceLines,
  reverseGeneralJournalEntry: gjeEditMocks.reverse,
  submitGeneralJournalEntry: gjeEditMocks.submit,
  unmarkGeneralJournalEntryForDeletion: gjeEditMocks.unmarkForDeletion,
  updateGeneralJournalEntryHeader: gjeEditMocks.updateHeader,
}))

vi.mock('../../../../src/ngb/components/NgbDrawer.vue', () => ({
  default: StubDrawer,
}))

vi.mock('../../../../src/ngb/components/forms/NgbFormLayout.vue', () => ({
  default: StubFormLayout,
}))

vi.mock('../../../../src/ngb/components/forms/NgbFormRow.vue', () => ({
  default: StubFormRow,
}))

vi.mock('../../../../src/ngb/components/forms/NgbFormSection.vue', () => ({
  default: StubFormSection,
}))

vi.mock('../../../../src/ngb/components/forms/NgbValidationSummary.vue', () => ({
  default: StubValidationSummary,
}))

vi.mock('../../../../src/ngb/editor/NgbEntityAuditSidebar.vue', () => ({
  default: StubEntityAuditSidebar,
}))

vi.mock('../../../../src/ngb/primitives/NgbBadge.vue', () => ({
  default: StubBadge,
}))

vi.mock('../../../../src/ngb/primitives/NgbCheckbox.vue', () => ({
  default: StubCheckbox,
}))

vi.mock('../../../../src/ngb/primitives/NgbDatePicker.vue', () => ({
  default: StubDatePicker,
}))

vi.mock('../../../../src/ngb/primitives/NgbIcon.vue', () => ({
  default: StubIcon,
}))

vi.mock('../../../../src/ngb/primitives/NgbInput.vue', () => ({
  default: StubInput,
}))

vi.mock('../../../../src/ngb/primitives/NgbTabs.vue', () => ({
  default: StubTabs,
}))

vi.mock('../../../../src/ngb/primitives/NgbSelect.vue', () => ({
  default: StubSelect,
}))

vi.mock('../../../../src/ngb/layout/NgbPageHeader.vue', () => ({
  default: StubPageHeader,
}))

vi.mock('../../../../src/ngb/accounting/NgbGeneralJournalEntryLinesEditor.vue', () => ({
  default: StubGeneralJournalEntryLinesEditor,
}))

import NgbGeneralJournalEntryEditPage from '../../../../src/ngb/accounting/NgbGeneralJournalEntryEditPage.vue'

type DetailsOverrides = {
  id?: string
  number?: string
  display?: string | null
  status?: number
  source?: number
  approvalState?: number
  isMarkedForDeletion?: boolean
  reversalOfDocumentId?: string | null
  reversalOfDocumentDisplay?: string | null
  rejectReason?: string | null
  dateUtc?: string
  lines?: Array<{
    lineNo: number
    side: number
    accountId: string
    accountDisplay?: string | null
    amount: number
    memo?: string | null
    dimensionSetId?: string
    dimensions?: Array<{
      dimensionId: string
      valueId: string
      display?: string | null
    }>
  }>
  accountContexts?: Array<{
    accountId: string
    code: string
    name: string
    dimensionRules: Array<{
      dimensionId: string
      dimensionCode: string
      ordinal: number
      isRequired: boolean
      lookup?: {
        kind: 'catalog'
        catalogType: string
      } | {
        kind: 'document'
        documentTypes: string[]
      } | {
        kind: 'coa'
      } | null
    }>
  }>
  allocations?: Array<{
    entryNo: number
    debitLineNo: number
    creditLineNo: number
    amount: number
  }>
}

function clone<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T
}

function makeDetails(overrides: DetailsOverrides = {}) {
  const id = overrides.id ?? 'gje-1'

  return {
    document: {
      id,
      display: overrides.display ?? null,
      status: overrides.status ?? 1,
      isMarkedForDeletion: overrides.isMarkedForDeletion ?? false,
      number: overrides.number ?? 'JE-001',
    },
    dateUtc: overrides.dateUtc ?? '2026-04-15T12:00:00Z',
    header: {
      journalType: 1,
      source: overrides.source ?? 1,
      approvalState: overrides.approvalState ?? 1,
      reasonCode: 'MONTH_CLOSE',
      memo: 'Default memo',
      externalReference: 'EXT-0',
      autoReverse: false,
      autoReverseOnUtc: null,
      reversalOfDocumentId: overrides.reversalOfDocumentId ?? null,
      reversalOfDocumentDisplay: overrides.reversalOfDocumentDisplay ?? null,
      initiatedBy: 'Olivia Initiator',
      initiatedAtUtc: '2026-04-15T12:00:00Z',
      submittedBy: overrides.approvalState && overrides.approvalState >= 2 ? 'Sam Submitter' : null,
      submittedAtUtc: overrides.approvalState && overrides.approvalState >= 2 ? '2026-04-15T12:05:00Z' : null,
      approvedBy: overrides.approvalState && overrides.approvalState >= 3 ? 'Ava Approver' : null,
      approvedAtUtc: overrides.approvalState && overrides.approvalState >= 3 ? '2026-04-15T12:10:00Z' : null,
      rejectedBy: overrides.approvalState === 4 ? 'Riley Reviewer' : null,
      rejectedAtUtc: overrides.approvalState === 4 ? '2026-04-15T12:10:00Z' : null,
      rejectReason: overrides.rejectReason ?? null,
      postedBy: overrides.status === 2 ? 'Paula Poster' : null,
      postedAtUtc: overrides.status === 2 ? '2026-04-15T12:20:00Z' : null,
      createdAtUtc: '2026-04-15T12:00:00Z',
      updatedAtUtc: '2026-04-15T12:00:00Z',
    },
    lines: overrides.lines ?? [
      {
        lineNo: 1,
        side: 1,
        accountId: 'cash-id',
        accountDisplay: '1100 — Cash',
        amount: 1250.5,
        memo: 'Cash debit',
        dimensionSetId: 'set-1',
        dimensions: [],
      },
      {
        lineNo: 2,
        side: 2,
        accountId: 'revenue-id',
        accountDisplay: '4100 — Revenue',
        amount: 1250.5,
        memo: 'Revenue credit',
        dimensionSetId: 'set-2',
        dimensions: [],
      },
    ],
    accountContexts: overrides.accountContexts ?? [
      {
        accountId: 'cash-id',
        code: '1100',
        name: 'Cash',
        dimensionRules: [],
      },
      {
        accountId: 'revenue-id',
        code: '4100',
        name: 'Revenue',
        dimensionRules: [],
      },
    ],
    allocations: overrides.allocations ?? [],
  }
}

function makeApiError(options: {
  errorCode?: string
  context?: Record<string, unknown>
  issues?: Array<{ message?: string }>
  errors?: Record<string, string[]>
  message?: string
}) {
  return new ApiError({
    message: options.message ?? 'Request failed.',
    status: 400,
    url: '/api/accounting/general-journal-entry',
    body: {
      errorCode: options.errorCode,
      context: options.context,
      issues: options.issues,
      errors: options.errors,
    },
  })
}

async function flushUi() {
  await new Promise((resolve) => window.setTimeout(resolve, 60))
}

function queryButtonByTitle(title: string): HTMLButtonElement | null {
  const node = document.querySelector(`button[title="${title}"]`)
  return node instanceof HTMLButtonElement ? node : null
}

function clickButtonByTitle(title: string) {
  const button = queryButtonByTitle(title)
  if (!button) throw new Error(`Button with title "${title}" not found.`)
  button.click()
}

function setDateInput(index: number, value: string) {
  const input = document.querySelectorAll('input[type="date"]')[index]
  if (!(input instanceof HTMLInputElement)) throw new Error(`Date input ${index} not found.`)
  input.value = value
  input.dispatchEvent(new Event('input', { bubbles: true }))
  input.dispatchEvent(new Event('change', { bubbles: true }))
}

function setCheckbox(index: number, checked: boolean) {
  const input = document.querySelectorAll('input[type="checkbox"]')[index]
  if (!(input instanceof HTMLInputElement)) throw new Error(`Checkbox ${index} not found.`)
  input.checked = checked
  input.dispatchEvent(new Event('input', { bubbles: true }))
  input.dispatchEvent(new Event('change', { bubbles: true }))
}

function setSelect(index: number, value: string) {
  const select = document.querySelectorAll('select')[index]
  if (!(select instanceof HTMLSelectElement)) throw new Error(`Select ${index} not found.`)
  select.value = value
  select.dispatchEvent(new Event('input', { bubbles: true }))
  select.dispatchEvent(new Event('change', { bubbles: true }))
}

async function renderPage(initialUrl: string, props: { listPath?: string | null } = {}) {
  const pinia = createPinia()
  useAccessStore(pinia).current = {
    isAuthenticated: true, isActive: true, isBootstrapAdmin: true, accessVersion: 1, permissions: [],
  }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      {
        path: '/accounting/general-journal-entries/new',
        component: NgbGeneralJournalEntryEditPage,
      },
      {
        path: '/accounting/general-journal-entries/:id',
        component: NgbGeneralJournalEntryEditPage,
      },
      {
        path: '/journal/:id',
        component: NgbGeneralJournalEntryEditPage,
      },
      {
        path: '/dashboard',
        component: {
          template: '<div>Dashboard</div>',
        },
      },
      {
        path: '/',
        component: NgbGeneralJournalEntryEditPage,
      },
    ],
  })

  await router.push(initialUrl)
  await router.isReady()

  const view = await render(NgbGeneralJournalEntryEditPage, {
    props,
    global: {
      plugins: [pinia, router],
    },
  })

  await flushUi()

  return {
    pinia,
    router,
    view,
  }
}

beforeEach(() => {
  vi.resetAllMocks()

  gjeEditMocks.auth.userName = 'QA Owner'

  gjeEditMocks.lookupStore.ensureCoaLabels.mockResolvedValue(undefined)
  gjeEditMocks.lookupStore.ensureDocumentLabels.mockResolvedValue(undefined)
  gjeEditMocks.lookupStore.ensureAnyDocumentLabels.mockResolvedValue(undefined)
  gjeEditMocks.lookupStore.ensureCatalogLabels.mockResolvedValue(undefined)
  gjeEditMocks.lookupStore.labelForCatalog.mockImplementation((catalogType: string, id: string) => `${catalogType}:${id}`)
  gjeEditMocks.lookupStore.labelForAnyDocument.mockImplementation((documentTypes: string[], id: string) =>
    gjeEditMocks.lookupState.documentLabels[documentTypes[0] ?? '']?.[id] ?? id,
  )
  gjeEditMocks.lookupStore.labelForCoa.mockImplementation((id: string) =>
    gjeEditMocks.lookupState.coaLabels[id] ?? id,
  )
  gjeEditMocks.lookupStore.labelForDocument.mockImplementation((documentType: string, id: string) =>
    gjeEditMocks.lookupState.documentLabels[documentType]?.[id] ?? id,
  )

  gjeEditMocks.copyAppLink.mockResolvedValue(true)

  gjeEditMocks.getAccountContext.mockImplementation(async (accountId: string) => ({
    accountId,
    code: accountId,
    name: gjeEditMocks.lookupState.coaLabels[accountId] ?? accountId,
    dimensionRules: [],
  }))

  gjeEditMocks.getEntry.mockResolvedValue(clone(makeDetails()))
  gjeEditMocks.createDraft.mockResolvedValue(clone(makeDetails({
    id: 'gje-created',
    number: 'JE-100',
  })))
  gjeEditMocks.updateHeader.mockResolvedValue(clone(makeDetails({
    id: 'gje-created',
    number: 'JE-100',
  })))
  gjeEditMocks.replaceLines.mockResolvedValue(clone(makeDetails({
    id: 'gje-created',
    number: 'JE-100',
    lines: [
      {
        lineNo: 1,
        side: 1,
        accountId: 'cash-id',
        amount: 1250.5,
        memo: 'Debit leg',
        dimensionSetId: 'set-1',
        dimensions: [],
      },
      {
        lineNo: 2,
        side: 2,
        accountId: 'revenue-id',
        amount: 1250.5,
        memo: 'Credit leg',
        dimensionSetId: 'set-2',
        dimensions: [],
      },
    ],
  })))
})

test('a parameterized journal route treats new as a draft and never requests a record named new', async () => {
  const { view } = await renderPage('/journal/new')
  await expect.element(view.getByText('New General Journal Entry', { exact: true })).toBeVisible()
  expect(gjeEditMocks.getEntry).not.toHaveBeenCalled()
  await expect.element(view.getByPlaceholder('Explain the journal entry')).toBeEnabled()
})

test('a create-only actor can save the initial draft without submitting protected edits', async () => {
  const { pinia } = await renderPage('/accounting/general-journal-entries/new')
  const access = useAccessStore(pinia)
  access.current!.isBootstrapAdmin = false
  access.permissionKeys = new Set(['document.general_journal_entry.create'])
  await flushUi()

  clickButtonByTitle('Save')
  await flushUi()
  expect(gjeEditMocks.createDraft).toHaveBeenCalledOnce()
  expect(gjeEditMocks.updateHeader).not.toHaveBeenCalled()
  expect(gjeEditMocks.replaceLines).not.toHaveBeenCalled()
})

test('rechecks create permission when Save is clicked before the button updates', async () => {
  const { pinia, router, view } = await renderPage('/accounting/general-journal-entries/new')
  const save = view.getByTitle('Save')
  await expect.element(save).toBeEnabled()

  const access = useAccessStore(pinia)
  access.current!.isBootstrapAdmin = false
  clickButtonByTitle('Save')

  await expect.element(save).toBeDisabled()
  expect(gjeEditMocks.createDraft).not.toHaveBeenCalled()
  expect(router.currentRoute.value.path).toBe('/accounting/general-journal-entries/new')
})

test('creates a new draft, saves header and lines, and replaces the route with the new entry id', async () => {
  await page.viewport(1280, 900)

  const { router, view } = await renderPage('/accounting/general-journal-entries/new')

  setDateInput(0, '2026-04-10')
  await view.getByPlaceholder('Optional business reason code').fill('APR_CLOSE')
  await view.getByPlaceholder('Explain the journal entry').fill('April close adjustments')
  await view.getByPlaceholder('External ticket, import id, or source ref').fill('EXT-42')
  setCheckbox(0, true)
  setDateInput(1, '2026-04-30')
  await view.getByRole('button', { name: 'Set sample lines' }).click()
  clickButtonByTitle('Save')
  await flushUi()

  expect(gjeEditMocks.createDraft).toHaveBeenCalledWith({
    dateUtc: '2026-04-10T12:00:00Z',
  })
  expect(gjeEditMocks.updateHeader).toHaveBeenCalledWith('gje-created', {
    updatedBy: 'QA Owner',
    journalType: 1,
    reasonCode: 'APR_CLOSE',
    memo: 'April close adjustments',
    externalReference: 'EXT-42',
    autoReverse: true,
    autoReverseOnUtc: '2026-04-30',
  })
  expect(gjeEditMocks.replaceLines).toHaveBeenCalledWith('gje-created', {
    updatedBy: 'QA Owner',
    lines: [
      {
        side: 1,
        accountId: 'cash-id',
        amount: 1250.5,
        memo: 'Debit leg',
        dimensions: [],
      },
      {
        side: 2,
        accountId: 'revenue-id',
        amount: 1250.5,
        memo: 'Credit leg',
        dimensions: [],
      },
    ],
  })
  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-created')
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Saved',
    tone: 'success',
  }))
  await expect.element(view.getByText('General Journal Entry JE-100')).toBeVisible()
})

test('loads an existing entry, hydrates lookup labels, and wires share, audit, back, and deletion actions', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-10',
    number: 'JE-010',
    reversalOfDocumentId: 'source-doc-1',
    reversalOfDocumentDisplay: 'General Journal Entry JE-0005 4/14/2026',
    allocations: [
      {
        entryNo: 100,
        debitLineNo: 1,
        creditLineNo: 2,
        amount: 1250.5,
      },
    ],
  })))
  gjeEditMocks.markForDeletion.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-10',
    number: 'JE-010',
    reversalOfDocumentId: 'source-doc-1',
    reversalOfDocumentDisplay: 'General Journal Entry JE-0005 4/14/2026',
    isMarkedForDeletion: true,
  })))
  gjeEditMocks.unmarkForDeletion.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-10',
    number: 'JE-010',
    reversalOfDocumentId: 'source-doc-1',
    reversalOfDocumentDisplay: 'General Journal Entry JE-0005 4/14/2026',
    isMarkedForDeletion: false,
  })))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-10')

  expect(gjeEditMocks.getEntry).toHaveBeenCalledTimes(1)
  expect(gjeEditMocks.getEntry).toHaveBeenCalledWith('gje-10', { signal: expect.any(AbortSignal) })
  expect(gjeEditMocks.lookupStore.ensureCoaLabels).not.toHaveBeenCalled()
  expect(gjeEditMocks.lookupStore.ensureDocumentLabels).not.toHaveBeenCalled()
  expect(gjeEditMocks.getAccountContext).not.toHaveBeenCalled()

  await expect.element(view.getByText('Reversal Of: General Journal Entry JE-0005 4/14/2026')).toBeVisible()
  expect(view.getByTestId('gje-line-0').element().textContent ?? '').toContain('1100 — Cash')
  await expect.element(view.getByText('Allocations')).toBeVisible()

  clickButtonByTitle('Share link')
  expect(gjeEditMocks.copyAppLink).toHaveBeenCalledWith(
    router,
    gjeEditMocks.toasts,
    '/accounting/general-journal-entries/gje-10',
  )

  clickButtonByTitle('Audit log')
  await expect.element(view.getByText('Audit entity: General Journal Entry JE-010')).toBeVisible()
  await view.getByRole('button', { name: 'Audit close' }).click()
  await flushUi()

  clickButtonByTitle('Audit log')
  await view.getByRole('button', { name: 'Drawer close' }).click()
  await flushUi()

  clickButtonByTitle('Mark for deletion')
  await flushUi()
  await expect.element(view.getByText('This document is marked for deletion. Restore it to edit or continue the workflow.')).toBeVisible()
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Marked for deletion',
    tone: 'warn',
  }))

  clickButtonByTitle('Unmark for deletion')
  await flushUi()
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Restored',
    tone: 'success',
  }))

  await view.getByRole('button', { name: 'Header back' }).click()
  expect(gjeEditMocks.navigateBack).toHaveBeenCalledTimes(1)
  expect(gjeEditMocks.navigateBack.mock.calls[0]?.[2]).toBe('/accounting/general-journal-entries')
})

test('opens a linked audit view and removes only its query flag when closed', async () => {
  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({ id: 'gje-audit', number: 'JE-AUDIT' })))
  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-audit?view=audit&back=retained')

  await expect.element(view.getByText('Audit entity: General Journal Entry JE-AUDIT')).toBeVisible()
  await view.getByRole('button', { name: 'Audit close' }).click()

  await vi.waitFor(() => expect(router.currentRoute.value.query).toEqual({ back: 'retained' }))
  await expect.element(view.getByText('Audit entity: General Journal Entry JE-AUDIT')).not.toBeInTheDocument()
})

test('does not open an audit view for an unsaved journal entry', async () => {
  const { view } = await renderPage('/accounting/general-journal-entries/new?view=audit')

  await expect.element(view.getByRole('button', { name: 'Audit close' })).not.toBeInTheDocument()
  expect(gjeEditMocks.getEntry).not.toHaveBeenCalled()
})

test('saves draft changes before submit, then advances through approve and post workflow states', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.updateHeader.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.replaceLines.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.submit.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 1,
    approvalState: 2,
  })))
  gjeEditMocks.approve.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 1,
    approvalState: 3,
  })))
  gjeEditMocks.post.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-20',
    number: 'JE-020',
    status: 2,
    approvalState: 3,
  })))

  const { view } = await renderPage('/accounting/general-journal-entries/gje-20')

  await view.getByPlaceholder('Explain the journal entry').fill('Ready for workflow')
  clickButtonByTitle('Submit')
  await flushUi()

  expect(gjeEditMocks.updateHeader).toHaveBeenCalledWith('gje-20', expect.objectContaining({
    memo: 'Ready for workflow',
    updatedBy: 'QA Owner',
  }))
  expect(gjeEditMocks.replaceLines).toHaveBeenCalledWith('gje-20', expect.objectContaining({
    updatedBy: 'QA Owner',
    lines: [
      {
        side: 1,
        accountId: 'cash-id',
        amount: 1250.5,
        memo: 'Cash debit',
        dimensions: [],
      },
      {
        side: 2,
        accountId: 'revenue-id',
        amount: 1250.5,
        memo: 'Revenue credit',
        dimensions: [],
      },
    ],
  }))
  expect(gjeEditMocks.submit).toHaveBeenCalledWith('gje-20', {})
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Submitted',
    tone: 'success',
  }))
  expect(queryButtonByTitle('Approve')).not.toBeNull()

  clickButtonByTitle('Approve')
  await flushUi()
  expect(gjeEditMocks.approve).toHaveBeenCalledWith('gje-20', {})
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Approved',
    tone: 'success',
  }))
  expect(queryButtonByTitle('Post')).not.toBeNull()

  clickButtonByTitle('Post')
  await flushUi()
  expect(gjeEditMocks.post).toHaveBeenCalledWith('gje-20', {})
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Posted',
    tone: 'success',
  }))
  expect(queryButtonByTitle('Reverse')).not.toBeNull()
})

test('reverses a posted journal entry with workflow inputs and replaces the route to the reversal entry', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-posted-1',
    number: 'JE-POSTED-1',
    status: 2,
    approvalState: 3,
    lines: [
      {
        lineNo: 1,
        side: 1,
        accountId: 'posted-cash-id',
        amount: 500,
        memo: 'Posted cash',
        dimensionSetId: 'set-1',
        dimensions: [],
      },
      {
        lineNo: 2,
        side: 2,
        accountId: 'posted-accrual-id',
        amount: 500,
        memo: 'Posted accrual',
        dimensionSetId: 'set-2',
        dimensions: [],
      },
    ],
  })))
  gjeEditMocks.reverse.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-reversal-1',
    number: 'JE-REV-1',
    status: 1,
    approvalState: 1,
    reversalOfDocumentId: 'gje-posted-1',
    reversalOfDocumentDisplay: 'General Journal Entry JE-POSTED-1 4/15/2026',
  })))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-posted-1')

  await view.getByRole('button', { name: 'Workflow' }).click()
  setDateInput(2, '2026-05-20')
  setCheckbox(1, false)
  clickButtonByTitle('Reverse')
  await flushUi()

  expect(gjeEditMocks.reverse).toHaveBeenCalledWith('gje-posted-1', {
    reversalDateUtc: '2026-05-20T12:00:00Z',
    postImmediately: false,
  })
  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-reversal-1')
  expect(gjeEditMocks.getEntry).toHaveBeenCalledTimes(1)
  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Reversed',
    tone: 'success',
  }))
  await expect.element(view.getByText('Reversal Of: General Journal Entry JE-POSTED-1 4/15/2026')).toBeVisible()
})

test('surfaces validation summary errors and keeps the route stable when submit cannot save the draft first', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-30',
    number: 'JE-030',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.updateHeader.mockRejectedValueOnce(makeApiError({
    errorCode: 'gje.business_field.required',
    context: {
      field: 'Memo',
    },
    issues: [{ message: 'Provide memo before submit.' }],
  }))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-30')

  clickButtonByTitle('Submit')
  await flushUi()

  expect(gjeEditMocks.submit).not.toHaveBeenCalled()
  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-30')
  await expect.element(view.getByText('Memo is required.')).toBeVisible()
  await expect.element(view.getByText('Provide memo before submit.')).toBeVisible()
  expect(queryButtonByTitle('Submit')?.disabled).toBe(false)
})

test('maps submit failures into friendly validation text and re-enables the workflow action', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-31',
    number: 'JE-031',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.updateHeader.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-31',
    number: 'JE-031',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.replaceLines.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-31',
    number: 'JE-031',
    status: 1,
    approvalState: 1,
  })))
  gjeEditMocks.submit.mockRejectedValueOnce(makeApiError({
    errorCode: 'gje.lines.unbalanced',
    context: {
      debit: 1250.5,
      credit: 500,
    },
  }))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-31')

  clickButtonByTitle('Submit')
  await flushUi()

  expect(gjeEditMocks.submit).toHaveBeenCalledWith('gje-31', {})
  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-31')
  await expect.element(view.getByText('Journal is unbalanced. Debit 1,250.50 vs Credit 500.00.')).toBeVisible()
  expect(queryButtonByTitle('Submit')?.disabled).toBe(false)
})

test('keeps approve and reject actions usable after workflow failures', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-32',
    number: 'JE-032',
    status: 1,
    approvalState: 2,
  })))
  gjeEditMocks.approve.mockRejectedValueOnce(makeApiError({
    issues: [{ message: 'Approval quorum is missing.' }],
  }))
  gjeEditMocks.reject.mockRejectedValueOnce(makeApiError({
    errors: {
      rejectReason: ['Reject reason is too long.'],
    },
  }))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-32')

  clickButtonByTitle('Approve')
  await flushUi()

  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-32')
  await expect.element(view.getByText('Approval quorum is missing.')).toBeVisible()
  expect(queryButtonByTitle('Approve')?.disabled).toBe(false)

  await view.getByRole('button', { name: 'Workflow' }).click()
  await view.getByPlaceholder('Required when rejecting').fill('Needs more detail before approval')
  clickButtonByTitle('Reject')
  await flushUi()

  await expect.element(view.getByText('Reject reason is too long.')).toBeVisible()
  expect(queryButtonByTitle('Reject')?.disabled).toBe(false)

  gjeEditMocks.reject.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-32',
    number: 'JE-032',
    status: 1,
    approvalState: 4,
    rejectReason: 'Needs more detail before approval',
  })))
  clickButtonByTitle('Reject')
  await flushUi()

  expect(gjeEditMocks.toasts.push).toHaveBeenCalledWith(expect.objectContaining({
    title: 'Rejected',
    tone: 'warn',
  }))
  await expect.element(view.getByTestId('badge-warn')).toHaveTextContent('Rejected')
})

test('shows posting failures in the validation summary and restores the post action state', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-33',
    number: 'JE-033',
    status: 1,
    approvalState: 3,
  })))
  gjeEditMocks.post.mockRejectedValueOnce(makeApiError({
    errors: {
      posting: ['Posting period is locked.'],
    },
  }))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-33')

  clickButtonByTitle('Post')
  await flushUi()

  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-33')
  await expect.element(view.getByText('Posting period is locked.')).toBeVisible()
  expect(queryButtonByTitle('Post')?.disabled).toBe(false)
})

test('keeps the current route and reverse action available when reversal fails', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({
    id: 'gje-posted-2',
    number: 'JE-POSTED-2',
    status: 2,
    approvalState: 3,
  })))
  gjeEditMocks.reverse.mockRejectedValueOnce(makeApiError({
    errorCode: 'gje.line.dimensions.invalid',
    context: {
      lineNo: 2,
      accountCode: '2100',
      reason: 'missing_required_dimension',
    },
  }))

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-posted-2')

  await view.getByRole('button', { name: 'Workflow' }).click()
  clickButtonByTitle('Reverse')
  await flushUi()

  expect(router.currentRoute.value.fullPath).toBe('/accounting/general-journal-entries/gje-posted-2')
  await expect.element(view.getByText('Line 2 has invalid dimensions. Account: 2100. Reason: missing required dimension.')).toBeVisible()
  expect(queryButtonByTitle('Reverse')?.disabled).toBe(false)
})

test('hydrates optional header fields, actor fallbacks, account labels, dimensions, and an empty line collection', async () => {
  await page.viewport(1280, 900)

  Reflect.set(gjeEditMocks.auth, 'userName', null)
  const sparseDetails = clone(makeDetails({
    id: 'gje-system',
    display: 'System allocation journal',
    source: 2,
    lines: [
      {
        lineNo: 1,
        side: 1,
        accountId: 'cash-id',
        accountDisplay: null,
        amount: 10,
        memo: null,
        dimensionSetId: 'set-1',
        dimensions: [{
          dimensionId: 'department',
          valueId: 'department-1',
          display: null,
        }],
      },
      {
        lineNo: 2,
        side: 2,
        accountId: 'unknown-id',
        accountDisplay: null,
        amount: 10,
        memo: null,
        dimensionSetId: 'set-2',
        dimensions: [],
      },
    ],
    accountContexts: [{
      accountId: 'cash-id',
      code: '1100',
      name: 'Cash',
      dimensionRules: [],
    }],
  }))
  Object.assign(sparseDetails.header, {
    reasonCode: null,
    memo: null,
    externalReference: null,
    initiatedBy: '   ',
    submittedBy: null,
    approvedBy: null,
    rejectedBy: null,
    postedBy: null,
  })
  gjeEditMocks.getEntry.mockResolvedValueOnce(sparseDetails)

  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-system')

  await expect.element(view.getByText('System allocation journal')).toBeVisible()
  await expect.element(view.getByText('This is a system-generated journal entry. Header and lines are read-only.')).toBeVisible()
  expect(view.getByTestId('gje-line-0').element().textContent ?? '').toContain('1100 — Cash')
  expect(view.getByTestId('gje-line-1').element().textContent ?? '').toContain('unknown-id')
  const initiatedByInput = view.getByTestId('form-row-Initiated By').element().querySelector('input')
  expect(initiatedByInput?.value).toBe('Current user')

  await view.getByRole('button', { name: 'Workflow' }).click()
  for (const label of ['Submitted By', 'Approved By', 'Rejected By', 'Posted By', 'Reverse Initiated By']) {
    const actorInput = view.getByTestId(`form-row-${label}`).element().querySelector('input')
    expect(actorInput?.value).toBe('Current user')
  }

  const emptyDetails = clone(makeDetails({
    id: 'gje-empty',
    number: '',
    display: '',
    approvalState: 4,
    lines: [],
    accountContexts: [],
  }))
  Reflect.deleteProperty(emptyDetails, 'accountContexts')
  gjeEditMocks.getEntry.mockResolvedValueOnce(emptyDetails)
  await router.push('/accounting/general-journal-entries/gje-empty')
  await flushUi()

  await expect.element(view.getByRole('heading', { name: 'General Journal Entry' })).toBeVisible()
  await expect.element(view.getByTestId('badge-warn')).toHaveTextContent('Rejected')
  await view.getByRole('button', { name: 'Lines' }).click()
  expect(view.getByTestId('gje-line-0').element().textContent ?? '').toContain('line:1:none:')
})

test('normalizes blank header and boundary line values in the saved draft request', async () => {
  await page.viewport(1280, 900)

  const { view } = await renderPage('/accounting/general-journal-entries/new')

  setSelect(0, '2')
  await view.getByPlaceholder('Optional business reason code').fill('   ')
  await view.getByPlaceholder('Explain the journal entry').fill('   ')
  await view.getByPlaceholder('External ticket, import id, or source ref').fill('   ')
  await view.getByRole('button', { name: 'Set boundary lines' }).click()
  clickButtonByTitle('Save')
  await flushUi()

  expect(gjeEditMocks.updateHeader).toHaveBeenCalledWith('gje-created', {
    updatedBy: 'QA Owner',
    journalType: 2,
    reasonCode: null,
    memo: null,
    externalReference: null,
    autoReverse: false,
    autoReverseOnUtc: null,
  })
  expect(gjeEditMocks.replaceLines).toHaveBeenCalledWith('gje-created', {
    updatedBy: 'QA Owner',
    lines: [{
      side: 1,
      accountId: 'cash-id',
      amount: 0,
      memo: null,
      dimensions: [{ dimensionId: 'department', valueId: 'department-1' }],
    }],
  })
})

test('maps every journal business validation code including missing error context', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({ id: 'gje-errors' })))
  gjeEditMocks.updateHeader
    .mockRejectedValueOnce(makeApiError({ errorCode: 'gje.lines.required' }))
    .mockRejectedValueOnce(makeApiError({ errorCode: 'gje.lines.debit_and_credit_required' }))
    .mockRejectedValueOnce(makeApiError({ errorCode: 'gje.lines.unbalanced' }))
    .mockRejectedValueOnce(makeApiError({ errorCode: 'gje.business_field.required' }))
    .mockRejectedValueOnce(makeApiError({ errorCode: 'gje.line.dimensions.invalid' }))
    .mockRejectedValueOnce(makeApiError({ message: '' }))

  const { view } = await renderPage('/accounting/general-journal-entries/gje-errors')
  const expectedMessages = [
    'Add at least one journal line.',
    'Add at least one debit line and one credit line.',
    'Journal is unbalanced. Debit 0.00 vs Credit 0.00.',
    'Field is required.',
    'Line ? has invalid dimensions.',
    'Request failed.',
  ]

  for (const expectedMessage of expectedMessages) {
    clickButtonByTitle('Submit')
    await flushUi()
    await expect.element(view.getByText(expectedMessage)).toBeVisible()
    expect(queryButtonByTitle('Submit')?.disabled).toBe(false)
  }
})

test('shows native and non-error failures from load and deletion operations', async () => {
  await page.viewport(1280, 900)

  gjeEditMocks.getEntry.mockRejectedValueOnce(new Error('Loading the journal failed.'))
  const { router, view } = await renderPage('/accounting/general-journal-entries/gje-load-error')

  await expect.element(view.getByText('Loading the journal failed.')).toBeVisible()

  gjeEditMocks.getEntry.mockResolvedValueOnce(clone(makeDetails({ id: 'gje-delete-error' })))
  await router.push('/accounting/general-journal-entries/gje-delete-error')
  await flushUi()
  gjeEditMocks.markForDeletion.mockRejectedValueOnce('Deletion failed.')
  clickButtonByTitle('Mark for deletion')
  await flushUi()

  await expect.element(view.getByText('Deletion failed.')).toBeVisible()
  expect(queryButtonByTitle('Mark for deletion')?.disabled).toBe(false)
})

test('uses an explicit list path for close navigation', async () => {
  await page.viewport(1280, 900)

  await renderPage('/', { listPath: '  /custom-journal-list  ' })

  clickButtonByTitle('Close')
  expect(gjeEditMocks.navigateBack).toHaveBeenCalledWith(
    expect.anything(),
    expect.anything(),
    '/custom-journal-list',
  )
})

test('falls back to the standard list path when mounted at the router root', async () => {
  await page.viewport(1280, 900)

  await renderPage('/')

  clickButtonByTitle('Close')
  expect(gjeEditMocks.navigateBack.mock.calls.at(-1)?.[2]).toBe('/accounting/general-journal-entries')
})

test('ignores successful and failed journal loads that settle after unmount', async () => {
  await page.viewport(1280, 900)

  let resolveEntry!: (value: unknown) => void
  gjeEditMocks.getEntry.mockReturnValueOnce(new Promise((resolve) => {
    resolveEntry = resolve
  }))
  const successful = await renderPage('/accounting/general-journal-entries/gje-late-success')
  successful.view.unmount()
  resolveEntry(clone(makeDetails({ id: 'gje-late-success' })))
  await flushUi()

  gjeEditMocks.getEntry.mockReset()
  let rejectEntry!: (cause: unknown) => void
  gjeEditMocks.getEntry.mockReturnValueOnce(new Promise((_resolve, reject) => {
    rejectEntry = reject
  }))
  const failed = await renderPage('/accounting/general-journal-entries/gje-late-failure')
  failed.view.unmount()
  rejectEntry(new Error('late journal failure'))
  await flushUi()
})

vi.mock('../../../../src/ngb/business-objects/api', () => ({
  contentApi: {
    summary: async () => ({ attachments: 0, notes: 0 }),
    notes: vi.fn(),
  },
  startAttachmentDownload: vi.fn(),
  uploadBytes: vi.fn(),
}))

test('opens notes for the current journal entry through More', async () => {
  const { pinia, view } = await renderPage('/accounting/general-journal-entries/gje-content')
  useFeatureStore(pinia).current = [{ code: 'Notes', displayName: 'Notes', group: 'Attachments & Notes', enabled: true }]
  useAccessStore(pinia).current = {
    userId: null,
    authSubject: 'keycloak-administrator',
    isAuthenticated: true,
    isActive: true,
    isBootstrapAdmin: true,
    accessVersion: 0,
    roles: [],
    permissions: [],
  }
  vi.mocked(contentApi.notes).mockResolvedValue({ items: [], nextCursor: null })

  await view.getByRole('button', { name: 'More actions' }).click()
  await page.getByRole('menuitem', { name: 'Notes (0)' }).click()

  await expect.element(page.getByRole('textbox', { name: 'Add note' })).toBeVisible()
  expect(contentApi.notes).toHaveBeenCalledWith(
    { kind: 'GeneralJournalEntry', typeCode: 'general_journal_entry', id: 'gje-content' },
    null,
    expect.any(AbortSignal),
  )
})

vi.mock('../../../../src/ngb/api/http', async importOriginal => ({
  ...await importOriginal<typeof import('../../../../src/ngb/api/http')>(),
  httpGet: vi.fn(),
}))

test('follows an incoming journal reference and preserves the current journal as Back', async () => {
  const { router, view } = await renderPage('/accounting/general-journal-entries/posted-journal')
  const group = { kind: 'GeneralJournalEntry', typeCode: 'general_journal_entry', typeLabel: 'Journal entry', count: 1 }
  vi.mocked(httpGet).mockResolvedValueOnce({
    groups: [group], total: 1, nextCursor: null,
    items: [{
      source: { kind: group.kind, typeCode: group.typeCode, id: 'reversal' },
      typeLabel: group.typeLabel, display: 'Reversing entry', status: 'Posted', locations: [{ label: 'Reversal of', occurrences: 1 }],
    }],
  })
  await view.getByRole('button', { name: 'More actions' }).click()
  await page.getByRole('menuitem', { name: 'Where used' }).click()
  await page.getByRole('button', { name: 'Reversing entry' }).click()
  await expect.poll(() => router.currentRoute.value.path).toBe('/accounting/general-journal-entries/reversal')
  expect(router.currentRoute.value.fullPath).toContain('back=')
})

test('disables communication actions for unsaved journal edits without refetching on each edit', async () => {
  const id = 'journal-with-actions'
  gjeEditMocks.getEntry.mockResolvedValueOnce(makeDetails({ id }))
  const { pinia, view } = await renderPage('/accounting/general-journal-entries/' + id)
  vi.mocked(httpGet).mockClear().mockResolvedValueOnce({
    scenarios: [{ channel: 'Email', code: 'statement' }],
    canViewHistory: true,
  })
  useFeatureStore(pinia).current = [{ code: 'Communications', displayName: 'Communications', group: 'Platform', enabled: true }]
  await vi.waitFor(() => expect(httpGet).toHaveBeenCalledWith('/api/communications/capabilities', {
    kind: 'GeneralJournalEntry', typeCode: 'general_journal_entry', objectId: id,
  }, { signal: expect.any(AbortSignal) }))

  await view.getByPlaceholder('Explain the journal entry').fill('Edited memo')
  await view.getByRole('button', { name: 'More actions' }).click()
  const send = page.getByRole('menuitem', { name: 'Send Message (save changes first)' })
  const history = page.getByRole('menuitem', { name: /Communications$/ })
  await expect.element(send).toBeDisabled()
  await expect.element(history).toBeEnabled()
  await expect.element(send.getByTestId('icon-send')).toBeVisible()
  await expect.element(history.getByTestId('icon-mail')).toBeVisible()
  expect(httpGet).toHaveBeenCalledOnce()
})
