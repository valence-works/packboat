import assert from 'node:assert/strict'
import { join } from 'node:path'

const modes = { Workbench:'connected-services', 'Business map':'business-connected-services' }

export async function publishDrill({page,portalUrl,organization,project,drill,expectedStatus}) {
  await page.goto(portalUrl + '/?' + new URLSearchParams({ view:modes.Workbench,organization,project }))
  await page.getByRole('button',{name:'Record a run',exact:true}).click()
  const review = page.getByRole('region',{name:'Record a qualification run'})
  await review.getByLabel('Observation file').setInputFiles({
    name:'observation.json', mimeType:'application/json', buffer:Buffer.from(JSON.stringify(drill)),
  })
  await review.getByText(drill.runId,{exact:true}).waitFor()
  await review.getByText(/Includes the controlled Orchard process exit/).waitFor()
  const [response] = await Promise.all([
    page.waitForResponse(r => r.url().endsWith('/system/connected-service-runs') && r.request().method()==='POST'),
    review.getByRole('button',{name:'Save observation',exact:true}).click(),
  ])
  assert.equal(response.status(),expectedStatus)
  assert.deepEqual(await response.json(),drill)
  await page.getByRole('region',{name:'Recorded target'}).getByText(drill.runId,{exact:true}).waitFor()
}

