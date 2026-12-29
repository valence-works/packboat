import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'

// Compose a setting without a default and fill it in for two environments. No runner is needed.
export async function proveValues({page,owner,other,org,portalUrl,root,post,image,screen}) {
  const field=name=>page.getByLabel(name,{exact:true})
  const button=name=>page.getByRole('button',{name,exact:true})
  const view=id=>page.goto(portalUrl+'/?view=applications&organization='+org+'&application='+id)
  const environment=async name=>{
    const response=await owner.context.request.put(portalUrl+'/api/orgs/'+org+'/system/environments/'+randomUUID(),
      {data:{name,expectedRevision:0},headers:{'X-CSRF':owner.csrfToken}})
    assert.ok(response.ok(),await response.text())
    return response.json()
  }
  const response=await post('/applications/definitions',{definition:{name:'Shop',resources:[],connections:[],services:[
    {name:'api',image,port:8080,path:'/',settings:[{name:'CURRENCY',secret:false,value:'EUR'},{name:'API_KEY',secret:true,value:null}],restart:'never'}]}})
  assert.equal(response.status(),200,await response.text())
  const {id}=(await response.json()).reference
  const path='/applications/definitions/'+id+'/settings'
  await view('values-'+id)
  await page.getByText('No environments yet',{exact:true}).waitFor()
  const production=await environment('Production'),staging=await environment('Staging')

  await view('version-'+id+'-1')
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  await page.locator('.pc-node',{hasText:'api'}).click()
  await button('+ Add variable').click()
  await field('Variable name 3').fill('MERCHANT')
  await field('Set per environment').nth(1).check()
  assert.equal(await field('Variable value 3').count(),0)
  await button('+ Add variable').click()
  await field('Variable name 4').fill('SITE_URL')
  const receiver=page.getByLabel('Setting that gets the public address')
  assert.deepEqual(await receiver.locator('option').allInnerTexts(),['None','CURRENCY','MERCHANT','SITE_URL'])
  // A value for each environment and one from Packboat exclude each other.
  await receiver.selectOption({label:'SITE_URL'})
  await field('Set per environment').nth(2).check()
  assert.equal(await receiver.locator('option:checked').innerText(),'None')
  await receiver.selectOption({label:'SITE_URL'})
  assert.ok(!await field('Set per environment').nth(2).isChecked())
  assert.equal(await field('Variable value 4').getAttribute('placeholder'),'Public address in Azure')
  await screen('per-environment')
  await button('Save new version').click()
  await page.getByText('Saved version 2',{exact:true}).waitFor()
  await page.reload()
  await page.getByText('Saved version 2',{exact:true}).waitFor()
  await page.locator('.pc-node',{hasText:'api'}).click()
  assert.ok(await field('Set per environment').nth(1).isChecked())
  assert.equal(await receiver.locator('option:checked').innerText(),'SITE_URL')

  await page.getByRole('link',{name:'Environment values',exact:true}).press('Enter')
  const table=page.getByRole('region',{name:'Values by environment'})
  await table.waitFor()
  assert.equal(await table.getByText('1 value needed',{exact:true}).count(),2)
  await table.getByText('Secret · Supply it when you deploy',{exact:true}).waitFor()
  await table.getByText('Public address in Azure',{exact:true}).waitFor()
  await field('Staging · api · MERCHANT').fill('test-4471')
  await field('Production · api · CURRENCY').fill('USD')
  await button('Save Staging').press('Enter')
  await page.getByText('Staging values v1 saved. Deploy to apply them.',{exact:true}).waitFor()
  // Saving one environment keeps unsaved work in another.
  assert.equal(await field('Production · api · CURRENCY').inputValue(),'USD')
  await page.getByRole('link',{name:'Environment values',exact:true}).click()
  assert.equal(await page.getByRole('alertdialog').count(),0)
  await page.getByRole('link',{name:'Design',exact:true}).click()
  await page.getByRole('alertdialog').getByRole('button',{name:'Keep editing'}).click()
  assert.equal(await field('Production · api · CURRENCY').inputValue(),'USD')
  await screen('values')

  const save=(e,previous,values,scales)=>post(path+'/'+e.id,{previous,values,scales})
  const value=(name,value)=>({service:'api',name,value})
  assert.equal((await save(production,0,[value('MERCHAND','typo')])).status(),400)
  assert.equal((await save(production,0,[value('API_KEY','leak')])).status(),400)
  const scale=(copies,cpu,memory)=>[{service:'api',copies,size:cpu ? {cpu,memory} : null}]
  for(const wrong of [scale(0),scale(31),scale(2,1,4),scale(2.5),[{service:'web',copies:2}]])
    assert.equal((await save(production,0,[],wrong)).status(),400,JSON.stringify(wrong))
  assert.equal((await save({id:randomUUID()},0,[])).status(),404)
  assert.equal((await owner.context.request.post(root+path+'/'+production.id,{data:{previous:0,values:[]}})).status(),400)
  assert.equal((await other.context.request.get(root+path)).status(),404)
  // Two people save at once: one wins, the other is asked to reload and nothing is lost silently.
  const race=await Promise.all(['a','b'].map(name=>save(production,0,[value('MERCHANT',name)])))
  assert.deepEqual(race.map(r=>r.status()).sort(),[200,409])
  await field('Production · api · MERCHANT').fill('mine')
  await button('Save Production').click()
  await page.getByRole('alert').filter({hasText:'Someone saved newer values'}).waitFor()
  assert.equal(await field('Production · api · CURRENCY').inputValue(),'USD')
  // Their other values join mine. Where both changed the same one, theirs is shown before mine replaces it.
  await button('Reload and keep my changes').click()
  await page.getByText(/^api · MERCHANT: [ab]$/).waitFor()
  assert.equal(await field('Production · api · MERCHANT').inputValue(),'mine')
  assert.equal(await field('Production · api · CURRENCY').inputValue(),'USD')
  await screen('values-overlap')
  await button('Discard changes to Production').click()
  await page.getByText('Saving Production replaces these values',{exact:false}).waitFor({state:'detached'})
  assert.match(await field('Production · api · MERCHANT').inputValue(),/^[ab]$/)
  assert.equal(await field('Staging · api · MERCHANT').inputValue(),'test-4471')
  // Clearing a field returns to the default, or to "needed" without one.
  await field('Production · api · MERCHANT').fill('')
  await table.getByText('1 value needed',{exact:true}).waitFor()
  await field('Production · api · MERCHANT').fill('live-9002')
  // Copies and size belong to the environment too, and share its version.
  await field('Production · api · copies').selectOption('3')
  await field('Production · api · size').selectOption({label:'1 core · 2 GB'})
  await button('Save Production').click()
  await page.getByText('Production values v2 saved. Deploy to apply them.',{exact:true}).waitFor()
  const {environments}=await (await page.request.get(root+path)).json()
  assert.deepEqual(environments.map(e=>[e.name,e.version,e.values.map(v=>v.value)]),
    [['Production',2,['live-9002']],['Staging',1,['test-4471']]])
  assert.deepEqual(environments.map(e=>e.scales),[[{service:'api',copies:3,size:{cpu:1,memory:2}}],[]])
  await screen('copies')
  // The same column as a file. It belongs to one environment and fills in the fields without saving them.
  await button('Edit Production as a file').press('Enter')
  const file=field('File for Production').and(page.locator('textarea'))
  assert.equal(await file.inputValue(),`packboat: 1
app: Shop
environment: Production
services:
  api:
    copies: 3
    size: {cpu: 1, memory: 2Gi}
    settings:
      MERCHANT: live-9002
`)
  assert.ok(await field('Production · api · MERCHANT').isDisabled())
  const text=await file.inputValue()
  await file.fill(text.replace('environment: Production','environment: Staging'))
  await button('Apply to Production').click()
  await page.getByRole('alert').getByText('Line 3: This file is for Staging, not for Production.',{exact:true}).waitFor()
  await file.fill(text.replace('copies: 3','copies: 4').replace('MERCHANT: live-9002','MERCHANT: 0042\n      CURRENCY: ""'))
  await screen('values-file')
  await button('Apply to Production').click()
  await file.waitFor({state:'detached'})
  assert.equal(await field('Production · api · MERCHANT').inputValue(),'0042')
  assert.equal(await field('Production · api · CURRENCY').getAttribute('placeholder'),'Empty text')
  assert.equal(await field('Production · api · copies').inputValue(),'4')
  assert.equal((await (await page.request.get(root+path)).json()).environments[0].version,2,'Applying a file must not save it')
  assert.equal((await other.context.request.post(root+path+'/'+production.id+'/file/read',{data:{text},headers:{'X-CSRF':other.csrfToken}})).status(),404)
  await button('Discard changes to Production').click()
  // A value whose name the newest version dropped stays until someone removes it.
  const saved=await (await page.request.get(root+'/applications/definitions/'+id+'/2')).json()
  saved.definition.services[0].settings=saved.definition.services[0].settings.filter(s=>s.name!=='MERCHANT')
  assert.equal((await post('/applications/definitions',{definition:saved.definition,parent:saved.reference})).status(),200)
  await page.reload()
  await button('Remove MERCHANT from Staging').click()
  await page.getByRole('link',{name:'Operate',exact:true}).click()
  await page.getByRole('alertdialog').waitFor()
  await button('Discard changes to Staging').click()
  await page.getByRole('alertdialog').waitFor({state:'detached'})
  assert.equal(await page.evaluate(()=>document.activeElement?.textContent),'Operate')
  await button('Remove MERCHANT from Staging').click()
  await button('Save Staging').click()
  await page.getByText('Staging values v2 saved. Deploy to apply them.',{exact:true}).waitFor()
  await field('Production · api · CURRENCY').fill('GBP')
  await button('Save Production').click()
  await page.getByText('Production values v3 saved. Deploy to apply them.',{exact:true}).waitFor()
  const kept=(await (await page.request.get(root+path)).json()).environments
  assert.deepEqual(kept.map(e=>e.values.map(v=>v.name+'='+v.value)),[['MERCHANT=live-9002','CURRENCY=GBP'],[]])
  assert.equal(kept[0].scales[0].copies,3,'Saving a value must keep the copies')
  // Reloading one column can bring a version that dropped a setting with unsaved work in another.
  await field('Staging · api · CURRENCY').fill('SEK')
  const third=await (await page.request.get(root+'/applications/definitions/'+id+'/3')).json()
  third.definition.services[0].settings=[]
  assert.equal((await post('/applications/definitions',{definition:third.definition,parent:third.reference})).status(),200)
  assert.equal((await save(production,3,kept[0].values)).status(),200)
  await field('Production · api · CURRENCY').fill('CHF')
  await button('Save Production').click()
  await button('Discard and reload Production').click()
  const lost=page.getByText('The newest version no longer has api · CURRENCY, so what you entered for Staging can’t be saved.')
  await lost.waitFor()
  assert.ok(await button('Save Staging').isDisabled())
  await button('Discard changes to Staging').click()
  await lost.waitFor({state:'detached'})
  let emptied=false
  // The same holds when no setting and no saved value is left to show.
  await page.route('**'+path,async route=>{
    if(route.request().method()!=='GET') return route.continue()
    const response=await route.fetch(),body=await response.json()
    await route.fulfill({response,json:{...body,environments:body.environments.map(e=>({...e,values:[]})),definition:emptied
      ? body.definition : {...body.definition,services:[{...body.definition.services[0],settings:[{name:'CURRENCY',secret:false,value:'EUR'}]}]}}})
  })
  await page.reload()
  await field('Staging · api · CURRENCY').fill('SEK')
  await field('Production · api · CURRENCY').fill('CHF')
  await button('Save Production').click()
  emptied=true
  await button('Discard and reload Production').click()
  await lost.waitFor()
  await button('Discard changes to Staging').click()
  await page.getByText('No settings yet. Add one to a service',{exact:false}).waitFor()
  await page.unroute('**'+path)
  // Values stay reachable without any setting left, and while the local runner is unavailable.
  await page.route('**/runtime/sources',async route=>{
    const response=await route.fetch()
    await route.fulfill({response,json:{...await response.json(),enabled:true}})
  })
  await page.route('**/runtime/applications',route=>route.fulfill({status:503,json:{error:'Runner unavailable'}}))
  await page.reload()
  await button('Remove MERCHANT from Production').waitFor()
  assert.equal(await page.getByText('Their status is unknown').count(),0)
  await page.unroute('**/runtime/sources')
  await page.unroute('**/runtime/applications')
  // A save shows what the newest version needs, also when that version is newer than the screen.
  const fourth=await (await page.request.get(root+'/applications/definitions/'+id+'/4')).json()
  fourth.definition.services[0].settings=[{name:'REGION',secret:false,value:null}]
  assert.equal((await post('/applications/definitions',{definition:fourth.definition,parent:fourth.reference})).status(),200)
  await button('Remove MERCHANT from Production').click()
  await button('Save Production').click()
  await field('Production · api · REGION').waitFor()
  assert.equal(await table.getByText('1 value needed',{exact:true}).count(),2)
  // A service that starts to keep files runs one copy. The older choice stays visible until someone corrects it.
  const {reference,definition}=await (await page.request.get(root+'/applications/definitions/'+id+'/5')).json()
  definition.services[0].mount='/data'
  assert.equal((await post('/applications/definitions',{definition,parent:reference})).status(),200)
  // Saving Production brings that version. An unsaved choice for Staging can still be corrected.
  await field('Staging · api · copies').selectOption('2')
  await field('Production · api · REGION').fill('eu')
  await button('Save Production').click()
  await table.getByText('Keeps files, so it runs one copy',{exact:true}).waitFor()
  assert.equal(await table.getByText('Too many copies',{exact:true}).count(),1)
  await field('Staging · api · copies').selectOption('')
  assert.equal(await field('Production · api · copies').getAttribute('aria-invalid'),'true')
  assert.equal(await field('Staging · api · copies').count(),0)
  await field('Production · api · copies').press('Home')
  assert.equal(await field('Production · api · copies').getAttribute('aria-invalid'),'false')
  await button('Save Production').click()
  await field('Production · api · copies').waitFor({state:'detached'})
  assert.equal(await field('Production · api · size').inputValue(),'1/2')
  // A file can use a setting that someone added after this screen was opened.
  const newest=await (await page.request.get(root+'/applications/definitions/'+id+'/6')).json()
  newest.definition.services[0].settings.push({name:'LATE',secret:false,value:null})
  assert.equal((await post('/applications/definitions',{definition:newest.definition,parent:newest.reference})).status(),200)
  await button('Edit Production as a file').click()
  await file.fill((await file.inputValue()).replace('    settings:\n','    settings:\n      LATE: now\n'))
  await button('Apply to Production').click()
  await file.waitFor({state:'detached'})
  assert.equal(await field('Production · api · LATE').inputValue(),'now')
  assert.equal(await page.getByText('The newest version no longer has',{exact:false}).count(),0)
  await button('Save Production').click()
  await page.getByText(/^Production values v\d+ saved/).waitFor()
  await page.setViewportSize({width:390,height:844})
  await page.reload()
  await table.waitFor()
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  await screen('values-narrow')
  await page.goto(portalUrl+'/?view=marketplace&organization='+org+'&task=save&version='+id+'-2')
  await page.getByText('Gets the public address in Azure',{exact:true}).waitFor()
  assert.equal(await field('Ask for SITE_URL').count(),0)
  await screen('template-address')
  console.log('Values per environment: names from the application, own versions, conflicts and missing values passed')
}

