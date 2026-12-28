import { openArea, openPage } from './navigation.mjs'
import assert from 'node:assert/strict'
import { spawn, spawnSync } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { closeSync, openSync } from 'node:fs'
import { access, copyFile, mkdir, mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises'
import net from 'node:net'
import { createServer } from 'node:http'
import { resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { setTimeout as delay } from 'node:timers/promises'
import { proveAzureProvisioning } from './azure-provisioning.mjs'
import { proveOrchardMarketplace } from './orchard-marketplace.mjs'
import { createRegistryFixture, proveRegistryFacilities } from './registry-facilities.mjs'
import { proveExternalImage } from './external-image.mjs'
import { proveHostedBerth } from './hosted-berth.mjs'
import { checkBusinessMap } from './business-map.mjs'
import { checkDeploymentPreviewBrowser } from './deployment-preview-browser.mjs'
import { publishDrill, proveOrchardSeverity } from './orchard-severity-views.mjs'
import { proveConnectedServiceRuns } from './connected-service-runs.mjs'
import { checkDeploymentPreviewApi } from './deployment-preview-api.mjs'
import { checkSystemManagement } from './system-management.mjs'
import { proveConnectedSystem } from './connected-system.mjs'
import { proveHarborContext } from './harbor-context.mjs'
import { proveBlueprintReturn } from './blueprint-discovery.mjs'
import { composeProfile } from './profile-composition.mjs'
import { checkProfileSettings, proveJint } from './profile-settings.mjs'
import { provePortalWorld } from './portal-world.mjs'
import { proveHarborLaunchHistory } from './harbor-launch-history.mjs'
import { checkRivetlineBuild } from './rivetline-build.mjs'
import { proveWorkshopBuild } from './workshop-build.mjs'
import { proveGitHubPipeline } from './github-pipeline.mjs'
import { launchBrowser, screenText } from './browser.mjs'

const root = fileURLToPath(new URL('..', import.meta.url))
const provider = process.argv[2] ?? 'Sqlite'
assert.ok(['Sqlite', 'SqlServer'].includes(provider))
const managedPilot = process.argv.includes('--managed-kubernetes')
if (managedPilot) assert.ok(process.argv.includes('--local-kubernetes') && process.argv.includes('--catalog-composer'))
const hostingPilot = process.argv.includes('--web-hosting')
const serverPilot = process.argv.includes('--web-server')
if (serverPilot) assert.ok(!process.env.NUPLANE_AZURE_PROOF && !process.argv.includes('--local-kubernetes') &&
  !hostingPilot && provider==='Sqlite' && process.env.PACKBOAT_LAB_MACHINE==='pbweb' && process.env.LIMA_HOME)
if (hostingPilot) assert.ok(!process.env.NUPLANE_AZURE_PROOF && !process.argv.includes('--local-kubernetes'))
// Compose and save versions with no runner connected, as a hosted workspace does.
const designPilot = process.argv.includes('--design-only')
if (designPilot) assert.ok(!process.env.NUPLANE_AZURE_PROOF && !serverPilot && !hostingPilot && !process.argv.includes('--local-kubernetes'))
const azurePilot = process.argv.includes('--azure-environment')
if (azurePilot) assert.ok(!process.env.NUPLANE_AZURE_PROOF && !designPilot && !process.argv.includes('--local-kubernetes'))
const galleryPilot = process.argv.includes('--service-gallery')
const guidedPilot = galleryPilot || process.argv.includes('--guided-composer') || process.argv.includes('--catalog-composer')
const profileSettings = process.argv.includes('--profile-settings')
const projectOnboarding = process.argv.includes('--project-onboarding')
const requirementsImport = process.argv.includes('--requirements-import')
const connectionChange = requirementsImport || process.argv.includes('--connection-change')
const workbenchPostgres = process.argv.includes('--workbench-postgresql')
const acmeOrganization = '11111111-1111-4111-8111-111111111111'
const cloud = process.env.NUPLANE_AZURE_PROOF ? JSON.parse(await readFile(process.env.NUPLANE_AZURE_PROOF, 'utf8')) : null
let cloudEnv = {}
if (cloud) {
  assert.equal(provider, 'Sqlite')
  const prefix = `Cloud__Connections__${cloud.connectionId}__`
  cloudEnv = Object.fromEntries(Object.entries({ OrganizationId: acmeOrganization, Name: 'Customer workload staging', Provider: 'azure',
    Azure__SubscriptionId: cloud.subscription, Azure__TenantId: cloud.tenant, Azure__PublisherPrincipalId: cloud.publisher,
    Azure__ResourceGroup: cloud.resourceGroup, Azure__Location: cloud.location, Azure__Authentication: 'Cli', Azure__ContainerApp: cloud.app,
    Azure__Container: cloud.container, Azure__ContainerAppResourceGroup: cloud.appResourceGroup, Azure__PullPrincipalId: cloud.pullPrincipal,
  }).map(([key, value]) => [prefix + key, value]))
  cloudEnv.Portal__Platform = 'linux/amd64'
}
const tests = resolve(root, '.artifacts/tests')
await mkdir(tests, { recursive: true })
const directory = await mkdtemp(resolve(tests, provider.toLowerCase() + '-'))
const artifacts = resolve(directory, 'artifacts')
await mkdir(artifacts)
const token = randomBytes(24).toString('hex')
const services = []
const containers = []
const localImages = []
const volumes = []
const serviceNetworks = []

function run(args, ensureSuccess = true) {
  const [program, ...rest] = args
  const result = spawnSync(program, rest, { cwd: root, encoding: 'utf8', maxBuffer: 8 * 1024 * 1024 })
  if (ensureSuccess && result.status !== 0)
    throw new Error(`${program} ${rest[0]} failed: ${result.stderr || result.error?.message || result.stdout}`)
  return result.stdout?.trim() ?? ''
}

function docker(...args) { return run(['docker', ...args]) }

function container(...args) {
  const id = docker('run', '-d', ...args)
  containers.unshift(id)
  return id
}

function publishedPort(containerId, port) {
  return Number(docker('port', containerId, String(port)).match(/:(\d+)$/)?.[1])
}

async function reservePort() {
  const socket = net.createServer()
  await new Promise((done, fail) => {
    socket.once('error', fail)
    socket.listen(0, '127.0.0.1', done)
  })
  const port = socket.address().port
  await new Promise(done => socket.close(done))
  return port
}

function start(project, port, env, name = project, projectRoot = 'src') {
  const output = openSync(resolve(directory, `${name}.log`), 'a')
  const app = resolve(root, projectRoot, project)
  const assembly = resolve(app, 'bin/Debug/net10.0', `Nuplane.Portal${project === 'Portal' ? '' : '.' + project}.dll`)
  const child = spawn('dotnet', [assembly], {
    cwd: app,
    env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: `http://127.0.0.1:${port}`, ...env },
    stdio: ['ignore', output, output],
  })
  closeSync(output)
  services.unshift(child)
  return child
}

class TerminalOperationError extends Error {}

async function until(action, message, timeout = 90_000) {
  const deadline = Date.now() + timeout
  let last
  do {
    try {
      const value = await action()
      if (value) return value
    } catch (error) {
      if (error instanceof TerminalOperationError) throw error
      last = error
    }
    await delay(250)
  } while (Date.now() < deadline)
  throw new Error(message, { cause: last })
}

function checkHttp(url) {
  return until(async () => (await fetch(url, { signal: AbortSignal.timeout(2000) })).ok, `Endpoint never became ready: ${url}`)
}

async function stop(child, signal) {
  if (child.exitCode !== null || child.signalCode !== null) return
  const exited = new Promise(done => child.once('exit', done))
  child.kill(signal)
  await exited
}

const [portalPort, workerPort, runnerPort] = await Promise.all(Array.from({ length: 3 }, reservePort))
const portalUrl = `http://127.0.0.1:${portalPort}`
const runnerUrl = `http://127.0.0.1:${runnerPort}`
let browser
let dispatchGate, observationGate
let feed
let workbenchAuthority
let kubernetes
qualification: try {
  const keycloakSource = JSON.parse(await readFile(resolve(root, 'src/AppHost/Realms/nuplane-realm.json'), 'utf8'))
  keycloakSource.clients[0].redirectUris = [portalUrl + '/signin-oidc']
  keycloakSource.clients[0].attributes['post.logout.redirect.uris'] = portalUrl + '/signout-callback-oidc'
  const realm = resolve(directory, 'realm.json')
  await writeFile(realm, JSON.stringify(keycloakSource))
  const keycloak = container('-p', '127.0.0.1::8080', '-v', realm + ':/opt/keycloak/data/import/nuplane-realm.json:ro',
    'quay.io/keycloak/keycloak:26.8.4', 'start-dev', '--import-realm')
  const registry = container('-p', '127.0.0.1::5000', ...((connectionChange || guidedPilot || hostingPilot || serverPilot) && !managedPilot ? ['--tmpfs', '/var/lib/registry'] : []), 'registry:2')
  const issuer = `http://127.0.0.1:${publishedPort(keycloak, 8080)}/realms/nuplane`
  const repositoryHost = `127.0.0.1:${publishedPort(registry, 5000)}`

  const sqlite = resolve(directory, 'portal.db')
  let connection = `Data Source=${sqlite};Foreign Keys=True`
  let sql
  let sqlSecret
  function sqlQuery(query) {
    return run(['docker', 'exec', sql, '/opt/mssql-tools18/bin/sqlcmd', '-S', 'localhost',
      '-U', 'sa', '-P', sqlSecret, '-C', '-b', '-Q', query], false)
  }
  if (provider === 'SqlServer') {
    sqlSecret = 'Qa_' + randomBytes(16).toString('hex') + '!2'
    sql = container('--platform', 'linux/amd64', '-p', '127.0.0.1::1433',
      '-e', 'ACCEPT_EULA=Y', '-e', 'MSSQL_SA_PASSWORD=' + sqlSecret,
      'mcr.microsoft.com/mssql/server:2022-CU18-ubuntu-22.04')
    await until(() => sqlQuery('select 1').includes('(1 rows affected)'), 'SQL Server did not start')
    connection = `Server=127.0.0.1,${publishedPort(sql, 1433)};Database=NuplanePortal;User Id=sa;Password=${sqlSecret};TrustServerCertificate=true`
  }
  const upgrade = spawnSync('dotnet', [resolve(root, 'tests/RegistryFixture/bin/Debug/net10.0/Nuplane.Portal.RegistryFixture.dll'), '--verify-system-upgrade'], {
    cwd: root, encoding: 'utf8', env: { ...process.env, Portal__Database: provider, ConnectionStrings__Portal: connection },
  })
  assert.equal(upgrade.status, 0, upgrade.stderr || upgrade.stdout)
  console.log(upgrade.stdout.trim())
  async function expireInvitation(invitationId) {
    if (sql) {
      assert.match(invitationId, /^[0-9a-f-]{36}$/)
      const output = sqlQuery(`USE NuplanePortal; UPDATE Invitations SET ExpiresUtc = '2000-01-01' WHERE Id = '${invitationId}'`)
      assert.match(output, /\(1 rows affected\)/)
    } else {
      const { DatabaseSync } = await import('node:sqlite')
      const db = new DatabaseSync(sqlite)
      try {
        const result = db.prepare("UPDATE Invitations SET ExpiresUtc = '2000-01-01 00:00:00' WHERE Id = ? COLLATE NOCASE").run(invitationId)
        assert.equal(result.changes, 1)
      } finally { db.close() }
    }
  }
  const common = {
    ...cloudEnv, ConnectionStrings__Portal: connection, Portal__Database: provider, Portal__Artifacts: artifacts,
    Runner__Token: token, Logging__LogLevel__Default: 'Warning',
    Logging__LogLevel__Microsoft_EntityFrameworkCore_Database_Command: 'Warning',
  }
  run(['dotnet', 'pack', 'src/HelloFeature', '-o', directory, '--nologo'])
  const archive = await readFile(resolve(directory, 'Acme.Hello.0.1.0.nupkg'))
  run(['python3', '-c', `
from pathlib import Path
from sys import argv
from zipfile import ZipFile
root = Path(argv[1])
with ZipFile(root / 'Acme.Hello.0.1.0.nupkg') as original, ZipFile(root / 'workspace-root.nupkg', 'w') as package:
    for entry in original.infolist():
        data = original.read(entry)
        if entry.filename == 'Acme.Hello.nuspec':
            data = data.replace(b'</group>', b'<dependency id="Acme.FeedOnly" version="[1.0.0]" /></group>', 1)
        package.writestr(entry, data)
    package.writestr('elsa-package.json', '{"features":[{"id":"Acme.Hello.Hello","displayName":"Hello endpoint","extensions":{"cshellsFeatureName":"Hello"},"settings":[{"name":"Greeting","displayName":"Greeting text","jsonType":"string"},{"name":"AttemptLimit","displayName":"Attempt limit","jsonType":"integer"}]}]}')
with ZipFile(root / 'decisions.nupkg', 'w') as package:
    package.writestr('Acme.Decisions.nuspec', '<package><metadata><id>Acme.Decisions</id><version>1.0.0-preview</version><authors>Test</authors><description>Profile package</description></metadata></package>')
    package.writestr('lib/net10.0/_._', '')
with ZipFile(root / 'feed-only.nupkg', 'w') as package:
    package.writestr('Acme.FeedOnly.nuspec', '<package><metadata><id>Acme.FeedOnly</id><version>1.0.0</version><authors>Test</authors><description>Private dependency</description></metadata></package>')
    package.writestr('lib/net10.0/_._', '')
for version, dependency in [('0.1.2', False), ('0.1.3', True)]:
    with ZipFile(root / 'Acme.Hello.0.1.0.nupkg') as original, ZipFile(root / f'watch-{version}.nupkg', 'w') as package:
        for entry in original.infolist():
            data = original.read(entry)
            if entry.filename == 'Acme.Hello.nuspec':
                data = data.replace(b'<version>0.1.0</version>', f'<version>{version}</version>'.encode(), 1)
                if dependency:
                    data = data.replace(b'</group>', b'<dependency id="Acme.FeedOnly" version="[1.0.0]" /></group>', 1)
            package.writestr(entry, data)
`, directory])
  const workspaceArchive = await readFile(resolve(directory, 'workspace-root.nupkg'))
  const decisions = await readFile(resolve(directory, 'decisions.nupkg'))
  const feedOnly = await readFile(resolve(directory, 'feed-only.nupkg'))
  const watchArchives = new Map(await Promise.all(['0.1.2', '0.1.3']
    .map(async version => [version, await readFile(resolve(directory, `watch-${version}.nupkg`))])))
  let watchVersions = []
  let composing = false
  const feedScenario = { unavailable: false, differentArchive: false, corruptDependency: false }
  let holdWatchVersions
  let workspaceReads = 0
  const feedToken = randomBytes(24).toString('hex')
  const workspaceToken = randomBytes(24).toString('hex')
  const feedAuth = 'Basic ' + Buffer.from('nuplane:' + feedToken).toString('base64')
  const workspaceAuth = 'Basic ' + Buffer.from('workspace-test:' + workspaceToken).toString('base64')
  let feedOrigin
  feed = createServer((request, response) => {
    const prefix = ['/workspace', '/decisions'].find(path => request.url.startsWith(path + '/')) ?? ''
    if (prefix) workspaceReads++
    if (request.headers.authorization !== (prefix ? workspaceAuth : feedAuth)) {
      response.writeHead(401).end()
    } else if (request.url === prefix + '/v3/index.json') {
      response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({
        resources: [{ '@type': 'PackageBaseAddress/3.0.0', '@id': feedOrigin + prefix + '/packages/' },
          { '@type': 'SearchQueryService', '@id': feedOrigin + prefix + '/query' }],
      }))
    } else if (request.url.startsWith(prefix + '/query?')) {
      const query = new URL(request.url, feedOrigin).searchParams
      const search = query.get('q').toLowerCase()
      if (composing && prefix === '/workspace' && feedScenario.unavailable) {
        response.writeHead(503).end(); return
      }
      if (composing && prefix === '/workspace' && search === 'slow' && feedScenario.slowStarted) {
        feedScenario.slowStarted(() => response.writeHead(200).end(JSON.stringify({data:[{id:'Acme.Superseded',version:'1.0.0'}]})))
        return
      }
      const records = []
      if (composing && prefix === '/workspace' && search === 'long') records.push({id:'Acme.' + 'LongName'.repeat(11),version:'1.0.10'})
      if (composing && prefix === '/decisions' && search === 'acme.hello') records.push({ id: 'Acme.Hello', version: '0.1.0' })
      if (prefix === '/decisions' && query.get('prerelease') === 'true')
        records.push({ id: 'Acme.Decisions', version: '1.0.0-preview' })
      if (composing && prefix === '/workspace') {
        records.push({ id: 'Acme.Hello', title: 'Hello endpoint', description: 'Adds a greeting at /hello to a CShells host.',
          version: '0.1.3', versions: [{ version: '0.1.0' }, { version: '0.1.3' }] })
      }
      response.writeHead(200).end(JSON.stringify({ data: records.filter(p => p.id.toLowerCase().includes(search)) }))
    } else if (request.url === '/decisions/packages/acme.decisions/index.json') {
      response.writeHead(200).end(JSON.stringify({ versions: ['1.0.0-preview'] }))
    } else if (request.url === '/decisions/packages/acme.decisions/1.0.0-preview/acme.decisions.1.0.0-preview.nupkg') {
      response.writeHead(200).end(decisions)
    } else if (request.url === prefix + '/packages/acme.hello/index.json') {
      const body = JSON.stringify({ versions: composing && prefix === '/workspace'
        ? ['0.1.3', '0.1.0', '0.1.2', ...Array.from({ length: 205 }, (_, i) => '1.0.0-rc.' + i)] : prefix ? ['0.1.0', ...watchVersions] : ['0.1.0'] })
      const send = () => response.writeHead(200, { 'Content-Type': 'application/json' }).end(body)
      if (prefix && holdWatchVersions) holdWatchVersions(send)
      else send()
    } else if (request.url === '/workspace/packages/elsa.activities.bpmn/index.json') {
      response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({ versions: ['4.0.38-preview', '4.0.39-preview'] }))
    } else if (request.url === prefix + '/packages/acme.hello/0.1.0/acme.hello.0.1.0.nupkg') {
      const selected = prefix && !(prefix === '/decisions' && feedScenario.differentArchive) ? workspaceArchive : archive
      response.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Content-Length': selected.length }).end(selected)
    } else if (request.url === '/workspace/packages/acme.feedonly/index.json') {
      response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({ versions: ['1.0.0'] }))
    } else if (request.url === '/workspace/packages/acme.feedonly/1.0.0/acme.feedonly.1.0.0.nupkg') {
      const content = feedScenario.corruptDependency ? Buffer.from('Incomplete package archive') : feedOnly
      response.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Content-Length': content.length }).end(content)
    } else {
      const version = /^\/workspace\/packages\/acme\.hello\/(0\.1\.[23])\/acme\.hello\.\1\.nupkg$/.exec(request.url)?.[1]
      const updated = watchArchives.get(version)
      if (updated && (composing || watchVersions.includes(version)))
        response.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Content-Length': updated.length }).end(updated)
      else response.writeHead(404).end()
    }
  })
  await new Promise((resolve, reject) => feed.once('error', reject).listen(0, '127.0.0.1', resolve))
  feedOrigin = `http://127.0.0.1:${feed.address().port}`
  await checkHttp(issuer + '/.well-known/openid-configuration')
  const releaseVerification = resolve(directory, 'release-verification.txt')
  const runnerEnv = { ...common, Runner__Registry: repositoryHost,
    ...(cloud || profileSettings || projectOnboarding ? {} : { Testing__ReleaseVerificationFile: releaseVerification }) }
  if (workbenchPostgres) {
    workbenchAuthority = await mkdtemp('/tmp/packboat-workbench-postgres-')
    runnerEnv.Runner__WorkbenchPostgres__AuthorityFile = resolve(workbenchAuthority, 'authority.json')
  }
  if (connectionChange) {
    workbenchAuthority = await mkdtemp('/tmp/packboat-connections-')
    runnerEnv.Runner__RequirementsPilot__Directory = workbenchAuthority
    runnerEnv.Runner__RequirementsPilot__Assembly = resolve(root, 'tools/RequirementsPilot/bin/Release/net10.0/Packboat.RequirementsPilot.dll')
  }
  const gateway=hostingPilot ? await (await import('./local-web-hosting.mjs')).startGateway({
    directory,runnerEnv,runnerPort,services,until,port:await reservePort()}) : undefined
  let runner = start('Runner', runnerPort, runnerEnv)
  await checkHttp(runnerUrl + '/health')
  const workspaceKey = randomBytes(32).toString('base64')
  const fixture = cloud ? null : await createRegistryFixture(directory, resolve(root, 'src/Portal/appsettings.json'))
  const {monitoringDispatchGate} = await import('./monitoring-dispatch-gate.mjs')
  observationGate = await monitoringDispatchGate(runnerUrl)
  const portalEnvironment = {
    ...common, ...(fixture && { ASPNETCORE_CONTENTROOT: fixture.contentRoot }),
    Identity__Authority: issuer, Identity__ClientSecret: 'nuplane-local-development', AutomaticBuilds__PollSeconds: '1',
    Feed__ServiceIndex: feedOrigin + '/v3/index.json', Feed__ReadToken: feedToken, Feed__AllowLoopback: 'true',
    Workspace__CredentialKey: workspaceKey, Workspace__DevelopmentRegistry: repositoryHost,
    ...((guidedPilot || process.argv.includes('--application-composer')) && { Composer__Directory: directory }),
    ...(process.argv.includes('--docker-hub') && { Oci__LocalExample: 'harbor-notes' }),
    Berth__Endpoint: observationGate.url, Berth__Token: token, Berth__RequirementsPilot:String(connectionChange),
    Portal__Seed: 'true', Identity__OperatorSubjects__0: '33333333-3333-4333-8333-333333333333', ASPNETCORE_WEBROOT: resolve(root, 'src/Web/dist'),
  }
  if(serverPilot) Object.assign(portalEnvironment,{WebServers__Directory:resolve(directory,'server-journal'),WebServers__LocalTest:'true'})
  if (designPilot) {
    delete portalEnvironment.Berth__Endpoint
    Object.assign(portalEnvironment,{Composer__Directory:directory,WebServers__Directory:resolve(directory,'server-journal'),WebServers__LocalTest:'true'})
  }
  // Only the calls to Azure itself are replaced. Everything else in this portal is the real thing.
  let portal = azurePilot ? start('RegistryFixture', portalPort, { ...portalEnvironment, Fixture__Host: 'Portal' }, 'HostedPortal', 'tests')
    : start('Portal', portalPort, portalEnvironment)
  await checkHttp(portalUrl + '/health')
  const marker = resolve(directory, 'accepted-before-crash.txt')
  const workerEnv = { ...common, Testing__MonitoringFaultDirectory: directory, Runner__Endpoint: runnerUrl + '/', Runner__PortalEndpoint: portalUrl + '/',
    Workspace__CredentialKey: workspaceKey, Workspace__DevelopmentRegistry: repositoryHost }
  if (cloud) {
    const { DatabaseSync } = await import('node:sqlite')
    const db = new DatabaseSync(sqlite)
    // The portal only works out the permissions of a role when it starts or when it changes them itself.
    const permissions = JSON.stringify(['applications:read', 'applications:edit', 'applications:deploy', 'settings:edit', 'projects:read', 'projects:manage', 'projects:maintain',
      'images:build', 'images:publish', 'infrastructure:read', 'infrastructure:manage', 'access:manage'])
    try { assert.equal(db.prepare('UPDATE Memberships SET Roles = ?, Permissions = ? WHERE OrganizationId = ? COLLATE NOCASE').run('["owner"]', permissions, acmeOrganization).changes, 1) }
    finally { db.close() }
    const state = resolve(directory, 'pulumi-state')
    await mkdir(state)
    workerEnv.Cloud__PulumiBackend = `file://${state}`
    workerEnv.Cloud__PulumiPassphrase = randomBytes(32).toString('base64')
  }
  // The real cloud job queue with a provider that never leaves this machine.
  async function startRegistryFixture() {
    const fixturePort = await reservePort()
    const registryWorker = start('RegistryFixture', fixturePort, { ...common, ASPNETCORE_CONTENTROOT: fixture.contentRoot,
      Workspace__DevelopmentRegistry: repositoryHost, Workspace__CredentialKey: workspaceKey,
      Fixture__Calls: fixture.callsFile }, 'RegistryFixture', 'tests')
    await checkHttp(`http://127.0.0.1:${fixturePort}/health`)
    return registryWorker
  }
  dispatchGate = await monitoringDispatchGate(runnerUrl)
  const monitoringEnv = { ...workerEnv, Runner__Endpoint:dispatchGate.url }
  const worker = start('Worker', workerPort, process.argv.includes('--monitoring-authority')
    ? monitoringEnv : cloud || profileSettings || projectOnboarding ? workerEnv : { ...workerEnv, Testing__PauseDispatchFile: marker })
  await checkHttp(`http://127.0.0.1:${workerPort}/health`)

  // Let the interactive preview return through the fixture cleanup on shutdown.
  const interactivePreview = (galleryPilot || hostingPilot || serverPilot) && process.argv.includes('--keep-preview')
  browser = await launchBrowser({ handleSIGINT: !interactivePreview, handleSIGTERM: !interactivePreview })
  const invitationContext = await browser.newContext()
  try {
    const page = await invitationContext.newPage()
    await page.goto(portalUrl + '/invite/return/#invite=' + randomBytes(32).toString('base64url'))
    await page.getByRole('heading', { name: 'Organization invitation' }).waitFor()
    assert.equal(page.url(), portalUrl + '/')
    await page.reload()
    await page.getByRole('heading', { name: 'Organization invitation' }).waitFor()
  } finally { await invitationContext.close() }

  const themeContext = await browser.newContext({ colorScheme: 'dark' })
  try {
    const page = await themeContext.newPage()
    await page.goto(portalUrl)
    const appearance = page.getByLabel('Appearance')
    const canvas = () => page.locator('body').evaluate(body => getComputedStyle(body).backgroundColor)
    assert.equal(await appearance.inputValue(), 'system')
    assert.equal(await canvas(), 'rgb(16, 29, 43)')
    await appearance.selectOption('light')
    assert.equal(await canvas(), 'rgb(245, 242, 233)')
    await page.reload()
    assert.equal(await appearance.inputValue(), 'light')
    assert.equal(await canvas(), 'rgb(245, 242, 233)')
    await page.emulateMedia({ colorScheme: 'light' })
    await appearance.selectOption('dark')
    assert.equal(await canvas(), 'rgb(16, 29, 43)')
    await page.reload()
    assert.equal(await appearance.inputValue(), 'dark')
    assert.equal(await canvas(), 'rgb(16, 29, 43)')
    await appearance.selectOption('system')
    assert.equal(await canvas(), 'rgb(245, 242, 233)')
    await page.emulateMedia({ colorScheme: 'dark' })
    assert.equal(await canvas(), 'rgb(16, 29, 43)')
  } finally { await themeContext.close() }

  async function signIn(page, username) {
    await page.getByRole('link', { name: 'Sign in', exact: true }).click()
    await page.locator('#username').fill(username)
    await page.locator('#password').fill('nuplane-local-only')
    await page.locator('#kc-login').click()
    await page.getByRole('button', { name: 'Sign out', exact: true }).waitFor()
  }

  async function login(username, url = portalUrl) {
    const context = await browser.newContext()
    const page = await context.newPage()
    await page.goto(url)
    await signIn(page, username)
    const { csrfToken } = await (await context.request.get(portalUrl + '/api/session')).json()
    return { context, page, csrfToken }
  }

  async function workspace(actor, expectedOrganization) {
    const { context, page } = actor
    try {
      if (new URL(page.url()).searchParams.get('view') !== 'projects')
        await openArea(page, 'Build')
      await page.getByRole('heading', { name: 'Build', exact: true }).waitFor()
      await page.getByRole('list', { name: 'Services you build' }).getByRole('link', { name: 'hello-host', exact: true }).click()
      await page.getByRole('heading', { name: 'hello-host' }).waitFor({ timeout: 10_000 })
    } catch (error) {
      throw new Error('After sign-in: ' + (await screenText(page, 'body')).slice(0, 1000), { cause: error })
    }
    const projects = await (await context.request.get(portalUrl + '/api/projects')).json()
    assert.deepEqual(projects.map(project => project.organization), [expectedOrganization])
    const project = projects[0]
    const api = `${portalUrl}/api/orgs/${project.organizationId}/projects/${project.id}`
    return { ...actor, project, api }
  }

  function command(actor, path, data) {
    return actor.context.request.post(portalUrl + path, { data, headers: { 'X-CSRF': actor.csrfToken } })
  }

  const provisionPath = '/api/operator/organizations'
  const redeemPath = '/api/invitations/redeem'
  const previewPath = '/api/invitations/preview'
  const orgBody = { name: 'Pilot Engineering', slug: 'pilot-eng', ownerEmail: 'PILOT-OWNER@example.invalid' }
  assert.equal((await fetch(portalUrl + '/api/projects')).status, 401)
  assert.equal((await fetch(portalUrl + provisionPath, { method: 'POST' })).status, 401)
  const acme = await workspace(await login('acme-dev'), 'Acme Engineering')
  if (profileSettings) {
    const source = process.env.PACKBOAT_JINT_ARCHIVES
    if (source) await proveJint({ actor: acme, portalUrl, directory, source, until, run, localImages })
    await checkProfileSettings(acme, run, directory)
    break qualification
  }
  const contoso = await workspace(await login('contoso-dev'), 'Contoso Engineering')
  if (cloud) {
    await proveAzureProvisioning({ actor: acme, other: contoso, portalUrl, cloud, directory, until, run })
    break qualification
  }
  assert.equal((await acme.context.request.get(portalUrl + `/api/orgs/${acme.project.organizationId}/workspace/registry-provisioning`)).status(), 403)
  assert.equal((await acme.context.request.get(acme.api + '/deployments')).status(), 403)
  assert.equal((await command(acme, provisionPath, orgBody)).status(), 403)
  assert.equal((await command(acme, `/api/orgs/${acme.project.organizationId}/invitations`, { email: orgBody.ownerEmail })).status(), 403)
  const operator = await login('portal-operator')
  assert.deepEqual(await (await operator.context.request.get(portalUrl + '/api/projects')).json(), [])
  await operator.page.getByLabel('Organization name').fill(orgBody.name)
  await operator.page.getByLabel('Organization slug', { exact: true }).fill(orgBody.slug)
  await operator.page.getByLabel('Owner email', { exact: true }).fill(orgBody.ownerEmail)
  if (!projectOnboarding) await operator.page.getByLabel('Include the sample project').check()
  const provisioned = operator.page.waitForResponse(response => new URL(response.url()).pathname === provisionPath)
  await operator.page.getByRole('button', { name: 'Create and invite owner' }).click()
  const provisionResponse = await provisioned
  assert.equal(provisionResponse.status(), 201, await provisionResponse.text())
  assert.equal(provisionResponse.headers()['cache-control'], 'no-store')
  const firstInvite = await provisionResponse.json()
  assert.equal(firstInvite.role, 'Owner')
  assert.equal((await command(operator, provisionPath, orgBody)).status(), 409)
  assert.equal((await command(acme, redeemPath, { token: firstInvite.token })).status(), 403)
  const replacePath = `${provisionPath}/${orgBody.slug}/owner-invitations`
  assert.equal((await command(acme, replacePath, { email: orgBody.ownerEmail })).status(), 403)
  await operator.page.getByText('Replace a first-owner invitation', { exact: true }).click()
  await operator.page.getByLabel('Existing organization slug').fill(orgBody.slug)
  await operator.page.getByLabel('First-owner email').fill(orgBody.ownerEmail)
  const replaced = operator.page.waitForResponse(response => new URL(response.url()).pathname === replacePath)
  await operator.page.getByRole('button', { name: 'Replace invitation' }).click()
  const replacementResponse = await replaced
  assert.equal(replacementResponse.status(), 201, await replacementResponse.text())
  const ownerInvite = await replacementResponse.json()
  assert.equal(ownerInvite.organizationId, firstInvite.organizationId)
  const ownerLink = await operator.page.getByRole('heading', { name: 'Replace first-owner invitation' })
    .locator('xpath=..').getByLabel('Invitation link').inputValue()
  assert.equal((await command(acme, redeemPath, { token: firstInvite.token })).status(), 410)

  // Switch accounts after opening a link while signed in as the wrong person.
  const ownerPage = await acme.context.newPage()
  await ownerPage.goto(ownerLink)
  await ownerPage.getByRole('alert').filter({ hasText: 'Sign in with the verified email address' }).waitFor()
  await ownerPage.getByRole('button', { name: 'Sign out', exact: true }).click()
  await signIn(ownerPage, 'pilot-owner@example.invalid')
  await ownerPage.getByRole('heading', { name: 'Organization invitation' }).waitFor()
  await ownerPage.getByRole('button', { name: 'Accept invitation' }).click()
  const ownerSession = await (await acme.context.request.get(portalUrl + '/api/session')).json()
  if (projectOnboarding) {
    await openArea(ownerPage, 'Build')
    await ownerPage.getByRole('heading',{name:'Build',exact:true}).waitFor()
    const {proveProjectOnboarding} = await import('./project-onboarding.mjs')
    try {
      await proveProjectOnboarding({
        owner: {context:acme.context,page:ownerPage,csrfToken:ownerSession.csrfToken}, org:ownerInvite.organizationId,
        outsider:contoso, login, signIn, portalUrl, repositoryHost, feedOrigin, workspaceToken, archive, directory, until, docker, localImages,
      })
    } catch (error) {
      throw new Error('Project onboarding screen: ' + (await screenText(ownerPage)).slice(0,1200), {cause:error})
    }
    break qualification
  }
  const owner = await workspace({ context: acme.context, page: ownerPage, csrfToken: ownerSession.csrfToken }, orgBody.name)
  if (serverPilot) {
    const {proveServer}=await import('./web-server.mjs')
    await proveServer({owner,other:contoso,org:owner.project.organizationId,portalUrl,directory,docker,repositoryHost,localImages,until,signIn,
      offline:async()=>{await stop(runner,'SIGKILL');await stop(portal,'SIGKILL')},
      recover:async()=>{portal=start('Portal',portalPort,portalEnvironment);await checkHttp(portalUrl+'/health')}})
    break qualification
  }
  if (azurePilot) {
    await startRegistryFixture()
    const { proveAzureEnvironment } = await import('./azure-environment.mjs')
    await proveAzureEnvironment({ owner, outsider: contoso, org: owner.project.organizationId, portalUrl, directory, fixture, until })
    const { proveAzureApplications } = await import('./azure-applications.mjs')
    const org = owner.project.organizationId
    const invitation = await command(owner, `/api/orgs/${org}/invitations`, { email: 'pilot-dev@example.invalid' })
    const reader = await login('pilot-dev')
    assert.equal((await command(reader, redeemPath, { token: (await invitation.json()).token })).status(), 200)
    const access = `${portalUrl}/api/orgs/${org}/access`
    const member = (await (await owner.context.request.get(access)).json()).members.find(row => row.email === 'pilot-dev@example.invalid')
    assert.equal((await owner.context.request.put(`${access}/members/${member.id}`, { headers: { 'X-CSRF': owner.csrfToken },
      data: { role: 'Developer', revision: member.revision, canBuild: false, canPublish: false } })).status(), 200)
    await proveAzureApplications({ owner, outsider: contoso, reader, org, portalUrl, directory, fixture, until, docker, localImages })
    break qualification
  }
  if (designPilot) {
    const {proveDesign}=await import('./design-only.mjs')
    await proveDesign({owner,other:contoso,org:owner.project.organizationId,portalUrl,directory,docker,localImages,
      publish:async result=>{
        assert.equal(provider,'Sqlite')
        const {DatabaseSync}=await import('node:sqlite')
        const db=new DatabaseSync(sqlite,{enableForeignKeyConstraints:false})
        const now=new Date().toISOString().replace('T',' ').replace('Z','')
        try {
          db.prepare('INSERT INTO Operations (OrganizationId,ProjectId,Id,PackageId,Kind,Status,InputJson,ResultJson,CreatedUtc,CompletedUtc) VALUES (?,?,?,?,2,2,?,?,?,?)')
            .run(owner.project.organizationId.toUpperCase(),owner.project.id.toUpperCase(),crypto.randomUUID().toUpperCase(),crypto.randomUUID().toUpperCase(),
              '{}',JSON.stringify(result),now,now)
        } finally {db.close()}
      },
      withoutServer:async()=>{
        await stop(portal,'SIGKILL')
        const {WebServers__Directory,...environment}=portalEnvironment
        portal=start('Portal',portalPort,environment)
        await checkHttp(portalUrl+'/health')
      }})
    break qualification
  }
  if (hostingPilot) {
    const org=owner.project.organizationId
    if (process.env.PACKBOAT_PILOT_SUBNET_SERVICES)
      docker('network','create','--driver','bridge','--label','io.packboat.services='+org,
        '--subnet',process.env.PACKBOAT_PILOT_SUBNET_SERVICES,'packboat-services-'+org.replaceAll('-',''))
    serviceNetworks.push(org)
    const {proveHosting}=await import('./local-web-hosting.mjs')
    await proveHosting({owner,other:contoso,signIn,org,portalUrl,directory,gateway,docker,containers,localImages,until,
      restart:async()=>{
        await stop(runner,'SIGKILL')
        runner=start('Runner',runnerPort,runnerEnv)
        await checkHttp(runnerUrl+'/health')
      }})
    break qualification
  }
  if (process.argv.includes('--local-kubernetes')) {
    const org = owner.project.organizationId
    assert.ok(!cloud && process.argv.includes('--application-definitions'))
    const { prepareNamespace } = await import('./local-kubernetes.mjs')
    kubernetes = await prepareNamespace({root,registry,repositoryHost,org,docker,directory})
    kubernetes.restart = async () => {
      await stop(runner,'SIGKILL')
      runner = start('Runner',runnerPort,{...runnerEnv,...kubernetes.env})
      await checkHttp(runnerUrl+'/health')
    }
    await kubernetes.restart()
  }
  if (process.argv.includes('--workspace-resources') || process.argv.includes('--saved-resource') || process.argv.includes('--database-grants') || process.argv.includes('--shared-connections')) {
    const { proveResources } = await import('./workspace-resources.mjs')
    const org = owner.project.organizationId
    if (process.env.PACKBOAT_PILOT_SUBNET_SERVICES)
      docker('network','create','--driver','bridge','--label','io.packboat.services=' + org,
        '--subnet',process.env.PACKBOAT_PILOT_SUBNET_SERVICES,'packboat-services-' + org.replaceAll('-',''))
    serviceNetworks.push(org)
    await proveResources({ owner, kubernetes, other:contoso, org, portalUrl, directory, docker, containers, localImages, volumes,
      newBuilder: async () => {
        const invitation = await command(owner, `/api/orgs/${org}/invitations`, {email:'pilot-dev@example.invalid'})
        assert.equal(invitation.status(),201)
        const builder = await login('pilot-dev')
        assert.equal((await command(builder,redeemPath,{token:(await invitation.json()).token})).status(),200)
        return builder
      },
      newOwner: () => login('pilot-owner@example.invalid'),
      restartRunner: kubernetes?.restart ?? (async () => {
        await stop(runner, 'SIGKILL')
        runner = start('Runner', runnerPort, runnerEnv)
        await checkHttp(runnerUrl + '/health')
      }) })
    break qualification
  }
  if (guidedPilot) {
    const { guidedComposer } = await import('./guided-composer.mjs')
    const org = owner.project.organizationId
    if (process.env.PACKBOAT_PILOT_SUBNET_SERVICES)
      docker('network','create','--driver','bridge','--label','io.packboat.services=' + org,
        '--subnet',process.env.PACKBOAT_PILOT_SUBNET_SERVICES,'packboat-services-' + org.replaceAll('-',''))
    serviceNetworks.push(org)
    const preview=()=>guidedComposer({owner,kubernetes,org,portalUrl,directory,docker,containers,localImages,volumes,until,login})
    if (requirementsImport && process.argv.includes('--keep-preview') && !kubernetes) {
      const { proveConnectionChange } = await import('./requirements-import.mjs')
      await proveConnectionChange({ owner, portalUrl, root, directory, authority:workbenchAuthority, token:common.Runner__Token, preview })
    } else await preview()
    break qualification
  }
  if (process.argv.includes('--application-composer') || process.argv.includes('--application-definitions')) {
    const { proveComposer } = await import('./application-composer.mjs')
    const org = owner.project.organizationId
    if (process.env.PACKBOAT_PILOT_SUBNET_SERVICES)
      docker('network','create','--driver','bridge','--label','io.packboat.services=' + org,
        '--subnet',process.env.PACKBOAT_PILOT_SUBNET_SERVICES,'packboat-services-' + org.replaceAll('-',''))
    serviceNetworks.push(org)
    const restartRunner = async () => {
      await stop(runner,'SIGKILL')
      runner = start('Runner',runnerPort,runnerEnv)
      await checkHttp(runnerUrl+'/health')
    }
    let existingBuilder
    const newBuilder = async () => {
      if (existingBuilder) return existingBuilder
      const invitation = await command(owner, `/api/orgs/${org}/invitations`, {email:'pilot-dev@example.invalid'})
      assert.equal(invitation.status(),201)
      const builder = await login('pilot-dev')
      assert.equal((await command(builder,redeemPath,{token:(await invitation.json()).token})).status(),200)
      existingBuilder = builder
      return builder
    }
    await proveComposer({ owner, other:contoso, org, portalUrl, directory, docker, containers, localImages, kubernetes, restartRunner, newBuilder })
    break qualification
  }
  if (process.argv.includes('--docker-hub')) {
    const { proveDockerHub } = await import('./docker-hub.mjs')
    await proveExternalImage({ owner, other:contoso, portalUrl, repositoryHost, registry, docker, until, localImages, containers, directory })
    const { proveContainerServices } = await import('./container-services.mjs')
    const org = owner.project.organizationId
    const sources = await (await owner.context.request.get(portalUrl + '/api/orgs/' + org + '/runtime/sources')).json()
    const source = sources.sources.find(item => item.id === 'local')
    assert.equal(source.registry, repositoryHost)
    const tag = repositoryHost + '/' + source.namespace + '/harbor-notes:1.0'
    localImages.push(tag)
    docker('build','--provenance=false','-t',tag,'samples/harbor-notes')
    docker('push',tag)
    if (process.env.PACKBOAT_PILOT_SUBNET_SERVICES)
      docker('network','create','--driver','bridge','--label','io.packboat.services=' + org,
        '--subnet',process.env.PACKBOAT_PILOT_SUBNET_SERVICES,'packboat-services-' + org.replaceAll('-',''))
    serviceNetworks.push(org)
    await proveDockerHub({ owner, portalUrl, directory, docker, containers, volumes,
      withMongo: context => proveContainerServices({ ...context, owner, other:contoso, directory, docker, containers, volumes }) })
    break qualification
  }
  if (workbenchPostgres) {
    assert.equal(provider, 'Sqlite')
    const { proveWorkbenchPostgres } = await import('./workbench-postgresql.mjs')
    await proveWorkbenchPostgres({ owner, other:contoso, portalUrl, docker, run, until, containers, volumes, directory,
      authorityDirectory:workbenchAuthority })
    break qualification
  }
  if (connectionChange || process.argv.includes('--essentials-placement-promotion')) {
    assert.equal(provider, 'Sqlite')
    const org = owner.project.organizationId
    const access = `/api/orgs/${org}/access`
    const invitation = await command(owner, `/api/orgs/${org}/invitations`, {email:'pilot-dev@example.invalid'})
    assert.equal(invitation.status(), 201)
    const reader = await login('pilot-dev')
    const {token} = await invitation.json()
    assert.equal((await command(reader, redeemPath, {token})).status(), 200)
    const {members} = await (await owner.context.request.get(portalUrl + access)).json()
    const membership = members.find(member => member.email === 'pilot-dev@example.invalid')
    assert.equal((await owner.context.request.put(portalUrl + access + '/members/' + membership.id, {
      headers:{'X-CSRF':owner.csrfToken}, data:{role:'Developer',revision:membership.revision,canBuild:false,canPublish:false},
    })).status(), 200)
    if (connectionChange) {
      const { proveConnectionChange } = requirementsImport ? await import('./requirements-import.mjs') : await import('./connection-change.mjs')
      await proveConnectionChange({ owner, reader, other:contoso, portalUrl, root, directory, authority:workbenchAuthority, token:common.Runner__Token })
      break qualification
    }
    const { proveEssentialsPlacementPromotion } = await import('./essentials-placement-promotion.mjs')
    await proveEssentialsPlacementPromotion({ owner, reader, other:contoso, portalUrl, docker, until, containers, volumes, directory })
    break qualification
  }
  if (process.argv.includes('--workspace-navigation')) {
    const {seedOperationsInventory} = await import('./operations-inspector.mjs')
    const fixture = await seedOperationsInventory({owner,portalUrl})
    const invite = await command(owner, `/api/orgs/${fixture.organizationId}/invitations`, {email:'acme-dev@example.invalid'})
    assert.equal(invite.status(), 201)
    const member = await login('acme-dev')
    assert.equal((await command(member, redeemPath, {token:(await invite.json()).token})).status(), 200)
    const access = portalUrl + `/api/orgs/${fixture.organizationId}/access`
    const {members} = await (await owner.context.request.get(access)).json()
    const reader = members.find(row => row.email === 'acme-dev@example.invalid')
    const restricted = await owner.context.request.put(access + '/members/' + reader.id, {
      headers:{'X-CSRF':owner.csrfToken}, data:{role:'Developer',revision:reader.revision,canBuild:false,canPublish:false},
    })
    assert.equal(restricted.status(), 200)
    await provePortalWorld(owner.context, owner.project, portalUrl, directory,
      { freshOwner:() => login('pilot-owner@example.invalid'), member, docker })
    await member.context.close()
    const registryReview = await proveExternalImage({owner, other:contoso, portalUrl, repositoryHost, registry, docker, until, localImages, containers, directory, reviewOnly:true})
    const witness = resolve(directory,'task-first-workspace.json')
    const result = JSON.parse(await readFile(witness,'utf8'))
    await writeFile(witness,JSON.stringify({...result, registryReview},null,2)+'\n')
    break qualification
  }
  const operationsInspector = process.argv.includes('--operations-inspector')
  const environmentOverview = process.argv.includes('--environment-overview')
  const layeredMap = process.argv.includes('--layered-map')
  const focusedOperations = operationsInspector || environmentOverview || layeredMap
  const externalDraft = focusedOperations ? undefined : await proveExternalImage({ owner, other: contoso, portalUrl, repositoryHost, registry, docker, until, localImages, containers, directory })
  if (!focusedOperations && !process.argv.includes('--monitoring-kuma')) await proveOrchardMarketplace({ owner, other:contoso, portalUrl, provider, docker, until, containers, volumes, directory })
  assert.equal(owner.project.organizationId, ownerInvite.organizationId)
  assert.equal((await command(operator, replacePath, { email: orgBody.ownerEmail })).status(), 404)
  assert.equal((await command(owner, redeemPath, { token: ownerInvite.token })).status(), 410)
  assert.equal((await command(owner, `/api/orgs/${contoso.project.organizationId}/invitations`, { email: orgBody.ownerEmail })).status(), 404)

  const invitePath = `/api/orgs/${owner.project.organizationId}/invitations`
  const unverifiedResponse = await command(owner, invitePath, { email: 'pilot-unverified@example.invalid' })
  assert.equal(unverifiedResponse.status(), 201)
  const unverifiedInvite = await unverifiedResponse.json()
  const unverified = await login('pilot-unverified')
  assert.equal((await command(unverified, previewPath, { token: unverifiedInvite.token })).status(), 403)
  assert.equal((await command(unverified, redeemPath, { token: unverifiedInvite.token })).status(), 403)
  assert.deepEqual(await (await unverified.context.request.get(portalUrl + '/api/projects')).json(), [])

  const expiredResponse = await command(owner, invitePath, { email: 'pilot-dev@example.invalid' })
  assert.equal(expiredResponse.status(), 201)
  const expiredInvite = await expiredResponse.json()
  await expireInvitation(expiredInvite.id)
  await openPage(owner.page, 'Settings', 'People and access')
  const pending = owner.page.getByRole('region', { name: 'Pending invitations' })
  const unverifiedRow = pending.getByRole('listitem', { name: 'pilot-unverified@example.invalid' })
  await unverifiedRow.getByRole('button', { name: 'Revoke', exact: true }).click()
  await unverifiedRow.getByRole('button', { name: 'Revoke invitation', exact: true }).click()
  await unverifiedRow.waitFor({ state: 'detached' })
  assert.equal((await command(unverified, redeemPath, { token: unverifiedInvite.token })).status(), 410)
  await owner.page.getByLabel('Invitee email').fill('pilot-dev@example.invalid')
  await owner.page.getByRole('button', { name: 'Create invitation' }).click()
  const developerLink = await owner.page.getByLabel('Invitation link').inputValue()
  const invitee = await login('pilot-dev', developerLink)
  assert.equal((await command(invitee, previewPath, { token: expiredInvite.token })).status(), 410)
  assert.equal((await command(invitee, redeemPath, { token: expiredInvite.token })).status(), 410)
  assert.deepEqual(await (await invitee.context.request.get(portalUrl + '/api/projects')).json(), [])
  const developerToken = new URLSearchParams(new URL(developerLink).hash.slice(1)).get('invite')
  assert.equal((await invitee.context.request.post(portalUrl + redeemPath, { data: { token: developerToken } })).status(), 400)
  await invitee.page.getByRole('button', { name: 'Accept invitation' }).click()
  const developer = await workspace(invitee, orgBody.name)
  await developer.page.getByLabel('Appearance').selectOption('dark')

  assert.equal((await command(developer, redeemPath, { token: developerToken })).status(), 410)
  assert.equal((await command(developer, invitePath, { email: orgBody.ownerEmail })).status(), 403)
  const memberships = await (await developer.context.request.get(portalUrl + '/api/organizations')).json()
  assert.deepEqual(memberships, [{ id: developer.project.organizationId, name: orgBody.name, slug: 'pilot-eng', role: 'Developer', canBuild: true, canPublish: true }])
  console.log(`${provider}: operator, owner and developer onboarding passed, with expired, reused, wrong-account, and unverified links covered.`)
  if (environmentOverview || layeredMap) {
    if (environmentOverview) {
      const access = portalUrl + `/api/orgs/${developer.project.organizationId}/access`
      const { members } = await (await owner.context.request.get(access)).json()
      const reader = members.find(row => row.email === 'pilot-dev@example.invalid')
      assert.equal((await owner.context.request.put(access + '/members/' + reader.id, {
        headers: { 'X-CSRF': owner.csrfToken },
        data: { role: 'Developer', revision: reader.revision, canBuild: false, canPublish: false },
      })).status(), 200)
      const [organization] = await (await developer.context.request.get(portalUrl + '/api/organizations')).json()
      assert.equal(organization.canBuild, false)
      assert.equal(organization.canPublish, false)
    }
    const actors = {owner, developer, outsider:contoso, portalUrl, directory}
    const {seedOperationsInventory} = await import('./operations-inspector.mjs')
    const fixture = {...actors,...await seedOperationsInventory(actors)}
    if (layeredMap) await (await import('./layered-environment-map.mjs')).verifyLayeredEnvironmentMap(fixture)
    else await (await import('./environment-overview.mjs')).verifyEnvironmentOverview(fixture)
    break qualification
  }
  if (operationsInspector) {
    await (await import('./operations-inspector.mjs')).proveOperationsInspector({owner, developer, outsider:contoso, portalUrl, directory})
    break qualification
  }
  const proveKuma = restartWorker => import('./monitoring-kuma.mjs').then(({proveKumaRecovery}) =>
    proveKumaRecovery({owner,developer,portalUrl,externalDraft,project:developer.project,
      signInOwner: () => login('pilot-owner@example.invalid'),restartWorker,docker,directory,until}))
  if (process.argv.includes('--monitoring-kuma')) {
    await proveKuma(async () => {
      await stop(worker, 'SIGKILL')
      start('Worker', workerPort, monitoringEnv, 'Worker-kuma-restarted')
      await checkHttp('http://127.0.0.1:' + workerPort + '/health')
    })
    break qualification
  }
  const observation = await proveConnectedServiceRuns({owner, developer, outsider:contoso, portalUrl})
  const { proveOwnerRecordReview, proveConnectedServiceViews } = await import('./connected-service-views.mjs')
  const ownerReview = await owner.context.newPage()
  const memberReview = await developer.context.newPage()
  try {
    await proveOwnerRecordReview({page:ownerReview,owner,portalUrl,observation})
    await proveConnectedServiceViews({page:memberReview,portalUrl,
      organization:developer.project.organizationId,project:developer.project.id,observation,directory})
    const drill = JSON.parse(await readFile(new URL('../docs/reviews/orchard-severity/observation.json', import.meta.url), 'utf8'))
    const scope = {portalUrl, organization:developer.project.organizationId, project:developer.project.id, drill}
    await publishDrill({page:ownerReview, ...scope, expectedStatus:201})
    await proveOrchardSeverity({page:memberReview, ...scope, legacy:observation, directory})
  } finally { await Promise.all([ownerReview.close(),memberReview.close()]) }
  if (process.argv.includes('--connected-services')) break qualification
  await provePortalWorld(developer.context, developer.project, portalUrl, directory)
  const opId = page => new URL(page.url()).searchParams.get('operation')
  const proveAuthority = (projectLaunch = null) => import('./monitoring-authority.mjs').then(({proveMonitoringAuthority}) =>
    proveMonitoringAuthority({ owner, developer, portalUrl, project:developer.project, externalDraft, projectLaunch, docker, directory, until, dispatchGate, repositoryHost, localImages }))
  if (process.argv.includes('--monitoring-authority')) { await proveAuthority(); break qualification }
  if (process.argv.includes('--monitoring')) {
    let runtimeWorker = worker
    await (await import('./connected-monitoring.mjs')).proveMonitoring({
      owner, developer, outsider:contoso, portalUrl, project:developer.project, direct:externalDraft, docker, directory, until, observationGate,
      signInOwner: () => login('pilot-owner@example.invalid'),
      restartWorker: async () => {
        await stop(runtimeWorker, 'SIGKILL')
        runtimeWorker = start('Worker', workerPort, monitoringEnv, 'Worker-monitoring-restarted')
        await checkHttp('http://127.0.0.1:' + workerPort + '/health')
      },
    })
    break qualification
  }
  const waitStatus = (actor, id, status = 'Succeeded') => until(async () => {
    const response = await actor.context.request.get(actor.api + '/operations/' + id)
    if (!response.ok()) return
    const operation = await response.json()
    if (operation.status === 'Failed') throw new TerminalOperationError(operation.error ?? 'Operation failed')
    return operation.status === status ? operation : null
  }, `Operation ${id} did not reach ${status}`)
  const waitNewOperation = (actor, prior) =>
    until(() => opId(actor.page) && opId(actor.page) !== prior && opId(actor.page), 'Browser did not navigate to the operation')

  const unknown = await developer.context.request.post(`${developer.api}/packages/from-feed`, {
    headers: { 'X-CSRF': developer.csrfToken }, data: { packageId: 'Acme.Hello', version: '0.2.0' },
  })
  assert.equal(unknown.status(), 404)
  assert.deepEqual(await developer.page.getByRole('navigation', { name: 'Packboat', exact: true }).locator('.pb-tree-area > a').allTextContents(),
    ['Applications', 'Build', 'Environments', 'Settings'])
  const projectViews = developer.page.getByRole('navigation', { name: 'Service pages', exact: true })
  assert.deepEqual(await projectViews.getByRole('link').allTextContents(), ['Build plan', 'Packages', 'Builds', 'Candidates', 'Build and publish', 'Releases'])
  const currentProjectView = () => projectViews.locator('[aria-current="page"]').innerText()
  await developer.page.getByRole('link', { name: 'Add packages' }).click()
  await developer.page.getByRole('heading', { name: 'Build plan', exact: true }).waitFor()
  await developer.page.getByRole('heading', { name: 'Find packages', exact: true }).waitFor()
  assert.equal(await currentProjectView(), 'Build plan')
  await projectViews.getByRole('link', { name: 'Packages', exact: true }).click()
  await developer.page.getByRole('heading', { name: 'Packages', exact: true }).waitFor()
  await developer.page.getByLabel('Package ID').fill('Acme.Hello')
  await developer.page.getByLabel('Version', { exact: true }).fill('0.1.0')
  await developer.page.getByRole('button', { name: 'Review feed build plan' }).click()
  const planId = await waitNewOperation(developer, null)
  const plan = await waitStatus(developer, planId)
  assert.ok(plan.result.plan.packages.some(pkg => pkg.id.toLowerCase() === 'acme.hello' && pkg.version === '0.1.0'))
  assert.match(plan.result.plan.baseImageDigest, /@sha256:[a-f0-9]{64}$/)
  assert.equal(await currentProjectView(), 'Build plan')
  const planDetails = developer.page.getByRole('region', { name: 'Operation details' })
  await planDetails.getByRole('heading', { name: 'Image ingredients' }).waitFor()
  assert.ok(await planDetails.getByText('Acme.Hello', { exact: true }).isVisible())
  const dependencies = planDetails.getByRole('heading', { name: /Resolved dependencies/ })
  assert.ok(!await dependencies.isVisible())
  await planDetails.getByText('Technical details', { exact: true }).click()
  await dependencies.waitFor()
  await planDetails.getByText(plan.result.plan.baseImageDigest, { exact: true }).waitFor()
  await planDetails.getByRole('link', { name: 'Download build inputs' }).waitFor()
  const inputZip = await developer.context.request.get(developer.api + '/operations/' + planId + '/inputs')
  assert.equal(inputZip.status(), 200)
  const download = resolve(directory, 'approved-inputs.zip')
  await writeFile(download, await inputZip.body())
  const source = JSON.parse(run(['unzip', '-p', download, 'package-source.json']))
  assert.equal(source.sourceFeed, feedOrigin + '/v3/index.json')
  const [locked] = JSON.parse(run(['unzip', '-p', download, 'recipe.lock.json'])).targets
  assert.deepEqual(locked.providedPackages, { 'CShells.Abstractions': '0.0.36', 'CShells.AspNetCore.Abstractions': '0.0.36' })
  for (const [id, version] of Object.entries(locked.providedPackages)) {
    assert.equal(locked.nuGetLock.dependencies['net10.0'][id].resolved, version)
    assert.ok(!locked.packages.some(pkg => pkg.id.toLowerCase() === id.toLowerCase()))
    assert.ok(run(['unzip', '-Z1', download]).includes('feed/' + id.toLowerCase() + '.' + version + '.nupkg'))
  }
  assert.match(plan.result.plan.basePlatformDigest, /^sha256:[a-f0-9]{64}$/)
  assert.ok(!run(['unzip', '-p', download, 'NuGet.Config']).includes(feedToken))
  for (const target of [developer.api, contoso.api]) {
    for (const suffix of ['', '/logs', '/inputs'])
      assert.equal((await contoso.context.request.get(target + '/operations/' + planId + suffix)).status(), 404)
    assert.equal((await contoso.context.request.post(target + '/builds/' + planId,
      { headers: { 'X-CSRF': contoso.csrfToken } })).status(), 404)
  }
  assert.equal((await fetch(developer.api + '/operations/live')).status, 401)
  assert.equal((await contoso.context.request.get(developer.api + '/operations/live')).status(), 404)
  const foreignSnapshot = await contoso.page.evaluate(url => new Promise((resolve, reject) => {
    const source = new EventSource(url)
    const timeout = window.setTimeout(() => {
      source.close()
      reject(new Error('The project feed did not return a snapshot.'))
    }, 5000)
    source.addEventListener('work', event => {
      window.clearTimeout(timeout)
      source.close()
      resolve(JSON.parse(event.data))
    })
  }), `${contoso.api}/operations/live?operation=${planId}&log=true`)
  assert.deepEqual(foreignSnapshot, { items: [], selected: null, log: null })
  assert.equal((await developer.context.request.post(developer.api + '/builds/' + planId)).status(), 400)

  const desktopViewport = developer.page.viewportSize()
  await developer.page.setViewportSize({ width: 390, height: 844 })
  await developer.page.getByRole('button', { name: 'Build image' }).waitFor()
  assert.ok(await developer.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  await developer.page.setViewportSize(desktopViewport)
  await developer.page.getByRole('button', { name: 'Build image' }).click()
  const buildId = await waitNewOperation(developer, planId)
  assert.equal(await currentProjectView(), 'Builds')
  const executionId = await until(async () => {
    const value = (await readFile(marker, 'utf8')).trim()
    return /^[a-f0-9]{32}$/.test(value) && value
  }, 'The worker did not reach the crash failpoint')
  const id = value => value.replaceAll('-', '')
  const jobs = resolve(artifacts, id(developer.project.organizationId), id(developer.project.id), 'jobs')
  const jobDir = resolve(jobs, id(buildId))
  const runnerResponse = await fetch(`${runnerUrl}/jobs/${developer.project.organizationId}/${developer.project.id}/${buildId}`,
    { headers: { Authorization: 'Bearer ' + token } })
  assert.equal(runnerResponse.status, 200)
  assert.equal((await runnerResponse.json()).executionId, executionId)
  assert.equal(executionId, id(buildId))
  assert.equal((await waitStatus(developer, buildId, 'Queued')).externalExecutionId, null)
  const liveWork = developer.page.getByRole('region', { name: 'Live work' })
  await liveWork.getByText('1 queued · 0 executing', { exact: true }).waitFor()
  await liveWork.getByText('Waiting for worker', { exact: true }).waitFor()
  await until(async () => { await access(resolve(jobDir, 'started.json')); return true }, 'The runner did not start the build')
  const started = await readFile(resolve(jobDir, 'started.json'), 'utf8')

  await stop(worker, 'SIGKILL')
  const restartedWorker = start('Worker', workerPort, workerEnv, 'Worker-restarted')
  const executing = await waitStatus(developer, buildId, 'Running')
  assert.equal(executing.externalExecutionId, executionId)
  const badge = developer.page.getByTestId('operation-status')
  await badge.getByText('Verifying image', { exact: true }).waitFor()
  await developer.page.getByText('View operation logs', { exact: true }).click()
  const log = developer.page.getByLabel('Live operation log')
  await log.getByText('Verifying the image with networking disabled.', { exact: false }).waitFor()
  const planInputForQueue = JSON.parse(await readFile(resolve(jobs, id(planId), 'accepted.json'), 'utf8'))
  const queuedResponse = await developer.context.request.post(`${developer.api}/plans/${planInputForQueue.packageId}`,
    { headers: { 'X-CSRF': developer.csrfToken } })
  assert.equal(queuedResponse.status(), 202)
  const { id: queuedId } = await queuedResponse.json()
  await liveWork.getByText('1 queued · 1 executing', { exact: true }).waitFor()
  await liveWork.getByText('Waiting for runner', { exact: true }).waitFor()
  await developer.page.reload()
  await badge.getByText('Verifying image', { exact: true }).waitFor()
  await liveWork.getByText('1 queued · 1 executing', { exact: true }).waitFor()

  await writeFile(releaseVerification, 'ready')
  const build = await waitStatus(developer, buildId)
  assert.equal(build.externalExecutionId, executionId)
  await checkRivetlineBuild(resolve(jobs, id(planId)), jobDir)
  await waitStatus(developer, queuedId)
  await badge.getByText('Succeeded', { exact: true }).waitFor()
  await liveWork.getByText('0 queued · 0 executing', { exact: true }).waitFor()
  assert.equal(await readFile(resolve(jobDir, 'started.json'), 'utf8'), started)
  assert.equal((await readdir(jobs)).length, 3)
  assert.equal((await contoso.context.request.get(developer.api + '/operations/' + buildId + '/logs')).status(), 404)

  await developer.page.getByRole('button', { name: 'Publish candidate' }).click()
  const publishId = await waitNewOperation(developer, buildId)
  assert.equal(await currentProjectView(), 'Candidates')
  const publication = await waitStatus(developer, publishId)
  const image = publication.result.image
  // A member who may build can also compose with the result. Another organization can't see it.
  const buildsUrl = portalUrl + '/api/orgs/' + owner.project.organizationId + '/runtime/applications/builds'
  const builds = await (await developer.context.request.get(buildsUrl)).json()
  assert.equal((await contoso.context.request.get(buildsUrl)).status(), 404)
  assert.equal(builds.find(build => build.id === developer.project.id)?.digest, publication.result.digest)
  assert.match(image, /@sha256:[a-f0-9]{64}$/)
  localImages.push(image, image.split('@')[0] + ':candidate-' + id(buildId), 'nuplane-local/candidate:' + id(buildId))
  await developer.page.getByTestId('candidate-commands').waitFor()
  await developer.page.reload()
  await developer.page.getByTestId('candidate-commands').waitFor()
  await developer.page.getByRole('link', { name: 'View source build', exact: true }).click()
  assert.equal(await currentProjectView(), 'Builds')
  assert.equal(opId(developer.page), buildId)
  await developer.page.getByRole('link', { name: 'Review source plan', exact: true }).click()
  assert.equal(await currentProjectView(), 'Build plan')
  assert.equal(opId(developer.page), planId)
  await developer.page.goBack()
  await developer.page.goBack()
  await developer.page.getByTestId('candidate-commands').waitFor()
  await projectViews.getByRole('link', { name: 'Builds', exact: true }).click()
  await developer.page.getByRole('button', { name: 'Publish candidate' }).waitFor()
  assert.equal(opId(developer.page), null)
  await projectViews.getByRole('link', { name: 'Candidates', exact: true }).click()
  await developer.page.getByTestId('candidate-commands').waitFor()
  assert.equal(opId(developer.page), null)
  assert.equal(await developer.page.getByLabel('Appearance').inputValue(), 'dark')
  const badgeTheme = await developer.page.getByTestId('operation-status').locator('.work-badge')
    .evaluate(badge => getComputedStyle(badge).backgroundColor)
  assert.equal(badgeTheme, 'rgb(36, 76, 64)')
  assert.equal(await developer.page.getByRole('link', { name: 'Open sample endpoint' }).getAttribute('href'), 'http://127.0.0.1:8080/demo/hello')
  const signedOutDeepLink = await login('pilot-dev', `${portalUrl}?project=${developer.project.id}&operation=${publishId}`)
  try {
    await signedOutDeepLink.page.getByRole('heading', { name: 'Published candidate' }).waitFor()
    await signedOutDeepLink.page.waitForURL(url => url.searchParams.get('view') === 'candidates')
    assert.match(await signedOutDeepLink.page.getByTestId('candidate-commands').innerText(), new RegExp(image.split('@')[1]))
  } finally { await signedOutDeepLink.context.close() }
  assert.ok((await developer.page.getByTestId('candidate-commands').textContent()).includes(image))

  docker('pull', image)
  const sample = container('-p', '127.0.0.1::8080', image)
  const endpoint = `http://127.0.0.1:${publishedPort(sample, 8080)}/demo/hello`
  const output = await until(async () => {
    const response = await fetch(endpoint)
    return response.ok && await response.text()
  }, 'The published digest did not serve its sample HTTP route')
  assert.equal(output, 'Hello from the Nuplane developer portal.')
  console.log(`${provider}: live queue, execution stages and logs, tenant isolation, worker recovery, and digest-pinned HTTP response passed.`)

  await projectViews.getByRole('link', { name: 'Build and publish' }).click()
  const releaseWorkshop = developer.page.getByRole('region', { name: 'Build and publish' })
  const registryStation = releaseWorkshop.locator('.workshop-registry-station')
  const berthApi = developer.api + '/berth'
  const launchesApi = berthApi + '/launches'
  async function readLaunchJson(actor, url) {
    const response = await actor.context.request.get(url)
    assert.equal(response.status(), 200, url)
    return response.json()
  }
  assert.deepEqual(await readLaunchJson(developer, launchesApi), [])
  assert.equal((await contoso.context.request.get(berthApi)).status(), 404)
  await registryStation.getByRole('button', { name: 'View images', exact: true }).click()
  const cargo = releaseWorkshop.getByRole('region', { name: 'Published images' })
  await cargo.getByRole('status').getByText('Available in registry', { exact: true }).waitFor()
  const launchRequests = []
  const captureLaunch = req => { if (req.url() === berthApi && req.method() === 'POST') launchRequests.push(req.postDataJSON()) }
  developer.page.on('request', captureLaunch)
  const crate = cargo.getByRole('button', { pressed: true })
  const review = cargo.getByRole('heading', { name: 'Review launch' })
  const digest = image.split('@')[1]
  await cargo.getByLabel('Search images').fill(digest)
  assert.ok((await crate.textContent()).includes('0.1.0'))
  await cargo.getByRole('button', { name: 'Launch container', exact: true }).click()
  await review.waitFor()
  const reviewForm = cargo.getByRole('form', { name: 'Review launch' })
  assert.equal(await reviewForm.getByText(image, { exact: true }).count(), 1)
  const directPort = await reviewForm.getByLabel('Container port').inputValue()
  const directPath = await reviewForm.getByLabel('App path').inputValue()
  await cargo.getByRole('button', { name: 'Cancel' }).click()
  const berthArt = releaseWorkshop.locator('.workshop-berth-art')
  await registryStation.getByText('Drag selected image · ' + digest.slice(7, 19)).waitFor()
  await registryStation.dragTo(berthArt, { steps: 15 })
  await review.waitFor()
  assert.equal(await reviewForm.getByText(image, { exact: true }).count(), 1)
  await reviewForm.getByRole('button', { name: 'Cancel' }).click()
  // Keep the row and its drop target visible before pressing the mouse; scrolling between
  // mousedown and the first move prevents Chrome from starting a native drag.
  await crate.evaluate(element => element.scrollIntoView({ block: 'end', behavior: 'instant' }))
  await crate.dragTo(berthArt, { steps: 15 })
  await review.waitFor()
  assert.equal(await reviewForm.getByText(image, { exact: true }).count(), 1)
  assert.equal(await reviewForm.getByLabel('Container port').inputValue(), directPort)
  assert.equal(await reviewForm.getByLabel('App path').inputValue(), directPath)
  const reviewedName = await cargo.getByText('Container name ·').innerText()
  const reviewedPath = '/demo/hello?probe=review'
  await cargo.getByLabel('App path').fill(reviewedPath)
  await developer.page.reload()
  await review.waitFor()
  assert.equal(await cargo.getByLabel('App path').inputValue(), reviewedPath)
  assert.equal(await cargo.getByText('Container name ·').innerText(), reviewedName)
  assert.equal(launchRequests.length, 0)
  await releaseWorkshop.screenshot({ path: resolve(directory, 'cargo-launch-review.png'), animations: 'disabled' })
  assert.equal((await (await developer.context.request.get(berthApi)).json()).run, null)
  const launchResponse = developer.page.waitForResponse(response => response.url() === berthApi && response.request().method() === 'POST')
  await cargo.getByRole('button', { name: 'Launch', exact: true }).click()
  const launched = await launchResponse
  assert.equal(launched.status(), 202, await launched.text())
  const acceptedRun = await launched.json()
  assert.equal(acceptedRun.image, image)
  assert.equal(launchRequests.length, 1)
  const reviewedLaunch = { id: acceptedRun.launch.id, publicationId: publishId, containerPort: Number(directPort), appPath: reviewedPath }
  assert.deepEqual(launchRequests[0], reviewedLaunch)
  assert.deepEqual(acceptedRun.launch, reviewedLaunch)
  const recordUrl = launchesApi + '/' + reviewedLaunch.id
  developer.page.off('request', captureLaunch)
  const berthContainer = `packboat-${id(developer.project.organizationId)}-${id(developer.project.id)}-${id(acceptedRun.launch.id)}`
  containers.unshift(berthContainer)
  const berthInspector = releaseWorkshop.getByRole('region', { name: 'Local runtime', exact: true })
  const appLink = berthInspector.getByRole('link', { name: 'Open app', exact: true })
  await appLink.waitFor()
  const appHref = await appLink.getAttribute('href')
  assert.match(appHref, /^http:\/\/127\.0\.0\.1:[0-9]+\/demo\/hello\?probe=review$/)
  assert.equal(await until(async () => {
    const response = await fetch(appHref)
    return response.ok && await response.text()
  }, 'The launched container did not serve the sample endpoint'), 'Hello from the Nuplane developer portal.')
  const reviewPage = await developer.context.newPage()
  const reviewUrl = `${portalUrl}?view=harbor-review&organization=${developer.project.organizationId}&project=${developer.project.id}`
  await reviewPage.setViewportSize({ width: 1440, height: 1000 })
  await reviewPage.goto(reviewUrl)
  const projectRuntime = reviewPage.getByRole('region',{name:'Project runtime receipt',exact:true})
  await projectRuntime.getByText('Running',{exact:true}).waitFor()
  assert.equal(new URL(reviewPage.url()).searchParams.get('view'),'project-runtime')
  assert.equal(await projectRuntime.getByRole('link',{name:'Open app'}).getAttribute('href'),appHref)
  const ready = docker('inspect','--format','{{if .State.Health}}{{.State.Health.Status}}{{end}}',berthContainer)
  await projectRuntime.getByText(ready ? `Health: ${ready}` : 'Readiness unknown',{exact:true}).waitFor()
  await projectRuntime.getByRole('button',{name:'View logs'}).click()
  await projectRuntime.getByLabel('Container logs').filter({hasText:'Now listening'}).waitFor()
  await projectRuntime.getByRole('button',{name:'Config'}).click()
  await projectRuntime.getByText(acceptedRun.launch.id,{exact:true}).waitFor()
  await projectRuntime.getByRole('button',{name:'Overview'}).click()
  await projectRuntime.getByText(acceptedRun.image.split('@')[1].slice(0,20)+'…',{exact:true}).click()
  await projectRuntime.getByText(acceptedRun.image.split('@')[1],{exact:true}).waitFor()
  assert.equal(await reviewPage.locator('.harbor-map,.pb-world').count(),0)
  await reviewPage.setViewportSize({width:320,height:844})
  assert.ok(await reviewPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  await developer.page.reload()
  await releaseWorkshop.getByRole('button', { name: 'Inspect runtime', exact: true }).click()
  assert.equal(await appLink.getAttribute('href'), appHref)
  await berthInspector.getByText('View container logs', { exact: true }).click()
  await berthInspector.getByLabel('Container logs').getByText('Now listening', { exact: false }).waitFor()
  await until(async () => {
    const health = docker('inspect', '--format', '{{if .State.Health}}{{.State.Health.Status}}{{end}}', berthContainer)
    const label = health ? `Docker health check: ${health}` : 'Application readiness unknown'
    return berthInspector.getByText(label, { exact: true }).isVisible()
  }, 'Berth did not reflect the observed Docker health check')
  assert.ok(await berthInspector.evaluate(inspector => inspector.scrollWidth <= inspector.clientWidth + 1),
    'Long container logs must fit inside the inspector without pushing commands offscreen')
  await releaseWorkshop.screenshot({ path: resolve(directory, 'berth-running.png'), animations: 'disabled' })
  const runtimeId = docker('inspect', '--format', '{{.Id}}', berthContainer)
  await berthInspector.getByRole('button', { name: 'Stop container', exact: true }).click()
  await berthInspector.getByText('Stopped', { exact: true }).waitFor()
  assert.equal((await (await developer.context.request.get(berthApi)).json()).run.launch.id, acceptedRun.launch.id)
  await projectRuntime.getByText('Stopped',{exact:true}).waitFor()
  await reviewPage.screenshot({path:resolve(directory,'project-runtime-stopped.png'),animations:'disabled'})
  await reviewPage.close()
  assert.equal(docker('inspect', '--format', '{{.State.Status}}', berthContainer), 'exited')
  assert.equal((await (await developer.context.request.get(`${developer.api}/releases/candidates/${acceptedRun.launch.publicationId}/availability`)).json()).status, 'Available')
  const replacement = await developer.context.request.post(berthApi, { headers: { 'X-CSRF': developer.csrfToken },
    data: { ...acceptedRun.launch, id: randomUUID() } })
  assert.equal(replacement.status(), 409)
  assert.equal(docker('inspect', '--format', '{{.State.Status}}', berthContainer), 'exited')
  assert.equal((await (await developer.context.request.get(berthApi)).json()).run.launch.id, acceptedRun.launch.id)
  await berthInspector.getByRole('button', { name: 'Restart container', exact: true }).click()
  await appLink.waitFor()
  const restarted = (await (await developer.context.request.get(berthApi)).json()).run
  assert.equal(restarted.launch.id, acceptedRun.launch.id)
  assert.equal(restarted.containerId, runtimeId)
  const restartedEndpoint = await appLink.getAttribute('href')
  assert.equal(await until(async () => {
    const response = await fetch(restartedEndpoint)
    return response.ok && await response.text()
  }, 'Restarted container did not serve its HTTP endpoint'), output)
  await berthInspector.getByRole('button', { name: 'Stop container', exact: true }).click()
  await berthInspector.getByText('Stopped', { exact: true }).waitFor()
  await berthInspector.getByRole('button', { name: 'Remove container', exact: true }).click()
  await berthInspector.getByRole('button', { name: 'Cancel', exact: true }).click()
  assert.equal(docker('inspect', '--format', '{{.Id}}', berthContainer), runtimeId)
  await berthInspector.getByRole('button', { name: 'Remove container', exact: true }).click()
  await berthInspector.getByRole('button', { name: 'Confirm removal', exact: true }).click()
  await berthInspector.getByText('Removed', { exact: true }).waitFor()
  assert.equal(docker('ps', '-aq', '--filter', 'id=' + runtimeId), '')
  assert.equal((await (await developer.context.request.get(`${developer.api}/releases/candidates/${acceptedRun.launch.publicationId}/availability`)).json()).status, 'Available')
  console.log(`${provider}: direct and dragged digest review, reviewed launch, HTTP and logs, refresh, stop, same-instance restart, and explicit removal passed.`)

  const secondLaunch = { ...reviewedLaunch, id: randomUUID(), appPath: '/demo/hello?visit=second' }
  const nextContainer = `packboat-${id(developer.project.organizationId)}-${id(developer.project.id)}-${id(secondLaunch.id)}`
  containers.unshift(nextContainer)
  const secondResponse = await developer.context.request.post(berthApi, { headers: { 'X-CSRF': developer.csrfToken }, data: secondLaunch })
  assert.equal(secondResponse.status(), 202, await secondResponse.text())
  const secondRun = await until(async () => {
    const { run } = await readLaunchJson(developer, berthApi)
    return run?.launch.id === secondLaunch.id && run.status === 'Running' && run
  }, 'The second launch never occupied the Berth')
  const instanceBeforeRead = docker('inspect', '--format', '{{.Id}} {{.State.StartedAt}}', nextContainer)

  const historyIds = records => records.map(({ isLatest, run }) => [isLatest, run.launch.id])
  const expectedHistory = [[true, secondLaunch.id], [false, reviewedLaunch.id]]
  for (const actor of [owner, developer]) {
    assert.deepEqual(historyIds(await readLaunchJson(actor, launchesApi)), expectedHistory)
    const latest = await readLaunchJson(actor, launchesApi + '/' + secondLaunch.id)
    assert.equal(latest.isLatest, true)
    assert.deepEqual(latest.run.launch, secondLaunch)
    assert.equal(latest.run.image, image)
    assert.equal(latest.run.containerId, secondRun.containerId)
  }
  const archived = await readLaunchJson(owner, recordUrl)
  assert.equal(archived.isLatest, false)
  assert.deepEqual(archived.run.launch, reviewedLaunch)
  assert.equal(archived.run.image, image)
  assert.equal(archived.run.containerName, berthContainer)
  assert.equal(archived.run.status, 'Removed')
  for (const url of [launchesApi, recordUrl]) {
    assert.equal((await fetch(url)).status, 401)
    assert.equal((await contoso.context.request.get(url)).status(), 404)
  }
  assert.equal((await developer.context.request.get(launchesApi + '/' + randomUUID())).status(), 404)

  const recordPage = await developer.context.newPage()
  try {
    assert.deepEqual(await (await recordPage.goto(recordUrl)).json(), archived)
    await recordPage.goto(`${portalUrl}?project=${developer.project.id}`)
    await recordPage.getByRole('heading', { name: 'hello-host', exact: true }).waitFor()
    await recordPage.goBack()
    assert.equal(recordPage.url(), recordUrl)
    assert.deepEqual(await (await recordPage.reload()).json(), archived)
  } finally { await recordPage.close() }
  assert.deepEqual(historyIds(await readLaunchJson(developer, launchesApi)), expectedHistory)
  const afterRead = (await readLaunchJson(developer, berthApi)).run
  assert.deepEqual(afterRead.launch, secondLaunch)
  assert.equal(afterRead.status, 'Running')
  assert.equal(afterRead.containerId, secondRun.containerId)
  assert.equal(docker('inspect', '--format', '{{.Id}} {{.State.StartedAt}}', nextContainer), instanceBeforeRead)
  assert.equal(docker('ps', '-aq', '--filter', 'name=^/' + berthContainer + '$'), '')
  for (const [command, status] of [['stop', 'Stopped'], ['remove', 'Removed']]) {
    const response = await developer.context.request.post(`${berthApi}/${secondLaunch.id}/${command}`, { headers: { 'X-CSRF': developer.csrfToken } })
    assert.equal(response.status(), 202, await response.text())
    await until(async () => (await readLaunchJson(developer, berthApi)).run?.status === status, `Second launch did not reach ${status}`)
  }
  assert.equal(docker('ps', '-aq', '--filter', 'id=' + secondRun.containerId), '')

  await proveWorkshopBuild(contoso, resolve(directory, 'Acme.Hello.0.1.0.nupkg'), waitNewOperation, waitStatus, localImages)

  const lockedArchive = resolve(jobs, id(queuedId), 'feed', 'acme.hello.0.1.0.nupkg')
  const originalArchive = await readFile(lockedArchive)
  await writeFile(lockedArchive, 'Invalid approved package archive')
  await developer.page.goto(`${portalUrl}?project=${developer.project.id}&operation=${queuedId}`)
  await developer.page.getByRole('button', { name: 'Build image' }).click()
  const failedBuild = await waitNewOperation(developer, queuedId)
  await badge.getByText('Failed', { exact: true }).waitFor()
  await writeFile(lockedArchive, originalArchive)
  assert.equal(await currentProjectView(), 'Builds')
  assert.equal(await planDetails.getByRole('alert').count(), 1)
  assert.equal(await planDetails.getByRole('button', { name: 'Publish candidate' }).count(), 0)
  await planDetails.getByRole('button', { name: 'Review a new plan' }).waitFor()
  await openArea(developer.page, 'Build')
  const latestBuildLink = developer.page.getByRole('link', { name: 'Latest build for hello-host Failed' })
  await latestBuildLink.waitFor()
  await latestBuildLink.click()
  assert.equal(opId(developer.page), failedBuild)
  await badge.getByText('Failed', { exact: true }).waitFor()
  await planDetails.getByRole('button', { name: 'Review a new plan' }).click()
  const recoveryPlan = await waitNewOperation(developer, failedBuild)
  await waitStatus(developer, recoveryPlan)
  assert.equal(await currentProjectView(), 'Build plan')
  await planDetails.getByRole('heading', { name: 'Image ingredients' }).waitFor()
  console.log(`${provider}: project navigation, resumed candidate, and failed-build recovery passed.`)

  const managePath = `/api/orgs/${owner.project.organizationId}/workspace`
  const resourcePath = managePath + '/resources'
  const projectsPath = managePath + '/projects'
  const admin = owner.page
  async function saveFromBrowser(path, button, status = 201) {
    const registered = admin.waitForResponse(response => new URL(response.url()).pathname === path && response.request().method() !== 'GET')
    await admin.getByRole('button', { name: button, exact: true }).click()
    const response = await registered
    const body = await response.text()
    assert.equal(response.status(), status, body)
    assert.ok(!body.includes(workspaceToken))
    return JSON.parse(body)
  }
  await openPage(admin, 'Settings', 'Base images')
  await admin.getByLabel('Resource name').fill('Stock CShells Host')
  const baseImage = await saveFromBrowser(resourcePath, 'Add base image')
  await admin.getByText('Stock CShells Host', { exact: true }).waitFor()
  await admin.getByLabel('Resource name').fill('Unassigned base image')
  await saveFromBrowser(resourcePath, 'Add base image')
  await openPage(admin, 'Settings', 'Package feeds')
  await admin.getByLabel('Resource name').fill('Private workspace feed')
  await admin.getByLabel('NuGet v3 service index').fill(feedOrigin + '/workspace/v3/index.json')
  await admin.getByLabel('Feed username').fill('workspace-test')
  await admin.getByLabel('Feed password or token').fill(workspaceToken)
  const configuredFeed = await saveFromBrowser(resourcePath, 'Test and add feed')
  assert.deepEqual(Object.keys(configuredFeed).sort(), ['address', 'id', 'kind', 'name'])
  await openPage(admin, 'Settings', 'Container registries')
  await admin.getByLabel('Resource name').fill('Workspace registry')
  const configuredRegistry = await saveFromBrowser(resourcePath, 'Test and add registry')
  assert.equal(configuredRegistry.address, repositoryHost)
  await openArea(admin, 'Build')
  const legacyVersions = developer.api + '/feed/versions?packageId=Elsa.Activities.Bpmn'
  assert.equal((await developer.context.request.get(legacyVersions)).status(), 404)
  const legacy = (await (await owner.context.request.get(portalUrl + managePath)).json()).projects.find(project => project.id === owner.project.id)
  await admin.getByRole('button', { name: 'Configure hello-host', exact: true }).click()
  await admin.getByLabel('Package feed', { exact: true }).selectOption(configuredFeed.id)
  const assignedLegacy = await saveFromBrowser(projectsPath + '/' + legacy.id, 'Save service settings', 200)
  assert.deepEqual([assignedLegacy.baseImageId, assignedLegacy.registryId, assignedLegacy.repository, assignedLegacy.shellSettings],
    [legacy.baseImageId, legacy.registryId, legacy.repository, legacy.shellSettings])
  assert.deepEqual(await (await developer.context.request.get(legacyVersions)).json(), ['4.0.39-preview', '4.0.38-preview'])
  assert.deepEqual(await (await developer.context.request.get(developer.api + '/feed')).json(), { enabled: true, name: 'Private workspace feed' })
  await admin.getByRole('button', { name: 'New service' }).click()
  await admin.getByRole('button', { name: 'Build a custom image' }).click()
  await admin.getByLabel('Service name').fill('managed-host')
  await admin.getByLabel('Base image', { exact: true }).selectOption(baseImage.id)
  await admin.getByLabel('Package feed', { exact: true }).selectOption(configuredFeed.id)
  await admin.getByText('Publication destination', {exact:true}).click()
  await admin.getByLabel('Destination registry').selectOption(configuredRegistry.id)
  await admin.getByLabel('Destination repository').fill('workspace/initial')
  await admin.getByText('Advanced configuration', {exact:true}).click()
  await admin.getByRole('button', { name: 'Use hello-host sample settings' }).click()
  const configured = await saveFromBrowser(projectsPath, 'Create service')
  const growthPage = await developer.context.newPage()
  const originalBookmark = portalUrl + '/?' + new URLSearchParams({view:'harbor-review',organization:developer.project.organizationId,
    project:developer.project.id,facility:'workshop',resource:configured.id,district:'workshop-lane',scale:'district'})
  await growthPage.goto(originalBookmark)
  await growthPage.getByRole('heading',{name:configured.name,exact:true}).waitFor()
  assert.equal(new URL(growthPage.url()).searchParams.get('project'),configured.id)
  assert.equal(await growthPage.locator('.harbor-map').count(),0)

  assert.equal((await developer.context.request.get(portalUrl + managePath)).status(), 403)
  assert.equal((await contoso.context.request.get(portalUrl + managePath)).status(), 404)
  assert.equal((await contoso.context.request.get(portalUrl + resourcePath)).status(), 404)
  const assignedResources = await (await developer.context.request.get(portalUrl + resourcePath)).json()
  assert.deepEqual(assignedResources.map(resource => resource.id).sort(), [baseImage.id, configuredFeed.id, configuredRegistry.id].sort())
  assert.ok(assignedResources.every(resource => Object.keys(resource).sort().join(',') === 'address,id,kind,name'))
  assert.equal((await command(developer, projectsPath, configured)).status(), 403)
  assert.equal((await command(contoso, resourcePath, { name: 'Foreign feed', kind: 'Feed', address: configuredFeed.address })).status(), 404)
  const managed = { ...developer, api: `${portalUrl}/api/orgs/${owner.project.organizationId}/projects/${configured.id}` }
  assert.deepEqual(await readLaunchJson(developer, managed.api + '/berth/launches'), [])
  assert.equal((await developer.context.request.get(`${managed.api}/berth/launches/${reviewedLaunch.id}`)).status(), 404)

  await proveBlueprintReturn(developer, portalUrl, planId, buildId, publishId, directory)

  await proveHarborLaunchHistory({ developer, outsider: contoso, portalUrl, reviewedLaunch, image, docker, containers, until,
    evidenceDirectory: directory,
    stopRunner: async () => {
      const stopped = new Promise(done => runner.once('exit', done))
      runner.kill('SIGTERM')
      await stopped
    },
    startRunner: async () => {
      runner = start('Runner', runnerPort, runnerEnv)
      await checkHttp(runnerUrl + '/health')
    },
  })

  await managed.page.goto(portalUrl + '?project=' + configured.id)
  await managed.page.getByRole('heading', { name: 'managed-host' }).waitFor()
  const electedNav = managed.page.getByRole('navigation', { name: 'Packboat', exact: true })
  const managedViews = managed.page.getByRole('navigation', { name: 'Service pages', exact: true })
  await openPage(managed.page, 'Settings', 'Base images')
  await managed.page.getByText('Stock CShells Host', { exact: true }).waitFor()
  assert.equal(await managed.page.getByRole('button', { name: 'Add base image' }).count(), 0)
  await electedNav.getByRole('link', { name: 'Package feeds', exact: true }).click()
  await managed.page.getByText('Private workspace feed', { exact: true }).waitFor()
  await managed.page.goBack()
  await electedNav.getByRole('link', { name: 'Base images', exact: true }).and(managed.page.locator('[aria-current="page"]')).waitFor()
  await electedNav.getByRole('link', { name: 'Container registries', exact: true }).click()
  await managed.page.getByText('Workspace registry', { exact: true }).waitFor()
  await openArea(managed.page, 'Build')
  await managed.page.getByRole('link', { name: 'managed-host', exact: true }).click()
  await managedViews.getByRole('link', { name: 'Packages', exact: true }).click()
  await managed.page.getByLabel('Package ID').fill('Acme.Hello')
  await managed.page.getByRole('button', { name: 'Find versions' }).click()
  await managed.page.getByLabel('Available versions').waitFor()
  assert.equal(await managed.page.getByLabel('Version', { exact: true }).inputValue(), '0.1.0')
  await managed.page.getByRole('button', { name: 'Review feed build plan' }).click()
  const stale = await waitNewOperation(managed, null)
  const importedPlan = await waitStatus(managed, stale)
  await managed.page.getByText(repositoryHost + '/workspace/initial', { exact: true }).waitFor()

  async function setDestination(repository) {
    await admin.getByRole('button', { name: 'Configure managed-host' }).click()
    await admin.getByLabel('Destination repository').fill(repository)
    return saveFromBrowser(projectsPath + '/' + configured.id, 'Save service settings', 200)
  }
  await setDestination('workspace/reviewed')
  assert.equal((await command(developer, `/api/orgs/${owner.project.organizationId}/projects/${configured.id}/builds/${stale}`)).status(), 409)
  await managed.page.reload()
  await managed.page.getByText('Service settings changed. Review a new plan before building.').waitFor()
  assert.ok(await managed.page.getByRole('button', { name: 'Build image' }).isDisabled())
  // Simulate a version registered before the package library stored manifest metadata.
  assert.match(importedPlan.packageId, /^[0-9a-f-]{36}$/i)
  const clearMetadata = `UPDATE Packages SET Title = NULL, Description = NULL
    WHERE Id = '${importedPlan.packageId.toUpperCase()}' AND Title = 'Hello endpoint' AND Description IS NOT NULL`
  if (sql) {
    assert.match(sqlQuery('USE NuplanePortal; ' + clearMetadata), /\(1 rows affected\)/)
  } else {
    const { DatabaseSync } = await import('node:sqlite')
    const db = new DatabaseSync(sqlite)
    try { assert.equal(db.prepare(clearMetadata).run().changes, 1) }
    finally { db.close() }
  }
  await managedViews.getByRole('link', { name: 'Packages', exact: true }).click()
  const library = managed.page.getByRole('region', { name: 'Package library' })
  const packageRow = library.getByRole('listitem').filter({ has: managed.page.getByRole('heading', { name: 'Hello endpoint' }) })
  await packageRow.getByText('Adds a greeting at /hello to a CShells host.').waitFor()
  assert.ok(await packageRow.getByText('Version 0.1.0', { exact: true }).isVisible())
  const checksum = packageRow.getByText('SHA-512 checksum', { exact: true })
  assert.equal(await checksum.isVisible(), false)
  await packageRow.getByText('Technical details').click()
  await checksum.waitFor()
  assert.ok(await packageRow.getByText('acme.hello', { exact: true }).isVisible())
  assert.ok(await packageRow.getByText(feedOrigin + '/workspace/v3/index.json', { exact: true }).isVisible())
  assert.ok(await packageRow.getByRole('button', { name: 'Plan from package Hello endpoint, version 0.1.0' }).isVisible())
  const secondFeed = await command(owner, resourcePath, { name: 'Decision packages', kind: 'Feed',
    address: feedOrigin + '/decisions/v3/index.json', username: 'workspace-test', password: workspaceToken })
  assert.equal(secondFeed.status(), 201)
  const { id: decisionFeedId } = await secondFeed.json()
  assert.equal((await managed.context.request.get(managed.api + '/feeds/search?q=decisions&prerelease=true&feedId=' + decisionFeedId)).status(), 404)
  const profilePage = await owner.context.newPage()
  try {
    composing = true
    await composeProfile(profilePage, portalUrl, configured.id, directory, decisionFeedId, feedScenario)
    await managed.page.goto(profilePage.url())
  } finally { composing = false; await profilePage.close() }
  const reviewed = await waitNewOperation(managed, stale)
  await waitStatus(managed, reviewed)
  await managed.page.getByRole('heading', { name: 'Build Manifest', exact: true }).waitFor()
  await managed.page.screenshot({path: resolve(directory, 'composition-resolved.png'), fullPage: true})
  const approved = await managed.context.request.get(managed.api + '/operations/' + reviewed + '/inputs')
  assert.equal(approved.status(), 200)
  const approvedFile = resolve(directory, 'offline-inputs.zip')
  await writeFile(approvedFile, await approved.body())
  const recipe = JSON.parse(run(['unzip', '-p', approvedFile, 'recipe.json']))
  assert.equal(recipe.targets[0].useHostPackages, true)
  assert.deepEqual(recipe.targets[0].packages, { 'acme.hello': '0.1.0', 'acme.decisions': '1.0.0-preview' })
  const shells = JSON.parse(run(['unzip', '-p', approvedFile, 'context/shells.json']))
  assert.equal(shells.CShells.Shells.demo.Features.Hello.Greeting, 'Hello from the composed profile.')
  assert.equal(shells.CShells.Shells.demo.Features.Hello.AttemptLimit, '3')
  const evidence = JSON.parse(run(['unzip', '-p', approvedFile, 'package-sources.json']))
  assert.equal(evidence.find(p => p.id === 'acme.decisions').source, feedOrigin + '/decisions/v3/index.json')
  const dependency = evidence.find(pkg => pkg.id === 'acme.feedonly')
  assert.equal(dependency.version, '1.0.0')
  assert.equal(dependency.source, feedOrigin + '/workspace/v3/index.json')
  assert.ok(run(['unzip', '-l', approvedFile]).includes('feed/acme.feedonly.1.0.0.nupkg'))
  const config = run(['unzip', '-p', approvedFile, 'NuGet.Config'])
  assert.ok(config.includes('value="feed"') && !config.includes(workspaceToken) && !config.includes(feedOrigin))
  const afterPlanning = workspaceReads
  await managed.page.getByRole('button', { name: 'Build image' }).click()
  const managedBuild = await waitNewOperation(managed, reviewed)
  const verifiedBuild = await waitStatus(managed, managedBuild)
  assert.equal(verifiedBuild.parentId, reviewed)
  const managedJobs = resolve(artifacts, id(owner.project.organizationId), id(configured.id), 'jobs')
  await checkRivetlineBuild(resolve(managedJobs, id(reviewed)), resolve(managedJobs, id(managedBuild)))
  await managed.page.getByText('Host started offline and configured shells activated.').waitFor()
  await managed.page.screenshot({path: resolve(directory, 'composition-verified.png'), fullPage: true})
  assert.equal(workspaceReads, afterPlanning)
  await setDestination('workspace/future')
  await managed.page.getByRole('button', { name: 'Publish candidate' }).click()
  const managedPublish = await waitNewOperation(managed, managedBuild)
  const managedImage = (await waitStatus(managed, managedPublish)).result.image
  assert.ok(managedImage.startsWith(repositoryHost + '/workspace/reviewed@sha256:'))
  localImages.push(managedImage, managedImage.split('@')[0] + ':candidate-' + id(managedBuild), 'nuplane-local/candidate:' + id(managedBuild))
  docker('pull', managedImage)
  const managedSample = container('-p', '127.0.0.1::8080', managedImage)
  const managedEndpoint = `http://127.0.0.1:${publishedPort(managedSample, 8080)}/demo/hello`
  assert.equal(await until(async () => {
    const response = await fetch(managedEndpoint)
    return response.ok && await response.text()
  }, 'The workspace image did not serve the sample endpoint'), 'Hello from the composed profile.')
  await writeFile(resolve(directory, 'composition-receipt.json'), JSON.stringify({ provider, reviewed, managedBuild, status: verifiedBuild.status,
    roots: recipe.targets[0].packages, dependency: { id: dependency.id, version: dependency.version }, greeting: shells.CShells.Shells.demo.Features.Hello.Greeting,
    imageDigest: managedImage.split('@')[1], route: '/demo/hello', publication: managedPublish }, null, 2))
  console.log(`${provider}: owner setup, private feed selection, project isolation, stale plan rejection, and publication to the reviewed destination passed.`)

  const accessPath = portalUrl + `/api/orgs/${owner.project.organizationId}/access`
  const readAccess = async () => {
    const response = await owner.context.request.get(accessPath)
    assert.equal(response.status(), 200)
    assert.equal(response.headers()['cache-control'], 'no-store')
    return response.json()
  }
  await openPage(admin, 'Settings', 'People and access')
  const memberList = admin.getByRole('region', { name: 'Members', exact: true })
  const member = memberList.getByRole('listitem', { name: 'pilot-dev', exact: true })
  const membershipSnapshot = await readAccess()
  const ownerMember = membershipSnapshot.members.find(row => row.id === membershipSnapshot.self)
  const developerMember = membershipSnapshot.members.find(row => row.displayName === 'pilot-dev')
  assert.ok(developerMember)
  // Release the reviewed image in its original repository, then build a second version there.
  const releasesApi = managed.api + '/releases'
  const releasesUrl = portalUrl + '?view=releases&project=' + configured.id
  const destination = repositoryHost + '/workspace/reviewed'
  const firstDigest = managedImage.split('@')[1]
  assert.equal((await contoso.context.request.get(releasesApi)).status(), 404)
  assert.equal((await owner.context.request.get(releasesApi + '/candidates/' + publishId)).status(), 404)
  assert.deepEqual((await (await owner.context.request.get(releasesApi)).json()).candidates, [])
  const readReleaseProject = async () => (await (await owner.context.request.get(portalUrl + managePath)).json())
    .projects.find(project => project.id === configured.id)
  const currentProject = await readReleaseProject()
  async function configureReleaseProject(shellSettings) {
    const current = await readReleaseProject()
    const result = await owner.context.request.put(portalUrl + projectsPath + '/' + configured.id, {
      data: { ...current, repository: 'workspace/reviewed', shellSettings }, headers: { 'X-CSRF': owner.csrfToken },
    })
    assert.equal(result.status(), 200, await result.text())
  }
  await configureReleaseProject(currentProject.shellSettings)
  const promote = (actor, publicationId, digest, previousDigest) =>
    actor.context.request.post(releasesApi + '/promotions', {
      data: { publicationId, digest, previousDigest, destination }, headers: { 'X-CSRF': actor.csrfToken },
    })
  assert.equal((await promote(developer, managedPublish, firstDigest, null)).status(), 403)
  assert.equal((await promote(contoso, managedPublish, firstDigest, null)).status(), 404)
  const stable = async digest => {
    await until(async () => {
      const result = await owner.context.request.get(releasesApi)
      assert.equal(result.status(), 200)
      const release = await result.json()
      return release.stableDigest === digest && release.promotions[0]?.status === 'Succeeded'
    }, 'Stable never reached ' + digest)
    const manifest = await fetch('http://' + repositoryHost + '/v2/workspace/reviewed/manifests/stable', {
      headers: { Accept: [
        'application/vnd.oci.image.manifest.v1+json', 'application/vnd.oci.image.index.v1+json',
        'application/vnd.docker.distribution.manifest.v2+json', 'application/vnd.docker.distribution.manifest.list.v2+json',
      ].join(', ') },
    })
    assert.equal(manifest.status, 200)
    assert.equal(manifest.headers.get('docker-content-digest'), digest)
  }
  async function promoteFromBrowser(page, currentDigest, proposedDigest) {
    await page.getByRole('button', { name: 'Promote to stable', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'Confirm promotion to stable' })
    await dialog.getByText(currentDigest ?? 'No stable digest', { exact: true }).waitFor()
    await dialog.getByText(proposedDigest, { exact: true }).waitFor()
    await dialog.getByRole('button', { name: 'Confirm promotion', exact: true }).click()
    await page.getByTestId('stable-digest').filter({ hasText: proposedDigest }).waitFor()
  }
  await admin.goto(releasesUrl + '&operation=' + managedPublish)
  await admin.getByText('Offline verification passed').waitFor()
  assert.equal(await admin.getByRole('link', { name: 'View candidate build logs' }).getAttribute('href'),
    new URL(managed.api).pathname + '/operations/' + managedBuild + '/logs')
  await promoteFromBrowser(admin, null, firstDigest)
  await stable(firstDigest)
  assert.equal((await promote(owner, managedPublish, firstDigest, null)).status(), 409)
  await admin.getByRole('region', { name: 'Promotion history' }).getByText(/Succeeded/).waitFor()
  await admin.getByText('Maintainers', { exact: true }).click()
  await admin.getByRole('button', { name: 'Make maintainer pilot-dev', exact: true }).click()
  await admin.getByRole('button', { name: 'Remove maintainer pilot-dev', exact: true }).waitFor()
  const legacyReleases = await (await developer.context.request.get(developer.api + '/releases')).json()
  assert.equal(legacyReleases.canPromote, false)
  assert.equal(legacyReleases.registryUnavailable, false)
  assert.ok(legacyReleases.candidates.some(item => item.id === publishId))
  assert.equal((await (await developer.context.request.get(releasesApi)).json()).canPromote, true)

  const settingsTwo = JSON.parse(currentProject.shellSettings)
  settingsTwo.CShells.Shells.demo.Configuration.WebRouting.Path = 'demo-release-two'
  await configureReleaseProject(JSON.stringify(settingsTwo))
  run(['dotnet', 'pack', 'src/HelloFeature', '-o', directory, '--no-build', '-p:PackageVersion=0.1.1', '--nologo'])
  const secondFile = await readFile(resolve(directory, 'Acme.Hello.0.1.1.nupkg'))
  const uploadedV2 = await developer.context.request.post(managed.api + '/packages', {
    data: secondFile, headers: { 'X-CSRF': developer.csrfToken, 'Content-Type': 'application/octet-stream' },
  })
  assert.equal(uploadedV2.status(), 200)
  const secondPackage = (await uploadedV2.json()).id
  async function releaseOperation(endpoint) {
    const response = await command(developer, new URL(managed.api + endpoint).pathname)
    assert.equal(response.status(), 202, await response.text())
    return waitStatus(managed, (await response.json()).id)
  }
  await managed.page.goto(portalUrl + '?view=packages&project=' + configured.id)
  await managed.page.getByRole('button', { name: 'Plan from package Hello endpoint, version 0.1.1' }).click()
  const planTwo = await waitStatus(managed, await waitNewOperation(managed, null))
  const savedProfile = await (await managed.context.request.get(managed.api + '/profile')).json()
  assert.equal(savedProfile.profilePlanId, reviewed)
  assert.equal(savedProfile.planId, reviewed)
  assert.equal(savedProfile.packageIds.length, 2)
  const staleProfile = await command(owner, new URL(managed.api + '/profile/plans').pathname, {
    profilePlanId: null, projectRevision: savedProfile.projectRevision, packageIds: [secondPackage], shellSettings: settingsTwo,
  })
  assert.equal(staleProfile.status(), 409)
  const buildTwo = await releaseOperation('/builds/' + planTwo.id)
  const publishTwo = await releaseOperation('/publications/' + buildTwo.id)
  const secondDigest = publishTwo.result.digest
  assert.notEqual(secondDigest, firstDigest)
  localImages.push(publishTwo.result.image, destination + ':candidate-' + id(buildTwo.id), 'nuplane-local/candidate:' + id(buildTwo.id))

  await managed.page.goto(releasesUrl + '&operation=' + publishTwo.id)
  const comparison = managed.page.getByRole('region', { name: 'Compare with stable', exact: true })
  await comparison.getByRole('row', { name: /acme.hello 0.1.0 0.1.1/i }).waitFor()
  await comparison.getByText('Base image matches stable.').waitFor()
  await comparison.getByText(/demo-release-two/).waitFor()
  await promoteFromBrowser(managed.page, firstDigest, secondDigest)
  await stable(secondDigest)
  assert.equal((await promote(developer, managedPublish, firstDigest, firstDigest)).status(), 409)
  await managed.page.getByRole('button', { name: /Compare acme.hello 0.1.0/ }).click()
  await promoteFromBrowser(managed.page, secondDigest, firstDigest)
  await stable(firstDigest)
  const history = (await (await owner.context.request.get(releasesApi)).json()).promotions
  assert.deepEqual(history.map(entry => [entry.actorName, entry.previousDigest, entry.digest, entry.status]), [
    ['pilot-dev', secondDigest, firstDigest, 'Succeeded'],
    ['pilot-dev', firstDigest, secondDigest, 'Succeeded'],
    ['pilot-owner', null, firstDigest, 'Succeeded'],
  ])
  await admin.getByRole('button', { name: 'Remove maintainer pilot-dev', exact: true }).click()
  await admin.getByRole('button', { name: 'Make maintainer pilot-dev', exact: true }).waitFor()
  assert.equal((await promote(developer, publishTwo.id, secondDigest, firstDigest)).status(), 403)
  const watchApi = managed.api + '/automatic-builds'
  const automaticSettings = async () => (await (await owner.context.request.get(watchApi)).json())
  assert.equal((await automaticSettings()).watch, null)
  assert.equal((await automaticSettings()).baseline.buildId, buildTwo.id)
  assert.equal((await contoso.context.request.get(watchApi)).status(), 404)
  assert.equal((await developer.context.request.put(watchApi, {
    headers: { 'X-CSRF': developer.csrfToken }, data: { enabled: true, packageId: 'Acme.Hello', versionRange: '[0.1.2,0.2.0)' },
  })).status(), 403)
  await admin.goto(portalUrl + '?project=' + configured.id)
  await admin.getByText('Automatic builds', { exact: true }).click()
  await admin.getByLabel('Enable automatic builds').check()
  await admin.getByLabel('Allowed version range').fill('[0.1.2,0.2.0)')
  assert.equal(await admin.getByLabel('Include prereleases').isChecked(), false)
  await admin.getByRole('button', { name: 'Save package watch' }).click()
  await admin.getByText('Package watch saved.').waitFor()
  let replyToWatch
  holdWatchVersions = send => { replyToWatch = send; holdWatchVersions = undefined }
  watchVersions = ['0.1.2', '0.1.9-preview', '0.2.0']
  await until(() => replyToWatch, 'Automatic feed lookup did not start')
  const setWatchEnabled = async enabled => {
    const watch = (await automaticSettings()).watch
    const response = await owner.context.request.put(watchApi, {
      headers: { 'X-CSRF': owner.csrfToken }, data: { ...watch, enabled },
    })
    assert.equal(response.status(), 200, await response.text())
  }
  try { await setWatchEnabled(false) }
  finally { replyToWatch() }
  await managed.page.goto(portalUrl + '?project=' + configured.id)
  const compatiblePlan = managed.page.getByRole('button', { name: /Automatic Plan · acme.hello 0.1.2/ })
  await managed.page.getByText('No queued or executing work.', { exact: true }).waitFor()
  await delay(2400)
  assert.equal(await compatiblePlan.count(), 0)
  await setWatchEnabled(true)
  await compatiblePlan.click()
  const compatibleId = await waitNewOperation(managed, null)
  await stop(restartedWorker, 'SIGKILL')
  let monitoringWorker = start('Worker', workerPort, workerEnv, 'Worker-automatic-restarted')
  const draft = await waitStatus(managed, compatibleId)
  assert.equal(draft.automaticBaselineId, buildTwo.id)
  assert.equal(draft.result.automaticReviewReason, null)
  async function dependencySnapshot(planId) {
    const response = await managed.context.request.get(managed.api + '/operations/' + planId + '/inputs')
    assert.equal(response.status(), 200)
    const bundle = resolve(directory, planId + '.zip')
    await writeFile(bundle, await response.body())
    return JSON.parse(run(['unzip', '-p', bundle, 'package-sources.json'])).filter(pkg => pkg.id !== 'acme.hello')
  }
  assert.deepEqual(await dependencySnapshot(compatibleId), await dependencySnapshot(planTwo.id))
  const automatic = managed.page.getByRole('button', { name: /Automatic Build · acme.hello 0.1.2/ })
  await automatic.click()
  const automaticId = await waitNewOperation(managed, compatibleId)
  const verified = await waitStatus(managed, automaticId)
  assert.equal(verified.automaticBaselineId, buildTwo.id)
  localImages.push('nuplane-local/candidate:' + id(automaticId))
  assert.equal((await automaticSettings()).baseline.buildId, buildTwo.id)
  assert.equal(await compatiblePlan.count(), 1)
  assert.equal(await automatic.count(), 1)
  watchVersions = ['0.1.2', '0.1.3', '0.1.9-preview', '0.2.0']
  await managed.page.getByRole('button', { name: /Automatic Plan · acme.hello 0.1.3/ }).click()
  const blockedId = await waitNewOperation(managed, automaticId)
  const blocked = await waitStatus(managed, blockedId)
  assert.ok(blocked.result.automaticReviewReason)
  assert.deepEqual(blocked.result.dependencyChanges.find(item => item.packageId === 'acme.feedonly'),
    { packageId: 'acme.feedonly', previousVersion: null, proposedVersion: '1.0.0', archiveChanged: false })
  assert.equal((await command(developer, new URL(managed.api + '/builds/' + blockedId).pathname)).status(), 409)
  assert.equal(await managed.page.getByRole('button', { name: /Automatic Build · acme.hello 0.1.3/ }).count(), 0)
  await managed.page.getByRole('button', { name: 'Review explicit build' }).click()
  const explicitId = await waitNewOperation(managed, blockedId)
  assert.equal((await waitStatus(managed, explicitId)).automaticBaselineId, null)
  assert.equal((await automaticSettings()).baseline.buildId, buildTwo.id)
  await managed.page.getByRole('button', { name: 'Build image', exact: true }).click()
  const explicitBuildId = await waitNewOperation(managed, explicitId)
  await waitStatus(managed, explicitBuildId)
  assert.equal((await automaticSettings()).baseline.buildId, explicitBuildId)
  localImages.push('nuplane-local/candidate:' + id(explicitBuildId))
  console.log(`${provider}: compatible automatic build, worker-crash deduplication, blocked dependency changes, and explicit baseline advancement passed.`)

  // An application can only use images from the folder of its own organization in the local registry.
  const { managedRepositoryPrefix } = await (await owner.context.request.get(portalUrl + managePath)).json()
  const pipelineRepository = `${managedRepositoryPrefix}${id(owner.project.organizationId)}/greeter`
  const beforePipeline = await readReleaseProject()
  const pipelineProject = await owner.context.request.put(portalUrl + projectsPath + '/' + configured.id, {
    data: { ...beforePipeline, repository: pipelineRepository }, headers: { 'X-CSRF': owner.csrfToken },
  })
  assert.equal(pipelineProject.status(), 200, await pipelineProject.text())
  const firstImage = `${repositoryHost}/${pipelineRepository}:first`
  docker('tag', managedImage, firstImage)
  localImages.push(firstImage)
  docker('push', firstImage)
  await proveGitHubPipeline({ root, portalUrl, environment: common,
    organization: owner.project.organizationId, project: configured.name, firstImage, packageVersion: '0.1.4', run, docker, localImages })
  console.log(`${provider}: the example pipeline uploaded a package, built and published an image, and saved a version with it, through the public API.`)
  await managed.page.goto(portalUrl + '?project=' + configured.id + '&operation=' + managedPublish)
  await openPage(admin, 'Settings', 'People and access')
  await memberList.waitFor()
  console.log(`${provider}: verified project-scoped promotion, comparison, stale confirmation rejection, digest rollback, and actor history.`)
  assert.ok(membershipSnapshot.invitations.every(row => !('token' in row) && !('tokenHash' in row)))
  assert.equal((await developer.context.request.get(accessPath)).status(), 403)
  assert.equal((await contoso.context.request.get(accessPath)).status(), 404)
  const edit = (actor, target, role, access = true) => actor.context.request.put(`${accessPath}/members/${target.id}`, {
    data: { role, revision: target.revision, canBuild: access, canPublish: access }, headers: { 'X-CSRF': actor.csrfToken },
  })
  assert.equal((await edit(owner, ownerMember, 'Developer')).status(), 409)
  assert.equal((await edit(developer, developerMember, 'Owner')).status(), 403)
  assert.equal((await owner.context.request.delete(`${accessPath}/members/${ownerMember.id}?revision=${ownerMember.revision}`,
    { headers: { 'X-CSRF': owner.csrfToken } })).status(), 409)
  await member.getByRole('button', { name: 'Edit access' }).click()
  await member.getByLabel('Build images', { exact: true }).uncheck()
  await member.getByLabel('Publish candidates', { exact: true }).uncheck()
  await member.getByRole('button', { name: 'Save access', exact: true }).click()
  await member.getByText('Read-only access', { exact: true }).waitFor()
  assert.deepEqual(await readLaunchJson(developer, recordUrl), archived)
  assert.equal((await edit(owner, developerMember, 'Developer')).status(), 409)
  const headers = { 'X-CSRF': developer.csrfToken }
  for (const path of ['/packages', '/packages/from-feed', `/plans/${planInputForQueue.packageId}`, `/builds/${planId}`, `/publications/${buildId}`]) {
    const response = await developer.context.request.post(developer.api + path, { headers,
      data: path === '/packages/from-feed' ? { packageId: 'Acme.Hello', version: '0.1.0' } : undefined })
    assert.equal(response.status(), 403, path)
  }
  await managed.page.reload()
  await managed.page.getByRole('heading', { name: 'Published candidate' }).waitFor()
  assert.equal(await managed.page.getByRole('link', { name: 'Add packages' }).count(), 0)
  const registryWorker = await startRegistryFixture()
  await proveRegistryFacilities({ owner, developer, outsider: contoso, portalUrl, baseImage, fixture, until, directory })
  await stop(portal, 'SIGTERM')
  start('RegistryFixture', portalPort, { ...portalEnvironment, Fixture__Host: 'Portal' }, 'HostedPortal', 'tests')
  await checkHttp(portalUrl + '/health')
  const hosted = await proveHostedBerth({ owner, developer, outsider: contoso, portalUrl, baseImage, fixture, until, directory, waitStatus,
    docker, container, publishedPort, initialImage: managedImage, initialContainer: managedSample, initialPublication: managedPublish, initialProjectApi: managed.api, localImages })
  const systemFixture = await proveConnectedSystem({ owner, developer, outsider: contoso, portalUrl, directory, hosted })
  await checkBusinessMap(systemFixture)
  await (await import('./operations-inspector.mjs')).verifyOperationsInspector({...systemFixture})
  await (await import('./environment-overview.mjs')).verifyEnvironmentOverview(systemFixture)
  await (await import('./layered-environment-map.mjs')).verifyLayeredEnvironmentMap(systemFixture)
  await checkDeploymentPreviewApi(systemFixture)
  await checkSystemManagement(systemFixture)
  await checkDeploymentPreviewBrowser(systemFixture)
  await (await import('./connected-monitoring.mjs')).proveMonitoring({
    owner, developer, outsider: contoso, portalUrl, project: developer.project, berthApi, publication: publishId, port: Number(directPort),
    docker, directory, until, observationGate, signInOwner: () => login('pilot-owner@example.invalid'), direct: provider === 'Sqlite' ? externalDraft : null, restartWorker: async () => {
      await stop(monitoringWorker, 'SIGKILL')
      monitoringWorker = start('Worker', workerPort, monitoringEnv, 'Worker-monitoring-restarted')
      await checkHttp('http://127.0.0.1:' + workerPort + '/health')
    },
  })
  await proveAuthority({ berthApi, publicationId:publishId, port:Number(directPort) })
  await proveKuma(async () => {
    await stop(monitoringWorker, 'SIGKILL')
    monitoringWorker = start('Worker', workerPort, monitoringEnv, 'Worker-kuma-restarted')
    await checkHttp('http://127.0.0.1:' + workerPort + '/health')
  })
  await owner.page.reload()
  await stop(registryWorker, 'SIGTERM')
  console.log(`${provider}: Harbor registry draft, approved preview, provider failures, stale scope, tenant isolation and assigned projects passed against the controlled provider.`)
  await member.getByRole('button', { name: 'Edit access' }).click()
  await member.getByLabel('Role', { exact: true }).selectOption('Owner')
  await member.getByRole('button', { name: 'Save access', exact: true }).click()
  await member.getByText('All permissions', { exact: true }).waitFor()
  assert.equal((await developer.context.request.get(accessPath)).status(), 200)
  const additionalOwnerInvite = await (await command(owner, invitePath, { email: 'pilot-dev@example.invalid', role: 'Owner' })).json()
  assert.equal(additionalOwnerInvite.role, 'Owner')
  assert.equal((await command(operator, replacePath, { email: orgBody.ownerEmail })).status(), 404)
  await member.getByRole('button', { name: 'Remove', exact: true }).click()
  await member.getByRole('button', { name: 'Remove member', exact: true }).click()
  await member.waitFor({ state: 'detached' })
  assert.equal((await developer.context.request.get(accessPath)).status(), 404)
  assert.equal((await developer.context.request.get(launchesApi)).status(), 404)
  assert.equal((await developer.context.request.get(recordUrl)).status(), 404)
  assert.equal((await developer.context.request.get(developer.api + '/operations/' + publishId)).status(), 404)
  assert.deepEqual(await (await developer.context.request.get(portalUrl + '/api/projects')).json(), [])
  await growthPage.reload()
  await growthPage.getByRole('button', { name: 'Sign out', exact: true }).waitFor()
  await growthPage.getByText('This service is unavailable.').waitFor()
  assert.equal(await growthPage.getByRole('heading',{name:configured.name,exact:true}).count(),0)
  await growthPage.close()

  assert.equal((await command(developer, redeemPath, { token: additionalOwnerInvite.token })).status(), 410)
  console.log(`${provider}: membership roles, build and publish permissions, invitation revocation, and tenant access removal passed.`)

  await proveHarborContext({ owner, outsider: contoso, login, portalUrl, publication: publishId, buildId, planId, otherProjectBuild: managedBuild, image, directory, containers, until })
  console.log(`${provider}: scoped Harbor deep links, browser history, keyboard and drag review, and a real digest-pinned Harbor launch passed.`)

  const runnerAssembly = resolve(root, 'src/Runner/bin/Debug/net10.0/Nuplane.Portal.Runner.dll')
  const nodeWorkspace = resolve(directory, 'batch-workspace')
  const projectWorkspace = resolve(nodeWorkspace, id(developer.project.organizationId), id(developer.project.id))
  const planInput = JSON.parse(await readFile(resolve(jobs, id(planId), 'accepted.json'), 'utf8'))
  planInput.operationId = randomUUID()
  const packageDirectory = resolve(projectWorkspace, 'packages')
  await mkdir(packageDirectory, { recursive: true })
  await copyFile(resolve(directory, 'Acme.Hello.0.1.0.nupkg'), resolve(packageDirectory, id(planInput.packageId) + '.nupkg'))
  const planFile = resolve(directory, 'batch-plan.json')
  await writeFile(planFile, JSON.stringify(planInput))
  const planCommand = ['dotnet', runnerAssembly, '--execute-job', nodeWorkspace, planFile]
  assert.equal(run(planCommand), 'Succeeded')
  const planWorkspace = resolve(projectWorkspace, 'jobs', id(planInput.operationId))
  assert.equal(JSON.parse(await readFile(resolve(planWorkspace, 'result.json'), 'utf8')).executionId, id(planInput.operationId))
  await access(resolve(planWorkspace, 'inputs.zip'))
  const planStarted = await readFile(resolve(planWorkspace, 'started.json'), 'utf8')
  assert.equal(run(planCommand), 'Succeeded')
  assert.equal(await readFile(resolve(planWorkspace, 'started.json'), 'utf8'), planStarted)
  // The Batch build starts on a fresh machine with only the exported plan.
  const buildNode = resolve(directory, 'batch-build-workspace')
  const buildJobs = resolve(buildNode, id(planInput.organizationId), id(planInput.projectId), 'jobs')
  const snapshot = resolve(buildJobs, id(planInput.operationId))
  await mkdir(snapshot, { recursive: true })
  run(['unzip', '-q', resolve(planWorkspace, 'inputs.zip'), '-d', snapshot])
  async function executeBuild(expected) {
    const buildInput = { ...planInput, operationId: randomUUID(), parentId: planInput.operationId, kind: 1 }
    const buildFile = resolve(directory, 'batch-build.json')
    await writeFile(buildFile, JSON.stringify(buildInput))
    localImages.push('nuplane-local/candidate:' + id(buildInput.operationId))
    const result = spawnSync('dotnet', [runnerAssembly, '--execute-job', buildNode, buildFile], { encoding: 'utf8' })
    assert.equal(result.status, expected === 'Succeeded' ? 0 : 1, result.stderr || result.stdout)
    const folder = resolve(buildJobs, id(buildInput.operationId))
    assert.equal(JSON.parse(await readFile(resolve(folder, 'result.json'), 'utf8')).state, expected)
    return folder
  }
  const buildWorkspace = await executeBuild('Succeeded')
  await access(resolve(buildWorkspace, 'verified-image.tar'))
  await writeFile(resolve(snapshot, 'context/shells.json'), '{}')
  const rejected = await executeBuild('Failed')
  assert.match(await readFile(resolve(rejected, 'build.log'), 'utf8'), /assembly context changed/)
  await assert.rejects(access(resolve(rejected, 'verified-image.tar')), { code: 'ENOENT' })
  console.log(`${provider}: the standalone runner replayed the exported plan on a fresh worker and blocked changed settings.`)
  await checkProfileSettings(owner, run, directory)
} finally {
  dispatchGate?.close()
  observationGate?.close()
  feed?.close()
  await browser?.close()
  for (const child of services) await stop(child, 'SIGKILL')
  if (kubernetes) await kubernetes.cleanup()
  for (const containerId of containers) run(['docker', 'rm', '-f', ...(managedPilot || galleryPilot || hostingPilot || serverPilot ? ['-v'] : []), containerId], false)
  for (const org of serviceNetworks) {
    const name = 'packboat-services-' + org.replaceAll('-','')
    const label = run(['docker','network','inspect','--format','{{index .Labels "io.packboat.services"}}',name], false)
    if (label === org) run(['docker','network','rm',name], false)
  }
  for (const volume of volumes) {
    const labels = run(['docker', 'volume', 'inspect', '--format', '{{json .Labels}}', volume.name], false)
    if (!labels) continue
    const owner = JSON.parse(labels)
    if (owner?.['io.packboat.organization'] === volume.org && owner['io.packboat.volume'] === volume.id &&
        owner['io.packboat.template'] === (volume.template ?? 'orchard-core') && (!volume.slot || owner['io.packboat.placement-slot'] === volume.slot))
      run(['docker', 'volume', 'rm', volume.name], false)
  }
  if (workbenchAuthority) await rm(workbenchAuthority, {recursive:true, force:true})
  for (const image of localImages) run(['docker', 'image', 'rm', image], false)
  console.log('Test logs: ' + directory)
}
