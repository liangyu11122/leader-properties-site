import { request, type APIRequestContext, type Page } from '@playwright/test'
import { ADMIN_PASSWORD, ADMIN_USER, API, expect, test } from './helpers'

// Throw-away accounts for the throw-away e2e API. Fictional data only: this repository is public.
const PASSWORD = 'e2e-Plover-5521-lantern'
// beforeAll can run more than once in the same worker (fully parallel mode), so every run makes fresh accounts.
let stamp = ''
let agent = { name: 'Ada Agent', email: '' }
let admin = { name: 'Bea Admin', email: '' }
function freshAccounts() {
  stamp = `${Date.now().toString(36)}${Math.floor(Math.random() * 1e6).toString(36)}`
  agent = { name: 'Ada Agent', email: `ada.${stamp}@example.test` }
  admin = { name: 'Bea Admin', email: `bea.${stamp}@example.test` }
}

interface Me { csrfToken: string }

async function csrf(ctx: APIRequestContext): Promise<string> {
  return ((await (await ctx.get('/api/auth/me')).json()) as Me).csrfToken
}

async function post(ctx: APIRequestContext, url: string, data?: unknown) {
  return ctx.post(url, { data, headers: { 'X-CSRF-TOKEN': await csrf(ctx) } })
}

/** Creates a person through the Users API (as the shared e2e login) and returns their one-time temporary password. */
async function createUser(name: string, email: string, role: 'Admin' | 'Agent') {
  const ctx = await request.newContext({ baseURL: API })
  const login = await post(ctx, '/api/auth/login', { username: ADMIN_USER, password: ADMIN_PASSWORD })
  expect(login.status(), await login.text()).toBe(200)
  const res = await post(ctx, '/api/admin/users', { displayName: name, email, role })
  expect(res.status(), await res.text()).toBe(200)
  const body = (await res.json()) as { temporaryPassword: string }
  await ctx.dispose()
  return body.temporaryPassword
}

async function setOwnPassword(email: string, temporary: string) {
  const ctx = await request.newContext({ baseURL: API })
  const login = await post(ctx, '/api/auth/login', { username: email, password: temporary })
  expect(login.status(), await login.text()).toBe(200)
  const change = await post(ctx, '/api/auth/change-password', { currentPassword: temporary, newPassword: PASSWORD })
  expect(change.status(), await change.text()).toBe(200)
  await ctx.dispose()
}

async function signInAs(page: Page, email: string, password = PASSWORD) {
  const me = page.waitForResponse((r) => r.url().includes('/api/auth/me') && r.ok())
  await page.goto('/staff-login')
  await me
  await page.getByLabel('Email or username').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
}

const SIZES = [
  { name: 'phone 320', width: 320, height: 640 },
  { name: 'phone 390', width: 390, height: 844 },
  { name: 'tablet 768', width: 768, height: 1024 },
  { name: 'desktop 1440', width: 1440, height: 900 },
]

