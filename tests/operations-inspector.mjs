import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'

export async function proveOperationsInspector(actors) {
  await verifyOperationsInspector({ ...actors, ...await seedOperationsInventory(actors) })
}

export async function seedOperationsInventory({owner, portalUrl}) {
  const org = owner.project.organizationId
  const headers = { 'X-CSRF': owner.csrfToken }
  const api = portalUrl + '/api/orgs/' + org
  const config = await (await owner.context.request.get(api + '/workspace')).json()
  async function register(kind, name, address) {
    const response = await owner.context.request.post(api + '/workspace/resources', { headers, data:{kind,name,address} })
    assert.equal(response.status(),201,'Create the test resource')
    return (await response.json()).id
  }
  const baseImageId = await register('BaseImage','Inventory base',config.suggestedBaseImage)
  const registryId = await register('Registry','Inventory registry',config.developmentRegistry)
  const additional = await owner.context.request.post(api + '/workspace/projects', {
    headers, data:{name:'Inventory production',shellSettings:'{}',repository:'inventory/production',baseImageId,registryId},
  })
  assert.equal(additional.status(),201,'Create the second image project')
  const project = await additional.json()
  async function create(path, data) {
    const response = await owner.context.request.put(api + '/system/' + path + '/' + randomUUID(), {
      headers, data:{expectedRevision:0,...data},
    })
    assert.equal(response.status(),201,'Create the test '+ path)
    return response.json()
  }
  const service = await create('services', {name:'Inventory service'})
  for (const [name, projectId] of [['Staging',owner.project.id],['Production',project.id]]) {
    const env = await create('environments', { name })
    await create('placements', {serviceId:service.id,environmentId:env.id,projectId,hostedDeploymentId:null})
  }
  return { organizationId:org, service }
}

