import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { existsSync } from 'node:fs'
import { chmod, mkdir, mkdtemp } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

/**
 * Installs Packboat without its Keycloak: once with only the API, and once with a provider of your own. Like one-server.mjs it takes over the
 * machine, and it also removes the Packboat that is there. PACKBOAT_COMMAND is the path of the published command, and its images exist in Docker.
 */
const command = process.env.PACKBOAT_COMMAND
assert.ok(command, 'Set PACKBOAT_COMMAND to the published packboat command.')
const base = '/opt/packboat'
const sudo = process.getuid() === 0 ? [] : ['sudo', '--preserve-env=PACKBOAT_BACKUP_SECRET,PACKBOAT_RECOVERY_KEY,PACKBOAT_CLIENT_SECRET,https_proxy']
const run = (program, args, options = {}) => execFileSync(program, args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'], ...options })
const root = (...args) => run([...sudo, ...args][0], [...sudo, ...args].slice(1))
const packboat = (...args) => {
  console.log('$ packboat ' + args.join(' '))
  return root(command, ...args)
}
const refused = (...args) => {
  const { status, stderr } = spawnSync([...sudo, command][0], [...sudo, command, ...args].slice(1), { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] })
  assert.equal(status, 1, 'This has to be refused: packboat ' + args.join(' '))
  return stderr
}
const services = () => root('docker', 'compose', '--project-directory', base, 'ps', '--all', '--services').trim().split('\n').sort()
const lose = () => {
  if (!existsSync(base)) return
  root('docker', 'compose', '--project-directory', base, 'down')
  root('rm', '-rf', base)
}
const ask = (address, path, key) => {
  const [status, location, ...body] = run('curl', ['--silent', '--insecure', '--noproxy', '*', '--output', '-', '--write-out', '\\n%{redirect_url}\\n%{http_code}', '--header', '@-', address + path],
    { input: key ? 'Authorization: Bearer ' + key : '', stdio: ['pipe', 'pipe', 'inherit'] }).split('\n').reverse()
  return { status: Number(status), location, body: body.reverse().join('\n') }
}

const storage = await mkdtemp(join(tmpdir(), 'packboat-headless-'))
await mkdir(join(storage, 'packboat'))
await chmod(storage, 0o777)
process.env.PACKBOAT_BACKUP_SECRET = 'test-secret'
const place = ['s3:http://127.0.0.1:9313/packboat', 'test-key']

try {
  lose()
  run('docker', ['run', '--detach', '--rm', '--name', 'packboat-test-headless', '--network', 'host', '--volume', storage + ':/storage', 'rclone/rclone:1',
    'serve', 's3', '/storage', '--addr', '127.0.0.1:9313', '--auth-key', 'test-key,test-secret'])

  let address = 'https://packboat.localhost'
  const installed = packboat('install', '--sign-in', 'nobody', '--address', 'packboat.localhost', '--https', 'caddy', '--organization', 'Acme', '--backup-to', place[0], '--backup-user', place[1])
  assert.match(installed, /Programs use its API at https:\/\/packboat\.localhost\/api\/v1/)
  assert.deepEqual(services(), ['caddy', 'portal', 'runner', 'worker'])
  const key = packboat('key', 'create', '--name', 'first-key').trim()
  assert.equal(JSON.parse(ask(address, '/api/v1/me', key).body).organization.title, 'Acme')
  for (const path of ['/auth/login', '/api/session', '/identity/realms/packboat/account']) assert.equal(ask(address, path).status, 404, path)
  for (const what of [['add', 'ann@example.com', '--name', 'Ann'], ['reset', 'ann@example.com'], ['invite', 'ann@example.com']])
    assert.match(refused('user', ...what), /has no website/)
  packboat('address', 'ship.localhost')
  address = 'https://ship.localhost'
  assert.equal(ask(address, '/api/v1/me', key).status, 200)
  assert.match(packboat('status'), /signing in +nobody/)

  // An update, with the images of this release under the name of an older one.
  const version = /^PACKBOAT_VERSION=(.+)$/m.exec(root('cat', base + '/.env'))[1]
  for (const name of ['portal', 'worker', 'runner']) run('docker', ['tag', `ghcr.io/valence-works/packboat-${name}:${version}`, `ghcr.io/valence-works/packboat-${name}:0.0.0`])
  root('sed', '-i', 's/^PACKBOAT_VERSION=.*/PACKBOAT_VERSION=0.0.0/', base + '/.env')
  root('docker', 'compose', '--project-directory', base, 'up', '--detach', '--wait')
  assert.match(packboat('update'), /works\.$/m)
  assert.deepEqual(services(), ['caddy', 'portal', 'runner', 'worker'])

  packboat('backup')
  process.env.PACKBOAT_RECOVERY_KEY = /Recovery key: +(\S+)/.exec(packboat('backup', '--sheet'))[1]
  lose()
  packboat('restore', '--from', place[0], '--user', place[1], '--old-server-is-off')
  assert.equal(ask(address, '/api/v1/me', key).status, 200)
  assert.deepEqual(services(), ['caddy', 'portal', 'runner', 'worker'])
  console.log('Packboat works with only keys, also after a restore on an empty server.')

  lose()
  address = 'https://packboat.localhost'
  process.env.PACKBOAT_CLIENT_SECRET = 'secret~of.a-client'
  const own = provider => ['install', '--sign-in', 'provider', '--provider', provider, '--client-id', 'packboat-test', '--address', 'packboat.localhost', '--https', 'caddy',
    '--organization', 'Acme', '--email', 'ann@example.com', '--backup-to', 'none']
  assert.match(refused(...own('https://accounts.google.com/typo')), /There is no OpenID Connect provider/)
  const link = packboat(...own('https://accounts.google.com')).trim().split('\n').find(line => line.startsWith(address))
  assert.match(link, /^https:\/\/packboat\.localhost\/#invite=[\w-]{43}$/)
  assert.deepEqual(services(), ['caddy', 'portal', 'runner', 'worker'])
  // Nobody can sign in with this client, but the right provider gets the right question.
  const question = new URL(ask(address, '/auth/login').location)
  assert.deepEqual([question.origin, question.searchParams.get('client_id'), question.searchParams.get('redirect_uri')], ['https://accounts.google.com', 'packboat-test', address + '/signin-oidc'])
  assert.match(refused('user', 'reset', 'ann@example.com'), /change their account there/)
  process.env.PACKBOAT_CLIENT_SECRET = 'renewed'
  assert.match(packboat('provider', '--client-id', 'packboat-renewed'), /now signs people in with https:\/\/accounts\.google\.com/)
  assert.equal(new URL(ask(address, '/auth/login').location).searchParams.get('client_id'), 'packboat-renewed')
  assert.equal(root('docker', 'compose', '--project-directory', base, 'exec', '--no-TTY', 'portal', 'printenv', 'Identity__ClientSecret').trim(), 'renewed')
  assert.match(packboat('user', 'invite', 'bo@example.com').trim(), /^https:\/\/packboat\.localhost\/#invite=[\w-]{43}$/)
  assert.match(packboat('address', 'ship.localhost'), /https:\/\/ship\.localhost\/signin-oidc/)
  assert.match(packboat('status'), /signing in +with https:\/\/accounts\.google\.com/)
  console.log('Packboat asks a provider of your own to sign people in.')
} finally {
  spawnSync('docker', ['rm', '--force', 'packboat-test-headless'])
  root('rm', '-rf', storage)
}
