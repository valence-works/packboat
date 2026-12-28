import { completeOrchardSetup } from './orchard-setup.mjs'
import { freePort } from './free-port.mjs'
import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'

const org = randomUUID()
const slot = '00000000-0000-0000-0000-000000000000'
const id = randomUUID()
const compact = value => value.replaceAll('-', '')
const volumeName = 'packboat-' + compact(org) + '-orchard-data'
const binding = { id: 'orchard-core', version: '3.0.1', volumeName, volumeId: id, mountPath: '/app/App_Data', storageState: 'New',
  database: 'SQLite', databasePath: '/app/App_Data/Sites/Default/OrchardCore.db', recipe: 'Blog', readinessPath: '/health/live' }
const artifact = { sourceId: 'orchard-core', registry: 'docker.io', repository: 'orchardproject/orchardcore-cms-linux', reference: '3.0.1',
  sourceDigest: 'sha256:2085462dbeb1f77dc7e4425f3ed711c1328395ee1cde1ef32fc71ce7ed2931cf',
  digest: 'sha256:e07ef83b08db727bcfb024b9ed5a1f3650c0146835498a29206fa5a0c89756d2', platform: 'linux/amd64', verification: 'Unknown' }
const image = artifact.registry + '/' + artifact.repository + '@' + artifact.digest
const review = (template = binding) => ({ launch: { id: randomUUID(), containerPort: 80, appPath: '/', name: 'Orchard proof',
  source: { ...artifact, template } }, image })
const siteName = 'Packboat ' + org
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim()
const artifacts = await mkdtemp(join(tmpdir(), 'packboat-orchard-'))
const key = randomBytes(32).toString('hex')
const origin = `http://127.0.0.1:${await freePort()}`
const berth = origin + '/berths/' + org + '/' + slot
const assemblies = fileURLToPath(new URL('../src/Runner/bin/Debug/net10.0/', import.meta.url))
const fixtureRuns = []
let runner

async function until(description, read, timeout = 120000) {
  const end = Date.now() + timeout
  do {
    const value = await read()
    if (value) return value
    await delay(350)
  } while (Date.now() < end)
  throw Error('Timed out waiting for ' + description)
}

async function startRunner() {
  runner = spawn('dotnet', [join(assemblies, 'Nuplane.Portal.Runner.dll')], {
    cwd: assemblies, stdio: 'inherit',
    env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: origin, Runner__Token: key,
      Runner__Registry: '127.0.0.1:5318', Portal__Artifacts: artifacts, Logging__LogLevel__Default: 'Warning' },
  })
  await until('isolated local runner', () => fetch(origin + '/health').then(r => r.ok, () => false), 15000)
}

async function stopRunner() {
  if (!runner || runner.exitCode !== null || runner.signalCode !== null) return
  const exit = once(runner, 'exit')
  runner.kill('SIGTERM')
  await exit
}

async function send(path, method = 'GET', body, base = berth) {
  return fetch(base + path, { method, headers: { Authorization: 'Bearer ' + key, 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body) })
}

async function target() {
  const response = await send('/templates/orchard-core')
  assert.equal(response.status, 200)
  return response.json()
}

async function runState(expected, readiness) {
  return until(expected + (readiness ? ' and ready' : ''), async () => {
    const response = await send('')
    assert.equal(response.status, 200)
    const { run } = await response.json()
    if (run?.status === 'Failed') throw Error(run.error || 'Launch failed')
    return run?.status === expected && (!readiness || run.readiness === readiness) ? run : null
  })
}

async function command(launch, name, status) {
  const response = await send('/' + launch.id + '/' + name, 'POST')
  assert.equal(response.status, 202)
  return runState(status)
}

async function confirm(request) {
  fixtureRuns.push(request.launch.id)
  assert.equal((await send('', 'POST', request)).status, 202)
  return runState('Running')
}

async function home(endpoint) {
  return until('HTTP endpoint', async () => {
    try {
      const response = await fetch(endpoint)
      return response.ok ? response.text() : null
    } catch { return null }
  })
}

async function setup(endpoint) {
  await home(endpoint)
  await completeOrchardSetup(endpoint, siteName)
  await until('persisted Blog title', async () => (await home(endpoint)).includes('<title>Blog - ' + siteName))
}

const url = run => 'http://127.0.0.1:' + run.hostPort + '/'
function verifyMount(run) {
  const [info] = JSON.parse(docker('inspect', run.containerId))
  assert.equal(info.Config.Image, image)
  assert.equal(info.Mounts.length, 1)
  assert.deepEqual([info.Mounts[0].Type, info.Mounts[0].Name, info.Mounts[0].Destination], ['volume', volumeName, binding.mountPath])
  assert.equal(info.HostConfig.PortBindings['80/tcp'][0].HostIp, '127.0.0.1')
  assert.deepEqual(info.HostConfig.CapDrop, ['ALL'])
  assert.ok(info.HostConfig.SecurityOpt.includes('no-new-privileges'))
}