test.describe('staff accounts and roles', () => {
  test.beforeAll(async () => {
    freshAccounts()
    await setOwnPassword(agent.email, await createUser(agent.name, agent.email, 'Agent'))
    await setOwnPassword(admin.email, await createUser(admin.name, admin.email, 'Admin'))
  })

  for (const size of SIZES) {
    test(`admin sees Hello, a role badge and Settings - ${size.name}`, async ({ page }) => {
      await page.setViewportSize(size)
      await signInAs(page, admin.email)
      const bar = page.getByRole('region', { name: 'Staff session' })
      await expect(bar).toContainText(`Hello ${admin.name}`)
      await expect(bar.getByText('Admin', { exact: true })).toBeVisible()
      await expect(bar.getByRole('link', { name: 'Settings' })).toBeVisible()
      await expect(bar.getByRole('link', { name: 'Change password' })).toHaveCount(0)
      await expect(bar.getByRole('button', { name: 'Log out' })).toBeVisible()
      await expect(page).toHaveURL(/\/admin$/)

      // Settings on the left; Hello, the role badge and Log out on the right. On the narrowest phone the two groups may stack, never overflow.
      const settings = (await bar.getByRole('link', { name: /^Settings/ }).boundingBox())!
      const hello = (await bar.getByText(`Hello ${admin.name}`).boundingBox())!
      const logout = (await bar.getByRole('button', { name: 'Log out' }).boundingBox())!
      const stacked = settings.y + settings.height <= hello.y + 0.5
      if (stacked) expect(size.width).toBeLessThan(390)
      else expect(settings.x + settings.width).toBeLessThanOrEqual(hello.x + 0.5)
      expect(hello.x + hello.width).toBeLessThanOrEqual(logout.x + 0.5)
      expect(Math.abs((hello.y + hello.height / 2) - (logout.y + logout.height / 2))).toBeLessThan(logout.height / 2)
      expect(logout.x + logout.width).toBeLessThanOrEqual(size.width + 0.5)
      expect((await bar.boundingBox())!.height).toBeLessThan(logout.height * 2 + 16)

      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      expect(overflow).toBeLessThanOrEqual(0)
      const box = await bar.boundingBox()
      expect(box!.y).toBe(0)
      expect(box!.x + box!.width).toBeLessThanOrEqual(size.width + 0.5)
    })

    test(`agent sees Hello but no Settings and is kept out of /admin - ${size.name}`, async ({ page }) => {
      await page.setViewportSize(size)
      await signInAs(page, agent.email)
      const bar = page.getByRole('region', { name: 'Staff session' })
      await expect(bar).toContainText(`Hello ${agent.name}`)
      await expect(bar.getByText('Agent', { exact: true })).toBeVisible()
      await expect(bar.getByRole('link', { name: 'Settings' })).toHaveCount(0)
      await expect(bar.getByRole('link', { name: 'Change password' })).toHaveCount(0)
      await expect(bar.getByRole('link')).toHaveCount(0)
      const hello = (await bar.getByText(`Hello ${agent.name}`).boundingBox())!
      const logout = (await bar.getByRole('button', { name: 'Log out' }).boundingBox())!
      expect(hello.x + hello.width).toBeLessThanOrEqual(logout.x + 0.5)
      expect(logout.x + logout.width).toBeLessThanOrEqual(size.width + 0.5)
      expect((await bar.boundingBox())!.height).toBeLessThan(logout.height * 2 + 16)
      await expect(bar.getByRole('button', { name: 'Log out' })).toBeVisible()
      await expect(page.getByRole('button', { name: 'Sync now' })).toBeVisible()

      await page.goto('/admin')
      await expect(page).not.toHaveURL(/\/admin/)
      await expect(page.getByRole('heading', { name: 'Feed sync' })).toHaveCount(0)

      // The API is the real check: the agent's session is refused on admin-only endpoints.
      expect((await page.request.get('/api/admin/users')).status()).toBe(403)
      expect((await page.request.get('/api/admin/mail')).status()).toBe(403)
      expect((await page.request.get('/api/admin/sync/status')).status()).toBe(200)
    })
  }

  for (const size of SIZES) {
    test(`admin opens Settings > Email and it fits the screen - ${size.name}`, async ({ page }) => {
      await page.setViewportSize(size)
      await signInAs(page, admin.email)
      await page.getByRole('region', { name: 'Staff session' }).getByRole('link', { name: 'Settings' }).click()
      await expect(page).toHaveURL(/\/admin\/settings$/)
      await expect(page.getByRole('heading', { name: 'Settings' })).toBeVisible()
      await expect(page.getByRole('heading', { name: 'Email', exact: true }).first()).toBeVisible()
      const mail = page.locator('#email')
      await expect(mail.getByLabel('SMTP server')).toBeVisible()
      await expect(mail.getByLabel('Password')).toHaveValue('')

      // Nothing sticks out of the viewport.
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      expect(overflow).toBeLessThanOrEqual(0)
      for (const name of ['SMTP server', 'Port', 'From address', 'Default recipient']) {
        const box = await mail.getByLabel(name).first().boundingBox()
        expect(box!.x).toBeGreaterThanOrEqual(0)
        expect(box!.x + box!.width, name).toBeLessThanOrEqual(size.width + 0.5)
      }

      // A bad value is refused field by field and nothing is saved.
      await mail.getByLabel('From address').fill('not-an-address')
      await mail.getByRole('button', { name: 'Save email settings' }).click()
      await expect(page.getByText('Enter one valid email address.')).toBeVisible()

      // The test email reports what really happened (Pickup mode: saved as a file, not sent).
      await mail.getByRole('button', { name: 'Discard changes' }).click()
      await mail.getByRole('button', { name: 'Send test email' }).click()
      await expect(page.getByText(/not sent|Saved as a file/i).first()).toBeVisible()
      const shown = await page.request.get('/api/admin/settings/mail')
      expect((await shown.text()).toLowerCase()).not.toContain('"password"')
    })
  }

  for (const size of SIZES) {
    test(`admin sees Property feed, Users and Suburb information and they fit - ${size.name}`, async ({ page }) => {
      await page.setViewportSize(size)
      await signInAs(page, admin.email)
      await page.getByRole('region', { name: 'Staff session' }).getByRole('link', { name: 'Settings' }).click()
      for (const h of ['Property feed', 'Users', 'Suburb information']) {
        await expect(page.getByRole('heading', { name: h, exact: true })).toBeVisible()
      }
      const feed = page.locator('#feed')
      await expect(feed.getByLabel('Password')).toHaveValue('')

      // The feed test is a read-only listing and reports the real result.
      await feed.getByRole('button', { name: 'Test connection' }).click()
      await expect(feed.getByRole('status').or(feed.getByRole('alert')).first()).toBeVisible()

      // Our own account is listed, and the whole page fits the viewport.
      await expect(page.locator('#users').getByText(admin.email)).toBeVisible()
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      expect(overflow).toBeLessThanOrEqual(0)
      for (const sel of ['#feed', '#users', '#suburbs']) {
        const box = await page.locator(sel).boundingBox()
        expect(box!.x + box!.width, sel).toBeLessThanOrEqual(size.width + 0.5)
      }
    })
  }

  test('an admin adds a user, sees the temporary password once, and can disable them', async ({ page }) => {
    await signInAs(page, admin.email)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText(`Hello ${admin.name}`)
    await page.goto('/admin/settings')
    const users = page.locator('#users')
    const email = `dee.${stamp}.${Math.floor(Math.random() * 1e6)}@example.test`
    await users.getByLabel('Name', { exact: true }).fill('Dee Newagent')
    await users.getByLabel('Email (their sign-in)').fill(email)
    await users.getByRole('button', { name: 'Add user' }).click()
    const temp = await users.getByTestId('temp-password').innerText()
    expect(temp.length).toBeGreaterThanOrEqual(10)
    const row = users.getByTestId('user-row').filter({ hasText: email })
    await expect(row).toContainText('must change password')

    // The password is not kept anywhere in the page once hidden, and the list never carries it.
    await users.getByRole('button', { name: 'Hide' }).click()
    await expect(users.getByTestId('temp-password')).toHaveCount(0)
    const list = await (await page.request.get('/api/admin/users')).text()
    expect(list).not.toContain(temp)

    await row.getByRole('button', { name: 'Disable' }).click()
    await expect(row).toContainText('Disabled')
    await row.getByRole('button', { name: 'Reset password' }).click()
    await expect(users.getByTestId('temp-password')).toBeVisible()
  })

  test('an admin saves suburb information and it appears on the suburb page', async ({ page, browserName }) => {
    await signInAs(page, admin.email)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText(`Hello ${admin.name}`)
    await page.goto('/admin/settings')
    const box = page.locator('#suburbs')
    const select = box.locator('select')
    const values = () => select.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter(Boolean))
    await expect.poll(async () => (await values()).length).toBeGreaterThan(0)
    const options = await values()
    const slug = options[(options.length - 1 - ['chromium', 'firefox', 'webkit'].indexOf(browserName) + options.length) % options.length]
    await select.selectOption(slug)
    const note = `Edited by an e2e test ${stamp}`
    await box.getByLabel('Summary').fill(note)
    await box.getByLabel('Population').fill('12345')
    await box.getByLabel('Highlights (one per line)').fill('Close to the station\nLeafy streets')
    await box.getByRole('button', { name: 'Save suburb information' }).click()
    await expect(box.getByText(/^Saved /)).toBeVisible()
    await page.goto(`/suburb/${slug}`)
    await expect(page.getByText(note)).toBeVisible()
  })

  test('agents cannot reach the feed, users or suburb editing APIs', async ({ page }) => {
    await signInAs(page, agent.email)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText(`Hello ${agent.name}`)
    expect((await page.request.get('/api/admin/settings/feed')).status()).toBe(403)
    expect((await page.request.get('/api/admin/users')).status()).toBe(403)
    const me = await (await page.request.get('/api/auth/me')).json() as { csrfToken: string }
    const put = await page.request.put('/api/admin/suburbs/anywhere/profile', { data: { suburb: 'X', state: 'NSW', postcode: '2000', highlights: [] }, headers: { 'X-CSRF-TOKEN': me.csrfToken } })
    expect(put.status()).toBe(403)
  })

  test('agents are turned away from the Settings page and its API', async ({ page }) => {
    await signInAs(page, agent.email)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText(`Hello ${agent.name}`)
    await page.goto('/admin/settings')
    await expect(page).not.toHaveURL(/\/admin/)
    await expect(page.getByRole('heading', { name: 'Settings' })).toHaveCount(0)
    expect((await page.request.get('/api/admin/settings/mail')).status()).toBe(403)
  })

  test('guests are sent to the login page from /admin/settings', async ({ page }) => {
    await page.goto('/admin/settings')
    await expect(page).toHaveURL(/\/staff-login$/)
    expect((await page.request.get('/api/admin/settings/mail')).status()).toBe(401)
  })

  test('guests see no staff bar and are sent to the login page from /admin', async ({ page }) => {
    await page.goto('/')
    await expect(page.getByRole('region', { name: 'Staff session' })).toHaveCount(0)
    await page.goto('/admin')
    await expect(page).toHaveURL(/\/staff-login$/)
  })

  test('logging out removes the bar and the session', async ({ page }) => {
    await signInAs(page, agent.email)
    await page.getByRole('button', { name: 'Log out' }).click()
    await expect(page.getByRole('region', { name: 'Staff session' })).toHaveCount(0)
    expect((await page.request.get('/api/admin/sync/status')).status()).toBe(401)
  })

  test('a temporary password can only be used to choose a new one', async ({ page }) => {
    const email = `cy.${stamp}@example.test`
    const temporary = await createUser('Cy Newhire', email, 'Agent')
    await signInAs(page, email, temporary)
    await expect(page).toHaveURL(/\/account\/password$/)
    await expect(page.getByText('temporary password')).toBeVisible()
    await page.goto('/')
    await expect(page).toHaveURL(/\/account\/password$/)

    await page.getByLabel('Current password').fill(temporary)
    await page.getByLabel('New password', { exact: true }).fill(PASSWORD)
    await page.getByLabel('Repeat new password').fill(PASSWORD)
    await page.getByRole('button', { name: 'Change password' }).click()
    await expect(page.getByText('Password changed.')).toBeVisible()
    await page.goto('/')
    await expect(page).toHaveURL(/\/$/)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText('Hello Cy Newhire')
  })

  test('admin is told when mail is only saved as files (staff bar marker and Settings banner)', async ({ page }) => {
    await signInAs(page, admin.email)
    const bar = page.getByRole('region', { name: 'Staff session' })
    await expect(bar.getByTestId('mail-warning')).toBeVisible()
    await bar.getByRole('link', { name: /^Settings/ }).click()
    const banner = page.getByTestId('mail-banner')
    await expect(banner).toBeVisible()
    await expect(banner).toContainText(/not being sent|NOT being sent/i)
    await expect(page.getByTestId('mail-routing')).toContainText(/listing.s agent/i)
    await expect(page.getByTestId('mail-routing')).toContainText(/Reply-To/i)
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
    // the delivery endpoint is admin-only
    expect((await page.request.get('/api/admin/mail/delivery')).status()).toBe(200)
  })

  test('an agent has no delivery warning and cannot read mail delivery', async ({ page }) => {
    await signInAs(page, agent.email)
    await expect(page.getByRole('region', { name: 'Staff session' })).toContainText(`Hello ${agent.name}`)
    await expect(page.getByTestId('mail-warning')).toHaveCount(0)
    expect((await page.request.get('/api/admin/mail/delivery')).status()).toBe(403)
  })

  test('the setup page is closed once an administrator exists', async ({ page }) => {
    await page.goto('/setup#token=anything-at-all-anything-at-all')
    await expect(page.getByText('Setup is not available')).toBeVisible()
    // The token never stays in the address bar.
    expect(page.url()).not.toContain('token')
  })
})
