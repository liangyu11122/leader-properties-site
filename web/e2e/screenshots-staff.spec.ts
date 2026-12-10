import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { request, type APIRequestContext, type Page } from '@playwright/test'
import { ADMIN_PASSWORD, ADMIN_USER, API, ids, test } from './helpers'

// Not part of the normal run: SHOTS_DIR=<folder> npx playwright test screenshots-staff --project=chromium
// Fictional throw-away accounts on the throw-away e2e API only.
const dir = process.env.SHOTS_DIR
test.skip(!dir, 'set SHOTS_DIR to take review screenshots')
const PASSWORD = 'e2e-Plover-5521-lantern'

async function post(ctx: APIRequestContext, url: string, data?: unknown) {
  const me = (await (await ctx.get('/api/auth/me')).json()) as { csrfToken: string }
  return ctx.post(url, { data, headers: { 'X-CSRF-TOKEN': me.csrfToken } })
}

async function account(name: string, email: string, role: 'Admin' | 'Agent') {
  const boss = await request.newContext({ baseURL: API })
  await post(boss, '/api/auth/login', { username: ADMIN_USER, password: ADMIN_PASSWORD })
  const temporary = ((await (await post(boss, '/api/admin/users', { displayName: name, email, role })).json()) as { temporaryPassword: string }).temporaryPassword
  await boss.dispose()
  const own = await request.newContext({ baseURL: API })
  await post(own, '/api/auth/login', { username: email, password: temporary })
  await post(own, '/api/auth/change-password', { currentPassword: temporary, newPassword: PASSWORD })
  await own.dispose()
}

async function signInAs(page: Page, email: string) {
  const me = page.waitForResponse((r) => r.url().includes('/api/auth/me') && r.ok())
  await page.goto('/staff-login')
  await me
  await page.getByLabel('Email or username').fill(email)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('region', { name: 'Staff session' }).getByText(/Hello/).waitFor()
  await page.waitForLoadState('networkidle', { timeout: 10_000 }).catch(() => undefined)
}

test('review screenshots: staff bar, rental modal, Apply page, mail banner', async ({ page }) => {
  mkdirSync(dir!, { recursive: true })
  const stamp = Date.now().toString(36)
  const admin = `sample.admin.${stamp}@example.test`
  const agent = `sample.agent.${stamp}@example.test`
  await account('Sample Admin', admin, 'Admin')
  await account('Sample Agent', agent, 'Agent')
  const i = await ids()

  for (const w of [320, 1440]) {
    await page.setViewportSize({ width: w, height: 800 })
    for (const [who, email] of [['admin', admin], ['agent', agent]]) {
      await signInAs(page, email)
      await page.goto('/')
      await page.getByRole('region', { name: 'Staff session' }).waitFor()
      await page.waitForTimeout(600)
      await page.screenshot({ path: join(dir!, `staff-bar-${who}-${w}.png`), clip: { x: 0, y: 0, width: w, height: 160 } })
      await page.getByRole('button', { name: 'Log out' }).click()
      await page.getByRole('region', { name: 'Staff session' }).waitFor({ state: 'detached' })
    }
  }

  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto(`/property/${i.rent}`)
  await page.getByRole('button', { name: /email agent/i }).first().click()
  await page.locator('dialog[open]').getByText('Applying to rent?').waitFor()
  await page.screenshot({ path: join(dir!, 'rental-modal-apply-1440.png') })

  for (const w of [390, 1440]) {
    await page.setViewportSize({ width: w, height: 900 })
    await page.goto(`/property/${i.rent}/apply`)
    await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => undefined)
    await page.screenshot({ path: join(dir!, `apply-page-${w}.png`), fullPage: true })
  }

  await page.setViewportSize({ width: 1440, height: 900 })
  await signInAs(page, admin)
  await page.goto('/admin/settings')
  await page.getByTestId('mail-banner').waitFor()
  await page.getByTestId('mail-banner').scrollIntoViewIfNeeded()
  await page.getByTestId('mail-banner').evaluate((el) => el.scrollIntoView({ block: 'start' }))
  await page.screenshot({ path: join(dir!, 'settings-email-banner-1440.png') })
  await page.locator('.check-row').first().evaluate((el) => el.scrollIntoView({ block: 'center' }))
  await page.screenshot({ path: join(dir!, 'settings-email-switches-1440.png') })
})
