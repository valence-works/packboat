import assert from 'node:assert/strict'
import { randomBytes, randomUUID } from 'node:crypto'
import { writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { setTimeout } from 'node:timers/promises'
import { openKumaDashboard } from '../tools/kuma-dashboard.mjs'

const DashboardUser = 'packboat'
async function signIn(page, url, password, setup = false) {
  await page.goto(url,{waitUntil:'domcontentloaded'})
  await page.getByPlaceholder('Username').fill(DashboardUser)
  if (setup) {
    await page.locator('#floatingPassword').fill(password)
    await page.locator('#repeat').fill(password)
    await page.getByRole('button',{name:'Create',exact:true}).click()
    await page.getByRole('link',{name:/add new monitor/i}).or(page.getByRole('button',{name:/^log ?in$/i})).first().waitFor()
    if (await page.getByRole('link',{name:/add new monitor/i}).isVisible()) return
    await page.getByPlaceholder('Username').fill(DashboardUser)
  }
  await page.getByPlaceholder('Password',{exact:true}).fill(password)
  await page.getByRole('button',{name:/^log ?in$/i}).click()
  await page.getByRole('link',{name:/add new monitor/i}).waitFor()
}

async function loseKumaAcknowledgement(page, address) {
  let upgraded = false, dropping = false, attempts = 0, acknowledgedId
  await page.routeWebSocket(url => url.host === new URL(address).host && url.pathname === '/socket.io/', client => {
    const upstream = client.connectToServer()
    let pending
    client.onMessage(message => {
      if (message === '5') upgraded = true
      if (typeof message === 'string') {
        const add = /^42(\d+)\["add",/.exec(message)
        if (add && dropping) {
          attempts++
          pending = add[1]
        }
      }
      upstream.send(message)
    })
    upstream.onMessage(message => {
      if (pending && typeof message === 'string' && message.startsWith('43' + pending + '[')) {
        const [result] = JSON.parse(message.slice(2 + pending.length))
        if (result?.ok && Number.isInteger(result.monitorID)) {
          acknowledgedId = result.monitorID
          return
        }
      }
      client.send(message)
    })
  })
  return { upgraded: () => upgraded, dropNextAdd: () => { dropping = true }, receipt: () => acknowledgedId && { checkId:acknowledgedId, attempts } }
}

export async function proveKumaRecovery({owner,developer,portalUrl,externalDraft,project,signInOwner,restartWorker,docker,directory,until}) {
  const org = project.organizationId
  const runtime = portalUrl + '/api/orgs/' + org + '/runtime'
  const system = portalUrl + '/api/orgs/' + org + '/system'
  const launch = randomUUID(), application = randomUUID(), service = randomUUID(), environment = randomUUID()
  const berth = runtime + '/berth'
  const headers = { 'X-CSRF': owner.csrfToken }
  const get = async url => expect(await owner.context.request.get(url))
  const post = async (url,data,status = 200) => expect(await owner.context.request.post(url,{headers,data}),status)
  const put = async (url,data) => expect(await owner.context.request.put(url,{headers,data}),201)
  async function expect(response,status = 200) {
    assert.equal(response.status(),status,await response.text())
    return response.json()
  }
  const dashboardBrowser = owner.context.browser()
  assert.ok(dashboardBrowser)
  let page, dashboard, setupSession, recoverySession, freshOwner, app, fingerprint
  try {
    const draft = { ...externalDraft,id:launch,name:'Kuma recovery application' }
    const reviewedImage = await post(runtime + '/review',draft)
    await post(berth,{...draft,review:reviewedImage},202)
    app = await until(async () => { const {run} = await get(berth); return run?.status === 'Running' && run },'Expected running application')
    const {target} = await get(system + '/direct-source')
    await put(system + '/services/' + service,{name:'Kuma application',expectedRevision:0})
    await put(system + '/environments/' + environment,{name:'Kuma qualification',expectedRevision:0})
    await put(system + '/placements/' + application,
      {serviceId:service,environmentId:environment,projectId:null,hostedDeploymentId:null,localLaunchId:launch,target,expectedRevision:0})

    const route = values => portalUrl + '/?' + new URLSearchParams({organization:org,project:project.id,view:'deployment-preview',...values})
    page = await owner.context.newPage()
    await page.setViewportSize({width:1400,height:960})
    await page.goto(route({previewEnv:environment,previewApplication:application}))
    await page.getByLabel('Monitoring template',{exact:true}).selectOption('uptime-kuma')
    await page.getByLabel('HTTP endpoint',{exact:true}).selectOption(draft.appPath)
    await page.getByRole('button',{name:'Review deployment',exact:true}).click()
    await page.getByText('Uptime Kuma · 2.5.13',{exact:true}).waitFor()
    await page.getByText('Reviewed Kuma check settings',{exact:true}).click()
    await page.getByText('http://127.0.0.1:9081/probe',{exact:true}).waitFor()
    const execution = new URL(page.url()).searchParams.get('execution')
    assert.ok(execution)
    const endpoint = system + '/monitoring/executions/' + execution
    const reviewed = await get(endpoint)
    assert.equal(reviewed.status,'Reviewed')
    fingerprint = reviewed.fingerprint
    const checkedResources = (type,action) => docker(type,'ls',...(type === 'container' ? ['-a','--no-trunc'] : []),'-q',
      '--filter','label=io.packboat.plan=' + fingerprint,'--filter','label=io.packboat.action=' + action).split('\n').filter(Boolean)
    for (const action of ['history','binding']) assert.deepEqual(checkedResources('volume',action),[])
    for (const action of ['monitor','connect','bridge']) assert.deepEqual(checkedResources('container',action),[])
    await page.getByRole('button',{name:'Approve deployment',exact:true}).click()
    const waiting = await until(async () => {
      const result = await get(endpoint)
      return ['AwaitingSetup','Uncertain','Failed','NeedsReview'].includes(result.status) && result
    },'Kuma did not reach dashboard setup')
    assert.equal(waiting.status,'AwaitingSetup',JSON.stringify(waiting.steps))
    assert.ok(waiting.canResume)
    const setup = page.getByRole('region',{name:'Kuma dashboard setup'})
    const monitor = waiting.steps.find(step => step.id === 'monitor').providerId
    const history = waiting.steps.find(step => step.id === 'history').providerId
    await setup.getByText('node tools/kuma-dashboard.mjs ' + monitor,{exact:true}).waitFor()
    await page.screenshot({path:resolve(directory,'monitoring-kuma-dashboard-setup.png'),animations:'disabled'})
    await page.setViewportSize({width:390,height:844})
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1),'Kuma setup overflows at phone width')
    await page.setViewportSize({width:1400,height:960})
    assert.equal((await developer.context.request.get(endpoint)).status(),200)
    assert.equal((await (await developer.context.request.get(endpoint)).json()).canResume,false)
    assert.equal(docker('inspect','--format','{{.HostConfig.NetworkMode}}',monitor),'none')
    assert.equal(docker('port',monitor),'')

    const monitorStamp = docker('inspect','--format','{{.Id}} {{.Created}} {{.State.StartedAt}}',monitor)
    const readDatabase = statement => JSON.parse(docker('exec',monitor,'node','-e',
      "const d=new(require('@louislam/sqlite3').Database)('/app/data/kuma.db',1);d.all(process.argv[1],(e,r)=>{if(e)process.exitCode=1;else console.log(JSON.stringify(r));d.close()})",statement))
    dashboard = await openKumaDashboard(monitor)
    await until(async () => (await fetch(dashboard.url,{signal:AbortSignal.timeout(6000)})).ok,'Kuma dashboard did not start')
    assert.equal((await fetch(dashboard.url,{headers:{Origin:'https://another-origin.invalid'}})).status,403)
    // Kuma closes a quiet connection after five seconds. The next page stays empty when it is asked for on a connection that is just being closed.
    const connections = () => docker('top',monitor).split('\n').filter(line => line.includes("require('node:net')")).length
    await (await fetch(dashboard.url)).text()
    assert.ok(connections() > 0,'The dashboard should use its connection again')
    await setTimeout(4000)
    assert.equal(connections(),0,'The dashboard kept a connection that Kuma is about to close')
    const password = randomBytes(32).toString('hex')
    setupSession = await dashboardBrowser.newContext()
    const kumaPage = await setupSession.newPage()
    const fault = await loseKumaAcknowledgement(kumaPage,dashboard.url)
    await signIn(kumaPage,dashboard.url,password,true)
    await until(fault.upgraded,'Kuma did not upgrade its dashboard connection')
    assert.deepEqual(readDatabase('SELECT id FROM monitor'),[])
    const check = waiting.plan.dashboardCheck
    async function saveCheck(description) {
      await kumaPage.getByRole('link',{name:/add new monitor/i}).click()
      await kumaPage.locator('#name').fill(check.name)
      await kumaPage.locator('#description').fill(description)
      await kumaPage.locator('#url').fill(check.url)
      await kumaPage.locator('#interval').fill(String(check.intervalSeconds))
      await kumaPage.locator('#maxRetries').fill(String(check.retries))
      await kumaPage.locator('#maxRedirects').fill(String(check.redirects))
      await kumaPage.getByTestId('save-button').click()
    }

    // A check with the same friendly name and route but a different deployment marker
    // must not be adopted. Remove that disposable check through Kuma's dashboard.
    await saveCheck('Separate operator check')
    await kumaPage.waitForURL(/dashboard\/\d+$/)
    const foreignId = Number(new URL(kumaPage.url()).pathname.split('/').at(-1))
    await page.getByRole('button',{name:'Verify Kuma check',exact:true}).click()
    const refused = await until(async () => {
      const result = await get(endpoint)
      return result.status === 'NeedsReview' && result
    },'Packboat did not refuse the same-name check')
    assert.equal(refused.steps.find(step => step.id === 'check').providerId,null)
    assert.equal(refused.canResume,true)
    await kumaPage.getByRole('button',{name:'Delete',exact:true}).click()
    await kumaPage.getByRole('button',{name:'Yes',exact:true}).click()
    await until(() => readDatabase('SELECT id FROM monitor').length === 0,'Kuma did not remove the test check')

    fault.dropNextAdd()
    await saveCheck(check.description)
    const lost = await until(fault.receipt,'Kuma did not acknowledge a committed dashboard save')
    assert.notEqual(lost.checkId,foreignId)
    assert.equal(lost.attempts,1)
    assert.ok(new URL(kumaPage.url()).pathname.includes('/add'), 'Dashboard received the suppressed acknowledgement')
    assert.deepEqual(readDatabase('SELECT id FROM monitor'),[{id:lost.checkId}])
    const rows = () => readDatabase('SELECT id, monitor_id AS checkId, status, time FROM heartbeat ORDER BY id')
    const first = await until(() => rows().find(row => row.checkId === lost.checkId && row.status === 1),'Kuma did not record its first HTTP success')
    assert.equal((await get(endpoint)).steps.find(step => step.id === 'check').providerId,null)
    await setupSession.close(); setupSession = null
    await restartWorker()

    recoverySession = await dashboardBrowser.newContext()
    const reopened = await recoverySession.newPage()
    await signIn(reopened,dashboard.url,password)
    await reopened.getByText(check.name,{exact:true}).first().click()
    await reopened.waitForURL(new RegExp('/dashboard/' + lost.checkId + '$'))
    await reopened.getByRole('cell',{name:'200 - OK',exact:true}).first().waitFor()
    await reopened.screenshot({path:resolve(directory,'monitoring-kuma-retained-heartbeat.png'),animations:'disabled'})

    freshOwner = await signInOwner()
    await freshOwner.page.goto(route({execution}))
    await freshOwner.page.getByRole('button',{name:'Verify Kuma check',exact:true}).click()
    const recovered = await until(async () => {
      const result = await get(endpoint)
      return result.status === 'Succeeded' && result
    },'Packboat did not reconcile the dashboard check')
    assert.equal(recovered.status,'Succeeded',JSON.stringify(recovered.steps))
    assert.deepEqual(recovered.steps.filter(step => step.id !== 'check'),waiting.steps.filter(step => step.id !== 'check'))
    const checkReceipt = recovered.steps.find(step => step.id === 'check')
    assert.equal(checkReceipt.providerId,monitor + ':' + lost.checkId)
    assert.equal(checkReceipt.attempts,0)
    assert.equal(recovered.availability.state,'Up')
    assert.equal(docker('inspect','--format','{{.Id}} {{.Created}} {{.State.StartedAt}}',monitor),monitorStamp)
    assert.equal(recovered.steps.find(step => step.id === 'history').providerId,history)
    assert.deepEqual(readDatabase('SELECT id FROM monitor'),[{id:lost.checkId}])
    const next = await until(() => rows().find(row => row.checkId === lost.checkId && row.id > first.id && row.status === 1),'Recovered check stopped sampling')
    assert.deepEqual(rows().find(row => row.id === first.id),first)
    await freshOwner.page.locator('[data-action-id="check"] summary').click()
    await freshOwner.page.getByText(checkReceipt.providerId,{exact:true}).waitFor()
    await freshOwner.page.screenshot({path:resolve(directory,'monitoring-kuma-recovered.png'),animations:'disabled'})
    await writeFile(resolve(directory,'monitoring-kuma-recovery.json'),JSON.stringify({
      component:reviewed.plan.template,platform:reviewed.plan.target.platform,execution,fingerprint,dashboardCheck:check,
      refusedSameNameCheckId:foreignId,dashboardCreateRequests:lost.attempts,droppedProviderCheckId:lost.checkId,recoveredProviderCheckId:lost.checkId,
      monitor,retainedVolume:history,retainedHeartbeat:first,subsequentHeartbeat:next,providerCheckCount:1,
      before:waiting.steps,after:recovered.steps
    },null,2))
    console.log('Kuma dashboard recovery: one check creation, lost acknowledgement, same check ID and retained heartbeat through worker restart and fresh sign-ins.')
  } finally {
    await freshOwner?.context.close()
    await recoverySession?.close()
    await setupSession?.close()
    await dashboard?.close()
    await page?.close()
    if (fingerprint) {
      for (const type of ['container','volume']) {
        const ids = docker(type,'ls',...(type === 'container' ? ['-a'] : []),'-q','--filter','label=io.packboat.plan=' + fingerprint).split('\n').filter(Boolean)
        if (ids.length) docker(type,'rm',...(type === 'container' ? ['-f'] : []),...ids)
      }
    }
    if (app) {
      await post(berth + '/' + launch + '/stop',{},202)
      await until(async () => (await get(berth)).run.status === 'Stopped','Application remained running')
      await post(berth + '/' + launch + '/remove',{},202)
      await until(async () => (await get(berth)).run.status === 'Removed','Application remained in its slot')
    }
  }
}
