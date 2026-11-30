import { defineComponent, h, nextTick } from 'vue'
import { render } from 'vitest-browser-vue'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import preset from '../../ngb-ui-framework/tailwind-preset.js'

const state = vi.hoisted(() => ({
  push: vi.fn(), logout: vi.fn(), accessLoad: vi.fn(), menuLoad: vi.fn(),
  openPalette: vi.fn(),
  hotkeys: vi.fn(),
  route: { path: '/roles', meta: { bare: false } },
  groups: [
    { label: 'Administration', items: [{ route: '/roles', label: 'Roles', icon: 'shield' }] },
    { label: 'Docs', items: [{ route: 'https://example.org/docs', label: 'Docs', icon: 'book' }] },
    { label: 'Empty', items: [] },
  ],
}))
vi.mock('vue-router', () => ({ useRouter: () => ({ push: state.push }), useRoute: () => state.route }))
vi.mock('@ngbplatform/ui', () => ({
  useAuthStore: () => ({ userName: 'Administrator', logout: state.logout }),
  useAccessStore: () => ({ load: state.accessLoad }),
  useMainMenuStore: () => ({ groups: state.groups, load: state.menuLoad }),
  useCommandPaletteStore: () => ({ open: state.openPalette }),
  useCommandPaletteHotkeys: state.hotkeys,
  NgbCommandPaletteDialog: defineComponent({ setup: () => () => h('div', 'Command palette') }),
  NgbSiteShell: defineComponent({
    props: ['nodes'],
    emits: ['navigate', 'open-palette', 'sign-out'],
    setup(props, { emit, slots }) {
      return () => h('div', [
        h('pre', JSON.stringify(props.nodes)),
        h('button', { onClick: () => emit('navigate', props.nodes[0].children[0].route) }, 'Roles'),
        h('button', { onClick: () => emit('navigate', props.nodes[1].route) }, 'Docs'),
        h('button', { onClick: () => emit('open-palette') }, 'Search'),
        h('button', { onClick: () => emit('sign-out') }, 'Sign out'),
        slots.default?.(),
      ])
    },
  }),
}))

beforeEach(() => {
  vi.clearAllMocks()
  state.route.meta.bare = false
})

afterEach(() => {
  vi.restoreAllMocks()
})

it('maps platform navigation and forwards shell actions', async () => {
  const open = vi.spyOn(window, 'open').mockReturnValue(null)
  const { default: App } = await import('../../../packaging/templates/content/web/src/App.vue')
  const screen = render(App, { global: { stubs: { RouterView: true } } })
  await nextTick()
  expect(state.accessLoad).toHaveBeenCalledOnce()
  expect(state.menuLoad).toHaveBeenCalledOnce()
  expect(state.hotkeys).toHaveBeenCalledOnce()
  expect(screen.container.textContent).toContain('Command palette')
  await screen.getByRole('button', { name: 'Roles' }).click()
  await screen.getByRole('button', { name: 'Docs' }).click()
  await screen.getByRole('button', { name: 'Search' }).click()
  await screen.getByRole('button', { name: 'Sign out' }).click()
  expect(state.push.mock.calls).toEqual([['/roles']])
  expect(open).toHaveBeenCalledWith('https://example.org/docs', '_blank', 'noopener')
  expect(state.openPalette).toHaveBeenCalledOnce()
  expect(state.logout).toHaveBeenCalledOnce()
  expect(screen.container.textContent).toContain('Administration')
  expect(preset.darkMode).toBe('class')
  expect(preset.theme.extend.colors['ngb-bg']).toBe('var(--ngb-bg)')
})

it('renders only the routed page for bare routes', async () => {
  state.route.meta.bare = true
  const { default: App } = await import('../../../packaging/templates/content/web/src/App.vue')
  const page = defineComponent({ setup: () => () => h('main', 'Routed page') })
  const screen = render(App, { global: { stubs: { RouterView: page } } })
  expect(screen.container.textContent).toBe('Routed page')
})
