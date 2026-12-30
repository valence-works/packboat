import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { callApi } from './api.mjs'

/** An owner creates an environment in Azure. The provider is a fixture; tests/Packboat.Tests runs the real Pulumi program. */
export async function proveAzureEnvironment({ owner, outsider, org, portalUrl, directory, fixture, until }) {
  const { page, context, csrfToken } = owner
  const api = `${portalUrl}/api/orgs/${org}/workspace/environment-provisioning`
  const post = (actor, path, data) => callApi(portalUrl, actor, path, { organization: org, method: 'post', data })
  let connection
  const create = (actor, title, more = {}) => post(actor, '/environments', { name: null, title, connection, ...more })
  const review = (actor, id, answer) => post(actor, `/infrastructure-changes/${id}/${answer}`)
  const read = async () => (await context.request.get(api)).json()
  const calls = async () => (await readFile(fixture.callsFile, 'utf8')).trim().split('\n').filter(Boolean)
  const system = `${portalUrl}/api/orgs/${org}/system`
  const environments = async () => (await (await context.request.get(system)).json()).environments
  const button = name => page.getByRole('button', { name, exact: true })
  // Plans, progress and failures have a list of their own. An environment that is ready has only its card.
  const row = name => page.getByRole('region', { name: 'Setting up in Azure' }).getByRole('listitem', { name, exact: true })
  const card = name => page.getByRole('list', { name: 'Configured environments' }).getByRole('listitem')
    .filter({ has: page.getByRole('heading', { name, exact: true }) })
  const overview = () => page.goto(`${portalUrl}/?view=environments&organization=${org}`)
  const screen = name => page.screenshot({ path: resolve(directory, `azure-${name}.png`), fullPage: true })

  await page.setViewportSize({ width: 1366, height: 900 })
  await overview()
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor()
  assert.equal(await button('Create in Azure').count(), 0, 'Without a connection there is nothing to offer')

  await fixture.configure(org, 'westeurope')
  await until(async () => (await read()).connections.length === 1, 'The Azure connection was not loaded')
  connection = (await read()).connections[0].shortName
  // Only an owner of this organization can read or request anything.
  assert.equal((await outsider.context.request.get(api)).status(), 404)
  assert.equal((await context.request.post(portalUrl + '/api/v1/environments', { data: { name: 'staging', connection } })).status(), 401)
  assert.equal((await create(owner, 'Staging', { connection: 'nowhere' })).status(), 404)
  assert.equal((await create(outsider, 'Staging')).status(), 401)
  for (const title of ['', '   ', 'x'.repeat(121), 'line\nbreak']) assert.equal((await create(owner, title)).status(), 400)

  // Preview, by keyboard. Nothing is created yet.
  await overview()
  await button('Create in Azure').press('Enter')
  const name = page.getByLabel('Environment name')
  assert.ok(await name.evaluate(field => field === document.activeElement))
  await name.fill('Staging')
  await name.press('Enter')
  await row('Staging').getByText('Waiting for your approval', { exact: true }).waitFor()
  await row('Staging').getByText('Key Vault for secrets', { exact: true }).waitFor()
  await row('Staging').getByText('at least one public IP address', { exact: false }).waitFor()
  assert.deepEqual(await calls(), ['preview environment Staging'])
  assert.deepEqual(await environments(), [])
  assert.equal((await create(owner, 'staging')).status(), 409, 'One request per environment, whatever the casing')
  await screen('plan')
  await page.setViewportSize({ width: 390, height: 844 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'The plan overflows on a phone')
  await screen('plan-phone')
  await page.setViewportSize({ width: 1366, height: 900 })

  // A changed connection makes the reviewed plan useless.
  await fixture.configure(org, 'northeurope')
  const [reviewed] = (await read()).operations
  await until(async () => (await read()).operations[0].scopeChanged, 'The changed connection was not noticed')
  assert.equal((await review(owner, reviewed.id, 'approve')).status(), 409)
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
  await card('Staging').getByText('Ready', { exact: true }).waitFor()
  await card('Staging').getByText('fixture.westus.azurecontainerapps.io', { exact: false }).waitFor()
  await card('Staging').getByText('None yet', { exact: true }).waitFor()
  assert.equal(await row('Staging').count(), 0, 'An environment that is ready is shown once')
  await page.getByRole('status').getByText('Staging is ready.', { exact: true }).waitFor()
  await screen('ready')
  await button('Table').click()
  const line = page.getByRole('table', { name: 'Configured environments' }).getByRole('row').filter({ has: page.getByRole('rowheader', { name: /Staging/ }) })
  for (const text of ['Ready', 'Applications in Azure: None yet', 'fixture.westus.azurecontainerapps.io'])
    await line.getByText(text, { exact: text === 'Ready' }).filter({ visible: true }).waitFor()
  const staging = (await environments()).find(item => item.name === 'Staging')
  const { operations } = await read()
  assert.deepEqual(operations.map(item => item.status), ['Succeeded'], 'A discarded plan needs no attention')
  const [created] = operations
  assert.equal(created.environmentId, staging.id)
  assert.equal(reviewed.environmentId, staging.id, 'Asking again must address the same Azure resources')
  assert.equal((await review(owner, created.id, 'approve')).status(), 409)
  assert.equal((await create(owner, 'Staging')).status(), 409)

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
  // The failed attempt already took the environment, so nobody else can use it or its name.
  assert.equal((await create(owner, 'Interrupted')).status(), 409)
  const [failed] = (await read()).operations
  // A new name must not lead to a second set of Azure resources.
  const { revision } = (await environments()).find(item => item.id === production)
  assert.equal((await context.request.put(`${system}/environments/${production}`, { data: { name: 'Production', expectedRevision: revision },
    headers: { 'X-CSRF': csrfToken } })).status(), 200)
  await overview()
  await card('Production').getByText('Failed', { exact: true }).waitFor()
  // A filter hides the card, so the page also says when an environment is ready.
  await page.getByRole('combobox', { name: 'Applications and services' }).selectOption('with')
  await row('Production').getByRole('button', { name: 'Try again', exact: true }).click()
  await button('Approve and create').click()
  await page.getByRole('status').getByText('Production is ready.', { exact: true }).waitFor()
  assert.equal(await card('Production').count(), 0)
  await button('Clear filters').first().click()
  await card('Production').getByText('Ready', { exact: true }).waitFor()
  assert.deepEqual((await calls()).slice(-2), ['preview environment Interrupted', 'apply environment Interrupted'], 'The Azure names stay')
  assert.equal((await read()).operations.filter(item => item.environmentId === production).length, 2)
  assert.equal((await environments()).length, 2)
  assert.equal((await review(owner, failed.id, 'discard')).status(), 409)
  assert.equal((await review(outsider, failed.id, 'discard')).status(), 401)

  // A database server is added to an environment that is ready. Until the owner approves, and when they change their mind, nothing changes.
  const add = () => card('Production').getByRole('button', { name: 'Add PostgreSQL to Production', exact: true }).click()
  // A refusal is told where the owner pressed the button.
  await page.route('**/api/v1/environments', route => route.fulfill({ status: 409, contentType: 'application/problem+json', body: '{"detail":"This environment changed."}' }), { times: 1 })
  await add()
  await card('Production').getByRole('alert').getByText('This environment changed.', { exact: true }).waitFor()
  await page.setViewportSize({ width: 320, height: 800 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'The cards overflow on a small phone')
  await screen('cards-phone')
  await button('Table').click()
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'The table overflows on a small phone')
  await screen('table-phone')
  await button('Cards').click()
  await button('Refresh environments').click()
  await card('Production').getByRole('alert').waitFor({ state: 'detached' })
  await page.setViewportSize({ width: 1366, height: 900 })
  await add()
  await row('Production').getByText('What runs there now keeps running.', { exact: false }).waitFor()
  await row('Production').getByText('PostgreSQL server', { exact: true }).waitFor()
  assert.equal(await row('Production').getByText('load balancer', { exact: false }).count(), 0)
  await card('Production').getByText('fixture.westus.azurecontainerapps.io', { exact: false }).waitFor()
  await card('Production').getByText('Ready', { exact: true }).waitFor()
  await row('Production').getByText('Then you need an environment in another region.', { exact: false }).waitFor()
  await screen('add-postgres')
  await button('Discard').click()
  await add()
  await button('Approve and create').click()
  await page.getByRole('status').getByText('Production now has a PostgreSQL server.', { exact: true }).waitFor()
  await card('Production').getByText('It has a PostgreSQL server and file storage.', { exact: false }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Add PostgreSQL' }).count(), 0, 'Staging stands for the environments that can not get one')
  assert.match((await (await create(owner, 'Staging', { name: created.shortName, postgres: true })).json()).detail, /created before Packboat had databases/)
  assert.equal((await create(owner, 'Production', { name: (await read()).operations[0].shortName, postgres: true })).status(), 200, 'It has one already')
  assert.equal((await environments()).length, 2)

  // Stopping after a failure frees the environment. A request error stays readable while the page keeps polling.
  await button('Create in Azure').click()
  await name.fill('Refused')
  await button('Show the plan').click()
  await row('Refused').getByText('Fixture rejected', { exact: false }).waitFor()
  await button('Create in Azure').click()
  await name.fill('Production')
  await button('Show the plan').click()
  await page.getByRole('alert').getByText('There already is an environment called Production', { exact: false }).waitFor()
  await button('Close').click()
  await row('Refused').getByRole('button', { name: 'Stop trying', exact: true }).click()
  await row('Refused').waitFor({ state: 'detached' })
  assert.ok(await page.getByRole('heading', { name: 'Environments', level: 1 }).evaluate(item => item === document.activeElement), 'The keyboard position was lost')

  // A failed attempt may have left a part of the server behind, which a plan without one would have to delete.
  const attempt = async postgres => {
    assert.equal((await create(owner, 'Oversized', { postgres })).status(), 202)
    await until(async () => (await read()).operations[0].status === 'ReadyToApply', 'The plan did not arrive')
    return (await read()).operations[0].id
  }
  assert.equal((await review(owner, await attempt(true), 'discard')).status(), 200, 'A plan that nobody approved leaves nothing behind')
  assert.equal((await review(owner, await attempt(false), 'discard')).status(), 200)
  const oversized = await attempt(true)
  assert.equal((await review(owner, oversized, 'approve')).status(), 202)
  await until(async () => (await read()).operations[0].status === 'Failed', 'The attempt did not fail')
  assert.equal((await review(owner, oversized, 'discard')).status(), 200)
  const without = await create(owner, 'Oversized')
  assert.equal(without.status(), 409)
  assert.match((await without.json()).detail, /already started on a PostgreSQL server/)

  // Renaming releases the name, and a new environment must not reuse the old one's resources.
  assert.equal((await context.request.put(`${system}/environments/${staging.id}`, { data: { name: 'Acceptance', expectedRevision: staging.revision },
    headers: { 'X-CSRF': csrfToken } })).status(), 200)
  const again = await create(owner, 'Staging')
  assert.equal(again.status(), 202, await again.text())
  assert.notEqual((await read()).operations[0].environmentId, staging.id)
  console.log('An owner reviewed, approved and retried Azure environments; discarded and changed plans created nothing')
}
