import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { resolve } from 'node:path'

export async function proveHarborContext({ owner, outsider, login, portalUrl, publication, buildId, planId, otherProjectBuild, image, directory, containers, until }) {
  const project = owner.project
  const digest = image.split('@')[1]
  const projectUrl = new URL(portalUrl)
  projectUrl.search = new URLSearchParams({ organization: project.organizationId, project: project.id, operation: publication, view: 'candidates' })
  const harborUrl = new URL(portalUrl)
  harborUrl.search = new URLSearchParams({ organization:project.organizationId, project:project.id,
    view:'harbor-review', facility:'yard', digest, publication })
  const workshopBookmark = operation => {
    const url = new URL(harborUrl)
    url.search = new URLSearchParams({organization:project.organizationId, project:project.id,
      view:'harbor-review', facility:'workshop', resource:project.id, operation})
    return url.href
  }
  const start = await owner.context.newPage()
  try {
    await start.goto(projectUrl.href)
    await start.getByRole('heading', { name: 'Published candidate' }).waitFor()
    assert.equal(await start.getByRole('link', {name:'Show image in Harbor',exact:true}).count(),0)
  } finally { await start.close() }

  const forbidden = await outsider.context.newPage()
  try {
    await forbidden.goto(harborUrl.href)
    await forbidden.getByText('This service is unavailable.', { exact: true }).waitFor()
    assert.equal(await forbidden.getByRole('region', { name: 'Published images' }).count(), 0)
  } finally { await forbidden.close() }

  const actor = await login('pilot-owner@example.invalid', harborUrl.href)
  const { page } = actor
  try {
    await page.setViewportSize({ width: 1440, height: 1000 })
    const harbor = page.getByRole('region', { name: 'Project delivery', exact: true })
    const cargo = harbor.getByRole('region', { name: 'Published images', exact: true })
    const available = cargo.getByRole('status').getByText('Available in registry', { exact: true })
    const exact = cargo.getByText('docker pull ' + image, { exact: true })
    const writes = []
    page.on('request', request => { if (request.method() !== 'GET' && request.url().startsWith(owner.api)) writes.push(request.url()) })
    await exact.waitFor()
    await available.waitFor()
    await cargo.getByRole('link', { name: 'View source build', exact: true }).click()
    assert.equal(new URL(page.url()).searchParams.get('operation'), buildId)
    await page.goto(workshopBookmark(buildId))
    const details = page.getByRole('region',{name:'Operation details'})
    await details.getByRole('heading',{name:'Build record',exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('operation'),buildId)
    await page.getByRole('link',{name:'Review source plan',exact:true}).click()
    assert.equal(new URL(page.url()).searchParams.get('operation'),planId)
    await page.goto(workshopBookmark(planId))
    await details.waitFor()
    assert.equal(new URL(page.url()).searchParams.get('operation'),planId)
    await page.reload()
    await details.waitFor()
    await page.goBack()
    await details.waitFor()
    assert.equal(new URL(page.url()).searchParams.get('operation'),planId)
    await page.goForward()
    await details.waitFor()

    const wrongOperation = new URL(workshopBookmark(otherProjectBuild))
    await page.goto(wrongOperation.href)
    await details.getByText('Operation unavailable',{exact:true}).waitFor()
    const unavailable = new URL(harborUrl)
    unavailable.searchParams.set('digest', 'sha256:' + 'f'.repeat(64))
    await page.goto(unavailable.href)
    await cargo.getByText('This image is unavailable among this service’s published inventory.').waitFor()
    assert.equal(await cargo.getByRole('button', { name: 'Launch container' }).count(), 0)

    // Exercise paging and exact selection on an enlarged response in this browser only.
    // The pinned publication, its availability check, the launch and the container are real.
    const extra = Array.from({ length: 29 }, (_, index) => ({ id: randomUUID(), buildId: randomUUID(),
      packageId: 'Viewport.Example', version: '1.0.' + index, digest: 'sha256:' + (index + 1).toString(16).padStart(64, '0'),
      publishedUtc: '2026-01-01T00:00:00Z' }))
    const inventory = owner.api + '/releases'
    await page.route(inventory, async route => {
      const response = await route.fetch()
      const current = await response.json()
      const sameDigest = { ...current.candidates.find(item => item.id === publication), id: randomUUID(), buildId: randomUUID() }
      await route.fulfill({ response, json: { ...current, candidates: [...extra, sameDigest, ...current.candidates] } })
    })
    await page.goto(harborUrl.href)
    await exact.waitFor()
    await cargo.getByRole('navigation', { name: 'Image pages' }).waitFor()
    const source = await cargo.getByRole('link', { name: 'View source build', exact: true }).getAttribute('href')
    assert.equal(new URL(source, portalUrl).searchParams.get('operation'), buildId)
    const search = cargo.getByLabel('Search images')
    await search.fill(digest)
    const crate = cargo.getByRole('button', { pressed: true })
    await crate.focus()
    await page.keyboard.press('Enter')
    assert.equal(await cargo.locator('.workshop-crate').count(), 1)
    await page.unroute(inventory)
    await cargo.getByRole('button', { name: 'Refresh registry' }).click()
    await available.waitFor()
    await cargo.getByRole('button', { name: 'Launch container', exact: true }).focus()
    await page.keyboard.press('Enter')
    const form = cargo.getByRole('form', { name: 'Review launch' })
    await form.getByText(image, { exact: true }).waitFor()
    await form.getByRole('button', { name: 'Cancel' }).click()
    const occupancy = await (await owner.context.request.get(owner.api + '/berth')).json()
    assert.ok(occupancy.enabled && !occupancy.run?.containerId)
    await cargo.getByRole('button',{name:'Launch container',exact:true}).click()
    await form.getByText(image, { exact: true }).waitFor()
    await form.getByLabel('App path').fill('/demo/hello?from=harbor')
    await page.reload()
    await form.getByText(image, { exact: true }).waitFor()
    assert.equal(await form.getByLabel('App path').inputValue(), '/demo/hello?from=harbor')
    assert.deepEqual(writes, [])
    await page.screenshot({ path: resolve(directory, 'harbor-launch-review.png'), fullPage: true })
    const accepted = page.waitForResponse(response => response.url() === owner.api + '/berth' && response.request().method() === 'POST')
    await form.getByRole('button', { name: 'Launch', exact: true }).click()
    const response = await accepted
    assert.equal(response.status(), 202, await response.text())
    const run = await response.json()
    containers.unshift('packboat-' + [project.organizationId, project.id, run.launch.id].map(value => value.replaceAll('-', '')).join('-'))
    assert.equal(run.launch.publicationId, publication)
    assert.equal(run.image, image)
    assert.equal(run.launch.appPath, '/demo/hello?from=harbor')
    const inspector = page.getByRole('region',{name:'Project runtime receipt'})
    const app = inspector.getByRole('link', { name: 'Open app' })
    await app.waitFor()
    const url = await app.getAttribute('href')
    assert.equal(new URL(url).search, '?from=harbor')
    assert.equal(await until(async () => {
      const result = await fetch(url)
      return result.ok && await result.text()
    }, 'The Harbor launch never served the sample endpoint'), 'Hello from the Nuplane developer portal.')
    assert.deepEqual(writes, [owner.api + '/berth'])
    await inspector.getByRole('button', { name: 'Stop container' }).click()
    await inspector.getByText('Stopped', { exact: true }).waitFor()
    await inspector.getByRole('button', { name: 'Remove container', exact: true }).click()
    await inspector.getByRole('button', { name: 'Confirm removal' }).click()
    await inspector.getByText('No active deployment').waitFor()
  } finally { await actor.context.close() }
}
