import { expect, ids, test } from './helpers'

test.describe('Apply entry points', () => {
  test('a rental offers Apply in the enquiry modal and it opens the dedicated page', async ({ page }) => {
    const i = await ids()
    await page.setViewportSize({ width: 1440, height: 900 })
    await page.goto(`/property/${i.rent}`)
    await page.getByRole('button', { name: /email agent/i }).first().click()
    const dialog = page.locator('dialog[open]')
    await expect(dialog.getByText('Applying to rent?')).toBeVisible()
    await dialog.getByRole('link', { name: 'Apply online' }).click()
    await expect(page).toHaveURL(new RegExp(`/property/${i.rent}/apply$`))
    await expect(page.locator('dialog[open]')).toHaveCount(0)
    await expect(page.getByText('Rental application', { exact: true })).toBeVisible()
    const checklist = page.getByTestId('attach-checklist')
    await expect(checklist).toContainText('Photo ID')
    await expect(checklist).toContainText('Proof of income')
    await expect(checklist).toContainText('References')
  })

  test('a rental card lists Apply beside Email', async ({ page }) => {
    await page.goto('/rent')
    const card = page.locator('.property-card').first()
    await expect(card.getByRole('link', { name: 'Apply' })).toBeVisible()
    await expect(card.getByRole('button', { name: 'Email' })).toBeVisible()
  })

  test('a sale listing offers no Apply anywhere', async ({ page }) => {
    const i = await ids()
    await page.goto(`/property/${i.sale}`)
    await expect(page.getByRole('link', { name: /^Apply/ })).toHaveCount(0)
    await page.getByRole('button', { name: /email agent/i }).first().click()
    const dialog = page.locator('dialog[open]')
    await expect(dialog.getByRole('heading', { name: 'Email Agent' })).toBeVisible()
    await expect(dialog.getByRole('link', { name: 'Apply online' })).toHaveCount(0)
    await expect(dialog.getByText('Applying to rent?')).toHaveCount(0)
  })

  test('sale cards have no Apply link', async ({ page }) => {
    await page.goto('/buy')
    await expect(page.locator('.property-card').first()).toBeVisible()
    await expect(page.locator('.property-card').getByRole('link', { name: 'Apply' })).toHaveCount(0)
  })
})
