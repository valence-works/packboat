import assert from 'node:assert/strict'
import { createHash, randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { completeOrchardSetup } from './orchard-setup.mjs'
import { resolve } from 'node:path'

export async function proveOrchardMarketplace({ owner, other, portalUrl, provider, docker, until, containers, volumes, directory }) {
  const org = owner.project.organizationId
  const root = portalUrl + '/api/orgs/' + org + '/runtime'
  const descriptor = root + '/templates/orchard-core'
  assert.equal((await other.context.request.get(descriptor)).status(), 404)
  const infoResponse = await owner.context.request.get(descriptor)
  assert.equal(infoResponse.status(), 200)
  const info = await infoResponse.json()
  assert.equal(info.storageState, 'New')
  const manifest = await readFile(new URL('../src/Persistence/Templates/orchard-core-3.0.1.json', import.meta.url))
  const contractDigest = 'sha256:' + createHash('sha256').update(manifest).digest('hex')
  assert.deepEqual(info.contract, JSON.parse(manifest))
  const versionUrl = descriptor + '/versions/' + encodeURIComponent(info.version)
  const exact = await owner.context.request.get(versionUrl)
  assert.equal(exact.status(), 200)
  assert.deepEqual(await exact.body(), manifest)
  assert.equal((await other.context.request.get(versionUrl)).status(), 404)
  assert.equal((await owner.context.request.get(descriptor + '/versions/unknown')).status(), 404)
  assert.equal(info.contractDigest, contractDigest)
  assert.equal(info.contractAvailable, true)
  assert.equal((await other.context.request.get(root + '/templates')).status(), 404)
  assert.equal((await owner.context.request.get(root + '/templates/missing')).status(), 404)
  const catalog = await (await owner.context.request.get(root + '/templates')).json()
  assert.deepEqual(catalog.find(t => t.id === info.id), { id: info.id, name: info.name, version: info.version, schemaVersion: 1, contractDigest })
  const before = await (await owner.context.request.get(root + '/berth/launches')).json()
  for (const stale of [{ version: '0.1', contractDigest }, { version: info.version, contractDigest: info.digest }, { version: info.version }]) {
    const response = await owner.context.request.post(descriptor + '/review', { headers: { 'X-CSRF': owner.csrfToken },
      data: { id: randomUUID(), name: 'Stale template review', ...stale } })
    assert.equal(response.status(), 409)
    assert.match((await response.json()).error, /template version or contract digest changed/)
  }
  const after = await (await owner.context.request.get(root + '/berth/launches')).json()
  assert.deepEqual(after.map(record => record.run.launch.id), before.map(record => record.run.launch.id))
  assert.equal(docker('volume', 'ls', '-q', '--filter', 'name=^' + info.volumeName + '$'), '')
  const page = await owner.context.newPage()
  await page.setViewportSize({width:1440, height:960})
  const writes = []
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().startsWith(root)) writes.push(request.url())
  })
  try {
    await page.goto(portalUrl + '/?' + new URLSearchParams({ view: 'marketplace', organization: org }))
    await page.getByRole('heading', { name: 'Applications', exact: true }).waitFor()
    await page.getByRole('link', { name: 'Inspect template' }).click()
    const detail = page.getByRole('region', { name:'Application template deployment' })
    await detail.getByText(info.databasePath, { exact:true }).waitFor()
    await page.reload()
    await detail.getByText(info.digest, { exact:true }).waitFor()
    await detail.getByText(contractDigest, { exact:true }).waitFor()
    const button = detail.getByRole('button', { name:'Review Orchard deployment' })
    assert.deepEqual(writes, [])
    if (!info.compatible) {
      await detail.getByText('This image requires ' + info.platform, { exact:false }).waitFor()
      assert.equal(await button.isDisabled(), true)
      return
    }
    const resolving = page.waitForResponse(response => response.url() === descriptor + '/review' && response.request().method() === 'POST')
    await button.click()
    const review = page.getByRole('region', { name:'Application template deployment' })
    await review.getByText(info.digest, { exact:true }).waitFor()
    assert.deepEqual(writes, [descriptor + '/review'])
    assert.equal(docker('volume', 'ls', '-q', '--filter', 'name=^' + info.volumeName + '$'), '')
    const resolution = await resolving
    const reviewedDraft = { ...resolution.request().postDataJSON(), review: await resolution.json(), containerPort: info.containerPort, appPath: info.appPath }
    assert.equal(reviewedDraft.version, info.version)
    assert.equal(reviewedDraft.contractDigest, contractDigest)
    assert.equal(reviewedDraft.review.template.contractDigest, contractDigest)
    assert.equal(reviewedDraft.review.template.schemaVersion, 1)
    const alteredReview = { ...reviewedDraft.review, template: { ...reviewedDraft.review.template, contractDigest: info.digest } }
    for (const edit of [{ name: 'Updated site' }, { containerPort: info.containerPort + 1 }, { review: alteredReview }]) {
      const altered = await owner.context.request.post(root + '/berth', { headers: { 'X-CSRF': owner.csrfToken }, data: { ...reviewedDraft, ...edit } })
      assert.equal(altered.status(), 400)
      assert.match((await altered.json()).error, /inputs changed/)
    }
    assert.equal(docker('volume', 'ls', '-q', '--filter', 'name=^' + info.volumeName + '$'), '')
    if (provider !== 'Sqlite') return
    const reviewed = page.waitForRequest(request => request.url() === root + '/berth' && request.method() === 'POST')
    await review.getByRole('button', { name:'Confirm Orchard deployment' }).click()
    const accepted = (await reviewed).postDataJSON()
    assert.equal(accepted.review.template.volumeName, info.volumeName)
    assert.equal(accepted.review.template.storageState, 'New')
    // Each run owns a newly created organization; cleanup also checks the reviewed volume claim.
    volumes.push({name:info.volumeName, id:accepted.review.template.volumeId, org})
    containers.unshift('packboat-' + org.replaceAll('-', '') + '-' + '0'.repeat(32) + '-' + accepted.id.replaceAll('-', ''))
    const berth = page.getByRole('region', { name:'Organization deployment receipt' })
    const link = berth.getByRole('link', { name:'Open app' })
    await link.waitFor({ timeout:180000 })
    const endpoint = await link.getAttribute('href')
    const setup = await until(async () => {
      const response = await fetch(endpoint).catch(() => undefined)
      return response?.ok && (await response.text()).includes('SiteName')
    }, 'Reviewed Orchard container did not serve its setup form', 90000)
    assert.ok(setup)
    await completeOrchardSetup(endpoint, 'Harbor Journal')
    await berth.getByText('HTTP probe · Healthy', {exact:true}).waitFor({timeout:90000})
    await berth.getByRole('button', {name:'Config'}).click()
    await berth.getByText(info.volumeName, { exact:true }).waitFor()
    assert.equal(await page.getByRole('region', {name:'Organization deployment harbor'}).count(), 0)
    await page.screenshot({path:resolve(directory, 'orchard-berth.png'), animations:'disabled'})
    await berth.getByRole('button', {name:'Stop container'}).click()
    await berth.getByText('Stopped', {exact:true}).waitFor()
    await berth.getByRole('button', {name:'Remove container'}).click()
    await berth.getByText(/and its site data will be retained/).waitFor()
    await berth.getByRole('button', {name:'Confirm removal'}).click()
    await until(async () => (await (await owner.context.request.get(root + '/berth')).json()).run?.status === 'Removed', 'Orchard container was not removed')
    assert.equal((await (await owner.context.request.get(descriptor)).json()).storageState, 'Retained')
    console.log('Orchard Marketplace: reviewed exact image and storage, launched the upstream setup page and retained the named volume after removal.')
  } finally { await page.close() }
}
