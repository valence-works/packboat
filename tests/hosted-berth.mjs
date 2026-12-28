import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { callApi, save } from './api.mjs'
import { proveHostedRegistration } from './hosted-registration.mjs'
import { createHostedTarget } from './hosted-target.mjs'

// Forward the real request and lose only its acknowledgement on the browser leg.
async function confirmWithoutAcknowledgement(page, api, reviewId, confirm) {
  const acknowledgement = Promise.withResolvers()
  let upstream
  const intercept = async route => {
    if (route.request().method() !== 'POST' || upstream) return route.continue()
    upstream = await route.fetch()
    await acknowledgement.promise
    await route.abort('connectionreset')
  }
  await page.route(api, intercept)
  try {
    await confirm.click()
    await page.getByText('Confirming deployment…', { exact: true }).waitFor()
    const lookupUrl = api + '?operation=' + reviewId
    const receipt = page.waitForResponse(item => item.url() === lookupUrl && item.request().method() === 'GET')
    const lost = page.waitForEvent('requestfailed', { predicate: req => req.url() === api && req.method() === 'POST' })
    acknowledgement.resolve()
    const [lookup] = await Promise.all([receipt, lost])
    assert.equal(upstream.status(), 202)
    const accepted = await upstream.json()
    assert.deepEqual(accepted, { id: reviewId })
    assert.equal(lookup.status(), 200)
    assert.ok((await lookup.json()).operations.some(op => op.id === reviewId))
    return accepted
  } finally {
    acknowledgement.resolve()
    await page.unroute(api, intercept)
  }
}

