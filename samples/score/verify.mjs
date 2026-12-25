// Run from any directory. Only the private, disposable Compose project gets credentials.
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = fileURLToPath(new URL('.', import.meta.url))
const scoreFile = join(here, 'harbor-notes.score.yaml')
const provider = join(here, 'provisioners/mongodb.provisioners.yaml')
const image = process.env.NOTES_IMAGE || 'packboat-harbor-notes:local'
const project = 'notes-score-' + randomBytes(6).toString('hex')
const cwd = mkdtempSync(join(tmpdir(), project + '-'))
const env = { ...process.env, MONGO_ADMIN_PASSWORD: randomBytes(24).toString('hex'),
  MONGO_APP_PASSWORD: randomBytes(24).toString('hex') }

function run(command, args, options = {}) {
  const result = spawnSync(command, args, { cwd, encoding: 'utf8', ...options })
  if (result.error) throw result.error
  if (result.status !== 0) {
    // Never print resolved Compose configuration or generated credentials.
    const detail = result.stderr.replaceAll(env.MONGO_APP_PASSWORD, '[redacted]')
      .replaceAll(env.MONGO_ADMIN_PASSWORD, '[redacted]')
    throw new Error(command + ' failed: ' + detail)
  }
  return result.stdout.trim()
}

const score = (...args) => run('score-compose', ['--quiet', ...args])
const compose = (...args) => run('docker', ['compose', '-p', project, '-f', 'compose.yaml',
  '-f', 'test.json', ...args], { env })
const generate = ['generate', scoreFile, '--image', image]
const start = () => compose('up', '--wait', '--wait-timeout', '90', '--no-build')
let started = false

try {
  run('docker', ['image', 'inspect', image, '--format', '{{.Id}}'])
  score('init', '--project', project, '--no-sample', '--no-default-provisioners')
  assert.throws(() => score(...generate), /mongodb.*not supported by any provisioner/)
  console.log('PASS  Missing provider blocks the unchanged workload')

  score('init', '--no-sample', '--no-default-provisioners', '--provisioners', provider)
  const [definition] = JSON.parse(score('provisioners', 'list', '--format', 'json'))
  assert.equal(definition.Type, 'mongodb')
  assert.deepEqual(definition.Outputs.sort(), ['host', 'password', 'port', 'username'])
  assert.throws(() => score(...generate, '--override-property', 'resources.store.params.database=admin'),
    /supply a non-system database name/)
  console.log('PASS  Score lists the provider outputs and rejects a reserved database')
  score(...generate)
  const [resource] = JSON.parse(score('resources', 'list', '--format', 'json'))
  assert.equal(resource.UID, 'mongodb.default#harbor-notes.store')
  const { host, port, password } = JSON.parse(score('resources', 'get-outputs', resource.UID))
  assert.ok(password.startsWith('${MONGO_APP_PASSWORD:?'))
  assert.equal(port, 27017)
  // Score adds a one-shot helper. Pin its image and isolate the test network.
  const network = { internal: true }
  if (process.env.SCORE_TEST_SUBNET) network.ipam = { config: [{ subnet: process.env.SCORE_TEST_SUBNET }] }
  writeFileSync(join(cwd, 'test.json'), JSON.stringify({
    services: { 'wait-for-resources': {
      image: 'alpine:3.23@sha256:469c9ea410b9215eaee7976ba6c0639039b444be8e5d638f7abbada189971eb2'
    } },
    networks: { default: network }
  }))
  const { services } = JSON.parse(compose('config', '--format', 'json'))
  const web = 'harbor-notes-web'
  const settings = services[web].environment
  assert.equal(settings.MONGO_HOST, host)
  assert.ok(settings.MONGO_PASSWORD === env.MONGO_APP_PASSWORD)
  assert.ok(!JSON.stringify(services[web]).includes(env.MONGO_ADMIN_PASSWORD))
  assert.ok(services[host].labels['dev.score.compose.res.uid'] === resource.UID)
  assert.ok(Object.values(services).every(s => !s.ports?.length))
  console.log('PASS  ' + resource.UID + ' → ' + host + ':' + port + ' with private networking')

  started = true
  start()
  const checkNotes = (action) => compose('exec', '-T', web, 'node', '--input-type=module', '-e', `
    const action = process.argv[1]
    const origin = 'http://127.0.0.1:8080'
    const text = process.argv[2]
    for (let attempt = 0; attempt < 15; attempt++) {
      const response = await fetch(origin + '/notes', {
        signal: AbortSignal.timeout(6000),
        ...(action === 'write' && {
          method: 'POST', headers: { origin, 'content-type': 'application/json' },
          body: JSON.stringify({ text })
        })
      }).catch(() => null)
      if (action === 'outage' && response?.status === 503) process.exit(0)
      if (action !== 'outage' && response?.ok) {
        const data = await response.json()
        if (data.host === process.env.MONGO_HOST && data.rows.some(row => row.text === text)) process.exit(0)
      }
      await new Promise(resolve => setTimeout(resolve, 500))
    }
    throw new Error('Harbor Notes failed: ' + action)
  `, action, project)
  checkNotes('write')
  checkNotes('read')
  compose('exec', '-T', host, 'mongosh', '--quiet', '--eval', `
    const admin = db.getSiblingDB('admin')
    admin.auth('application', process.env.MONGO_APP_PASSWORD)
    const roles = admin.runCommand({connectionStatus: 1}).authInfo.authenticatedUserRoles
    if (roles.length !== 1 || roles[0].role !== 'readWrite' || roles[0].db !== 'harbor_notes') quit(1)
  `)
  console.log('PASS  Wrote and read a note with only readWrite on harbor_notes')
  compose('stop', host)
  checkNotes('outage')
  console.log('PASS  The running app returned HTTP 503 with MongoDB stopped')
  compose('down')
  score(...generate)
  const regenerated = JSON.parse(compose('config', '--format', 'json'))
  assert.equal(regenerated.services[web].environment.MONGO_HOST, host)
  start()
  checkNotes('read')
  console.log('PASS  Regenerated the plan, recreated both containers and read the original note')
} finally {
  if (started) compose('down', '--volumes')
  rmSync(cwd, { recursive: true, force: true })
}
