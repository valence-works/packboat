import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'

/** An owner creates an environment in Azure. The provider is a fixture; tests/Packboat.Tests runs the real Pulumi program. */
export async function proveAzureEnvironment({ owner, outsider, org, portalUrl, directory, fixture, until }) {
  const { page, context, csrfToken } = owner
  const api = `${portalUrl}/api/orgs/${org}/workspace/environment-provisioning`
  const post = (actor, path = '', data = {}) => actor.context.request.post(api + path, { data, headers: { 'X-CSRF': actor.csrfToken } })
  const read = async () => (await context.request.get(api)).json()
  const calls = async () => (await readFile(fixture.callsFile, 'utf8')).trim().split('\n').filter(Boolean)
  const system = `${portalUrl}/api/orgs/${org}/system`
  const environments = async () => (await (await context.request.get(system)).json()).environments
  const button = name => page.getByRole('button', { name, exact: true })
  const row = name => page.getByRole('region', { name: 'Azure' }).getByRole('listitem', { name, exact: true })
  const overview = () => page.goto(`${portalUrl}/?view=environments&organization=${org}`)
  const screen = name => page.screenshot({ path: resolve(directory, `azure-${name}.png`), fullPage: true })

  await page.setViewportSize({ width: 1366, height: 900 })
  await overview()
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor()
  assert.equal(await button('Create in Azure').count(), 0, 'Without a connection there is nothing to offer')

  await fixture.configure(org, 'westeurope')
  await until(async () => (await read()).connections.length === 1, 'The Azure connection was not loaded')
  const connectionId = fixture.connectionId
  // Only an owner of this organization can read or request anything.
  assert.equal((await outsider.context.request.get(api)).status(), 404)
  assert.equal((await post(outsider, '', { connectionId, name: 'Staging' })).status(), 404)
  assert.equal((await context.request.post(api, { data: { connectionId, name: 'Staging' } })).status(), 400)
  assert.equal((await post(owner, '', { connectionId: crypto.randomUUID(), name: 'Staging' })).status(), 404)
  for (const name of ['', '   ', 'x'.repeat(61), 'line\nbreak']) assert.equal((await post(owner, '', { connectionId, name })).status(), 400)

  // Preview, by keyboard. Nothing is created yet.
  await overview()
  await button('Create in Azure').press('Enter')
  const name = page.getByLabel('Environment name')
  assert.ok(await name.evaluate(field => field === document.activeElement))
  await name.fill('Staging')
  await name.press('Enter')
  await row('Staging').getByText('Waiting for your approval', { exact: true }).waitFor()
  await row('Staging').getByText('Key Vault for secrets', { exact: true }).waitFor()
  await row('Staging').getByText('two public IP addresses', { exact: false }).waitFor()
  assert.deepEqual(await calls(), ['preview environment Staging'])
  assert.deepEqual(await environments(), [])
  assert.equal((await post(owner, '', { connectionId, name: 'staging' })).status(), 409, 'One request per environment, whatever the casing')
  await screen('plan')
  await page.setViewportSize({ width: 390, height: 844 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'The plan overflows on a phone')
  await screen('plan-phone')
  await page.setViewportSize({ width: 1366, height: 900 })

  // A changed connection makes the reviewed plan useless.
  await fixture.configure(org, 'northeurope')
  const [reviewed] = (await read()).operations
  await until(async () => (await read()).operations[0].scopeChanged, 'The changed connection was not noticed')
  assert.equal((await post(owner, `/${reviewed.id}/apply`)).status(), 409)
  await overview()
  await row('Staging').getByText('The Azure connection changed', { exact: false }).waitFor()
  assert.ok(await button('Approve and create').isDisabled())
  await button('Discard').click()
  await row('Staging').waitFor({ state: 'detached' })
  assert.deepEqual(await environments(), [])

  // Approve. The environment appears in the overview without a reload.
  await button('Create in Azure').click()
  await name.fill('Staging')
  await button('Show the plan').click()
  await button('Approve and create').click()
  await row('Staging').getByText('Ready', { exact: true }).waitFor()
  await row('Staging').getByText('fixture.westus.azurecontainerapps.io', { exact: false }).waitFor()
  await page.getByRole('list', { name: 'Configured environments' }).getByRole('heading', { name: 'Staging', exact: true }).waitFor()
  await screen('ready')
  const staging = (await environments()).find(item => item.name === 'Staging')
  const [created, discarded] = (await read()).operations
  assert.deepEqual([created.status, discarded.status], ['Succeeded', 'Discarded'])
  assert.equal(created.environmentId, staging.id)
  assert.equal(discarded.environmentId, staging.id, 'Trying again must address the same Azure resources')
  assert.equal((await post(owner, `/${created.id}/apply`)).status(), 409)
  assert.equal((await post(owner, '', { connectionId, name: 'Staging' })).status(), 409)

  // An environment that already has a name but runs nowhere keeps its identity.
  const production = crypto.randomUUID()
  assert.equal((await context.request.put(`${system}/environments/${production}`, { data: { name: 'Interrupted', expectedRevision: 0 },
    headers: { 'X-CSRF': csrfToken } })).status(), 201)
  await overview()
  await button('Create in Azure').click()
  await name.fill('interrupted')
  await button('Show the plan').click()
  await button('Approve and create').click()
  await row('Interrupted').getByText('Fixture stopped halfway', { exact: false }).waitFor()
  await screen('failed')
  await button('Try again').click()
  await button('Approve and create').click()
  await row('Interrupted').getByText('Ready', { exact: true }).waitFor()
  assert.ok((await read()).operations.filter(item => item.name === 'Interrupted').every(item => item.environmentId === production))
  assert.equal((await environments()).length, 2)

  // Renaming releases the name, and a new environment must not reuse the old one's resources.
  assert.equal((await context.request.put(`${system}/environments/${staging.id}`, { data: { name: 'Acceptance', expectedRevision: staging.revision },
    headers: { 'X-CSRF': csrfToken } })).status(), 200)
  const again = await post(owner, '', { connectionId, name: 'Staging' })
  assert.equal(again.status(), 202, await again.text())
  assert.notEqual((await read()).operations[0].environmentId, staging.id)
  console.log('An owner reviewed, approved and retried Azure environments; discarded and changed plans created nothing')
}
