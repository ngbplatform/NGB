import { expect, test as base, type Page } from '@playwright/test'
import type { CurrentAccessDto } from '@ngbplatform/ui'

export const test = base.extend<{ pageErrors: void }>({
  pageErrors: [async ({ context }, use, info) => {
    const errors: string[] = []
    context.on('weberror', event => errors.push(event.error().message))
    await use()
    await info.attach('ngb-page-errors', {
      contentType: 'application/json',
      body: Buffer.from(JSON.stringify(errors)),
    })
    expect(errors, 'Unhandled JavaScript errors in the browser context').toEqual([])
  }, { auto: true }],
})

export async function signIn(page: Page, username: string) {
  const origin = process.env.NGB_EXAMPLE_ORIGIN
  const password = process.env.NGB_EXAMPLE_PASSWORD
  if (!origin || !password) throw new Error('The browser test host must provide an origin and password.')

  await page.goto(origin)
  await page.locator('input[name="username"]').fill(username)
  await page.locator('input[name="password"]').fill(password)
  const [response] = await Promise.all([
    page.waitForResponse(response => response.url() === `${origin}/api/security/me/access`
      && response.request().method() === 'GET'),
    page.locator('button[type="submit"], input[type="submit"]').first().click(),
  ])
  expect(response.status(), 'Current access after sign-in').toBe(200)
  const authorization = await response.request().headerValue('authorization')
  if (!authorization || !/^Bearer \S+$/i.test(authorization)) {
    throw new Error('The current access request is missing bearer authorization.')
  }
  const access: CurrentAccessDto = await response.json()
  expect(access.isAuthenticated).toBe(true)
  await expect(page.getByTestId('site-shell')).toBeVisible({ timeout: 30000 })
  return { origin, headers: { Authorization: authorization }, access }
}
