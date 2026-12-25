import { openMenu } from './navigation.mjs'
import assert from 'node:assert/strict'
import { lstat, readFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import { parseEnv } from 'node:util'
import { environmentViewports, verifyEnvironmentSelection } from './environment-selection.mjs'

const origin = 'https://staging.packboat.dev'
const organizationId = '93dbeb48-971e-4297-9a96-380d955fc48a'
const organizationName = 'Packboat #64 Navigation QA'
const environmentName = 'Navigation QA Reload'
const fixtureId = 'd741a27c-f239-4f17-bc70-4d3ff3713745'
const system = '/api/orgs/' + organizationId + '/system'
const environmentPath = system + '/environments/' + fixtureId
const environmentInput = { name: environmentName, expectedRevision: 0 }
const loginAction = '/realms/nuplane/login-actions/authenticate'
const realmLogout = '/realms/nuplane/protocol/openid-connect/logout'
const loginPaths = new Set([loginAction, '/signin-oidc'])
const logoutPaths = new Set(['/auth/logout', realmLogout, '/signout-callback-oidc'])

const mode = process.argv[2]
const seed = mode === 'seed'
const prefix = seed ? 'PACKBOAT_QA_FIXTURE_OWNER_' : 'PACKBOAT_QA_READER_'
const injectedCredentials = { username: process.env[prefix + 'USERNAME'], password: process.env[prefix + 'PASSWORD'] }
const mount = process.env.PACKBOAT_QA_1PASSWORD_MOUNT
const expectedWebAssets = [process.env.PACKBOAT_QA_EXPECTED_JS, process.env.PACKBOAT_QA_EXPECTED_CSS]
delete process.env.DEBUG
for (const role of ['FIXTURE_OWNER', 'READER']) {
  for (const field of ['USERNAME', 'PASSWORD']) delete process.env[`PACKBOAT_QA_${role}_${field}`]
}

async function readCredentials() {
  if (!mount) return injectedCredentials
  assert.ok((await lstat(mount)).isFIFO())
  const stored = parseEnv(await readFile(mount, { encoding: 'utf8', signal: AbortSignal.timeout(60000) }))
  return seed
    ? { username: stored[prefix + 'USERNAME'], password: stored[prefix + 'PASSWORD'] }
    : { username: 'packboat-staging-validation', password: stored.STAGING_VALIDATION_PASSWORD }
}

async function inventory(page) {
  return page.evaluate(async ({ system }) => {
    async function read(path) {
      const response = await fetch(path, { redirect: 'error', cache: 'no-store' })
      if (!response.ok) return null
      return response.json()
    }
    const [session, organizations, snapshot] = await Promise.all([
      read('/api/session'), read('/api/organizations'), read(system),
    ])
    return { canProvisionOrganizations: session?.canProvisionOrganizations, organizations, snapshot }
  }, { system })
}

function readEnvironment(snapshot) {
  const environments = snapshot.environments.filter(row => row.name === environmentName)
  assert.ok(environments.length <= 1)
  const environment = environments[0]
  if (environment) assert.ok(!snapshot.placements.some(row => row.environmentId === environment.id))
  return environment
}

async function createEnvironment(page) {
  return page.evaluate(async ({ path, input }) => {
    const session = await fetch('/api/session', { redirect: 'error', cache: 'no-store' })
    if (!session.ok) return session.status
    const { csrfToken } = await session.json()
    if (!csrfToken) return 403
    const response = await fetch(path, {
      method: 'PUT', redirect: 'error', cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF': csrfToken },
      body: JSON.stringify(input),
    })
    return response.status
  }, { path: environmentPath, input: environmentInput })
}

async function run(browser, viewport, { username, password }, checkpoint, result) {
  const context = await browser.newContext({
    baseURL: origin, viewport: { width: viewport.width, height: viewport.height },
    isMobile: viewport.isMobile, hasTouch: viewport.hasTouch, serviceWorkers: 'block',
  })
  let phase = 'login'
  let signedIn = false
  let realmSignedOut = false
  let blockedWrite = false
  try {
    await context.routeWebSocket('**/*', socket => socket.close())
    const page = await context.newPage()
    page.setDefaultTimeout(15000)
    context.on('page', popup => { if (popup !== page) void popup.close().catch(() => {}) })
    const cdp = await context.newCDPSession(page)
    cdp.on('Fetch.requestPaused', async ({ requestId, request }) => {
      const url = new URL(request.url)
      const sameOrigin = url.origin === origin && !url.username && !url.password
      const { method } = request
      const read = method === 'GET' || method === 'HEAD'
      const auth = method === 'POST' && ((phase === 'login' && loginPaths.has(url.pathname)) ||
        (phase === 'logout' && logoutPaths.has(url.pathname)))
      const create = seed && phase === 'seed' && method === 'PUT' && url.pathname === environmentPath &&
        !url.search && request.postData === JSON.stringify(environmentInput)
      const permitted = sameOrigin && (read || auth || create)
      if (!permitted && sameOrigin && !read) blockedWrite = true
      if (permitted && phase === 'logout' && url.pathname === realmLogout) realmSignedOut = true
      await cdp.send(permitted ? 'Fetch.continueRequest' : 'Fetch.failRequest',
        permitted ? { requestId } : { requestId, errorReason: 'BlockedByClient' }).catch(() => {})
    })
    await cdp.send('Fetch.enable', { patterns: [{ urlPattern: '*', requestStage: 'Request' }] })
    try {
      checkpoint('Normal staging sign-in')
      await page.goto('/')
      await page.getByRole('link', { name: 'Sign in', exact: true }).click()
      const form = page.locator('#kc-form-login')
      const action = new URL(await form.getAttribute('action'), origin)
      assert.equal(new URL(page.url()).origin, origin)
      assert.equal(action.origin, origin)
      assert.equal(action.pathname, loginAction)
      await form.locator('#username').fill(username)
      await form.locator('#password').fill(password)
      await form.locator('#kc-login').click()
      await openMenu(page)
      await page.getByRole('button', { name: 'Sign out', exact: true }).waitFor()
      signedIn = true
      phase = 'verify'
      checkpoint('Check the staging web assets')
      result.servedAssets = await page.locator('script[src], link[rel="stylesheet"]').evaluateAll(elements =>
        elements.map(element => new URL(element.src ?? element.href).pathname).filter(path => path.startsWith('/assets/')))
      assert.ok(expectedWebAssets.every(path => !path || result.servedAssets.includes(path)))

      checkpoint('Check the QA organization and account permissions')
      const access = await inventory(page)
      const organization = access.organizations?.find(row => row.id === organizationId)
      assert.equal(organization?.name, organizationName)
      assert.equal(access.snapshot?.organizationId, organizationId)
      let environment = readEnvironment(access.snapshot)
      if (seed) {
        assert.equal(access.organizations.length, 1)
        assert.equal(access.canProvisionOrganizations, false)
        assert.equal(organization.role, 'Owner')
        assert.equal(access.snapshot.canManage, true)
        const reused = Boolean(environment)
        if (!reused) {
          checkpoint('Create the empty QA environment')
          phase = 'seed'
          const status = await createEnvironment(page)
          phase = 'verify'
          assert.ok([200, 201].includes(status))
          environment = readEnvironment((await inventory(page)).snapshot)
          assert.equal(environment?.id, fixtureId)
        }
        result.environment = reused ? 'Reused' : 'Created'
      } else {
        assert.equal(organization.role, 'Developer')
        assert.equal(organization.canBuild, false)
        assert.equal(organization.canPublish, false)
        assert.equal(access.snapshot.canManage, false)
        checkpoint('Find the empty QA environment')
        assert.ok(environment)
        checkpoint('Select the environment and reload')
        await verifyEnvironmentSelection(page, { organizationId, environment, viewport })
        result.selectionRestored = true
      }
    } finally {
      if (signedIn) {
        phase = 'logout'
        try {
          await openMenu(page)
          await page.getByRole('button', { name: 'Sign out', exact: true }).click()
          await page.getByRole('link', { name: 'Sign in', exact: true }).waitFor()
          assert.equal(await page.evaluate(async () => (await fetch('/api/session', { redirect: 'error' })).status), 401)
          assert.ok(realmSignedOut)
          result.signedOut = true
        } catch {
          result.signedOut = false
        }
      }
    }
    checkpoint('Check sign-out and that request policy allowed only the intended operations')
    assert.ok(result.signedOut && !blockedWrite)
  } finally {
    await context.close()
  }
}

let browser
let step = 'Provide the protected credentials for the selected mode'
const results = []
try {
  assert.ok(['seed', 'verify'].includes(mode))
  const credentials = await readCredentials()
  assert.ok(credentials.username && credentials.password)
  step = 'Validate the expected staging web asset paths'
  if (expectedWebAssets.some(Boolean)) {
    assert.match(expectedWebAssets[0] ?? '', /^\/assets\/index-[\w-]+\.js$/)
    assert.match(expectedWebAssets[1] ?? '', /^\/assets\/index-[\w-]+\.css$/)
  }
  step = 'Start Chromium'
  const require = createRequire(new URL('../src/Web/package.json', import.meta.url))
  const { chromium } = require('playwright')
  browser = await chromium.launch({ executablePath: process.env.PORTAL_BROWSER_EXECUTABLE })
  for (const viewport of seed ? environmentViewports.slice(0, 1) : environmentViewports) {
    const result = { width: viewport.width, input: viewport.hasTouch ? 'Touch emulation' : 'Mouse' }
    results.push(result)
    try {
      await run(browser, viewport, credentials, label => { step = label }, result)
      result.status = 'Passed'
    } catch {
      result.status = 'Failed'
      result.failedAt = step
      process.exitCode = 1
    }
  }
  console.log(JSON.stringify({ mode, organization: organizationName, environment: environmentName, results }, null, 2))
} catch {
  console.error(JSON.stringify({ failedAt: step }))
  process.exitCode = 1
} finally {
  await browser?.close()
}