function ownedVolume() {
  if (!docker('volume', 'ls', '-q', '--filter', 'name=' + volumeName).split('\n').includes(volumeName)) return false
  const [volume] = JSON.parse(docker('volume', 'inspect', volumeName))
  assert.equal(volume.Labels['io.packboat.organization'], org)
  assert.equal(volume.Labels['io.packboat.volume'], id)
  assert.equal(volume.Labels['io.packboat.template'], binding.id)
  return true
}

async function nativeLifecycle(contractDigest) {
  const first = review()
  const running = await confirm(first)
  verifyMount(running)
  assert.equal(running.readiness, 'Unknown')
  assert.equal(running.health, null)
  assert.equal((await target()).storage.state, 'Retained')
  assert.equal((await send('', 'POST', first)).status, 202)
  const endpoint = url(running)
  await home(endpoint)
  assert.equal((await fetch(endpoint + 'health/live')).status, 404)
  await setup(endpoint)
  assert.equal((await runState('Running', 'Healthy')).health, null)
  docker('exec', running.containerId, 'test', '-s', binding.databasePath)
  const log = await (await send('/' + first.launch.id + '/logs')).json()
  assert.ok(log.text.length > 0)

  const stopped = await command(first.launch, 'stop', 'Stopped')
  assert.equal(stopped.readiness, undefined)
  assert.equal(stopped.hostPort, null)
  await command(first.launch, 'restart', 'Running')
  assert.equal((await runState('Running', 'Healthy')).containerId, running.containerId)
  await command(first.launch, 'stop', 'Stopped')
  await command(first.launch, 'remove', 'Removed')
  assert.ok(ownedVolume())
  await stopRunner()
  await startRunner()
  assert.deepEqual((await target()).storage, { state: 'Retained', volumeId: id })
  assert.equal((await send('', 'POST', review())).status, 409, 'A stale New review cannot adopt retained storage')
  assert.equal((await send('', 'POST', review({ ...binding, storageState: 'Retained', volumeId: randomUUID() }))).status, 409)
  const second = review({ ...binding, storageState: 'Retained', schemaVersion: 1, contractDigest })
  const replacement = await confirm(second)
  assert.notEqual(replacement.containerId, running.containerId)
  verifyMount(replacement)
  await runState('Running', 'Healthy')
  assert.ok((await home(url(replacement))).includes('<title>Blog - ' + siteName))
  docker('exec', replacement.containerId, 'test', '-s', binding.databasePath)
  const history = await (await send('/launches')).json()
  assert.deepEqual(history.map(entry => entry.run.launch.source.template.storageState), ['Retained', 'New'])
  assert.deepEqual(history.map(entry => entry.run.launch.source.template.contractDigest), [contractDigest, undefined])
  await command(second.launch, 'stop', 'Stopped')
  await command(second.launch, 'remove', 'Removed')
  assert.ok(ownedVolume())
  docker('volume', 'rm', volumeName)
  assert.deepEqual((await target()).storage, { state: 'Missing', volumeId: id })
  assert.equal((await send('', 'POST', review(second.launch.source.template))).status, 409)
  assert.equal((await send('', 'POST', review())).status, 409)
  assert.equal(ownedVolume(), false)
}

// This optional upstream-only check exercises the vendor image on an ARM workstation.
// The runner's actual platform gate is exercised separately, before this fixture runs.
async function upstreamEmulation() {
  assert.ok(!ownedVolume())
  docker('volume', 'create', '--label', 'io.packboat.organization=' + org, '--label', 'io.packboat.volume=' + id,
    '--label', 'io.packboat.template=' + binding.id, volumeName)
  function create() {
    const launch = randomUUID()
    fixtureRuns.push(launch)
    const name = 'packboat-' + compact(org) + '-' + compact(slot) + '-' + compact(launch)
    const container = docker('run', '-d', '--platform', artifact.platform, '--name', name, '--label', 'io.packboat.launch=' + launch,
      '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '-p', '127.0.0.1::80',
      '--mount', 'type=volume,source=' + volumeName + ',target=' + binding.mountPath + ',volume-nocopy',
      '-e', 'HOME=' + binding.mountPath, '-e', 'OrchardCore__Default__DatabaseProvider=Sqlite', '-e', 'OrchardCore__Default__RecipeName=Blog',
      '-e', 'OrchardCore__Default__Features__0=OrchardCore.HealthChecks', image)
    return { containerId: container, endpoint: 'http://' + docker('port', container, '80/tcp') + '/' }
  }
  const first = create()
  verifyMount(first)
  await home(first.endpoint)
  assert.equal((await fetch(first.endpoint + 'health/live')).status, 404)
  await setup(first.endpoint)
  async function checkSite({ endpoint, containerId }) {
    assert.ok((await home(endpoint)).includes('<title>Blog - ' + siteName))
    const health = await fetch(endpoint + 'health/live')
    assert.equal(health.status, 200)
    assert.equal(await health.text(), 'Healthy')
    docker('exec', containerId, 'test', '-s', binding.databasePath)
  }
  await checkSite(first)
  docker('stop', first.containerId)
  docker('rm', first.containerId)
  const second = create()
  assert.notEqual(first.containerId, second.containerId)
  await checkSite(second)
  console.log('PASS upstream-only AMD64 emulation: setup, SQLite, health and retained Blog in replacement container')
}

