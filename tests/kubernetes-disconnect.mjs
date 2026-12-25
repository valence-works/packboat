// Close the caller's connection while the namespace API is still answering. A confirmed
// deployment must finish and stay removable. Uses a loopback API double, never a cluster.
import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { createServer as createHttpsServer } from 'node:https'
import { createServer } from 'node:net'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('..', import.meta.url))
const assemblies = resolve(root, 'src/Runner/bin/Debug/net10.0')
const output = resolve(root, '.artifacts/tests')
await mkdir(output, { recursive: true })
const directory = await mkdtemp(resolve(output, 'kubernetes-disconnect-'))
const file = name => resolve(directory, name)
const org = randomUUID()
const key = randomBytes(24).toString('hex')
const objects = new Map()
let held
let runner

async function until(read, description) {
  const end = Date.now() + 30000
  while (Date.now() < end) {
    if (await read()) return
    await delay(50)
  }
  throw Error('Timed out waiting for ' + description)
}

execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1', '-subj', '/CN=127.0.0.1',
  '-addext', 'subjectAltName=IP:127.0.0.1', '-keyout', file('key.pem'), '-out', file('ca.pem')], { stdio: 'ignore' })
await writeFile(file('token'), 'disposable')
objects.set('configmaps/packboat-target', { metadata: { name: 'packboat-target', uid: randomUUID(), resourceVersion: '1' } })

const prefix = '/api/v1/namespaces/packboat-test/'
const api = createHttpsServer({ key: await readFile(file('key.pem')), cert: await readFile(file('ca.pem')) }, async (request, response) => {
  let text = ''
  for await (const chunk of request) text += chunk
  const path = request.url.startsWith(prefix) ? request.url.slice(prefix.length) : ''
  const answer = (status, value) => response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(value))
  if (request.method === 'POST') {
    const value = JSON.parse(text)
    value.metadata.uid = randomUUID()
    value.status = { phase: 'Running', conditions: [{ type: 'Ready', status: 'True' }] }
    objects.set(path + '/' + value.metadata.name, value)
    // The object exists, but its acknowledgement is delayed.
    if (path === 'services') await new Promise(release => { held = release })
    return answer(201, value)
  }
  if (!objects.has(path)) return answer(404, {})
  const value = objects.get(path)
  if (request.method === 'DELETE') objects.delete(path)
  answer(200, value)
}).listen(0, '127.0.0.1')

try {
  await once(api, 'listening')
  const socket = createServer().listen(0, '127.0.0.1')
  await once(socket, 'listening')
  const origin = `http://127.0.0.1:${socket.address().port}`
  await new Promise(done => socket.close(done))
  runner = spawn('dotnet', [resolve(assemblies, 'Nuplane.Portal.Runner.dll')], { cwd: assemblies, stdio: 'ignore', env: { ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: origin, Portal__Artifacts: file('artifacts'),
    Runner__Token: key, Runner__Registry: '127.0.0.1:5000', Runner__Kubernetes__OrganizationId: org,
    Runner__Kubernetes__Namespace: 'packboat-test', Runner__Kubernetes__Platform: 'linux/amd64',
    Runner__Kubernetes__Server: `https://127.0.0.1:${api.address().port}`,
    Runner__Kubernetes__CaFile: file('ca.pem'), Runner__Kubernetes__TokenFile: file('token') } })
  await until(() => fetch(origin + '/health').then(r => r.ok, () => false), 'local runner')
  const send = (path, method = 'GET', body, signal) => fetch(`${origin}/berths/${org}/00000000-0000-0000-0000-000000000000/kubernetes${path}`,
    { method, signal, body: body && JSON.stringify(body), headers: { Authorization: 'Bearer ' + key, 'Content-Type': 'application/json' } })
  const read = async path => {
    const response = await send(path)
    assert.equal(response.status, 200)
    return response.json()
  }

  const id = randomUUID()
  const digest = 'sha256:' + 'a'.repeat(64)
  const launch = { id: randomUUID(), publicationId: null, containerPort: 80, appPath: '/', name: 'web', source: {
    sourceId: 'docker-hub', registry: 'docker.io', repository: 'library/nginx', reference: digest, sourceDigest: digest, digest,
    platform: 'linux/amd64', verification: 'Unknown',
    container: { restart: 'unless-stopped', user: null, variables: '', secrets: '', volume: null, serviceName: 'web' } } }
  const plan = { target: await read('/target'), request: {
    application: { id, name: 'Disconnect', revision: randomUUID(), connections: [], definition: { id: randomUUID(), version: 1 },
      members: [{ launch, owned: true, create: true, networkName: `pb-${id.replaceAll('-', '').slice(0, 11)}-web` }] },
    starts: [{ launch, image: 'docker.io/library/nginx@' + digest, variables: [] }] } }

  const caller = new AbortController()
  const submitted = send('/applications', 'POST', plan, caller.signal)
  const closed = assert.rejects(submitted, { name: 'AbortError' })
  await until(() => held, 'the first object')
  caller.abort()
  await closed
  await delay(500)
  held()

  let saved
  await until(async () => {
    saved = (await read('/applications')).find(a => a.receipt.application.id === id)
    return saved && saved.status !== 'Deploying'
  }, 'the deployment result')
  assert.deepEqual([saved.receipt.phase, saved.receipt.error ?? null], ['Active', null])
  assert.equal(objects.size, 3)
  const removed = await send(`/applications/${id}/remove`, 'POST')
  assert.equal(removed.status, 200)
  assert.deepEqual([...objects.keys()], ['configmaps/packboat-target'])
  console.log('A closed connection left the confirmed Kubernetes deployment complete and removable.')
} finally {
  held?.()
  if (runner && runner.exitCode === null && runner.signalCode === null) {
    const exit = once(runner, 'exit')
    runner.kill('SIGTERM')
    await exit
  }
  api.closeAllConnections()
  api.close()
  await rm(directory, { recursive: true, force: true })
}
