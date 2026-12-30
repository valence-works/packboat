import assert from 'node:assert/strict'
import { execFileSync, spawn, spawnSync } from 'node:child_process'
import { createHmac } from 'node:crypto'
import { existsSync } from 'node:fs'
import { chmod, mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { setTimeout } from 'node:timers/promises'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { launchBrowser, screenText } from './browser.mjs'

/**
 * Installs Packboat with the real command and uses it the way its first owner does. It takes over ports 80 and 443 and /opt/packboat,
 * so run it on a machine that you can throw away. PACKBOAT_COMMAND is the path of the published command, and its images exist in Docker.
 * With --no-build it skips building an image.
 */
const command = process.env.PACKBOAT_COMMAND
assert.ok(command, 'Set PACKBOAT_COMMAND to the published packboat command.')
const repository = fileURLToPath(new URL('..', import.meta.url))
const owner = { email: 'ann@example.com', password: 'a-long-enough-password' }
const base = '/opt/packboat'
const building = !process.argv.includes('--no-build')

const run = (program, args, options = {}) => execFileSync(program, args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'], ...options })
const sudo = process.getuid() === 0 ? [] : ['sudo', '--preserve-env=PACKBOAT_BACKUP_SECRET,PACKBOAT_RECOVERY_KEY,PACKBOAT_AZURE_SECRET,https_proxy']
const root = (...args) => run([...sudo, ...args][0], [...sudo, ...args].slice(1))
/** Some servers make new files unreadable for everyone else. It is set after sudo, because sudo has its own setting. The empty server is the opposite. */
const strictly = [...sudo, 'sh', '-c', 'umask 077; exec "$0" "$@"', command]
const packboat = (...args) => {
  console.log('$ packboat ' + args.join(' '))
  return run(strictly[0], [...strictly, ...args].slice(1))
}
/** Returns why the command refuses to do this. */
const refused = (...args) => {
  const { status, stderr } = spawnSync(strictly[0], [...strictly, ...args].slice(1), { encoding: 'utf8' })
  assert.equal(status, 1, 'This has to be refused: packboat ' + args.join(' '))
  return stderr
}
const oneTime = output => /One-time password: +(\S+)/.exec(output)?.[1] ?? assert.fail('No one-time password:\n' + output)

function code(secret, at = Date.now()) {
  const bits = [...secret.replaceAll(' ', '')].map(letter => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(letter).toString(2).padStart(5, '0')).join('')
  const counter = Buffer.alloc(8)
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 30000)))
  const hash = createHmac('sha1', Buffer.from(bits.match(/.{8}/g).map(byte => parseInt(byte, 2)))).update(counter).digest()
  return String((hash.readUInt32BE(hash.at(-1) & 15) & 0x7fffffff) % 1000000).padStart(6, '0')
}

assert.match(run(command, ['licenses']), /Microsoft\.NETCore\.App\.Runtime[^]*System\.CommandLine[^]*Permission is hereby granted/)

const browser = await launchBrowser({ args: ['--host-resolver-rules=MAP *.localhost 127.0.0.1', '--no-proxy-server'] })
const visit = async (address, action) => {
  const context = await browser.newContext({ ignoreHTTPSErrors: true })
  const page = await context.newPage()
  try {
    await page.goto(address + '/auth/login')
    return await action(page, context)
  } catch (error) {
    console.error(`At ${page.url()}:\n${await screenText(page, 'body')}`)
    throw error
  } finally { await context.close() }
}

async function firstVisit(page, email, password, chosen) {
  await page.locator('#username').fill(email)
  await page.locator('#password').fill(password)
  await page.locator('#kc-login').click()
  let secret
  // Keycloak decides which of the two comes first.
  while (!secret || await page.locator('#password-new').isVisible()) {
    await page.locator('#password-new, #mode-manual').first().waitFor()
    if (await page.locator('#password-new').isVisible()) {
      await page.locator('#password-new').fill(chosen)
      await page.locator('#password-confirm').fill(chosen)
    } else {
      await page.locator('#mode-manual').click()
      secret = await page.locator('#kc-totp-secret-key').innerText()
      await page.locator('#totp').fill(code(secret))
    }
    await Promise.all([page.waitForNavigation(), page.locator('input[type=submit], button[type=submit]').first().click()])
  }
  await page.waitForURL(url => !url.pathname.startsWith('/identity'))
  return secret
}

