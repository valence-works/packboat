import assert from 'node:assert/strict'
import {mkdir,writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {clickBeside} from './browser.mjs'
import {proveCanvas} from './canvas.mjs'

export async function proveDesign({owner,other,org,portalUrl,directory,docker,localImages,publish,withoutServer}) {
  const page=await owner.context.newPage()
  const root=portalUrl+'/api/orgs/'+org+'/runtime'
  const post=(path,data,headers={'X-CSRF':owner.csrfToken})=>page.request.post(root+path,{data,headers})
  const access=await (await page.request.get(root+'/sources')).json()
  assert.equal(access.enabled,false)
  assert.equal(access.canManage,true)
  const source=access.sources.find(s=>s.id==='local')
  assert.match(source.registry,/^127\.0\.0\.1:\d+$/)

  // Only the image configuration matters here. Nothing starts these images.
  const fixture=resolve(directory,'design')
  await mkdir(fixture)
  await writeFile(resolve(fixture,'Dockerfile'),`FROM scratch
ENV MESSAGE=image-only-value
LABEL owner=label-only-value
EXPOSE 8080
VOLUME /data
COPY Dockerfile /
`)
  for(const architecture of ['amd64','arm64']) {
    const tag=source.registry+'/'+source.namespace+'/notes:'+architecture
    localImages.push(tag)
    docker('build','--provenance=false','--platform','linux/'+architecture,'-t',tag,fixture)
    docker('push',tag)
  }
  const image=(reference,extra={})=>({sourceId:'local',repository:source.namespace+'/notes',reference,id:crypto.randomUUID(),name:'notes',...extra})
  for(const architecture of ['amd64','arm64']) {
    const response=await post('/applications/inspect',image(architecture))
    const text=await response.text()
    assert.equal(response.status(),200,text)
    const facts=JSON.parse(text)
    assert.equal(facts.source.platform,'linux/'+architecture)
    assert.ok(facts.variables.includes('MESSAGE'))
    assert.deepEqual([facts.ports,facts.volumes],[[8080],['/data']])
    assert.ok(!text.includes('image-only-value') && !text.includes('label-only-value'))
  }
  assert.equal((await post('/applications/inspect',image('amd64'),{})).status(),400)
  assert.equal((await post('/applications/inspect',image('missing'))).status(),404)
  assert.equal((await post('/applications/inspect',image('amd64',{repository:'packboat/external/other/notes'}))).status(),400)
  assert.equal((await post('/applications/inspect',image('amd64',{sourceId:'unknown'}))).status(),404)
  assert.equal((await other.context.request.post(root+'/applications/inspect',{data:image('amd64'),headers:{'X-CSRF':other.csrfToken}})).status(),404)
  // An owner can describe the exact image they inspected. A different digest is refused.
  const {source:{registry,repository,sourceDigest:digest}}=await (await post('/applications/inspect',image('amd64'))).json()
  const describe=value=>post('/applications/descriptors',{sourceId:'local',revision:access.composerRevision,replace:false,
    image:{registry,repository,digest:value,name:'Notes',service:'notes',needs:[],offers:[{protocol:'http',port:8080,roles:['web'],features:[]}]}})
  assert.equal((await describe('sha256:'+'0'.repeat(64))).status(),404)
  const described=await describe(digest)
  assert.equal(described.status(),200,await described.text())
  assert.equal((await described.json()).composer.find(d=>d.image.service==='notes').image.digest,digest)

  // Naming a target asks for that target. Reviews and deployments still need one.
  for(const path of ['/applications/inspect?target=local-docker','/applications/review','/applications','/review'])
    assert.equal((await post(path,path.includes('inspect') ? image('amd64') : path==='/review' ? image('amd64') :
      path==='/applications' ? {ticket:'none'} : {name:'Notes',services:[],connections:[]})).status(),404,path)
  console.log('Inspection without a runner reads both platforms, hides image values and keeps deployment closed')

  const button=name=>page.getByRole('button',{name,exact:true})
  const link=name=>page.getByRole('link',{name,exact:true})
  const field=name=>page.getByLabel(name,{exact:true})
  const choice=name=>page.getByRole('combobox',{name,exact:true})
  const screen=name=>page.screenshot({path:resolve(directory,'design-'+name+'.png'),fullPage:true})
  await page.setViewportSize({width:1366,height:900})
  await page.goto(portalUrl+'/?view=applications&organization='+org)
  await link('New application').waitFor()
  assert.equal(await page.getByText('Local Docker is unavailable').count(),0)
  assert.equal(await page.getByRole('link',{name:/Group services|Deploy an image/}).count(),0)
  await link('New application').press('Enter')
  await button('+ Add image').click()
  await choice('Registry').selectOption('local')
  await field('Image').fill('notes:amd64')
  await field('Image').press('Enter')
  await page.getByText('linux/amd64').waitFor()
  await field('Application name').fill('Harbor notes')
  await choice('Access').selectOption('http')
  await field('Container port').fill('8080')
  await button('+ Add variable').click()
  await field('Variable name 1').fill('API_TOKEN')
  await page.getByText('Supply at deployment',{exact:true}).waitFor()
  assert.equal(await field('Variable value 1').count(),0)
  await button('Add resource').click()
  assert.deepEqual(await choice('Resource').locator('option').allInnerTexts(),
    access.databaseProviders.map(p=>p.name+' · choose later'))
  await field('Requirement name').fill('notes-store')
  await button('Connect resource').click()
  assert.equal(await page.getByRole('button',{name:/Review deployment|Use existing|Deploy…/}).count(),0)
  await screen('compose')
  await button('Save version').click()
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  assert.equal(await page.getByRole('alert').count(),0)
  assert.equal(await button('Deploy…').count(),0)
  const [saved]=await (await page.request.get(root+'/applications/definitions')).json()
  const {definition}=await (await page.request.get(root+'/applications/definitions/'+saved.id+'/1')).json()
  assert.deepEqual(definition.services[0].settings,[{name:'API_TOKEN',secret:true,value:null}])
  assert.equal(definition.resources[0].name,'notes-store')

  // A saved address restores the design after a reload, and edits append a version.
  await page.reload()
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  await field('Application name').fill('Harbor notes two')
  await button('Save new version').click()
  await page.getByText('Saved version 2',{exact:true}).waitFor()
  await link('← Applications').click()
  await link('Harbor notes two').waitFor()
  assert.equal(await page.getByRole('link',{name:/^Deploy v/}).count(),0)
  await screen('saved')

  await clickBeside(page.getByRole('list',{name:'Your applications'}).getByRole('listitem').filter({has:link('Harbor notes two')}))
  const views=page.getByRole('navigation',{name:'Application views'})
  await views.getByRole('link',{name:'Operate'}).click()
  await link('Open web server').click()
  await page.getByRole('heading',{name:'Web server',exact:true}).waitFor()
  await page.goBack()
  for(const width of [390,1366]) {
    await page.setViewportSize({width,height:844})
    for(const view of ['design','deploy-'+saved.id+'-2','version-'+saved.id+'-2']) {
      await page.goto(portalUrl+'/?view=applications&organization='+org+'&application='+view)
      await (view.startsWith('version') ? page.getByText('Saved version 2',{exact:true}) : view==='design' ? link('Harbor notes two') : views).waitFor()
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),view+' overflows at '+width)
      if(width===390) await screen('narrow-'+view.split('-')[0])
    }
  }
  // On a wide screen the canvas ends with the window. Details scroll on their own.
  const saves=root+'/applications/definitions/'+saved.id+'/2'
  const second=(await (await page.request.get(saves)).json()).definition
  await page.locator('.pc-node').first().click()
  await button('Close details').waitFor()
  assert.ok(await page.evaluate(()=>document.documentElement.scrollHeight<=innerHeight &&
    document.querySelector('.pc-inspector').getBoundingClientRect().bottom<=innerHeight),'The composer is taller than the window')
  await page.setViewportSize({width:1366,height:650})
  assert.ok((await page.locator('.pc-scroll').boundingBox()).height>=200,'The canvas has no room on a low screen')

  // Packboat refuses a database that a known public image can't use, also in a version that was saved before.
  const [first]=second.services
  const orchard={registry:'docker.io',repository:'orchardproject/orchardcore-cms-linux',digest:first.image.digest}
  const refused=await post('/applications/definitions',{definition:{...second,services:[{...first,image:orchard}],
    resources:second.resources.map(r=>({...r,kind:'mongodb'}))}})
  assert.equal(refused.status(),400)
  assert.match((await refused.json()).error,/runs Orchard Core, which can't use MongoDB. Connect it to PostgreSQL/)
  await page.route('**/runtime/sources*',async route=>{
    const response=await route.fetch(), body=await response.json()
    await route.fulfill({response,json:{...body,knownImages:[{name:'Notes',registry:first.image.registry,repositories:[first.image.repository],
      databases:body.databaseProviders.map(p=>p.id).filter(id=>id!==second.resources[0].kind)}]}})
  })
  await page.reload()
  await page.getByRole('alert').filter({hasText:"runs Notes, which can't use"}).waitFor()
  // The correction can be made in the file, so an open file isn't judged by the old canvas.
  await page.getByRole('button',{name:'Code',exact:true}).click()
  await page.getByLabel('Application file').waitFor()
  assert.equal(await page.getByRole('alert').count(),0)
  await page.unroute('**/runtime/sources*')
  // A known image that wants one complete connection string gets it in the right setting, without anybody having to know its name.
  await page.route('**/runtime/sources*',async route=>{
    const response=await route.fetch(), body=await response.json()
    await route.fulfill({response,json:{...body,knownImages:[{name:'Notes',registry:first.image.registry,repositories:[first.image.repository],
      databases:body.databaseProviders.map(p=>p.id),setup:{kind:'API_TOKEN',connection:'NOTES_DATABASE'}}]}})
  })
  await page.reload()
  await page.getByText('Saved version 2',{exact:true}).waitFor()
  await page.locator('.pc-wire').click()
  await button('Disconnect resource').click()
  await page.locator('.pc-node').first().click()
  await button('Add resource').click()
  await choice('Resource').selectOption('later-postgresql')
  await field('Requirement name').fill('second-store')
  await button('Connect resource').click()
  assert.equal(await field('Connection string setting').inputValue(),'NOTES_DATABASE')
  await page.unroute('**/runtime/sources*')

  // Nothing leads to a page about containers on this machine. An old link explains itself and leads on.
  const menu=page.getByRole('navigation',{name:'Packboat',exact:true})
  await page.goto(portalUrl+'/?view=resources&organization='+org)
  await page.getByText('No databases yet',{exact:true}).waitFor()
  assert.equal(await menu.getByRole('link',{name:'Deployments',exact:true}).count(),0)
  await screen('databases')
  await link('View environments').click()
  await page.getByRole('heading',{name:'Environments',level:1}).waitFor()
  for(const [view,extra] of [['applications','&application=image'],['deployments',''],['deployments','&source=registry'],
    ['deployments','&template=elsa-essentials-development'],['deployment-preview',''],['project-runtime','&project='+owner.project.id]]) {
    await page.goto(portalUrl+'/?view='+view+'&organization='+org+extra)
    await page.getByText('This page isn’t available here',{exact:true}).waitFor()
    await screen('unavailable-'+view)
    await link('View applications').click()
    await link('Harbor notes two').waitFor()
  }
  await page.goto(portalUrl+'/?view=workshop&organization='+org+'&project='+owner.project.id)
  await button('View images').waitFor()
  assert.equal(await page.getByText(/Local runtime|Local Docker/).count(),0)
  await screen('workshop')
  await page.goto(portalUrl+'/?view=projects&organization='+org)
  await button('New service').click()
  await page.getByRole('heading',{name:'What do you want to run?',exact:true}).waitFor()
  assert.equal(await page.getByRole('link',{name:/Review Elsa Essentials|Review a registry image/}).count(),0)
  await screen('new-service')
  await link('New application').click()
  await button('+ Add image').waitFor()
  // Without a right to change applications, the list is empty instead of unavailable.
  await page.route('**/runtime/sources*',async route=>{
    const response=await route.fetch()
    await route.fulfill({response,json:{...await response.json(),canManage:false}})
  })
  await page.goto(portalUrl+'/?view=applications&organization='+org)
  await page.getByRole('navigation',{name:'More for applications'}).waitFor()
  assert.equal(await page.getByText('This page isn’t available here').count(),0)
  await page.unroute('**/runtime/sources*')

  await proveCanvas({page,other,csrf:owner.csrfToken,org,project:owner.project,portalUrl,directory,docker,localImages,publish,
    registry:source.registry,image:source.registry+'/'+source.namespace+'/notes:amd64'})
  await page.setViewportSize({width:1366,height:900})
  const {proveFile}=await import('./application-file.mjs')
  await proveFile({page,other,org,portalUrl,root,post,directory,image:registry+'/'+repository+':amd64',digest,screen})
  const {proveValues}=await import('./environment-values.mjs')
  await proveValues({page,owner,other,org,portalUrl,root,post,image:{registry,repository,digest},screen})
  const {proveTemplates}=await import('./templates.mjs')
  await proveTemplates({page,owner,other,org,portalUrl,root,post,image:{registry,repository,digest},screen})
  await page.setViewportSize({width:1366,height:844})

  await withoutServer()
  await page.goto(portalUrl+'/?view=applications&organization='+org+'&application=deploy-'+saved.id+'-2')
  await page.getByText('No deployment target connected').waitFor()
  await screen('no-target')
  await views.getByRole('link',{name:'Design'}).click()
  await page.getByText('Saved version 2',{exact:true}).waitFor()
  console.log('Composed, saved, reopened and revised an application with no runner; deployment points to the web server')
}
