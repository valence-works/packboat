import assert from 'node:assert/strict'
import {randomUUID,randomBytes} from 'node:crypto'
import {writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

export async function proveEnvironments(ctx) {
  const {owner,other,org,portalUrl,directory,docker,page,root,read,post,screen,submit,field,link,button,openBlock,
    first,path,key,provider,consumer,deployed,restartRunner}=ctx
  const environment = async (name,id=randomUUID(),expectedRevision=0) => {
    const response=await owner.context.request.put(portalUrl+'/api/orgs/'+org+'/system/environments/'+id,
      {data:{name,expectedRevision},headers:{'X-CSRF':owner.csrfToken}})
    assert.ok(response.ok(),String(response.status()))
    return response.json()
  }
  const staging=await environment('Stage draft'),production=await environment('Production')
  const environments=[staging,production]
  const volumes=[]
  const flat = id=>id.replaceAll('-','')
  const bridge=e=>'packboat-services-'+flat(org)+'-'+flat(e.id)
  const suffix=e=>'?environmentId='+e.id
  const request = async (route,data)=>{
    const response=await post('/applications'+route,data)
    assert.ok(response.ok(),route+' '+response.status()+' '+(response.ok()?'':(await response.text()).slice(0,200)))
    return response.json()
  }
  const observe=async(e,id,status='Ready')=>{
    for(let i=0;i<80;i++){
      const rows=await read('/applications'+suffix(e))
      const app=rows.find(a=>a.receipt.application.id===id)
      if(!app && status==='Removed'||app?.status===status)return app
      if(app?.status==='Failed')throw Error(app.receipt.error)
      await delay(500)
    }
    throw Error('Timed out waiting for '+status+' in '+e.name)
  }
  const get=async port=>(await fetch('http://127.0.0.1:'+port)).json()
  const check=async(e,id)=>{
    const observation=await observe(e,id)
    const app=observation.receipt.application
    assert.deepEqual(app.definition,first.reference)
    assert.equal(app.environment.id,e.id)
    const ids=app.members.map(m=>docker('ps','-q','--no-trunc','--filter','label=io.packboat.launch='+m.launch.id))
    assert.ok(ids.every(id=>id.length===64))
    const [origin,client]=ids
    const network = id => JSON.parse(docker('inspect','--format','{{json .NetworkSettings.Networks}}',id))
    const addresses=network(origin)
    assert.deepEqual(Object.keys(addresses),[bridge(e)])
    assert.deepEqual(Object.keys(network(client)),[bridge(e)])
    const peer=docker('exec',client,'node','-e',"require('dns').lookup('origin',{family:4},(err,ip)=>console.log(ip))")
    assert.equal(peer,addresses[bridge(e)].IPAddress)
    assert.equal(app.members[0].launch.source.digest, (await read('/applications'))[0].receipt.application.members[0].launch.source.digest)
    assert.deepEqual((await get(observation.ports[1])).peers,['origin'])
    return {deployment:id,environment:e.id,network:bridge(e),resolved:peer,origin,client}
  }
  const versionUrl=portalUrl+'/?view=applications&application=version-'+first.reference.id+'-1&organization='+org
  const open=id=>page.goto(portalUrl+'/?view=applications&application='+id+'&organization='+org)
  const inputs={secrets:[{service:'origin',name:'API_SECRET',value:key}],storage:[],resources:[]}
  const create=async e=>{
    await page.goto(versionUrl)
    const picker=page.getByRole('combobox',{name:'Environment',exact:true})
    await openBlock('origin')
    await field('Variable value 2').fill(key)
    await picker.selectOption(e.id)
    assert.equal(await field('Variable value 2').inputValue(),'')
    await field('Variable value 2').fill(randomBytes(18).toString('hex'))
    await picker.focus()
    const plan=await submit('Review deployment',path+'/review'+suffix(e))
    assert.equal(plan.application.environment.name,e.name)
    assert.equal(plan.application.environment.firstUse,true)
    await page.getByText('Deploying will associate',{exact:false}).waitFor()
    if(e===staging){
      await screen('environment-review')
      await page.setViewportSize({width:390,height:844})
      await screen('environment-mobile')
      await page.setViewportSize({width:1440,height:960})
      for(const query of [suffix(production),''])
        assert.equal((await post('/applications'+query,{ticket:plan.ticket})).status(),409)
    }
    const result=await submit('Deploy application',suffix(e))
    await link('From version 1').waitFor()
    const ready=await check(e,result.application.id)
    assert.equal((await post('/applications'+suffix(e),{ticket:plan.ticket})).status(),409)
    return ready
  }
  try {
    assert.equal((await other.context.request.get(root+'/applications'+suffix(staging))).status(),404)
    assert.equal((await page.request.get(root+'/applications'+suffix(staging)+'&environmentId='+production.id)).status(),400)
    assert.equal((await page.request.get(root+'/applications'+suffix(staging)+'&target=kubernetes')).status(),400)
    const stale=await request(path+'/review'+suffix(staging),inputs)
    Object.assign(staging,await environment('Staging',staging.id,staging.revision))
    assert.equal((await post('/applications'+suffix(staging),{ticket:stale.ticket})).status(),409)
    assert.deepEqual(await read('/applications'+suffix(staging)),[])
    console.log('Stale environment, repeated selection, wrong workspace and incompatible target refused')
    const stage=await create(staging),prod=await create(production)
    assert.notEqual(stage.resolved,prod.resolved)
    assert.notEqual(stage.client,prod.client)
    assert.equal((await post('/applications/'+stage.deployment+'/remove'+suffix(production),{})).status(),409)
    await page.getByRole('navigation',{name:'Your applications'}).getByText(/Staging/).waitFor()
    await page.locator('.pa-detail h2').getByText('Ready',{exact:true}).waitFor()
    await screen('environment-deployments')
    await restartRunner()
    assert.deepEqual(await check(staging,stage.deployment),stage)
    assert.deepEqual(await check(production,prod.deployment),prod)
    assert.deepEqual(await read('/applications'+path),first)
    console.log('Local, Staging and Production run the same saved graph. Separate DNS and runner restart passed.')
    const stored=await request('/definitions',{definition:{name:'Volume check',resources:[],connections:[],
      services:[{...first.definition.services[1],name:'storage',mount:'/data'}]}})
    const refs=[]
    for (const e of environments) {
      const version='/definitions/'+stored.reference.id+'/1/review'
      const plan=await request(version+suffix(e),{secrets:[],resources:[],storage:[{service:'storage',name:'cache'}]})
      const launch=plan.application.members[0].launch
      assert.equal(launch.source.container.volume.state,'New')
      const volume='packboat-'+flat(org)+'-env-'+flat(e.id)+'-data-cache'
      volumes.push({name:volume,id:launch.source.container.volume.id})
      const deployedVolume=await request(suffix(e),{ticket:plan.ticket})
      await observe(e,deployedVolume.application.id)
      const id=docker('ps','-q','--filter','label=io.packboat.launch='+launch.id)
      assert.equal(docker('inspect','--format','{{(index .Mounts 0).Name}}',id),volume)
      docker('exec','-u','0',id,'node','-e',"require('fs').writeFileSync('/data/scope',process.argv[1])",e.name)
      refs.push({e,id,app:deployedVolume.application.id})
    }
    assert.notEqual(volumes[0].id,volumes[1].id)
    for(const {e,id,app} of refs) {
      assert.equal(docker('exec',id,'cat','/data/scope'),e.name)
      await request('/'+app+'/remove'+suffix(e),{})
      await observe(e,app,'Removed')
    }
    console.log('Independent retained volumes with the same logical name passed')
    const {proveValueDeployment}=await import('./environment-values.mjs')
    await proveValueDeployment({...ctx,staging,production,suffix,observe,request,get,open})
    if(process.argv.includes('--shared-settings')) {
      const {proveSettings}=await import('./shared-settings.mjs')
      await proveSettings({...ctx,staging,production,stage,prod,suffix,observe,request,open,get,check})
    }
    if(process.argv.includes('--protected-secrets')) {
      const {proveSecrets}=await import('./protected-secrets.mjs')
      await proveSecrets({...ctx,staging,production,stage,prod,suffix,observe,request,open,get,check})
    }
    await open(stage.deployment)
    await button('Remove application').press('Enter')
    await submit('Confirm removal','/'+stage.deployment+'/remove'+suffix(staging))
    await observe(staging,stage.deployment,'Removed')
    assert.deepEqual(await check(production,prod.deployment),prod)
    assert.deepEqual((await get(consumer.hostPort)).peers,['origin'])
    await request('/'+prod.deployment+'/remove'+suffix(production),{})
    await observe(production,prod.deployment,'Removed')
    await writeFile(resolve(directory,'environments.json'),JSON.stringify({
      version:first.reference,digest:provider.launch.source.digest,local:deployed.application.id,stage,prod,
      restart:true,staleReviewDenied:true,crossEnvironmentDenied:true,unaffectedAfterRemoval:true,distinctVolumes:volumes.map(v=>v.id)
    },null,2)+'\n')
    await open(deployed.application.id)
    console.log('Removing Staging preserved Production and Local.')
  } finally {
    for(const e of environments){
      // These IDs were generated for this disposable organization only.
      for(const id of docker('ps','-aq','--filter','label=io.packboat.environment='+e.id).split('\n').filter(Boolean))
        docker('rm','--force','--volumes',id)
      if(docker('network','ls','--filter','label=io.packboat.environment='+e.id,'--format','{{.Name}}')===bridge(e))
        docker('network','rm',bridge(e))
    }
    for(const {id,name} of volumes)
      if(docker('volume','ls','--filter','label=io.packboat.volume='+id,'--format','{{.Name}}')===name) docker('volume','rm',name)
  }
}