async function returnVisit(page, email, password, secret) {
  await page.locator('#username').fill(email)
  await page.locator('#password').fill(password)
  await page.locator('#kc-login').click()
  await page.locator('#otp').waitFor()
  // A code works once, so wait for one that wasn't used yet.
  await page.waitForTimeout(30500 - Date.now() % 30000)
  await page.locator('#otp').fill(code(secret))
  await page.locator('#kc-login').click()
  await page.waitForURL(url => !url.pathname.startsWith('/identity'))
}

/** Calls the API from the page, because only the browser knows where the .localhost names are. */
const call = (page, path, { method = 'GET', headers = {}, json, file } = {}) => page.evaluate(async request => {
  const body = request.file ? Uint8Array.from(atob(request.file), letter => letter.charCodeAt(0)) : request.json && JSON.stringify(request.json)
  const response = await fetch('/api' + request.path, { method: request.method, body,
    headers: { 'Content-Type': request.file ? 'application/octet-stream' : 'application/json', ...request.headers } })
  return { status: response.status, text: await response.text() }
}, { path, method, headers, json, file })

async function get(page, path) {
  const { status, text } = await call(page, path)
  assert.equal(status, 200, `${path}: ${text}`)
  return JSON.parse(text)
}

/** The public API, for whoever is signed in on this page. */
async function postToApi(page, organization, path, json) {
  const { csrfToken } = await get(page, '/session')
  const { slug } = (await get(page, '/organizations')).find(row => row.id === organization)
  return call(page, '/v1' + path, { method: 'POST', headers: { 'X-CSRF': csrfToken, 'X-Organization': slug }, json })
}

async function buildImage(page, organization) {
  const { csrfToken } = await get(page, '/session')
  const root = '/orgs/' + organization
  const post = async (path, content, expected) => {
    const { status, text } = await call(page, root + path, { method: 'POST', headers: { 'X-CSRF': csrfToken }, ...content })
    assert.equal(status, expected, `${path}: ${text}`)
    return JSON.parse(text)
  }
  const workspace = await get(page, root + '/workspace')
  assert.equal(workspace.managedRepositoryPrefix, 'packboat/')
  const saved = await postToApi(page, organization, '/projects', { name: 'hello', title: 'Hello', registry: '', settings: JSON.parse(workspace.starterSettings) })
  assert.equal(saved.status, 201, saved.text)
  const project = (await get(page, root + '/workspace')).projects.find(row => row.shortName === 'hello')
  const api = '/projects/' + project.id
  const folder = await mkdtemp(join(tmpdir(), 'packboat-package-'))
  try {
    run('dotnet', ['pack', 'src/HelloFeature', '-o', folder, '--nologo'], { cwd: repository })
    const file = await readFile(join(folder, 'Acme.Hello.0.1.0.nupkg'), 'base64')
    const uploaded = await post(api + '/packages', { file }, 200)
    const finish = async path => {
      const { id } = await post(api + path, { json: {} }, 202)
      for (let attempt = 0; attempt < 300; attempt++) {
        const operation = await get(page, `${root}${api}/operations/${id}`)
        if (operation.status === 'Succeeded') return operation
        if (operation.status === 'Failed')
          assert.fail(`${path} failed: ${operation.error}\n${(await call(page, `${root}${api}/operations/${id}/logs`)).text}`)
        await page.waitForTimeout(1000)
      }
      assert.fail(path + ' took more than five minutes')
    }
    const plan = await finish('/plans/' + uploaded.id)
    const build = await finish('/builds/' + plan.id)
    assert.match(build.result.image, /^sha256:/)
  } finally { await rm(folder, { recursive: true, force: true }) }
}

/** Nobody has to change a setting on the server before an application can use an image. */
async function composeApplication(page, organization) {
  const { csrfToken } = await get(page, '/session')
  const service = { name: 'web', image: { registry: 'docker.io', repository: 'library/nginx', digest: 'sha256:' + 'a'.repeat(64) }, settings: [], port: 80, path: '/' }
  const saved = await call(page, `/orgs/${organization}/runtime/applications/definitions`, { method: 'POST', headers: { 'X-CSRF': csrfToken },
    json: { definition: { name: 'Website', services: [service], resources: [], connections: [] } } })
  assert.equal(saved.status, 200, saved.text)
  // The registry doesn't exist. A refusal of every registry would say something else.
  const registry = await postToApi(page, organization, '/registries', { name: 'team', address: 'packboattestmissing.azurecr.io', username: 'pull', password: 'wrong' })
  assert.match(registry.text, /Could not authenticate to the registry/)
}

