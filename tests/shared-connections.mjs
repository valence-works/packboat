import assert from 'node:assert/strict'
import {randomUUID,randomBytes} from 'node:crypto'
import {setTimeout as delay} from 'node:timers/promises'
import {writeFile,rename} from 'node:fs/promises'
import {resolve} from 'node:path'

export async function proveConnections(ctx) {
  const {page,org,portalUrl,read,post,submit,owner,volumes,v1,docker,open,directory}=ctx
  const env = randomUUID()
  const scope = '?environmentId='+env
  const bridge = 'packboat-services-'+org.replaceAll('-','')+'-'+env.replaceAll('-','')
  const init = await owner.context.request.put(portalUrl+'/api/orgs/'+org+'/system/environments/'+env,
    {data:{name:'Staging',expectedRevision:0},headers:{'X-CSRF':owner.csrfToken}})
  assert.ok(init.ok())
  const password=randomBytes(20).toString('hex')
  const combined=process.argv.includes('--combined-rollout')
  const initialToken=randomBytes(24).toString('hex')
  const nextToken=randomBytes(24).toString('hex')
  const button = name=>page.getByRole('button',{name,exact:true})
  const combo = name=>page.getByRole('combobox',{name,exact:true})
  const select = async()=>combo('Environment').selectOption(env)
  const resources = async()=>{await open('resources'); await select()}
  const readApps = ()=>read('/applications'+scope)
  const send = async (path,body={},suffix=scope)=>{
    const response=await post('/applications'+path+suffix,body)
    assert.ok(response.ok(),path+' '+response.status())
    const text=await response.text()
    assert.ok(![password,initialToken,nextToken].some(secret=>text.includes(secret)))
    return JSON.parse(text)
  }
  async function observe(id,expected='Ready') {
    for(let i=0;i<100;i++){
      const row=(await readApps()).find(o=>o.receipt.application.id===id)
      if(!row && expected==='Removed' || row?.status===expected)return row
      if(row?.status==='Failed')throw Error(row.receipt.error)
      await delay(500)
    }
    throw Error('Waiting for '+expected)
  }
  const remove=async id=>{await send('/'+id+'/remove');await observe(id,'Removed')}
  const notes=async (port,text,status=200)=>{
    const origin='http://127.0.0.1:'+port
    const response=await fetch(origin+'/notes',text ? {method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},
      body:JSON.stringify({text})} : {})
    assert.equal(response.status,status)
    if(status===200)return response.json()
  }
  const createVersion=async (name,service)=>{
    const definition=structuredClone(v1.definition)
    definition.name=name
    definition.services[0].name=service
    definition.connections[0].consumer=service
    if(combined)definition.services[0].settings=[
      {name:'CONSUMER',value:service,secret:false},
      {name:'DISPLAY_LABEL',value:service==='customer-web'?'private':'original',secret:false},
      ...service==='customer-web'?[]:[{name:'ACCESS_TOKEN',value:null,secret:true}]
    ]
    return send('/definitions',{definition},'')
  }
  const run=async app=>{
    const row=await observe(app.id)
    const actual=row.receipt.application
    const [db,web]=actual.members
    assert.deepEqual(actual.connections,app.connections)
    assert.equal(db.launch.id,app.members[0].launch.id)
    const launch=web.launch
    const id=docker('ps','-q','--no-trunc','--filter','label=io.packboat.launch='+launch.id)
    assert.equal(id.length,64)
    const digest=docker('inspect','--format','{{.Config.Image}}',id).split('@').pop()
    assert.equal(digest,app.members[1].launch.source.digest)
    const port=row.ports[1]
    const {host,rows}=await notes(port)
    assert.equal(host,row.connectionHosts?.[web.service] ?? db.service)
    return {service:web.service,id,host,digest,port,rows:rows.map(r=>r.text),allocation:actual.connections[0].binding.allocation.id}
  }
  try {
    await resources()
    await button('Create resource').press('Enter')
    await page.getByLabel('Resource name',{exact:true}).fill('team-data')
    await page.getByLabel('Administrator password',{exact:true}).fill(password)
    const plan=await submit('Review resource','/review'+scope)
    assert.equal(plan.application.environment.id,env)
    const server=plan.application.members[0].launch
    const volume=server.source.container.volume
    volumes.push({name:'packboat-'+org.replaceAll('-','')+'-env-'+env.replaceAll('-','')+'-data-'+volume.name,
      org,id:volume.id,template:'registry-image'})
    await submit('Deploy resource',scope)
    await observe(plan.application.id,'Running')
    const savedWriter=combined?await createVersion('Harbor Notes','notes-web'):v1
    const reports=await createVersion('Reporting','report-web')
    const customer=await createVersion('Customer Portal','customer-web')
    const secrets=async()=>read('/applications/secrets'+scope)
    const manage=async cmd=>send('/secrets',{...cmd,revision:(await secrets()).revision})
    if(combined) {
      const source=(await manage({action:'Create',name:'NOTES_KEY',value:initialToken})).id
      for(const saved of [savedWriter,reports]) await manage({action:'Grant',source,
        recipient:{definition:saved.reference,service:saved.definition.services[0].name,variable:'ACCESS_TOKEN'}})
    }
    const deploy=async(saved,grant)=>{
      await open('applications','version-'+saved.reference.id+'-1')
      await select()
      if(combined && saved!==customer) {
        // Choosing an environment opens the database server. Go to the missing secret from the list of open inputs.
        await button(saved.definition.services[0].name+' · ACCESS_TOKEN').click()
        await combo('Secret source for ACCESS_TOKEN').selectOption({label:'Follow NOTES_KEY · v1'})
      }
      await button('documents · server').click()
      const serverPicker=combo('Database server')
      assert.equal(await serverPicker.locator('option',{hasText:/^shared$/}).count(),0)
      await serverPicker.selectOption(server.id)
      if(grant)await combo('Database access for report-web').selectOption(grant.id)
      const review=await submit('Review deployment','/definitions/'+saved.reference.id+'/1/review'+scope)
      assert.equal(review.application.members[0].launch.id,server.id)
      await submit('Deploy application',scope)
      return (await observe(review.application.id)).receipt.application
    }
    const writer=await deploy(savedWriter)
    const before=await run(writer)
    const note='original-'+randomUUID()
    await notes(before.port,note)
    await resources()
    await button('Grant read-only access').press('Enter')
    await combo('Database to share').selectOption(before.allocation)
    await combo('Allow read-only access for').selectOption([reports.reference.id,'1','report-web','documents'].join('/'))
    const grant=await submit('Confirm grant','/grants'+scope)
    assert.equal(grant.environment,env)
    assert.ok(!(await read('/applications/grants')).grants.some(g=>g.id===grant.id))
    const reader=await deploy(reports,grant)
    const portal=await deploy(customer)
    await notes((await run(portal)).port,'private')
    const state=()=>Promise.all([writer,reader,portal].map(run))
    const baseline=await state()
    const journey=combined ? await import('./combined-rollout.mjs') : null
    if(journey) await journey.configure({state,send,read,scope,secrets,manage,initialToken,nextToken,baseline,directory})
    const original=await state()
    assert.deepEqual(original.map(r=>r.rows),[[note],[note],['private']])
    assert.equal(original[0].allocation,original[1].allocation)
    assert.notEqual(original[0].allocation,original[2].allocation)
    await notes(original[1].port,'denied',503)
    console.log('Saved writer, scoped reader and isolated database verified in Staging. Local grant list stayed separate.')
    if(ctx.kubernetes) {
      const { proveKubernetesBindings } = await import('./kubernetes-bindings.mjs')
      await proveKubernetesBindings({...ctx,savedWriter,reports,customer,writer,reader,portal,state,original})
    }
    await connections({...ctx,send,readApps,resources,server,scope,env,bridge,original,state,notes,writer,reader,portal,note,grant,
      verify:journey && (async()=>journey.verify(await state(),baseline,nextToken,initialToken,'approved'))})
    for(const app of [reader,writer,portal])await remove(app.id)
    await remove(plan.application.id)
  } finally {
    for(const id of docker('ps','-aq','--filter','label=io.packboat.environment='+env).split('\n').filter(Boolean))
      docker('rm','--force','--volumes',id)
    if(docker('network','ls','--filter','label=io.packboat.environment='+env,'--format','{{.Name}}')===bridge)
      docker('network','rm',bridge)
  }
}


