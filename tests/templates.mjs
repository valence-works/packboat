import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import {clickBeside} from './browser.mjs'

// Save an application as a template, take the file along, and start an application from it. Then write one as an AI would.
export async function proveTemplates({page,owner,other,org,portalUrl,root,post,image,screen}) {
  const button=name=>page.getByRole('button',{name,exact:true})
  const link=name=>page.getByRole('link',{name,exact:true})
  const field=name=>page.getByLabel(name,{exact:true})
  const title=name=>page.getByRole('heading',{name,exact:true,level:1})
  const own=page.getByRole('list',{name:'Templates from your organization'})
  const alert=text=>page.getByRole('alert').getByText(text,{exact:false})
  const difference=page.getByRole('region',{name:'What saving yours would change'})
  const list=()=>page.goto(portalUrl+'/?view=marketplace&organization='+org)
  const service=(name,settings)=>({name,image,settings,port:null,path:null,readiness:null,mount:null,user:null,restart:'always'})
  const response=await post('/applications/definitions',{definition:{name:'Lighthouse',resources:[],connections:[],services:[
    service('site',[{name:'SITE_NAME',secret:false,value:'Pier 9'},{name:'THEME',secret:false,value:'dark'},{name:'ADMIN_PASSWORD',secret:true,value:null}]),
    // A name that every JavaScript object already has.
    service('constructor',[{name:'QUEUE',secret:false,value:null}])]}})
  assert.equal(response.status(),200,await response.text())
  const {id}=(await response.json()).reference

  await page.goto(portalUrl+'/?view=applications&organization='+org+'&application=version-'+id+'-1')
  await link('Save as template').press('Enter')
  await title('Save as template').waitFor()
  await page.getByText('are only on this computer',{exact:false}).waitFor()
  await field('What it is, in one sentence').fill('A site for a harbor.')
  await field('Category').fill('Websites')
  await field('Ask for SITE_NAME').check()
  await field('What to say about SITE_NAME').fill('The name of the harbor.')
  await field('What to say about ADMIN_PASSWORD').fill('The password of the first administrator.')
  await screen('template-save')
  await button('Save template').click()

  await title('Lighthouse').waitFor()
  const downloading=page.waitForEvent('download')
  await button('Download file').click()
  const download=await downloading
  assert.equal(download.suggestedFilename(),'lighthouse.yaml')
  const file=await readFile(await download.path(),'utf8')
  assert.ok(!file.includes('Pier 9') && file.includes('THEME: dark') && file.includes('SITE_NAME: The name of the harbor.'),file)
  await screen('template-use')

  // Saving it again starts with what the template says, and never replaces it silently.
  await page.goto(portalUrl+'/?view=marketplace&organization='+org+'&task=save&version='+id+'-1')
  await field('What to say about SITE_NAME').waitFor()
  assert.deepEqual([await field('What it is, in one sentence').inputValue(),await field('What to say about ADMIN_PASSWORD').inputValue()],
    ['A site for a harbor.','The password of the first administrator.'])
  await field('Category').fill('Harbors')
  await button('Save template').click()
  await page.getByRole('alertdialog').getByText('already has a template with this name',{exact:false}).waitFor()
  assert.equal(await page.evaluate(()=>document.activeElement.textContent),'Keep it')
  await button('Keep it').click()
  assert.equal(await page.getByRole('alertdialog').count(),0)

  // The file is enough to bring the template to another Packboat.
  await list()
  await own.getByRole('link',{name:'Lighthouse',exact:true}).click()
  await button('Remove').click()
  await button('Remove template').click()
  await title('Templates').waitFor()
  await page.getByText('Your organization has no templates yet',{exact:false}).waitFor()
  await link('Add a template').click()
  const upload=text=>page.locator('input[type=file]').setInputFiles({name:'lighthouse.yaml',mimeType:'application/yaml',buffer:Buffer.from(text)})
  await upload(file.replace('category:','categorie:'))
  await button('Save template').click()
  await alert('categorie').waitFor()
  await screen('template-file')
  await upload(file)
  await button('Save template').click()
  await title('Lighthouse').waitFor()

  await link('← Templates').click()
  await link('Add a template').click()
  await upload(file.replace('name: Lighthouse','name: \'LIGHTHOUSE\' # Ours'))
  await button('Save template').click()
  assert.match(await difference.innerText(),/\+ name: 'LIGHTHOUSE' # Ours/)
  await button('Replace it').click()
  await title('LIGHTHOUSE').waitFor()

  await field('Application name').fill('North pier')
  await page.getByLabel('The name of the harbor.').fill(' Pier 12')
  // Somebody who leaves while it is being made stays where they went.
  let arrived,release
  const asked=new Promise(done=>{arrived=done}),held=new Promise(done=>{release=done})
  await page.route('**/api/v1/templates/lighthouse/applications',async route=>{arrived();await held;await route.continue()})
  await button('Create application').press('Enter')
  await asked
  await link('← Templates').click()
  await button('Leave').click()
  await title('Templates').waitFor()
  const created=page.waitForResponse('**/api/v1/templates/lighthouse/applications')
  release()
  assert.equal((await created).status(),201)
  await page.waitForResponse('**/runtime/applications/definitions')
  await page.unroute('**/api/v1/templates/lighthouse/applications')
  await page.waitForTimeout(200)
  await title('Templates').waitFor()
  // Somebody who waits sees the design.
  await clickBeside(own.getByRole('listitem').filter({has:link('LIGHTHOUSE')}))
  await field('Application name').fill('South pier')
  await button('Create application').press('Enter')
  await page.locator('.pc-node').filter({hasText:'site'}).waitFor()
  // Nobody is asked for a password that Packboat makes, but somebody can still type one.
  await page.goto(portalUrl+'/?view=marketplace&organization='+org+'&template=redis')
  await button('Create application').click()
  await page.locator('.pc-node').filter({hasText:'redis'}).click()
  await page.getByText('Packboat makes it · redis',{exact:true}).waitFor()
  await screen('made-password')
  await button('Enter REDIS_PASSWORD yourself').click()
  assert.equal(await page.getByText('Packboat makes it',{exact:false}).count(),0)
  // A design that is open takes in the services of a template. Two of them can share a database server.
  await page.setViewportSize({width:1366,height:844})
  await page.goto(portalUrl+'/?view=applications&organization='+org+'&application=compose')
  const add=async(name,answers=async()=>{})=>{
    await button('+ Add template').click()
    assert.equal(await page.evaluate(()=>document.activeElement.textContent),'Add a template')
    await page.getByRole('list',{name:'Templates',exact:true}).getByRole('button',{name}).click()
    await button('Add to design').waitFor()
    await answers()
    await button('Add to design').click()
    await button('+ Add template').waitFor()
    // Continue with what was added.
    await page.waitForFunction(()=>document.activeElement?.closest('.pc-node'))
  }
  await add(/^Grafana/)
  await add(/^LIGHTHOUSE/,()=>page.getByLabel('The name of the harbor.').fill('Pier 3'))
  await add(/^Grafana/,async()=>{
    const servers=page.getByLabel('PostgreSQL server')
    assert.deepEqual(await servers.locator('option').allInnerTexts(),['database, already in your design','Add another server'])
    await screen('template-add')
  })
  await add(/^Grafana/,()=>page.getByLabel('PostgreSQL server').selectOption(''))
  await screen('template-added')
  // Somebody who changes their mind finds the design as it was.
  await button('+ Add template').click()
  await page.getByRole('list',{name:'Templates',exact:true}).waitFor()
  await screen('template-choices')
  await button('Back to design').click()
  const saving=page.waitForResponse(answer=>answer.url().endsWith('/applications/definitions') && answer.request().method()==='POST')
  await button('Save version').click()
  const together=await saving
  assert.equal(together.status(),200,await together.text())
  const design=(await together.json()).definition
  assert.equal(design.name,'Grafana')
  assert.deepEqual(design.services.map(row=>row.name),['grafana','site','constructor','grafana-2','grafana-3'])
  assert.deepEqual(design.connections.map(row=>[row.consumer,row.provider,row.binding.scope]),
    [['grafana','database','grafana'],['grafana-2','database','grafana_2'],['grafana-3','database-2','grafana']])
  assert.equal(design.services[1].settings.find(row=>row.name==='SITE_NAME').value,'Pier 3')

  // Somebody who goes back before the answer works on. The answer then changes nothing, and adding it later keeps their work.
  const block=name=>page.locator('.pc-node').filter({hasText:name})
  const rename=async(from,to)=>{await block(from).click();await field('Service name').fill(to)}
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  await rename('constructor','queue')
  let started,resume
  const begun=new Promise(done=>{started=done}),paused=new Promise(done=>{resume=done})
  await page.route('**/definitions/template',async route=>{started();await paused;await route.continue()})
  await button('+ Add template').click()
  await page.getByRole('list',{name:'Templates',exact:true}).getByRole('button',{name:/^Redis/}).click()
  await button('Add to design').click()
  await begun
  await button('Back to design').click()
  await rename('queue','mail')
  const late=page.waitForResponse('**/definitions/template')
  resume()
  assert.equal((await late).status(),200)
  await page.unroute('**/definitions/template')
  await page.waitForTimeout(200)
  assert.equal(await field('Service name').inputValue(),'mail')
  assert.equal(await block('redis').count(),0)
  await add(/^Redis/)
  assert.equal(await block('mail').count(),1)
  await block('redis').waitFor()
  await page.getByText('Editing version 1',{exact:true}).waitFor()
  const made=(await (await page.request.get(root+'/applications/definitions')).json()).find(row=>row.name==='North pier')
  const {definition,origin}=await (await page.request.get(root+'/applications/definitions/'+made.id+'/1')).json()
  assert.deepEqual(definition.services.map(row=>row.settings.map(setting=>setting.value)),[[' Pier 12','dark',null],[null]])
  assert.equal(origin.name,'lighthouse')
  await page.goto(portalUrl+'/?view=applications&organization='+org+'&application=values-'+made.id)
  await page.getByRole('region',{name:'Values by environment'}).getByText('The name of the harbor.',{exact:true}).waitFor()

  // What a template asked for is somebody's own answer now. A template that is made from this application asks for it again.
  await page.goto(portalUrl+'/?view=marketplace&organization='+org+'&task=save&version='+made.id+'-1')
  assert.ok(await field('Ask for SITE_NAME').isChecked())
  assert.ok(!await field('Ask for THEME').isChecked())
  // The name is new, and the words of the template that it came from are still there.
  assert.equal(await field('What it is, in one sentence').inputValue(),'A site for a harbor.')
  await field('Ask for SITE_NAME').uncheck()
  await field('Name').fill('LIGHTHOUSE')
  await button('Save template').click()
  assert.match(await difference.innerText(),/\+ .*SITE_NAME: .*Pier 12/)
  await button('Keep it').press('Enter')
  assert.equal(await page.evaluate(()=>document.activeElement.textContent),'Save template')
  await link('← Templates').click()
  await button('Keep editing').press('Enter')
  assert.equal(await field('Name').inputValue(),'LIGHTHOUSE')
  await link('← Templates').click()
  await button('Leave').click()
  await title('Templates').waitFor()

  // Two people edit the same file. The second one sees what saving would change.
  await own.getByRole('link',{name:'LIGHTHOUSE',exact:true}).click()
  await link('Edit').click()
  await field('Template file').fill(file.replace('THEME: dark','THEME: light'))
  const {slug}=(await (await page.request.get(portalUrl+'/api/organizations')).json()).find(row=>row.id===org)
  const theirs=await page.request.post(portalUrl+'/api/v1/templates',{headers:{'X-CSRF':owner.csrfToken,'X-Organization':slug},
    data:{name:'lighthouse',file:file.replace('A site for a harbor.','A site for every harbor.')}})
  assert.equal(theirs.status(),200,await theirs.text())
  await button('Save template').click()
  assert.match(await difference.innerText(),/- .*every harbor/)
  await screen('template-conflict')
  await button('Save mine').click()

  // An unreachable registry doesn't hide the way to choose another image.
  await page.route('**/api/v1/templates/lighthouse/images',route=>route.fulfill({status:502,contentType:'application/json',body:'{"code":"trouble","message":"No answer."}'}))
  await title('Lighthouse').waitFor()
  await page.reload()
  await page.getByText('couldn’t check whether you can use the images',{exact:false}).waitFor()
  await page.unroute('**/api/v1/templates/lighthouse/images')
  await page.route('**/api/v1/templates/lighthouse/images',route=>route.fulfill({json:[{service:'site',image:'registry.example/site:1@sha256:0',problem:'Sign in first.'}]}))
  await button('Retry').click()
  await page.getByLabel('Another image for site').waitFor()
  await page.unroute('**/api/v1/templates/lighthouse/images')

  // Without a clipboard, somebody can still copy the instructions. The example in them is a template that works.
  await list()
  await page.evaluate(()=>Object.defineProperty(navigator,'clipboard',{value:undefined,configurable:true}))
  await button('Copy instructions for an AI').click()
  const instructions=await field('Instructions for an AI').inputValue()
  const example=instructions.match(/```yaml\n([\s\S]*?)```/)[1]
  assert.match(example,/^packboat: 1/)
  for(const width of [390,1366]) {
    await page.setViewportSize({width,height:844})
    for(const query of ['','&template=orchard-core','&template=lighthouse&task=file','&task=save&version='+id+'-1']) {
      await page.goto(portalUrl+'/?view=marketplace&organization='+org+query)
      await page.locator('.pb-applications').getByRole(query ? 'button' : 'listitem').first().waitFor()
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'Templates'+query+' overflow at '+width)
      await screen('templates-'+width+'-'+(query.match(/task=\w+/)?.[0].slice(5) ?? (query ? 'use' : 'list')))
    }
  }
  // Templates of one organization are not for another.
  assert.equal((await other.context.request.get(root+'/applications/definitions/'+id+'/1')).status(),404)
  assert.equal((await other.context.request.post(root+'/applications/definitions/'+id+'/1/template',{data:{},headers:{'X-CSRF':other.csrfToken}})).status(),404)
  console.log('A template moves as a file, asks its questions and becomes an application')
}