export async function proveOrchardSeverity({page,portalUrl,organization,project,legacy,drill,directory}) {
  const runs = portalUrl+'/api/orgs/'+organization+'/system/connected-service-runs'
  async function get(url) {
    const response = await page.context().request.get(url)
    assert.equal(response.status(),200)
    return response.json()
  }
  const impact = await get(runs+'/'+drill.runId+'/impact')
  const original = await get(runs+'/'+legacy.runId+'/impact')
  const expectedStop = original.events.find(e => e.heartbeatId===legacy.heartbeats.find(h=>h.phase==='outage').id)
  const [warning,critical,recovered] = drill.incident.samples.map(s => {
    const event=impact.events.find(e=>e.heartbeatId===s.id)
    assert.equal(event.observedUtc,s.observedUtc)
    assert.equal(event.checkedUtc,s.checkedUtc)
    assert.equal(event.status,s.status)
    return event
  })
  assert.equal(expectedStop.severity,'Expected stop')
  assert.deepEqual([warning.severity,critical.severity,recovered.severity],['Warning','Critical','Recovered'])
  assert.equal(critical.relationships.http.severity,'Degraded')
  for (const e of [...impact.events,...original.events]) {
    assert.equal(e.services.postgres.severity,'Unknown')
    assert.equal(e.relationships.database.severity,'Unknown')
    assert.equal(e.services.kuma.severity,'Reporting')
  }
  const writes = []
  const watch = r => { if(r.url().startsWith(portalUrl+'/api/') && !['GET','HEAD','OPTIONS'].includes(r.method())) writes.push(r.url()) }
  const assessment = page.getByRole('region',{name:'Incident assessment'})
  const navigation = page.getByRole('navigation',{name:'Recorded run views'})
  const button = id => page.getByRole('button',{name:'Inspect heartbeat #'+id,exact:true})
  const url = (view,record,extra={}) => portalUrl+'/?'+ new URLSearchParams({view,organization,project,observation:record.runId,service:'orchard',...extra})
  async function select(event) {
    await button(event.heartbeatId).focus()
    await page.keyboard.press('Enter')
    await page.waitForURL(u=>u.searchParams.get('heartbeat')===String(event.heartbeatId))
  }
  async function check(event) {
    await page.locator('[data-heartbeat-id="'+event.heartbeatId+'"]').and(assessment).waitFor()
    assert.equal(await button(event.heartbeatId).getAttribute('aria-pressed'),'true')
    assert.equal(await assessment.getByRole('status').textContent(), 'Heartbeat #'+event.heartbeatId+'. '+event.severity+'. '+event.reason)
    const body=await assessment.innerText()
    for (const value of [event.severity,event.reason,event.intent,event.freshness,event.readiness,
      event.relationships.http.detail,event.relationships.database.detail]) assert.ok(body.includes(value),'Assessment missing '+value)
    await assessment.locator('time[datetime="'+event.observedUtc+'"]').first().waitFor()
    return body
  }
  async function capture(name) {
    if (!directory) return
    await page.evaluate(async () => {
      await Promise.all(Array.from(document.images, img=>img.decode().catch(()=>undefined)))
    })
    await page.screenshot({path:join(directory,'severity-'+name+'.png'),fullPage:true,animations:'disabled'})
  }
  page.on('request',watch)
  try {
    await page.setViewportSize({width:1440,height:960})
    await page.goto(url(modes.Workbench,legacy))
    await select(expectedStop); await check(expectedStop); await capture('expected-stop')
    await page.getByRole('combobox',{name:'Recorded run',exact:true}).selectOption(drill.runId)
    await page.waitForURL(u=>u.searchParams.get('observation')===drill.runId && !u.searchParams.has('heartbeat'))
    await check(recovered)
    await select(warning); await check(warning); await capture('warning')
    await select(critical)
    const evidence = await check(critical)
    for (const [name,mode] of Object.entries(modes)) {
      await navigation.getByRole('link',{name,exact:true}).click()
      await page.waitForURL(u=>u.searchParams.get('view')===mode && u.searchParams.get('heartbeat')===String(critical.heartbeatId))
      assert.equal(await check(critical),evidence)
      const visual = page.getByRole('region',{name:{
        Workbench:'Recorded service inventory', 'Business map':'Recorded dependencies',
      }[name]})
      for (const [service,title] of Object.entries({orchard:'Orchard Core',postgres:'PostgreSQL',kuma:'Uptime Kuma'})) {
        const severity = critical.services[service].severity
        const resource = visual.getByRole('button',{name:title,exact:true})
        assert.ok((await resource.getAttribute('aria-description')).includes(severity))
        await resource.getByText(severity,{exact:true}).waitFor()
      }
      if (name==='Business map') {
        for (const [edge,finding] of Object.entries(critical.relationships)) {
          await visual.locator('[data-relationship="'+edge+'"]').getByText(finding.severity,{exact:true}).waitFor()
        }
      }
      await capture(name.toLowerCase().replace(' ','-'))
    }
    await page.reload()
    assert.equal(await check(critical),evidence)
    await page.getByRole('button',{name:'PostgreSQL',exact:true}).focus()
    await page.keyboard.press('Enter')
    await page.getByRole('complementary',{name:'Service evidence'}).getByRole('heading',{name:'PostgreSQL'}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('heartbeat'),String(critical.heartbeatId))
    await select(recovered); await check(recovered); await capture('recovered')
    await page.goBack()
    await check(critical)
    await page.setViewportSize({width:390,height:844})
    const legacyAddress = new URL(page.url())
    legacyAddress.searchParams.set('view','harbor-connected-services')
    await page.goto(legacyAddress.href)
    await page.waitForURL(u=>u.searchParams.get('view')==='connected-services')
    assert.equal(await page.getByRole('region',{name:'Recorded service district'}).count(),0)
    await check(critical)
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth+1))
    await capture('compact')
    await page.goto(url(modes.Workbench,drill,{heartbeat:'999999999'}))
    await page.getByRole('button',{name:'Show latest heartbeat',exact:true}).click()
    await check(recovered)
    assert.deepEqual(await get(runs+'/'+legacy.runId),legacy)
    assert.deepEqual(await get(runs+'/'+drill.runId),drill)
    assert.deepEqual(writes,[])
    return {expectedStop,warning,critical,recovered,inspectionWrites:writes.length}
  } finally { page.off('request',watch); await page.setViewportSize({width:1400,height:960}) }
}
