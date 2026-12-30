import { screenText } from './browser.mjs'
import assert from 'node:assert/strict'
import { randomBytes } from 'node:crypto'
import { mkdir, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

// What an application page says when a place can't be reached, and what happens to unsaved work.
async function proveDrafts({page,portalUrl,org,id,saved,field,link,button}) {
  const open=view=>page.goto(portalUrl+'/?view=applications&organization='+org+(view ? '&application='+view : ''))
  const fail=route=>route.abort()
  const targets='**/runtime/applications/targets', versions='**/runtime/applications/definitions'
  await page.route(targets,fail)
  await open()
  await page.getByText('Status unknown',{exact:true}).waitFor()
  await open('operate-'+id)
  await page.getByRole('heading',{name:'Status unknown',exact:true}).waitFor()
  await page.unroute(targets,fail)
  await page.reload()
  await page.getByRole('heading',{name:'Not running yet',exact:true}).waitFor()
  // The Kubernetes answers are stand-ins. They only decide what the page offers.
  let enabled=false
  const cluster=async route=>{
    const rows=await (await route.fetch()).json()
    await route.fulfill({json:[...rows.filter(t=>t.id!=='kubernetes'),{id:'kubernetes',name:'Kubernetes',enabled}]})
  }
  await page.route(targets,cluster)
  await open()
  await page.getByText('Kubernetes could not be reached. Applications there are not listed.',{exact:true}).waitFor()
  await page.getByText('Status unknown',{exact:true}).waitFor()
  await open('deploy-'+id+'-2')
  await page.getByText('Kubernetes could not be reached.',{exact:false}).waitFor()
  enabled=true
  await button('Retry').click()
  await page.getByRole('radio',{name:'Kubernetes',exact:true}).check()
  await link('Design').click()
  await button('Add resource').click()
  assert.ok((await page.getByRole('combobox',{name:'Resource',exact:true}).locator('option').allInnerTexts()).every(o=>o.endsWith('choose later')))
  await page.unroute(targets,cluster)
  await open('operate-00000000-0000-4000-8000-000000000000')
  await page.getByText('Application unavailable',{exact:true}).waitFor()

  await open('version-'+id+'-2')
  await field('Application name').fill('Unsaved relay')
  await page.route(versions,fail)
  // Opening the panel saves nothing. The design stays in view.
  await button('Deploy…').click()
  await button('Save version 3 and review').waitFor()
  await page.getByRole('group',{name:'Application diagram'}).waitFor()
  assert.equal(await button('Review deployment').count(),0)
  await link('Operate').click()
  await page.getByRole('alertdialog').waitFor()
  assert.equal(await page.evaluate(()=>document.activeElement.textContent),'Keep editing')
  await button('Keep editing').press('Enter')
  assert.equal(await page.evaluate(()=>document.activeElement.textContent),'Operate')
  await page.getByRole('navigation',{name:'Packboat'}).getByRole('link',{name:'Build',exact:true}).click()
  await button('Keep editing').click()
  await link('Design').click()
  assert.equal(await field('Application name').inputValue(),'Unsaved relay')
  await page.unroute(versions,fail)

  // Someone who leaves while a version is being saved stays where they went.
  let finish
  const held=new Promise(done=>{finish=done})
  const hold=async route=>{
    if(route.request().method()!=='POST') return route.continue()
    await held
    await route.fulfill({json:{...saved,reference:{id,version:3}}})
  }
  await page.route(versions,hold)
  const answered=page.waitForResponse(r=>r.request().method()==='POST' && r.url().endsWith('/definitions'))
  await button('Deploy…').click()
  await button('Save version 3 and review').click()
  await link('← Applications').click()
  await button('Leave').click()
  await link('New application').waitFor()
  finish()
  await answered
  await page.waitForTimeout(200)
  assert.ok(!page.url().includes('application='))
  await page.unroute(versions,hold)
  await page.route(versions,fail)
  await page.reload()
  await page.getByRole('alert').getByRole('button',{name:'Retry'}).waitFor()
  // A later status check must not take the way out with it.
  await page.waitForResponse(r=>r.url().endsWith('/applications/websites'))
  await page.waitForResponse(r=>r.url().endsWith('/applications/websites'))
  await page.unroute(versions,fail)
  await page.getByRole('alert').getByRole('button',{name:'Retry'}).click()
  await link('Portable relay').waitFor()
  console.log('Applications: unreachable places say so, and unsaved work survives switching, failed reads and a late save.')
}

export async function proveComposer({ owner, other, org, portalUrl, directory, docker, containers, localImages, kubernetes, restartRunner, newBuilder }) {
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
COPY --chmod=0644 relay.mjs /
USER node
CMD ["node","/relay.mjs"]
`)
  await writeFile(resolve(fixture,'relay.mjs'),`
    import {createServer} from 'node:http'
    process.on('SIGTERM',()=>process.exit(0))
    createServer(async (_,res) => {
      const {FIRST_URL,SECOND_URL,MESSAGE,SERVICE_TOKEN} = process.env
      if (SERVICE_TOKEN && SERVICE_TOKEN.length!==48) return res.writeHead(503).end()
      if (_.url==='/authorized') return res.writeHead(SERVICE_TOKEN && _.headers.authorization==='Bearer '+SERVICE_TOKEN?204:403).end()
      if (MESSAGE==='change-owner' && process.uptime()<4) return res.writeHead(503).end()
      if (MESSAGE==='refuse-report' && !FIRST_URL) return res.writeHead(503).end()
      if (MESSAGE==='wait-for-restart') await new Promise(resolve=>setTimeout(resolve,30000))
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
  // A saved version opens with nothing selected.
  const openBlock = name => page.getByRole('group',{name:'Application diagram'}).getByRole('button',{name:new RegExp('^'+name+' (?!→)')}).click()
  const screen = async name => {
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
    await page.screenshot({path:resolve(directory,name+'.png'),fullPage:true})
  }
  try {
    page.setDefaultTimeout(15000)
    assert.ok((await read('/applications/targets')).some(t => t.id === 'local-docker' && t.enabled))
    assert.equal((await page.request.get(root+'/applications?target=unknown')).status(),404)
    if (process.argv.includes('--application-definitions')) {
      const library = '/applications/definitions'
      await page.goto(portalUrl+'/?organization='+org)
      await link('New application').press('Enter')
      await field('Application name').fill('Portable relay')
      await button('+ Add image').click()
      await configure('origin')
      await button('+ Add variable').click()
      await field('Variable name 2').fill('API_SECRET')
      await field('Variable value 2').fill(key)
      await button('+ Add image').click()
      await configure('client',true)
      await connect('origin','FIRST_URL')
      const saving = page.waitForRequest(r => r.url() === root+library && r.method() === 'POST')
      const first = await submit('Save version','/definitions')
      assert.ok(!(await saving).postData().includes(key))
      const id = first.reference.id
      const path = '/definitions/'+id+'/1'
      await page.getByText('Saved version 1',{exact:true}).waitFor()
      assert.equal(first.reference.version,1)
      assert.equal(first.definition.services[0].settings[1].value,null)
      assert.equal(first.definition.connections.length,1)
      assert.match(first.definition.services[0].image.digest,/^sha256:/)
      assert.equal((await read('/applications')).length,0)
      assert.equal((await other.context.request.get(root+'/applications'+path)).status(),404)
      await page.reload()
      await page.getByText('Saved version 1',{exact:true}).waitFor()
      await openBlock('origin')
      assert.equal(await field('Variable value 2').inputValue(),'')
      assert.equal(await field('Variable value 1').inputValue(),'origin')
      assert.ok(await field('Secret').nth(1).isChecked())
      await button('client → origin · FIRST_URL').waitFor()
      await screen('version-editor')
      await page.setViewportSize({width:375,height:860})
      await screen('version-mobile')
      await page.setViewportSize({width:1440,height:960})
      await button('Deploy…').click()
      assert.ok(await button('Review deployment').isDisabled())
      await page.getByText('origin · API_SECRET',{exact:true}).waitFor()
      await link('Design').click()
      await openBlock('origin')
      await field('Variable value 1').fill('updated')
      const second = await submit('Save new version','/definitions')
      assert.deepEqual(second.reference,{id,version:2})
      assert.deepEqual(await read('/applications'+path),first)
      assert.equal((await post(library,{parent:first.reference,definition:first.definition})).status(),409)
      const bad = structuredClone(first.definition)
      bad.services[0].settings[1].value = 'forbidden'
      assert.equal((await post(library,{definition:bad})).status(),400)
      assert.equal((await read(library)).length,2)
      await link('← Applications').press('Enter')
      await link('New application').waitFor()
      await screen('version-list')
      await page.getByText('Earlier versions',{exact:true}).click()
      await link('Portable relay · v1').press('Enter')
      await page.getByText('Saved version 1',{exact:true}).waitFor()
      await page.goBack()
      await proveDrafts({page,portalUrl,org,id,saved:second,field,link,button})
      await page.goto(portalUrl+'/?view=applications&organization='+org)
      await page.getByText('Earlier versions',{exact:true}).click()
      await link('Deploy v1 of Portable relay').press('Enter')
      await field('API_SECRET').fill(key)
      const plan = await submit('Review deployment',path+'/review')
      assert.deepEqual(plan.application.definition,first.reference)
      assert.equal(plan.application.members[0].launch.source.sourceDigest,first.definition.services[0].image.digest)
      await screen('version-review')
      const deployed = await submit('Deploy application','')
      const app = await observe(deployed.application.id,'Ready')
      assert.deepEqual(app.receipt.application.definition,first.reference)
      const consumer = await current('client'),provider = await current('origin')
      containers.push(consumer.containerId,provider.containerId)
      assert.deepEqual((await (await fetch('http://127.0.0.1:'+consumer.hostPort)).json()).peers,['origin'])
      await page.getByText('Running here',{exact:true}).waitFor()
      if (kubernetes) {
        const { proveKubernetes } = await import('./local-kubernetes.mjs')
        await proveKubernetes({kubernetes,page,plan,first,path,post,read,screen,submit,field,link,button,key,
          current,consumer,provider,portalUrl,org,deployed,directory})
      }
      if (process.argv.includes('--docker-environments')) {
        const { proveEnvironments } = await import('./docker-environments.mjs')
        await proveEnvironments({owner,other,org,portalUrl,directory,docker,page,root,read,post,screen,submit,field,link,button,
          first,path,key,provider,consumer,deployed,restartRunner,newBuilder})
      }
      const newVersion = await post(library,{parent:second.reference,definition:{...second.definition,name:'Another version'}})
      assert.equal(newVersion.status(),200)
      assert.equal((await current('origin')).containerId,provider.containerId)
      assert.equal((await current('client')).containerId,consumer.containerId)
      await button('Remove application').click()
      await submit('Confirm removal','/'+deployed.application.id+'/remove')
      await observe(deployed.application.id,'Removed')
      assert.deepEqual(await read('/applications'+path),first)
      await page.goto(portalUrl+'/?view=applications&application=compose&organization='+org)
      await field('Application name').fill('Resource example')
      await button('+ Add image').click()
      await configure('web',true)
      await page.getByText('Persistent storage',{exact:true}).click()
      await field('Volume name').fill('local-storage-only')
      await field('Mount path').fill('/uploads')
      await button('Add resource').press('Enter')
      await page.getByRole('combobox',{name:'Resource',exact:true}).selectOption('later-mongodb')
      await field('Requirement name').fill('documents')
      await button('Connect resource').click()
      const requirements = await submit('Save version','/definitions')
      assert.deepEqual(requirements.definition.resources,[{name:'documents',kind:'mongodb'}])
      assert.equal(requirements.definition.services[0].mount,'/uploads')
      assert.ok(!JSON.stringify(requirements).includes('local-storage-only'))
      await page.reload()
      await openBlock('documents')
      await screen('version-resource')
      await page.getByRole('combobox',{name:'Database server',exact:true}).selectOption('dedicated')
      await field('Server name').fill('private-server')
      await field('Administrator password').fill(key)
      await openBlock('web')
      await page.getByText('Persistent storage',{exact:true}).click()
      assert.equal(await field('Volume name').inputValue(),'')
      assert.equal(await field('Mount path').inputValue(),'/uploads')
      await field('Volume name').fill('second-storage')
      // The file knows nothing of what belongs to this deployment, so going through it must not lose that.
      const code = page.getByLabel('Application file',{exact:true})
      await button('Code').click()
      await code.waitFor()
      const file = await code.inputValue()
      for (const value of [key,'private-server','second-storage']) assert.ok(!file.includes(value))
      await code.fill(file.replace('restart: never','restart: on-failure'))
      await button('Canvas').click()
      await page.locator('.pc-node',{hasText:'web'}).click()
      await page.getByText('Persistent storage · second-storage',{exact:true}).click()
      assert.equal(await field('Volume name').inputValue(),'second-storage')
      await page.locator('.pc-node',{hasText:'documents'}).click()
      assert.equal(await field('Administrator password').inputValue(),key)
      // Taking the edit back leaves the saved version as it was.
      await button('Code').click()
      await code.waitFor()
      await code.fill(file)
      await button('Canvas').click()
      await page.getByText('Saved version 1',{exact:true}).waitFor()
      assert.ok(await button('Save new version').isDisabled())
      await field('Application name').fill('Updated example')
      const pendingSave = page.waitForRequest(r => r.url() === root+library && r.method() === 'POST')
      await submit('Save new version','/definitions')
      const payload = (await pendingSave).postData()
      for (const value of [key,'private-server','second-storage']) assert.ok(!payload.includes(value))
      await page.reload()
      await openBlock('documents')
      assert.equal(await page.getByRole('combobox',{name:'Database server',exact:true}).inputValue(),'')
      // Deploying from the open file saves what the file says, and keeps the server that was already chosen.
      await page.goto(portalUrl+'/?view=applications&application=compose&organization='+org)
      await button('+ Add image').click()
      await configure('web',true)
      await page.getByText('Persistent storage',{exact:true}).click()
      await field('Volume name').fill('unsaved-volume')
      await field('Mount path').fill('/uploads')
      await button('Add resource').press('Enter')
      await page.getByRole('combobox',{name:'Resource',exact:true}).selectOption('mongodb')
      await field('Server name').fill('unsaved-server')
      await field('Administrator password').fill(key)
      await button('Connect resource').click()
      await button('Code').click()
      await code.waitFor()
      await code.fill((await code.inputValue()).replace(/^name: .*$/m,'name: Through the file').replace('  web:','  front:').replace(/^ +\S+: \/uploads\n/m,''))
      const {reference:kept,definition:written} = await (async()=>{await button('Deploy…').click();return submit('Save version 1 and review','/definitions')})()
      assert.equal(written.name,'Through the file')
      await page.getByText('The file no longer has web,',{exact:false}).waitFor()
      assert.equal(await field('Server name').inputValue(),'unsaved-server')
      const {application:reviewed} = await submit('Review deployment','/definitions/'+kept.id+'/1/review')
      assert.deepEqual(reviewed.members.map(m=>m.service).sort(),['front','unsaved-server'])
      console.log('Versions: database choice, bootstrap secret and local volume name excluded. Resource and storage requirements survived reload.')
      console.log('Versions: save, redaction, reload, keyboard, mobile, stale edit, immutable history, isolated access, reviewed v1 peer read and independent v3 passed.')
      return
    }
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
    // Give the very same relay a third-party, settings-only description. No image or registry changes.
    const pin=first.application.members[0].launch.source
    const metadata={name:'Message relay',service:'relay',registry:pin.registry,repository:pin.repository,digest:pin.sourceDigest,
      needs:[],offers:[],settings:[
        {name:'MESSAGE',title:'Greeting',type:'string',default:'default-message'},
        {name:'LOG_EVENTS',title:'Log events',type:'boolean',default:'true'},
        {name:'SERVICE_TOKEN',title:'Access token',type:'string',secret:true,required:true}
      ]}
    const descriptor=await post('/applications/descriptors',{image:metadata,sourceId:source.id,
      revision:(await read('/sources')).composerRevision,replace:false})
    assert.equal(descriptor.status(),200)
    const {descriptorDigest}=(await descriptor.json()).composer[0].metadata
    const forged=service('forged')
    forged.image.container.variables=[{name:'SERVICE_TOKEN',value:'text',secret:false}]
    assert.equal((await post('/applications/review',{name:'Invalid',services:[forged],connections:[]})).status(),400)
    await page.goto(portalUrl+'/?view=applications&application=image&organization='+org)
    await page.getByRole('combobox',{name:'Registry',exact:true}).selectOption('local')
    await field('Image').fill('relay:1')
    await submit('Inspect','/inspect')
    await field('Greeting').fill('From descriptor')
    await page.getByRole('combobox',{name:'Log events'}).selectOption('false')
    await page.getByRole('combobox',{name:'Access',exact:true}).selectOption('http')
    await field('Readiness path').fill('/')
    assert.equal(await field('Access token').getAttribute('type'),'password')
    const value=key+'x'.repeat(12)
    await field('Access token').fill(value)
    const payload=page.waitForRequest(r=>r.url()===root+'/applications/definitions' && r.method()==='POST')
    const saved=await submit('Save version','/definitions')
    assert.ok(!(await payload).postData().includes(key))
    assert.deepEqual(saved.definition.services[0].settings.map(s=>[s.name,s.secret,s.value??null]),
      [['MESSAGE',false,'From descriptor'],['LOG_EVENTS',false,'false'],['SERVICE_TOKEN',true,null]])
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    await page.reload()
    await openBlock('relay')
    assert.equal(await field('Access token').inputValue(),'')
    assert.equal(await field('Greeting').inputValue(),'From descriptor')
    await field('Access token').fill(value)
    await button('Deploy…').press('Enter')
    await page.getByRole('heading',{name:'Deploy version 1'}).waitFor()
    assert.ok(await field('Access token').inputValue()===value, 'The deployment handoff lost the temporary token')
    assert.equal(await field('Greeting').count(),0)
    const typed=await submit('Review deployment','/definitions/'+saved.reference.id+'/1/review')
    assert.equal(typed.application.members[0].descriptor.digest,descriptorDigest)
    assert.equal(typed.application.members[0].launch.source.sourceDigest,pin.sourceDigest)
    const deployed=await submit('Deploy application','')
    const observed=await observe(deployed.application.id,'Ready')
    assert.equal(observed.receipt.application.members[0].descriptor.digest,descriptorDigest)
    const relay=await current('relay')
    containers.push(relay.containerId)
    const url='http://127.0.0.1:'+relay.hostPort
    assert.equal((await (await fetch(url)).json()).message,'From descriptor')
    assert.equal((await fetch(url+'/authorized',{headers:{authorization:'Bearer '+value}})).status,204)
    await button('Remove application').click()
    await submit('Confirm removal','/'+deployed.application.id+'/remove')
    await observe(deployed.application.id,'Removed')
    console.log('Same relay digest · declared inputs, protected token, explicit false, saved version and runtime readback passed.')

  } catch (reason) {
    await page.screenshot({path:resolve(directory,'composer-error.png'),fullPage:true}).catch(()=>{})
    console.log((await screenText(page)).replaceAll(key,'[redacted]').slice(0,600))
    throw reason
  } finally {
    for (const {serviceName:name} of await read('/services').catch(()=>[])) {
      const run = await current(name).catch(()=>null)
      if (run?.containerId && !containers.includes(run.containerId)) containers.push(run.containerId)
    }
    await page.close()
  }
}
