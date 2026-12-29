import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {screenText} from './browser.mjs'

// Upload the template of the Orders sample, make an application from it, and place real orders.
export async function proveOrders({page,org,csrf,portalUrl,file,read,submit,screen,current,deploy,button,field,password,directory,until,docker}) {
  const values=[password]
  const redacted=doc=>assert.ok(values.every(v=>!JSON.stringify(doc).includes(v)),'Deployment input leaked')
  const templates=portalUrl+'/?view=marketplace&organization='+org
  page.setDefaultTimeout(30000)
  try {
    await page.setViewportSize({width:1440,height:950})
    // Old links to the service gallery open the canvas.
    await page.goto(portalUrl+'/?view=applications&application=gallery&organization='+org)
    await button('+ Add template').waitFor()
    await page.goto(templates+'&task=file')
    await page.locator('input[type=file]').setInputFiles(file)
    await button('Save template').click()
    await page.getByRole('heading',{name:'Orders',exact:true,level:1}).waitFor()
    await screen('orders-template')
    if (process.argv.includes('--keep-preview')) {
      console.log('Packboat preview',templates+'&template=orders','Logs',directory)
      await new Promise(done=>{process.once('SIGINT',done);process.once('SIGTERM',done)})
      return
    }
    // Everything it needs is in the file, so there is nothing to ask.
    assert.equal(await page.getByRole('heading',{name:'You need this when you deploy'}).count(),0)
    await button('Create application').click()
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    // The labels of connections can be read, and lie on no block. Their edges may touch.
    const labels=async()=>{
      const boxes=selector=>page.locator(selector).evaluateAll(nodes=>nodes.map(n=>n.getBoundingClientRect().toJSON()))
      const apart=(a,b)=>a.right<=b.left+3 || a.left>=b.right-3 || a.bottom<=b.top+3 || a.top>=b.bottom-3
      const [ports,blocks]=[await boxes('.pc-wire'),await boxes('.pc-vertex')]
      assert.deepEqual([ports.length,blocks.length],[5,5])
      for (const [i,a] of ports.entries()) {
        assert.ok(ports.slice(i+1).every(b=>apart(a,b)),'Overlapping port labels')
        assert.ok(blocks.every(b=>apart(a,b)),'A port label covers a block')
      }
    }
    await labels()
    await screen('orders-design')
    const {id}=(await read('/applications/definitions')).find(row=>row.name==='Orders')
    const saved=await read('/applications/definitions/'+id+'/1')
    const {consumer,binding}=saved.definition.connections.find(e=>e.binding)
    assert.equal(saved.definition.services.length,4)
    assert.equal(saved.definition.connections.length,9)
    const path='/definitions/'+id+'/1'
    // Little room between the blocks.
    const layout={'orders-api':{x:32,y:32},'orders-worker':{x:16,y:256},rabbitmq:{x:352,y:160},redis:{x:320,y:288},'orders-db':{x:352,y:416}}
    assert.equal((await page.request.put(portalUrl+'/api/orgs/'+org+'/runtime/applications'+path+'/layout',{data:layout,headers:{'X-CSRF':csrf}})).status(),204)
    await page.reload()
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    await labels()

    await button('Deploy…').press('Enter')
    await page.getByRole('combobox',{name:'Database server',exact:true}).selectOption('dedicated')
    await field('Server name').fill('orders-store')
    assert.ok(await button('Review deployment').isDisabled())
    await field('Administrator password').fill(password)
    assert.equal(await page.locator('input[placeholder="Enter secret"]').count(),0)
    const review=await submit('Review deployment',path+'/review')
    redacted([review,saved])
    await screen('orders-review')
    await deploy(review)

    const app=review.application
    const container=service=>'packboat-'+org.replaceAll('-','')+'-svc-'+service+'-'+app.members.find(m=>m.service===service).launch.id.replaceAll('-','')
    const environment=service=>Object.fromEntries(JSON.parse(docker('inspect','--format','{{json .Config.Env}}',container(service))).map(v=>[v.slice(0,v.indexOf('=')),v.slice(v.indexOf('=')+1)]))
    const origin='http://127.0.0.1:'+(await current('orders-api')).hostPort
    const get=async path=>{const r=await page.request.get(origin+path,{timeout:4000});assert.ok(r.ok());return r.json()}
    const place=async (item,target)=>{
      const tab=await page.context().newPage()
      try {
        await tab.goto(origin)
        await tab.getByLabel('Item').fill(item)
        const placed=tab.waitForResponse(r=>r.request().method()==='POST' && r.url().endsWith('/orders'))
        await tab.getByRole('button',{name:'Place order'}).click()
        const response=await placed
        assert.equal(response.status(),201)
        const {id}=await response.json()
        assert.ok((await get('/orders')).some(o=>o.id===id && o.item===item))
        await until(async()=>{const hit=await get('/orders/'+id);return hit.source==='Redis' && hit.item===item},'Worker did not populate Redis')
        await tab.getByRole('listitem').filter({hasText:item}).getByText(/Worker processed/).waitFor()
        await tab.screenshot({path:resolve(directory,'orders-'+target+'.png')})
        return id
      } finally {await tab.close()}
    }
    await until(async()=> (await page.request.get(origin+'/ready',{timeout:3000})).ok(),'Waiting for Orders API')
    const first=await place('Brass compass','placed')
    assert.ok(docker('logs',container('orders-worker')).includes(first))

    const env=environment(consumer), part=name=>env[binding.prefix+name]
    assert.equal(env.Site__Connection,`Host=${part('HOST')};Database=${part('DATABASE')};Username=${part('USER')};Password=${part('PASSWORD')}`)
    // Two passwords, each the same for everybody who needs it.
    const broker=environment('rabbitmq').RABBITMQ_DEFAULT_PASS, cache=environment('redis').REDIS_PASSWORD
    assert.ok(broker.length>=32 && cache.length>=32 && broker!==cache)
    for (const service of ['orders-api','orders-worker']) {
      const {Broker__Password,Cache__Password}=environment(service)
      assert.ok(Broker__Password===broker && Cache__Password===cache,'Another password for '+service)
    }
    values.push(part('PASSWORD'),broker,cache)
    redacted([review,saved,await read('/applications'),await read('/applications/definitions/'+id+'/1')])
    const secrets=saved.definition.services.flatMap(s=>(s.settings ?? []).filter(v=>v.secret))
    assert.equal(secrets.length,6)
    assert.ok(secrets.every(v=>!v.value),'A saved version keeps no secret')

    const store=container('orders-store')
    const db=app.connections.find(e=>e.binding).binding.database
    assert.equal(docker('exec',store,'psql','-U','administrator','-d',db,'-Atc','SELECT count(*) FROM orders'),'1')
    docker('restart',store,container('redis'))
    await until(async()=> (await get('/orders/'+first)).source==='PostgreSQL','Expected persistent order after clearing Redis')
    await place('Ship bell','after-restart')
    for (const name of ['Runner','Portal']) redacted(await readFile(resolve(directory,name+'.log'),'utf8'))
    console.log('Orders from its template: stored, passed on, cached, and still there after a restart of PostgreSQL and Redis')
  } catch(error) {
    await page.screenshot({path:resolve(directory,'orders-failure.png'),fullPage:true}).catch(()=>{})
    console.log('Orders state',(await screenText(page)).slice(-800))
    throw error
  }
}