// Deploy one saved version with the values of its environment.
export async function proveValueDeployment({page,first,staging,production,suffix,observe,request,post,read,get,docker,open}) {
  const {reference,definition}=await request('/definitions',{definition:{name:'Value check',resources:[],connections:[],
    services:[{...first.definition.services[1],name:'greeter',settings:[
      {name:'MESSAGE',secret:false,value:null},{name:'COLOR',secret:false,value:'blue'}]}]}})
  assert.equal(definition.services[0].settings[0].value,null)
  const settings='/definitions/'+reference.id+'/settings/'
  const review='/definitions/'+reference.id+'/1/review'
  const none={secrets:[],storage:[],resources:[]}
  const save=(previous,message)=>request(settings+staging.id,{previous,values:[{service:'greeter',name:'MESSAGE',value:message}]})
  await save(0,'hello-staging')
  for(const [destination,advice] of [['',/Choose a named environment/],[suffix(production),/Add it under Environment values/]]) {
    const refused=await post('/applications'+review+destination,none)
    assert.equal(refused.status(),400)
    const {error}=await refused.json()
    assert.match(error,/greeter · MESSAGE/)
    assert.match(error,advice)
  }
  const plan=await request(review+suffix(staging),none)
  assert.equal(plan.application.settingsVersion,1)
  assert.deepEqual(plan.settings,[{service:'greeter',name:'MESSAGE',value:'hello-staging',fromEnvironment:true},
    {service:'greeter',name:'COLOR',value:'blue',fromEnvironment:false}])
  // The review is what gets deployed, also when someone saves other values in between.
  await save(1,'saved-later')
  const {application:{id}}=await request(suffix(staging),{ticket:plan.ticket})
  const app=await observe(staging,id)
  assert.equal(app.receipt.application.settingsVersion,1)
  assert.equal((await get(app.ports[0])).message,'hello-staging')
  const {fields}=await read('/applications/settings'+suffix(staging))
  assert.equal(fields.find(f=>f.slot.application===id && f.slot.variable==='MESSAGE').default,'hello-staging')
  await open(id)
  await page.getByText('Staging values v1').waitFor()
  await request('/'+id+'/remove'+suffix(staging),{})
  await observe(staging,id,'Removed')
  const next=await request(review+suffix(staging),none)
  assert.equal(next.settings[0].value,'saved-later')
  console.log('Deployment used the reviewed Staging values and refused Production without them')
}