export async function proveHostedBerth(args) {
  const { owner, developer, outsider, portalUrl, baseImage, fixture, until, directory, waitStatus, localImages } = args
  const target = await createHostedTarget(args)
  const org = owner.project.organizationId
  const workspace = `${portalUrl}/api/orgs/${org}/workspace`
  const provisioning = workspace + '/registry-provisioning'
  const headers = actor => ({ 'X-CSRF': actor.csrfToken })
  const post = (actor, url, data = {}) => actor.context.request.post(url, { headers: headers(actor), data })
  async function json(response, expected = 200) {
    assert.equal(response.status(), expected, `Unexpected HTTP ${response.status()} for ${response.url()}`)
    return response.json()
  }
  const read = async url => json(await owner.context.request.get(url))
  const page = await owner.context.newPage()
  const memberPage = await developer.context.newPage()
  try {
    await fixture.configure(org, 'westus', target)
    await until(async () => (await read(provisioning)).connections.some(item => item.app === 'fixture-berth'), 'Hosted connection was not configured')
    const change = (path, data) => callApi(portalUrl, owner, path, { organization: org, method: 'post', data })
    const [connection] = (await read(provisioning)).connections
    const { id: registryId, name: registryName } = await json(await change('/azure-registries',
      { name: null, connection: connection.shortName, title: 'Hosted fixture registry', azureName: 'pbhostedregistry' }), 202)
    const registry = status => until(async () => (await read(provisioning + '?resource=' + registryId)).operations.find(op => op.status === status),
      'Hosted registry did not reach ' + status)
    await registry('ReadyToApply')
    await json(await change(`/infrastructure-changes/${registryId}/approve`), 202)
    const { resource } = await registry('Succeeded')
    const project = await save(portalUrl, owner, org, '/projects', { title: 'Hosted fixture project', baseImage: baseImage.address, registry: registryName,
      repository: 'nuplane/hosted-proof', settings: JSON.parse((await read(workspace)).starterSettings) })
    const projectApi = `${portalUrl}/api/orgs/${org}/projects/${project.id}`
    const actor = { ...owner, api: projectApi }
    const archive = await readFile(resolve(directory, 'Acme.Hello.0.1.0.nupkg'))
    const uploaded = await json(await owner.context.request.post(projectApi + '/packages', {
      headers: { ...headers(owner), 'Content-Type': 'application/octet-stream' }, data: archive,
    }))
    async function operation(path) {
      const queued = await json(await post(owner, projectApi + path), 202)
      return waitStatus(actor, queued.id, 'Succeeded')
    }
    const plan = await operation('/plans/' + uploaded.id)
    const build = await operation('/builds/' + plan.id)
    localImages.push('nuplane-local/candidate:' + build.id.replaceAll('-', ''))
    const publish = await operation('/publications/' + build.id)
    const { image, digest } = publish.result
    assert.match(digest, /^sha256:[0-9a-f]{64}$/)
    assert.equal(image, resource.address + '/nuplane/hosted-proof@' + digest)
    localImages.push(image, image.split('@')[0] + ':candidate-' + build.id.replaceAll('-', ''))
    target.allow(image)

    const api = projectApi + '/deployments'
    const cargo = portalUrl + '/?' + new URLSearchParams({ view: 'harbor-review', organization: org, project: project.id,
      facility: 'yard', publication: publish.id, digest })
    const candidates = portalUrl + '/?' + new URLSearchParams({view:'candidates',organization:org,project:project.id,operation:publish.id})
    const scope = page.getByRole('region', { name: 'Hosted deployment', exact: true })
    const observation = scope.getByRole('region', { name: 'Provider observation' })
    const details = scope.getByRole('region', { name: 'Deployment operation' })
    const snapshot = () => read(api)
    const input = { connectionId: fixture.connectionId, publicationId: publish.id, image }
    const mutating = []
    page.on('request', request => {
      if (request.method() === 'POST' && request.url() === api) mutating.push(request.url())
    })
    async function clickPost(button, path, status) {
      const [response] = await Promise.all([
        page.waitForResponse(item => item.url() === api + path && item.request().method() === 'POST'), button.click(),
      ])
      return json(response, status)
    }
    async function openReview() {
      await page.goto(candidates)
      await page.getByRole('link', { name: 'Review hosted deployment', exact: true }).click()
      const address = new URL(page.url()).searchParams
      assert.equal(address.get('publication'),publish.id)
      assert.equal(address.get('digest'),digest)
      assert.equal(await page.locator('.harbor-map').count(),0)
      const review = await clickPost(scope.getByRole('button', { name: 'Review deployment', exact: true }), '/review', 200)
      assert.equal(review.connectionId, fixture.connectionId)
      assert.equal(review.publicationId, publish.id)
      assert.equal(review.image, image)
      assert.equal(review.digest, digest)
      assert.equal(review.target.app, 'fixture-berth')
      assert.equal(review.previousRevision, target.revision)
      assert.ok(review.ticket)
      return review
    }
    const finish = (id, status) => until(async () => (await snapshot()).operations.find(item => item.id === id && item.status === status),
      'Hosted operation did not reach ' + status, 35_000)

    const before = await snapshot()
    assert.equal(before.target.app, 'fixture-berth')
    assert.equal(before.observation.revision, target.revision)
    assert.equal(before.observation.image, args.initialImage)
    assert.equal(before.observation.state, 'Serving')
    assert.deepEqual(before.operations, [])
    assert.equal((await outsider.context.request.get(api)).status(), 404)
    assert.equal((await developer.context.request.get(api)).status(), 403)
    assert.equal((await post(developer, api + '/review', input)).status(), 403)
    assert.equal((await post(outsider, api + '/review', input)).status(), 404)
    assert.equal((await post(owner, api + '/review', { ...input, image: image.split('@')[0] + ':latest' })).status(), 409)
    await memberPage.goto(cargo)
    await memberPage.getByRole('region', { name: 'Published images', exact: true }).waitFor()
    assert.equal(await memberPage.getByRole('link', { name: 'Review hosted deployment' }).count(), 0)

    await page.route(api, route => route.fulfill({ status: 503 }), { times: 1 })
    await page.goto(cargo)
    await page.getByRole('link',{name:'Review hosted deployment',exact:true}).click()
    await scope.locator('.notice').first().waitFor()
    await scope.getByRole('button',{name:'Refresh hosted target'}).click()
    await scope.getByRole('button',{name:'Review deployment',exact:true}).waitFor()
    const obsolete = await openReview()
    assert.deepEqual(target.calls, [])
    assert.deepEqual(mutating, [])
    const heldHeaders = { 'X-Packboat-Fixture-Hold': '1' }
    const ingress = target.holdRead()
    const oldResponse = target.readEndpoint(target.endpoint, heldHeaders)
    try {
      await ingress.arrived()
      await target.externalRoll()
    } finally { ingress.resume() }
    assert.deepEqual(await oldResponse, { status: 200, revision: obsolete.previousRevision, body: 'Hello from the composed profile.' })
    assert.notEqual(obsolete.previousRevision, target.revision)
    assert.equal((await post(owner, api, obsolete)).status(), 409)
    assert.deepEqual((await snapshot()).operations, [])

    const review = await openReview()
    assert.equal((await post(developer, api, review)).status(), 403)
    assert.equal((await post(outsider, api, review)).status(), 404)
    assert.equal((await owner.context.request.post(api, { data: review })).status(), 400)
    assert.equal((await post(owner, api, { ...review, image: args.initialImage })).status(), 409)
    await page.setViewportSize({ width: 1440, height: 960 })
    const confirm = scope.getByRole('button', { name: 'Confirm deployment', exact: true })
    await confirm.scrollIntoViewIfNeeded()
    await page.screenshot({ path: resolve(directory, 'hosted-berth-review.png') })
    const accepted = await confirmWithoutAcknowledgement(page, api, review.id, confirm)
    await details.getByText(accepted.id, { exact: true }).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('operation'), review.id)
    assert.deepEqual(mutating, [api])
    assert.equal((await snapshot()).operations.length, 1)
    const served = await finish(accepted.id, 'Succeeded')
    assert.equal(served.image, image)
    assert.equal(served.publicationId, publish.id)
    assert.equal(served.digest, digest)
    assert.equal(served.revision, target.revision)
    assert.equal(target.calls.length, 1)
    assert.equal(target.calls[0].operation, accepted.id)
    const observed = (await snapshot()).observation
    assert.equal(observed.state, 'Serving')
    assert.equal(observed.health, 'Healthy')
    assert.equal(observed.image, image)
    assert.equal(observed.revision, served.revision)
    assert.equal(observed.endpoint, target.endpoint)
    assert.equal(observed.drift, false)
    const response = await target.readEndpoint(observed.endpoint)
    assert.deepEqual(response, { status: 200, revision: served.revision, body: 'Hello from the Nuplane developer portal.' })

    await observation.getByText(served.revision, { exact: true }).waitFor()
    await details.getByText(accepted.id, { exact: true }).waitFor()
    const endpointLink = observation.getByRole('link', { name: 'Open hosted endpoint' })
    assert.equal(await endpointLink.getAttribute('href'), target.endpoint)
    const appLink = scope.getByRole('link', { name: 'GET /demo/hello', exact: true })
    await appLink.waitFor()
    const appUrl = await appLink.getAttribute('href')
    assert.equal(appUrl, new URL('/demo/hello', observed.endpoint).href)
    assert.deepEqual(await target.readEndpoint(appUrl), response)
    const record = page.url()
    assert.equal(new URL(record).searchParams.get('operation'), accepted.id)
    await page.screenshot({ path: resolve(directory, 'hosted-berth-serving.png') })
    await page.reload()
    await observation.getByText(served.revision, { exact: true }).waitFor()
    const blueprintResponse = projectApi + '/publications/' + publish.id + '/blueprint?deployment=' + accepted.id
    assert.deepEqual((await read(blueprintResponse)).deployment, { id: accepted.id, status: 'Succeeded', revision: served.revision })
    assert.equal((await developer.context.request.get(blueprintResponse)).status(), 403)
    assert.equal((await outsider.context.request.get(blueprintResponse)).status(), 404)
    assert.equal((await owner.context.request.get(blueprintResponse.replace(project.id, owner.project.id))).status(), 404)
    assert.equal((await owner.context.request.get(blueprintResponse.replace(publish.id, randomUUID()))).status(), 404)
    const otherBlueprint = args.initialProjectApi + '/publications/' + args.initialPublication + '/blueprint'
    assert.equal((await read(otherBlueprint)).publicationId, args.initialPublication)
    assert.equal((await owner.context.request.get(otherBlueprint + '?deployment=' + accepted.id)).status(), 404)
    const blueprintWrites = []
    const watchWrites = request => {
      if (request.url().startsWith(portalUrl + '/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()))
        blueprintWrites.push(request.url())
    }
    page.on('request', watchWrites)
    await scope.getByRole('link', { name: 'Open Blueprint' }).click()
    const trace = new URL(page.url()).searchParams
    assert.equal(trace.get('view'), 'blueprint')
    assert.equal(trace.get('operation'), publish.id)
    assert.equal(trace.get('deployment'), accepted.id)
    const receipt = page.getByRole('complementary', { name: 'Hosted deployment inspector' })
    await receipt.getByText(served.revision, { exact: true }).waitFor()
    await receipt.getByText(accepted.id, { exact: true }).waitFor()
    await receipt.getByRole('link', { name: 'Inspect hosted deployment' }).click()
    await details.getByText(accepted.id, { exact: true }).waitFor()
    page.off('request', watchWrites)
    assert.deepEqual(blueprintWrites, [])
    const legacy = new URL(cargo)
    legacy.searchParams.set('facility','hosted-berth')
    legacy.searchParams.set('operation',accepted.id)
    await page.goto(legacy.href)
    await details.getByText(accepted.id,{exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('view'),'hosted-deployment')
    const absent = new URL(record)
    const missingId = randomUUID()
    absent.searchParams.set('operation', missingId)
    await page.goto(absent.href)
    const unavailable = scope.getByText('This deployment operation is unavailable in this service.', { exact: true })
    await unavailable.waitFor()
    await page.route(api + '?operation=' + missingId, route => route.fulfill({ status: 503 }), { times: 1 })
    const refresh = scope.getByRole('button', { name: 'Refresh hosted target' })
    await refresh.click()
    await scope.getByText('Could not check the selected deployment operation. Refresh the hosted target to retry.').waitFor()
    assert.equal(await unavailable.count(), 0)
    await scope.getByRole('navigation', { name: 'Hosted deployment history' })
      .getByRole('link', { name: 'Succeeded · ' + served.revision }).waitFor()
    await refresh.click()
    await unavailable.waitFor()
    await page.goto(record)
    await details.getByText(accepted.id, { exact: true }).waitFor()
    assert.equal(target.calls.length, 1)
    assert.deepEqual(mutating, [api])
    assert.equal((await snapshot()).operations.length, 1)
    assert.equal((await json(await post(owner, api, review), 202)).id, accepted.id)

    target.setOffline(true)
    assert.equal((await snapshot()).observation.state, 'Unavailable')
    assert.ok(!(await snapshot()).observation.canReview)
    await page.reload()
    await details.getByText(accepted.id, { exact: true }).waitFor()
    assert.equal(await observation.getByRole('link', { name: 'Open hosted endpoint' }).count(), 0)
    target.setOffline(false)

    await target.externalRoll()
    assert.equal((await snapshot()).observation.drift, true)
    await openReview()
    target.rejectNext()
    const failed = await clickPost(confirm, '', 202)
    assert.ok((await finish(failed.id, 'Failed')).error)
    assert.equal(target.calls.length, 2)
    assert.equal((await snapshot()).observation.image, args.initialImage)
    await details.getByText(failed.id, { exact: true }).waitFor()
    await details.getByText('The controlled hosted target rejected the deployment.', { exact: true }).waitFor()
    await target.failRevision()
    const unhealthy = (await snapshot()).observation
    assert.equal(unhealthy.state, 'NotReady')
    assert.equal(unhealthy.canReview, true)
    assert.equal(unhealthy.endpoint, null)
    const recovery = await openReview()
    await scope.getByText('Failed revision to replace', { exact: true }).waitFor()
    await target.failRevision()
    assert.equal((await post(owner, api, recovery)).status(), 409)
    assert.equal(target.calls.length, 2)
    const finalReview = await openReview()
    assert.equal((await snapshot()).observation.drift, true)
    // Wait for the new container to be healthy before delaying the provider read.
    // The overlap spans just the worker's durable commit, inside the portal's observation timeout.
    const transition = target.holdDeployment()
    const reading = target.holdRead()
    let past, recovered
    try {
      const replacement = await clickPost(confirm, '', 202)
      await transition.arrived()
      past = owner.context.request.get(api, { headers: heldHeaders })
      await reading.arrived()
      transition.resume()
      recovered = await finish(replacement.id, 'Succeeded')
    } finally {
      transition.resume()
      reading.resume()
    }
    const old = (await json(await past)).observation
    assert.equal(old.state, 'NotReady')
    assert.equal(old.image, args.initialImage)
    assert.equal(old.revision, finalReview.previousRevision)
    assert.equal(old.drift, null)
    assert.equal(recovered.revision, target.revision)
    const fresh = (await snapshot()).observation
    assert.equal(fresh.state, 'Serving')
    assert.equal(fresh.revision, recovered.revision)
    assert.equal(fresh.drift, false)
    await scope.getByRole('link', { name: 'GET /demo/hello', exact: true }).waitFor()
    assert.equal((await target.readEndpoint(appUrl)).revision, recovered.revision)
    assert.equal(target.calls.length, 3)
    console.log('Hosted Berth: signed target review, rejected changed revision, owner-only apply, exact served digest over TLS, drift, provider error and read-only recovery passed.')
    await proveHostedRegistration({ ...args, target, project, projectApi, registryId: resource.id })
    return { project, receipt: recovered, failedId: failed.id }
  } finally {
    await page.close()
    await memberPage.close()
    await target.close()
  }
}
