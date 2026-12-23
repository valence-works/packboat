import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {readFile,writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {databaseFixture} from './kubernetes-bindings.mjs'
import {placeOrder} from './catalog-composer.mjs'

export async function proveHarborSupply({kubernetes:k,original,page,compose,reference,source,post,read,screen,submit,button,until,directory}) {
  const {saved,app,order,deskUrl,boardUrl}=original
  const suffix='?target=kubernetes'
  const path='/definitions/'+saved.reference.id+'/'+saved.reference.version
  const version=compose.replace('application=compose','application=version-'+saved.reference.id+'-'+saved.reference.version)
  const apps=()=>read('/applications'+suffix)
  const combo=name=>page.getByRole('combobox',{name,exact:true})
  const diagram=page.getByRole('group',{name:'Application diagram'})
  const rows=async url=>{
    const response=await page.request.get(url+'/orders')
    assert.ok(response.ok())
    return response.json()
  }
  const dockerOrders=async()=>{
    assert.equal((await rows(deskUrl))[0].id,order.id)
    assert.deepEqual(await rows(boardUrl),[order])
  }
  const workloads=app.members.filter(m=>!m.resourceKind)
  assert.equal(workloads.length,3)
  for(const m of workloads) k.preload(m.launch.source)
  const {grant,publish,redacted}=databaseFixture(k)
  const allocation=randomUUID()
  const write=grant(saved,'readWrite',allocation),readOnly=grant(saved,'read',allocation)
  publish([readOnly,write])
  const inputs=g=>({storage:[],secrets:[],resources:[{requirement:g.requirement,service:g.requirement,existingId:g.id}]})
  const review=g=>post(path+'/review'+suffix,inputs(g))
  assert.deepEqual((await read('/applications'+path+'/grants'+suffix)).map(g=>g.id),[write.id])
  assert.equal((await review(readOnly)).status(),409)
  const openVersion=async()=>{
    await page.goto(version)
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    const graph=()=>diagram.locator('.pc-socket,.pc-wire').evaluateAll(nodes=>nodes.map(n=>n.getAttribute('aria-label')).sort())
    const before=await graph()
    assert.equal(await diagram.locator('.pc-wire').count(),3)
    await combo('Deployment target').selectOption('kubernetes')
    await button('documents · server').press('Enter')
    assert.deepEqual(await graph(),before)
    await combo('Database access').selectOption(write.id)
    await page.getByText('order-desk → primary-store · Read and write').waitFor()
  }
  await page.setViewportSize({width:1480,height:1040})
  await openVersion()
  await screen('supply-cluster')
  await combo('Deployment target').selectOption('local-docker')
  assert.equal(await combo('Database server').inputValue(),'')
  await combo('Deployment target').selectOption('kubernetes')
  await button('documents · server').waitFor()
  assert.equal(await combo('Database access').inputValue(),'')
  await combo('Database access').selectOption(write.id)
  const stale=await submit('Review deployment',path+'/review'+suffix)
  const revise=async image=>{
    const revision=(await read('/sources')).composerRevision
    assert.equal((await post('/descriptors',{sourceId:source.id,revision,replace:true,image})).status(),200)
  }
  const incompatible=structuredClone(reference[1])
  incompatible.needs[0].features.push('unavailable delivery mode')
  await revise(incompatible)
  assert.equal((await post(suffix,{ticket:stale.ticket})).status(),409)
  const refused=await review(write)
  assert.equal(refused.status(),400)
  assert.match((await refused.json()).error,/unavailable delivery mode/)
  assert.equal((await apps()).length,0)
  await revise(reference[1])
  await button('Back to editing').press('Enter')
  console.log('Same diagram and reset assignments. Read-only grant, stale approval and incompatible broker refused.')
  const launch=async(capture=false)=>{
    const plan=await submit('Review deployment',path+'/review'+suffix)
    assert.deepEqual(plan.application.definition,saved.reference)
    assert.equal(plan.application.members.length,3)
    assert.equal(plan.application.connections.length,4)
    for(const member of plan.application.members){
      const onDocker=workloads.find(m=>m.service===member.service)
      assert.equal(member.launch.source.digest,onDocker.launch.source.digest)
      assert.equal(member.launch.source.sourceDigest,onDocker.launch.source.sourceDigest)
    }
    await page.getByText(/Database · documents → primary-store · Read and write/).waitFor()
    if(capture){
      await screen('supply-review')
      await page.setViewportSize({width:390,height:844})
      await screen('supply-narrow')
      await page.setViewportSize({width:1480,height:1040})
    }
    const receipt=await submit('Deploy application',suffix)
    assert.equal(receipt.phase,'Active',receipt.error)
    const deployed=receipt.application
    const observed=await until(async()=>{
      const row=(await apps()).find(a=>a.receipt.application.id===deployed.id)
      return row?.status==='Ready' && row
    },'Waiting for Harbor Supply in the namespace')
    const pods=JSON.parse(k.run('get','pods','-o','json'))
    redacted(JSON.stringify({plan,receipt,observed,pods}))
    for(const m of deployed.members){
      const pod=pods.items.find(p=>p.metadata.name===m.networkName)
      assert.equal(pod.spec.containers[0].image,m.launch.source.image+'@'+m.launch.source.digest)
      assert.equal(pod.spec.automountServiceAccountToken,false)
    }
    const endpoint=name=>k.forward(deployed.members.find(m=>m.service===name).networkName)
    const desk=await endpoint('order-desk'), board=await endpoint('dispatch-board')
    return {deployed,desk,board}
  }
  const first=await launch(true)
  assert.deepEqual(await rows(first.desk),[])
  const second=await placeOrder(page,directory,first.desk,first.board,'Sailcloth tote','supply')
  assert.notEqual(order.id,second.id)
  await dockerOrders()
  await page.locator('.pa-detail h2').getByText('Ready',{exact:true}).waitFor()
  await screen('supply-running')
  for(const file of ['Runner.log','Portal.log']) redacted(await readFile(resolve(directory,file),'utf8'))
  console.log('Same version and digests, independent databases and brokers, no fixture passwords in receipts, Pods or logs.')
  const receipt={definition:saved.reference,docker:app.id,namespace:k.ns,kubernetes:first.deployed.id,
    workloadDigests:Object.fromEntries(workloads.map(m=>[m.service,m.launch.source.digest])),
    dockerOrder:order.id,kubernetesOrder:second.id,readOnlyRefused:true,staleCatalogRefused:true,incompatibleBrokerRefused:true}
  if(process.argv.includes('--keep-preview')){
    console.log('Harbor Supply preview',version,'\nApplications',compose.replace('application=compose&',''),
      '\nDocker',deskUrl,boardUrl,'\nKubernetes',first.desk,first.board,'\nLogs',directory)
    await new Promise(resolve=>{process.once('SIGINT',resolve);process.once('SIGTERM',resolve)})
    return
  }
  async function removeCluster(deployed){
    assert.ok((await post('/'+deployed.id+'/remove'+suffix,{})).ok())
    for(const m of deployed.members) k.run('wait','--for=delete','pod/'+m.networkName,'--timeout=45s')
    assert.equal((await apps()).length,0)
    assert.equal(k.run('get','pods,services,secrets','-l','app.kubernetes.io/managed-by=packboat','-o','name'),'')
    assert.ok(k.run('get','pod/store','service/primary-store','-o','name').includes('pod/store'))
  }
  await removeCluster(first.deployed)
  await dockerOrders()
  await openVersion()
  const again=await launch()
  assert.equal((await rows(again.desk))[0].id,second.id)
  assert.ok((await post('/'+app.id+'/remove',{})).ok())
  await until(async()=>!(await read('/applications')).some(o=>o.receipt.application.id===app.id),'Removing Docker application')
  const after=await placeOrder(page,directory,again.desk,again.board,'Harbor coffee','supply-independent')
  assert.ok((await rows(again.desk)).some(r=>r.id===second.id))
  await removeCluster(again.deployed)
  await writeFile(resolve(directory,'harbor-supply.json'),JSON.stringify({...receipt,dockerSurvivedClusterRemoval:true,
    namespaceDataRetained:true,clusterOrderAfterDockerRemoval:after.id},null,2)+'\n')
  console.log('Kubernetes removal preserved Docker. Redeployment retained the order. Docker removal preserved Kubernetes writes and delivery.')
}
