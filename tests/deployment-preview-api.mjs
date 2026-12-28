import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { save } from './api.mjs'

export async function checkDeploymentPreviewApi({ owner, developer, outsider, portalUrl, organizationId, environments, placements, service }) {
  const orgApi = `${portalUrl}/api/orgs/${organizationId}`
  const system = orgApi + '/system'
  const path = '/deployment-previews/http-monitor/v1'
  const headers = { 'X-CSRF': owner.csrfToken }
  const get = (actor, url) => actor.context.request.get(url)
  const put = (url, data) => owner.context.request.put(url, { data, headers })
  async function json(response, expected = 200) {
    assert.equal(response.status(), expected, await response.text())
    return response.json()
  }
  const readSystem = () => get(owner, system).then(json)
  const previewUrl = (environment, application, monitor) => {
    const query = new URLSearchParams({ environment, application })
    if (monitor !== undefined) query.set('monitor', monitor)
    return system + path + '?' + query
  }
  const preview = (url, actor = developer) => get(actor, url).then(json)
  const application = placements.find(row => row.deployment)
  const environment = environments.find(env => env.id === application.environmentId)
  const other = placements.find(row => row.environmentId !== environment.id)
  const url = previewUrl(environment.id, application.id)
  const before = await readSystem()
  const response = await get(developer, url)
  assert.equal(response.headers()['cache-control'], 'no-store')
  const proposed = await json(response)
  assert.deepEqual(await preview(url, owner), proposed)
  assert.deepEqual(await preview(url), proposed)
  assert.match(proposed.fingerprint, /^sha256:[0-9a-f]{64}$/)
  assert.equal(proposed.blueprint, 'http-monitor')
  assert.equal(proposed.version, 1)
  assert.deepEqual(proposed.environment, { id: environment.id, name: environment.name, revision: environment.revision })
  const project = before.projects.find(row => row.id === application.projectId)
  assert.deepEqual(proposed.application, { id: application.id, serviceId: service.id, name: service.name,
    projectId: project.id, projectName: project.name, revision: application.revision })
  assert.equal(proposed.monitor, null)
  assert.deepEqual(proposed.binding, { kind: 'HttpEndpoint', source: 'monitor', target: 'application' })
  assert.deepEqual(proposed.secretReferences, [])
  assert.deepEqual(proposed.steps.map(s => [s.id, s.action, s.dependsOn]), [
    ['application', 'Reuse', []], ['data', 'Create', []], ['monitor', 'Create', ['data']],
    ['binding', 'Update', ['application', 'monitor']],
  ])
  assert.match(proposed.dataPolicy, /dedicated.*storage.*retain/i)
  function checkRequirements(plan, storageResource) {
    assert.deepEqual(plan.requirements.map(({ kind, resource }) => [kind, resource]), [
      ['HttpEndpoint', 'application'], ['MonitorArtifact', 'monitor'], ['RetainedStorage', storageResource],
    ])
    for (const requirement of plan.requirements) {
      assert.deepEqual(Object.keys(requirement).sort(), ['detail', 'kind', 'resource'])
      assert.ok(requirement.detail.length > 0)
      assert.ok(plan.steps.some(step => step.id === requirement.resource))
    }
  }
  checkRequirements(proposed, 'data')
  assert.match(proposed.requirements.find(item => item.kind === 'HttpEndpoint').detail, /anonymous HTTP/)
  assert.match(proposed.requirements.find(item => item.kind === 'MonitorArtifact').detail, /digest.*compatib/i)
  for (const hidden of [application.deployment.id, application.deployment.image])
    assert.equal(JSON.stringify(proposed).includes(hidden), false)
  assert.equal((await fetch(url, { redirect: 'manual' })).status, 401)
  assert.equal((await get(outsider, url)).status(), 404)
  assert.equal((await get(outsider, url.replace(organizationId, outsider.project.organizationId))).status(), 404)
  for (const unavailable of [previewUrl(randomUUID(), application.id), previewUrl(environment.id, randomUUID()),
    previewUrl(environment.id, application.id, randomUUID()), previewUrl(environment.id, other.id),
    previewUrl(environment.id, application.id, other.id)])
    assert.equal((await get(developer, unavailable)).status(), 404)
  assert.equal((await get(developer, previewUrl(environment.id, application.id, application.id))).status(), 400)
  assert.equal((await get(developer, system + path + '?environment=' + environment.id)).status(), 400)
  const unsupported = await owner.context.request.post(url, { headers })
  assert.ok([404, 405].includes(unsupported.status()), `Unexpected preview mutation response ${unsupported.status()}`)
  assert.deepEqual(await readSystem(), before)

  // Dedicated source and placement keep fixture mutations separate from the preview reads.
  const workspace = await json(await get(owner, orgApi + '/workspace'))
  const template = workspace.projects.find(row => row.baseImageId && row.registryId)
  const resource = id => workspace.resources.find(row => row.id === id)
  const source = await save(portalUrl, owner, organizationId, '/projects', { title: 'Preview check sources', baseImage: resource(template.baseImageId).address,
    registry: resource(template.registryId).shortName, repository: 'nuplane/preview-check', settings: JSON.parse(workspace.starterSettings) })
  const serviceId = randomUUID()
  const monitorId = randomUUID()
  const monitorName = 'Preview check service'
  const servicePath = system + '/services/' + serviceId
  await json(await put(servicePath, { name: monitorName, expectedRevision: 0 }), 201)
  const placementPath = system + '/placements/' + monitorId
  const assign = { serviceId, environmentId: environment.id, projectId: source.id, hostedDeploymentId: null }
  const monitorPlacement = await json(await put(placementPath, { ...assign, expectedRevision: 0 }), 201)
  const reuse = previewUrl(environment.id, application.id, monitorId)
  const withMonitor = await readSystem()
  const existing = await preview(reuse)
  assert.deepEqual(await preview(reuse, owner), existing)
  assert.deepEqual(existing.monitor, { id: monitorId, serviceId, name: monitorName,
    projectId: source.id, projectName: source.name, revision: monitorPlacement.revision })
  assert.notEqual(existing.fingerprint, proposed.fingerprint)
  assert.deepEqual(existing.steps.map(s => [s.id, s.action, s.dependsOn]), [
    ['application', 'Reuse', []], ['monitor', 'Reuse', []], ['binding', 'Update', ['application', 'monitor']],
  ])
  checkRequirements(existing, 'monitor')
  assert.match(existing.dataPolicy, /preserve.*existing/i)
  assert.deepEqual(existing.secretReferences, [])
  assert.deepEqual(existing.binding, proposed.binding)
  assert.deepEqual(await readSystem(), withMonitor)

  const renamed = await save(portalUrl, owner, organizationId, '/projects', { name: source.shortName, title: 'Renamed preview sources' })
  const refreshed = await preview(reuse)
  assert.equal(refreshed.monitor.projectName, renamed.name)
  assert.equal(refreshed.monitor.revision, existing.monitor.revision)
  assert.notEqual(refreshed.fingerprint, existing.fingerprint)
  await save(portalUrl, owner, organizationId, '/projects', { name: source.shortName, title: source.name })
  const restored = await preview(reuse)
  assert.deepEqual(restored.monitor, existing.monitor)
  assert.notEqual(restored.fingerprint, existing.fingerprint)
  assert.equal((await preview(url)).fingerprint, proposed.fingerprint)

  const rebind = await json(await put(placementPath, { ...assign, projectId: other.projectId, expectedRevision: monitorPlacement.revision }))
  const rebound = await preview(reuse)
  assert.equal(rebound.monitor.revision, rebind.revision)
  assert.equal(rebound.monitor.projectId, other.projectId)
  assert.notEqual(rebound.fingerprint, restored.fingerprint)
  const detached = await owner.context.request.delete(placementPath + '?expectedRevision=' + rebind.revision, { headers })
  assert.equal(detached.status(), 204)
  assert.equal((await get(developer, reuse)).status(), 404)
  assert.equal((await get(developer, previewUrl(environment.id, monitorId))).status(), 404)
  console.log('Monitoring preview API passed for new and existing monitors, role-equivalent fingerprints, source changes, tenant and environment scope, retired placements and read-only review.')
}
