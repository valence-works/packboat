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

// Run against an operator-installed Contoso fixture. Writes require --publish, --setup, --deploy, --apply-change or --restore.
try {
  const { page, endpoint, headers } = await signIn('contoso-dev')
  const other = await signIn('acme-dev')
  const authored = process.env.PACKBOAT_PRESET_BUILD
  if (authored !== undefined) assert.ok(authored, 'Specify a preset build ID')
  const build = authored ? { buildId: authored } : (await (await page.request.get(endpoint + '/imports')).json())[0]
  const root = endpoint + '/' + build.buildId
  const publication = authored && (await (await page.request.get(endpoint + '/releases')).json())
    .find(item => item.release.buildId === authored && item.release.evidence['plan.json'])
  const openBuild = async () => {
    if (!authored) return page.getByRole('region', { name: build.title, exact: true })
    if (!publication) return (await selectPresetBuild(page, endpoint, authored)).panel
    const preset = page.getByRole('region', { name: 'Application preset' })
    await preset.getByRole('combobox', { name: 'Application preset' }).selectOption(publication.release.preset)
    if ((await latest())?.reviewId === authored)
      return preset.getByRole('region', { name: 'Published application release', exact: true })
    await preset.getByText(/^Earlier application releases/).click()
    return preset.getByRole('region', { name: 'Application release ' + authored, exact: true })
  }
  async function latest() {
    const catalog = await (await page.request.get(endpoint)).json()
    return authored ? [catalog, ...catalog.alternatives].find(p => publication ?
      p.preset.id === publication.release.preset : p.latest?.reviewId === authored)?.latest : catalog.latest
  }
  const panel = await openBuild()
  const place = process.argv.includes('--staging') ? 'Staging' : 'Development'
  const region = panel.getByRole('region', { name: place + ' deployment', exact: true })
  const button = name => region.getByRole('button', { name, exact: true })
  const capture = async (name, area = panel) => {
    if (process.env.RELEASE_SCREENSHOTS)
      await area.screenshot({ path: process.env.RELEASE_SCREENSHOTS + '/' + name + '.png' })
  }
  async function click(name, path, method = 'POST') {
    const done = page.waitForResponse(r => r.url() === root + path && r.request().method() === method, { timeout: 180000 })
    const action = path === '/release' ? panel.getByRole('button', { name, exact: true }) : button(name)
    await action.click()
    const result = await done
    assert.equal(result.status(), 200, await result.text())
    return result.json()
  }
  const get = async path => {
    const r = await page.request.get(root + path)
    assert.equal(r.status(), 200, await r.text())
    return r.json()
  }
  const before = await latest()
  assert.ok(before)
  let release = await get('/release')
  if (!release.published && process.argv.includes('--publish')) {
    await click('Review release', '/release', 'GET')
    await capture('publish')
    release = await click('Publish release', '/release')
  }
  assert.ok(release.published)
  assert.equal(release.release.buildId, build.buildId)
  if (authored) {
    if (publication) assert.equal(release.reference, publication.reference)
    for (const artifact of ['plan.json', 'application-requirements.json']) {
      const file = await page.request.get(root + '/' + artifact)
      assert.equal(file.status(), 200)
      assert.equal(release.release.evidence[artifact], 'sha256:' + createHash('sha256').update(await file.body()).digest('hex'))
    }
  }
  const { reference } = release
  console.log('Published', reference)
  let { placements, available } = await get('/deployment?placements=true')
  if (process.argv.includes('--setup') && !placements.some(item => item.name === place)) {
    assert.ok(authored && available?.includes(place), 'Install a trusted profile for the requested preset build')
    const setup = panel.getByRole('region', { name: place + ' setup', exact: true })
    const action = name => setup.getByRole('button', { name, exact: true })
    const submit = data => page.request.post(root + '/deployment', { headers, data: { reference, environment: place, ...data } })
    assert.equal((await other.page.request.post(root + '/deployment', { headers: other.headers,
      data: { reference, action: 'review-setup', environment: place } })).status(), 404)
    assert.equal((await page.request.post(root + '/deployment', {
      data: { reference, action: 'review-setup', environment: place } })).status(), 400)
    assert.equal((await submit({ action: 'review-setup', environment: 'Unknown' })).status(), 400)
    assert.equal((await submit({ action: 'review-setup', reference: reference + '0' })).status(), 409)
    const review = async () => {
      const pending = page.waitForResponse(r => r.url() === root + '/deployment' && r.request().postDataJSON()?.action === 'review-setup')
      await action('Review setup').focus()
      await page.keyboard.press('Enter')
      const response = await pending
      assert.equal(response.status(), 200, await response.text())
      const preview = await response.json()
      assert.deepEqual(preview.consumers.sort(), ['example/decisions', 'example/workflows'])
      assert.equal(preview.connection, 'primary')
      await setup.getByText('primary → ' + preview.database).waitFor()
      return preview
    }
    const preview = await review()
    await capture('setup-' + place)
    await action('Cancel').click()
    assert.deepEqual((await get('/deployment?placements=true')).placements, placements)
    assert.equal((await submit({ action: 'setup', approval: 'stale' })).status(), 409)
    assert.equal((await submit({ action: 'setup', approval: preview.approval,
      environment: place === 'Development' ? 'Staging' : 'Development' })).status(), 409)
    assert.equal((await submit({ action: 'setup', approval: preview.approval, database: '00000000-0000-0000-0000-000000000001' })).status(), 400)
    await page.setViewportSize({ width: 375, height: 812 })
    const confirmed = await review()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    const pending = page.waitForResponse(r => r.url() === root + '/deployment' && r.request().postDataJSON()?.action === 'setup',
      { timeout: 120000 })
    await action('Create PostgreSQL').click()
    const result = await pending
    assert.equal(result.status(), 200, await result.text())
    const created = await result.json()
    assert.equal(created.placement.name, place)
    assert.equal(await region.getByRole('combobox', { name: 'PostgreSQL database' }).inputValue(), created.database)
    assert.equal((await submit({ action: 'setup', approval: confirmed.approval })).status(), 409)
    const updated = await get('/deployment?placements=true')
    assert.deepEqual(updated.placements, [...placements, created.placement])
    placements = updated.placements
    await page.reload()
    await openBuild()
    await region.getByRole('combobox', { name: 'PostgreSQL database' }).waitFor()
    await page.setViewportSize({ width: 1280, height: 900 })
    console.log('Prepared', place, confirmed.database)
  }
  const placement = placements.find(item => item.name === place).id
  const sibling = placements.find(item => item.id !== placement)
  const siblingPath = sibling && '/deployment?placement=' + sibling.id
  const prior = sibling && await get(siblingPath)
  const path = '/deployment?placement=' + placement
  const state = await get(path)
  const post = data => page.request.post(root + '/deployment', { headers, data: { reference, placement, ...data } })
  assert.equal((await other.page.request.get(root + '/deployment')).status(), 404)
  assert.equal((await page.request.post(root + '/deployment', { data: { action: 'review', reference } })).status(), 400)
  assert.equal((await other.page.request.get(root + '/deployment?placements=true')).status(), 404)
  if (sibling) {
    const unknown = '00000000-0000-0000-0000-000000000001'
    assert.equal((await post({ action: 'review', placement: unknown })).status(), 409)
    assert.equal((await post({ action: 'review', placement: null })).status(), 409)
    const foreign = prior.instances[0]?.binding.id ?? prior.databases[0].id
    assert.equal((await post({ action: 'review', database: foreign })).status(), 409)
    assert.equal((await post({ action: 'remove', approval: prior.change })).status(), 409)
  }
  const targetName = process.env.PACKBOAT_CHANGE_DATABASE
  const restore = process.argv.includes('--restore')
  if (targetName || restore) {
    assert.equal(place, 'Staging')
    const [current] = state.instances
    const target = restore ? state.previous : state.databases.find(d => d.name === targetName)
    assert.ok(target)
    assert.equal((await post({ action: 'review-change', database: current.binding.id })).status(), 409)
    assert.equal((await post({ action: 'review-change', database: prior.instances[0].binding.id })).status(), 409)
    const review = async () => {
      if (restore) return click('Review restore to ' + target.name, '/deployment')
      await button('Change database').click()
      await region.getByRole('combobox').selectOption(target.id)
      await button('Review change').focus()
      const response = page.waitForResponse(r => r.url() === root + '/deployment' && r.request().method() === 'POST')
      await page.keyboard.press('Enter')
      const result = await response
      assert.equal(result.status(), 200, await result.text())
      return result.json()
    }
    const plan = await review()
    assert.equal(plan.binding.id, target.id)
    assert.equal(plan.restoring, restore)
    assert.deepEqual(plan.binding.consumers, current.binding.consumers)
    const apply = restore ? 'Restore database' : 'Apply change'
    await button(apply).waitFor()
    await page.setViewportSize({ width: 375, height: 812 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    const summary = region.locator('[tabindex="-1"]')
    await summary.getByText(place + ' · Build ' + build.buildId.slice(0, 8)).waitFor()
    await summary.getByText('Unchanged · ' + sibling.name).waitFor()
    assert.ok(await summary.evaluate(el => document.activeElement === el))
    await capture(restore ? 'review-restore' : 'review-change', region)
    const data = { action: 'apply-change', database: target.id, approval: plan.approval }
    assert.equal((await post({ ...data, reference: reference + '0' })).status(), 409)
    assert.equal((await post({ ...data, approval: 'stale' })).status(), 409)
    assert.equal((await post({ ...data, placement: sibling.id })).status(), 409)
    if (!restore) {
      await region.getByRole('combobox').selectOption('')
      assert.equal(await button(apply).count(), 0)
    }
    await button('Cancel').click()
    await region.getByText('Local Docker · Ready').waitFor()
    assert.deepEqual(await get(path), state)
    if (restore || process.argv.includes('--apply-change')) {
      await review()
      console.log('Applying', current.binding.name, 'to', target.name)
      const result = await click(apply, '/deployment')
      console.log(result.message)
      const recovered = process.argv.includes('--expect-recovery')
      assert.equal(!!result.recovered, recovered)
      await region.getByText(result.message, { exact: true }).waitFor()
      const actual = await get(path)
      assert.equal(actual.instances[0].state, 'Ready')
      assert.equal(actual.instances[0].url, current.url)
      assert.equal(actual.instances[0].binding.id, recovered ? current.binding.id : target.id)
      if (recovered) assert.equal(actual.instances[0].container, current.container)
      else assert.equal(actual.previous.id, current.binding.id)
      assert.equal((await post(data)).status(), 409)
    }
  }
  if (state.instances.length === 0) {
    const [primary, alternate] = state.databases
    assert.equal((await post({ action: 'review', database: '00000000-0000-0000-0000-000000000001' })).status(), 409)
    const chooser = region.getByRole('combobox', { name: 'PostgreSQL database' })
    await chooser.selectOption(primary.id)
    await button('Review deployment').focus()
    const preview = page.waitForResponse(r => r.url() === root + '/deployment' && r.request().method() === 'POST')
    await page.keyboard.press('Enter')
    const review = await (await preview).json()
    assert.deepEqual(review.binding.consumers.sort(), ['example/decisions', 'example/workflows'])
    assert.equal(review.binding.name, primary.name)
    assert.equal(review.binding.environment, place)
    await capture('binding')
    await chooser.selectOption(alternate.id)
    assert.equal(await button('Deploy release').count(), 0)
    assert.equal((await post({ action: 'deploy', approval: review.approval, database: alternate.id })).status(), 409)
    await click('Review deployment', '/deployment')
    await button('Cancel').click()
    await chooser.waitFor()
    assert.equal(await chooser.inputValue(), alternate.id)
    await chooser.selectOption(primary.id)
    await page.setViewportSize({ width: 375, height: 812 })
    await click('Review deployment', '/deployment')
    await button('Deploy release').waitFor()
    await capture('binding-mobile')
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    if (process.argv.includes('--deploy')) {
      console.log('Deploying to', primary.name)
      const launched = await click('Deploy release', '/deployment')
      assert.equal(launched.instances[0].binding.id, primary.id)
      assert.equal(launched.instances[0].state, 'Ready')
    }
  }
  if (state.instances.length || process.argv.includes('--deploy')) {
    await page.reload()
    await openBuild()
    await region.getByText('Local Docker · Ready').waitFor()
    const actual = await get(path)
    const [target] = actual.instances
    await region.getByText('primary → ' + target.binding.name).waitFor()
    assert.equal((await page.request.get(target.url)).status(), 200)
    assert.equal(actual.instances.length, 1)
    assert.equal((await get('/release')).reference, reference)
    assert.deepEqual(await latest(), before)
    await button('Remove deployment').click()
    await region.getByText('Remove the deployment in ' + place, { exact: false }).waitFor()
    if (sibling) {
      const otherPanel = panel.getByRole('region', { name: sibling.name + ' deployment', exact: true })
      assert.equal(await otherPanel.getByRole('button', { name: 'Confirm removal' }).count(), 0)
    }
    await button('Cancel').click()
    await region.getByText('Local Docker · Ready').waitFor()
    assert.deepEqual((await get(path)).instances, actual.instances)
    await page.setViewportSize({ width: 375, height: 812 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    // Fit the whole panel in one capture after checking the phone viewport.
    if (process.env.RELEASE_SCREENSHOTS)
      await page.setViewportSize({ width: 375, height: Math.max(812, Math.ceil((await panel.boundingBox()).height) + 60) })
    await capture('ready-mobile')
    await page.setViewportSize({ width: 1440, height: 960 })
    await capture('ready')
    console.log('Ready', target.container, target.url, target.binding.name)
  }
  if (sibling) assert.deepEqual(await get(siblingPath), prior)
} finally { await browser.close() }
