import { expect, test } from '@playwright/test'

for (const list of ['tags', 'questions', 'knowledges']) {
  test(`${list} changes pages and resets to page one with the new size`, async ({ page }) => {
    const requests: URLSearchParams[] = []
    await page.route('**/admin/auth/oidc/session', route => route.fulfill({
      json: { authenticated: true, requiresReauthentication: false, displayName: 'Test administrator', authorization: 0 },
    }))
    await page.route('**/admin/auth/oidc/csrf', route => route.fulfill({ json: { token: 'test' } }))
    await page.route(`**/admin/${list}?**`, route => {
      requests.push(new URL(route.request().url()).searchParams)
      return route.fulfill({ json: { data: [], total: 120 } })
    })

    await page.goto(`http://localhost:8091/${list}`)
    const bar = page.locator('.pagination-bar').filter({ has: page.locator('.page-size-select') })
    await expect(bar.getByRole('button', { name: '‹' })).toBeDisabled()
    await bar.getByRole('button', { name: '›' }).click()
    await expect.poll(() => requests.at(-1)?.get('page')).toBe('2')
    await bar.locator('select').selectOption('50')
    await expect.poll(() => {
      const params = requests.at(-1)
      return [params?.get('page'), params?.get('size')]
    }).toEqual(['1', '50'])
    await expect(bar.getByRole('button', { name: '‹' })).toBeDisabled()
  })
}
