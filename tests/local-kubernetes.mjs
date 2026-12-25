import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { writeFile, rm, readFile, readdir, rename } from 'node:fs/promises'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

// The operator is a test-only identity. Never consult a user's current kubectl context.
export async function prepareNamespace({root,registry,repositoryHost,org,docker,directory}) {
  const preview=process.argv.includes('--keep-preview')
  const managed=process.argv.includes('--managed-kubernetes')
  const config = resolve(root,'.artifacts/kubernetes',preview?(managed?'managed-preview.config':'preview.config'):'operator.config')
  const kube = (...args) => execFileSync('kubectl',['--kubeconfig',config,...args],{encoding:'utf8'}).trim()
  const context = kube('config','current-context')
  assert.match(context,/^kind-packboat-[a-f0-9]{8}$/)
  const name = context.slice(5)
  const node = name+'-control-plane'
  const server = kube('config','view','--minify','-o','jsonpath={.clusters[0].cluster.server}')
  assert.match(server,/^https:\/\/127\.0\.0\.1:\d+$/)
  assert.equal(docker('inspect','--format','{{index .Config.Labels "io.x-k8s.kind.cluster"}}',node),name)
  assert.equal(kube('get','nodes','-o','name'),'node/'+node)
  const ns = 'pb-test-'+randomBytes(4).toString('hex')
  const run = (...args) => kube('-n',ns,...args)
  const ca = resolve(directory,'ca.pem'),token = resolve(directory,'runner-token')
  const forwards=new Set(),releases=[]
  let renewal
  const cleanup = async () => {
    clearInterval(renewal)
    for (const child of forwards) child.kill()
    for (const release of releases.reverse()) await release()
    await rm(token,{force:true})
    kube('delete','namespace',ns,'--wait=false','--ignore-not-found')
  }
  kube('create','namespace',ns)
  try {
    run('create','serviceaccount','packboat')
    run('create','configmap','packboat-target')
    run('create','role','destination','--verb=get','--resource=configmaps','--resource-name=packboat-target')
    run('create','role','workloads','--verb=get,create,delete',managed?'--resource=services':'--resource=pods,services')
    if(managed){
      run('create','role','controllers','--verb=get,create,delete','--resource=deployments.apps,networkpolicies.networking.k8s.io')
      run('create','role','observe','--verb=list','--resource=pods')
      for(const role of ['controllers','observe'])
        run('create','rolebinding',role,'--role='+role,'--serviceaccount='+ns+':packboat')
    }
    run('create','role','inputs','--verb=create,delete','--resource=secrets')
    for (const role of ['workloads','inputs','destination'])
      run('create','rolebinding',role,'--role='+role,'--serviceaccount='+ns+':packboat')
    const as = '--as=system:serviceaccount:'+ns+':packboat'
    assert.equal(run('auth','can-i','create',managed?'deployments':'pods',as),'yes')
    for (const args of [['-n','default','create','pods'],['-n',ns,'get','secrets'],['-n',ns,'create','roles']])
      assert.throws(()=>kube(args[0],args[1],'auth','can-i',...args.slice(2),as),e=>e.stdout.trim()==='no')
    await writeFile(ca,Buffer.from(kube('config','view','--minify','--raw','-o','jsonpath={.clusters[0].cluster.certificate-authority-data}'),'base64'))
    const renew=async()=>{
      await writeFile(token+'.next',run('create','token','packboat','--duration=20m'),{mode:0o600})
      await rename(token+'.next',token)
    }
    await renew()
    if (preview)
      renewal=setInterval(()=>renew().catch(()=>console.warn('Could not renew local namespace access.')),10*60*1000)
    // Only the disposable cluster operator can forward a private Service to a test browser.
    const forward=service=>new Promise((resolve,reject)=>{
      assert.match(service,/^pb-[a-f0-9]{11}-[a-z0-9-]+$/)
      const child=spawn('kubectl',['--kubeconfig',config,'-n',ns,'port-forward','--address','127.0.0.1',
        'service/'+service,':8080'],{stdio:['ignore','pipe','ignore']})
      forwards.add(child)
      const timeout=setTimeout(()=>{child.kill();reject(Error('Timed out opening '+service))},20000)
      child.on('exit',()=>{clearTimeout(timeout);forwards.delete(child);reject(Error('Could not forward '+service))})
      child.on('error',reject)
      child.stdout.on('data',data=>{
        const port=/Forwarding from 127\.0\.0\.1:(\d+)/.exec(String(data))?.[1]
        if (port) {clearTimeout(timeout);resolve('http://127.0.0.1:'+port)}
      })
    })
    const platform = 'linux/'+kube('get','node',node,'-o','jsonpath={.status.nodeInfo.architecture}')
    const env = {Runner__Kubernetes__OrganizationId:org,Runner__Kubernetes__Namespace:ns,Runner__Kubernetes__Platform:platform,
      Runner__Kubernetes__Server:server,Runner__Kubernetes__CaFile:ca,Runner__Kubernetes__TokenFile:token}
    // Loopback on the Docker host and inside the kind node are different. Seed this one digest locally.
    docker('network','connect',name,registry)
    const address = docker('inspect','--format','{{(index .NetworkSettings.Networks "'+name+'").IPAddress}}',registry)
    const preload = source => {
      const remote = address+':5000/'+source.repository+'@'+source.digest
      const ctr = (...args) => docker('exec',node,'ctr','-n','k8s.io','images',...args)
      ctr('pull','--plain-http',remote)
      ctr('tag',remote,source.image+'@'+source.digest)
    }
    const input = (data,...args) => {
      try {
        return execFileSync('kubectl',['--kubeconfig',config,'-n',ns,...args],{input:data,encoding:'utf8',stdio:'pipe'}).trim()
      } catch {
        // kubectl and mongosh may echo submitted fields.
        throw Error('Could not provision the disposable database fixture ('+args[0]+')')
      }
    }
    const loadCached = (source,tag) => {
      // A cached multi-architecture index can lack the other platforms' blobs. Transfer just the node platform.
      assert.match(repositoryHost,/^127\.0\.0\.1:\d+$/)
      const path='/packboat-test/'+name+':'+tag
      const local=repositoryHost+path, remote=address+':5000'+path
      docker('tag',source,local)
      try {
        docker('push','--platform',platform,local)
        docker('exec',node,'ctr','-n','k8s.io','images','pull','--plain-http',remote)
      } finally { docker('image','rm',local) }
      return remote
    }
    const privateTarget=managed ? await (await import('./managed-namespace.mjs')).managedNamespace({
      kube,run,input,name,node,registry,ns,org,docker,directory,env,cleanup:releases}) : undefined
    return {ns,env,run,preload,cleanup,input,loadCached,forward,managed:privateTarget}
  } catch (error) {await cleanup();throw error}
}

