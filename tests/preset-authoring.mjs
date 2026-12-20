// Run against the local development stack. --build creates two local Contoso builds.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(new URL('../src/Web/package.json', import.meta.url))('playwright')
const browser = await chromium.launch({ executablePath: process.env.PORTAL_BROWSER_EXECUTABLE })
const origin = 'http://localhost:5315'
const url = org => origin + '/api/orgs/' + org.organizationId + '/projects/' + org.id + '/preset'
const signIn = async user => {
  const page = await browser.newPage()
  await page.goto(origin)
  await page.getByRole('link', { name: 'Sign in', exact: true }).click()
  await page.locator('#username').fill(user)
  await page.locator('#password').fill('nuplane-local-only')
  await page.locator('#kc-login').click()
  await page.getByRole('link', { name: 'hello-host', exact: true }).click()
  const project = (await (await page.request.get(origin + '/api/projects')).json()).find(p => p.name === 'hello-host')
  const session = await (await page.request.get(origin + '/api/session')).json()
  return { page, endpoint: url(project), headers: { 'X-CSRF': session.csrfToken } }
}

try {
  const { page, endpoint, headers } = await signIn('contoso-dev')
  const other = await signIn('acme-dev')
  const data = { preset: 'pilot.elsa/core', capabilities: [] }
  const scheduled = ['example.scheduling/run-on-schedule']
  const post = data => page.request.post(endpoint, { headers, data })
  assert.equal((await other.page.request.get(endpoint)).status(), 404)
  assert.equal((await page.request.post(endpoint, { data })).status(), 400)
  assert.equal((await post({ ...data, capabilities: ['unknown'] })).status(), 409)
  const { selection } = await (await post(data)).json()
  assert.equal((await post({ ...selection, capabilities: scheduled })).status(), 409)
  assert.equal((await other.page.request.post(other.endpoint, { headers: other.headers, data: selection })).status(), 409)
  const panel = page.getByRole('region', { name: 'Application preset' })
  const button = name => panel.getByRole('button', { name, exact: true })
  const checkbox = panel.getByRole('checkbox', { name: /Run on a schedule/ })
  const build = process.argv.includes('--build')
  let studio
  for (const include of [false, true]) {
    if (!await checkbox.count()) await button(/^(Use Elsa Core|Configure preset)$/).click()
    await checkbox.setChecked(include)
    if (include) await page.setViewportSize({ width: 375, height: 812 })
    const response = page.waitForResponse(r => r.url() === endpoint && r.request().method() === 'POST')
    await button('Review preset').click()
    const review = await (await response).json()
    assert.deepEqual(review.selection.capabilities, include ? scheduled : [])
    const [server, editor] = review.plan.targets
    assert.deepEqual([server.packages.length, server.closure.length], include ? [158, 53] : [157, 45])
    assert.deepEqual([editor.packages.length, editor.closure.length], [2, 8])
    await button('Build images').waitFor()
    if (include) {
      await panel.getByText('Adds 1 package and 8 features').waitFor()
      await panel.getByText('Unchanged from the preset').waitFor()
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    }
    await checkbox.focus()
    await page.keyboard.press('Space')
    assert.equal(await button('Build images').count(), 0)
    if (!build) continue
    await checkbox.setChecked(include)
    await button('Review preset').click()
    const accepted = page.waitForResponse(r => r.url() === endpoint && r.request().method() === 'POST' && !!r.request().postDataJSON().approval)
    await button('Build images').click()
    const { reviewId } = await (await accepted).json()
    assert.ok(reviewId)
    await page.reload()
    await panel.getByText('Image archives verified').waitFor({ timeout: 240_000 })
    const path = endpoint + '/' + reviewId + '/'
    const read = async file => (await page.request.get(path + file)).json()
    const receipt = await read('build-receipt.json')
    assert.deepEqual(await read('plan.json'), review.plan)
    assert.equal((await read('distribution.lock.json')).recipeSha256, receipt.recipeSha256)
    assert.equal((await other.page.request.get(path + 'plan.json')).status(), 404)
    assert.equal((await page.request.get(path + 'accepted.json')).status(), 404)
    assert.deepEqual(receipt.targets.map(t => t.name), ['server', 'studio'])
    for (const target of receipt.targets) {
      const part = await page.request.get(path + target.archive, { headers: { Range: 'bytes=0-511' } })
      assert.equal(part.status(), 206)
      assert.equal((await part.body()).length, 512)
    }
    if (include) assert.equal(receipt.targets[1].imageManifestDigest, studio)
    studio = receipt.targets[1].imageManifestDigest
    console.log(reviewId, receipt.targets.map(t => t.imageManifestDigest))
  }
  console.log('Preset review, keyboard invalidation, mobile layout and authorization passed.')
} finally { await browser.close() }
