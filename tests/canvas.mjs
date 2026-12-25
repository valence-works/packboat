import assert from 'node:assert/strict'
import {resolve} from 'node:path'

// Compose on the canvas: a service built here, a database, positions and undo.
export async function proveCanvas({page,other,csrf,org,project,portalUrl,directory,docker,localImages,registry,image,publish}) {
  const root=portalUrl+'/api/orgs/'+org+'/runtime/applications'
  const read=async path=>(await page.request.get(root+path)).json()
  const button=name=>page.getByRole('button',{name,exact:true})
  const palette=page.getByRole('region',{name:'Services to add'})
  const diagram=page.getByRole('group',{name:'Application diagram'})
  const block=name=>diagram.locator('.pc-node').filter({hasText:name})
  const box=name=>block(name).evaluate(node=>({x:node.parentElement.offsetLeft,y:node.parentElement.offsetTop,height:node.parentElement.offsetHeight}))
  const screen=name=>page.screenshot({path:resolve(directory,'canvas-'+name+'.png'),fullPage:true})

  // The full journey publishes a real build. Here a pushed image and its receipt stand in for one.
  assert.deepEqual(await read('/builds'),[])
  const built=registry+'/nuplane/'+org.replaceAll('-','')+'/'+project.id.replaceAll('-','')
  localImages.push(built+':1')
  docker('tag',image,built+':1')
  docker('push',built+':1')
  const digest=JSON.parse(docker('image','inspect',built+':1'))[0].RepoDigests.find(d=>d.startsWith(built+'@')).split('@')[1]
  await publish({image:built+'@'+digest,digest,destination:null})
  assert.deepEqual(await read('/builds'),[{id:project.id,name:project.name,sourceId:'built',repository:built.slice(registry.length+1),digest}])

  await page.setViewportSize({width:1440,height:1000})
  await page.goto(portalUrl+'/?view=applications&application=compose&organization='+org)
  await page.getByLabel('Application name',{exact:true}).fill('Order desk')
  const mine=palette.getByRole('group',{name:'Built here'}).getByRole('button',{name:project.name,exact:true})
  const target={targetPosition:{x:180,y:120}}
  await mine.dragTo(diagram,target)
  await block(project.name).waitFor()
  assert.equal(await page.getByLabel('Image',{exact:true}).isVisible(),false,'Image details open by default')
  assert.equal(await page.getByLabel('Container port',{exact:true}).inputValue(),'8080')
  const store=palette.getByRole('group',{name:'Data'}).getByRole('button',{name:/^PostgreSQL/})
  await store.press('Enter')
  await block('store').waitFor()

  // A block dropped on another one lands below it.
  await mine.dragTo(diagram,target)
  const second=project.name+'-2'
  await block(second).waitFor()
  const [a,b]=[await box(new RegExp('^'+project.name+'(?!-2)')),await box(second)]
  assert.ok(b.y>=a.y+a.height || Math.abs(a.x-b.x)>=190,'Dropped blocks overlap')

  // Connect by keyboard, disconnect, then connect by dragging.
  const handle=diagram.getByRole('button',{name:'Connect '+project.name+' to another service',exact:true})
  await handle.press('Enter')
  await page.getByRole('combobox',{name:'Connect to',exact:true}).selectOption({label:'store'})
  const focused=()=>page.waitForFunction(name=>document.activeElement?.closest('.pc-node')?.innerText.startsWith(name),project.name)
  await button('Apply connection').press('Enter')
  await focused()
  await diagram.locator('.pc-wire').click()
  await button('Disconnect resource').press('Enter')
  await focused()
  await block('store').waitFor()
  assert.equal(await diagram.locator('.pc-wire').count(),0)
  await handle.dragTo(block('store'))
  await diagram.getByRole('button',{name:new RegExp('^Inspect '+project.name+' to store')}).waitFor()
  assert.equal(await diagram.locator('.pc-wire').innerText(),'database')
  // Some programs want one complete connection string. The setting is optional and part of the saved version.
  await diagram.locator('.pc-wire').click()
  await page.getByLabel('Connection string setting').fill('ConnectionStrings__Orders')
  await screen('connection-string')

  // Removing takes the links along. Undo brings both back and keeps what changed since.
  await block(new RegExp('^'+project.name+'(?!-2)')).click()
  await button('Remove service').click()
  assert.equal(await diagram.locator('.pc-wire').count(),0)
  await block('store').waitFor()
  await block(second).click()
  await page.getByLabel('Container port',{exact:true}).fill('9090')
  await button('Undo').click()
  await diagram.locator('.pc-wire').waitFor()
  await focused()
  await block(second).click()
  assert.equal(await page.getByLabel('Container port',{exact:true}).inputValue(),'9090')
  await button('Remove service').click()
  // An image row that nobody filled in goes away with its details.
  await button('+ Add image').click()
  await block('New service').waitFor()
  await button('Close details').press('Enter')
  assert.equal(await block('New service').count(),0)
  await button('Save version').click()
  await page.getByText('Saved version 1',{exact:true}).waitFor()

  // Moving a block keeps version 1 and survives a reload.
  const [{id}]=(await read('/definitions')).filter(d=>d.name==='Order desk')
  const path='/definitions/'+id+'/1'
  assert.equal((await read(path)).definition.connections[0].binding.connectionString,'ConnectionStrings__Orders')
  const saved=()=>page.waitForResponse(r=>r.url()===root+path+'/layout')
  const grip=await block('store').boundingBox()
  let write=saved()
  await page.mouse.move(grip.x+90,grip.y+30)
  await page.mouse.down()
  await page.mouse.move(grip.x+190,grip.y+190,{steps:5})
  await page.mouse.up()
  assert.equal((await write).status(),204)
  const dragged=await box('store')
  write=saved()
  await block('store').press('ArrowRight')
  assert.equal((await write).status(),204)
  assert.equal(await page.getByText('The new positions were not saved.').count(),0)
  // A slow save never lands after a newer one.
  const order=[]
  await page.route('**'+path+'/layout',async route=>{
    order.push('start')
    if (order.length===1) await new Promise(done=>setTimeout(done,900))
    await route.continue()
    order.push('sent')
  })
  await block('store').press('ArrowRight')
  await page.waitForTimeout(450)
  write=page.waitForResponse(r=>r.url()===root+path+'/layout' && order.length===4)
  await block('store').press('ArrowLeft')
  assert.equal((await write).status(),204)
  assert.deepEqual(order,['start','sent','start','sent'])
  await page.unroute('**'+path+'/layout')
  // Leaving at once still saves the last move.
  await block('store').press('ArrowDown')
  const moved=await box('store')
  assert.deepEqual([moved.x-dragged.x,moved.y-dragged.y],[16,16])
  write=saved()
  await page.getByRole('link',{name:'← Applications'}).click()
  assert.equal((await write).status(),204)
  await page.goBack()
  await block('store').waitFor()
  assert.deepEqual(await box('store'),moved)
  assert.equal((await read('/definitions')).filter(d=>d.id===id).length,1)
  await screen('light')
  await page.emulateMedia({colorScheme:'dark'})
  await screen('dark')
  await page.emulateMedia({colorScheme:'light'})

  const {layout}=await read(path)
  const put=(data,headers={'X-CSRF':csrf},request=page.request)=>request.put(root+path+'/layout',{data,headers})
  assert.equal((await put(layout,{})).status(),400)
  assert.equal((await put({store:{x:-1,y:0}})).status(),400)
  assert.equal((await put({store:{x:0,y:20001}})).status(),400)
  assert.equal((await put(layout,{'X-CSRF':other.csrfToken},other.context.request)).status(),404)
  assert.equal((await put({...layout,unknown:{x:0,y:0}})).status(),204)
  assert.deepEqual((await read(path)).layout,layout)
  // A block at the edge stays where the server accepts it.
  assert.equal((await put({...layout,store:{x:20000,y:0}})).status(),204)
  await page.reload()
  const edge=await box('store')
  await block('store').press('ArrowRight')
  assert.deepEqual(await box('store'),edge)
  assert.equal((await put(layout)).status(),204)
  await page.reload()
  await block('store').waitFor()
  // Closing the page sends the last move, even while an earlier save is still on its way.
  const sent=[]
  let held
  await page.route('**'+path+'/layout',route=>{sent.push(route.request().postDataJSON().store.y);if (sent.length>1) return route.continue();held=route})
  await block('store').press('ArrowDown')
  await page.waitForTimeout(500)
  await block('store').press('ArrowDown')
  await page.waitForTimeout(500)
  assert.equal(sent.length,1)
  write=saved()
  await page.evaluate(()=>window.dispatchEvent(new Event('pagehide')))
  assert.equal((await write).status(),204)
  assert.deepEqual(sent.map(y=>y-layout.store.y),[16,32])
  await held.abort()
  await page.unroute('**'+path+'/layout')
  await page.reload()
  await block('store').waitFor()
  assert.equal((await read(path)).layout.store.y,layout.store.y+32)
  assert.equal((await put(layout)).status(),204)
  await page.reload()
  await block('store').waitFor()

  await page.setViewportSize({width:320,height:740})
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'The canvas overflows at 320 px')
  assert.equal(await page.getByText('Drag a round handle to connect.',{exact:false}).isVisible(),false)
  await screen('narrow')
  console.log('Canvas: dropped a published service, linked a database, undid a removal, and kept positions without a new version')
}
