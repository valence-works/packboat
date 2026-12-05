import assert from 'node:assert/strict'
import { createHash, randomUUID } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

const template = 'elsa-essentials-development'
const activityType = 'Elsa.Activities.Primitives.Activities.WriteLine'
const completed = status => ['Completed', 'Finished'].includes(status)

export async function proveEssentialsDevelopment({ owner, portalUrl, docker, until, containers, volumes, directory }) {
  const org = owner.project.organizationId
  const root = portalUrl + '/api/orgs/' + org
  const berth = root + '/runtime/berth'
  const descriptor = root + '/runtime/templates/' + template
  const password = process.env.ELSA_ESSENTIALS_SMOKE_PASSWORD
  assert.ok(password, 'Set ELSA_ESSENTIALS_SMOKE_PASSWORD to the pinned upstream synthetic Development fixture value')
  const ownerRequest = owner.context.request
  const headers = { 'X-CSRF': owner.csrfToken }
  const get = async url => expect(await ownerRequest.get(url))
  const put = async (path, data, status) => expect(await ownerRequest.put(root + '/system/' + path, { data, headers }), status)
  const page = await owner.context.newPage()
  const elsa = await owner.context.browser().newContext()
  const screenshot = name => page.screenshot({path:resolve(directory, name + '.png'), animations:'disabled'})
  const navigate = (view, query = {}) => page.goto(portalUrl + '/?' + new URLSearchParams({ view, organization: org, ...query }))
  const service = randomUUID()
  const environment = randomUUID()
  const placement = randomUUID()
  const output = 'packboat-essentials-' + randomUUID()

  async function expect(response, status = 200) {
    assert.equal(response.status(), status, new URL(response.url()).pathname)
    return response.json()
  }

  async function waitForStatus(expected, readiness = null) {
    return until(async () => {
      const { run } = await get(berth)
      if (run?.status === 'Failed') throw Error('Essentials launch failed: ' + run.error)
      return run?.status === expected && (!readiness || run.readiness === readiness) ? run : null
    }, 'Essentials did not reach ' + expected + (readiness ? ' and ' + readiness : ''), 120000)
  }

  async function launch(storageState, capture) {
    const info = await get(descriptor)
    assert.equal(info.storageState, storageState)
    await navigate('marketplace', { catalog: 'applications' })
    await page.getByRole('link', { name: 'Inspect Essentials template', exact: true }).click()
    await page.getByRole('button', { name: 'Review Elsa Essentials Development deployment', exact: true }).click()
    const review = page.getByRole('region', { name: 'Application template deployment' })
    await review.getByText(manifest.artifact.digest, { exact: true }).waitFor()
    await review.getByText(info.contractDigest, { exact: true }).waitFor()
    await review.getByText(storageState, { exact: true }).waitFor()
    if (capture) {
      await review.evaluate(element => { element.scrollTop = 0 })
      await screenshot('essentials-reviewed')
    }
    const request = page.waitForRequest(r => r.url() === berth && r.method() === 'POST')
    await review.getByRole('button', { name: 'Confirm Elsa Essentials Development deployment', exact: true }).click()
    const accepted = (await request).postDataJSON()
    const binding = accepted.review.template
    assert.equal(binding.contractDigest, info.contractDigest)
    assert.equal(binding.storageState, storageState)
    assert.equal(accepted.review.digest, manifest.artifact.digest)
    const container = 'packboat-' + org.replaceAll('-', '') + '-' + '0'.repeat(32) + '-' + accepted.id.replaceAll('-', '')
    containers.unshift(container)
    if (storageState === 'New') volumes.push({name:binding.volumeName, id:binding.volumeId, org, template})
    const run = await waitForStatus('Running', 'Healthy')
    assert.equal(run.launch.id, accepted.id)
    assert.equal(run.launch.source.digest, manifest.artifact.digest)
    assert.equal(run.launch.source.sourceDigest, manifest.artifact.sourceDigest)
    assert.equal(run.launch.source.platform, 'linux/arm64')
    assert.equal(docker('inspect', '--format', '{{.ImageManifestDescriptor.Digest}}', container), manifest.artifact.digest)
    assert.equal(docker('inspect', '--format', '{{.Config.User}}', container), '1654')
    assert.equal(docker('exec', container, 'stat', '-c', '%u:%g', '/app/data'), '1654:1654')
    const endpoint = 'http://127.0.0.1:' + run.hostPort
    const ready = await expect(await elsa.request.get(endpoint + '/health/ready'))
    assert.equal(ready.status, 'ready')
    assert.deepEqual(ready.shells.map(shell => [shell.name, shell.active]), [['default', true]])
    return { run, binding, endpoint, container, readiness: { observedAt: new Date().toISOString(), ...ready } }
  }

  async function bind(fixture, revision) {
    const direct = await get(root + '/system/direct-source')
    assert.equal(direct.launch, fixture.run.launch.id)
    const bound = await put('placements/' + placement, {
      serviceId: service, environmentId: environment, projectId: null, hostedDeploymentId: null,
      localLaunchId: direct.launch, target: direct.target, expectedRevision: revision
    }, revision === 0 ? 201 : 200)
    assert.equal(bound.localLaunchId, fixture.run.launch.id)
    return { id: bound.id, revision: bound.revision, target: direct.target }
  }

  async function login(endpoint) {
    const challenge = await elsa.request.get(endpoint + '/design/activities/definitions', { maxRedirects: 0 })
    assert.ok([302, 401, 403].includes(challenge.status()))
    if (challenge.status() === 302)
      assert.equal(new URL(challenge.headers().location, endpoint).pathname, '/_elsa/identity/login')
    const result = await expect(await elsa.request.post(endpoint + '/_elsa/identity/login', { data: { username: 'admin', password } }))
    assert.equal(result.status, 'authenticated')
    return challenge.status()
  }

  async function command(fixture, action, state) {
    const response = await ownerRequest.post(berth + '/' + fixture.run.launch.id + '/' + action, { headers })
    assert.equal(response.status(), 202)
    return waitForStatus(state)
  }

  const bytes = await readFile(new URL('../src/Persistence/Templates/elsa-essentials-development-4.0.0-preview.3221.json', import.meta.url))
  const manifest = JSON.parse(bytes)
  const contractDigest = 'sha256:' + createHash('sha256').update(bytes).digest('hex')
  try {
    await page.setViewportSize({ width: 1440, height: 980 })
    const info = await get(descriptor)
    assert.deepEqual(info.contract, manifest)
    assert.equal(info.contractDigest, contractDigest)
    assert.equal(info.compatible, true, 'Essentials Development qualification requires native Linux ARM64 Docker')
    const stale = await ownerRequest.post(descriptor + '/review', {
      headers, data: { id: randomUUID(), name: 'Stale Development proof', version: info.version, contractDigest: info.digest }
    })
    assert.equal(stale.status(), 409)
    await put('services/' + service, { name: 'Elsa Essentials', expectedRevision: 0 }, 201)
    await put('environments/' + environment, { name: 'Development', expectedRevision: 0 }, 201)
    const initial = await launch('New', true)
    const firstPlacement = await bind(initial, 0)
    const unauthenticatedStatus = await login(initial.endpoint)
    const getElsa = async (fixture, path) => expect(await elsa.request.get(fixture.endpoint + path))
    const postElsa = async (path, data) => {
      const response = await elsa.request.post(initial.endpoint + path, { data })
      assert.ok(response.ok(), path + ' returned HTTP ' + response.status())
      return response.json()
    }
    const activities = await getElsa(initial, '/design/activities/definitions?' + new URLSearchParams({ search: activityType }))
    const write = activities.items.find(row => row.definition.activityTypeKey === activityType).definition
    const submitted = await postElsa('/design/workflows/definitions/submit', {
      name: output,
      state: {
        variables: [], inputs: [], outputs: [],
        rootActivity: {
          nodeId: 'write-line', activityVersionId: write.headVersionId, outputs: [],
          inputs: [{ referenceKey: 'text', value: { value: output, expressionType: 'Literal' } }]
        }
      }
    })
    const version = submitted.version.id
    const published = await postElsa('/publishing/workflows/' + version + '/publish', {})
    const executed = await postElsa('/runtime/workflows/executables/' + published.artifactId + '/execute', {
      sourceReferenceId: published.sourceReferenceId
    })
    const execution = executed.workflowExecutionId
    const instancePath = '/runtime/workflows/instances/' + execution
    const state = await until(async () => {
      const record = (await getElsa(initial, instancePath)).instance
      assert.ok(!['Faulted', 'Cancelled'].includes(record.status), 'The Write Line workflow failed')
      return completed(record.status) ? record : null
    }, 'Write Line did not complete', 30000)
    assert.equal(state.incidentCount, 0)
    assert.ok(docker('logs', initial.container).split(/\r?\n/).includes(output), 'Write Line output was absent')
    const retainedFiles = docker('exec', initial.container, 'ls', '-1', '/app/data').split('\n')
      .filter(name => ['elsa-essentials.db', 'elsa-kernel.db', 'identity.db'].includes(name))
    for (const file of ['elsa-essentials.db', 'elsa-kernel.db']) assert.ok(retainedFiles.includes(file), file + ' is absent from the retained volume')

    const berthInspector = page.getByRole('region', { name: 'Organization deployment receipt' })
    await berthInspector.getByText('HTTP probe · Healthy', { exact: true }).waitFor()
    await berthInspector.getByRole('button', { name: 'Config' }).click()
    await berthInspector.getByText(initial.binding.volumeName, { exact: true }).waitFor()
    await screenshot('essentials-running')

    await command(initial, 'stop', 'Stopped')
    await command(initial, 'remove', 'Removed')
    await elsa.clearCookies()
    const replacement = await launch('Retained', false)
    const retainedPlacement = await bind(replacement, firstPlacement.revision)
    assert.equal(replacement.binding.volumeId, initial.binding.volumeId)
    assert.equal(replacement.binding.volumeName, initial.binding.volumeName)
    assert.notEqual(replacement.run.containerId, initial.run.containerId)
    await login(replacement.endpoint)
    const retained = (await getElsa(replacement, instancePath)).instance
    assert.equal(retained.status, state.status)
    assert.equal(retained.incidentCount, 0)
    await getElsa(replacement, '/design/workflows/versions/' + version)

    const receipt = {
      status: 'passed', environment: { name: 'Development', id: environment }, service, organization: org,
      image: manifest.artifact, configuration: { template, release: manifest.version, contractDigest, ...manifest.settings },
      volume: { id: initial.binding.volumeId, name: initial.binding.volumeName, uid: 1654, retainedFiles },
      launch: { id: initial.run.launch.id, containerId: initial.run.containerId, placement: firstPlacement, readiness: initial.readiness },
      workflow: { activityVersion: write.headVersionId, version, artifactId: published.artifactId, execution, status: state.status, output, unauthenticatedStatus },
      replacement: { id: replacement.run.launch.id, containerId: replacement.run.containerId, placement: retainedPlacement, readiness: replacement.readiness,
        workflowVersionRead: version, executionRead: execution, status: retained.status }
    }
    await navigate('environments')
    await page.getByRole('link', { name: 'Open environment Development', exact: true }).click()
    const inspector = page.getByRole('complementary', { name: 'Dependency inspector' })
    await inspector.getByRole('heading', { name: 'Development', exact: true }).waitFor()
    await inspector.getByRole('link', { name: /Elsa Essentials/ }).click()
    await inspector.getByText(replacement.run.launch.id, { exact: true }).waitFor()
    await screenshot('essentials-development-placement')
    await writeFile(resolve(directory, 'essentials-development.json'), JSON.stringify(receipt, null, 2) + '\n')
    console.log('Essentials Development: signed-in review, completed Write Line, and the same workflow reopened after reviewed replacement.')
    return { receipt, endpoint: replacement.endpoint, sourceReferenceId: published.sourceReferenceId }
  } finally {
    await elsa.close()
    await page.close()
  }
}
