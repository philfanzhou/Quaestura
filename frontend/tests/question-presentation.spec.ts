import { expect, test } from '@playwright/test'

test('a rich stem and its options render each picture in its own place', async ({ page }) => {
  const question = {
    id: 'question-one', subject: 2, grade: 9, type: 1, level: 0, contentFormat: 'rich',
    content: '俯视图 [[image:1]]', picturePaths: ['/stem.png', '/a.png', '/b.png', '/c.png', '/d.png'],
    options: ['[[image:2]]', '[[image:3]]', '[[image:4]]', '[[image:5]] $x^2$'],
    sources: ['第一套卷', '第二套卷'],
  }
  const pictures = question.picturePaths.map((path, i) => ({ key: String(i), path, printWidthMm: i ? 35 : 80 }))
  let saved: unknown
  await page.route('**/admin/questions/question-one/picture-widths', route => {
    saved = route.request().postDataJSON()
    return route.fulfill({ json: { success: true } })
  })
  await page.route('**/admin/auth/oidc/session', route => route.fulfill({
    json: { authenticated: true, requiresReauthentication: false, displayName: 'Teacher', authorization: 0 },
  }))
  await page.route('**/admin/auth/oidc/csrf', route => route.fulfill({ json: { token: 'test' } }))
  await page.route('**/admin/questions?**', route => route.fulfill({ json: { data: [question], total: 1 } }))
  await page.route('**/admin/questions/question-one', route => route.fulfill({ json: { data: { ...question, pictures } } }))
  await page.goto('http://localhost:8091/questions')
  await page.getByRole('button', { name: '查看' }).click()
  const modal = page.locator('.modal')
  await expect(modal.getByAltText('题干插图')).toHaveAttribute('src', '/stem.png')
  for (const [i, path] of question.picturePaths.slice(1).entries())
    await expect(modal.locator('ol li').nth(i).getByRole('img')).toHaveAttribute('src', path)
  await expect(modal.locator('.katex')).toHaveCount(1)
  await expect(modal.locator('.question-text img')).toHaveCount(5)
  const width = modal.getByLabel('图 2 打印宽度毫米')
  await expect(width).toHaveValue('35')
  const save = modal.getByRole('button', { name: '保存打印宽度' })
  await width.fill('0')
  await expect(save).toBeDisabled()
  await width.fill('42.5')
  await save.click()
  await expect.poll(() => saved).toEqual(pictures.map(({ key, printWidthMm }, i) =>
    ({ key, printWidthMm: i === 1 ? 42.5 : printWidthMm })))
  await expect(modal.getByText('第二套卷')).toBeVisible()
})
