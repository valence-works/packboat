import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { join } from 'node:path'

const names = { orchard:'Orchard Core', postgres:'PostgreSQL', kuma:'Uptime Kuma' }
const views = { Workbench:'connected-services', 'Business map':'business-connected-services' }

// A second ID exercises first publication from the normal owner UI while the organization already has a run.
export async function proveOwnerRecordReview({page, owner, portalUrl, observation}) {
  const org = owner.project.organizationId
  await page.goto(portalUrl + '/?' + new URLSearchParams({view:'connected-services',organization:org,project:owner.project.id}))
  const candidate = structuredClone(observation)
  candidate.runId = randomUUID()
  for (const service of Object.values(candidate.services)) service.volume = service.volume.replace(observation.runId,candidate.runId)
  const open = page.getByRole('button',{name:'Record a run',exact:true})
  const review = page.getByRole('region',{name:'Record a qualification run'})
  const file = (contents) => ({ name:'observation.json', mimeType:'application/json', buffer:Buffer.from(contents) })
  const writes = []
  const endpoint = portalUrl + '/api/orgs/' + org + '/system/connected-service-runs'
  const log = r => { if (r.method()==='POST' && r.url()===endpoint) writes.push(r.url()) }
  page.on('request',log)
  try {
    await open.click()
    await review.getByLabel('Observation file').setInputFiles(file('{}'))
    await review.getByRole('alert').waitFor()
    assert.equal(await review.getByRole('button',{name:'Save observation'}).isDisabled(),true)
    await review.getByLabel('Observation file').setInputFiles(file(JSON.stringify(candidate)))
    await review.getByText(candidate.runId,{exact:true}).waitFor()
    await review.getByRole('button',{name:'Cancel',exact:true}).click()
    assert.deepEqual(writes,[])
    for (const expected of [201,200]) {
      await open.click()
      await review.getByLabel('Observation file').setInputFiles(file(JSON.stringify(candidate)))
      await review.getByText(candidate.runId,{exact:true}).waitFor()
      const [response] = await Promise.all([
        page.waitForResponse(r => r.url()===endpoint && r.request().method()==='POST'),
        review.getByRole('button',{name:'Save observation',exact:true}).click(),
      ])
      assert.equal(response.status(),expected)
      assert.deepEqual(await response.json(),candidate)
      await page.getByRole('region',{name:'Recorded target'}).getByText(candidate.runId,{exact:true}).waitFor()
    }
    assert.equal(writes.length,2)
  } finally { page.off('request',log) }
}

// Exercise the ordinary signed-in entry points and compare the selected provider record to the producer's evidence.
export async function proveConnectedServiceViews({ page, portalUrl, organization, project, observation, directory }) {
  const start = new URL(portalUrl)
  start.searchParams.set('organization',organization)
  if (project) start.searchParams.set('project',project)
  const writes = []
  const observeWrite = request => {
    if (new URL(request.url()).origin === start.origin && new URL(request.url()).pathname.startsWith('/api/')
      && !['GET','HEAD','OPTIONS'].includes(request.method())) writes.push(request.method() + ' ' + new URL(request.url()).pathname)
  }
  page.on('request',observeWrite)
  const run = page.getByRole('combobox',{name:'Recorded run',exact:true})
  const switcher = page.getByRole('navigation',{name:'Recorded run views'})
  const selected = page.getByRole('complementary',{name:'Service evidence',exact:true})
  const shot = async name => {
    if (!directory) return
    await page.evaluate(async () => {
      await Promise.all(Array.from(document.images, img=>img.decode().catch(()=>undefined)))
    })
    await page.screenshot({path:join(directory,'connected-services-' + name + '.png'),fullPage:true,animations:'disabled'})
  }
  async function checkRoute(view, service) {
    await page.waitForURL(url => url.searchParams.get('view') === view && url.searchParams.get('observation') === observation.runId
      && url.searchParams.get('service') === service)
    await selected.getByText(names[service],{exact:true}).first().waitFor()
    assert.equal(await run.inputValue(),observation.runId)
    const beats = page.getByRole('region',{name:'Heartbeat history'})
    for (const heartbeat of observation.heartbeats) {
      const row = beats.getByRole('listitem').filter({hasText:'Heartbeat #' + heartbeat.id}).filter({has:page.locator('time[datetime="' + heartbeat.observedUtc + '"]')})
      await row.getByText(heartbeat.status,{exact:true}).waitFor()
    }
  }
  async function inspectIds(service) {
    const id = selected.getByText(observation.services[service].after,{exact:true})
    if (!(await id.isVisible())) await selected.locator('details').filter({ hasText:observation.services[service].after }).locator('summary').click()
    await id.waitFor()
    await selected.getByText(observation.services[service].before,{exact:true}).waitFor()
    await selected.getByText(observation.services[service].volume,{exact:true}).waitFor()
  }
  try {
    await page.setViewportSize({width:1440,height:960})
    for (const [entry,view] of [['business-map',views['Business map']],['releases',views.Workbench]]) {
      start.searchParams.set('view',entry)
      await page.goto(start.href)
      await page.getByRole('link',{name:'Connected services',exact:true}).first().click()
      await page.waitForURL(url => url.searchParams.get('view') === view)
      await run.selectOption(observation.runId)
      await page.getByRole('heading',{name:'Connected services',exact:true}).waitFor()
    }
    const selectService = async service => {
      const control = page.getByRole('button',{name:names[service],exact:true})
      await control.focus()
      await page.keyboard.press('Enter')
    }
    await selectService('postgres')
    await checkRoute(views.Workbench,'postgres')
    const legacy = new URL(page.url())
    legacy.searchParams.set('view','harbor-connected-services')
    await page.goto(legacy.href)
    await checkRoute(views.Workbench,'postgres')
    assert.equal(await page.getByRole('region',{name:'Recorded service district'}).count(),0)
    await inspectIds('postgres')
    await selectService('kuma')
    await checkRoute(views.Workbench,'kuma')
    await shot('workbench')
    await inspectIds('kuma')
    await switcher.getByRole('link',{name:'Business map',exact:true}).click()
    await checkRoute(views['Business map'],'kuma')
    await shot('business-map')
    await page.reload()
    await checkRoute(views['Business map'],'kuma')
    await inspectIds('kuma')
    const legacyKuma = new URL(page.url())
    legacyKuma.searchParams.set('view','harbor-connected-services')
    await page.goto(legacyKuma.href)
    await checkRoute(views.Workbench,'kuma')
    await page.setViewportSize({width:390,height:844})
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1),'Connected services overflow narrow screen')
    await shot('compact')
    assert.deepEqual(writes,[])
  } finally {
    page.off('request',observeWrite)
    await page.setViewportSize({width:1400,height:960})
  }
}
