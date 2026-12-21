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

// Default is read-only apart from negative approvals. --deploy starts the latest published Contoso build.
try {
  const { page, endpoint, headers } = await signIn('contoso-dev')
  const other = await signIn('acme-dev')
  const { latest: before, preset } = await (await page.request.get(endpoint)).json()
  const publications = await (await page.request.get(endpoint + '/releases')).json()
  const { reference, release } = publications.find(p => p.release.preset === preset.id && p.release.evidence['plan.json'])
  const url = endpoint + '/' + release.buildId + '/deployment'
  const post = data => page.request.post(url, { headers, data: { reference, ...data }, timeout: 180000 })
  const read = async () => {
    const response = await page.request.get(url)
    assert.equal(response.status(), 200, await response.text())
    return response.json()
  }
  const panel = page.getByRole('region', { name: 'Application preset' })
  const current = before.reviewId === release.buildId
  const showRelease = async () => {
    if (!current) await panel.getByText(/^Earlier application releases/).click()
  }
  await showRelease()
  const card = current ? panel.getByRole('region', { name: 'Published application release' }) :
    panel.getByText(release.preset + ' · ' + release.buildId.slice(0, 8), { exact: true }).locator('..')
  const deployment = card.getByRole('region', { name: 'Local deployment' })
  const button = name => deployment.getByRole('button', { name, exact: true })
  const capture = async name => {
    if (process.env.RELEASE_SCREENSHOTS)
      await deployment.screenshot({ path: process.env.RELEASE_SCREENSHOTS + '/' + name + '.png' })
  }
  const data = { reference, action: 'review' }
  assert.equal((await other.page.request.get(url)).status(), 404)
  assert.equal((await other.page.request.post(url, { headers: other.headers, data })).status(), 404)
  assert.equal((await page.request.post(url, { data })).status(), 400)
  assert.equal((await post({ action: 'review', reference: reference + '1' })).status(), 409)
  const deploy = process.argv.includes('--deploy')
  if (!(await read()).instances.length) {
    const preview = await post(data)
    assert.equal(preview.status(), 200, await preview.text())
    const { approval } = await preview.json()
    assert.ok(approval)
    assert.equal((await post({ action: 'deploy', approval: approval + '0' })).status(), 409)
    await button('Review deployment').focus()
    await page.keyboard.press('Enter')
    await button('Deploy release').waitFor()
    await capture('deploy-review')
    await button('Cancel').click()
    await button('Review deployment').waitFor()
    assert.deepEqual((await read()).instances, [])
    await page.setViewportSize({ width: 375, height: 812 })
    await button('Review deployment').click()
    await button('Deploy release').waitFor()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    await capture('deploy-review-mobile')
    if (!deploy) { console.log('Deployment review and cancellation passed.'); process.exitCode = 0 }
    else {
      console.log('Deploying', reference)
      const done = page.waitForResponse(r => r.url() === url && r.request().method() === 'POST', { timeout: 180000 })
      await button('Deploy release').click()
      const response = await done
      assert.equal(response.status(), 200, await response.text())
      const result = await response.json()
      const again = await post({ action: 'deploy', approval })
      assert.deepEqual((await again.json()).instances, result.instances)
    }
  }
  const { instances } = await read()
  if (instances.length || deploy) {
    assert.equal(instances.length, release.images.length)
    assert.equal((await post({ action: 'remove', approval: 'stale' })).status(), 409)
    await page.reload()
    await showRelease()
    await deployment.getByText('Local Docker · Ready').waitFor()
    for (const item of instances) {
      assert.equal(item.state, 'Ready')
      assert.match(item.url, /^http:\/\/127\.0\.0\.1:\d+\//)
      assert.ok(release.images.some(image => image.id === item.id))
      await deployment.locator('a[href="' + item.url + '"]').waitFor()
      assert.equal((await page.request.get(item.url, { maxRedirects: 0 })).status(), 200)
      console.log(item.id, item.container, item.url)
    }
    await button('Remove deployment').click()
    await button('Confirm removal').waitFor()
    await button('Cancel').click()
    await deployment.getByText('Local Docker · Ready').waitFor()
    await page.setViewportSize({ width: 375, height: 812 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    await capture('deployed-mobile')
    await page.setViewportSize({ width: 1440, height: 960 })
    await capture('deployed')
    assert.deepEqual((await (await page.request.get(endpoint)).json()).latest, before)
    assert.deepEqual(await (await page.request.get(endpoint + '/releases')).json(), publications)
    console.log('Deployment, readiness and original build and release identities verified.')
  }
} finally { await browser.close() }
