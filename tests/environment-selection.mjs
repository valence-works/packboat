import assert from 'node:assert/strict'

export const environmentViewports = [
  { width: 1440, height: 960, isMobile: false, hasTouch: false },
  { width: 320, height: 780, isMobile: true, hasTouch: true },
]

export async function verifyEnvironmentSelection(page, { organizationId, environment, viewport }) {
  await page.goto('/?' + new URLSearchParams({ view: 'projects', organization: organizationId }))
  const activate = link => viewport.hasTouch ? link.tap() : link.click()
  const workspace = page.getByRole('navigation', { name: 'Workspace', exact: true })
  if (viewport.isMobile) await activate(workspace.getByRole('button', { name: 'Workspace menu' }))
  await activate(workspace.getByRole('link', { name: 'Environments', exact: true }))
  const directory = page.getByRole('region', { name: 'Environments', exact: true })
  const environmentLink = directory.getByRole('link', { name: 'Open environment ' + environment.name, exact: true })
  const selectedLink = environmentLink.and(page.locator('[aria-current="page"]'))
  const heading = directory.getByRole('complementary', { name: 'Dependency inspector', exact: true })
    .getByRole('heading', { name: environment.name, exact: true })

  await activate(environmentLink)
  await heading.waitFor()
  await selectedLink.waitFor()
  const selectedUrl = page.url()
  const params = new URL(selectedUrl).searchParams
  assert.equal(params.get('view'), 'environments')
  assert.equal(params.get('organization'), organizationId)
  assert.equal(params.get('mapEnvironment'), environment.id)
  assert.equal(params.get('mapNode'), 'environment:' + environment.id)

  await page.reload()
  await heading.waitFor()
  await selectedLink.waitFor()
  assert.equal(page.url(), selectedUrl)
  assert.equal(await page.evaluate(() => window.innerWidth), viewport.width)
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
}
