// Run against the local development stack. --build builds both variants of Core. Add --requirements to include both installed Essentials variants.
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
  if (process.argv.includes('--requirements')) {
    const picker = panel.getByRole('combobox', { name: 'Application preset' })
    const preset = 'trial.elsa/essentials'
    const decisions = panel.getByRole('checkbox', { name: /Route purchase approvals/ })
    const configure = async () => {
      await picker.selectOption(preset)
      if (!await decisions.count()) await button('Configure preset').click()
    }
    const response = () => page.waitForResponse(r => r.url() === endpoint && r.request().method() === 'POST')
    assert.equal((await post({ ...data, preset, capabilities: scheduled })).status(), 409)
    await configure()
    await button('Review preset').click()
    await button('Build images').waitFor()
    await picker.selectOption(data.preset)
    assert.equal(await button('Build images').count(), 0)
    for (const include of [false, true]) {
      await configure()
      await decisions.setChecked(include)
      const pending = response()
      await button('Review preset').click()
      const review = await (await pending).json()
      assert.equal(review.selection.preset, preset)
      assert.deepEqual(review.selection.capabilities, [include ? 'example/purchase-approval' : 'example/workflows-base'])
      assert.equal(review.plan.targets[0].closure.length, include ? 81 : 76)
      assert.deepEqual(review.requirements.pendingBindings, ['primary'])
      const consumers = include ? ['example/decisions', 'example/workflows'] : ['example/workflows']
      assert.deepEqual(review.requirements.plan.requirements.map(r => r.consumer), consumers)
      assert.ok(review.requirements.plan.requirements.every(r => r.connection === 'primary'))
      assert.equal((await post({ ...review.selection, ...data })).status(), 409)
      assert.equal((await post({ ...review.selection, capabilities: [include ? 'example/workflows-base' : 'example/purchase-approval'] })).status(), 409)
      await panel.getByText('PostgreSQL · primary').waitFor()
      await panel.getByText(include ? 'Used by Decisions, Workflows' : 'Used by Workflows', { exact: true }).waitFor()
      if (include) {
        await panel.getByText('Adds 5 features').waitFor()
        for (const width of [1280, 375]) {
          await page.setViewportSize({ width, height: 900 })
          assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
          if (process.env.RELEASE_SCREENSHOTS)
            await panel.screenshot({ path: process.env.RELEASE_SCREENSHOTS + '/preset-' + width + '.png' })
        }
      }
      if (!build) { await button('Cancel').click(); continue }
      const accepted = response()
      await button('Build images').click()
      const { reviewId } = await (await accepted).json()
      assert.equal(reviewId, review.selection.reviewId)
      console.log('Accepted', reviewId)
      await page.reload()
      await panel.getByText(/Image archives verified|Build failed/).waitFor({ timeout: 240_000 })
      assert.equal(await picker.inputValue(), preset)
      assert.equal(await panel.getByRole('alert').count(), 0)
      const path = endpoint + '/' + reviewId + '/'
      const link = panel.getByRole('link', { name: 'Application requirements' })
      assert.ok((await link.getAttribute('href')).endsWith(reviewId + '/application-requirements.json'))
      const read = async file => (await page.request.get(path + file)).json()
      const manifest = await read('application-requirements.json')
      const receipt = await read('build-receipt.json')
      assert.equal(manifest.planDigest, review.requirements.planDigest)
      assert.deepEqual(manifest.requirements, review.requirements.plan.requirements)
      assert.deepEqual(manifest.connections, review.requirements.plan.connections)
      assert.equal(manifest.targets[0].imageDigest, receipt.targets[0].imageManifestDigest)
      assert.deepEqual(await read('plan.json'), review.plan)
      assert.equal((await other.page.request.get(path + 'application-requirements.json')).status(), 404)
      const { release } = await read('release')
      assert.equal(release.preset, preset)
      assert.equal(release.application, manifest.application)
      assert.ok(release.evidence['application-requirements.json'])
      await button('Review release').click()
      await button('Publish release').waitFor()
      await button('Cancel').click()
      console.log('Verified', manifest.targets[0].imageDigest, release.evidence['application-requirements.json'])
    }
    await picker.selectOption(data.preset)
    await page.setViewportSize({ width: 1280, height: 900 })
  }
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