async function connections(ctx) {
  const {resources,read,post,scope,server,page,screen,submit,original,state,notes,directory,send,
    grant,writer,reader,portal,docker,bridge,env,note,restartRunner}=ctx
  const picker=name=>page.getByRole('combobox',{name,exact:true})
  const button=name=>page.getByRole('button',{name,exact:true})
  const source=service=>picker('Source for '+service+' · MONGO_HOST')
  const snapshot=()=>read('/applications/settings'+scope+'&server='+server.id)
  const route=op=>'/settings/'+op+scope
  const settle=async operation=>{
    for(let i=0;i<130;i++){
      const now=await read('/applications/settings'+scope)
      if(now.outcome?.operation===operation && now.outcome.status!=='Applying'){
        assert.equal(now.outcome.status,'Applied')
        return snapshot()
      }
      await delay(400)
    }
    throw Error('Timed out waiting for shared connection change')
  }
  const action=async name=>{
    const result=await submit(name,route('apply'))
    const saved=await settle(result.operation)
    await picker('Shared endpoint').waitFor()
    return saved
  }
  const review=()=>submit('Review change',route('review'))
  await resources()
  await button('Shared connection').press('Enter')
  const initial=await snapshot()
  assert.equal(initial.fields.length,3)
  const [base,alias]=initial.connection.aliases
  assert.equal(base,'team-data')
  assert.equal(alias,base+'-'+server.id.slice(0,8))
  const edit=(revision,value,choices=[])=>({revision,value,choices,name:'HOST',server:server.id,suggested:false})
  const deny=async body=>assert.equal((await post('/applications'+route('review'),body)).status(),400)
  await deny(edit(initial.catalog.revision,'another-host'))
  await deny(edit(initial.catalog.revision,base,[{slot:initial.fields[0].slot,mode:'Override',override:'another-host'}]))
  await source('notes-web').selectOption('Follow')
  await source('report-web').selectOption('Follow')
  await source('customer-web').selectOption('Override')
  await screen('connection-editor')
  const optIn=await review()
  assert.equal(optIn.impact.length,3)
  assert.ok(optIn.impact.every(i=>i.before===i.after))
  const active=await action('Save selection')
  assert.deepEqual(await state(),original)
  const stale=await send('/settings/review',edit(active.catalog.revision,alias))
  await source('notes-web').selectOption('Pin')
  await review()
  await action('Save selection')
  assert.equal((await post('/applications'+route('apply'),{ticket:stale.ticket})).status(),409)
  await button('Reset').first().waitFor()
  await source('notes-web').locator('..').locator('..').getByRole('button',{name:'Reset'}).click()
  await review()
  const reset=await action('Save selection')
  assert.deepEqual(await state(),original)
  const conflicting=await send('/settings/review',edit(reset.catalog.revision,alias))
  const claim=resolve(directory,'artifacts',ctx.org.replaceAll('-',''),'0'.repeat(32),'environments',env.replaceAll('-',''),
    'container-volume-'+server.source.container.volume.name+'.json')
  await rename(claim,claim+'.held')
  try {
    assert.equal((await post('/applications'+route('apply'),{ticket:conflicting.ticket})).status(),409)
  } finally {await rename(claim+'.held',claim)}
  const image=docker('inspect','--format','{{.Image}}',original[0].id)
  const duplicate=docker('run','--pull=never','-d','--network',bridge,'--network-alias',alias,
    '--label','io.packboat.environment='+env,'--entrypoint','node',image,'-e','setInterval(()=>{},1000)')
  try {
    assert.equal((await post('/applications'+route('apply'),{ticket:conflicting.ticket})).status(),409)
  } finally {docker('rm','--force','--volumes',duplicate)}
  assert.deepEqual(await state(),original)
  console.log('Connection opt-in, pin, reset, invalid host, stale approval and ambiguous DNS checks passed.')
  await picker('Shared endpoint').selectOption(alias)
  const plan=await review()
  assert.deepEqual(plan.impact.map(i=>[i.applicationName,i.mode,i.after]),
    [['Customer Portal','Override',base],['Harbor Notes','Follow',alias],['Reporting','Follow',alias]])
  await page.getByText('Update',{exact:true}).waitFor()
  await button('Apply to affected services').focus()
  await page.evaluate(()=>window.scrollTo(0,0))
  await screen('connection-review')
  await page.setViewportSize({width:390,height:844})
  await page.evaluate(()=>window.scrollTo(0,0))
  await screen('connection-mobile')
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  await page.setViewportSize({width:1280,height:800})
  assert.deepEqual(await state(),original)
  const approved=await action('Apply to affected services')
  const after=await state()
  assert.deepEqual(after[2],original[2])
  for(const i of [0,1]){
    assert.notEqual(after[i].id,original[i].id)
    assert.equal(after[i].digest,original[i].digest)
    assert.equal(after[i].host,alias)
    assert.deepEqual(after[i].rows,[note])
  }
  assert.equal((await send('/settings/review',edit(approved.catalog.revision,alias))).ticket ?? null,null)
  await notes(after[1].port,'denied again',503)
  await notes(after[0].port,'after change')
  assert.deepEqual((await notes(after[1].port)).rows.map(r=>r.text),['after change',note])
  assert.deepEqual((await notes(after[2].port)).rows.map(r=>r.text),['private'])
  await restartRunner()
  const final=await state()
  assert.deepEqual(final.map(r=>r.id),after.map(r=>r.id))
  assert.deepEqual(final[1].rows,['after change',note])
  assert.deepEqual((await read('/applications/grants'+scope)).grants,[grant])
  assert.deepEqual(final[2],original[2])
  if(ctx.verify) await ctx.verify()
  // A grant can change without rewriting application receipts or the configuration catalog.
  const back=await send('/settings/review',edit(approved.catalog.revision,base))
  await send('/grants/revoke',{id:grant.id,bindings:[reader.connections[0].binding.id]})
  assert.equal((await post('/applications'+route('apply'),{ticket:back.ticket})).status(),409)
  assert.equal((await snapshot()).catalog.revision,approved.catalog.revision)
  for(const service of final)assert.equal(docker('inspect','--format','{{.State.Running}}',service.id),'true')
  await notes(final[1].port,null,503)
  assert.equal((await notes(final[0].port)).host,alias)
  assert.equal((await notes(final[2].port)).host,base)
  console.log('Revoking Reporting after review rejected the whole switch before any replacement.')
  await writeFile(resolve(directory,'shared-connection.json'),JSON.stringify({
    environment:env,server:server.id,volume:server.source.container.volume.id,applications:[writer,reader,portal].map(a=>a.definition),
    before:original,review:plan.impact,after,staleRejected:true,ambiguousAliasRejected:true,missingVolumeClaimRefused:true,pinAndReset:true,
    grantPreserved:true,laterRevocationBlockedApply:true,readOnlyWriteRefused:true,freshWriteVisibleAfterRestart:true,overridePreserved:true
  },null,2)+'\n')
  console.log('Two followers read the original data on the new endpoint. Read-only grant, image digests, accounts and private override preserved.')
}
