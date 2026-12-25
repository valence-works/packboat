import { screenText } from './browser.mjs'
import assert from 'node:assert/strict'
import {randomBytes,randomUUID} from 'node:crypto'
import {readFile,writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'

// The namespace operator supplies a disposable Postgres service and a scoped grant.
// The runner gets no database administrator credentials or cluster-wide access.
function database(k,saved,values) {
  const image=k.loadCached('postgres@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325','postgres')
  const create=doc=>k.input(JSON.stringify({apiVersion:'v1',...doc}),'create','-f','-')
  const labels={app:'gallery-database'}
  const admin=randomBytes(24).toString('hex'),password=randomBytes(24).toString('hex')
  values.push(admin,password)
  create({kind:'Secret',metadata:{name:'store-admin'},stringData:{POSTGRES_PASSWORD:admin}})
  create({kind:'Pod',metadata:{name:'store',labels},spec:{automountServiceAccountToken:false,
    containers:[{name:'database',image,imagePullPolicy:'Never',envFrom:[{secretRef:{name:'store-admin'}}],
      readinessProbe:{tcpSocket:{port:5432},periodSeconds:1}}]}})
  create({kind:'Service',metadata:{name:'orders-db'},spec:{selector:labels,ports:[{port:5432}]}})
  k.run('wait','pod/store','--for=condition=Ready','--timeout=100s')
  k.input('CREATE ROLE orders LOGIN;\n\\password orders\n'+password+'\n'+password+'\nCREATE DATABASE orders OWNER orders;\n',
    'exec','-i','store','--','psql','-X','-v','ON_ERROR_STOP=1','-U','postgres')
  const {consumer,provider:requirement,binding}=saved.definition.connections.find(e=>e.binding)
  const {image:pin}=saved.definition.services.find(s=>s.name===consumer)
  const service=JSON.parse(k.run('get','service','orders-db','-o','json')).metadata
  const grant={id:randomUUID(),definition:saved.reference,consumer,image:pin,requirement,kind:'postgresql',binding,
    allocation:randomUUID(),access:'readWrite',host:service.name,serviceUid:service.uid,serviceVersion:service.resourceVersion}
  create({kind:'Secret',metadata:{name:'pb-binding-'+grant.id.replaceAll('-','')},immutable:true,
    stringData:{USER:'orders',PASSWORD:password,DATABASE:'orders'}})
  k.run('patch','configmap','packboat-target','--type=merge','-p',JSON.stringify({data:{'bindings.json':JSON.stringify([grant])}}))
  return grant
}

export async function proveGallery({page,org,url,read,post,submit,screen,current,deploy,button,field,password,directory,kubernetes:k,until,docker}) {
  const values=[password]
  const redacted=doc=>assert.ok(values.every(v=>!JSON.stringify(doc).includes(v)),'Deployment input leaked')
  const combo=name=>page.getByRole('combobox',{name,exact:true})
  const tile=name=>page.locator('.pg-choices').getByRole('button',{name:new RegExp('^'+name)})
  page.setDefaultTimeout(30000)
  try {
    await page.setViewportSize({width:1440,height:950})
    await screen('gallery')
    await field('Find a service').fill('unknown protocol')
    await page.getByText(/No matching services/).waitFor()
    await field('Find a service').fill('')
    await tile('Redis').press('Enter')
    await combo('Launch profile').selectOption('1')
    await page.getByText('Image and interfaces',{exact:true}).click()
    await page.getByText('CACHE_MB = 128',{exact:true}).waitFor()
    await button('Deploy service').press('Enter')
    assert.equal(await field('Memory limit in MB').inputValue(),'128')
    await page.goto(url)
    await tile('PostgreSQL').click()
    await button('Deploy service').click()
    assert.equal(await combo('Provider').inputValue(),'postgresql')
    await page.goto(url.replace('application=gallery','application=design'))
    await page.getByRole('link',{name:'Service gallery',exact:true}).press('Enter')
    await tile('Orders API').press('Enter')
    await page.setViewportSize({width:375,height:840})
    await screen('gallery-narrow')
    await page.setViewportSize({width:1440,height:950})
    await button('Add to design').click()
    await page.getByText('Connected to postgres',{exact:true}).waitFor()
    await field('Application name').fill('Orders')
    await button('Service gallery').click()
    await button('Back to design').click()
    assert.equal(await field('Application name').inputValue(),'Orders')
    const ports=await page.locator('.pc-wire').evaluateAll(nodes=>nodes.map(n=>n.getBoundingClientRect().toJSON()))
    assert.equal(ports.length,5)
    for (const [i,a] of ports.entries()) for (const b of ports.slice(i+1))
      assert.ok(a.right<=b.left || a.left>=b.right || a.bottom<=b.top || a.top>=b.bottom,'Overlapping port labels')
    await screen('gallery-design')
    // The gallery has no field for a complete connection string, so ask for one on the way to the server.
    await page.route('**/definitions',async route=>{
      const data=route.request().postDataJSON()
      data.definition.connections.find(e=>e.binding).binding.connectionString='Site__Connection'
      await route.continue({postData:JSON.stringify(data)})
    },{times:1})
    const saved=await submit('Save version','/definitions')
    const {consumer,binding}=saved.definition.connections.find(e=>e.binding)
    assert.equal(binding.connectionString,'Site__Connection')
    assert.equal(saved.definition.services.length,4)
    assert.equal(saved.definition.connections.length,9)
    assert.equal(saved.definition.resources[0].kind,'postgresql')
    const secrets=saved.definition.services.flatMap(s=>s.settings.filter(v=>v.secret))
    assert.equal(secrets.length,6)
    assert(secrets.every(v=>v.value===null))
    const path='/definitions/'+saved.reference.id+'/'+saved.reference.version
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    await page.reload()
    await button('Set up deployment').press('Enter')
    await combo('Database server').selectOption('dedicated')
    await field('Resource name').fill('orders-store')
    await field('Administrator password').fill(password)
    assert(await button('Review deployment').isDisabled())
    await button('Generate connection passwords').press('Enter')
    const generated=await page.locator('input[placeholder="Enter secret"]').evaluateAll(fields=>fields.map(f=>f.value))
    assert.equal(generated.length,6)
    assert.equal(new Set(generated).size,2)
    assert(generated.every(v=>v.length===32))
    values.push(...generated)
    await screen('gallery-inputs')
    const inputs=page.waitForRequest(r=>r.url().endsWith(path+'/review') && r.method()==='POST')
    const review=await submit('Review deployment',path+'/review')
    const assignments=(await inputs).postDataJSON()
    redacted([review,saved])
    await screen('gallery-review')
    // Bypass the visual picker to prove the server enforces the same compatibility rules.
    const incompatible=structuredClone(saved.definition)
    incompatible.name='Incorrect broker'
    for(const edge of incompatible.connections.filter(e=>e.variable.startsWith('Broker__'))) {
      edge.provider='redis';edge.port=6379
    }
    const invalid=await post('/definitions',{definition:incompatible})
    if(invalid.ok()) {
      const bad=await invalid.json()
      const response=await post('/definitions/'+bad.reference.id+'/1/review',assignments)
      assert.equal(response.status(),400)
      assert.match(await response.text(),/Requires AMQP/)
    } else assert.equal(invalid.status(),400)
    console.log('Verified incompatible broker rejection, profile settings, secrets, narrow view and saved graph')
    await deploy(review)
    const app=review.application
    const container=service=>'packboat-'+org.replaceAll('-','')+'-svc-'+service+'-'+app.members.find(m=>m.service===service).launch.id.replaceAll('-','')
    const origin='http://127.0.0.1:'+(await current('orders-api')).hostPort
    const get=async(origin,path)=>{const r=await page.request.get(origin+path,{timeout:4000});assert.ok(r.ok());return r.json()}
    const place=async(origin,item,target)=>{
      const tab=await page.context().newPage()
      try {
        await tab.goto(origin)
        await tab.getByLabel('Item').fill(item)
        const placed=tab.waitForResponse(r=>r.request().method()==='POST' && r.url().endsWith('/orders'))
        await tab.getByRole('button',{name:'Place order'}).click()
        const response=await placed
        assert.equal(response.status(),201)
        const {id}=await response.json()
        assert.ok((await get(origin,'/orders')).some(o=>o.id===id && o.item===item))
        await until(async()=>{const hit=await get(origin,'/orders/'+id);return hit.source==='Redis' && hit.item===item},'Worker did not populate Redis')
        await tab.getByRole('listitem').filter({hasText:item}).getByText(/Worker processed/).waitFor()
        await tab.screenshot({path:resolve(directory,'gallery-'+target+'-order.png')})
        return id
      } finally {await tab.close()}
    }
    await until(async()=> (await page.request.get(origin+'/ready',{timeout:3000})).ok(),'Waiting for Orders API')
    const first=await place(origin,'Brass compass','docker')
    assert.ok(docker('logs',container('orders-worker')).includes(first))
    const env=Object.fromEntries(JSON.parse(docker('inspect','--format','{{json .Config.Env}}',container(consumer))).map(v=>[v.slice(0,v.indexOf('=')),v.slice(v.indexOf('=')+1)]))
    const part=name=>env[binding.prefix+name]
    assert.equal(env.Site__Connection,`Host=${part('HOST')};Database=${part('DATABASE')};Username=${part('USER')};Password=${part('PASSWORD')}`)
    values.push(part('PASSWORD'))
    redacted(await read('/applications'))
    const store=container('orders-store')
    const db=app.connections.find(e=>e.binding).binding.database
    assert.equal(docker('exec',store,'psql','-U','administrator','-d',db,'-Atc','SELECT count(*) FROM orders'),'1')
    docker('restart',store,container('redis'))
    await until(async()=> (await get(origin,'/orders/'+first)).source==='PostgreSQL','Expected persistent order after clearing Redis')
    const second=await place(origin,'Ship bell','restart')
    const receipt={version:saved.reference,images:saved.definition.services.map(s=>({service:s.name,digest:s.image.digest})),
      docker:{first,second,cacheMissAfterRestart:true},incompatibleBrokerRejected:true}
    console.log('Docker · order persisted, broker delivered, worker cached, PostgreSQL and Redis restarted, new order processed')
    if(k) {
      for (const m of app.members.filter(m=>!m.resourceKind)) k.preload(m.launch.source)
      const grant=database(k,saved,values)
      await page.goto(url.replace('application=gallery','application=deploy-'+saved.reference.id+'-1'))
      await combo('Deployment target').selectOption('kubernetes')
      await combo('Database access').selectOption(grant.id)
      await button('Generate connection passwords').click()
      const fresh=await page.locator('input[placeholder="Enter secret"]').evaluateAll(fields=>fields.map(f=>f.value))
      assert.equal(new Set(fresh).size,2)
      assert(fresh.every(v=>!generated.includes(v)))
      values.push(...fresh)
      const suffix='?target=kubernetes'
      const plan=await submit('Review deployment',path+'/review'+suffix)
      assert.deepEqual(plan.application.definition,saved.reference)
      assert.equal(plan.application.members.length,4)
      for(const m of plan.application.members)
        assert.equal(m.launch.source.digest,app.members.find(n=>n.service===m.service).launch.source.digest)
      await screen('gallery-namespace')
      const result=await submit('Deploy application',suffix)
      await until(async()=> (await read('/applications'+suffix)).some(a=>a.receipt.application.id===result.application.id && a.status==='Ready'),'Kubernetes readiness',145000)
      redacted([plan,result,k.run('get','pods','-o','json')])
      const svc=n=>result.application.members.find(m=>m.service===n).networkName
      const endpoint=await k.forward(svc('orders-api'))
      assert.deepEqual(await get(endpoint,'/orders'),[])
      const id=await place(endpoint,'Sailcloth','kubernetes')
      assert(k.run('logs',svc('orders-worker')).includes(id))
      assert.equal(k.run('exec','store','--','psql','-U','postgres','-d','orders','-Atc','SELECT count(*) FROM orders'),'1')
      assert.equal((await get(origin,'/orders')).length,2)
      // A disposable cache must recover without affecting the operator's database or the Docker copy.
      const redis=svc('redis')
      const restarts=()=>Number(k.run('get','pod',redis,'-o','jsonpath={.status.containerStatuses[0].restartCount}'))
      const previous=restarts()
      k.run('exec',redis,'--','sh','-ec','REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli shutdown nosave')
      await until(async()=>restarts()>previous,'Waiting for the cache to restart',90000)
      await until(async()=> (await get(endpoint,'/orders/'+id)).source==='PostgreSQL','Expected a Kubernetes cache miss')
      const next=await place(endpoint,'Deck light','kubernetes-restart')
      assert(k.run('logs',svc('orders-worker')).includes(next))
      assert.equal((await get(origin,'/orders')).length,2)
      receipt.kubernetes={id,next,independentDatabase:true,cacheMissAfterRestart:true}
      console.log('Kubernetes · same version and digests, separate grant, event, cache hit and restart recovery')
    }
    for (const name of ['Runner','Portal']) redacted(await readFile(resolve(directory,name+'.log'),'utf8'))
    await writeFile(resolve(directory,'gallery-result.json'),JSON.stringify(receipt,null,2))
  } catch(error) {
    await page.screenshot({path:resolve(directory,'gallery-failure.png'),fullPage:true}).catch(()=>{})
    console.log('Gallery state', (await screenText(page)).slice(-800))
    throw error
  }
}
