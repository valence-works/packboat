import assert from 'node:assert/strict'
import { randomBytes } from 'node:crypto'
import { mkdir, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

export async function proveComposer({ owner, other, org, portalUrl, directory, docker, containers, localImages }) {
  const page = await owner.context.newPage()
  const root = portalUrl+'/api/orgs/'+org+'/runtime'
  const read = async path => (await page.request.get(root+path)).json()
  const post = (path,data) => page.request.post(root+path,{data,headers:{'X-CSRF':owner.csrfToken}})
  const source = (await read('/sources')).sources.find(s => s.id === 'local')
  assert.match(source.registry,/^(localhost|127\.0\.0\.1):\d+$/)
  const tag = source.registry+'/'+source.namespace+'/relay:1'
  const fixture = resolve(directory,'relay')
  await mkdir(fixture)
  // The same independent image can act as a provider or call two peers through Docker DNS.
  await writeFile(resolve(fixture,'Dockerfile'),`FROM node:24-alpine
ENV MESSAGE=default-message
EXPOSE 8080
COPY relay.mjs /
USER node
CMD ["node","/relay.mjs"]
`)
  await writeFile(resolve(fixture,'relay.mjs'),`
    import {createServer} from 'node:http'
    createServer(async (_,res) => {
      const {FIRST_URL,SECOND_URL,MESSAGE} = process.env
      try {
        const peers = await Promise.all([FIRST_URL,SECOND_URL].filter(Boolean).map(async url =>
          (await (await fetch(url,{signal:AbortSignal.timeout(2000)})).json()).message))
        res.end(JSON.stringify({message:MESSAGE,peers}))
      } catch { res.writeHead(503).end() }
    }).listen(8080)
  `)
  localImages.push(tag)
  docker('build','--provenance=false','-t',tag,fixture)
  docker('push',tag)
  const key = randomBytes(18).toString('hex')
  const field = name => page.getByLabel(name,{exact:true})
  const button = name => page.getByRole('button',{name,exact:true})
  const link = name => page.getByRole('link',{name,exact:true})
  const current = async name => (await read('/services/'+name+'/berth')).run
  async function observe(id, status) {
    for (let n=0;n<100;n++) {
      const apps = await read('/applications')
      assert.ok(!JSON.stringify(apps).includes(key))
      const app = apps.find(a => a.receipt.application.id === id)
      if (!app && status === 'Removed' || app?.status === status) return app
      if (app?.status === 'Failed') throw Error(app.receipt.error)
      await delay(500)
    }
    throw Error('Timed out waiting for '+status)
  }
  async function submit(name, path) {
    const waiting = page.waitForResponse(r => r.url() === root+'/applications'+path && r.request().method()==='POST')
    await button(name).click()
    const result = await waiting
    const text = await result.text()
    assert.ok(!text.includes(key))
    assert.ok(result.ok(),text.slice(0,200))
    return JSON.parse(text)
  }
  async function configure(name, published = false) {
    await page.getByRole('combobox',{name:'Registry',exact:true}).selectOption('local')
    await field('Image').fill('relay:1')
    await field('Service name').fill(name)
    const inspected = await submit('Inspect','/inspect')
    assert.ok(inspected.variables.includes('MESSAGE'))
    assert.ok(inspected.ports.includes(8080))
    assert.ok(!JSON.stringify(inspected).includes('default-message'))
    if (published) {
      await page.getByRole('combobox',{name:'Access',exact:true}).selectOption('http')
      await field('Readiness path').fill('/')
      assert.equal(await field('Container port').inputValue(),'8080')
    }
    await page.getByText(/^Image variables/).click()
    await button('+ MESSAGE').click()
    await field('Variable value 1').fill(name)
  }
  async function connect(provider,variable) {
    await button('Connect').click()
    await page.getByRole('combobox',{name:'Connect to',exact:true}).selectOption({label:provider})
    await field('Consumer variable').fill(variable)
    await page.getByRole('combobox',{name:'Value',exact:true}).selectOption('http')
    await field('Internal port').fill('8080')
    await button('Apply connection').press('Enter')
  }
  const screen = async name => {
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
    await page.screenshot({path:resolve(directory,name+'.png'),fullPage:true})
  }
  try {
    page.setDefaultTimeout(15000)
    assert.ok((await read('/applications/targets')).some(t => t.id === 'local-docker' && t.enabled))
    assert.equal((await page.request.get(root+'/applications?target=unknown')).status(),404)
    const service = name => ({service:name,image:{sourceId:source.id,repository:source.namespace+'/relay',reference:'1',container:{restart:'no',variables:[]}}})
    const pair = {name:'Draft',services:[service('east'),service('west')]}
    const cycle = ['east','west'].map((consumer,i) => ({consumer,provider:i?'east':'west',variable:'PEER',format:'host'}))
    assert.equal((await post('/applications/review',{...pair,connections:cycle})).status(),400)
    assert.equal((await post('/applications/review',{name:'Draft',services:[{...service('east'),inspectedDigest:'changed'}],connections:[]})).status(),409)
    await page.setViewportSize({width:1440,height:960})
    await page.goto(portalUrl+'/?organization='+org)
    await link('Deploy an image').press('Enter')
    await field('Application name').fill('Signal station')
    await configure('first',true)
    await button('+ Add variable').click()
    await field('Variable name 2').fill('API_SECRET')
    assert.ok(await field('Secret').nth(1).isChecked())
    await field('Variable value 2').fill(key)
    await field('Image').fill('relay:other')
    assert.equal(await field('Variable value 2').inputValue(),'')
    await field('Image').fill('relay:1')
    await submit('Inspect','/inspect')
    await field('Variable value 2').fill(key)
    await screen('quick-deploy')
    const first = await submit('Review deployment','/review')
    assert.equal(first.application.members.length,1)
    assert.ok(!(await page.locator('main').innerText()).includes(key))
    // An ambiguous or unavailable target must never dispatch a valid review to the default runner.
    assert.equal((await post('/applications?target=local-docker&target=unknown',{ticket:first.ticket})).status(),400)
    assert.equal((await post('/applications?target=unknown',{ticket:first.ticket})).status(),404)
    assert.equal(await current('first'),null)
    await button('Back to editing').press('Enter')
    assert.ok((await field('Variable value 2').inputValue()) === key)
    await submit('Review deployment','/review')
    const {application} = await submit('Deploy application','')
    const {id} = application
    await observe(id,'Ready')
    assert.ok((await read('/applications?target=local-docker')).some(a => a.receipt.application.id === id))
    const run = await current('first')
    assert.equal(first.application.members[0].service,'first')
    containers.push(run.containerId)
    const alternative = await post('/applications/review',{name:application.name,applicationId:id,revision:application.revision,
      services:[{service:'first',launchId:run.launch.id},service('alternate')],connections:[]})
    assert.equal(alternative.status(),200)
    assert.equal((await other.context.request.get(root+'/applications')).status(),404)
    await link('Add services').press('Enter')
    await button('+ Add image').click()
    await configure('second')
    await button('+ Add image').click()
    await configure('reader',true)
    await connect('first','FIRST_URL')
    await connect('second','SECOND_URL')
    await screen('composer')
    await page.emulateMedia({colorScheme:'dark',reducedMotion:'reduce'})
    await page.setViewportSize({width:375,height:855})
    await screen('composer-mobile')
    await page.setViewportSize({width:1440,height:960})
    await screen('composer-dark')
    const plan = await submit('Review deployment','/review')
    assert.equal(plan.application.id,id)
    assert.equal(plan.application.members[0].create,false)
    assert.equal(plan.application.connections.length,2)
    assert.equal((await post('/applications',{ticket:'invalid'})).status(),409)
    await screen('composer-review')
    const next = await submit('Deploy application','')
    assert.equal(next.application.id,id)
    const app = await observe(id,'Ready')
    assert.equal(app.states.length,3)
    const consumer = await current('reader')
    const second = await current('second')
    assert.deepEqual((await read('/services')).find(s => s.serviceName === 'reader').dependencies,['first','second'])
    containers.push(consumer.containerId,second.containerId)
    assert.equal((await current('first')).containerId,run.containerId)
    assert.deepEqual((await (await fetch('http://127.0.0.1:'+consumer.hostPort)).json()).peers,['first','second'])
    assert.equal((await post('/applications',{ticket:first.ticket})).status(),409)
    assert.equal((await post('/applications',{ticket:(await alternative.json()).ticket})).status(),409)
    assert.equal(await current('alternate'),null)
    await page.reload()
    await button('reader → first · FIRST_URL').waitFor()
    await screen('composer-running')
    const control = '/services/second/berth/'+second.launch.id+'/'
    assert.equal((await post(control+'stop',{})).status(),202)
    await observe(id,'Degraded')
    for(let i=0;i<60 && (await current('second')).status!=='Stopped';i++) await delay(500)
    assert.equal((await post(control+'restart',{})).status(),202)
    await observe(id,'Ready')
    await button('Remove application').click()
    await submit('Confirm removal','/'+id+'/remove')
    await observe(id,'Removed')
    console.log('Composer: one image, hidden secret, extension to three running services, both peer reads, outage, recovery and removal passed.')
  } catch (reason) {
    await page.screenshot({path:resolve(directory,'composer-error.png'),fullPage:true})
    console.log((await page.locator('main').innerText()).replaceAll(key,'[redacted]').slice(0,600))
    throw reason
  } finally {
    for (const {serviceName:name} of await read('/services').catch(()=>[])) {
      const run = await current(name).catch(()=>null)
      if (run?.containerId && !containers.includes(run.containerId)) containers.push(run.containerId)
    }
    await page.close()
  }
}
