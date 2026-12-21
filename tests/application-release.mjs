// Requires a completed Contoso preset build. Pass --publish to publish to the local registry.
import { selectPresetBuild } from './select-preset-build.mjs'
import { createHash } from 'node:crypto'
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

const hash = data => 'sha256:' + createHash('sha256').update(data).digest('hex')
const capture = async (panel, name) => {
  if (process.env.RELEASE_SCREENSHOTS)
    await panel.screenshot({ path: process.env.RELEASE_SCREENSHOTS + '/' + name + '.png' })
}
try {
  const { page, endpoint, headers } = await signIn('contoso-dev')
  const other = await signIn('acme-dev')
  const { profile, panel } = await selectPresetBuild(page, endpoint, process.env.PACKBOAT_PRESET_BUILD)
  const { reviewId, state, images } = profile.latest
  assert.equal(state, 'Succeeded')
  const url = endpoint + '/' + reviewId + '/release'
  const response = await page.request.get(url)
  assert.equal(response.status(), 200, await response.text())
  const { reference, revision, release, published } = await response.json()
  assert.match(reference, /^localhost:5318\/nuplane\/[^@]+\/applications@sha256:[0-9a-f]{64}$/)
  assert.equal(release.buildId, reviewId)
  assert.equal(release.preset, profile.preset.id)
  assert.equal(release.evidence['application-requirements.json'], images[0].requirementsSha256 ?? undefined)
  assert.equal(release.images.length, images.length)
  assert.deepEqual(release.capabilities, profile.latest.capabilities)
  const data = { reference, revision }
  assert.equal((await other.page.request.get(url)).status(), 404)
  assert.equal((await other.page.request.post(url, { headers: other.headers, data })).status(), 404)
  assert.equal((await page.request.post(url, { data })).status(), 400)
  const post = data => page.request.post(url, { headers, data })
  assert.equal((await post({ ...data, revision: revision + 1 })).status(), 409)
  assert.equal((await post({ ...data, reference: reference + '0' })).status(), 409)
  const button = name => panel.getByRole('button', { name, exact: true })
  const publish = process.argv.includes('--publish')
  console.log(page.url(), release.preset, release.capabilities, reference)
  if (!published) {
    await button('Review release').focus()
    await page.keyboard.press('Enter')
    await button('Publish release').waitFor()
    await capture(panel, 'review')
    await button('Cancel').click()
    assert.equal((await (await page.request.get(url)).json()).published, false)
    await page.setViewportSize({ width: 375, height: 812 })
    await button('Review release').click()
    await button('Publish release').waitFor()
    await panel.getByText(reference, { exact: true }).waitFor()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    await capture(panel, 'review-mobile')
    if (publish) {
      const completed = page.waitForResponse(r => r.url() === url && r.request().method() === 'POST', { timeout: 120000 })
      await button('Publish release').click()
      const result = await completed
      assert.equal(result.status(), 200, await result.text())
      await panel.getByText('Application release published').waitFor()
    }
  }
  if (published || publish) {
    if (publish) assert.equal((await (await post(data)).json()).reference, reference)
    const history = await (await page.request.get(endpoint + '/releases')).json()
    assert.equal(history.filter(item => item.reference === reference).length, 1)
    await page.reload()
    const receipt = panel.getByRole('region', { name: 'Published application release' })
    await receipt.getByText(reference, { exact: true }).waitFor()
    assert.equal(await button('Publish release').count(), 0)
    await page.setViewportSize({ width: 375, height: 812 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    await capture(panel, 'published-mobile')
    await page.setViewportSize({ width: 1440, height: 960 })
    await capture(panel, 'published')
    await page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: { writeText: value => { window.copied = value } } }))
    await receipt.getByRole('button', { name: 'Copy reference' }).click()
    assert.equal(await page.evaluate(() => window.copied), reference)
    await receipt.getByText(/^Images ·/).click()
    for (const pin of release.images) await receipt.getByText(pin.reference, { exact: true }).waitFor()
    const registry = 'http://localhost:5318/v2/' + release.repository.split('/').slice(1).join('/')
    const read = async (kind, digest) => {
      const fetched = await fetch(registry + '/' + kind + '/' + digest, {
        headers: { Accept: 'application/vnd.oci.image.manifest.v1+json' },
      })
      assert.equal(fetched.status, 200)
      const bytes = Buffer.from(await fetched.arrayBuffer())
      assert.equal(hash(bytes), digest)
      return JSON.parse(bytes.toString())
    }
    const manifest = await read('manifests', reference.split('@')[1])
    assert.equal(manifest.config.mediaType, 'application/vnd.packboat.application.release.v1+json')
    assert.deepEqual(await read('blobs', manifest.config.digest), release)
    assert.equal(manifest.layers.length, Object.keys(release.evidence).length)
    for (const layer of manifest.layers) {
      const name = layer.annotations['org.opencontainers.image.title']
      assert.equal(layer.digest, release.evidence[name])
      await read('blobs', layer.digest)
      assert.equal(hash(await (await page.request.get(endpoint + '/' + reviewId + '/' + name)).body()), layer.digest)
    }
    for (const image of images) {
      const pin = release.images.find(i => i.id === image.id)
      assert.equal(pin.reference, release.repository + '@' + image.manifestDigest)
      const child = await read('manifests', image.manifestDigest)
      await read('blobs', child.config.digest)
      for (const layer of child.layers)
        assert.equal((await fetch(registry + '/blobs/' + layer.digest, { method: 'HEAD' })).status, 200)
      console.log(image.id, image.manifestDigest, child.layers.length, 'layers present')
    }
    console.log('Verified release after reload and registry readback.')
  } else console.log('Review, access checks and cancellation passed.')
} finally { await browser.close() }
