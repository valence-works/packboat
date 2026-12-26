import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { createHmac } from 'node:crypto'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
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

const run = (program, args, options = {}) => execFileSync(program, args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'], ...options })
const sudo = process.getuid() === 0 ? [] : ['sudo']
const root = (...args) => run([...sudo, ...args][0], [...sudo, ...args].slice(1))
const packboat = (...args) => {
  console.log('$ packboat ' + args.join(' '))
  return root(command, ...args)
}
/** Returns why the command refuses to do this. */
const refused = (...args) => {
  const { status, stderr } = spawnSync([...sudo, command][0], [...sudo, command, ...args].slice(1), { encoding: 'utf8' })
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
  const image = await post('/workspace/resources', { json: { kind: 'BaseImage', name: 'CShells host', address: workspace.suggestedBaseImage } }, 201)
  const project = await post('/workspace/projects', { json: { name: 'Hello', baseImageId: image.id, shellSettings: workspace.starterSettings } }, 201)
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

try {
  let address = 'https://packboat.localhost'
  const answers = ['--address', 'packboat.localhost', '--https', 'caddy', '--organization', 'Acme & Sons', '--name', 'Ann Smith', '--email', owner.email]
  // An installation that stops just before the end, and had mistakes in the answers.
  packboat('install', '--address', 'typo.localhost', '--https', 'caddy', '--organization', 'Amce', '--name', 'An', '--email', 'an@example.com')
  root('sed', '-i', '/^PACKBOAT_INSTALLED=/d', base + '/.env')
  const password = oneTime(packboat('install', ...answers))
  assert.match(refused('install', ...answers), /already installed/)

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
    if (!process.argv.includes('--no-build')) await buildImage(page, organization)
  })
  console.log('The owner signed in with an authenticator app' + (process.argv.includes('--no-build') ? '.' : ' and built an image.'))

  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    const { csrfToken } = await get(page, '/session')
    const invited = await call(page, `/orgs/${organization}/invitations`, { method: 'POST', headers: { 'X-CSRF': csrfToken }, json: { email: 'bo@example.com', role: 'Developer' } })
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

  packboat('address', 'ship.localhost')
  address = 'https://ship.localhost'
  await visit(address, async page => {
    await returnVisit(page, owner.email, owner.password, owner.secret)
    assert.deepEqual((await get(page, '/organizations')).map(row => [row.id, row.role]), [[organization, 'Owner']])
  })
  console.log('After moving to another address, the owner still owns the organization.')

  assert.match(packboat('status'), /ship\.localhost works/)
  const compose = (...args) => root('docker', 'compose', '--project-directory', base, ...args)
  compose('stop', 'worker')
  refused('status')
  compose('start', 'worker')
} finally { await browser.close() }
