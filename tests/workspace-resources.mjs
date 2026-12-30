import assert from 'node:assert/strict'
import { randomBytes, randomUUID } from 'node:crypto'
import { mkdir, writeFile, readFile, rename, unlink } from 'node:fs/promises'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

export async function proveResources({owner,kubernetes,other,org,portalUrl,directory,docker,containers,localImages,volumes,restartRunner,newOwner,newBuilder}) {
  const page = await owner.context.newPage()
  const root = portalUrl+'/api/orgs/'+org+'/runtime'
  const read = async path => (await page.request.get(root+path)).json()
  const post = (path,data={}) => page.request.post(root+path,{data,headers:{'X-CSRF':owner.csrfToken}})
  const source = (await read('/sources')).sources.find(s => s.id === 'local')
  assert.match(source.registry,/^(localhost|127\.0\.0\.1):\d+$/)
  const tag = source.registry+'/'+source.namespace+'/harbor-notes:bindings'
  localImages.push(tag)
  docker('build','--provenance=false','-t',tag,'samples/harbor-notes')
  if (process.argv.includes('--combined-rollout')) {
    // Extend only the disposable test image. Exercise authorization and application readiness over HTTP.
    const fixture=resolve(directory,'rollout-fixture')
    await mkdir(fixture)
    const sample=await readFile(new URL('../samples/harbor-notes/server.mjs',import.meta.url),'utf8')
    const server=sample.replace("  if (req.url !== '/notes')",`
      if (req.url==='/authorized') return res.writeHead(process.env.ACCESS_TOKEN &&
        req.headers.authorization==='Bearer '+process.env.ACCESS_TOKEN ? 204 : 403).end()
      if (req.url==='/label') return res.end(process.env.DISPLAY_LABEL)
      if (process.env.DISPLAY_LABEL==='check-failure' && process.env.CONSUMER==='report-web')
        return res.writeHead(503).end()
      if (req.url !== '/notes')`)
    assert.notEqual(sample,server)
    await writeFile(resolve(fixture,'server.mjs'),server)
    await writeFile(resolve(fixture,'Dockerfile'),'FROM '+tag+'\nCOPY server.mjs /app/\n')
    docker('build','--provenance=false','-t',tag,fixture)
  }
  docker('push',tag)
  const password = randomBytes(22).toString('hex')
  const field = name => page.getByLabel(name,{exact:true})
  const button = name => page.getByRole('button',{name,exact:true})
  const open = (view,app='') => page.goto(portalUrl+'/?view='+view+'&organization='+org+'&application='+app)
  const current = async name => (await read('/services/'+name+'/berth')).run
  const screen = name => page.screenshot({path:resolve(directory,name+'.png'),fullPage:true})
  async function submit(name,path) {
    const waiting = page.waitForResponse(r => r.url() === root+'/applications'+path && r.request().method()==='POST')
    await button(name).click()
    const result = await waiting
    const text = await result.text()
    assert.ok(!text.includes(password))
    assert.ok(result.ok(),name+' '+result.status()+' '+text.slice(0,200))
    return JSON.parse(text)
  }
  async function observe(id, status, revision) {
    let item
    for (let n=0;n<100;n++) {
      const apps = await read('/applications')
      assert.ok(!JSON.stringify(apps).includes(password))
      item = apps.find(a => a.receipt.application.id === id)
      if (!item && status === 'Removed' || item?.status === status && item.receipt.application.revision !== revision) return item
      if (['Failed','Recovery'].includes(item?.status)) throw Error(item.receipt.error)
      await delay(500)
    }
    throw Error('Expected '+status+', got '+item?.status+' '+item?.states+' '+item?.receipt.error)
  }
  function remember(app) {
    for (const m of app.members.filter(m => m.create)) {
      containers.push('packboat-'+org.replaceAll('-','')+'-svc-'+m.service+'-'+m.launch.id.replaceAll('-',''))
      const volume = m.launch.source.container.volume
      if (volume) volumes.push({name:'packboat-'+org.replaceAll('-','')+'-data-'+volume.name,org,id:volume.id,template:'registry-image'})
    }
  }
  async function compose(name,dedicated=false) {
    await open('applications','compose')
    await button('+ Add image').click()
    await page.getByRole('combobox',{name:'Registry',exact:true}).selectOption('local')
    await field('Image').fill(dedicated ? 'harbor-notes:probe' : 'harbor-notes:bindings')
    await field('Service name').fill(name)
    await submit('Inspect','/inspect')
    await page.getByRole('combobox',{name:'Access',exact:true}).selectOption('http')
    await field('Readiness path').fill('/notes')
    await button('Add resource').press('Enter')
    const resource = page.getByRole('combobox',{name:'Resource',exact:true})
    if (dedicated) {
      await resource.selectOption('mongodb')
      await field('Server name').fill('dedicated')
      await field('Administrator password').fill(password)
    } else await resource.selectOption({label:'shared'})
    await field('Database name').fill('notes')
    await button('Connect resource').click()
    if (name==='alpha') await screen('binding-draft')
    await button('Deploy…').click()
    const {reference} = await submit('Save version 1 and review','/definitions')
    const {application} = await submit('Review deployment','/definitions/'+reference.id+'/1/review')
    assert.equal(application.members[0].owned,dedicated)
    assert.equal(application.members[0].resourceKind,'mongodb')
    assert.equal(application.members[1].launch.source.container.secrets,'MONGO_PASSWORD')
    remember(application)
    await submit('Deploy application','')
    const item = await observe(application.id,'Ready')
    console.log(name+' ready, verified HTTP database check')
    return item.receipt.application
  }
  try {
    await open('resources')
    await button('Create database server').click()
    await field('Server name').fill('shared')
    await field('Administrator password').fill(password)
    const {application:resource} = await submit('Review server','/review')
    remember(resource)
    assert.ok(resource.resourceOnly)
    assert.equal(resource.members[0].launch.containerPort,null)
    await submit('Create server','')
    await observe(resource.id,'Running')
    const invalid = await post('/applications/review', {name:'borrow',services:[
      {service:'shared',launchId:resource.members[0].launch.id}],connections:[]})
    assert.equal(invalid.status(),400)
    assert.equal((await post('/applications/review', {name:'unknown',resourceOnly:true,services:[
      {service:'unknown',resource:{kind:'unregistered',password}}],connections:[]})).status(),400)
    console.log('Private resource initialized')
    if (process.argv.includes('--saved-resource') || process.argv.includes('--database-grants') || process.argv.includes('--shared-connections')) {
      const { proveSavedResource } = await import('./saved-resource.mjs')
      const inputs = {page,org,root,portalUrl,resource,directory,read,post,current,submit,observe,remember,newOwner,password}
      const grants = process.argv.includes('--database-grants') ? await import('./database-grants.mjs') : null
      const connections = process.argv.includes('--shared-connections') ? await import('./shared-connections.mjs') : null
      await proveSavedResource({...inputs,withWriter:async writer=>{
        const setup = {...inputs,...writer,kubernetes,other,newBuilder,restartRunner,docker,screen,open,owner,volumes}
        if (connections) await connections.proveConnections(setup)
        if (grants) return grants.proveGrants(setup)
        assert.ok((await post('/applications/'+writer.writer.id+'/remove')).ok())
        await observe(writer.writer.id,'Removed')
      }})
      assert.ok((await post('/applications/'+resource.id+'/remove')).ok())
      await observe(resource.id,'Removed')
      return
    }
    const alpha = await compose('alpha')
    const beta = await compose('beta')
    await open('resources')
    await page.getByText('2 bindings',{exact:true}).waitFor()
    await screen('resources')
    await page.setViewportSize({width:390,height:844})
    await screen('resources-mobile')
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
    await page.setViewportSize({width:1280,height:800})
    assert.ok(await button('Remove server').isDisabled())
    assert.equal((await post('/applications/'+resource.id+'/remove')).status(),409)
    assert.equal((await post('/applications/'+resource.id+'/ungroup')).status(),409)
    assert.equal((await post('/applications/'+alpha.id+'/ungroup')).status(),409)
    const shared = await current('shared')
    const first = await current('alpha')
    const second = await current('beta')
    const binding = app => app.connections[0].binding
    assert.notEqual(binding(alpha).database,binding(beta).database)
    assert.notEqual(binding(alpha).allocation.id,binding(beta).allocation.id)
    assert.notEqual(binding(alpha).allocation.id,binding(alpha).id)
    assert.equal(binding(alpha).allocation.physicalName,binding(alpha).database)
    assert.equal(binding(alpha).allocation.serverLaunch,shared.launch.id)
    assert.equal(binding(alpha).allocation.volume,shared.launch.source.container.volume.id)
    assert.notEqual(binding(alpha).username,binding(beta).username)
    assert.equal(alpha.members[0].launch.id,beta.members[0].launch.id)
    assert.equal(first.image,second.image)
    const notes = async (run,text) => {
      const origin = 'http://127.0.0.1:'+run.hostPort
      const result = await fetch(origin+'/notes',text ? {method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({text})} : {})
      assert.equal(result.status,200)
      return (await result.json()).rows.map(n => n.text)
    }
    assert.deepEqual(await notes(first,'alpha only'),['alpha only'])
    assert.deepEqual(await notes(second,'beta only'),['beta only'])
    assert.deepEqual(await notes(first),['alpha only'])
    for (const [run,app] of [[first,alpha],[second,beta]]) {
      const roles = docker('exec',run.containerId,'node','--input-type=module','-e',
        "import {MongoClient} from 'mongodb';const e=process.env;const c=new MongoClient('mongodb://'+e.MONGO_HOST,{auth:{username:e.MONGO_USER,password:e.MONGO_PASSWORD},authSource:'admin'});const r=await c.db('admin').command({connectionStatus:1});console.log(JSON.stringify(r.authInfo.authenticatedUserRoles));await c.close()")
      assert.deepEqual(JSON.parse(roles),[{role:'readWrite',db:binding(app).database}])
    }
    console.log('Both consumers have independent data and one scoped role each')
    // Reproduce the old runner's receipt around a real populated database. Only the disposable
    // application journal changes format. Its legacy binding ID was the physical database suffix.
    const receiptPath = id => resolve(directory,'artifacts',org.replaceAll('-',''),'0'.repeat(32),'service-applications',id.replaceAll('-','')+'.json')
    const journal = receiptPath(alpha.id)
    const legacy = JSON.parse(await readFile(journal,'utf8'))
    const old = binding(legacy.application)
    old.id = old.database.slice(-32).replace(/^(........)(....)(....)(....)(............)$/,'$1-$2-$3-$4-$5')
    delete old.allocation
    const historical = JSON.stringify(legacy)
    await writeFile(journal,historical)
    await restartRunner()
    const upgraded = (await observe(alpha.id,'Ready')).receipt.application
    assert.equal(await readFile(journal,'utf8'),historical)
    assert.deepEqual(binding(upgraded).allocation,binding(alpha).allocation)
    assert.equal(binding(upgraded).username,binding(alpha).username)
    assert.equal(binding(upgraded).database,old.database)
    assert.equal((await current('alpha')).containerId,first.containerId)
    assert.deepEqual(await notes(first),['alpha only'])
    console.log('Populated legacy journal resolved without changing the user, database, volume, record or container.')
    const control = '/services/shared/berth/'+shared.launch.id+'/'
    assert.equal((await post(control+'remove')).status(),409)
    const bindingPath = '/applications/'+alpha.id+'/binding'
    const review = {revision:alpha.revision,consumer:'alpha',scope:'archive'}
    const checkOwnership = async () => {
      await observe(alpha.id,'Needs review')
      assert.equal((await post(bindingPath+'/review',review)).status(),409)
      assert.equal((await post('/applications/'+alpha.id+'/remove')).status(),409)
      assert.equal(await readFile(journal,'utf8'),historical)
      assert.deepEqual(await notes(first),['alpha only'])
    }
    // Hide the owner, then introduce a duplicate, in this test's private runner directory only.
    const owningJournal = receiptPath(resource.id)
    await rename(owningJournal,owningJournal+'.held')
    try { await checkOwnership() } finally { await rename(owningJournal+'.held',owningJournal) }
    const duplicate = JSON.parse(await readFile(owningJournal,'utf8'))
    duplicate.application.id = randomUUID()
    const duplicatePath = receiptPath(duplicate.application.id)
    await writeFile(duplicatePath,JSON.stringify(duplicate),{flag:'wx'})
    try { await checkOwnership() } finally { await unlink(duplicatePath) }
    await observe(alpha.id,'Ready')
    console.log('Missing and ambiguous owners blocked changes and removal without rewriting the legacy receipt')
    const outside = await other.context.request.post(root+bindingPath+'/review',{data:review,headers:{'X-CSRF':other.csrfToken}})
    assert.ok([403,404].includes(outside.status()))
    const expired = await (await post(bindingPath+'/review',review)).json()
    assert.ok(expired.ticket)
    await page.getByRole('link',{name:'Inspect deployment',exact:true}).click()
    await page.getByText(/interrupts connections from alpha, beta/).waitFor()
    await button('Stop container').click()
    await button('Confirm stop').waitFor()
    assert.equal((await current('shared')).status,'Running')
    await button('Confirm stop').click()
    for (let n=0;n<40 && (await current('shared')).status!=='Stopped';n++) await delay(400)
    assert.equal((await current('shared')).status,'Stopped')
    await observe(alpha.id,'Degraded')
    await observe(beta.id,'Degraded')
    assert.equal((await post(bindingPath,{ticket:expired.ticket})).status(),409)
    await button('Restart container').waitFor()
    assert.equal(await button('Remove container').count(),0)
    await button('Restart container').click()
    await observe(alpha.id,'Ready')
    await observe(beta.id,'Ready')
    assert.deepEqual(await notes(first),['alpha only'])
    assert.deepEqual(await notes(second),['beta only'])
    console.log('Outage and recovery verified on original containers')
    await open('applications',alpha.id)
    await button('Change binding').click()
    await field('Database name').fill('archive')
    const change = await submit('Review change','/'+alpha.id+'/binding/review')
    assert.deepEqual(change.unaffected,['beta / beta'])
    await button('Apply change').waitFor()
    await page.mouse.move(1100,280)
    await screen('binding-review')
    await submit('Apply change','/'+alpha.id+'/binding')
    const changed = (await observe(alpha.id,'Ready',alpha.revision)).receipt.application
    assert.equal(binding(changed).scope,'archive')
    assert.notEqual(binding(changed).allocation.id,binding(alpha).allocation.id)
    assert.equal(binding(changed).database,change.after)
    assert.equal((await post(bindingPath,{ticket:expired.ticket})).status(),409)
    assert.notEqual(binding(changed).username,binding(alpha).username)
    const replacement = await current('alpha')
    containers.push(replacement.containerId)
    assert.equal(replacement.image,first.image)
    assert.notEqual(replacement.containerId,first.containerId)
    assert.deepEqual(await notes(replacement),[])
    assert.deepEqual(await notes(replacement,'archived'),['archived'])
    assert.equal((await current('beta')).containerId,second.containerId)
    assert.deepEqual(await notes(second),['beta only'])
    assert.equal((await current('shared')).containerId,shared.containerId)
    await button('Restore previous database').click()
    assert.equal(await field('Database name').inputValue(),'notes')
    await submit('Review change','/'+alpha.id+'/binding/review')
    await submit('Apply change','/'+alpha.id+'/binding')
    const restored = (await observe(alpha.id,'Ready',changed.revision)).receipt.application
    assert.equal(binding(restored).database,binding(alpha).database)
    assert.deepEqual(binding(restored).allocation,binding(alpha).allocation)
    assert.notEqual(binding(restored).username,binding(alpha).username)
    await open('applications',alpha.id)
    await page.getByText('Database · notes · Scoped access',{exact:true}).waitFor()
    await button('Change binding').click()
    const rotation = await submit('Review change','/'+alpha.id+'/binding/review')
    assert.equal(rotation.before,rotation.after)
    await button('Apply change').waitFor()
    await page.mouse.move(1100,280)
    await screen('allocation-rotation')
    await submit('Apply change','/'+alpha.id+'/binding')
    const rotated = (await observe(alpha.id,'Ready',restored.revision)).receipt.application
    assert.deepEqual(binding(rotated).allocation,binding(restored).allocation)
    assert.equal(binding(rotated).id,binding(restored).id)
    assert.notEqual(binding(rotated).credential,binding(restored).credential)
    assert.notEqual(binding(rotated).username,binding(restored).username)
    await writeFile(resolve(directory,'allocation-proof.json'),JSON.stringify({
      resource:shared.launch.id,volume:shared.launch.source.container.volume.id,original:binding(alpha).allocation,
      upgraded:binding(upgraded).allocation,isolated:binding(beta).allocation,changed:binding(changed).allocation,
      restored:binding(restored).allocation,rotated:binding(rotated).allocation,existingJournalPreserved:true,credentialChanged:true,
      missingAndDuplicateOwnersBlocked:true,unchangedImage:first.image
    },null,2)+'\n')
    const original = await current('alpha')
    containers.push(original.containerId)
    assert.equal(original.image,first.image)
    assert.deepEqual(await notes(original),['alpha only'])
    assert.equal((await current('beta')).containerId,second.containerId)
    assert.deepEqual(await notes(second),['beta only'])
    console.log('Stale reviews refused, database changed, restored and credentials rotated on the same image')
    const stale = await (await post(bindingPath+'/review',{...review,revision:rotated.revision})).json()
    assert.ok(stale.ticket)
    await open('applications',beta.id)
    await button('Remove application').click()
    await submit('Confirm removal','/'+beta.id+'/remove')
    await observe(beta.id,'Removed')
    assert.equal((await post(bindingPath,{ticket:stale.ticket})).status(),409)
    assert.equal((await current('shared')).containerId,shared.containerId)
    assert.deepEqual(await notes(original),['alpha only'])
    const scopedUsers = () => JSON.parse(docker('exec',shared.containerId,'mongosh','--quiet','--norc','--eval',
      "const a=db.getSiblingDB('admin');a.auth(process.env.MONGO_INITDB_ROOT_USERNAME,process.env.MONGO_INITDB_ROOT_PASSWORD);print(JSON.stringify(a.getUsers().users.map(u=>u.user).filter(u=>u.startsWith('pb_'))))"))
    assert.deepEqual(scopedUsers(),[binding(rotated).username])
    assert.ok((await post('/applications/'+alpha.id+'/remove')).ok())
    await observe(alpha.id,'Removed')
    assert.deepEqual(scopedUsers(),[])
    assert.ok((await post('/applications/'+resource.id+'/remove')).ok())
    await observe(resource.id,'Removed')
    console.log('Removal revoked only the departing account and invalidated the previous impact review')
    // A separate workload fixture fails only on the replacement database. The sample itself
    // has no test flags. Neither of the two shared consumers ever needs another image build.
    const fixture = resolve(directory,'readiness-fixture')
    const probeTag = tag.replace(':bindings',':probe')
    await mkdir(fixture)
    await writeFile(resolve(fixture,'Dockerfile'),'FROM '+tag+'\nCOPY probe.mjs /app/\nCMD ["node","probe.mjs"]\n')
    await writeFile(resolve(fixture,'probe.mjs'),`
      import {createServer} from 'node:http'
      if (process.env.MONGO_DATABASE.startsWith('blocked_'))
        createServer((_,response) => response.writeHead(503).end()).listen(8080)
      else await import('./server.mjs')
    `)
    localImages.push(probeTag)
    docker('build','--provenance=false','-t',probeTag,fixture)
    docker('push',probeTag)
    const dedicated = await compose('gamma',true)
    const previous = await current('gamma')
    assert.deepEqual(await notes(previous,'retained'),['retained'])
    const path = '/applications/'+dedicated.id+'/binding'
    const rejected = async () => {
      const review = await post(path+'/review',{revision:dedicated.revision,consumer:'gamma',scope:'blocked'})
      assert.ok(review.ok())
      const result = await post(path,{ticket:(await review.json()).ticket})
      assert.equal(result.status(),202)
    }
    await rejected()
    const rolledBack = await observe(dedicated.id,'Ready')
    assert.match(rolledBack.receipt.error,/restored/)
    assert.equal((await current('gamma')).containerId,previous.containerId)
    assert.deepEqual(await notes(await current('gamma')),['retained'])
    console.log('Readiness failure restored the original consumer and data')
    await rejected()
    await restartRunner()
    await open('applications',dedicated.id)
    await button('Recover binding').waitFor()
    await submit('Recover binding','/'+dedicated.id+'/recover')
    await observe(dedicated.id,'Ready')
    assert.equal((await current('gamma')).containerId,previous.containerId)
    assert.deepEqual(await notes(await current('gamma')),['retained'])
    console.log('An interrupted change recovered after a runner restart')
    assert.ok((await post('/applications/'+dedicated.id+'/remove')).ok())
    await observe(dedicated.id,'Removed')
    assert.ok(!(await current('dedicated')).containerId)
    console.log('Dedicated server removed with its application. Named volumes retained.')
  } catch (e) {
    await screen('failure').catch(()=>{})
    throw e
  } finally {
    for (const s of ['shared','alpha','beta','dedicated','gamma']) {
      const run = await current(s).catch(()=>null)
      if (run?.containerId) containers.push(run.containerId)
    }
    await page.close()
  }
}
