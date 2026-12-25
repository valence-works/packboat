import assert from 'node:assert/strict'
import {randomBytes,randomUUID} from 'node:crypto'
import {writeFile,readdir,readFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

// The test operator owns every object below. Packboat only gets the namespace runner role.
export function databaseFixture(k) {
  const image=k.loadCached('mongo@sha256:409c6c0c62512e19f2b24460e17d5114ed147d555ef4b782d72c902cb816c81c','mongo')
  const create=doc=>k.input(JSON.stringify({apiVersion:'v1',...doc}),'create','-f','-')
  const labels={app:'existing-database'}
  create({kind:'Pod',metadata:{name:'store',labels},spec:{automountServiceAccountToken:false,containers:[
    {name:'mongo',image,imagePullPolicy:'Never',command:['mongod','--bind_ip_all','--auth'],
     readinessProbe:{tcpSocket:{port:27017},periodSeconds:1}}]}})
  const services={}
  for(const name of ['primary-store','alternate-store']) {
    create({kind:'Service',metadata:{name},spec:{selector:labels,ports:[{port:27017}]}})
    services[name]=JSON.parse(k.run('get','service',name,'-o','json')).metadata
  }
  k.run('wait','pod/store','--for=condition=Ready','--timeout=80s')
  const values=[]
  const password=()=>{const value=randomBytes(24).toString('hex');values.push(value);return value}
  const admin=password()
  const shell=script=>k.input('const a=db.getSiblingDB("admin");'+script,'exec','-i','store','--','mongosh','--quiet','--file','/dev/stdin')
  shell('a.createUser({user:"fixture",pwd:"'+admin+'",roles:["root"]})')
  const authenticated=script=>shell('a.auth("fixture","'+admin+'");'+script)
  function grant(saved,access,allocation,host='primary-store',provision=true) {
    const id=randomUUID()
    const {consumer,provider:requirement,binding}=saved.definition.connections.find(e=>e.binding)
    const {image}=saved.definition.services.find(s=>s.name===consumer)
    const service=services[host]
    const record={id,definition:saved.reference,consumer,image,requirement,kind:'mongodb',binding,allocation,access,
      host,serviceUid:service.uid,serviceVersion:service.resourceVersion}
    if(provision){
      const db='notes_'+allocation.replaceAll('-',''),pwd=password()
      authenticated('a.createUser('+JSON.stringify({user:id,pwd,roles:[{role:access,db}]})+')')
      create({kind:'Secret',metadata:{name:'pb-binding-'+id.replaceAll('-','')},immutable:true,
        stringData:{USER:id,PASSWORD:pwd,DATABASE:db}})
    }
    return record
  }
  const publish=grants=>k.run('patch','configmap','packboat-target','--type=merge','-p',
    JSON.stringify({data:{'bindings.json':JSON.stringify(grants)}}))
  const redacted=data=>assert.ok(values.every(v=>!data.includes(v)),'A disposable credential appeared in output')
  return {grant,publish,redacted}
}

export async function proveKubernetesBindings({kubernetes:k,page,open,screen,submit,read,post,savedWriter,reports,customer,
    writer,reader,portal,state,original,org,directory}) {
  const suffix='?target=kubernetes'
  const path=saved=>'/definitions/'+saved.reference.id+'/'+saved.reference.version
  const apps=()=>read('/applications'+suffix)
  const choices=saved=>read('/applications'+path(saved)+'/grants'+suffix)
  const combo=name=>page.getByRole('combobox',{name,exact:true})
  const button=name=>page.getByRole('button',{name,exact:true})
  const inputs=g=>({storage:[],secrets:[],resources:[{requirement:g.requirement,service:g.requirement,existingId:g.id}]})
  const review=(saved,g)=>post('/applications'+path(saved)+'/review'+suffix,inputs(g))
  const apply=ticket=>post('/applications'+suffix,{ticket})
  const remove=async app=>{
    assert.ok((await post('/applications/'+app.id+'/remove'+suffix)).ok())
    k.run('wait','--for=delete','pod/'+app.members[0].networkName,'--timeout=45s')
  }
  const wait=async(app,status='Ready')=>{
    let row
    for(let i=0;i<75;i++){
      row=(await apps()).find(r=>r.receipt.application.id===app.id)
      if(row?.status===status)return row
      await delay(700)
    }
    throw Error('Expected '+status+', saw '+row?.states)
  }
  const notes=(app,text,expected=200)=>{
    const origin='http://127.0.0.1:8080'
    const options=text ? {method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({text})} : {}
    const response=JSON.parse(k.run('exec',app.members[0].networkName,'--','node','-e',
      "fetch('"+origin+"/notes',"+JSON.stringify(options)+").then(async r=>console.log(JSON.stringify([r.status,await r.json()])))"))
    assert.equal(response[0],expected)
    if(expected===200) {
      assert.equal(response[1].host,app.members[0].databaseGrant.host)
      return response[1].rows.map(r=>r.text)
    }
  }
  k.preload(writer.members[1].launch.source)
  const {grant,publish,redacted}=databaseFixture(k)
  const shared=randomUUID()
  const write=grant(savedWriter,'readWrite',shared)
  const report=grant(reports,'read',shared)
  const isolated=grant(customer,'readWrite',randomUUID())
  const active=[write,report,isolated]
  publish([write,write])
  const targets=await read('/applications/targets')
  assert.ok(targets.some(t=>t.id==='local-docker') && !targets.some(t=>t.id==='kubernetes'))
  publish(active)
  const v2={reference:{...savedWriter.reference,version:2}}
  assert.deepEqual(await choices(v2),[])
  assert.deepEqual((await choices(reports)).map(g=>g.id),[report.id])
  assert.equal((await review(reports,write)).status(),409)
  assert.equal((await review(v2,write)).status(),409)
  const stale=await (await review(savedWriter,write)).json()
  assert.ok(stale.ticket)
  publish([report,isolated])
  assert.equal((await apply(stale.ticket)).status(),409)
  assert.equal((await apps()).length,0)
  publish(active)
  const deploy=async(saved,g,docker,ui=false)=>{
    let plan,receipt
    if(ui){
      await open('applications','version-'+saved.reference.id+'-'+saved.reference.version)
      await combo('Deployment target').selectOption('kubernetes')
      await button('documents · server').press('Enter')
      await combo('Database access').selectOption(g.id)
      await combo('Database access').focus()
      await screen('namespace-assignment')
      plan=await submit('Review deployment',path(saved)+'/review'+suffix)
      await page.getByText(/Database · documents → primary-store · Read and write/).waitFor()
      await page.setViewportSize({width:390,height:844})
      await screen('namespace-review-mobile')
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
      await page.setViewportSize({width:1280,height:800})
      receipt=await submit('Deploy application',suffix)
    } else {
      const response=await review(saved,g)
      assert.ok(response.ok(),'Kubernetes review '+response.status())
      plan=await response.json()
      const result=await apply(plan.ticket)
      assert.ok(result.ok(),'Kubernetes apply '+result.status())
      receipt=await result.json()
    }
    redacted(JSON.stringify({plan,receipt}))
    assert.equal(receipt.phase,'Active')
    assert.deepEqual(receipt.application.definition,docker.definition)
    assert.equal(receipt.application.members[0].launch.source.digest,docker.members[1].launch.source.digest)
    assert.equal(receipt.application.members[0].databaseGrant.id,g.id)
    return receipt.application
  }
  const first=await deploy(savedWriter,write,writer,true)
  await wait(first)
  await page.locator('.pa-detail h2').getByText('Ready',{exact:true}).waitFor()
  await page.getByText(/Database · documents → primary-store · Read and write/).waitFor()
  await screen('namespace-running')
  await button('Inspect notes-web to documents MONGO_HOST').press('Enter')
  await page.getByText('MONGO_HOST=primary-store',{exact:true}).waitFor()
  await screen('namespace-link')
  await page.getByRole('group',{name:'Application diagram'}).getByRole('button',{name:/^documents /}).press('Enter')
  await page.getByText('MONGO_HOST=primary-store',{exact:true}).waitFor()
  const marker='local-'+randomUUID()
  assert.deepEqual(notes(first,marker),[marker])
  const second=await deploy(reports,report,reader)
  const third=await deploy(customer,isolated,portal)
  await Promise.all([wait(second),wait(third)])
  assert.deepEqual(notes(second),[marker])
  notes(second,'forbidden',503)
  assert.deepEqual(notes(third),[])
  assert.deepEqual(notes(third,'private'),['private'])
  assert.deepEqual(notes(first),[marker])
  console.log('Same saved Docker versions in Kubernetes. Shared read/write, read-only and isolated MongoDB scopes passed.')
  const missing=grant(savedWriter,'readWrite',shared,'alternate-store',false)
  publish([...active,missing])
  const failed=await deploy(savedWriter,missing,writer)
  await wait(failed,'Degraded')
  await k.restart()
  assert.deepEqual(notes(first),[marker])
  await remove(failed)
  const next=grant(savedWriter,'readWrite',shared,'alternate-store')
  publish([...active,next])
  const replacement=await deploy(savedWriter,next,writer)
  await wait(replacement)
  assert.deepEqual(notes(replacement),[marker])
  await remove(first)
  assert.deepEqual(notes(replacement,'after change'),['after change',marker])
  assert.deepEqual(notes(second),['after change',marker])
  assert.deepEqual(notes(third),['private'])
  // Saving a new version cannot carry an operator grant across the version boundary.
  await open('applications','version-'+customer.reference.id+'-1')
  await combo('Deployment target').selectOption('kubernetes')
  await button('documents · server').press('Enter')
  await combo('Database access').selectOption(isolated.id)
  await page.getByLabel('Application name',{exact:true}).fill('Customer Portal next')
  const newer=await submit('Save new version','/definitions')
  assert.equal(newer.reference.version,2)
  assert.ok(!JSON.stringify(newer).includes(isolated.id))
  await button('documents · server').waitFor()
  await page.getByText(/No compatible grant/).waitFor()
  assert.equal(await combo('Database access').inputValue(),'')
  assert.deepEqual(notes(third),['private'])
  const outdated=await (await review(reports,report)).json()
  assert.ok(outdated.ticket)
  k.run('annotate','service','primary-store','packboat.dev/revised=true')
  assert.equal((await apply(outdated.ticket)).status(),409)
  assert.deepEqual(await choices(reports),[])
  assert.deepEqual(await choices(customer),[])
  publish([isolated,next])
  assert.equal((await wait(second,'Degraded')).states[0],'Access changed')
  assert.equal((await review(reports,report)).status(),409)
  assert.deepEqual(notes(replacement),['after change',marker])
  redacted(JSON.stringify(await apps()))
  redacted(k.run('get','pods','-o','json'))
  for(const app of [second,third,replacement])await remove(app)
  assert.equal((await apps()).length,0)
  assert.equal(k.run('get','pods','-o','name'),'pod/store')
  assert.equal(k.run('get','services','-o','name').split('\n').length,2)
  assert.equal(k.run('get','secrets','-o','name').split('\n').filter(n=>n.startsWith('secret/pb-binding-')).length,4)
  assert.deepEqual(await state(),original)
  const folder=resolve(directory,'artifacts',org.replaceAll('-',''),'0'.repeat(32),'kubernetes')
  for(const file of await readdir(folder,{recursive:true}))
    if(file.endsWith('.json'))redacted(await readFile(resolve(folder,file),'utf8'))
  for(const name of ['Runner.log','Portal.log','Worker.log'])redacted(await readFile(resolve(directory,name),'utf8'))
  const evidence={namespace:k.ns,services:[first,second,third,replacement].map(a=>({reference:a.definition,
    digest:a.members[0].launch.source.digest,host:a.members[0].databaseGrant.host,access:a.members[0].databaseGrant.access,
    allocation:a.members[0].databaseGrant.allocation})),staleRefused:true,writerReadBack:true,readerWriteDenied:true,
    isolated:true,missingCredentialRecovered:true,operatorObjectsRetained:true,dockerUnchanged:true,
    newVersionRequiresGrant:true,keyboardLinkInspected:true,redactionChecked:true}
  await writeFile(resolve(directory,'kubernetes-database.json'),JSON.stringify(evidence,null,2)+'\n')
  console.log('Missing Secret recovery, changed endpoint, stale grant refusal, redaction and safe removal passed.')
}
