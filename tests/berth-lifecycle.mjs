import { publishRegistryFixture } from './registry-image.mjs'
import { freePort } from './free-port.mjs'
import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { mkdir, mkdtemp, readFile, utimes, writeFile } from 'node:fs/promises'
import { createServer as createHttpServer, request as upstreamRequest } from 'node:http'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('..', import.meta.url))
const output = resolve(root, '.artifacts/tests')
await mkdir(output, { recursive: true })
const artifacts = await mkdtemp(resolve(output, 'berth-'))
const org = randomUUID()
const project = randomUUID()
const launch = { id: randomUUID(), publicationId: randomUUID(), containerPort: 5000, appPath: '/v2/' }
const key = randomBytes(24).toString('hex')
const compact = value => value.replaceAll('-', '')
const name = `packboat-${compact(org)}-${compact(project)}-${compact(launch.id)}`
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim()
const origin = `http://127.0.0.1:${await freePort()}`
const berth = `${origin}/berths/${org}/${project}`
const assemblies = resolve(root, 'src/Runner/bin/Debug/net10.0')
let registry
let destination
let runner
let instance
let unrelated
let externalTag
const externalLaunchId = randomUUID()
const externalSlot = '00000000-0000-0000-0000-000000000000'
const privateLaunchId = randomUUID()
const privateName = `packboat-${compact(org)}-${compact(externalSlot)}-${compact(privateLaunchId)}`
let privateProxy
let privateImage
const externalName = `packboat-${compact(org)}-${compact(externalSlot)}-${compact(externalLaunchId)}`

async function until(read, description) {
  const end = Date.now() + 30000
  while (Date.now() < end) {
    if (await read()) return
    await delay(100)
  }
  throw Error('Timed out waiting for ' + description)
}

async function startRunner(host, sourceRegistry = destination) {
  const env = { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: origin,
    Runner__Token: key, Runner__Registry: sourceRegistry, Portal__Artifacts: artifacts,
    Logging__LogLevel__Default: 'Warning' }
  if (host) {
    delete env.DOCKER_CONTEXT
    env.DOCKER_HOST = host
  }
  runner = spawn('dotnet', [resolve(assemblies, 'Nuplane.Portal.Runner.dll')], { cwd: assemblies, env, stdio: 'ignore' })
  await until(() => fetch(origin + '/health').then(r => r.ok, () => false), 'local runner')
}

async function stopRunner() {
  if (!runner || runner.exitCode !== null || runner.signalCode !== null) return
  const exit = once(runner, 'exit')
  runner.kill('SIGTERM')
  await exit
}

async function send(path, method = 'GET', body) {
  return fetch(berth + path, { method, headers: { Authorization: 'Bearer ' + key, 'Content-Type': 'application/json' },
    body: body && JSON.stringify(body) })
}

const runnerHeaders = { Authorization: 'Bearer ' + key }
async function retained(path = '', base = berth) {
  const response = await fetch(base + '/launches' + path, { headers: runnerHeaders })
  const text = await response.text()
  assert.equal(response.status, 200, text)
  return JSON.parse(text)
}

async function checkHistoryLimit(image) {
  // Seed the existing disk format in another project, without executing 24 containers.
  const historyProject = randomUUID()
  const scope = `${origin}/berths/${org}/${historyProject}`
  const directory = resolve(artifacts, compact(org), compact(historyProject))
  const archives = resolve(directory, 'berth-history')
  await mkdir(archives, { recursive: true })
  const ids = []
  for (let i = 0; i < 23; i++) {
    const id = randomUUID()
    ids.push(id)
    const file = resolve(archives, compact(id) + '.json')
    await writeFile(file, JSON.stringify({ launch: { ...launch, id, appPath: '/archive/' + i }, image, status: 'Failed', error: 'Attempt ' + i }))
    // Legacy archives have no timestamp field. Their mtimes set a unique recency order.
    const time = new Date(Date.UTC(2020, 0, 1, 0, i))
    await utimes(file, time, time)
  }
  // The latest pointer wins even when its mtime predates the archives.
  const currentFile = resolve(directory, 'berth.json')
  await writeFile(currentFile, JSON.stringify({ launch, image, status: 'Stopped' }))
  const olderTime = new Date(Date.UTC(2019, 0, 1))
  await utimes(currentFile, olderTime, olderTime)
  assert.equal((await retained('/' + launch.id, scope)).run.status, 'Stopped')
  const records = await retained('', scope)
  assert.deepEqual(records.map(record => record.run.launch.id), [launch.id, ...ids.slice(-19).reverse()])
  assert.equal(records[0].isLatest, true)
  assert.ok(records.slice(1).every(record => record.isLatest === false))
  const oldest = await retained('/' + ids[0], scope)
  assert.equal(oldest.isLatest, false)
  assert.equal(oldest.run.launch.appPath, '/archive/0')
  assert.equal(oldest.run.error, 'Attempt 0')
}

