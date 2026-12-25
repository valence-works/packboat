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
  const managed=k.managed
  if(!managed) for(const m of workloads) k.preload(m.launch.source)
  const continuous=page.getByRole('checkbox',{name:/Keep services running on Kubernetes/})
  const selectRecovery=async()=>{
    if(!managed) return
    assert.ok(!await continuous.isChecked())
    assert.ok(await button('Review deployment').isDisabled())
    await continuous.press('Space')
  }
  const {grant,publish,redacted}=databaseFixture(k)
  const allocation=randomUUID()
  const write=grant(saved,'readWrite',allocation),readOnly=grant(saved,'read',allocation)
  publish([readOnly,write])
  const inputs=g=>({keepRunning:!!managed,storage:[],secrets:[],resources:[{requirement:g.requirement,service:g.requirement,existingId:g.id}]})
  const review=g=>post(path+'/review'+suffix,inputs(g))
  assert.deepEqual((await read('/applications'+path+'/grants'+suffix)).map(g=>g.id),[write.id])
  if(managed){
    assert.equal((await post(path+'/review'+suffix,{...inputs(write),keepRunning:false})).status(),400)
    k.run('delete','rolebinding','controllers')
    const denied=await review(write)
    assert.equal(denied.status(),409)
    assert.match((await denied.json()).error,/create deployments/)
    managed.restoreRole()
    const old=await review(write)
    assert.equal(old.status(),200)
    k.run('delete','networkpolicy','packboat-isolation')
    const noPolicy=await review(write)
    assert.equal(noPolicy.status(),409)
    assert.match((await noPolicy.json()).error,/packboat-isolation/)
    managed.isolate()
    assert.equal((await post(suffix,{ticket:(await old.json()).ticket})).status(),409)
    console.log('Missing permission, missing ingress isolation, stale policy and unconfirmed restart override refused.')
  }
  assert.equal((await review(readOnly)).status(),409)
  const openVersion=async()=>{
    await page.goto(version)
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    const graph=()=>diagram.locator('.pc-socket,.pc-wire').evaluateAll(nodes=>nodes.map(n=>n.getAttribute('aria-label')).sort())
    const before=await graph()
    assert.equal(await diagram.locator('.pc-wire').count(),3)
    await diagram.getByRole('button',{name:/^order-desk /}).waitFor()
    assert.deepEqual(await graph(),before)
    await page.getByRole('link',{name:'Deploy',exact:true}).click()
    await page.getByRole('radio',{name:/^Kubernetes/}).check()
    await combo('Database access').selectOption(write.id)
    await page.getByText('order-desk → primary-store · Read and write').waitFor()
    await selectRecovery()
  }
  await page.setViewportSize({width:1480,height:1040})
  await openVersion()
  await screen('supply-cluster')
  await page.getByRole('radio',{name:'Local Docker',exact:true}).check()
  assert.equal(await combo('Database server').inputValue(),'')
  await page.getByRole('radio',{name:/^Kubernetes/}).check()
  assert.equal(await combo('Database access').inputValue(),'')
  await combo('Database access').selectOption(write.id)
  await selectRecovery()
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
    if(managed) {
      assert.equal(plan.readiness.platform,k.env.Runner__Kubernetes__Platform)
      assert.ok(plan.readiness.images.every(i=>i.access==='Namespace pull Secret' && i.image.startsWith(managed.mirror+'/')))
      await page.getByRole('heading',{name:'Deployment readiness'}).waitFor()
    }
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
      const pod=pods.items.find(p=>managed ? p.metadata.labels?.['packboat.dev/member']===m.launch.id.replaceAll('-','') : p.metadata.name===m.networkName)
      const image=managed ? managed.mirror+'/'+m.launch.source.repository : m.launch.source.image
      assert.equal(pod.spec.containers[0].image,image+'@'+m.launch.source.digest)
      if(managed) {
        const c=pod.spec.containers[0]
        assert.equal(c.imagePullPolicy,'Always')
        assert.equal(pod.spec.imagePullSecrets[0].name,'registry-reader')
        assert.deepEqual(c.resources.requests,{cpu:'100m',memory:'128Mi'})
        assert.deepEqual(c.resources.limits,{cpu:'500m',memory:'512Mi'})
        assert.equal(pod.metadata.ownerReferences[0].kind,'ReplicaSet')
        assert.equal(pod.spec.nodeSelector['kubernetes.io/arch'],plan.readiness.platform.split('/')[1])
      }
      assert.equal(pod.spec.automountServiceAccountToken,false)
    }
    if(managed) managed.redacted(JSON.stringify({plan,receipt,observed,pods}))
    const endpoint=name=>k.forward(deployed.members.find(m=>m.service===name).networkName)
    const desk=await endpoint('order-desk'), board=await endpoint('dispatch-board')
    return {deployed,desk,board}
  }
  if(managed){
    const platform=k.env.Runner__Kubernetes__Platform
    k.env.Runner__Kubernetes__Platform=platform==='linux/arm64'?'linux/amd64':'linux/arm64'
    await k.restart()
    const incompatible=await review(write)
    assert.equal(incompatible.status(),400)
    assert.match((await incompatible.json()).error,/platform/)
    k.env.Runner__Kubernetes__Platform=platform
    delete k.env.Runner__Kubernetes__PullSecret
    await k.restart()
    const blocked=await submit('Review deployment',path+'/review'+suffix)
    assert.ok(blocked.readiness.images.every(i=>i.access==='Cluster identity'))
    const rejected=await submit('Deploy application',suffix)
    await page.getByText(/Check the registry address/).first().waitFor({timeout:45000})
    await screen('managed-pull-denied')
    assert.ok((await apps()).some(r=>r.status==='Degraded' && r.states.includes('Pull failed')))
    await removeCluster(rejected.application)
    k.env.Runner__Kubernetes__PullSecret='registry-reader'
    await k.restart()
    await openVersion()
    console.log('Wrong platform blocked. Cluster without pull access reported actionable diagnostics. Retrying with a namespace pull Secret.')
  }
  const first=await launch(true)
  assert.deepEqual(await rows(first.desk),[])
  const second=await placeOrder(page,directory,first.desk,first.board,'Sailcloth tote','supply')
  assert.notEqual(order.id,second.id)
  await dockerOrders()
  await page.locator('.pa-detail h2').getByText('Ready',{exact:true}).waitFor()
  await screen('supply-running')
  for(const file of ['Runner.log','Portal.log']) {
    const log=await readFile(resolve(directory,file),'utf8')
    redacted(log)
    managed?.redacted(log)
  }
  console.log('Same version and digests, independent databases and brokers, no fixture passwords in receipts, Pods or logs.')
  const receipt={definition:saved.reference,docker:app.id,namespace:k.ns,kubernetes:first.deployed.id,
    workloadDigests:Object.fromEntries(workloads.map(m=>[m.service,m.launch.source.digest])),
    dockerOrder:order.id,kubernetesOrder:second.id,readOnlyRefused:true,staleCatalogRefused:true,incompatibleBrokerRefused:true}
  if(managed) {
    receipt.orderAfterReplacement=await managed.verifyRecovery({k,first,second,until,rows,placeOrder,page,directory,apps})
    Object.assign(receipt,{authenticatedPull:true,ingressChecked:true,managedRecovery:true,permissionDenial:true,
      stalePolicyRefused:true,wrongPlatformRefused:true,pullFailureDiagnosed:true,workloadImagesPreloaded:false})
    await k.restart()
    assert.ok((await apps()).some(r=>r.receipt.application.id===first.deployed.id && r.status==='Ready'))
    k.run('delete','networkpolicy','packboat-isolation')
    assert.ok((await apps()).some(r=>r.status==='Degraded' && r.states.includes('Isolation missing')))
    managed.isolate()
    assert.ok((await apps()).some(r=>r.status==='Ready'))
    console.log('Runner restart preserved observation. Removal and restoration of the ingress baseline were detected.')
  }
  if(process.argv.includes('--keep-preview')){
    console.log('Harbor Supply preview',version,'\nApplications',compose.replace('application=compose&',''),
      '\nDocker',deskUrl,boardUrl,'\nKubernetes',first.desk,first.board,'\nLogs',directory)
    await new Promise(resolve=>{process.once('SIGINT',resolve);process.once('SIGTERM',resolve)})
    return
  }
  async function removeCluster(deployed){
    assert.ok((await post('/'+deployed.id+'/remove'+suffix,{})).ok())
    if(managed) {
      await until(async()=>!k.run('get','pods,deployments,replicasets,networkpolicies','-l',
        'packboat.dev/application='+deployed.id.replaceAll('-',''),'-o','name'),'Waiting for owned controllers to retire')
    } else for(const m of deployed.members) k.run('wait','--for=delete','pod/'+m.networkName,'--timeout=45s')
    assert.equal((await apps()).length,0)
    assert.equal(k.run('get','pods,services,secrets','-l','app.kubernetes.io/managed-by=packboat','-o','name'),'')
    assert.ok(k.run('get','pod/store','service/primary-store','-o','name').includes('pod/store'))
  }
  await removeCluster(first.deployed)
  await dockerOrders()
  await openVersion()
  const again=await launch()
  const persisted=await rows(again.desk)
  assert.deepEqual(persisted.map(r=>r.id).sort(),[second.id,...(managed?[receipt.orderAfterReplacement]:[])].sort())
  assert.ok((await post('/'+app.id+'/remove',{})).ok())
  await until(async()=>!(await read('/applications')).some(o=>o.receipt.application.id===app.id),'Removing Docker application')
  const after=await placeOrder(page,directory,again.desk,again.board,'Harbor coffee','supply-independent')
  assert.ok((await rows(again.desk)).some(r=>r.id===second.id))
  await removeCluster(again.deployed)
  await writeFile(resolve(directory,'harbor-supply.json'),JSON.stringify({...receipt,dockerSurvivedClusterRemoval:true,
    namespaceDataRetained:true,clusterOrderAfterDockerRemoval:after.id},null,2)+'\n')
  console.log('Kubernetes removal preserved Docker. Redeployment retained the order. Docker removal preserved Kubernetes writes and delivery.')
}
