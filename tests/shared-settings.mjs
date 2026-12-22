import assert from 'node:assert/strict'
import {writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

export async function proveSettings(ctx) {
  const {other,root,page,field,link,button,screen,submit,directory,first,path,docker,key,read,request,post,
    staging,production,stage,prod,suffix,observe,open,get,check,restartRunner}=ctx
  const destination=suffix(staging)
  const route=action=>'/settings'+action+destination
  const snapshot=async()=>{
    const result=await read('/applications'+route(''))
    assert.ok(!JSON.stringify(result).includes(key))
    return result
  }
  const add=async(name,service)=>{
    const saved=await request('/definitions',{definition:{name,resources:[],connections:[],
      services:[{...first.definition.services[1],name:service}]}})
    const review=await request('/definitions/'+saved.reference.id+'/1/review'+destination,{secrets:[],resources:[],storage:[]})
    const deployed=await request(destination,{ticket:review.ticket})
    await observe(staging,deployed.application.id)
    return deployed.application.id
  }
  const reporting=await add('Reporting','report-web')
  const portal=await add('Customer Portal','portal-web')
  const runtime=async(id,service)=>{
    const obs=await observe(staging,id)
    const members=obs.receipt.application.members
    const index=members.findIndex(m=>m.service===service)
    const launch=members[index].launch
    const container=docker('ps','-q','--no-trunc','--filter','label=io.packboat.launch='+launch.id)
    assert.equal(container.length,64)
    const response=await get(obs.ports[index])
    if(service==='client') assert.deepEqual(response.peers,['origin'])
    assert.equal(docker('inspect','--format','{{.Config.Image}}',container).split('@').pop(),launch.source.digest)
    return {container,message:response.message,digest:launch.source.digest}
  }
  const state=async()=>({
    relay:await runtime(stage.deployment,'client'),
    report:await runtime(reporting,'report-web'),
    portal:await runtime(portal,'portal-web')
  })
  const settle=async(operation,expected='Applied')=>{
    for(let i=0;i<140;i++) {
      const current=await snapshot()
      if(current.outcome?.operation===operation && current.outcome.status!=='Applying'){
        assert.equal(current.outcome.status,expected)
        return current
      }
      await delay(350)
    }
    throw Error('Timed out waiting for shared setting operation')
  }
  const review=edit=>request(route('/review'),edit)
  const apply=({ticket})=>request(route('/apply'),{ticket})
  const approve=async edit=>settle((await apply(await review(edit))).operation)
  const name='TEAM_MESSAGE'
  const edit=(revision,value,choices=[])=>({revision,name,value,choices,suggested:true})
  const picker=name=>page.getByRole('combobox',{name,exact:true})
  const source=service=>picker('Source for '+service+' · MESSAGE')
  const clickReview=()=>submit('Review change',route('/review'))
  const clickApply=async action=>{
    const outcome=await submit(action,route('/apply'))
    const s=await settle(outcome.operation)
    await field('Shared value').waitFor()
    return s
  }
  const before=await state()
  const original=await snapshot()
  assert.equal(original.catalog.revision,0)
  assert.ok(original.fields.every(f=>f.slot.variable==='MESSAGE'))
  assert.equal((await other.context.request.get(root+'/applications'+route(''))).status(),404)
  assert.equal((await page.request.get(root+'/applications/settings')).status(),400)
  const invalid=async slot=>assert.equal((await post('/applications'+route('/review'),edit(0,'client',[{slot,mode:'Follow'}]))).status(),400)
  await invalid({application:stage.deployment,service:'origin',variable:'API_SECRET'})
  await invalid({application:stage.deployment,service:'client',variable:'FIRST_URL'})
  await invalid({application:prod.deployment,service:'client',variable:'MESSAGE'})
  await open(stage.deployment)
  await link('Shared settings').press('Enter')
  await field('Setting name').fill(name)
  assert.equal(await picker('Environment').inputValue(),staging.id)
  await field('Shared value').fill('client')
  await page.getByRole('checkbox',{name:/Suggest this setting/}).check()
  await source('client').selectOption('Follow')
  await source('report-web').selectOption('Follow')
  await source('portal-web').selectOption('Override')
  const override=field('Override for portal-web · MESSAGE')
  await override.fill('')
  await button('Review change').press('Enter')
  await page.getByRole('alert').filter({hasText:'overrides'}).waitFor()
  await override.fill('private')
  await page.getByRole('alert').waitFor({state:'hidden'})
  await screen('settings-editor')
  const initial=await clickReview()
  assert.equal(initial.version,1)
  assert.equal(initial.impact.length,3)
  assert.deepEqual(await state(),before)
  assert.deepEqual(await snapshot(),original)
  await clickApply('Apply to affected services')
  const v1=await state()
  assert.equal(v1.portal.message,'private')
  assert.deepEqual(v1.relay,before.relay)
  assert.deepEqual(v1.report,before.report)
  await field('Shared value').fill('shared-v2')
  const plan=await clickReview()
  assert.equal(plan.version,2)
  assert.equal(plan.impact.filter(r=>r.after==='shared-v2').length,2)
  assert.equal(plan.impact.filter(r=>r.before===r.after && r.mode==='Override').length,1)
  assert.deepEqual(await state(),v1)
  await button('Apply to affected services').focus()
  await screen('settings-review')
  await page.setViewportSize({width:390,height:844})
  await screen('settings-mobile')
  await page.setViewportSize({width:1440,height:960})
  assert.equal((await post('/applications/settings/apply'+suffix(production),{ticket:plan.ticket})).status(),409)
  const second=await clickApply('Apply to affected services')
  const v2=await state()
  assert.deepEqual(v2.portal,v1.portal)
  for(const slot of ['relay','report']){
    assert.notEqual(v2[slot].container,v1[slot].container)
    assert.equal(v2[slot].digest,v1[slot].digest)
    assert.equal(v2[slot].message,'shared-v2')
  }
  assert.equal((await post('/applications'+route('/apply'),{ticket:plan.ticket})).status(),409)
  assert.deepEqual(await check(production,prod.deployment),prod)
  assert.deepEqual(await read('/applications'+path),first)
  console.log('Two live followers changed on their pinned images. Override, Production and saved v1 unchanged.')
  await source('report-web').selectOption('Pin')
  await picker('Pin revision').selectOption('1')
  await clickReview()
  await clickApply('Apply to affected services')
  const pinned=await state()
  assert.equal(pinned.report.message,'client')
  assert.deepEqual(pinned.relay,v2.relay)
  const third=await approve(edit(3,'shared-v3'))
  assert.equal(third.catalog.revision,4)
  const v3=await state()
  assert.deepEqual(v3.report,pinned.report)
  assert.equal(v3.relay.message,'shared-v3')
  await page.reload()
  const reportRow=page.locator('.pc-two.pa-review').filter({hasText:'report-web'})
  await reportRow.getByRole('button',{name:'Reset'}).press('Enter')
  const resetPlan=await clickReview()
  assert.ok(resetPlan.impact.some(i=>i.slot.service==='report-web' && i.mode==='Follow' && i.after==='shared-v3'))
  await clickApply('Apply to affected services')
  const reset=await state()
  assert.equal(reset.report.message,'shared-v3')
  assert.deepEqual(reset.relay,v3.relay)
  assert.deepEqual(reset.portal,v1.portal)
  const noop=await clickReview()
  assert.ok(!noop.ticket)
  await page.getByText('No changes to apply.').waitFor()
  await button('Back to editing').press('Enter')
  assert.deepEqual(await state(),reset)
  const stale=await review(edit(5,'stale'))
  const defaults=await approve({...edit(5,'other'),name:'ALTERNATIVE'})
  assert.equal(defaults.catalog.suggested,'ALTERNATIVE')
  assert.deepEqual(defaults.catalog.sources.find(s=>s.name===name).choices,second.catalog.sources[0].choices)
  assert.equal((await post('/applications'+route('/apply'),{ticket:stale.ticket})).status(),409)
  assert.deepEqual(await state(),reset)
  console.log('Pin, reset, no-op, changed suggestion, stale approval and invalid override passed.')
  const failure=await apply(await review(edit(6,'refuse-report')))
  const stopped=id=>docker('inspect','--format','{{.State.Running}}',id)==='false'
  for(let i=0;i<80 && !stopped(reset.report.container);i++)await delay(150)
  assert.ok(stopped(reset.relay.container) && stopped(reset.report.container))
  const restored=await settle(failure.operation,'Restored')
  assert.deepEqual(restored.catalog,defaults.catalog)
  assert.deepEqual(await state(),reset)
  const interrupted=await apply(await review(edit(6,'wait-for-restart')))
  for(let i=0;i<80 && !stopped(reset.relay.container);i++)await delay(150)
  assert.ok(stopped(reset.relay.container))
  await restartRunner()
  await settle(interrupted.operation,'Recovery')
  assert.equal((await post('/applications/'+portal+'/remove'+destination,{})).status(),409)
  await page.reload()
  await button('Recover services').waitFor()
  await screen('settings-recovery')
  const recovered=await submit('Recover services',route('/recover'))
  assert.equal(recovered.operation,interrupted.operation)
  await settle(recovered.operation,'Restored')
  assert.deepEqual(await state(),reset)
  const retry=await approve(edit(6,'after-recovery'))
  assert.equal(retry.catalog.revision,7)
  const final=await state()
  assert.equal(final.relay.message,'after-recovery')
  assert.equal(final.report.message,'after-recovery')
  assert.deepEqual(final.portal,v1.portal)
  await restartRunner()
  assert.deepEqual(await state(),final)
  assert.deepEqual((await snapshot()).catalog,retry.catalog)
  assert.deepEqual(await check(production,prod.deployment),prod)
  assert.deepEqual(await read('/applications'+path),first)
  console.log('Failed second replacement restored both original containers. Interrupted rollout recovered and retry survived restart.')
  await writeFile(resolve(directory,'shared-settings.json'),JSON.stringify({
    before,v1,review:plan.impact,v2,pinned,v3,reset,final,staleRejected:true,firstFailure:restored.outcome.status,
    interruptedRecovery:'Restored',sameProduction:true,immutableDefinition:true
  },null,2)+'\n')
  for(const id of [reporting,portal]) {
    await request('/'+id+'/remove'+destination,{})
    await observe(staging,id,'Removed')
  }
}