async function observe(status) {
  let current
  await until(async () => {
    const response = await send('')
    assert.equal(response.status, 200)
    current = (await response.json()).run
    return current?.status === status
  }, status)
  return current
}

const route = '/' + launch.id
try {
  registry = docker('run', '-d', '-p', '127.0.0.1::5000', 'registry:2')
  destination = docker('port', registry, '5000/tcp')
  await until(() => fetch('http://' + destination + '/v2/').then(r => r.ok, () => false), 'test registry')
  const tag = destination + '/fixture:local'
  await publishRegistryFixture(docker, registry, tag, artifacts)
  const manifest = 'http://' + destination + '/v2/fixture/manifests/'
  const headers = { Accept: 'application/vnd.docker.distribution.manifest.v2+json, application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json' }
  const digest = (await fetch(manifest + 'local', { headers })).headers.get('docker-content-digest')
  assert.match(digest, /^sha256:[0-9a-f]{64}$/)
  const image = destination + '/fixture@' + digest

  await startRunner()
  assert.equal((await fetch(berth)).status, 401)
  const journal = resolve(artifacts, compact(org), compact(project), 'berth.json')
  assert.deepEqual(await retained(), [])
  assert.equal((await send('/launches' + route)).status, 404)
  await assert.rejects(readFile(journal), { code: 'ENOENT' })
  const absent = { launch: { id: randomUUID(), publicationId: randomUUID(), containerPort: 5123, appPath: '/failed-pull' },
    image: destination + '/fixture@sha256:' + '0'.repeat(64) }
  assert.equal((await send('', 'POST', absent)).status, 202)
  const failure = await observe('Failed')
  assert.equal(failure.containerId, null)
  assert.equal(failure.image, absent.image)
  assert.deepEqual(failure.launch, absent.launch)
  assert.match(failure.error, /pull/)
  assert.equal((await send('/' + absent.launch.id + '/logs')).status, 404)

  for (const path of ['/launches', '/launches/' + absent.launch.id]) {
    assert.equal((await fetch(berth + path)).status, 401)
    assert.equal((await fetch(berth + path, { headers: { Authorization: 'Bearer invalid' } })).status, 401)
  }
  assert.deepEqual(await retained('/' + absent.launch.id), { isLatest: true, run: failure })

  // A non-Packboat container occupying the generated name must never be adopted or removed.
  const collision = { ...launch, id: randomUUID(), containerPort: 5001, appPath: '/failed-create' }
  const collisionName = `packboat-${compact(org)}-${compact(project)}-${compact(collision.id)}`
  unrelated = docker('create', '--name', collisionName, image)
  assert.equal((await send('', 'POST', { launch: collision, image })).status, 202)
  const rejected = await observe('Failed')
  assert.match(rejected.error, /create/)
  assert.equal(rejected.containerId, null)
  assert.equal((await send('/' + collision.id + '/remove', 'POST')).status, 409)
  assert.equal(docker('inspect', '--format', '{{.State.Status}}', unrelated), 'created')

  // Both retries use the reviewed key; Docker creates only one named instance.
  const body = { launch, image }
  const accepted = await Promise.all([send('', 'POST', body), send('', 'POST', body)])
  assert.deepEqual(accepted.map(r => r.status), [202, 202])
  assert.equal((await accepted[0].json()).launch.id, launch.id)
  const running = await observe('Running')
  instance = running.containerId
  assert.equal(instance, docker('inspect', '--format', '{{.Id}}', name))
  const started = docker('inspect', '--format', '{{.State.StartedAt}}', instance)
  assert.equal(running.health, null)
  const endpoint = `http://127.0.0.1:${running.hostPort}/v2/`
  await until(() => fetch(endpoint).then(r => r.ok, () => false), 'digest-pinned HTTP service')
  assert.match((await (await send(route + '/logs')).json()).text, /listening/i)
  assert.equal((await send('', 'POST', { ...body, launch: { ...launch, appPath: '/changed' } })).status, 409)
  assert.equal((await send(route + '/remove', 'POST')).status, 409)
  const archive = [{ isLatest: false, run: rejected }, { isLatest: false, run: failure }]
  const current = { isLatest: true, run: running }
  assert.deepEqual(await retained(), [current, ...archive])
  assert.deepEqual(await retained(route), current)
  assert.deepEqual(await retained('/' + collision.id), archive[0])
  assert.deepEqual(await retained('/' + absent.launch.id), archive[1])
  for (const foreign of [`${origin}/berths/${randomUUID()}/${project}`, `${origin}/berths/${org}/${randomUUID()}`]) {
    assert.deepEqual(await retained('', foreign), [])
    assert.equal((await fetch(foreign + '/launches/' + absent.launch.id, { headers: runnerHeaders })).status, 404)
  }
  assert.equal((await send('', 'POST', absent)).status, 409)
  assert.equal(docker('inspect', '--format', '{{.State.StartedAt}}', instance), started)

  await stopRunner()
  // A pre-upgrade journal can say Starting while Docker already runs the container.
  const legacy = { launch, image, status: 'Starting' }
  await writeFile(journal, JSON.stringify(legacy))
  await startRunner('unix://' + resolve(artifacts, 'unavailable.sock'))
  assert.equal((await send('')).status, 503)
  const freshBerth = `${origin}/berths/${org}/${randomUUID()}`
  assert.equal((await fetch(freshBerth, { headers: { Authorization: 'Bearer ' + key } })).status, 503)
  assert.equal((await send('', 'POST', body)).status, 503)
  assert.deepEqual(await retained('', freshBerth), [])
  const persisted = await retained(route)
  assert.equal(persisted.isLatest, true)
  assert.equal(persisted.run.status, 'Starting')
  assert.equal(persisted.run.image, image)
  assert.deepEqual(persisted.run.launch, launch)
  assert.equal(persisted.run.containerId, null)
  assert.deepEqual(await retained(), [persisted, ...archive])
  assert.deepEqual(await retained('/' + absent.launch.id), archive[1])
  assert.equal(await readFile(journal, 'utf8'), JSON.stringify(legacy))
  await checkHistoryLimit(image)

  await stopRunner()
  await startRunner()
  // Even when Docker is available, a journal GET returns the stored observation. Only
  // the live Berth GET should reconcile this legacy Starting record against the daemon.
  assert.deepEqual(await retained(route), persisted)
  assert.equal(await readFile(journal, 'utf8'), JSON.stringify(legacy))
  assert.equal(docker('inspect', '--format', '{{.State.StartedAt}}', instance), started)
  assert.equal((await observe('Running')).containerId, instance)
  assert.equal((await send(route + '/stop', 'POST')).status, 202)
  assert.equal((await observe('Stopped')).containerId, instance)
  assert.equal(docker('inspect', '--format', '{{.State.Status}}', instance), 'exited')
  assert.equal((await send('', 'POST', { ...body, launch: { ...launch, id: randomUUID() } })).status, 409)
  assert.equal((await send(route + '/restart', 'POST')).status, 202)
  assert.equal((await observe('Running')).containerId, instance)
  docker('kill', instance)
  assert.equal((await observe('Exited')).exitCode, 137)
  assert.equal((await send(route + '/remove', 'POST')).status, 202)
  const removed = await observe('Removed')
  assert.equal(removed.containerId, null)
  assert.equal(docker('ps', '-aq', '--filter', 'id=' + instance), '')
  assert.deepEqual(await retained(), [{ isLatest: true, run: removed }, ...archive])
  assert.deepEqual(await retained('/' + absent.launch.id), archive[1])
  assert.equal((await (await send('', 'POST', body)).json()).status, 'Removed')
  assert.equal((await send('', 'POST', absent)).status, 409)
  assert.equal((await fetch(manifest + digest, { headers, method: 'HEAD' })).status, 200)
  // The org placement runs a known registry binary independently of the project and with no HTTP binding.
  const scope = `${origin}/berths/${org}/${externalSlot}`
  const repository = `packboat/external/${compact(org)}/registry`
  externalTag = `${destination}/${repository}:fixture`
  docker('tag', tag, externalTag)
  docker('push', externalTag)
  const sourceDigest = (await fetch(`http://${destination}/v2/${repository}/manifests/fixture`, { headers })).headers.get('docker-content-digest')
  const platform = (await (await fetch(scope + '/platform', { headers: runnerHeaders })).json()).platform
  const source = { sourceId: 'local', registry: destination, repository, image: `${destination}/${repository}`, reference: 'fixture', sourceDigest, digest: sourceDigest, platform, verification: 'Unknown' }
  const external = { launch: { id: externalLaunchId, name: 'External registry', source, publicationId: null, appPath: null, containerPort: null }, image: `${source.image}@${sourceDigest}` }
  const sendExternal = (path, body, base = scope) => fetch(base + path, { method: 'POST', headers: { ...runnerHeaders, 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) })
  assert.equal((await sendExternal('', external, berth)).status, 400)
  assert.equal((await sendExternal('', body)).status, 400)
  assert.equal((await sendExternal('', external, `${origin}/berths/${randomUUID()}/${externalSlot}`)).status, 400)
  assert.equal((await sendExternal('', { ...external, launch: { ...external.launch, source: { ...source, verification: 'Verified' } } })).status, 400)
  assert.equal((await sendExternal('', { ...external, image: image })).status, 400)
  const confirmed = await sendExternal('', external)
  assert.equal(confirmed.status, 202, await confirmed.text())
  async function externalState(phase) {
    let run
    await until(async () => { run = (await (await fetch(scope, { headers: runnerHeaders })).json()).run; return run?.status === phase }, phase)
    return run
  }
  const launched = await externalState('Running')
  assert.equal(launched.launch.source.digest, sourceDigest)
  assert.equal(launched.launch.publicationId, null)
  assert.equal(launched.hostPort, null)
  assert.equal(launched.health, null)
  assert.equal(docker('port', externalName), '')
  assert.equal((await (await sendExternal('', external)).json()).containerId, launched.containerId)
  assert.equal((await sendExternal('', { ...external, launch: { ...external.launch, name: 'Different reviewed input' } })).status, 409)
  assert.equal((await sendExternal('/' + externalLaunchId + '/stop')).status, 202)
  assert.equal((await externalState('Stopped')).containerId, launched.containerId)
  assert.equal((await sendExternal('/' + externalLaunchId + '/remove')).status, 202)
  await externalState('Removed')
  const record = await retained('/' + externalLaunchId, scope)
  assert.equal(record.run.launch.name, 'External registry')
  assert.deepEqual(record.run.launch.source, source)
  assert.equal((await retained(route)).run.status, 'Removed')
  const missingDigest = 'sha256:' + '6'.repeat(64)
  const unavailable = { launch: { ...external.launch, id: randomUUID(), source: { ...source, digest: missingDigest, sourceDigest: missingDigest } }, image: `${source.image}@${missingDigest}` }
  assert.equal((await sendExternal('', unavailable)).status, 202)
  const missing = await externalState('Failed')
  assert.equal(missing.image, unavailable.image)
  assert.equal(missing.containerId, null)
  assert.ok(missing.error)
  assert.equal((await retained('/' + externalLaunchId, scope)).isLatest, false)
  assert.equal((await sendExternal('', external)).status, 409)
  // The protected Distribution frontend accepts exactly one disposable repository token.
  // Its upstream is the same known local fixture. No workstation credentials are involved.
  await stopRunner()
  const pullToken = randomBytes(32).toString('hex')
  let protectedRequests = 0
  const releasePull = Promise.withResolvers()
  privateProxy = createHttpServer(async (request, response) => {
    if (!['GET', 'HEAD'].includes(request.method)) { response.writeHead(405).end(); return }
    if (request.url === '/token' || request.headers.authorization !== 'Bearer ' + pullToken) {
      response.writeHead(401, { 'WWW-Authenticate': `Bearer realm="http://127.0.0.1:${privateProxy.address().port}/token",service="test-registry"` }).end(); return
    }
    if (request.url !== '/v2/' && !request.url.startsWith(`/v2/${repository}/`)) { response.writeHead(403).end(); return }
    protectedRequests++
    await releasePull.promise
    const upstream = upstreamRequest(`http://${destination}` + request.url, { method: request.method,
      headers: { Accept: request.headers.accept || '*/*' } }, reply => { response.writeHead(reply.statusCode, reply.headers); reply.pipe(response) })
    upstream.on('error', () => response.destroy()); upstream.end()
  })
  privateProxy.listen(0, '127.0.0.1'); await once(privateProxy, 'listening')
  const privateHost = '127.0.0.1:' + privateProxy.address().port
  await startRunner(undefined, privateHost)
  const privateSource = { ...source, registry: privateHost, image: privateHost + '/' + repository }
  privateImage = `${privateSource.image}@${sourceDigest}`
  const privateBody = { launch: { ...external.launch, id: privateLaunchId, source: privateSource }, image: privateImage, pullToken }
  assert.equal((await sendExternal('', { ...privateBody, launch: { ...privateBody.launch, id: randomUUID() }, pullToken: 'invalid' })).status, 202)
  assert.equal((await externalState('Failed')).containerId, null)
  assert.equal(protectedRequests, 0)
  assert.equal((await sendExternal('', privateBody)).status, 202)
  const protectedRoute = '/' + privateLaunchId
  try {
    await until(() => protectedRequests > 0, 'authorized registry pull')
    assert.equal((await retained(protectedRoute, scope)).run.status, 'Pulling')
    assert.equal((await sendExternal(protectedRoute + '/stop')).status, 409)
  } finally { releasePull.resolve() }

  // Stop immediately when a cold journal read first reports completion, without a live
  // GET to reconcile Docker or a retry that would hide a premature Running observation.
  let protectedRun
  await until(async () => {
    protectedRun = (await retained(protectedRoute, scope)).run
    return protectedRun.status === 'Running'
  }, 'completed protected launch')
  const stop = await sendExternal(protectedRoute + '/stop')
  if (stop.status !== 202) {
    const { run } = await (await fetch(scope, { headers: runnerHeaders })).json()
    const state = docker('inspect', '--format', '{{.State.Status}} exit={{.State.ExitCode}} oom={{.State.OOMKilled}}', privateName)
    assert.fail(`Stop after journal Running returned HTTP ${stop.status}. Live Berth: ${run?.status}. Docker: ${state}.`)
  }
  assert.equal(protectedRun.image, privateBody.image)
  assert.equal(JSON.stringify(await retained('', scope)).includes(pullToken), false)
  await externalState('Stopped')
  assert.equal((await sendExternal('/' + privateLaunchId + '/remove')).status, 202)
  await externalState('Removed')
  console.log('Private Docker pull passed: invalid token rejected, scoped token delivered to registry, credentials absent from durable records.')
  console.log('External Docker passed: trusted organization namespace, identical retained instance, no endpoint, recorded provenance, replay and scope isolation.')
  console.log('Read-only recovery passed: exact scoped records, newest-first bounded legacy history, archived replay rejection, and unchanged observations through offline/online restarts.')
  console.log('Real Docker passed: exact digest, failed pull, concurrent replay, HTTP endpoint, logs, offline and legacy journal recovery, retained stop, same-instance restart, external exit, explicit removal and retained registry image.')
} finally {
  await stopRunner()
  // Only test-created targets are removed. A registry fixture declares an anonymous data volume.
  if (!instance) instance = docker('ps', '-aq', '--filter', `name=^${name}$`)
  if (instance && docker('ps', '-aq', '--filter', 'id=' + instance)) docker('rm', '-fv', instance)
  if (privateProxy) { privateProxy.closeAllConnections(); await new Promise(resolve => privateProxy.close(resolve)) }
  const protectedId = docker('ps', '-aq', '--filter', `name=^${privateName}$`)
  if (protectedId) docker('rm', '-fv', protectedId)
  if (privateImage && docker('image', 'ls', '-q', privateImage)) docker('image', 'rm', privateImage)
  const externalId = docker('ps', '-aq', '--filter', `name=^${externalName}$`)
  if (externalId) docker('rm', '-fv', externalId)
  if (externalTag && docker('image', 'ls', '-q', externalTag)) docker('image', 'rm', externalTag)
  if (unrelated) docker('rm', '-fv', unrelated)
  if (destination) {
    const tag = destination + '/fixture:local'
    if (docker('image', 'ls', '-q', tag)) docker('image', 'rm', tag)
  }
  if (registry) docker('rm', '-fv', registry)
}