try {
  await startRunner()
  const template = await target()
  assert.deepEqual(template.storage, { state: 'New', volumeId: null })
  assert.match(template.contractDigest, /^sha256:[0-9a-f]{64}$/)
  assert.equal((await send('/templates/missing')).status, 404)
  assert.equal((await fetch(berth + '/templates/orchard-core')).status, 401)
  const other = origin + '/berths/' + randomUUID() + '/' + slot
  assert.equal((await send('', 'POST', review(), other)).status, 400)
  for (const change of [{ volumeName: 'unexpected-volume' }, { mountPath: '/tmp' }, { recipe: 'Agency' }, { database: 'PostgreSQL' },
    { schemaVersion: 2, contractDigest: template.contractDigest }, { schemaVersion: 1, contractDigest: artifact.digest },
    { schemaVersion: 1 }, { contractDigest: template.contractDigest }])
    assert.equal((await send('', 'POST', review({ ...binding, ...change }))).status, 400)
  const changedImage = review()
  changedImage.launch.source.reference = 'latest'
  assert.equal((await send('', 'POST', changedImage)).status, 400)
  assert.equal((await (await send('')).json()).run, null)
  assert.equal(ownedVolume(), false)

  const scopedDirectory = join(artifacts, compact(org), compact(slot))
  const marker = join(scopedDirectory, 'orchard-storage.json')
  await mkdir(scopedDirectory, { recursive: true })
  // Old installations stored only the reviewed Orchard fields. Read an untouched archived record on every platform.
  const legacy = review()
  const archive = join(scopedDirectory, 'berth-history', compact(legacy.launch.id) + '.json')
  await mkdir(join(scopedDirectory, 'berth-history'))
  await writeFile(archive, JSON.stringify({ launch: legacy.launch, image, status: 'Removed' }))
  const archived = await (await send('/launches/' + legacy.launch.id)).json()
  assert.equal(archived.isLatest, false)
  assert.deepEqual(archived.run.launch.source.template, binding)
  assert.equal(archived.run.status, 'Removed')
  await rm(archive)
  await writeFile(marker, JSON.stringify({ id }))
  assert.equal((await target()).storage.state, 'Conflict')
  await rm(marker)

  // A pre-existing same-name volume cannot be adopted. This fixture has a unique random organization name.
  docker('volume', 'create', '--label', 'io.packboat.test=' + org, volumeName)
  try {
    assert.equal((await target()).storage.state, 'Conflict')
    assert.equal((await send('', 'POST', review())).status, 409)
  } finally {
    const [fixture] = JSON.parse(docker('volume', 'inspect', volumeName))
    assert.equal(fixture.Labels['io.packboat.test'], org)
    docker('volume', 'rm', volumeName)
  }

  // Observe the actual persisted ownership format on every host, independently of image compatibility.
  await writeFile(marker, JSON.stringify({ id, ready: true }))
  assert.deepEqual((await target()).storage, { state: 'Missing', volumeId: id })
  docker('volume', 'create', '--label', 'io.packboat.organization=' + org, '--label', 'io.packboat.volume=' + id,
    '--label', 'io.packboat.template=' + binding.id, volumeName)
  try {
    assert.deepEqual((await target()).storage, { state: 'Retained', volumeId: id })
    await writeFile(marker, JSON.stringify({ id: randomUUID(), ready: true }))
    assert.equal((await target()).storage.state, 'Conflict')
  } finally {
    assert.ok(ownedVolume())
    docker('volume', 'rm', volumeName)
    await rm(marker)
  }

  if (template.platform === artifact.platform) {
    await nativeLifecycle(template.contractDigest)
    console.log('PASS native linux/amd64 reviewed Orchard launch, setup, readiness, stop/restart, retained replacement and missing-volume guard')
  } else {
    assert.equal((await send('', 'POST', review())).status, 409)
    assert.equal((await send('', 'POST', review({ ...binding, schemaVersion: 1, contractDigest: template.contractDigest }))).status, 409)
    assert.equal((await (await send('')).json()).run, null)
    assert.equal(ownedVolume(), false)
    console.log('PASS scoped storage, ownership, tamper and incompatible target checks on ' + template.platform + '. Native linux/amd64 lifecycle requires linux/amd64.')
    if (process.argv.includes('--upstream-emulation')) await upstreamEmulation()
  }
} finally {
  await stopRunner()
  for (const launch of fixtureRuns) {
    const name = 'packboat-' + compact(org) + '-' + compact(slot) + '-' + compact(launch)
    const found = docker('ps', '-aq', '--filter', 'name=^/' + name + '$')
    if (found) {
      assert.equal(docker('inspect', '-f', '{{index .Config.Labels "io.packboat.launch"}}', found), launch)
      docker('rm', '-f', found)
    }
  }
  if (ownedVolume()) docker('volume', 'rm', volumeName)
  await rm(artifacts, { recursive: true, force: true })
}
