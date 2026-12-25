import assert from 'node:assert/strict'
import {randomBytes} from 'node:crypto'
import {readFile,readdir,writeFile,rename} from 'node:fs/promises'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

export async function proveSecrets(ctx) {
  const {root,page,field,link,screen,submit,directory,first,docker,read,request,post,newBuilder,
    staging,production,stage,prod,suffix,observe,open,check,restartRunner,other}=ctx
  const destination=suffix(staging)
  const route=action=>'/secrets'+action+destination
  const material=[24,24,24,21,22,23,24].map(n=>randomBytes(n).toString('hex'))
  const [v1,v2,isolated,bad,failed,interrupted,valid]=material
  const redacted=result=>{
    const text=typeof result==='string'?result:JSON.stringify(result)
    assert.ok(!material.some(secret=>text.includes(secret)),'Expected secret-free data')
    return result
  }
  const library=async()=>redacted(await read('/applications'+route('')))
  const manage=async cmd=>redacted(await request(route(''),{revision:(await library()).revision,...cmd}))
  const show=async()=>{await open(stage.deployment);await link('Shared secrets').press('Enter')}
  const picker=name=>page.getByRole('combobox',{name,exact:true})
  const settle=async (op,status='Applied')=>{
    for(let i=0;i<130;i++){
      const lib=await library()
      if(lib.outcome?.operation===op.operation && lib.outcome.status!=='Applying'){
        assert.equal(lib.outcome.status,status)
        return lib
      }
      await delay(400)
    }
    throw Error('Timed out waiting for credential change')
  }
  const service=async (name,id)=>{
    const def={...first.definition.services[1],name:id,restart:'always',settings:[{name:'SERVICE_TOKEN',secret:true,value:null}]}
    const result=await request('/definitions',{definition:{name,resources:[],connections:[],services:[def]}})
    return {name,id,version:result.reference,saved:result,recipient:{definition:result.reference,service:id,variable:'SERVICE_TOKEN'}}
  }
  const a=await service('Directory','directory-api'),b=await service('Reporting','reporting-api')
  const c=await service('Customer Portal','customer-api'),d=await service('Archive','archive-api')
  const versionPath=row=>'/definitions/'+row.version.id+'/'+row.version.version
  const credentials=(row,grant,pin,value)=>({secrets:[{service:row.id,name:'SERVICE_TOKEN',value,grant,pin}],storage:[],resources:[]})
  const prepare=async (row,grant,pin,value)=>redacted(await request(versionPath(row)+'/review'+destination,credentials(row,grant,pin,value)))
  const deploy=async(row,review)=>{
    const receipt=redacted(await request(destination,{ticket:review.ticket}))
    row.deployment=receipt.application.id
    await observe(staging,row.deployment)
  }
  const inspect=async (row,accept,deny)=>{
    const obs=redacted(await observe(staging,row.deployment))
    const app=obs.receipt.application
    const launch=app.members[0].launch
    const id=docker('ps','-q','--no-trunc','--filter','label=io.packboat.launch='+launch.id)
    assert.equal(id.length,64)
    const verify=async value=>(await fetch('http://127.0.0.1:'+obs.ports[0]+'/authorized',{headers:{authorization:'Bearer '+value}})).status
    assert.equal(await verify(accept),204)
    assert.equal(await verify(deny),403)
    assert.deepEqual(redacted(await read('/applications'+versionPath(row))),row.saved)
    return {container:id,digest:launch.source.digest,version:app.secretLinks?.[0]?.version ?? null}
  }
  const remove=async row=>{
    await request('/'+row.deployment+'/remove'+destination,{})
    await observe(staging,row.deployment,'Removed')
  }
  const builder=await newBuilder()
  const byBuilder=async(path,data)=>builder.context.request.post(root+'/applications'+path,{data,headers:{'X-CSRF':builder.csrfToken}})
  assert.equal((await other.context.request.get(root+'/applications'+route(''))).status(),404)
  assert.equal((await builder.context.request.get(root+'/applications'+route(''))).status(),403)
  assert.equal((await byBuilder(route(''),{revision:0,action:'Create',name:'NO_ACCESS',value:bad})).status(),403)
  await show()
  await field('Secret name').fill('TEAM_KEY')
  await field('New secret value').fill(v1)
  const created=redacted(await submit('Create secret',route('')))
  const source=created.id
  await picker('Saved secret input').selectOption({label:'Directory · v1 / directory-api · SERVICE_TOKEN'})
  const assigned=redacted(await submit('Grant access',route('')))
  const ga=assigned.grants[0].id
  const grant=async row=>(await manage({action:'Grant',source,recipient:row.recipient})).grants.at(-1).id
  const gb=await grant(b),gd=await grant(d)
  const another=await request('/definitions',{parent:a.version,definition:a.saved.definition})
  for(const [row,env,gr] of [[a,production,ga],[{...a,version:another.reference},staging,ga],[b,staging,ga]]) {
    assert.equal((await post('/applications'+versionPath(row)+'/review'+suffix(env),credentials(row,gr))).status(),400)
  }
  const available=await builder.context.request.get(root+'/applications/secrets/available/'+a.version.id+'/1'+destination)
  assert.equal(available.status(),200)
  assert.equal(redacted(await available.json())[0].id,ga)
  await open('version-'+a.version.id+'-1')
  await picker('Environment').selectOption(staging.id)
  await page.getByRole('button',{name:'directory-api · SERVICE_TOKEN',exact:true}).click()
  await picker('Secret source for SERVICE_TOKEN').selectOption({label:'Follow TEAM_KEY · v1'})
  const plan=redacted(await submit('Review deployment',versionPath(a)+'/review'+destination))
  assert.equal(plan.application.secretLinks[0].version,1)
  await page.getByText('SERVICE_TOKEN · Follow · TEAM_KEY v1',{exact:true}).waitFor()
  const receipt=redacted(await submit('Deploy application',destination))
  a.deployment=receipt.application.id
  await observe(staging,a.deployment)
  const bReview=await byBuilder(versionPath(b)+'/review'+destination,credentials(b,gb))
  assert.equal(bReview.status(),200)
  const bReceipt=await byBuilder(destination,{ticket:redacted(await bReview.json()).ticket})
  assert.equal(bReceipt.status(),202)
  b.deployment=redacted(await bReceipt.json()).application.id
  await observe(staging,b.deployment)
  await deploy(c,await prepare(c,undefined,undefined,isolated))
  await deploy(d,await prepare(d,gd,1))
  const state=async (active,previous)=>({
    directory:await inspect(a,active,previous),reporting:await inspect(b,active,previous),
    customer:await inspect(c,isolated,active),archive:await inspect(d,v1,v2)})
  const before=await state(v1,v2)
  await restartRunner()
  assert.deepEqual(await state(v1,v2),before)
  console.log('Exact saved grant, signed-in owner and deployment manager, version refusal and environment isolation passed.')
  const stageRevision=value=>manage({action:'Stage',source,value})
  const review=async()=>redacted(await request(route('/review'),{revision:(await library()).revision,source}))
  const apply=async p=>redacted(await request(route('/apply'),{ticket:p.ticket}))
  await stageRevision(bad)
  await settle(await apply(await review()),'Restored')
  assert.deepEqual(await state(v1,v2),before)
  await manage({action:'Retire',source,version:2})
  await show()
  await field('New secret value').fill(v2)
  await submit('Stage revision',route(''))
  const stale=await review()
  const temp=await grant(c)
  await manage({action:'Revoke',source,grant:temp})
  assert.equal((await post('/applications'+route('/apply'),{ticket:stale.ticket})).status(),409)
  await page.reload()
  const rotation=redacted(await submit('Review rotation',route('/review')))
  assert.equal(rotation.impact.filter(r=>r.mode==='Follow').length,2)
  assert.equal(rotation.impact.filter(r=>r.mode==='Pin').length,1)
  assert.deepEqual(await state(v1,v2),before)
  await screen('secrets-review')
  await page.setViewportSize({width:390,height:844})
  await screen('secrets-mobile')
  await page.setViewportSize({width:1440,height:960})
  const release=await submit('Apply rotation',route('/apply'))
  const applied=await settle(release)
  assert.equal(applied.sources[0].current,3)
  const after=await state(v2,v1)
  for(const role of ['directory','reporting']){
    assert.notEqual(before[role].container,after[role].container)
    assert.equal(before[role].digest,after[role].digest)
    assert.equal(after[role].version,3)
  }
  assert.deepEqual(before.customer,after.customer)
  assert.deepEqual(before.archive,after.archive)
  assert.equal((await post('/applications'+route(''),{action:'Retire',revision:applied.revision,source,version:1})).status(),409)
  assert.deepEqual(await check(production,prod.deployment),prod)
  console.log('Failed authentication recovered. Two followers accept only the new credential, pin and unrelated service unchanged.')
  await remove(d)
  await manage({action:'Retire',source,version:1})
  assert.equal((await post('/applications'+versionPath(d)+'/review'+destination,credentials(d,gd,1))).status(),400)
  await remove(a)
  const denied=await prepare(a,ga)
  await manage({action:'Revoke',source,grant:ga})
  assert.equal((await post('/applications'+destination,{ticket:denied.ticket})).status(),409)
  assert.equal((await post('/applications'+versionPath(a)+'/review'+destination,credentials(a,ga))).status(),400)
  const secretFolder=resolve(directory,'artifacts',ctx.org.replaceAll('-',''),'0'.repeat(32),'environments',staging.id.replaceAll('-',''),'protected')
  const protectedFile=resolve(secretFolder,applied.sources[0].versions[2].reference.replaceAll('-',''))
  const missing=await prepare(d,gd)
  await rename(protectedFile,protectedFile+'.held')
  try {assert.equal((await post('/applications'+destination,{ticket:missing.ticket})).status(),409)}
  finally {await rename(protectedFile+'.held',protectedFile)}
  await deploy(d,await prepare(d,gd,3))
  assert.equal((await inspect(d,v2,v1)).version,3)
  await restartRunner()
  await inspect(b,v2,v1)
  const follower=await inspect(b,v2,v1),pinned=await inspect(d,v2,v1)
  const priorTicket=await prepare(a,await grant(a))
  const policy=id=>docker('inspect','--format','{{.HostConfig.RestartPolicy.Name}}',id)
  const running=id=>docker('inspect','--format','{{.State.Running}}',id)==='true'
  const started=id=>docker('inspect','--format','{{.State.StartedAt}}',id)
  assert.equal(policy(follower.container),'unless-stopped')
  const originalStart=started(pinned.container)
  await stageRevision(failed)
  const preIncident=await review()
  const incident={action:'ReportRevocation',source,version:3,revision:(await library()).revision}
  assert.equal((await byBuilder(route(''),incident)).status(),403)
  await show()
  await page.getByText('Report revocation at issuer',{exact:true}).press('Enter')
  await ctx.button('Report v3 revoked').press('Enter')
  await ctx.button('Cancel').press('Enter')
  assert.equal((await library()).revision,incident.revision)
  await ctx.button('Report v3 revoked').press('Enter')
  const marked=redacted(await submit('Confirm report v3 revoked',route('')))
  assert.ok(marked.versions[2].issuerRevoked && !marked.versions[2].restartPending)
  await page.getByText('Replacement required',{exact:true}).waitFor()
  await screen('issuer-revoked')
  for(const row of [follower,pinned]){
    assert.ok(running(row.container))
    assert.equal(policy(row.container),'no')
  }
  assert.equal(started(pinned.container),originalStart)
  assert.equal((await post('/applications'+destination,{ticket:priorTicket.ticket})).status(),409)
  assert.equal((await post('/applications'+route('/apply'),{ticket:preIncident.ticket})).status(),409)
  for(const [row,g,pin] of [[b,gb,undefined],[d,gd,3]]) {
    assert.equal((await post('/applications'+versionPath(row)+'/review'+destination,credentials(row,g,pin))).status(),400)
    const observed=await observe(staging,row.deployment,'Degraded')
    assert.match(observed.receipt.error,/revoked at issuer/)
  }
  await open(b.deployment)
  await page.getByRole('alert').filter({hasText:'revoked at issuer'}).waitFor()
  assert.equal(await page.getByText('HTTP readiness failed',{exact:true}).count(),0)
  await restartRunner()
  const deniedPlan=await review()
  assert.equal(deniedPlan.impact.filter(r=>r.forwardOnly).length,2)
  assert.ok(deniedPlan.impact.some(r=>r.mode==='Pin' && r.before===3 && r.after===4))
  await settle(await apply(deniedPlan),'Replacement required')
  assert.ok(!running(pinned.container) && running(follower.container))
  assert.equal(started(pinned.container),originalStart)
  await manage({action:'Retire',source,version:4})
  console.log('Revocation kept existing containers running, disabled restart and blocked stale delivery. Failed replacement did not restore the revoked pin.')
  await stageRevision(interrupted)
  const paused=await apply(await review())
  const journal=resolve(secretFolder,'..','settings.json.pending')
  const steps=redacted(JSON.parse(await readFile(journal,'utf8'))).steps
  const candidate=steps[0].candidate.launch.id
  for(let i=0;i<100 && !docker('ps','-q','--filter','label=io.packboat.launch='+candidate);i++)await delay(150)
  assert.ok(docker('ps','-q','--filter','label=io.packboat.launch='+candidate))
  await restartRunner()
  const recovery=await settle(paused,'Recovery')
  assert.ok(recovery.outcome.forwardOnly)
  const previousReview=redacted(await request('/settings/review-recovery'+destination,{}))
  await manage({action:'ReportRevocation',source,version:5})
  assert.equal((await post('/applications/settings/recover'+destination,{ticket:previousReview.ticket})).status(),409)
  await show()
  await ctx.button('Review recovery').press('Enter')
  await ctx.button('Finish cleanup').waitFor()
  await screen('issuer-cleanup')
  const cleanup=await submit('Finish cleanup','/settings/recover'+destination)
  await settle(cleanup,'Replacement required')
  assert.ok(!running(pinned.container) && running(follower.container))
  assert.equal(started(pinned.container),originalStart)
  assert.equal(docker('ps','-aq','--filter','label=io.packboat.launch='+candidate),'')
  await stageRevision(valid)
  await show()
  const forward=redacted(await submit('Review rotation',route('/review')))
  assert.ok(forward.impact.every(r=>r.forwardOnly && r.after===6))
  await ctx.button('Apply replacement').focus()
  await screen('issuer-review')
  await page.setViewportSize({width:390,height:844})
  await screen('issuer-mobile')
  await page.setViewportSize({width:1440,height:960})
  const recovered=await settle(await submit('Apply replacement',route('/apply')))
  assert.equal(recovered.sources[0].current,6)
  assert.ok(recovered.uses.some(u=>u.link.grant===gd && u.link.pinned && u.link.version===6))
  const changed=await inspect(b,valid,v2),repinned=await inspect(d,valid,v2)
  for(const [prev,next] of [[follower,changed],[pinned,repinned]]) {
    assert.equal(next.digest,prev.digest)
    assert.notEqual(next.container,prev.container)
    assert.equal(next.version,6)
    assert.equal(policy(next.container),'unless-stopped')
  }
  assert.deepEqual(await inspect(c,isolated,valid),after.customer)
  assert.deepEqual(await check(production,prod.deployment),prod)
  await restartRunner()
  assert.deepEqual(await inspect(d,valid,v2),repinned)
  assert.equal((await post('/applications'+versionPath(d)+'/review'+destination,credentials(d,gd,3))).status(),400)
  await writeFile(resolve(directory,'forward-recovery.json'),JSON.stringify(redacted({
    follower,pinned,changed,repinned,deniedOldDelivery:true,automaticRestartDisabled:true,
    previousStartUnchanged:true,failedAttempt:'Replacement required',interruptedCleanup:true,
    approvedPinPreserved:true,realAuthentication:true,unrelatedPreserved:true
  }),null,2)+'\n')
  console.log('Interrupted recovery left the revoked service stopped. A reviewed replacement restored authentication and preserved the pin, images and unrelated consumer.')
  for(const row of [b,c,d])await remove(row)
  for(const file of ['Portal.log','Runner.log','Worker.log'])redacted(await readFile(resolve(directory,file),'utf8'))
  const files=await readdir(resolve(secretFolder,'..'),{recursive:true})
  for(const file of files.filter(f=>f.endsWith('.json')||f.startsWith('protected/')))
    redacted(await readFile(resolve(secretFolder,'..',file),'utf8'))
  await writeFile(resolve(directory,'protected-secrets.json'),JSON.stringify(redacted({
    before,after,oldAndNewAuthenticationChecked:true,staleApprovalDenied:true,revocationDenied:true,
    pendingFailureRestored:true,retirementBlockedWhilePinned:true,missingReferenceDenied:true,redeployed:true,redaction:true
  }),null,2)+'\n')
  console.log('Retirement, revocation, missing material, healthy redeployment and redacted logs, journals and references passed.')
}
