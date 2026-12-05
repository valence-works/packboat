import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function proveAzureProvisioning({ actor, other, portalUrl, cloud, directory, until, run }) {
  const { page, context, csrfToken, project, api } = actor
  const scope = `/api/orgs/${project.organizationId}/workspace`
  const provisioning = `${scope}/registry-provisioning`
  const headers = { 'X-CSRF': csrfToken }
  const post = (path, data) => context.request.post(portalUrl + path, { data, headers })
  const read = async url => {
    const response = await context.request.get(url)
    assert.equal(response.status(), 200, await response.text())
    return response.json()
  }
  assert.equal((await other.context.request.get(portalUrl + provisioning)).status(), 404)
  assert.equal((await other.context.request.post(portalUrl + provisioning, { data: { connectionId: cloud.connectionId },
    headers: { 'X-CSRF': other.csrfToken } })).status(), 404)
  const request = { name: 'Customer proof ACR', registryName: cloud.registry, connectionId: cloud.connectionId }
  const create = await page.goto(`${portalUrl}/?view=registries&organization=${project.organizationId}&project=${project.id}`)
  assert.equal(create.status(), 200)
  await page.getByLabel('Display name', { exact: true }).fill(request.name)
  await page.getByLabel('Azure registry name').fill(request.registryName)
  const queuedPreview = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith(provisioning))
  await page.getByRole('button', { name: 'Preview with Pulumi' }).click()
  const previewResponse = await queuedPreview
  assert.equal(previewResponse.status(), 202, await previewResponse.text())
  const { id } = await previewResponse.json()
  assert.equal((await post(provisioning, request)).status(), 409)
  assert.equal((await context.request.post(`${portalUrl}${provisioning}/${id}/apply`)).status(), 400)
  const preview = await waitJob(portalUrl + provisioning, id, 'ReadyToApply')
  assert.ok(preview.preview.changes.Create >= 3, JSON.stringify(preview.preview))
  assert.equal(run(['az', 'acr', 'list', '--subscription', cloud.subscription, '-g', cloud.resourceGroup, '--query',
    `[?name=='${cloud.registry}'].name`, '-o', 'tsv']), '')
  await page.screenshot({ path: resolve(directory, 'acr-preview.png') })
  const queuedApply = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith(`/${id}/apply`))
  await page.getByRole('button', { name: 'Approve and create' }).click()
  const applyResponse = await queuedApply
  assert.equal(applyResponse.status(), 202, await applyResponse.text())
  assert.equal((await post(`${provisioning}/${id}/apply`)).status(), 409)
  const created = await waitJob(portalUrl + provisioning, id, 'Succeeded')
  await page.getByText('Ready to use', { exact: false }).waitFor()
  const host = `${cloud.registry}.azurecr.io`
  assert.equal(created.resource.address, host)
  assert.equal(created.resource.managed, true)
  console.log(`Azure provisioning: Pulumi preview approved and ${host} registered in ${cloud.subscription}.`)
  const acr = JSON.parse(run(['az', 'acr', 'show', '--subscription', cloud.subscription, '-g', cloud.resourceGroup, '-n', cloud.registry,
    '--query', '{host:loginServer,admin:adminUserEnabled,mode:roleAssignmentMode}', '-o', 'json']))
  assert.deepEqual(acr, { host, admin: false, mode: 'AbacRepositoryPermissions' })

  const registered = await post(`${scope}/resources`, { kind: 'BaseImage', name: 'CShells base',
    address: cloud.baseImage ?? (await read(portalUrl + scope)).suggestedBaseImage })
  assert.equal(registered.status(), 201, await registered.text())
  const baseImage = await registered.json()
  const repository = 'nuplane/hello-host'
  const setup = await context.request.put(`${portalUrl}${scope}/projects/${project.id}`, { headers, data: {
    name: project.name, revision: project.revision, baseImageId: baseImage.id, registryId: created.resource.id, repository,
    shellSettings: (await read(portalUrl + scope)).starterSettings,
  } })
  assert.equal(setup.status(), 200, await setup.text())
  const packageBytes = await readFile(resolve(directory, 'Acme.Hello.0.1.0.nupkg'))
  const upload = await context.request.post(api + '/packages', { headers: { ...headers, 'Content-Type': 'application/octet-stream' }, data: packageBytes })
  assert.equal(upload.status(), 200, await upload.text())
  const packageVersion = await upload.json()
  const plan = await buildOperation(`/plans/${packageVersion.id}`)
  const build = await buildOperation(`/builds/${plan.id}`)
  const published = await buildOperation(`/publications/${build.id}`)
  const { image, digest } = published.result
  assert.match(digest, /^sha256:[a-f0-9]{64}$/)
  assert.equal(image, `${host}/${repository}@${digest}`)
  console.log(`Azure publication: verified build ${build.id} published as ${image}.`)

  const cargo = portalUrl + '/?' + new URLSearchParams({ view: 'harbor-review', organization: project.organizationId,
    project: project.id, facility: 'yard', publication: published.id, digest })
  await page.goto(cargo)
  const deployment = await read(api + '/deployments')
  assert.equal(deployment.target.app, cloud.app)
  assert.equal((await context.request.post(api + '/deployments/review', { headers, data: {
    connectionId: cloud.connectionId, publicationId: published.id, image: `${host}/${repository}:stable`,
  } })).status(), 409)
  await page.getByRole('link', { name: 'Review hosted deployment' }).click()
  const berth = page.getByRole('region', { name:'Hosted deployment', exact:true })
  const reviewed = page.waitForResponse(item => item.url() === api + '/deployments/review' && item.request().method() === 'POST')
  await berth.getByRole('button', { name: 'Review deployment' }).click()
  const selection = await (await reviewed).json()
  assert.equal(selection.image, image)
  assert.equal(selection.publicationId, published.id)
  assert.equal(selection.target.app, cloud.app)
  await page.screenshot({ path: resolve(directory, 'deployment-review.png') })
  const deploymentQueued = page.waitForResponse(response => response.request().method() === 'POST' && response.url() === api + '/deployments')
  await berth.getByRole('button', { name: 'Confirm deployment' }).click()
  const deployedResponse = await deploymentQueued
  assert.equal(deployedResponse.status(), 202, await deployedResponse.text())
  const deployed = await waitJob(api + '/deployments', (await deployedResponse.json()).id, 'Succeeded')
  assert.equal(deployed.image, image)
  const revision = JSON.parse(run(['az', 'containerapp', 'revision', 'show', '--subscription', cloud.subscription,
    '-g', cloud.appResourceGroup, '-n', cloud.app, '--revision', deployed.revision, '--query',
    '{images:properties.template.containers[].image,health:properties.healthState,active:properties.active}', '-o', 'json']))
  assert.deepEqual(revision, { images: [image], health: 'Healthy', active: true })
  const hostName = run(['az', 'containerapp', 'show', '--subscription', cloud.subscription, '-g', cloud.appResourceGroup, '-n', cloud.app,
    '--query', 'properties.configuration.ingress.fqdn', '-o', 'tsv'])
  const endpoint = `https://${hostName}/demo/hello`
  const body = await until(async () => {
    const response = await fetch(endpoint, { signal: AbortSignal.timeout(8_000) })
    return response.ok && await response.text()
  }, 'The Azure Container App did not serve its sample route', 180_000)
  assert.equal(body, 'Hello from the Nuplane developer portal.')
  const observation = berth.getByRole('region', { name: 'Provider observation' })
  await observation.getByText(deployed.revision, { exact: true }).waitFor()
  assert.equal(await observation.getByRole('link', { name: 'Open hosted endpoint' }).getAttribute('href'), `https://${hostName}/`)
  assert.equal(await berth.getByRole('link', { name: 'GET /demo/hello', exact: true }).getAttribute('href'), endpoint)
  await page.screenshot({ path: resolve(directory, 'deployment-succeeded.png') })
  await writeFile(resolve(directory, 'azure-proof.json'), JSON.stringify({ subscription: cloud.subscription, registry: host, image,
    build: build.id, publication: published.id, deployment: deployed.id, revision: deployed.revision, endpoint, body }, null, 2))
  console.log(`Azure deployment: ${deployed.revision} is active and healthy with ${digest}. ${endpoint} returned HTTP 200.`)

  async function waitJob(url, jobId, expected) {
    const found = await until(async () => {
      const state = await read(url)
      return state.operations.find(item => item.id === jobId && [expected, 'Failed'].includes(item.status))
    }, `Cloud operation ${jobId} did not reach ${expected}`, 840_000)
    assert.equal(found.status, expected, JSON.stringify(found))
    return found
  }

  async function buildOperation(path) {
    const queued = await context.request.post(api + path, { headers })
    assert.equal(queued.status(), 202, await queued.text())
    const op = await queued.json()
    const complete = await until(async () => {
      const value = await read(`${api}/operations/${op.id}`)
      return ['Succeeded', 'Failed'].includes(value.status) && value
    }, `${path} did not complete`, 600_000)
    assert.equal(complete.status, 'Succeeded', JSON.stringify(complete))
    return complete
  }
}