export async function proveKubernetes({kubernetes:k,page,plan,first,path,post,read,screen,submit,field,link,button,key,
    current,consumer,provider,portalUrl,org,deployed,directory}) {
  const suffix = '?target=kubernetes'
  const targets = await read('/applications/targets')
  assert.ok(targets.find(t=>t.id==='kubernetes' && t.name.includes(k.ns)))
  assert.equal((await post('/applications'+suffix,{ticket:plan.ticket})).status(),409)
  k.preload(plan.application.members[0].launch.source)
  await link('From version 1').click()
  const select = page.getByRole('combobox',{name:'Deployment target',exact:true})
  await page.getByRole('group',{name:'Application diagram'}).getByRole('button',{name:/^origin /}).click()
  await field('Variable value 2').fill('docker-only')
  await select.selectOption('kubernetes')
  assert.equal(await field('Variable value 2').inputValue(),'')
  await field('Variable value 2').fill(key)
  const stale = await submit('Review deployment',path+'/review'+suffix)
  k.run('delete','configmap','packboat-target')
  k.run('create','configmap','packboat-target')
  assert.equal((await post('/applications'+suffix,{ticket:stale.ticket})).status(),409)
  assert.equal(k.run('get','pods,services,secrets','-o','name'),'')
  await button('Back to editing').press('Enter')
  // A second service collision must not transfer ownership to Packboat.
  const partial = await submit('Review deployment',path+'/review'+suffix)
  const foreign = partial.application.members[1].networkName
  k.run('create','service','clusterip',foreign,'--tcp=9090')
  const failed = await (await post('/applications'+suffix,{ticket:partial.ticket})).json()
  assert.equal(failed.phase,'Failed')
  await k.restart()
  assert.ok((await post('/applications/'+partial.application.id+'/remove'+suffix,{})).ok())
  k.run('wait','--for=delete','pod','--all','--timeout=30s')
  assert.equal(k.run('get','pods,services,secrets','-o','name'),'service/'+foreign)
  k.run('delete','service',foreign)
  await button('Back to editing').press('Enter')
  const approval = await submit('Review deployment',path+'/review'+suffix)
  assert.deepEqual(approval.application.definition,first.reference)
  assert.equal(approval.target,'Kubernetes · '+k.ns)
  const [origin,client] = approval.application.members
  assert.equal(origin.launch.source.digest,plan.application.members[0].launch.source.digest)
  assert.equal((await post('/applications',{ticket:approval.ticket})).status(),409)
  await screen('kubernetes-review')
  await page.setViewportSize({width:390,height:844})
  await screen('kubernetes-review-mobile')
  await page.setViewportSize({width:1280,height:800})
  const result = await submit('Deploy application',suffix)
  assert.equal(result.phase,'Active',result.error)
  assert.equal((await post('/applications'+suffix,{ticket:approval.ticket})).status(),409)
  const apps = () => read('/applications'+suffix)
  let observed
  for (let i=0;i<60;i++) {
    observed = (await apps())[0]
    if (observed?.status==='Ready') break
    await delay(800)
  }
  assert.equal(observed.status,'Ready',JSON.stringify(observed.states))
  assert.ok(!JSON.stringify(observed).includes(key))
  const pods = k.run('get','pods','-o','json')
  assert.ok(!pods.includes(key))
  assert.ok(JSON.parse(pods).items.every(p=>p.spec.automountServiceAccountToken===false))
  const inspect = () => JSON.parse(k.run('exec',client.networkName,'--','node','-e',
    "fetch('http://127.0.0.1:8080/').then(r=>r.text()).then(console.log)"))
  assert.deepEqual(inspect().peers,['origin'])
  assert.equal(k.run('exec',origin.networkName,'--','node','-e',"console.log(Boolean(process.env.API_SECRET))"),'true')
  assert.equal(k.run('exec',client.networkName,'--','node','-e',"console.log(Boolean(process.env.API_SECRET))"),'false')
  await page.getByText('FIRST_URL=http://'+origin.networkName+':8080',{exact:true}).waitFor()
  await page.locator('.pa-detail h2').getByText('Ready',{exact:true}).waitFor()
  await page.mouse.move(1100,280)
  await screen('kubernetes-running')
  await k.restart()
  assert.equal((await apps())[0].status,'Ready')
  assert.deepEqual(inspect().peers,['origin'])
  assert.equal((await current('origin')).containerId,provider.containerId)
  assert.equal((await current('client')).containerId,consumer.containerId)
  await button('Remove application').click()
  await submit('Confirm removal','/'+result.application.id+'/remove'+suffix)
  assert.equal((await apps()).length,0)
  k.run('wait','--for=delete','pod','--all','--timeout=30s')
  assert.equal(k.run('get','pods,services,secrets','-o','name'),'')
  assert.deepEqual((await (await fetch('http://127.0.0.1:'+consumer.hostPort)).json()).peers,['origin'])
  const folder = resolve(directory,'artifacts',org.replaceAll('-',''),'0'.repeat(32),'kubernetes')
  const journals = (await readdir(folder,{recursive:true})).filter(f=>f.endsWith('.json'))
  assert.equal(journals.length,2)
  for (const file of [...journals.map(f=>resolve(folder,f)),resolve(directory,'Runner.log'),resolve(directory,'Portal.log')])
    assert.ok(!(await readFile(file,'utf8')).includes(key))
  await writeFile(resolve(directory,'kubernetes-result.json'),JSON.stringify({
    version:first.reference,docker:deployed.application.id,kubernetes:result.application.id,namespace:k.ns,
    digest:origin.launch.source.digest,peerRead:true,restartRead:true,isolatedSecret:true,removed:true,dockerPreserved:true,
    staleDestinationRefused:true,partialFailureCleaned:true,foreignServicePreserved:true},null,2)+'\n')
  await page.goto(portalUrl+'/?view=applications&application='+deployed.application.id+'&organization='+org)
  console.log('Kubernetes: same saved version and digest, private DNS read, isolated secret, runner restart, replay rejection, scoped removal and Docker peer read passed.')
}
