import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import net from 'node:net'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { completeOrchardSetup } from './orchard-setup.mjs'
import { launchBrowser } from './browser.mjs'

const monitoring = new URL('../src/Persistence/Templates/monitoring/', import.meta.url)
const template = JSON.parse(await readFile(new URL('http-history-v1.json', monitoring)))
const probe = await readFile(new URL('endpoint-relay.py', monitoring), 'utf8')
const bridge = await readFile(new URL('http-binding.py', monitoring), 'utf8')
const images = {
  postgres: 'postgres@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9',
  orchard: 'orchardproject/orchardcore-cms-linux@sha256:e07ef83b08db727bcfb024b9ed5a1f3650c0146835498a29206fa5a0c89756d2',
  kuma: { amd64: 'sha256:42cb991ea7745dfe700576731794746bc625b7a694ebd2eb0c7e75cd3c120a2f',
    arm64: 'sha256:40531fec1d263ba23e07325de2fe32a21a9631e058e2393de9afd5f92a0dacc7' }
}
const severity = process.argv.includes('--severity')
const id = randomUUID()
const startedUtc = new Date().toISOString()
const route = '/health/live'
const stem = 'pb-qualification-' + id
const dir = await mkdtemp(join(tmpdir(), 'packboat-connected-apps-'))
const evidence = new URL('../.artifacts/connected-applications/' + id + '/', import.meta.url)
await mkdir(evidence, { recursive: true })
const containers = new Set(), volumes = [], networks = [], sockets = new Set()
function docker(args, env = {}) {
  // Avoid including application settings or the inherited environment in errors.
  try { return execFileSync('docker', args, { env: { ...process.env, ...env }, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim() }
  catch { throw Error('Docker operation failed: ' + args.slice(0, 2).join(' ')) }
}
function start(args, env) { const result = docker(['run', '-d', '--label', 'io.packboat.qualification=' + id, ...args], env); containers.add(result); return result }
function remove(container) { docker(['rm', '-f', container]); containers.delete(container) }
function volume(suffix) { const name = docker(['volume', 'create', '--label', 'io.packboat.qualification=' + id, stem + '-' + suffix]); volumes.push(name); return name }
function service(container, image, volumeName, destination) {
  // Select only provider identifiers. The full container config includes application credentials.
  const actual = docker(['inspect','--format','{{.Id}} {{.Config.Image}} {{.Image}}',container]).split(' ')
  assert.match(actual[0],/^[a-f0-9]{64}$/)
  assert.equal(actual[0],container)
  assert.equal(actual[1],image)
  assert.match(actual[2],/^sha256:[a-f0-9]{64}$/)
  const mountInfo = '{{range .Mounts}}{{if eq .Destination "' + destination + '"}}{{.Type}} {{.Name}} {{.RW}}{{end}}{{end}}'
  assert.equal(docker(['inspect','--format',mountInfo,container]), 'volume ' + volumeName + ' true')
  const claim = docker(['volume','inspect','--format','{{.Name}} {{index .Labels "io.packboat.qualification"}} {{.CreatedAt}}',volumeName]).split(' ')
  assert.equal(claim[0],volumeName)
  assert.equal(claim[1],id)
  assert.ok(Number.isFinite(Date.parse(claim[2])))
  return {container,image,imageId:actual[2],volume:claim[0],volumeCreated:claim[2]}
}
function replacement(original, next) {
  assert.notEqual(next.container,original.container)
  for (const key of ['image','imageId','volume','volumeCreated']) assert.equal(next[key],original[key])
  return {image:original.image,before:original.container,after:next.container,volume:original.volume}
}
async function directBlog(url, site) {
  let response
  try {
    response = await fetch(url,{headers:{Connection:'close'},redirect:'manual',signal:AbortSignal.timeout(5000)})
  } catch (error) {
    // Count only a connection refusal/reset before HTTP headers. Invalid URLs, malformed HTTP,
    // a timeout, or a failed response body do not establish this stopped-process observation.
    if (['ECONNREFUSED','ECONNRESET'].includes(error.cause?.code) ||
        (error.cause?.code === 'UND_ERR_SOCKET' && error.cause.socket?.bytesRead === 0)) return 'Unreachable'
    throw error
  }
  assert.equal(response.status,200,'Direct Blog GET received a different HTTP response')
  const title = (await response.text()).match(/<title[^>]*>([\s\S]*?)<\/title>/i)?.[1]
  assert.ok(title?.includes(site),'Direct Blog GET did not return this run’s site title')
  return 'TitleVerified'
}
const mount = (name, path, ro = false) => ['--mount', 'type=volume,source=' + name + ',target=' + path + (ro ? ',readonly' : '')]
async function until(label, action, timeout = 120000) {
  const end = Date.now() + timeout
  do { try { const result = await action(); if (result) return result } catch {} await delay(500) } while (Date.now() < end)
  throw Error('Timed out waiting for ' + label)
}
const platform = docker(['version', '--format', '{{.Server.Os}}/{{.Server.Arch}}'])
assert.ok(['linux/arm64','linux/amd64'].includes(platform))
const arch = platform.split('/')[1]
assert.ok(Object.hasOwn(images.kuma, arch))
const python = template.artifact + '@' + template.images['linux/' + arch]
const kumaImage = 'louislam/uptime-kuma@' + images.kuma[arch]
const credentials = randomBytes(32).toString('hex')
const site = 'Connected ' + id
let browser, portForward
try {
  const network = stem + '-application'
  docker(['network','create','--label','io.packboat.qualification=' + id,network]); networks.push(network)
  const pgdata = volume('pg'), appdata = volume('app'), history = volume('kuma'), binding = volume('binding')
  const secret = join(dir, 'password')
  await writeFile(secret, credentials, { mode: 0o444 })
  const pg = () => start(['--network',network,'--network-alias','database',...mount(pgdata,'/var/lib/postgresql/data'),
    '--mount','type=bind,source=' + secret + ',target=/run/secrets/postgres,readonly','-e','POSTGRES_PASSWORD_FILE=/run/secrets/postgres',
    '-e','POSTGRES_DB=orchard',images.postgres])
  let database = pg()
  const sql = query => docker(['exec',database,'psql','-U','postgres','-d','orchard','-Atc',query])
  await until('PostgreSQL 17', () => sql('SHOW server_version').startsWith('17.12'))
  const orchard = () => start(['--platform','linux/amd64','--network',network,'-p','127.0.0.1::80',...mount(appdata,'/app/App_Data'),
    '-e','HOME=/app/App_Data','-e','OrchardCore__Default__DatabaseProvider=Postgres','-e','OrchardCore__Default__RecipeName=Blog',
    '-e','OrchardCore__Default__Features__0=OrchardCore.HealthChecks','-e','OrchardCore__Default__ConnectionString',images.orchard],
    { OrchardCore__Default__ConnectionString: 'Host=database;Database=orchard;Username=postgres;Password=' + credentials })
  let app = orchard()
  const endpoint = () => 'http://' + docker(['port',app,'80/tcp']) + '/'
  async function pageText(url) { const r = await fetch(url,{signal:AbortSignal.timeout(6000)}); return r.ok && await r.text() }
  await until('Orchard setup page', () => pageText(endpoint()))
  await completeOrchardSetup(endpoint(),site)
  const siteReady = () => until('Blog site backed by PostgreSQL',async () => (await pageText(endpoint()))?.includes(site))
  await siteReady()
  const tableCount = () => Number(sql("select count(*) from pg_tables where schemaname='public'"))
  const tables = tableCount()
  assert.ok(tables > 5)
  console.log('Orchard 3.0.1 served its configured Blog, with', tables, 'PostgreSQL application tables.')
  const appNetworks = () => docker(['inspect','--format','{{json .NetworkSettings.Networks}}',app])
  const before = appNetworks()
  const relay = () => start(['--network','container:' + app,'--read-only','--cap-drop','ALL','--security-opt','no-new-privileges',
    ...mount(binding,'/binding'),python,'python','-IBuc',probe,'80',route])
  let origin = relay()
  const kuma = () => start(['--network','none',...mount(history,'/app/data'),'-e','UPTIME_KUMA_DB_TYPE=sqlite',kumaImage])
  let monitor = kuma()
  const captureServices = () => ({
    orchard:service(app,images.orchard,appdata,'/app/App_Data'),
    postgres:service(database,images.postgres,pgdata,'/var/lib/postgresql/data'),
    kuma:service(monitor,kumaImage,history,'/app/data'),
  })
  const originals = captureServices()
  const frontend = () => start(['--network','container:' + monitor,'--read-only','--cap-drop','ALL','--security-opt','no-new-privileges',
    ...mount(binding,'/binding',true),python,'python','-IBuc',bridge])
  let local = frontend()
  // Test-driver access to the private dashboard. Only the test host forwards loopback to Kuma's port 3001.
  portForward = net.createServer(socket => {
    sockets.add(socket)
    const child = spawn('docker',['exec','-i',monitor,'node','-e',
      "const s=require('node:net').connect(3001,'127.0.0.1');process.stdin.pipe(s);s.pipe(process.stdout);s.on('error',()=>process.exit(1));s.on('close',()=>process.exit())"],
      {stdio:['pipe','pipe','ignore']})
    socket.pipe(child.stdin); child.stdout.pipe(socket)
    child.stdin.on('error',()=>socket.destroy()); child.on('exit',()=>socket.destroy())
    socket.on('error',()=>{}); socket.on('close',()=>{sockets.delete(socket);child.kill()})
  })
  await new Promise((ok,fail)=>{portForward.once('error',fail);portForward.listen(0,'127.0.0.1',ok)})
  const dashboard='http://127.0.0.1:' + portForward.address().port
  await until('upstream Kuma dashboard',()=>pageText(dashboard))
  browser=await launchBrowser()
  const page=await browser.newPage({viewport:{width:1280,height:900}})
  await page.goto(dashboard); await page.getByPlaceholder('Username').fill('packboat')
  await page.locator('#floatingPassword').fill(credentials); await page.locator('#repeat').fill(credentials)
  await page.getByRole('button',{name:'Create',exact:true}).click()
  const login=async () => {
    await until('Kuma setup or dashboard',async()=> await page.getByRole('link',{name:/add new monitor/i}).isVisible() || await page.locator('[data-cy="login-button"]').isVisible() || await page.getByRole('button',{name:/log ?in/i}).isVisible())
    if (await page.getByRole('link',{name:/add new monitor/i}).isVisible()) return
    await page.getByPlaceholder('Username').fill('packboat');await page.getByPlaceholder('Password',{exact:true}).fill(credentials)
    await page.getByRole('button',{name:/log ?in/i}).click()
  }
  await login()
  await page.getByRole('link',{name:/add new monitor/i}).click()
  await page.locator('#name').fill('Orchard availability');await page.locator('#url').fill('http://127.0.0.1:9081/probe')
  await page.locator('#interval').fill('20');await page.getByTestId('save-button').click()
  await page.waitForURL(/dashboard\/\d+/)
  // Read only the monitor's own state. Its UI created the check and its scheduler wrote every heartbeat.
  const historySql=statement=>docker(['exec',monitor,'node','-e',
    "const d=new(require('@louislam/sqlite3').Database)('/app/data/kuma.db',1);d.all(process.argv[1],(e,r)=>{if(e)process.exitCode=1;else console.log(JSON.stringify(r));d.close()})",statement])
  // Kuma stores UTC times in SQLite. Normalize the provider value to ISO UTC while reading.
  const heartbeatColumns = "id,status,strftime('%Y-%m-%dT%H:%M:%fZ',time) AS observedUtc"
  const rows = suffix => JSON.parse(historySql('SELECT ' + heartbeatColumns + ' FROM heartbeat WHERE monitor_id=1 ' + suffix))
  async function observed(expected,after=0) {
    return until('Kuma heartbeat ' + expected,() => {
      const [row] = rows('ORDER BY id DESC LIMIT 1')
      return row?.status === expected && row.id > after ? row : null
    })
  }
  async function captureDashboard(name, status, expectedMessage) {
    await page.getByTestId('monitor-status').filter({hasText:new RegExp('^' + status + '$')}).waitFor()
    await page.evaluate(() => window.scrollTo(0, 0))
    await page.getByRole('cell',{name:expectedMessage,exact:true}).first().waitFor()
    await page.screenshot({path:new URL(name,evidence).pathname,fullPage:true,animations:'disabled'})
  }
  const up = await observed(1)
  await captureDashboard('monitor-up.png','Up','200 - OK')
  assert.equal(appNetworks(),before)
  assert.equal(docker(['inspect','--format','{{.HostConfig.NetworkMode}}',monitor]),'none')
  docker(['stop',app]); const down=await observed(0,up.id)
  await captureDashboard('monitor-down.png','Down','Request failed with status code 503')
  remove(origin);remove(app);remove(database)
  database=pg()
  await until('retained PostgreSQL tables',() => tableCount() === tables)
  app=orchard();await siteReady();origin=relay()
  const recovered=await observed(1,down.id)
  remove(local);remove(monitor);monitor=kuma();local=frontend()
  const reopened=await observed(1,recovered.id)
  const phases = {initial:up,outage:down,recovered,reopened}
  const saved = Object.values(phases)
  assert.deepEqual(rows('AND id IN (' + saved.map(row => row.id).join(',') + ') ORDER BY id'),saved)
  const heartbeats = Object.entries(phases).map(([phase,row]) => ({
    phase,id:row.id,status:row.status === 1 ? 'Up' : 'Down',observedUtc:row.observedUtc,
  }))
  const replacements = captureServices()
  const services = Object.fromEntries(Object.keys(originals).map(key => [key,replacement(originals[key],replacements[key])]))
  assert.equal(new Set(Object.values(services).flatMap(s => [s.before,s.after])).size,6)
  const tablesAfter = tableCount()
  assert.equal(tablesAfter,tables)
  await page.reload();await login();await page.goto(dashboard+'/dashboard/1');await page.getByText('Orchard availability',{exact:true}).last().waitFor()
  await page.getByRole('cell',{name:'Down',exact:true}).first().waitFor()
  await captureDashboard('monitor-recovered.png','Up','200 - OK')
  await writeFile(new URL('receipt.json',evidence),JSON.stringify({platform:'linux/'+arch,orchardPlatform:'linux/amd64',images:{postgres:images.postgres,orchard:images.orchard,kuma:kumaImage,relay:python},tables,heartbeatIds:{up:up.id,down:down.id,recovered:recovered.id,reopened:reopened.id},kumaConfiguration:'upstream dashboard',kumaDatabase:'SQLite',appDatabase:'PostgreSQL'},null,2))
  let incident
  if (severity) {
    const [{intervalSeconds}] = JSON.parse(historySql('SELECT interval AS intervalSeconds FROM monitor WHERE id=1'))
    assert.equal(intervalSeconds,20)
    const containerId = services.orchard.after
    const inspect = () => docker(['inspect','--format','{{.Id}} {{.State.Status}}',containerId])
    const runningUrl = endpoint()
    assert.equal(inspect(),containerId + ' running')
    assert.equal(await directBlog(runningUrl,site),'TitleVerified')
    const [baseline] = rows('ORDER BY id DESC LIMIT 1')
    assert.ok(baseline.id >= reopened.id && baseline.status === 1)

    async function corroborate(row, expectedState, url) {
      const [actualId,containerState] = inspect().split(' ')
      assert.equal(actualId,containerId)
      assert.equal(containerState,expectedState)
      const blog = await directBlog(url,site)
      assert.equal(blog,expectedState === 'running' ? 'TitleVerified' : 'Unreachable')
      const checkedUtc = new Date().toISOString()
      const elapsed = Date.parse(checkedUtc) - Date.parse(row.observedUtc)
      assert.ok(elapsed >= 0 && elapsed <= intervalSeconds * 2000,'Docker and Blog checks must be within two Kuma intervals')
      return {id:row.id,status:row.status === 1 ? 'Up' : 'Down',observedUtc:row.observedUtc,checkedUtc,containerId,containerState,blog}
    }

    // Only the disposable post-replacement Orchard process is terminated. Kuma and the
    // existing relay keep running while the operator expectation remains Running.
    docker(['kill','--signal','KILL',containerId])
    const first = await until('first real Down after Orchard process exit',() =>
      rows('AND id > ' + baseline.id + ' AND status=0 ORDER BY id LIMIT 1')[0])
    const warning = await corroborate(first,'exited',runningUrl)
    await captureDashboard('incident-first-down.png','Down','Request failed with status code 503')
    const second = await until('consecutive Kuma heartbeat',() => rows('AND id > ' + first.id + ' ORDER BY id LIMIT 1')[0])
    assert.equal(second.id,first.id + 1)
    assert.equal(second.status,0)
    assert.ok(Date.parse(second.observedUtc) - Date.parse(first.observedUtc) <= intervalSeconds * 2000)
    const critical = await corroborate(second,'exited',runningUrl)
    await captureDashboard('incident-second-down.png','Down','Request failed with status code 503')

    // Rejoin the restarted Orchard instance’s network namespace using the original relay.
    docker(['stop','-t','1',origin])
    docker(['start',containerId])
    docker(['start',origin])
    await siteReady()
    const restored = await observed(1,second.id)
    assert.equal(restored.id,second.id + 1,'Recovery requires the next real heartbeat after the two failures')
    const recovery = await corroborate(restored,'running',endpoint())
    await captureDashboard('incident-up.png','Up','200 - OK')
    assert.deepEqual(rows('AND id IN (' + [first.id,second.id,restored.id].join(',') + ') ORDER BY id'),[first,second,restored])
    incident = {kind:'ProcessExitDrill',desiredState:'Running',intervalSeconds,samples:[warning,critical,recovery]}
  }
  const completedUtc = new Date().toISOString()
  let previous = startedUtc
  for (const heartbeat of [...heartbeats,...(incident?.samples ?? [])]) {
    assert.equal(new Date(heartbeat.observedUtc).toISOString(),heartbeat.observedUtc)
    assert.ok(heartbeat.observedUtc > previous && heartbeat.observedUtc <= completedUtc,'Kuma observation outside its run interval')
    previous = heartbeat.observedUtc
  }
  await writeFile(new URL('observation.json',evidence),JSON.stringify({schemaVersion:severity ? 2 : 1,runId:id,startedUtc,completedUtc,platform,
    services,route,tablesBefore:tables,tablesAfter,heartbeats,...(incident ? {incident} : {})},null,2))
  console.log('Kuma recorded UP, DOWN and UP through the selected endpoint. Replacements retained the Blog, PostgreSQL tables and Kuma history.',evidence.pathname)
} finally {
  await browser?.close()
  for (const socket of sockets) socket.destroy()
  portForward?.close()
  for(const container of [...containers].reverse()) remove(container)
  for(const name of volumes.reverse()) docker(['volume','rm',name])
  for(const name of networks) docker(['network','rm',name])
  await rm(dir,{recursive:true})
}