// Another server that keeps the backups, once as S3 storage and once over SFTP.
const storage = await mkdtemp(join(tmpdir(), 'packboat-backups-'))
await mkdir(join(storage, 'data', 'packboat'), { recursive: true })
await chmod(join(storage, 'data'), 0o777)
const serve = (name, ...args) => run('docker', ['run', '--detach', '--rm', '--name', name, '--network', 'host', '--volume', storage + ':/storage', 'rclone/rclone:1', 'serve', ...args])
const servers = ['packboat-test-s3', 'packboat-test-sftp']
const backups = ['--backup-to', 's3:http://127.0.0.1:9311/packboat', '--backup-user', 'test-key']
process.env.PACKBOAT_BACKUP_SECRET = 'test-secret'

try {
  root('setfacl', '-k', '/opt')
  serve(servers[0], 's3', '/storage/data', '--addr', '127.0.0.1:9311', '--auth-key', 'test-key,test-secret')
  let address = 'https://packboat.localhost'
  const answers = ['--address', 'packboat.localhost', '--https', 'caddy', '--organization', 'Acme & Sons', '--name', 'Ann Smith', '--email', owner.email, ...backups]
  // An installation that stops just before the end, and had mistakes in the answers.
  packboat('install', '--address', 'typo.localhost', '--https', 'caddy', '--organization', 'Amce', '--name', 'An', '--email', 'an@example.com', ...backups)
  root('sed', '-i', '/^PACKBOAT_INSTALLED=/d', base + '/.env')
  const password = oneTime(packboat('install', ...answers))
  assert.match(refused('install', ...answers), /already installed/)
  assert.match(spawnSync(strictly[0], [...strictly, 'azure', 'connect'].slice(1), { encoding: 'utf8' }).stdout, /az ad sp create-for-rbac/)

  let organization
  await visit(address, async page => {
    owner.secret = await firstVisit(page, owner.email, password, owner.password)
    const [found, ...others] = await get(page, '/organizations')
    assert.deepEqual([found.name, found.role, others.length], ['Acme & Sons', 'Owner', 0])
    organization = found.id
    await page.getByText('Acme & Sons').first().waitFor()
    // Nobody reaches what only this server may use.
    for (const path of ['/identity/admin/', '/identity/realms/master/.well-known/openid-configuration', '/identity/realms/packboat/../master/',
      '/identity/realms/packboat/%2e%2e/master/', '/identity/health', '/identity/metrics', '/internal/runner-feed/'])
      assert.equal(run('curl', ['-sk', '--noproxy', '*', '--path-as-is', '--resolve', 'packboat.localhost:443:127.0.0.1', '-o', '/dev/null',
        '-w', '%{http_code}', address + path]), '404', path)
    await page.goto(`${address}/?view=environments&organization=${organization}`)
    await page.getByText('sudo packboat azure connect').waitFor()
    assert.match(run('curl', ['-skI', '--noproxy', '*', '--resolve', 'packboat.localhost:443:127.0.0.1', address]), /strict-transport-security: max-age=\d+/i)
    await composeApplication(page, organization)
    if (building) await buildImage(page, organization)
  })
  console.log('The owner signed in with an authenticator app' + (building ? ' and built an image.' : '.'))

  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    const [{ id }] = await get(page, '/organizations')
    const invited = await postToApi(page, id, '/invitations', { email: 'bo@example.com', roles: ['developer'] })
    assert.ok(invited.status < 300, invited.text)
  })
  root('sed', '-i', '/^PACKBOAT_INSTALLED=/d', base + '/.env')
  assert.match(refused('install', ...answers), /already in use/)
  root('sh', '-c', `echo PACKBOAT_INSTALLED=yes >> ${base}/.env`)
  const running = root('docker', 'compose', '--project-directory', base, 'ps', '--services', '--status', 'running').split('\n')
  assert.ok(running.includes('portal') && running.includes('worker'), running.join())
  console.log('Installing again was refused, because Packboat is in use.')

  const second = oneTime(packboat('user', 'add', 'bo@example.com', '--name', 'Bo'))
  assert.match(refused('user', 'add', 'bo@example.com', '--name', 'Bo'), /can already sign in/)
  let again
  await visit(address, async page => {
    await firstVisit(page, 'bo@example.com', second, 'another-long-password')
    assert.deepEqual(await get(page, '/organizations'), [])
    // A thief knows the password, and waits at the question for the code.
    await visit(address, async thief => {
      await thief.locator('#username').fill('bo@example.com')
      await thief.locator('#password').fill('another-long-password')
      await thief.locator('#kc-login').click()
      await thief.locator('#otp').waitFor()
      again = oneTime(packboat('user', 'reset', 'bo@example.com'))
      await thief.locator('#otp').fill('123456')
      await thief.locator('#kc-login').click()
      await thief.locator('#username').waitFor()
    })
    assert.equal((await call(page, '/organizations')).status, 401)
  })
  await visit(address, page => firstVisit(page, 'bo@example.com', again, 'a-third-long-password'))
  console.log('A second person got an account, and a new one-time password that ended the open session.')

  // A program uses the API through the public address, without a browser.
  const me = (key, at) => {
    const [status, body] = run('curl', ['--silent', '--insecure', '--noproxy', '*', '--write-out', '\\n%{http_code}', '--header', '@-', at + '/api/v1/me'],
      { input: 'Authorization: Bearer ' + key, stdio: ['pipe', 'pipe', 'inherit'] }).trim().split('\n').reverse()
    return { status: Number(status), ...JSON.parse(body) }
  }
  const key = packboat('key', 'create', '--name', 'pipeline', '--permission', 'applications:read').trim()
  assert.match(key, /^packboat_[\w-]{64}$/, 'Only the key is on the standard output, so a script can catch it.')
  const revoked = packboat('key', 'create', '--name', 'old').trim()
  assert.deepEqual(me(key, address).key.permissions, ['applications:read'])
  assert.ok(me(revoked, address).key.permissions.includes('installation:manage'))
  assert.match(refused('key', 'create', '--name', 'old'), /already is a key old/)
  assert.match(packboat('key', 'list'), /^old +until .+, last used .+\npipeline +until .+: applications:read$/m)
  console.log('A program can use the API with a key from the server.')

  packboat('address', 'ship.localhost')
  address = 'https://ship.localhost'
  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    assert.deepEqual((await get(page, '/organizations')).map(row => [row.id, row.role]), [[organization, 'Owner']])
  })
  console.log('After moving to another address, the owner still owns the organization.')

  // The hourly backup also turns the worker off, and then that is no problem. So it waits until this is checked.
  const systemd = existsSync('/run/systemd/system')
  if (systemd) {
    assert.equal(root('systemctl', 'is-active', 'packboat-backup.timer').trim(), 'active')
    root('systemctl', 'stop', 'packboat-backup.timer')
    root('systemctl', 'start', 'packboat-backup.service')
    console.log('The hourly backup works.')
  }
  assert.match(packboat('status'), /ship\.localhost works/)
  const compose = (...args) => root('docker', 'compose', '--project-directory', base, ...args)
  compose('stop', 'worker')
  refused('status')
  compose('start', 'worker')

  if (systemd) {
    // It also starts a backup, because the server started more than two minutes ago. This waits until that one is done.
    root('systemctl', 'start', 'packboat-backup.timer')
    root('systemctl', 'start', 'packboat-backup.service')
  }

  // Runs a command, and kills it as soon as something is the case.
  const killed = async (what, when) => {
    const [program, ...args] = [...sudo, command, ...what]
    const running = spawn(program, args, { stdio: ['ignore', 'inherit', 'inherit'] })
    const ended = new Promise(resolve => running.on('exit', resolve))
    while (!when()) {
      assert.equal(running.exitCode, null, `packboat ${what.join(' ')} ended by itself`)
      await setTimeout(200)
    }
    // Like a server that stops, this also ends what the command started, and what that is starting right now.
    const all = ['-x', 'packboat|setsid|docker|docker-compose']
    do {
      spawnSync([...sudo, 'pkill'][0], [...sudo, 'pkill', '-KILL', ...all].slice(1))
      await setTimeout(100)
    } while (spawnSync('pgrep', all).status === 0)
    await ended
  }

  // A release that doesn't start gives way to the one before it. The images of an older release are the same ones under another name.
  const settings = () => root('cat', base + '/.env')
  const version = /^PACKBOAT_VERSION=(.+)$/m.exec(settings())[1]
  const image = (name, tag) => `ghcr.io/valence-works/packboat-${name}:${tag}`
  const older = () => {
    for (const name of ['portal', 'worker', 'runner']) run('docker', ['tag', image(name, version), image(name, '0.0.0')])
    root('sed', '-i', 's/^PACKBOAT_VERSION=.*/PACKBOAT_VERSION=0.0.0/', base + '/.env')
    compose('up', '--detach', '--wait')
  }
  older()
  for (const name of ['portal', 'worker']) {
    run('docker', ['tag', image(name, version), image(name, 'kept')])
    run('docker', ['tag', 'postgres:17-alpine', image(name, version)])
    const since = String(Date.now() / 1000)
    assert.match(refused('update'), /The update didn't work\. Nothing is lost\./)
    // The website of the new release never opened, or somebody could have saved something that is gone now.
    const opened = run('docker', ['events', '--since', since, '--until', String(Date.now() / 1000), '--filter', 'event=start',
      '--filter', 'label=com.docker.compose.service=caddy', '--format', '{{.Action}}'])
    assert.equal(opened.trim(), 'start', 'Only the release from before the update opens the website.')
    assert.match(settings(), /^PACKBOAT_VERSION=0\.0\.0$/m)
    packboat('status')
    run('docker', ['tag', image(name, 'kept'), image(name, version)])
  }
  // The server stops while the new release starts. Only a person can decide to go back then, and that also undoes what happened to the data.
  await killed(['update'], () => settings().includes(`PACKBOAT_VERSION=${version}`))
  root('truncate', '--size', '0', base + '/data/database/portal.db')
  assert.match(refused('user', 'add', 'cy@example.com', '--name', 'Cy'), /An update didn't finish/)
  // It stops once more right after that decision, and then it still goes back.
  await killed(['update', '--go-back', '--yes'], () => root('ls', base + '/update/before').includes('given-up'))
  assert.match(packboat('update'), /Packboat 0\.0\.0 works again/)
  packboat('status')
  assert.equal(compose('run', '--rm', '--no-deps', '-T', 'portal', '--installation', 'organization').trim(), organization)
  const works = new RegExp(`Packboat ${version.replaceAll('.', '\\.')} works`)
  assert.match(packboat('update'), works)
  assert.match(refused('update', '--go-back'), /There is no unfinished update/)
  older()
  await killed(['update'], () => settings().includes(`PACKBOAT_VERSION=${version}`))
  assert.match(packboat('update'), /Finishing the update to Packboat/)
  packboat('status')
  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    assert.deepEqual((await get(page, '/organizations')).map(row => row.id), [organization])
  })
  // A server that stopped while everything was being turned off. The website comes back, also when there is no way to a newer release.
  compose('stop', 'caddy', 'portal', 'worker')
  const proxy = process.env.https_proxy
  process.env.https_proxy = 'http://127.0.0.1:9'
  assert.match(refused('update'), /Couldn't find the newest release/)
  if (proxy) process.env.https_proxy = proxy
  else delete process.env.https_proxy
  packboat('status')
  console.log('An update that fails is undone, and one that works keeps everything.')

  // A backup that is killed halfway leaves the worker off, and the next one repairs everything.
  await killed(['backup'], () => !compose('ps', 'worker', '--quiet').trim())
  packboat('backup')
  packboat('status')

  // Without its keys, the data stays where it is.
  root('mv', base + '/.env', base + '/.env.gone')
  assert.match(refused('restore'), /passwords and keys .+ are gone/)
  assert.match(refused('install', ...answers), /passwords and keys .+ are gone/)
  root('mv', base + '/.env.gone', base + '/.env')

  // Azure refuses this login, so nothing changes. What a real one writes reaches the website, and it is in the next backup.
  const ids = [1, 2, 3, 4, 5].map(digit => String(digit).repeat(8) + ['', '', '', ''].map(() => '-' + String(digit).repeat(4)).join('') + String(digit).repeat(8))
  process.env.PACKBOAT_AZURE_SECRET = 'wrong'
  assert.match(refused('azure', 'connect', '--login', [...ids.slice(0, 3), 'test-group'].join('/')), /doesn't accept the login|can't reach login\.microsoftonline\.com/)
  assert.ok(!root('ls', '-A', base).includes('azure.env'))
  const connection = { OrganizationId: organization, Name: 'test-group', Provider: 'azure', Azure__Authentication: 'ClientSecret', Azure__TenantId: ids[0],
    Azure__SubscriptionId: ids[1], Azure__ClientId: ids[2], Azure__ClientSecret: 'wrong~secret', Azure__PublisherPrincipalId: ids[3], Azure__ResourceGroup: 'test-group', Azure__Location: 'westeurope' }
  const written = join(storage, 'azure.env')
  await writeFile(written, Object.entries(connection).map(([name, value]) => `Cloud__Connections__${ids[4]}__${name}=${value}\n`).join(''))
  root('install', '-m', '600', written, base + '/azure.env')
  const connected = async page => assert.deepEqual((await get(page, `/orgs/${organization}/workspace/environment-provisioning`)).connections.map(row => row.group), ['test-group'])
  assert.match(refused('status') + spawnSync([...sudo, command][0], [...sudo, command, 'status'].slice(1), { encoding: 'utf8' }).stdout, /Azure +test-group: /)

  // The server is lost, and an empty one gets the backup.
  packboat('backup')
  const recoveryKey = /Recovery key: +(\S+)/.exec(packboat('backup', '--sheet'))[1]
  packboat('key', 'revoke', 'old')
  assert.deepEqual([me(revoked, address).status, me(revoked, address).code], [401, 'key-revoked'])
  const lose = () => {
    compose('down')
    root('rm', '-rf', base)
  }
  lose()
  // On this one, everyone can change new files unless a program prevents it.
  root('setfacl', '-d', '-m', 'u::rwx,g::rwx,o::rwx', '/opt')
  address = 'https://packboat.localhost'
  const restore = ['restore', '--from', backups[1], '--user', backups[3], '--address', 'packboat.localhost', '--old-server-is-off']
  process.env.PACKBOAT_RECOVERY_KEY = 'wrong'
  assert.match(refused(...restore), /doesn't belong to these backups/)
  process.env.PACKBOAT_RECOVERY_KEY = recoveryKey

  // Someone stops it at the very end. Restoring again would throw away what people do from then on.
  const stopped = spawn(strictly[0], [...strictly, ...restore].slice(1), { stdio: ['ignore', 'pipe', 'pipe'] })
  let shown = '', said = ''
  stopped.stdout.setEncoding('utf8').on('data', text => {
    if (!shown.includes('RECOVERY SHEET') && (shown += text).includes('RECOVERY SHEET')) root('pkill', '-INT', '-x', 'packboat')
  })
  stopped.stderr.setEncoding('utf8').on('data', text => { said += text })
  await new Promise(resolve => stopped.on('close', resolve))
  assert.match(said, /Everything is restored, so don't restore again/)
  assert.equal(compose('ps', 'caddy', '--quiet').trim(), '')
  const start = /run: sudo (docker compose .+ up --detach)$/m
  assert.equal(start.exec(refused(...restore))[1], start.exec(said)[1])
  root(...start.exec(said)[1].split(' '))
  assert.ok(compose('ps', 'caddy', '--quiet').trim())
  lose()

  const restored = packboat(...restore)
  assert.match(restored, /couldn't compare Packboat with the resource group test-group/)
  assert.match(restored, /These keys work again[^]*\n +acme-sons: old +until[^]*\n +acme-sons: pipeline +until[^]*packboat key revoke <name> --organization/)
  assert.equal(me(key, address).status, 200)
  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    assert.deepEqual((await get(page, '/organizations')).map(row => [row.id, row.role]), [[organization, 'Owner']])
    await connected(page)
    if (building) assert.deepEqual((await get(page, '/projects')).map(row => row.name), ['Hello'])
  })
  assert.match(root('stat', '-c', '%A', base), /^drwx------/)
  assert.equal(root('find', base, '-maxdepth', '1', '-type', 'f', '-perm', '/022'), '', 'Only root may change how Packboat runs.')
  root('rm', base + '/azure.env')
  console.log('After losing the server, everything is back on an empty one.')

  // Packboat makes its own key for SFTP and shows what to do with it.
  const sftp = ['backup', '--to', 'sftp://packboat@127.0.0.1:9312//storage/data']
  const advice = refused(...sftp)
  assert.match(advice, /Connection refused/)
  const publicKey = /^ssh-ed25519 .+$/m.exec(advice)[0]
  await writeFile(join(storage, 'authorized_keys'), publicKey + '\n')
  serve(servers[1], 'sftp', '/', '--addr', '127.0.0.1:9312', '--user', 'packboat', '--authorized-keys', '/storage/authorized_keys')
  // It makes its own keys before it listens.
  run('bash', ['-c', 'for _ in {1..100}; do (exec 3<>/dev/tcp/127.0.0.1/9312) 2>/dev/null && exit; sleep 0.1; done; exit 1'])
  assert.match(packboat(...sftp), /RECOVERY SHEET/)
  assert.match(packboat('status'), /last backup +\d{4}-.+ at sftp:/)
} finally {
  await browser.close()
  for (const name of servers) spawnSync('docker', ['rm', '--force', name])
  root('rm', '-rf', storage)
  root('setfacl', '-k', '/opt')
}
