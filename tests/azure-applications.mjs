import assert from 'node:assert/strict'
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { callApi } from './api.mjs'

/** Deploys, updates, rolls back and removes an application in Azure. The provider is a fixture; tests/Packboat.Tests runs the real rollout. */
export async function proveAzureApplications({ owner, outsider, reader, org, portalUrl, directory, fixture, until, docker, localImages }) {
  const { page, context, csrfToken } = owner
  const root = `${portalUrl}/api/orgs/${org}/runtime`
  const azure = root + '/azure-applications'
  const post = (actor, url, data = {}) => actor.context.request.post(url, { data, headers: { 'X-CSRF': actor.csrfToken } })
  const body = async (response, status = 200) => { assert.equal(response.status(), status, await response.text()); return response.json() }
  const read = async () => body(await context.request.get(azure))
  const deployed = async () => (await read()).applications[0]
  const settled = async () => { await until(async () => !(await deployed())?.busy, 'The change did not finish'); return deployed() }
  const sent = async () => (await readFile(fixture.callsFile, 'utf8')).split('\n')
    .flatMap(line => / application (\{.*)$/.exec(line)?.slice(1).map(text => JSON.parse(text)) ?? [])
  const button = name => page.getByRole('button', { name, exact: true })
  const field = name => page.getByLabel(name, { exact: true })
  const choice = name => page.getByRole('combobox', { name, exact: true })
  const card = place => page.getByRole('article', { name: `Shop in ${place}` })
  // The canvas also shows the state of each service.
  const state = (text, place = 'Production') => card(place).getByRole('heading', { level: 2 }).getByRole('status').getByText(text, { exact: true }).waitFor()
  const screen = name => page.screenshot({ path: resolve(directory, `azure-app-${name}.png`), fullPage: true })
  const open = id => page.goto(`${portalUrl}/?view=applications&organization=${org}&application=${id}`)

  // Nothing starts these images. Only their platform matters here.
  const folder = resolve(directory, 'azure-app')
  await mkdir(folder)
  await writeFile(resolve(folder, 'Dockerfile'), 'FROM scratch\nEXPOSE 8080\nCOPY Dockerfile /\n')
  const source = (await body(await context.request.get(root + '/sources'))).sources.find(item => item.id === 'local')
  const pins = {}
  for (const architecture of ['amd64', 'arm64']) {
    const tag = `${source.registry}/${source.namespace}/shop:${architecture}`
    localImages.push(tag)
    docker('build', '--provenance=false', '--platform', 'linux/' + architecture, '-t', tag, folder)
    docker('push', tag)
    const pushed = docker('image', 'inspect', '--format', '{{json .RepoDigests}}', tag).toString()
    pins[architecture] = { registry: source.registry, repository: source.namespace + '/shop', digest: /sha256:[0-9a-f]{64}/.exec(pushed)[0] }
  }
  const image = pins.amd64
  const shop = (settings = [], extra = {}) => ({ name: 'Shop', resources: [], services: [
    { name: 'web', image, port: 8080, path: '/welcome', readiness: '/ready', restart: 'always', settings: [
      { name: 'GREETING', secret: false, value: null }, { name: 'API_KEY', secret: true, value: null }, { name: 'SITE_URL', secret: false, value: '', address: true }, ...settings], ...extra },
    { name: 'cache', image, port: 6379, path: null, settings: [], restart: 'always' }],
    connections: [{ consumer: 'web', provider: 'cache', variable: 'CACHE_ADDRESS', format: 'host-port', port: 6379 }] })
  const stored = definition => ({ ...definition, resources: [{ name: 'store', kind: 'postgresql' }], connections: [...definition.connections,
    { consumer: 'web', provider: 'store', variable: 'DB_HOST', format: 'host', port: null, binding: { prefix: 'DB_', scope: 'main', connectionString: 'Site__Connection' } }] })
  let parent
  const save = async (definition, from = parent) => {
    const { reference } = await body(await post(owner, root + '/applications/definitions', { definition, parent: from ?? undefined }))
    if (from !== null) parent = reference
    return reference
  }
  const v1 = await save(shop())
  const v2 = await save(stored(shop([{ name: 'THEME', secret: false, value: 'dark' }], { mount: '/data' })))
  const broken = await save(shop([{ name: 'FIXTURE', secret: false, value: 'fail' }]))
  const { environments } = await read()
  const known = Object.fromEntries(environments.map(item => [item.name, item.shortName]))
  // What people do with an application goes through the public API, as programs do it.
  const change = (actor, what, data = {}, where = known.Production) =>
    callApi(portalUrl, actor, `/applications/shop/environments/${where}/${what}`, { organization: org, method: 'post', data })
  assert.deepEqual(environments.map(item => item.name).sort(), ['Acceptance', 'Production'])
  const production = environments.find(item => item.name === 'Production').id
  const review = ({ version }) => change(owner, 'check', { version })

  // The review says what is missing or can't run in Azure.
  const refused = async (version, message) => assert.match((await body(await review(version), 400)).detail, message)
  await refused(v1, /No value for .*GREETING.* Production/)
  await body(await post(owner, `${root}/applications/definitions/${v1.id}/settings/${production}`, { previous: 0,
    values: [{ service: 'web', name: 'GREETING', value: 'Hello from production' }] }))
  const older = environments.find(item => item.name === 'Acceptance').id
  await body(await post(owner, `${root}/applications/definitions/${v1.id}/settings/${older}`, { previous: 0,
    values: [{ service: 'web', name: 'GREETING', value: 'Hello' }] }))
  assert.match((await body(await change(owner, 'check', { version: v2.version }, known.Acceptance), 400)).detail, /created before Packboat had file storage/)
  assert.match((await body(await change(owner, 'check', { version: (await save(stored(shop()))).version }, known.Acceptance), 400)).detail, /created before Packboat had databases/)
  await refused(await save(shop([], { user: '1000' })), /sets a user/)
  await refused(await save(shop([], { image: pins.arm64 })), /Linux AMD64 build of web/)
  assert.equal((await change(outsider, 'check')).status(), 401)
  assert.equal((await outsider.context.request.get(azure)).status(), 404)
  assert.equal((await context.request.post(`${portalUrl}/api/v1/applications/shop/environments/${known.Production}/check`, { data: {} })).status(), 401)
  assert.equal((await change(owner, 'deploy', { version: v1.version, basedOn: 'none' })).status(), 409)

  // Deploy the first version from the saved application, by keyboard.
  await page.setViewportSize({ width: 1366, height: 900 })
  await open(`deploy-${v1.id}-1`)
  await page.getByRole('group', { name: 'Where should it run?' }).waitFor()
  assert.equal(await page.getByRole('radio', { name: 'Production' }).count(), 1, 'One card per place')
  await page.getByRole('radio', { name: 'Production' }).check()
  await screen('where')
  // The panel opens beside the design, which says what happens to each block. Cancel and Escape go back to it.
  await page.getByRole('button', { name: /^web New in v1/ }).waitFor()
  const design = page.getByText('Saved version 1', { exact: true })
  await button('Cancel').press('Enter')
  await design.waitFor()
  assert.ok(await page.locator('.pc-graph').evaluate(item => item === document.activeElement), 'The keyboard position was lost')
  await button('Deploy…').press('Enter')
  await page.getByRole('radio', { name: 'Production' }).check()
  await button('Deploy to Production').waitFor()
  await page.keyboard.press('Escape')
  await design.waitFor()
  assert.equal(await page.getByRole('complementary', { name: 'Deploy' }).count(), 0)
  // The browser's Back button goes to the design too. What somebody changed or typed is still there.
  const named = field('Application name')
  await named.fill('Shop with changes')
  await button('Deploy…').click()
  await button('Save version 2 and review').waitFor()
  await page.goBack()
  await page.getByText('Editing version 1', { exact: true }).waitFor()
  assert.equal(await named.inputValue(), 'Shop with changes')
  await named.fill('Shop')
  await design.waitFor()
  await button('Deploy…').click()
  await field('web · API_KEY').fill('typed before going back')
  await page.goBack()
  await design.waitFor()
  await button('Deploy…').press('Enter')
  await page.waitForFunction(label => [...document.querySelectorAll('label')].find(item => item.textContent === label)?.querySelector('input').value === 'typed before going back', 'web · API_KEY')
  const heading = page.getByRole('heading', { name: 'Deploy version 1', exact: true })
  await heading.waitFor()
  assert.ok(await heading.evaluate(item => item === document.activeElement), 'The keyboard position was lost')
  await field('web · API_KEY').fill('')
  assert.equal(await choice('Public address').inputValue(), 'web')
  await page.getByText('SITE_URL gets this address.', { exact: true }).waitFor()
  assert.equal(await page.getByText('New', { exact: true }).count(), 2)
  await page.getByText('Values for Production', { exact: true }).click()
  await page.getByText('GREETING=Hello from production', { exact: true }).waitFor()
  await button('Deploy to Production').click()
  assert.ok(await field('web · API_KEY').evaluate(input => !input.validity.valid), 'A missing secret must stop the deployment')
  await field('web · API_KEY').fill('refused')
  await button('Deploy to Production').click()
  await page.getByRole('alert').getByText('The Key Vault did not accept the secret', { exact: false }).waitFor()
  assert.deepEqual((await read()).applications, [], 'Without its secret nothing may start')
  await screen('review')
  await page.setViewportSize({ width: 390, height: 844 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'The review overflows on a phone')
  await screen('review-phone')
  await page.setViewportSize({ width: 1366, height: 900 })
  await field('web · API_KEY').fill('first-secret-value')
  await button('Deploy to Production').click()
  await state('Deploying v1')
  await card('Production').getByRole('button', { name: /^cache Starting|^web Starting/ }).first().waitFor()
  assert.equal((await review(v1)).status(), 409, 'One change at a time')
  await screen('progress')
  await state('Ready')
  const opens = await card('Production').getByRole('link', { name: 'Open app ↗' }).getAttribute('href')
  assert.match(opens, /^https:\/\/shop-web-[a-z0-9-]+\.fixture\.westus\.azurecontainerapps\.io\/welcome$/)
  const address = opens.replace('welcome', '')
  await screen('deployed')
  // A service that breaks later shows up by itself: first smoke, then fire with the reason, and green again after a repair.
  const health = fixture.callsFile + '.health'
  const block = name => card('Production').getByRole('button', { name })
  await writeFile(health, JSON.stringify([{ service: 'cache', ready: 0, restarts: {}, reason: 'Exit code 1.' }]))
  await state('Down')
  await block(/^cache Down/).waitFor()
  await block(/^web Ready · 1 copy/).waitFor()
  await block('Inspect web to cache CACHE_ADDRESS, which is down').waitFor()
  assert.deepEqual([await page.locator('[data-signal=fire]').count(), await page.locator('[data-signal=smoke]').count()], [1, 0], 'Fire stays with the service that has the problem')
  // The panel opens on the service with the problem.
  await card('Production').getByText('Exit code 1.', { exact: true }).waitFor()
  await card('Production').getByText('Used by web.', { exact: true }).waitFor()
  await card('Production').getByText(/^Trouble since .+, right after v1 went live\.$/).waitFor()
  await card('Production').getByRole('region', { name: 'Problems' }).getByText(/^Problems since .+, down at worst, v1 · Exit code 1\.$/).waitFor()
  await screen('down')
  await open('')
  await page.getByRole('link', { name: /Shop on Production · Azure · v1\s*Down/ }).waitFor()
  await screen('list-down')
  await writeFile(health, JSON.stringify([{ service: 'web', ready: 1, restarts: {}, detour: 'Azure sends 100% of the visitors to another version.' }]))
  await open(`operate-${v1.id}-in-${production}`)
  await state('Degraded')
  await block(/^web Degraded/).waitFor()
  assert.deepEqual([await page.locator('[data-signal=fire]').count(), await page.locator('[data-signal=smoke]').count()], [0, 1])
  await writeFile(health, JSON.stringify([{ service: 'web', ready: 1, restarts: {}, requests: { total: 52, failed: 14 } }]))
  await card('Production').getByText('14 of 52 requests failed in 5 minutes.', { exact: true }).waitFor()
  await writeFile(health, JSON.stringify([{ service: 'web', ready: 1, restarts: {}, uncounted: true }]))
  await card('Production').getByText(/^Azure hasn’t said how many requests failed since .+\.$/).waitFor()
  await card('Production').getByText('14 of 52 requests failed in 5 minutes.', { exact: true }).waitFor()
  await writeFile(health, JSON.stringify([{ service: 'web', ready: 1, restarts: {}, site: 'The public address answers with HTTP 500.' }]))
  await until(async () => (await deployed()).health.services.find(service => service.service === 'web').reason.includes('HTTP 500'), 'The address was not checked')
  await rm(health)
  await open('')
  await page.getByRole('link', { name: /Shop on Production/ }).click()
  await state('Ready')
  assert.equal(await page.locator('[data-signal]').count(), 0)
  await card('Production').getByRole('region', { name: 'Problems' }).getByText(/^Problems for less than a minute, .+, down at worst, v1 · Exit code 1\.$/).waitFor()
  // An answer from before Packboat was unreachable never stays green.
  await page.route('**/runtime/azure-applications', route => route.fulfill({ status: 503, json: { error: 'Unavailable' } }))
  await state('Unknown')
  await card('Production').getByText('There is no recent check of this application.', { exact: false }).waitFor()
  assert.equal(await card('Production').getByText('Ready').count(), 0)
  await screen('unknown')
  await page.unroute('**/runtime/azure-applications')
  await state('Ready')
  // Azure sends an e-mail when the address is down. The worker makes the rule, and says so when Azure refuses it.
  const mail = card('Production').getByRole('region', { name: 'E-mail' })
  const mailed = async () => (await readFile(fixture.callsFile, 'utf8')).split('\n').filter(line => line.startsWith('mail ')).at(-1) ?? ''
  await mail.getByText('Off.', { exact: true }).waitFor()
  await mail.getByRole('button', { name: 'Turn on…' }).click()
  await mail.getByLabel('Send it to').fill('refused@example.com')
  await mail.getByText('about $4.40 a month', { exact: false }).waitFor()
  await screen('mail')
  await mail.getByRole('button', { name: 'Turn on', exact: true }).click()
  await mail.getByText('Fixture refused this address.', { exact: false }).waitFor()
  await mail.getByRole('button', { name: 'Change…' }).click()
  await mail.getByLabel('Send it to').fill('new@example.com')
  await mail.getByRole('button', { name: 'Save', exact: true }).click()
  await mail.getByText('Nothing is sent until new@example.com is confirmed.', { exact: false }).waitFor({ timeout: 90000 })
  await screen('mail-unconfirmed')
  await writeFile(fixture.callsFile + '.confirmed', '')
  await mail.getByRole('button', { name: 'Send a new code' }).click()
  await mail.getByText('Azure sends it to new@example.com.', { exact: true }).waitFor()
  await mail.getByRole('button', { name: 'Change…' }).click()
  await mail.getByLabel('Send it to').fill('ops@example.com')
  await page.keyboard.press('Enter')
  await mail.getByText('Azure sends it to ops@example.com.', { exact: true }).waitFor()
  assert.ok(await mail.getByRole('status').evaluate(row => row === document.activeElement), 'The focus stays in the panel')
  assert.ok((await mailed()).includes(JSON.stringify(address)), 'Azure tests the public address itself, not the first page')
  await state('Ready')
  // A laptop that wakes up doesn't show the status from before its sleep while it waits for a new one.
  await page.route('**/runtime/azure-applications', () => {})
  await page.evaluate(() => {
    const now = Date.now
    Date.now = () => now() + 120000
    document.dispatchEvent(new Event('visibilitychange'))
    Date.now = now
  })
  await card('Production').getByRole('heading', { level: 2 }).getByText('Unknown', { exact: true }).waitFor({ timeout: 3000 })
  await page.unroute('**/runtime/azure-applications')
  await state('Ready')
  // The list of applications and Operate name the place, its version and status.
  await open('')
  await page.getByRole('link', { name: /Shop on Production · Azure · v1\s*Ready/ }).waitFor()
  assert.equal(await page.getByText('different Docker engine').count(), 0, 'Azure is no Docker environment')
  await screen('list')
  // The environment says what runs there, instead of counting placements that Azure doesn't use.
  await page.goto(`${portalUrl}/?view=environments&organization=${org}`)
  const place = page.getByRole('list', { name: 'Configured environments' }).getByRole('listitem').filter({ hasText: 'Production' })
  await place.locator('.env-azure').getByText('Ready', { exact: true }).waitFor()
  assert.equal(await place.getByText('Service placements', { exact: true }).count(), 0)
  await screen('environment')
  await page.getByRole('combobox', { name: 'Applications and services' }).selectOption('with')
  await page.getByRole('button', { name: 'Table', exact: true }).click()
  const line = page.getByRole('table', { name: 'Configured environments' }).getByRole('row').filter({ hasText: 'Production' })
  await line.locator('.env-azure').getByText('Ready', { exact: true }).locator('visible=true').waitFor()
  assert.equal(await line.getByText('Unavailable', { exact: true }).count(), 0)
  assert.equal(await page.getByRole('row').filter({ hasText: 'Acceptance' }).count(), 0, 'Nothing runs there')
  await screen('environment-table')
  await line.getByRole('link', { name: 'Production', exact: true }).click()
  await page.getByRole('complementary', { name: 'Dependency inspector' }).getByRole('link', { name: 'Shop · v1', exact: true }).waitFor()
  await page.goto(`${portalUrl}/?view=environments&organization=${org}`)
  await place.getByRole('link', { name: 'Shop · v1', exact: true }).click()
  await state('Ready')
  await open(`operate-${v1.id}`)
  await state('Ready')
  assert.equal(await card('Production').getByRole('button', { name: /Roll back/ }).count(), 0, 'There is nothing to go back to')
  await open(`operate-${v1.id}-in-${older}`)
  await page.getByText('Not running in this environment', { exact: true }).waitFor()
  await open(`azure-${v1.id}-1-in-${crypto.randomUUID()}`)
  await page.getByText('That environment is no longer available. Choose another one.', { exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: /^Deploy to / }).count(), 0, 'Nobody chose a place yet')
  const spare = await save({ ...shop(), name: 'Spare' }, null)

  // Without a local runner Azure is the only place, and an unreadable place is never reported as empty.
  const intercept = async (actor, path, next) => actor.page.route('**/runtime' + path, async route => {
    const response = await route.fetch()
    return next ? route.fulfill({ response, json: { ...await response.json(), ...next } }) : route.fulfill({ status: 503, json: { error: 'Unavailable' } })
  })
  await intercept(owner, '/sources', { enabled: false })
  await open(`deploy-${v1.id}-1`)
  const chosen = page.getByRole('region', { name: 'Environment' }).getByText('Production', { exact: true })
  await chosen.waitFor()
  await page.getByRole('button', { name: /^Change/ }).click()
  await page.getByRole('radio', { name: 'Acceptance' }).waitFor()
  assert.equal(await page.getByRole('radio').count(), 2)
  await open(`operate-${spare.id}`)
  await page.getByText('Not running yet', { exact: true }).waitFor()
  await intercept(owner, '/azure-applications')
  await page.reload()
  await page.getByText('Status unknown', { exact: true }).waitFor()
  await open(`deploy-${v1.id}-1`)
  await page.getByText('Azure is unavailable', { exact: true }).waitFor()
  await page.unroute('**/runtime/azure-applications')
  // An environment that lost its cloud connection is no place to deploy to.
  await intercept(owner, '/azure-applications', { environments: [] })
  await button('Retry').click()
  await page.getByText('No deployment target connected', { exact: true }).waitFor()
  await page.unroute('**/runtime/azure-applications')
  await page.reload()
  await chosen.waitFor()
  await page.unroute('**/runtime/sources')
  // Somebody who may not deploy still sees Azure while the local runner is down.
  await intercept(reader, '/applications')
  await reader.page.goto(`${portalUrl}/?view=applications&organization=${org}`)
  await reader.page.getByRole('link', { name: /Production · Azure · v1\s*Ready/ }).waitFor()
  await reader.page.goto(`${portalUrl}/?view=applications&organization=${org}&application=operate-${v1.id}`)
  await reader.page.getByRole('heading', { name: 'Shop', exact: true }).waitFor()
  await reader.page.getByRole('button', { name: /^web Ready · 1 copy/ }).waitFor()
  await reader.page.goto(`${portalUrl}/?view=environments&organization=${org}`)
  await reader.page.getByRole('link', { name: 'Shop · v1', exact: true }).waitFor()
  await intercept(reader, '/azure-applications')
  await reader.page.reload()
  await reader.page.getByText('Azure could not be checked.', { exact: false }).waitFor()
  for (const value of ['with', 'without']) {
    await reader.page.getByRole('combobox', { name: 'Applications and services' }).selectOption(value)
    await reader.page.getByRole('heading', { name: 'Production', exact: true }).waitFor()
  }
  await reader.page.goto(`${portalUrl}/?view=applications&organization=${org}`)
  await reader.page.getByText('Status unknown', { exact: true }).waitFor()
  assert.equal(await reader.page.getByText('No applications yet', { exact: true }).count(), 0)
  await reader.page.unroute('**/runtime/azure-applications')
  await reader.page.unroute('**/runtime/applications')

  // Somebody who may not deploy sees the application and can't change it.
  const target = `${azure}/${production}/${v1.id}`
  for (const what of ['check', 'deploy', 'rollback', 'remove']) assert.equal((await change(reader, what)).status(), 403, what)
  assert.equal((await post(reader, target + '/mail', { email: 'ops@example.com' })).status(), 403)
  assert.equal((await outsider.context.request.get(target)).status(), 404)
  assert.equal((await reader.context.request.get(target + '/mail')).status(), 403, 'An e-mail address is personal')
  const choose = (path, email) => post(owner, path + '/mail', { email })
  for (const email of ['', 'ops', 'ops@example', 'ops@example.com, more@example.com', 'Ops <ops@example.com>'])
    assert.equal((await choose(target, email)).status(), 400, email)
  assert.equal((await post(owner, target + '/mail', { email: 'old@example.com', again: true })).status(), 409, 'A new code goes to the address of now')
  assert.equal((await choose(`${azure}/${production}/${production}`, 'ops@example.com')).status(), 404)
  const drawn = await body(await reader.context.request.get(target))
  assert.deepEqual(drawn.connections, [{ consumer: 'web', provider: 'cache', variable: null }])
  assert.ok(!/GREETING|API_KEY|CACHE_ADDRESS/.test(JSON.stringify(drawn)), 'Settings are only for people who may deploy')
  await reader.page.goto(`${portalUrl}/?view=applications&organization=${org}&application=operate-${v1.id}-in-${production}`)
  await reader.page.getByRole('link', { name: 'Open app ↗' }).waitFor()
  await reader.page.getByRole('button', { name: 'Inspect web to cache' }).waitFor()
  assert.equal(await reader.page.getByRole('button', { name: /Roll back|Remove/ }).count(), 0)
  assert.equal(await reader.page.getByRole('article').getByRole('link', { name: /Deploy/ }).count(), 0)
  await reader.page.goto(`${portalUrl}/?view=applications&organization=${org}&application=azure-${v1.id}-1-in-${production}`)
  await reader.page.getByText('Deployment access required', { exact: true }).waitFor()

  // The worker gets addresses and references, never a secret value.
  const [first] = await sent()
  const [cache, web] = first.release.services
  assert.deepEqual([cache.name, web.name], ['cache', 'web'], 'Providers come first')
  assert.deepEqual(web.variables.map(item => item.name).sort(), ['CACHE_ADDRESS', 'GREETING', 'SITE_URL'])
  assert.equal(web.variables.find(item => item.name === 'SITE_URL').value + '/', address, 'The program must know its public address')
  assert.ok(web.variables.some(item => item.value === cache.app + ':6379'))
  assert.match(web.secrets[0].id, /\/secrets\/.+\/[0-9a-f]{32}$/)
  assert.ok(!JSON.stringify(await sent()).includes('first-secret-value'))
  assert.ok(!(await readFile(resolve(directory, 'portal.db')).catch(() => '')).includes('first-secret-value'))

  // An update keeps the saved secret unless a new value is typed, and names what changes.
  await open(`operate-${v1.id}-in-${production}`)
  await state('Ready')
  await card('Production').getByRole('link', { name: 'Deploy again', exact: true }).waitFor()
  // This environment now runs more of one service. The version stays the same for every environment.
  const settings = `${root}/applications/definitions/${v1.id}/settings/${production}`
  const values = [{ service: 'web', name: 'GREETING', value: 'Hello from production' }]
  const scaled = service => [{ service, copies: 3, size: { cpu: 1, memory: 2 } }]
  // Version 1 keeps no files, so its web may have copies. Version 2 does, and two copies would write to the same files.
  await body(await post(owner, settings, { previous: 1, values, scales: scaled('web') }))
  await refused(v2, /web keeps files/)
  await body(await post(owner, settings, { previous: 2, values, scales: scaled('cache') }))
  await card('Production').getByRole('link', { name: 'Deploy v2', exact: true }).click()
  await page.getByText('Changes: copies, size', { exact: true }).waitFor()
  await page.getByText('3 copies · 1 core · 2 GB each', { exact: true }).waitFor()
  await page.getByText('Azure charges for 3.5 cores and 7 GB of memory, all the time.', { exact: false }).waitFor()
  await page.getByText('Changes: settings, database, kept folder', { exact: true }).waitFor()
  await page.getByText('Keeps the files in /data in Azure', { exact: true }).waitFor()
  await page.getByText('Uses its own PostgreSQL database', { exact: false }).waitFor()
  await page.getByText('Packboat makes a snapshot of the files first.', { exact: false }).waitFor()
  await screen('update')
  await button('Deploy to Production').click()
  await card('Production').getByText(/^Version 2 · Checked/).waitFor()
  await block(/^cache Ready · 3 copies/).waitFor()
  await block(/^store Ready/).click()
  await card('Production').getByText('Used by web.', { exact: true }).waitFor()
  assert.equal((await sent()).at(-1).release.services[1].secrets[0].id, web.secrets[0].id)
  assert.equal((await sent()).at(-1).release.services[1].app, web.app)
  assert.deepEqual((await sent()).at(-1).release.services.map(item => [item.copies, item.cpu, item.memory]), [[3, 1, 2], [1, 0.5, 1]])

  const updated = (await sent()).at(-1).release.services[1]
  assert.deepEqual(updated.variables.filter(item => item.name.startsWith('DB_')).map(item => item.name), ['DB_HOST', 'DB_DATABASE', 'DB_USER'])
  assert.match(updated.secrets.find(item => item.name === 'DB_PASSWORD').id, /\/secrets\/.+\/[0-9a-f]{32}$/, 'Packboat makes the password itself')
  assert.match(updated.secrets.find(item => item.name === 'Site__Connection').id, /\/secrets\/.+\/[0-9a-f]{32}$/)

  // An unhealthy version leaves the old one serving and says which service failed.
  await open(`azure-${broken.id}-${broken.version}`)
  // It already runs in Production, so that is the place.
  await page.getByRole('region', { name: 'Environment' }).getByText('Production', { exact: true }).waitFor()
  await field('web · API_KEY').fill('second-secret-value')
  await button('Deploy to Production').click()
  await state('Last change failed')
  await card('Production').getByText('web did not become healthy. Exit code 134.', { exact: false }).waitFor()
  await card('Production').getByText('The previous version keeps serving.', { exact: false }).waitFor()
  assert.equal((await deployed()).address, address)
  await screen('failed')
  assert.equal(await card('Production').getByRole('list', { name: 'Services' }).evaluate(list => getComputedStyle(list).display), 'grid')

  // A rollback restores the release that came before, including the secret it used.
  for (const what of ['rollback', 'remove']) assert.equal((await change(owner, what, { from: crypto.randomUUID() })).status(), 409, what)
  assert.equal((await change(outsider, 'remove')).status(), 401)
  await writeFile(health, JSON.stringify([{ service: 'web', ready: 0, restarts: {}, reason: 'Exit code 1.' }]))
  await state('Down')
  const back1 = button('Roll back to v1')
  await until(async () => /primary/.test(await back1.getAttribute('class')), 'Shortly after a deployment, going back comes first')
  await card('Production').getByText(/after v2 went live\./).waitFor()
  await screen('suspect')
  await page.setViewportSize({ width: 390, height: 844 })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Operate overflows on a phone')
  await screen('suspect-phone')
  await page.setViewportSize({ width: 1366, height: 900 })
  // Every application in the environment shares the database server, so going back doesn't help when it stops.
  await writeFile(health, JSON.stringify([{ service: 'database server', ready: 0, restarts: {}, reason: 'Somebody stopped it in Azure.' }]))
  await block(/^store Down/).waitFor()
  await block('Inspect web to store DB_HOST, which is down').waitFor()
  await card('Production').getByText('Somebody stopped it in Azure.', { exact: true }).waitFor()
  await card('Production').getByText('One database server serves every application in Production.', { exact: true }).waitFor()
  assert.match(await button('Roll back to v1').getAttribute('class'), /secondary/)
  await screen('database-down')
  await rm(health)
  await state('Last change failed')
  await back1.click()
  await page.getByText('Its files and databases stay as they are now.', { exact: false }).waitFor()
  await button('Go back to v1').click()
  await card('Production').getByText(/^Version 1 · Checked/).waitFor()
  assert.match(await button('Roll back to v2').getAttribute('class'), /secondary/)
  const back = (await sent()).at(-1)
  assert.equal(back.release.id, first.release.id)
  assert.equal(back.release.services[0].copies, 1)
  assert.equal(back.release.services[1].secrets[0].id, web.secrets[0].id)
  assert.equal((await deployed()).previous.version.version, 2)

  // Changes made in Azure stop the deployment until somebody agrees to replace them.
  const edited = await save(shop([{ name: 'FIXTURE', secret: false, value: 'edited' }]))
  const deploy = async ({ version }) => {
    const { plan } = await body(await review({ version }))
    assert.equal((await change(owner, 'deploy', { version, basedOn: plan })).status(), 202)
    assert.equal((await change(owner, 'deploy', { version, basedOn: plan })).status(), 409, 'A check is good for one deployment')
    return settled()
  }
  // Somebody else changes the application while a question is open. The question was about what ran before, so it goes away.
  await button('Remove from Azure…').click()
  await button('Remove from Azure').waitFor()
  assert.equal((await deploy(edited)).operation.status, 'Failed')
  await state('Last change failed')
  await button('Remove from Azure…').waitFor()
  assert.equal(await button('Remove from Azure').count(), 0)
  await open(`azure-${edited.id}-${edited.version}`)
  // It already runs in Production, so that is the place.
  await page.getByRole('region', { name: 'Environment' }).getByText('Production', { exact: true }).waitFor()
  await page.getByText('Somebody changed cache in Azure outside Packboat.', { exact: false }).waitFor()
  assert.ok(await button('Deploy to Production').isDisabled())
  await field('Replace those changes').check()
  await page.waitForFunction(() => ![...document.querySelectorAll('button')].find(item => item.textContent === 'Deploy to Production').disabled)
  await screen('changed')
  await button('Deploy to Production').click()
  await card('Production').getByText(new RegExp(`^Version ${edited.version} · Checked`)).waitFor()
  assert.equal((await sent()).at(-1).replace, true)

  // Without a public address the services stay inside the environment.
  await card('Production').getByRole('link', { name: 'Deploy v1', exact: true }).click()
  await choice('Public address').selectOption('')
  await page.getByText('Changes: settings, public address', { exact: true }).waitFor()
  assert.equal(await page.getByText('SITE_URL gets this address.', { exact: true }).count(), 0)
  await page.getByRole('complementary', { name: 'Deploy' }).getByText('No change', { exact: true }).waitFor()
  await button('Deploy to Production').click()
  await card('Production').getByText(/^Version 1 · Checked/).waitFor()
  assert.equal(await card('Production').getByRole('link', { name: 'Open app ↗' }).count(), 0)
  await mail.getByText('Waits until this application has a public address.', { exact: false }).waitFor()
  await until(async () => (await mailed()).startsWith('mail off'), 'Azure still tests an address that is closed')
  assert.equal((await post(owner, `${azure}/${production}/${v1.id}/mail`, { email: 'ops@example.com' })).status(), 409, 'Azure has nothing to test')
  await mail.getByRole('button', { name: 'Turn off' }).click()
  await mail.waitFor({ state: 'detached' })

  const [before] = (await read()).applications
  // The page picked the environment here. It must not move to another one when this one is empty.
  await open(`operate-${v1.id}`)
  await button('Remove from Azure…').click()
  await button('Remove from Azure').click()
  await page.waitForURL(url => url.search.includes(`operate-${v1.id}-in-${production}`))
  await page.getByText('Not running any more', { exact: true }).waitFor()
  const left = 'Removed from Production. What it kept there, such as files, databases and secrets, is still in Azure.'
  await page.getByText(left, { exact: true }).waitFor()
  await screen('removed')
  // The same, while the application still runs somewhere else.
  await intercept(owner, '/azure-applications', { applications: [{ ...before, environmentId: older, environment: 'Acceptance' }] })
  await open(`operate-${v1.id}-in-${production}`)
  await page.getByText('Not running in this environment', { exact: true }).waitFor()
  await page.getByText(left, { exact: false }).waitFor()
  await page.getByRole('link', { name: /^Acceptance · Azure/ }).waitFor()
  await screen('removed-here')
  await page.unroute('**/runtime/azure-applications')
  // Or on this computer. While Azure can't be read, that says nothing about Azure.
  await page.route('**/runtime/applications', route => route.fulfill({ json: [{ status: 'Ready', states: [],
    receipt: { application: { id: crypto.randomUUID(), revision: 1, name: 'Shop', definition: { id: v1.id, version: 1 }, members: [] } } }] }))
  await page.reload()
  await page.getByText('Not running in this environment', { exact: true }).waitFor()
  await page.getByRole('navigation', { name: 'Deployments of this application' }).getByRole('link', { name: /v1\s*Ready/ }).waitFor()
  await intercept(owner, '/azure-applications')
  await page.reload()
  await page.getByText('Status unknown', { exact: true }).waitFor()
  await page.unroute('**/runtime/azure-applications')
  await page.unroute('**/runtime/applications')
  const { secrets } = await body(await review(v1))
  assert.deepEqual(secrets, [{ service: 'web', name: 'API_KEY', saved: true, about: null }], 'The secrets survive a removal')
  console.log('An application was deployed, updated, rolled back and removed in Azure; a failed or refused change kept the old version')
}
