import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'

export async function proveGrants({page,root,resource,directory,read,post,current,submit,observe,remember,writer,v1,note,before,
    other,newBuilder,restartRunner,docker,screen,open}) {
  const button = name => page.getByRole('button',{name,exact:true})
  const combo = name => page.getByRole('combobox',{name,exact:true})
  const binding = app => app.connections[0].binding
  const database = binding(writer).database
  const server = resource.members[0].launch
  const request = async (path,body) => {
    const response = await post('/applications'+path,body)
    assert.ok(response.ok(),path+' '+response.status())
    return response.json()
  }
  const remove = async id => {await request('/'+id+'/remove',{}); await observe(id,'Removed')}
  const notes = async (run,text,expected=200)=>{
    const origin='http://127.0.0.1:'+run.hostPort
    const response=await fetch(origin+'/notes',text ? {method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({text})} : {})
    assert.equal(response.status,expected)
    if (expected===200) return (await response.json()).rows.map(n=>n.text)
  }
  const save = async (name,consumer) => {
    const definition = structuredClone(v1.definition)
    definition.name=name
    definition.services[0].name=consumer
    definition.connections[0].consumer=consumer
    definition.services[0].command=['node','server.mjs','--called-by-packboat']
    definition.services[0].settings.push({name:'SESSION_KEY',secret:true,value:null,password:'session'},{name:'SESSION_KEY_AGAIN',secret:true,value:null,password:'session'})
    // The same names as with the prefix, but written out one by one.
    Object.assign(definition.connections[0].binding,{prefix:'',into:{host:'MONGO_HOST',name:'MONGO_DATABASE',user:'MONGO_USER',password:'MONGO_PASSWORD'}})
    return request('/definitions',{definition})
  }
  const reports = await save('Reporting','report-web')
  const customer = await save('Customer Portal','customer-web')
  const newer = await request('/definitions',{definition:reports.definition,parent:reports.reference})
  const path = saved => '/definitions/'+saved.reference.id+'/'+saved.reference.version
  const inputs = (grantId,consumer='report-web') => ({secrets:[],storage:[],resources:[{requirement:'documents',service:'shared',
    existingId:server.id,readOnly:grantId ? [{consumer,grantId}] : []}]})
  const refused = async (saved,assignment) => assert.equal((await post('/applications'+path(saved)+'/review',assignment)).status(),400)
  const apply = async plan => {
    remember(plan.application)
    const result = await request('',{ticket:plan.ticket})
    return (await observe(result.application.id,'Ready')).receipt.application
  }
  const issue = {writer:writer.id,revision:writer.revision,allocation:binding(writer).allocation.id,
    version:reports.reference,consumer:'report-web',requirement:'documents'}
  const as = (user,action,data) => user.context.request.post(root+'/applications/grants'+action,{data,headers:{'X-CSRF':user.csrfToken}})
  const builder = await newBuilder()
  assert.equal((await as(builder,'',issue)).status(),403)
  assert.equal((await as(other,'',issue)).status(),404)
  assert.equal((await other.context.request.get(root+'/applications/grants')).status(),404)
  assert.equal((await post('/applications/grants?target=kubernetes',issue)).status(),404)
  assert.equal((await post('/applications/grants',{...issue,revision:randomUUID()})).status(),409)
  await refused(reports,inputs(randomUUID()))
  const privatePlan = await request(path(customer)+'/review',inputs())
  const portal = await apply(privatePlan)
  const portalRun = await current('customer-web')
  const starts = run => JSON.parse(docker('container','inspect','--format','{{json .Config}}',run.containerId))
  assert.deepEqual(starts(portalRun).Cmd,['node','server.mjs','--called-by-packboat'])
  assert.deepEqual(starts(portalRun).Entrypoint,['docker-entrypoint.sh'])
  const made = run => ['SESSION_KEY','SESSION_KEY_AGAIN'].map(name=>starts(run).Env.find(row=>row.startsWith(name+'=')).split('=')[1])
  const [password,again] = made(portalRun)
  assert.match(password,/^[0-9a-f]{48}$/)
  assert.equal(again,password)
  assert.notEqual(binding(portal).allocation.id,issue.allocation)
  assert.deepEqual(await notes(portalRun,'private'),['private'])
  assert.deepEqual(await notes(before),[note])
  console.log('Private default and workspace, role, environment and source approval checks passed')
  await open('resources')
  await button('Grant read-only access').press('Enter')
  await combo('Database to share').selectOption(issue.allocation)
  await combo('Allow read-only access for').selectOption([reports.reference.id,'1','report-web','documents'].join('/'))
  await button('Confirm grant').waitFor()
  await screen('grant-review')
  const grant = await submit('Confirm grant','/grants')
  assert.equal(grant.state,'Active')
  assert.equal(grant.environment,'local')
  assert.equal(grant.target,'local-docker')
  await refused(reports,{...inputs(grant.id),environmentId:randomUUID()})
  assert.equal((await post('/applications'+path(reports)+'/review?environment=production',inputs(grant.id))).status(),400)
  await page.getByText('Available for this version, including redeployments.').waitFor()
  await refused(newer,inputs(grant.id))
  await refused(customer,inputs(grant.id,'customer-web'))
  await refused(reports,inputs(grant.id,'another'))
  assert.equal((await post('/applications/grants',issue)).status(),409)
  const stale = await request(path(reports)+'/review',inputs(grant.id))
  assert.equal((await as(builder,'/revoke',{id:grant.id,bindings:[]})).status(),403)
  await request('/grants/revoke',{id:grant.id,bindings:[]})
  assert.equal((await post('/applications',{ticket:stale.ticket})).status(),409)
  await refused(reports,inputs(grant.id))
  const active = await request('/grants',issue)
  await restartRunner()
  console.log('Grant bound to one version. A revoked review could not create a service.')
  await open('applications','deploy-'+reports.reference.id+'-1')
  await combo('Database server').selectOption({label:'shared'})
  const allocation = combo('Database access for report-web')
  assert.equal(await allocation.inputValue(),'')
  await allocation.selectOption(active.id)
  const plan = await submit('Review deployment',path(reports)+'/review')
  await page.getByText(/Existing database · read only/).waitFor()
  await screen('reader-review')
  await page.setViewportSize({width:390,height:844})
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
  await screen('reader-mobile')
  await page.setViewportSize({width:1280,height:800})
  remember(plan.application)
  await submit('Deploy application','')
  const reader = (await observe(plan.application.id,'Ready')).receipt.application
  const reportRun = await current('report-web')
  assert.equal(binding(reader).allocation.id,issue.allocation)
  assert.notEqual(binding(reader).username,binding(writer).username)
  assert.equal(binding(reader).grantId,active.id)
  assert.deepEqual(await notes(reportRun),[note])
  assert.notEqual(made(reportRun)[0],password)
  await notes(reportRun,'write must fail',503)
  assert.deepEqual(await notes(before),[note])
  assert.deepEqual(await notes(portalRun),['private'])
  // Check authorization with the credentials already delivered to each application.
  const check = (run,name) => JSON.parse(docker('exec',run.containerId,'node','--input-type=module','-e',`
    import {MongoClient} from 'mongodb'
    const e=process.env, c=new MongoClient('mongodb://'+e.MONGO_HOST,{auth:{username:e.MONGO_USER,password:e.MONGO_PASSWORD},authSource:'admin'})
    const rows=c.db(${JSON.stringify(name)}).collection('notes')
    const result={}
    try {result.read=await rows.countDocuments({})} catch(err){result.denied=err.code}
    if (!result.denied) {
      result.roles=(await c.db('admin').command({connectionStatus:1})).authInfo.authenticatedUserRoles
      try {await rows.insertOne({text:'unexpected'})} catch(err){result.write=err.code}
    }
    await c.close()
    console.log(JSON.stringify(result))
  `))
  assert.deepEqual(check(reportRun,database),{read:1,roles:[{role:'read',db:database}],write:13})
  assert.deepEqual(check(portalRun,database),{denied:13})
  assert.deepEqual(check(reportRun,binding(portal).database),{denied:13})
  assert.equal((await post('/applications/'+reader.id+'/binding/review',{revision:reader.revision,consumer:'report-web',scope:'other'})).status(),400)
  assert.equal((await post('/applications/grants/revoke',{id:active.id,bindings:[]})).status(),409)
  await open('resources')
  await page.getByText('In use by report-web').waitFor()
  await screen('shared-readers')
  await page.setViewportSize({width:390,height:844})
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
  await screen('shared-readers-mobile')
  await page.setViewportSize({width:1280,height:800})
  await button('Revoke access').click()
  const revoked=await submit('Confirm revocation','/grants/revoke')
  assert.equal(revoked.state,'Revoked')
  await observe(reader.id,'Degraded')
  await notes(reportRun,null,503)
  assert.deepEqual(check(reportRun,database),{denied:18})
  assert.deepEqual(await notes(before),[note])
  await remove(reader.id)
  console.log('Read-only access, actual write denial, cross-database isolation and live revocation passed')
  const reusable=await request('/grants',issue)
  const deploy = async () => apply(await request(path(reports)+'/review',inputs(reusable.id)))
  const one=await deploy()
  assert.deepEqual(await notes(await current('report-web')),[note])
  await remove(one.id)
  assert.equal((await current('notes-web')).containerId,before.containerId)
  assert.deepEqual(await notes(before,'still writing'),['still writing',note])
  const two=await deploy()
  assert.notEqual(binding(one).username,binding(two).username)
  await remove(writer.id)
  assert.deepEqual(await notes(await current('report-web')),['still writing',note])
  assert.equal((await current('customer-web')).containerId,portalRun.containerId)
  assert.deepEqual(await notes(portalRun),['private'])
  assert.equal((await post('/applications/'+resource.id+'/remove')).status(),409)
  await remove(two.id)
  await remove(portal.id)
  assert.equal((await post('/applications/'+resource.id+'/remove')).status(),409)
  await restartRunner()
  assert.equal((await post('/applications/'+resource.id+'/remove')).status(),409)
  // The same password after a removal and a restart, because a program can have kept it in its files.
  const returned = await apply(await request(path(customer)+'/review',inputs()))
  assert.deepEqual(made(await current('customer-web')),[password,password])
  await remove(returned.id)
  await request('/grants/revoke',{id:reusable.id,bindings:[]})
  const shared=await current('shared')
  const retained=JSON.parse(docker('exec',shared.containerId,'mongosh','--quiet','--norc','--eval',`
    const a=db.getSiblingDB('admin');a.auth(process.env.MONGO_INITDB_ROOT_USERNAME,process.env.MONGO_INITDB_ROOT_PASSWORD)
    print(JSON.stringify({users:a.getUsers().users.filter(u=>u.user.startsWith('pb_')).length,rows:db.getSiblingDB(${JSON.stringify(database)}).notes.countDocuments({})}))
  `))
  assert.deepEqual(retained,{users:0,rows:2})
  assert.deepEqual(await read('/applications'+path(reports)),reports)
  await writeFile(resolve(directory,'grant-proof.json'),JSON.stringify({
    approved:reports.reference,refused:newer.reference,workspaceResource:server.id,allocation:issue.allocation,
    reader:binding(reader).allocation.id,independent:binding(portal).allocation.id,readerRole:'read',writeDenied:13,
    otherDatabaseDenied:13,revokedLoginDenied:18,staleApplyRejected:true,redeployed:true,bothRemovalOrders:true,
    digest:reader.members.at(-1).launch.source.digest,retained
  },null,2)+'\n')
  console.log('Redeployment and both removal orders passed. Last unbind retained two records and zero scoped users.')
}