export async function verifyOperationsInspector({owner, developer, outsider, portalUrl, directory, organizationId, service}) {
  const api = portalUrl + '/api/orgs/' + organizationId + '/system'
  const response = await developer.context.request.get(api)
  assert.equal(response.status(), 200)
  const data = await response.json()
  const scope = name => data.environments.find(environment => environment.name===name)
  const placed = name => data.placements.find(p => p.serviceId===service.id && p.environmentId===scope(name).id)
  const staging = placed('Staging'), production = placed('Production')
  assert.notEqual(staging.projectId,production.projectId)
  const missingResponse = await owner.context.request.put(api + '/environments/' + randomUUID(), {
    headers:{'X-CSRF':owner.csrfToken}, data:{expectedRevision:0,name:'No Inventory placement'},
  })
  assert.equal(missingResponse.status(),201)
  const missing = await missingResponse.json()
  const run = JSON.parse(await readFile(new URL('../docs/reviews/connected-services/observation.json', import.meta.url), 'utf8'))
  const newer = JSON.parse(await readFile(new URL('../docs/reviews/orchard-severity/observation.json', import.meta.url), 'utf8'))
  const outage = run.heartbeats.find(beat => beat.phase === 'outage')
  assert.equal(newer.heartbeats.find(beat => beat.phase === 'outage').id, outage.id)
  // Full qualification already stores the newer run. A focused run must have the same default selection.
  for (const observation of [run, newer]) {
    const recorded = await owner.context.request.post(api + '/connected-service-runs', {
      headers:{'X-CSRF':owner.csrfToken}, data:observation,
    })
    assert.ok([200,201].includes(recorded.status()), 'Record the archived observation')
    assert.deepEqual(await recorded.json(),observation)
  }
  const credentials = await developer.context.storageState()
  const context = await developer.context.browser().newContext({storageState:{...credentials,origins:[]},
    viewport:{width:1440,height:940},reducedMotion:'reduce'})
  const page = await context.newPage()
  const writes = [], errors = []
  page.on('request',req => {
    if (new URL(req.url()).pathname.startsWith('/api/') && !['GET','HEAD','OPTIONS'].includes(req.method())) writes.push(req.method())
  })
  page.on('pageerror',error => errors.push(error.message))
  const node = 'service:' + service.id
  const url = (view, placement = staging, more = {}) => portalUrl + '/?' + new URLSearchParams({
    view, organization:organizationId, project:placement.projectId, mapEnvironment:placement.environmentId, mapNode:node,...more,
  })
  const inspector = page.getByRole('complementary',{name:'Dependency inspector'})
  const realization = inspector.getByRole('region',{name:'Environment placement'})
  const environments = page.getByRole('combobox',{name:'Environment',exact:true})
  const surfaces = page.getByRole('navigation',{name:'Resource views'})
  const top = page.getByRole('navigation',{name:'Packboat'})
  async function expectPlacement(placement) {
    await inspector.getByRole('heading',{name:service.name,exact:true}).waitFor()
    await realization.getByText(placement.id,{exact:true}).waitFor()
    await realization.getByText(data.environments.find(e=>e.id===placement.environmentId).name,{exact:true}).waitFor()
    assert.equal(await environments.inputValue(),placement.environmentId)
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),node)
  }
  const screenshot = name => page.screenshot({path:join(directory,'operations-'+name+'.png'),fullPage:true,animations:'disabled'})
  try {
    await page.goto(url('business-map'))
    await expectPlacement(staging)
    await screenshot('business-map')
    await top.getByRole('link',{name:'Workbench',exact:true}).click()
    await expectPlacement(staging)
    await page.getByRole('heading',{name:'Releases',exact:true}).waitFor()
    await environments.focus()
    await environments.selectOption(production.environmentId)
    await expectPlacement(production)
    assert.equal(new URL(page.url()).searchParams.get('project'),production.projectId)
    assert.equal(await environments.evaluate(node => node === document.activeElement),true)
    await screenshot('workbench')
    await page.goBack()
    await expectPlacement(staging)
    await page.goForward()
    await expectPlacement(production)
    assert.equal(await top.getByRole('link',{name:'Harbor',exact:true}).count(),0)
    await page.goto(url('harbor-review',production))
    await expectPlacement(production)
    await page.getByRole('heading',{name:'Releases',exact:true}).waitFor()
    const migrated = page.url()
    assert.equal(new URL(migrated).searchParams.get('view'),'releases')
    await page.reload()
    await expectPlacement(production)
    assert.equal(page.url(),migrated)
    assert.equal(await page.locator('.harbor-map').count(),0)
    await page.getByRole('link',{name:'Connected services',exact:true}).click()
    const recordedRun = page.getByRole('combobox',{name:'Recorded run',exact:true})
    const target = page.getByRole('region',{name:'Recorded target'})
    const history = page.getByRole('region',{name:'Incident assessment'})
    await target.getByText(newer.runId,{exact:true}).waitFor()
    assert.equal(await recordedRun.inputValue(),newer.runId)
    await recordedRun.selectOption(run.runId)
    await target.getByText(run.runId,{exact:true}).waitFor()
    await page.getByRole('button',{name:'PostgreSQL',exact:true}).click()
    const heartbeat = page.getByRole('button',{name:'Inspect heartbeat #'+outage.id,exact:true})
    await heartbeat.focus()
    await page.keyboard.press('Enter')
    async function expectHistoricalSelection(view) {
      await page.waitForURL(address => address.searchParams.get('view') === view)
      await target.getByText(run.runId,{exact:true}).waitFor()
      await history.locator('time[datetime="'+outage.observedUtc+'"]').waitFor()
      await history.getByText('Expected stop',{exact:true}).first().waitFor()
      assert.equal(await recordedRun.inputValue(),run.runId)
      assert.equal(await heartbeat.getAttribute('aria-pressed'),'true')
      const params = new URL(page.url()).searchParams
      for (const [key,value] of Object.entries({
        observation:run.runId, heartbeat:String(outage.id), service:'postgres',
        mapEnvironment:production.environmentId, mapNode:node, project:production.projectId,
      })) assert.equal(params.get(key),value,key)
      await page.getByRole('complementary',{name:'Service evidence'}).getByRole('heading',{name:'PostgreSQL',exact:true}).waitFor()
    }
    await expectHistoricalSelection('connected-services')
    const historyUrl = page.url()
    const retired = new URL(historyUrl)
    retired.searchParams.set('view','harbor-connected-services')
    await page.goto(retired.href)
    await expectHistoricalSelection('connected-services')
    assert.equal(page.url(),historyUrl)
    await screenshot('recorded-workbench')
    await page.setViewportSize({width:320,height:780})
    await expectHistoricalSelection('connected-services')
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth+1),'Recorded selection overflowed')
    await page.screenshot({path:join(directory,'operations-compact-recorded-workbench.png'),animations:'disabled'})
    await page.reload()
    await expectHistoricalSelection('connected-services')
    await top.getByRole('link',{name:'Business map',exact:true}).click()
    await expectHistoricalSelection('business-connected-services')
    await page.goBack()
    await expectHistoricalSelection('connected-services')
    await page.getByRole('link',{name:'Return to Releases',exact:true}).click()
    await expectPlacement(production)
    await surfaces.getByRole('link',{name:'Business map',exact:true}).focus()
    await page.keyboard.press('Enter')
    await page.getByRole('region',{name:'Business map',exact:true}).waitFor()
    assert.equal(await page.evaluate(()=>document.activeElement?.id),'workspace-main')
    await page.keyboard.press('Tab')
    assert.ok(await page.evaluate(()=>document.querySelector('main')?.contains(document.activeElement)))
    const placementLink = page.locator('[data-map-node="placement:' + production.id + '"] a')
    await placementLink.focus()
    await page.keyboard.press('Enter')
    const heading = inspector.getByRole('heading',{name:service.name+' · Production',exact:true})
    await heading.waitFor()
    assert.equal(await heading.evaluate(el=>document.activeElement===el),true)
    await environments.selectOption(missing.id)
    await inspector.getByRole('heading',{name:service.name,exact:true}).waitFor()
    await realization.getByText('No placement is configured for this service in this environment.').waitFor()
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),node)
    await surfaces.getByRole('link',{name:'Workbench Releases',exact:true}).focus()
    await page.keyboard.press('Enter')
    await page.getByText('There is no image project to open for this service in the selected environment.').waitFor()
    assert.equal(await page.evaluate(()=>document.activeElement?.id),'workspace-main')
    assert.equal(await page.getByRole('heading',{name:'Releases',exact:true}).count(),0)
    await environments.selectOption(staging.environmentId)
    await expectPlacement(staging)

    await page.goto(url('harbor-review',staging,{project:production.projectId}))
    await page.getByRole('link',{name:'Open selected image project'}).waitFor()
    assert.equal(await page.getByRole('heading',{name:'Releases',exact:true}).count(),0)
    await page.getByRole('link',{name:'Open selected image project'}).click()
    await expectPlacement(staging)
    await page.goto(url('releases',staging,{mapNode:'service:'+randomUUID()}))
    await page.getByRole('heading',{name:'Resource unavailable'}).waitFor()
    assert.equal(await inspector.count(),0)
    await page.getByRole('link',{name:'Clear resource selection'}).click()
    await page.getByRole('heading',{name:'Releases',exact:true}).waitFor()

    const interrupt = route => route.fulfill({status:503,body:'Unavailable'})
    await context.route(api,interrupt)
    await page.goto(url('harbor-review'))
    await page.getByRole('alert').filter({hasText:'The configured resources could not be refreshed.'}).waitFor()
    assert.equal(await inspector.count(),0)
    await context.unroute(api,interrupt)
    await page.getByRole('button',{name:'Retry reading resources'}).click()
    await expectPlacement(staging)
    const otherPage = await outsider.context.newPage()
    try {
      await otherPage.goto(url('harbor-review'))
      await otherPage.getByText('This project is unavailable.').waitFor()
      assert.equal(await otherPage.getByText(service.id,{exact:true}).count(),0)
    } finally { await otherPage.close() }
    assert.deepEqual(writes,[])
    assert.deepEqual(errors,[])
    console.log('Shared operations inspector: authenticated environment and project alignment, exact links, Back/Forward, keyboard focus, reflow, unavailable selection, and retry. Zero browser API writes.')
  } finally { await context.close() }
}
