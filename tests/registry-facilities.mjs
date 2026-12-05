import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { copyFile, mkdir, readFile, rename, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function createRegistryFixture(directory, portalSettings) {
  // Both test processes use normal ASP.NET settings reload from a private per-run content root.
  const contentRoot = resolve(directory, 'registry-fixture')
  await mkdir(contentRoot)
  await copyFile(portalSettings, resolve(contentRoot, 'appsettings.json'))
  const settings = resolve(contentRoot, 'appsettings.Development.json')
  const callsFile = resolve(contentRoot, 'provider-calls.txt')
  await writeFile(settings, '{}')
  await writeFile(callsFile, '')
  const connectionId = randomUUID()
  const identity = { SubscriptionId: randomUUID(), TenantId: randomUUID(), PublisherPrincipalId: randomUUID() }
  async function configure(organization, location, hosted) {
    const row = { OrganizationId: organization, Name: 'Controlled registry connection', Provider: 'azure',
      Azure: { ...identity, ResourceGroup: 'packboat-test', Location: location,
        ...(hosted && { ContainerApp: 'fixture-berth', Container: 'application', ContainerAppResourceGroup: 'packboat-test',
          PullPrincipalId: identity.PublisherPrincipalId }) } }
    await writeFile(settings + '.new', JSON.stringify({ Cloud: { Connections: { [connectionId]: row } },
      ...(hosted && { Fixture: { HostedEndpoint: hosted.controlOrigin, HostedToken: hosted.token, ConnectionId: connectionId } }) }), { mode: 0o600 })
    await rename(settings + '.new', settings)
  }
  return { contentRoot, callsFile, connectionId, configure }
}

export async function proveRegistryFacilities({ owner, developer, outsider, portalUrl, baseImage, fixture, until, directory }) {
  const org = owner.project.organizationId
  const workspace = `${portalUrl}/api/orgs/${org}/workspace`
  const inventory = workspace + '/registry-facilities'
  const provisioning = workspace + '/registry-provisioning'
  const harbor = `${portalUrl}/?view=harbor-review&organization=${org}&project=${owner.project.id}&facility=yard`
  const calls = async () => (await readFile(fixture.callsFile, 'utf8')).trim().split('\n').filter(Boolean)
  const headers = actor => ({ 'X-CSRF': actor.csrfToken })
  const post = (actor, url, data = {}) => actor.context.request.post(url, { headers: headers(actor), data })
  async function read(actor, url) {
    const response = await actor.context.request.get(url)
    assert.equal(response.status(), 200, await response.text())
    return response.json()
  }
  const exact = async id => (await read(owner, provisioning + '?resource=' + id)).operations
  const waitState = (id, status) => until(async () => (await exact(id)).find(job => job.id === id && job.status === status),
    `Registry operation ${id} did not reach ${status}`, 30_000)

  const page = await owner.context.newPage()
  const memberPage = await developer.context.newPage()
  const writes = []
  page.on('request', request => {
    if (new URL(request.url()).pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()))
      writes.push(new URL(request.url()).pathname)
  })
  const openDraft = () => page.goto(harbor + '&registry=new')
  const jobRow = name => page.getByRole('listitem').filter({ has: page.getByText(name, { exact: true }) })
  async function clicked(button, url) {
    const [response] = await Promise.all([
      page.waitForResponse(item => item.url() === url && item.request().method() === 'POST'), button.click(),
    ])
    assert.equal(response.status(), 202, await response.text())
    return (await response.json()).id
  }
  async function preview(name, registryName) {
    await page.getByLabel('Display name', { exact: true }).fill(name)
    await page.getByLabel('Azure registry name').fill(registryName)
    return clicked(page.getByRole('button', { name: 'Preview with Pulumi' }), provisioning)
  }
  try {
    await fixture.configure(org, 'westus')
    await until(async () => (await read(owner, provisioning)).connections.find(c => c.id === fixture.connectionId && c.region === 'westus'),
      'The test cloud connection was not loaded')
    const original = await read(owner, inventory)
    assert.deepEqual((await read(owner, provisioning)).operations, [])
    await openDraft()
    await page.waitForURL(url=>url.searchParams.get('view')==='registries' && url.searchParams.get('registry')==='new')
    const form = page.getByRole('heading', { name: 'Create a container registry' })
    await form.waitFor()
    assert.equal(await page.locator('.harbor-map').count(),0)
    await page.getByLabel('Display name', { exact: true }).fill('Unsubmitted draft')
    await page.getByRole('link', { name: 'All registry records' }).click()
    await page.reload()
    await page.getByRole('link', { name: 'Registry creation draft' }).click()
    await form.waitFor()
    assert.equal(await page.getByLabel('Display name', { exact: true }).inputValue(), '')
    assert.deepEqual(writes, [])
    assert.deepEqual(await calls(), [])
    assert.deepEqual((await read(owner, provisioning)).operations, [])
    assert.deepEqual(await read(owner, inventory), original)
    assert.equal((await developer.context.request.get(provisioning)).status(), 403)
    assert.equal((await outsider.context.request.get(inventory)).status(), 404)
    assert.equal((await outsider.context.request.get(provisioning)).status(), 404)

    const name = 'Approved fixture registry'
    const registryName = 'pbapprovedregistry'
    const host = registryName + '.azurecr.io'
    const input = { name, registryName, connectionId: fixture.connectionId }
    assert.equal((await post(developer, provisioning, input)).status(), 403)
    assert.equal((await post(outsider, provisioning, input)).status(), 404)
    assert.equal((await owner.context.request.post(provisioning, { data: input })).status(), 400)
    const id = await preview(name, registryName)
    const row = jobRow(name)
    await row.getByText('Pulumi preview: 2 create', { exact: true }).waitFor()
    const reviewed = await waitState(id, 'ReadyToApply')
    assert.deepEqual(reviewed.input, { name, registryName })
    assert.deepEqual(reviewed.preview.changes, { Create: 2 })
    assert.ok(reviewed.target.endsWith('/registries/' + registryName))
    assert.equal(reviewed.host, host)
    assert.equal(reviewed.scopeChanged, false)
    assert.equal(reviewed.resource, null)
    assert.deepEqual(await calls(), ['preview ' + registryName])
    assert.deepEqual(await read(owner, inventory), original)
    const inspector = page.getByRole('complementary', { name: 'Registry creation draft inspector' })
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
    const fieldsFit = await inspector.locator('form').evaluate(form => {
      const panel = form.closest('.panel').getBoundingClientRect()
      const inspector = form.closest('aside').getBoundingClientRect()
      return [...form.querySelectorAll('input, select')].every(field => {
        const rect = field.getBoundingClientRect()
        return rect.left >= Math.max(panel.left, inspector.left) && rect.right <= Math.min(panel.right, inspector.right)
      })
    })
    assert.ok(fieldsFit, 'A draft field protrudes from its panel')
    const approval = row.getByRole('button', { name: 'Approve and create' })
    await page.getByRole('button', { name: 'Preview with Pulumi' }).focus()
    await page.keyboard.press('Tab')
    assert.ok(await approval.evaluate(button => button === document.activeElement), 'Keyboard navigation skipped the approval button')
    await page.setViewportSize({ width: 1440, height: 960 })
    await memberPage.setViewportSize({ width: 1440, height: 960 })
    await approval.scrollIntoViewIfNeeded()
    await page.screenshot({ path: resolve(directory, 'harbor-registry-preview.png') })
    await page.reload()
    await row.getByRole('button', { name: 'Approve and create' }).waitFor()
    assert.deepEqual(await exact(id), [reviewed])
    assert.equal((await post(developer, provisioning + '/' + id + '/apply')).status(), 403)
    assert.equal((await post(outsider, provisioning + '/' + id + '/apply')).status(), 404)
    await clicked(row.getByRole('button', { name: 'Approve and create' }), provisioning + '/' + id + '/apply')
    const made = await waitState(id, 'Succeeded')
    assert.equal(made.resource.id, id)
    assert.equal(made.resource.address, host)
    assert.equal(made.resource.managed, true)
    assert.equal((await post(owner, provisioning + '/' + id + '/apply')).status(), 409)
    await row.getByText(/Ready to use/).waitFor()
    await page.getByRole('link', { name: 'All registry records' }).click()
    await page.getByRole('link', { name: new RegExp(name) }).click()
    assert.equal(new URL(page.url()).searchParams.get('registry'), id)
    await page.getByText('Provider-provisioned registry', { exact: true }).waitFor()
    await page.getByText('No project is assigned.', { exact: true }).waitFor()
    const history = page.getByRole('region', { name: 'Provider history' })
    await history.getByText(id, { exact: true }).waitFor()
    await history.getByText(reviewed.actor, { exact: true }).waitFor()
    await history.getByText(reviewed.target, { exact: true }).waitFor()
    assert.ok(!(await read(developer, inventory)).some(entry => entry.id === id))
    await memberPage.goto(harbor + '&registry=' + id)
    await memberPage.getByRole('heading', { name: 'Registry unavailable' }).waitFor()
    assert.equal(await memberPage.getByText(host, { exact: true }).count(), 0)
    await page.screenshot({ path: resolve(directory, 'harbor-registry-created.png') })

    const projectInput = { name: 'Registry consumer', baseImageId: baseImage.id, registryId: id,
      repository: 'nuplane/fixture', shellSettings: '{}' }
    const saved = await post(owner, workspace + '/projects', projectInput)
    assert.equal(saved.status(), 201, await saved.text())
    const consumer = await saved.json()
    const facility = { id, name, address: host, managed: true,
      consumers: [{ id: consumer.id, name: consumer.name, repository: projectInput.repository }] }
    assert.deepEqual((await read(owner, inventory)).find(entry => entry.id === id), facility)
    assert.deepEqual((await read(developer, inventory)).find(entry => entry.id === id), facility)
    assert.ok(!(await read(outsider, inventory.replace(org, outsider.project.organizationId))).some(entry => entry.id === id))
    await memberPage.reload()
    const consumerLink = memberPage.getByRole('link', { name: consumer.name, exact: true })
    await consumerLink.waitFor()
    assert.equal(new URL(await consumerLink.getAttribute('href'), portalUrl).searchParams.get('project'), consumer.id)
    assert.equal(await memberPage.getByRole('heading', { name: 'Provider history' }).count(), 0)
    await memberPage.screenshot({ path: resolve(directory, 'harbor-registry-consumer.png') })
    await memberPage.goto(harbor + '&registry=new')
    await memberPage.getByRole('heading', { name: 'Registry unavailable' }).waitFor()
    assert.equal(await memberPage.getByRole('button', { name: 'Preview with Pulumi' }).count(), 0)

    await openDraft()
    const rejectedPreview = await preview('Rejected preview', 'pbpreviewfailure')
    assert.equal((await waitState(rejectedPreview, 'Failed')).resource, null)
    await jobRow('Rejected preview').getByRole('alert').filter({ hasText: 'Fixture rejected the registry preview' }).waitFor()
    assert.equal(await jobRow('Rejected preview').getByRole('button', { name: 'Approve and create' }).count(), 0)

    const rejectedApply = await preview('Rejected apply', 'pbapplyfailure')
    const rejectRow = jobRow('Rejected apply')
    await clicked(rejectRow.getByRole('button', { name: 'Approve and create' }), provisioning + '/' + rejectedApply + '/apply')
    assert.equal((await waitState(rejectedApply, 'Failed')).resource, null)
    await rejectRow.getByRole('alert').filter({ hasText: 'Fixture rejected registry creation' }).waitFor()

    const stale = await preview('Changed connection', 'pbstaleregistry')
    await waitState(stale, 'ReadyToApply')
    const staleRow = jobRow('Changed connection')
    await staleRow.getByRole('button', { name: 'Approve and create' }).waitFor()
    await fixture.configure(org, 'eastus')
    await until(async () => (await exact(stale))[0]?.scopeChanged, 'The saved preview did not detect the new scope')
    await page.reload()
    await staleRow.getByText('The cloud connection changed after this operation was requested.').waitFor()
    assert.equal(await staleRow.getByRole('button', { name: 'Approve and create' }).isDisabled(), true)
    assert.equal((await post(owner, provisioning + '/' + stale + '/apply')).status(), 409)
    await clicked(staleRow.getByRole('button', { name: 'Discard preview' }), provisioning + '/' + stale + '/discard')
    assert.equal((await waitState(stale, 'Discarded')).resource, null)
    await staleRow.getByText(/Discarded/).waitFor()
    const ids = (await read(owner, inventory)).map(entry => entry.id).sort()
    assert.deepEqual(ids, [...original.map(entry => entry.id), id].sort())
    assert.deepEqual(await calls(), [
      'preview ' + registryName, 'apply ' + registryName, 'preview pbpreviewfailure',
      'preview pbapplyfailure', 'apply pbapplyfailure', 'preview pbstaleregistry',
    ])
  } finally {
    await memberPage.close()
    await page.close()
  }
}
