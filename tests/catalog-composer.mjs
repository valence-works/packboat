import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function proveCatalog({reference,page,source,read,post,submit,screen,current,deploy,button,field,password,directory,kubernetes}) {
  const [desk,dispatch] = reference
  const revision = (await read('/sources')).composerRevision
  if (!kubernetes && process.argv.includes('--keep-preview')) {
    for (const image of reference) {
      const current = (await read('/sources')).composerRevision
      const result = await post('/descriptors',{sourceId:source.id,revision:current,replace:false,image})
      assert.equal(result.status(),200)
    }
    await page.reload()
    await button('Order Desk').waitFor()
    return
  }
  const dialog = page.getByRole('dialog',{name:'Image catalog'})
  const control = (label,scope=dialog) => scope.getByLabel(label,{exact:true})
  const action = (label,scope=dialog) => scope.getByRole('button',{name:label,exact:true})
  const section = name => dialog.getByRole('group',{name,exact:true})
  const file = (obj) => control('Descriptor file').setInputFiles({name:'image.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(obj))})
  const attempt = (image,replace=false,rev=revision)=>post('/descriptors',{sourceId:source.id,revision:rev,replace,image})
  for (const setting of [
    {name:'MONGO_USER',title:'Collision',type:'string'},
    {name:'LIMIT',title:'Limit',type:'integer',default:'2.5'},
    {name:'TOKEN',title:'Token',type:'string',secret:true,default:'forbidden'},
    {name:'LIMIT',title:'Limit',type:'unsupported'}
  ]) assert.equal((await attempt({...desk,settings:[setting]})).status(),400)
  assert.equal((await attempt({...desk,command:'unsupported'})).status(),400)
  assert.equal((await attempt({...desk,offers:[desk.offers[0],desk.offers[0]]})).status(),400)
  assert.equal((await attempt({...desk,needs:[desk.needs[1],desk.needs[1]]})).status(),400)
  assert.equal((await attempt({...desk,registry:'other.invalid'})).status(),409)
  assert.equal((await read('/sources')).composerRevision,revision)
  await field('Application name').fill('Harbor Supply')
  await button('Image catalog').press('Enter')
  await action('Describe image').click()
  await dialog.getByRole('combobox',{name:'Registry',exact:true}).selectOption(source.id)
  await control('Image reference').fill('order-desk:pilot')
  await action('Inspect image').click()
  await control('Display name').fill(desk.name)
  await control('Local HTTP port (optional)').fill('8080')
  for (const [i,n] of desk.needs.entries()) {
    await action('Add requirement').click()
    const area=section('Requirement '+(i+1))
    await control('Requirement name',area).fill(n.name)
    if (n.prefix) {
      await area.getByRole('combobox',{name:'Connection type',exact:true}).selectOption('database')
      await control('Variable prefix',area).fill(n.prefix)
    } else {
      await control('Host variable',area).fill(n.host)
      await control('Port variable',area).fill(n.port)
      await control('Shared connection (optional)',area).fill(n.shared)
    }
    await control('Role',area).fill(n.role)
    await control('Protocol',area).fill(n.protocol)
    await control('Required features',area).fill(n.features.join(', '))
  }
  for (const [i,o] of desk.offers.entries()) {
    await action('Add offer').click()
    const area=section('Offer '+(i+1))
    await control('Protocol',area).fill(o.protocol)
    await control('Internal port',area).fill(String(o.port))
    await control('Supported roles',area).fill(o.roles.join(', '))
  }
  for(const [i,s] of desk.settings.entries()) {
    await action('Add setting').press('Enter')
    const area=section('Setting '+(i+1))
    await control('Label',area).fill(s.title)
    await control('Environment variable',area).fill(s.name)
    await area.getByRole('combobox',{name:'Type',exact:true}).selectOption(s.type)
    await control('Description',area).fill(s.description)
    await area.getByPlaceholder('Optional',{exact:true}).fill(s.default)
  }
  await dialog.evaluate(el=>el.scrollTop=0)
  await page.screenshot({path:resolve(directory,'catalog-author.png')})
  await action('Save descriptor').click()
  await dialog.getByText('Saved Order Desk to this workspace.').waitFor()
  assert.equal((await attempt(dispatch)).status(),409)
  const saved = (await read('/sources')).composer.find(d=>d.workspace)
  assert.deepEqual(JSON.parse(JSON.stringify(saved.image,(k,v)=>v===null?undefined:v)),desk)
  const existing = (await read('/sources')).composer.find(d=>d.image.service==='mosquitto')
  assert.equal((await attempt(existing.image,true,(await read('/sources')).composerRevision)).status(),409)
  const download = page.waitForEvent('download')
  await action('Export descriptor',dialog.getByRole('region',{name:'Order Desk'})).click()
  const exported=JSON.parse(await readFile(await (await download).path(),'utf8'))
  assert.ok(!JSON.stringify(exported).includes(password))
  await file(exported)
  await action('Inspect image').click()
  await action('Replace descriptor').click()
  await dialog.getByText('Saved Order Desk to this workspace.').waitFor()
  await file({...dispatch,unsupported:true})
  await dialog.getByRole('alert').waitFor()
  await file(dispatch)
  await action('Inspect image').click()
  await action('Save descriptor').click()
  await dialog.getByText('Saved Dispatch Board to this workspace.').waitFor()
  await control('Search catalog').fill('Order Desk')
  await dialog.getByText('Image and interfaces',{exact:true}).click()
  await page.screenshot({path:resolve(directory,'catalog-list.png')})
  await action('Close').click()
  assert.equal(await field('Application name').inputValue(),'Harbor Supply')
  await page.reload()
  await field('Application name').fill('Harbor Supply')
  console.log('Workspace catalog · inspected, authored, exported, reimported, rejected stale and operator changes, reopened')
  const diagram=page.getByRole('group',{name:'Application diagram'})
  const diagramButton=label=>diagram.getByRole('button',{name:label,exact:true})
  await page.setViewportSize({width:1480,height:1040})
  await button('Order Desk').dragTo(diagram)
  const db=diagramButton('order-desk needs Order database')
  const events=diagramButton('order-desk needs Order events')
  await db.waitFor()
  await button('Back to service').click()
  await field('Time zone').fill('Europe/Amsterdam')
  await button('Reset Time zone').press('Enter')
  assert.equal(await field('Time zone').inputValue(),'')
  await field('Worker threads').fill('2')
  await screen('typed-settings')
  await button('Dispatch Board').click()
  await diagramButton('dispatch-board needs Order events').waitFor()
  await button('MongoDB').click()
  const mongo=diagramButton('documents offers MongoDB on 27017')
  await mongo.waitFor()
  await button('Mosquitto').dragTo(diagram)
  const broker=diagramButton('mosquitto offers MQTT 5 on 1883')
  await broker.waitFor()
  await db.press('Enter')
  assert.equal(await mongo.getAttribute('data-fit'),'yes')
  assert.equal(await broker.getAttribute('data-fit'),'no')
  await db.dragTo(broker)
  await page.getByRole('alert').filter({hasText:'Requires MongoDB'}).waitFor()
  assert.equal(await diagram.locator('.pc-wire').count(),0)
  await db.dragTo(mongo)
  await page.getByText('Connected to documents').waitFor()
  await events.dragTo(broker)
  await page.getByText('Connected to mosquitto').waitFor()
  await diagramButton('dispatch-board needs Order events').press('Enter')
  await broker.press('Enter')
  await page.getByText('Connected to mosquitto').nth(1).waitFor()
  assert.equal(await diagram.locator('.pc-wire').count(),3)
  await screen('catalog-wired')
  await page.setViewportSize({width:390,height:844})
  await screen('catalog-narrow')
  await page.setViewportSize({width:1480,height:1040})
  const savedApp=await submit('Save version','/definitions')
  assert.equal(savedApp.definition.services.length,3)
  const workload=savedApp.definition.services.find(s=>s.name==='order-desk')
  assert.deepEqual(workload.settings.map(s=>[s.name,s.value]),[['UV_THREADPOOL_SIZE','2']])
  const forged=structuredClone(savedApp.definition)
  forged.services.find(s=>s.name==='order-desk').settings[0].value='abc'
  assert.equal((await post('/definitions',{definition:forged})).status(),400)
  assert.equal(savedApp.definition.resources.length,1)
  assert.equal(savedApp.definition.connections.length,5)
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  await page.reload()
  await page.getByText('Connected to mosquitto').nth(1).waitFor()
  await page.getByText('Connected to documents').waitFor()
  await button('documents · server').click()
  await page.getByRole('combobox',{name:'Database server'}).selectOption('dedicated')
  await field('Resource name').fill('supply-data')
  await field('Administrator password').fill(password)
  const path='/definitions/'+savedApp.reference.id+'/1/review'
  const first = await submit('Review deployment',path)
  const edit={...dispatch,name:'Dispatch'}
  assert.equal((await attempt(edit,true,(await read('/sources')).composerRevision)).status(),200)
  assert.equal((await post('',{ticket:first.ticket})).status(),409)
  assert.equal((await read('/applications')).length,0)
  await button('Back to editing').click()
  const review = await submit('Review deployment',path)
  assert.equal(review.application.members.length,4)
  assert.equal(review.application.connections.length,5)
  await deploy(review)
  console.log('Visual composer · incompatible drag refused, direct and keyboard wiring, reviewed version deployed')
  const origin=async name=>{
    const url='http://127.0.0.1:'+(await current(name)).hostPort
    await page.locator('.pa-detail .pc-node').filter({hasText:name}).click()
    await page.locator('.pa-detail a[href="'+url+'/"]').filter({hasText:/Open app/}).waitFor()
    return url
  }
  const deskUrl=await origin('order-desk'), boardUrl=await origin('dispatch-board')
  const order=await placeOrder(page,directory,deskUrl,boardUrl,'Brass compass','catalog')
  return {saved:savedApp,app:review.application,deskUrl,boardUrl,order}
}

export async function placeOrder(page,directory,deskUrl,boardUrl,product,prefix) {
  const store=await page.context().newPage(), board=await page.context().newPage()
  try {
    await store.goto(deskUrl)
    await board.goto(boardUrl)
    await store.getByLabel('Product').selectOption({label:product})
    const response=store.waitForResponse(r=>r.url()===deskUrl+'/orders' && r.request().method()==='POST')
    await store.getByRole('button',{name:'Place order'}).click()
    const receipt=await response
    assert.equal(receipt.status(),201)
    const order=await receipt.json()
    assert.equal(order.item,product)
    await store.reload()
    const row='[data-id="'+order.id+'"]'
    await store.locator(row).getByText('Published').waitFor({timeout:10000})
    await board.locator(row).getByText('Received').waitFor({timeout:15000})
    assert.equal((await (await page.request.get(deskUrl+'/orders')).json())[0].id,order.id)
    assert.deepEqual((await (await page.request.get(boardUrl+'/orders')).json())[0],order)
    await store.screenshot({path:resolve(directory,prefix+'-order.png')})
    await board.screenshot({path:resolve(directory,prefix+'-dispatch.png')})
    console.log(prefix,'order',order.id,'persisted across reload and received via MQTT')
    return order
  } finally {await store.close();await board.close()}
}
