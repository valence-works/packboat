import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'

const files = [
  '../docs/reviews/connected-services/observation.json',
  '../docs/reviews/orchard-severity/observation.json',
]

export async function verifyLayeredEnvironmentMap({owner, developer, outsider, portalUrl, directory, organizationId, service, placements:fixturePlacements}) {
  const api = portalUrl + '/api/orgs/' + organizationId + '/system'
  const headers = { 'X-CSRF': owner.csrfToken }
  const emptyId = randomUUID()
  const empty = await owner.context.request.put(api + '/environments/' + emptyId, {
    headers, data: {name:'Spare environment', expectedRevision:0},
  })
  assert.equal(empty.status(),201)
  const [legacy, drill] = await Promise.all(files.map(async file => JSON.parse(await readFile(new URL(file,import.meta.url),'utf8'))))
  for (const record of [legacy, drill]) {
    const saved = await owner.context.request.post(api + '/connected-service-runs', {headers, data:record})
    assert.ok([200,201].includes(saved.status()), 'Exact recorded qualification')
    assert.deepEqual(await saved.json(),record)
  }
  async function get(actor,path) {
    const response = await actor.context.request.get(path)
    assert.equal(response.status(),200)
    return response.json()
  }
  const inventory = await get(developer,api)
  const staging = inventory.environments.find(e=>e.name==='Staging')
  const placement = inventory.placements.find(p=>p.environmentId===staging.id && p.serviceId===service.id)
  assert.ok(placement)
  const impact = await get(developer,api + '/connected-service-runs/' + drill.runId + '/impact')
  const [warning, critical, recovered] = drill.incident.samples.map(sample=>impact.events.find(e=>e.heartbeatId===sample.id))
  assert.deepEqual([warning.severity,critical.severity,recovered.severity],['Warning','Critical','Recovered'])
  const legacyImpact = await get(developer,api + '/connected-service-runs/' + legacy.runId + '/impact')
  const expectedStop = legacyImpact.events.find(e=>e.heartbeatId===legacy.heartbeats.find(h=>h.phase==='outage').id)
  assert.equal(expectedStop.severity,'Expected stop')
  const context = await developer.context.browser().newContext({
    storageState:await developer.context.storageState(),viewport:{width:1440,height:940},reducedMotion:'no-preference',
  })
  const page = await context.newPage()
  const writes = [], errors = []
  page.on('request',req=>{
    if (new URL(req.url()).pathname.startsWith('/api/') && !['GET','HEAD','OPTIONS'].includes(req.method())) writes.push(req.method())
  })
  page.on('pageerror',error=>errors.push(error.message))
  const href = (params={}) => portalUrl + '/?' + new URLSearchParams({view:'business-map',organization:organizationId,...params})
  const map = page.getByRole('region',{name:'Business map',exact:true})
  const inspector = map.getByRole('complementary',{name:'Dependency inspector'})
  const diagram = map.getByRole('region',{name:'Configured dependency map'})
  const environments = map.getByRole('region',{name:'Environments'})
  const resourceHeading = map.getByRole('heading',{name:'Resources in Staging',exact:true})
  const deploymentHeading = map.getByRole('heading',{name:'Deployment evidence',exact:true})
  const archive = page.getByRole('region',{name:'Recorded dependencies'})
  const assessment = page.getByRole('region',{name:'Incident assessment'})
  const isFocused = locator => locator.evaluate(el=>el===document.activeElement)
  async function press(locator) {
    await locator.focus()
    await page.keyboard.press('Enter')
  }
  async function capture(name, width, fullPage=false) {
    await page.setViewportSize({width,height:940})
    await page.evaluate(async () => {
      window.scrollTo(0,0)
      await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))
    })
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth+1), 'Map reflow at '+width)
    await page.screenshot({path:join(directory,'layered-map-'+name+'.png'),fullPage,animations:'disabled'})
  }
  async function heartbeat(event) {
    await press(page.getByRole('button',{name:'Inspect heartbeat #'+event.heartbeatId,exact:true}))
    await assessment.locator('time[datetime="'+event.observedUtc+'"]').first().waitFor()
    assert.equal(new URL(page.url()).searchParams.get('heartbeat'),String(event.heartbeatId))
  }

  try {
    await page.goto(href())
    await diagram.waitFor()
    assert.equal(new URL(page.url()).searchParams.has('mapLayer'),false)
    await page.getByRole('link',{name:'Layered map',exact:true}).focus()
    await page.keyboard.press('Enter')
    await environments.waitFor()
    assert.ok(await isFocused(environments.getByRole('heading')))
    await environments.getByText('Unavailable',{exact:true}).waitFor()
    await environments.getByRole('link',{name:'Staging 1 service placement',exact:true}).waitFor()
    await capture('environments',1440)
    await press(environments.getByRole('link',{name:/Staging/}))
    await resourceHeading.waitFor()
    assert.ok(await isFocused(resourceHeading))
    assert.equal(new URL(page.url()).searchParams.get('mapEnvironment'),staging.id)
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),'environment:'+staging.id)
    await press(diagram.getByRole('link',{name:new RegExp(service.name)}).first())
    await inspector.getByText(placement.id,{exact:true}).waitFor()
    assert.ok(await isFocused(inspector.getByRole('heading',{name:service.name+' · Staging',exact:true})))
    const resourceUrl = page.url()
    await map.getByText('Read configured relationships',{exact:true}).click()
    await map.locator('.bm-relationship-list').getByText('Assigned to environment',{exact:true}).waitFor()
    await capture('resources',1440,true)
    await capture('tablet',768,true)
    await page.setViewportSize({width:1440,height:940})

    await press(map.getByRole('link',{name:'View deployment evidence',exact:true}))
    await deploymentHeading.waitFor()
    assert.ok(await isFocused(deploymentHeading))
    await map.getByText('Unavailable',{exact:true}).waitFor()
    assert.equal(await map.getByRole('link',{name:'Add monitoring to this application'}).count(),0)
    const evidenceUrl = page.url()
    await page.reload()
    await deploymentHeading.waitFor()
    await inspector.getByText(placement.id,{exact:true}).waitFor()
    await page.goBack()
    await resourceHeading.waitFor()
    assert.equal(page.url(),resourceUrl)
    await page.goForward()
    await deploymentHeading.waitFor()
    assert.equal(page.url(),evidenceUrl)

    await map.getByRole('combobox',{name:'Environment',exact:true}).selectOption(emptyId)
    await map.getByRole('heading',{name:'Resources in Spare environment',exact:true}).waitFor()
    await inspector.getByText('No placement is configured for this service in this environment.').waitFor()
    assert.equal(await map.getByRole('link',{name:'View deployment evidence',exact:true}).count(),0)
    assert.equal(await map.getByRole('link',{name:'Workbench Releases',exact:true}).count(),0)
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),'service:'+service.id)
    await capture('compact-missing',320,true)
    await page.goto(evidenceUrl)
    await deploymentHeading.waitFor()
    await press(map.getByRole('link',{name:'Recorded observations',exact:true}))
    await archive.waitFor()
    assert.equal(await page.evaluate(()=>document.activeElement?.id),'workspace-main')
    assert.equal(new URL(page.url()).searchParams.get('observation'),drill.runId)
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),'placement:'+placement.id)
    await heartbeat(warning)
    assert.equal(await archive.locator('[data-signal="fire"]').count(),0)
    const smoke = archive.locator('[data-relationship="http"] [data-signal="smoke"]')
    await smoke.waitFor({state:'visible'})
    await archive.getByText('Dependency impact',{exact:true}).waitFor()
    await heartbeat(critical)
    await archive.getByRole('button',{name:'Inspect Orchard Core',exact:true}).waitFor()
    const direct = archive.getByRole('button',{name:'Orchard Core',exact:true})
    await direct.getByText('Critical',{exact:true}).waitFor()
    assert.equal(await direct.locator('[data-signal="fire"]').count(),1)
    const signals = archive.locator('[data-signal]')
    assert.equal(await signals.count(),2)
    for (const signal of await signals.all()) {
      await signal.evaluate(image=>image.decode())
      assert.notEqual(await signal.evaluate(image=>getComputedStyle(image).animationName),'none')
    }
    assert.equal(await archive.getByRole('button',{name:'Uptime Kuma',exact:true}).locator('[data-signal]').count(),0)
    await archive.getByRole('button',{name:'PostgreSQL',exact:true}).getByText('Unknown',{exact:true}).waitFor()
    await archive.locator('[data-relationship="http"]').getByText('Degraded',{exact:true}).waitFor()
    await press(archive.getByRole('button',{name:'PostgreSQL',exact:true}))
    await page.getByRole('complementary',{name:'Service evidence'}).getByRole('heading',{name:'PostgreSQL'}).waitFor()
    await press(archive.getByRole('button',{name:'Inspect Orchard Core',exact:true}))
    assert.ok(await isFocused(direct))
    assert.equal(new URL(page.url()).searchParams.get('service'),'orchard')
    const motion = archive.getByRole('button',{name:'Animate recorded signals',exact:true})
    assert.equal(await motion.getAttribute('aria-pressed'),'true')
    await press(motion)
    assert.equal(await motion.getAttribute('aria-pressed'),'false')
    assert.equal(await smoke.evaluate(el=>getComputedStyle(el).animationName),'none')
    assert.equal(await direct.locator('[data-signal]').evaluate(el=>getComputedStyle(el).animationName),'none')
    await page.reload()
    await direct.getByText('Critical',{exact:true}).waitFor()
    assert.equal(await motion.getAttribute('aria-pressed'),'false')
    await press(motion)
    await page.emulateMedia({reducedMotion:'reduce'})
    await archive.getByText('Static signals follow your reduced-motion setting.').waitFor()
    assert.equal(await smoke.evaluate(el=>getComputedStyle(el).animationName),'none')
    assert.equal(await motion.getAttribute('aria-pressed'),'false')
    assert.equal(await direct.locator('[data-signal]').evaluate(el=>getComputedStyle(el).animationName),'none')
    await capture('recorded-critical',1440,true)
    await capture('compact-recorded',320,true)
    const archiveUrl = page.url()
    await page.reload()
    await assessment.locator('time[datetime="'+critical.checkedUtc+'"]').waitFor()
    assert.equal(page.url(),archiveUrl)
    await archive.getByRole('button',{name:'Orchard Core',exact:true}).getByText('Critical',{exact:true}).waitFor()

    await heartbeat(recovered)
    assert.equal(await archive.locator('[data-signal]').count(),0)
    await page.goBack()
    await archive.getByRole('button',{name:'Inspect Orchard Core',exact:true}).waitFor()
    await page.getByRole('combobox',{name:'Recorded run',exact:true}).selectOption(legacy.runId)
    await heartbeat(expectedStop)
    await archive.getByRole('button',{name:'Orchard Core',exact:true}).getByText('Expected stop',{exact:true}).waitFor()
    assert.equal(await archive.locator('[data-signal]').count(),0)
    await press(page.getByRole('navigation',{name:'Recorded run views'}).getByRole('link',{name:'Workbench',exact:true}))
    await page.getByRole('region',{name:'Recorded service inventory'}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('heartbeat'),String(expectedStop.heartbeatId))
    await press(page.getByRole('link',{name:'Return to layered map',exact:true}))
    await deploymentHeading.waitFor()
    assert.equal(page.url(),evidenceUrl)
    assert.equal(await map.locator('[data-signal]').count(),0)

    await page.goto(href({mapLayer:'evidence',mapEnvironment:staging.id,mapNode:'placement:'+randomUUID()}))
    await map.getByRole('heading',{name:'Resource unavailable',exact:true}).waitFor()
    assert.equal(await inspector.count(),0)
    await press(map.getByRole('link',{name:'Clear resource selection',exact:true}))
    await inspector.getByRole('heading',{name:staging.name,exact:true}).waitFor()
    assert.ok(await isFocused(deploymentHeading))
    const foreign = await outsider.context.newPage()
    try {
      await foreign.goto(evidenceUrl)
      await foreign.getByRole('heading',{name:'Organization unavailable',exact:true}).waitFor()
    } finally { await foreign.close() }

    if (fixturePlacements) {
      // The full qualification uses a completed authorized hosted operation.
      const expected = fixturePlacements.find(p=>p.deployment)
      assert.ok(expected,'The full fixture must provide a recorded hosted operation')
      const ownerData = await get(owner,api)
      const recorded = ownerData.placements.find(p=>p.id===expected.id)
      assert.deepEqual(recorded?.deployment,expected.deployment)
      const ownerPage = await owner.context.newPage()
      try {
        await ownerPage.goto(href({mapLayer:'evidence',mapEnvironment:recorded.environmentId,mapNode:'placement:'+recorded.id}))
        const ownerInspector = ownerPage.getByRole('complementary',{name:'Dependency inspector'})
        await ownerInspector.getByText(recorded.deployment.image,{exact:true}).waitFor()
        const operation = ownerInspector.getByRole('link',{name:'Inspect hosted operation',exact:true})
        assert.equal(new URL(await operation.getAttribute('href'),portalUrl).searchParams.get('operation'),recorded.deployment.id)
      } finally { await ownerPage.close() }
    }
    assert.deepEqual(writes,[])
    assert.deepEqual(errors,[])
    console.log('Layered map: scoped resources, shared inspector and deployment evidence, real historical source, localized recorded impact, motion controls, reflow and addressable history passed. Zero inspection writes.')
  } finally { await context.close() }
}
