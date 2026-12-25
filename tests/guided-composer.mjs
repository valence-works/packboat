import { screenText } from './browser.mjs'
import assert from 'node:assert/strict'
import { randomBytes, randomUUID } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

async function prepare(source,org,directory,docker,localImages) {
  assert.match(source.registry,/^127\.0\.0\.1:\d+$/)
  assert.equal(source.namespace,'packboat/external/'+org.replaceAll('-',''))
  const descriptions = JSON.parse(await readFile(new URL('../samples/guided-composer/descriptions.json',import.meta.url)))
  const reference = process.argv.includes('--catalog-composer') ?
    JSON.parse(await readFile(new URL('../samples/guided-composer/order-descriptors.json',import.meta.url))) : []
  for (const item of [...descriptions,...reference].filter(d=>!d.resource)) {
    const repository = source.namespace+'/'+item.service
    const tag = source.registry+'/'+repository+':pilot'
    localImages.push(tag)
    const args = reference.includes(item) ? ['--target',item.service,'-f','samples/guided-composer/Order.Dockerfile','samples'] :
      item.service==='harbor-notes' ? ['samples/harbor-notes'] : ['--target',item.service,'samples/guided-composer']
    docker('build','--pull=false','--provenance=false','-t',tag,...args)
    docker('push',tag)
    const manifest = await fetch('http://'+source.registry+'/v2/'+repository+'/manifests/pilot',{
      method:'HEAD',headers:{Accept:'application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'}
    })
    assert.equal(manifest.status,200)
    const digest = manifest.headers.get('docker-content-digest')
    assert.match(digest,/^sha256:[a-f0-9]{64}$/)
    Object.assign(item,{registry:source.registry,repository,digest})
    console.log(item.service,digest)
  }
  const file = resolve(directory,org.replaceAll('-','')+'.json')
  await writeFile(file,JSON.stringify(descriptions))
  return {file,descriptions,reference}
}

export async function guidedComposer({owner,kubernetes,org,portalUrl,directory,docker,containers,localImages,volumes,until,login}) {
  const page = await owner.context.newPage()
  const root = portalUrl+'/api/orgs/'+org+'/runtime'
  const read = async path => (await page.request.get(root+path)).json()
  const post = (path,data) => page.request.post(root+'/applications'+path,{data,headers:{'X-CSRF':owner.csrfToken}})
  const source = (await read('/sources')).sources.find(s=>s.id==='local')
  const gallery=process.argv.includes('--service-gallery')
  const {file,descriptions,reference} = gallery
    ? await (await import('../samples/orders/install.mjs')).install({source,org,directory,docker,localImages})
    : await prepare(source,org,directory,docker,localImages)
  const compose = portalUrl+'/?view=applications&application=compose&organization='+org
  const catalog = (await read('/sources')).composer
  assert.equal(catalog.length,gallery?5:6)
  const button = name => page.getByRole('button',{name,exact:true})
  const field = name => page.getByLabel(name,{exact:true})
  const password = randomBytes(18).toString('hex')
  const screen = async name => {
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
    await page.screenshot({path:resolve(directory,name+'.png'),fullPage:true})
  }
  const submit = async (label,path) => {
    const response = page.waitForResponse(r=>r.url()===root+'/applications'+path && r.request().method()==='POST')
    await button(label).click()
    const result = await response
    const text = await result.text()
    assert.ok(!text.includes(password))
    assert.ok(result.ok(),label+' '+result.status()+' '+text.slice(0,200))
    return JSON.parse(text)
  }
  const current = async name => (await read('/services/'+name+'/berth')).run
  async function deploy(review) {
    const app = review.application
    for (const m of app.members) {
      containers.push('packboat-'+org.replaceAll('-','')+'-svc-'+m.service+'-'+m.launch.id.replaceAll('-',''))
      const volume = m.launch.source.container.volume
      if (volume) volumes.push({name:'packboat-'+org.replaceAll('-','')+'-data-'+volume.name,org,id:volume.id,template:'registry-image'})
    }
    await submit('Deploy application','')
    const observed = await until(async ()=>{
      const o = (await read('/applications')).find(a=>a.receipt.application.id===app.id)
      return ['Running','Ready','Failed','Recovery'].includes(o?.status) && o
    },'Waiting for '+app.name)
    assert.ok(['Running','Ready'].includes(observed.status),observed.receipt.error ?? observed.status)
    assert.deepEqual(observed.receipt.application.members.map(m=>m.launch.source.sourceDigest),app.members.map(m=>m.launch.source.sourceDigest))
  }
  page.setDefaultTimeout(15000)
  try {
    if (gallery) {
      const url=compose.replace('application=compose','application=gallery')
      await page.goto(url)
      await page.getByRole('heading',{name:'Orders API'}).waitFor()
      if (process.argv.includes('--keep-preview')) {
        await screen('gallery-preview')
        console.log('Packboat preview',url,'Logs',directory)
        await new Promise(resolve=>{process.once('SIGINT',resolve);process.once('SIGTERM',resolve)})
        return
      }
      const { proveGallery } = await import('./service-gallery.mjs')
      return await proveGallery({page,org,url,read,post,submit,screen,current,deploy,button,field,password,directory,kubernetes,until,docker})
    }
    await page.goto(compose)
    await button('Harbor Notes').waitFor()
    if (reference.length) {
      const { proveCatalog } = await import('./catalog-composer.mjs')
      const context={reference,page,source,read,post,submit,screen,current,deploy,button,field,password,directory,kubernetes,until}
      const original=await proveCatalog(context)
      if (kubernetes) {
        const {proveHarborSupply}=await import('./harbor-supply.mjs')
        return await proveHarborSupply({...context,original,compose})
      }
      if (!process.argv.includes('--keep-preview')) return
    }
    if (process.argv.includes('--keep-preview')) {
      const fresh = await login('pilot-owner@example.invalid',compose)
      if (!fresh.page.url().includes('application=compose')) await fresh.page.goto(compose)
      await fresh.page.getByRole('button',{name:'Harbor Notes',exact:true}).waitFor()
      await fresh.context.close()
      assert.equal((await read('/applications')).length,0)
      console.log('Packboat preview',compose,'\nLogs',directory)
      await new Promise(resolve=>{process.once('SIGINT',resolve);process.once('SIGTERM',resolve)})
      return
    }
    // Inspect by tag in the quick editor. Only the exact resolved image gets guidance.
    const quick = compose.replace('application=compose','application=image')
    const altered = structuredClone(descriptions)
    altered.find(d=>d.service==='orders').digest='sha256:'+'0'.repeat(64)
    const quickCheck = async match => {
      await page.goto(quick)
      await page.getByRole('combobox',{name:'Registry',exact:true}).selectOption('local')
      await field('Image').fill('orders:pilot')
      await submit('Inspect','/inspect')
      await page.getByText(/· .*TCP port/).first().waitFor()
      const open = button('Choose provider for Order events')
      if (match) {
        await open.press('Enter')
        await button('Add Mosquitto').waitFor()
        await button('Back to service').click()
        await button('+ Add variable').click()
        await field('Variable name 1').fill('BROKER_HOST')
        await field('Variable value 1').fill('custom-value')
        await button('Choose provider').click()
        await submit('Add Mosquitto','/inspect')
        await page.getByText(/Your settings were kept/).waitFor()
        await button('Back to service').click()
        assert.equal(await field('Variable value 1').inputValue(),'custom-value')
      } else assert.equal(await open.count(),0)
    }
    await writeFile(file,JSON.stringify(altered))
    await quickCheck(false)
    await writeFile(file,JSON.stringify(descriptions))
    await quickCheck(true)
    console.log('Digest-specific manual inspection, keyboard navigation and retained authored inputs passed')
    await page.goto(compose)
    await field('Application name').fill('Guided notes')
    await submit('Harbor Notes','/inspect')
    await button('Deploy…').click()
    await page.getByText('Connect harbor-notes to Document database before deploying.').waitFor()
    await page.getByText('Why other providers don’t fit').click()
    await page.getByText(/Offers MQTT 5/).first().waitFor()
    await screen('notes-needs')
    await button('Add MongoDB').press('Enter')
    const saved = await submit('Save version','/definitions')
    assert.deepEqual(saved.definition.resources,[{name:'documents',kind:'mongodb'}])
    assert.equal(saved.definition.connections[0].binding.prefix,'MONGO_')
    await page.getByText('Saved version 1',{exact:true}).waitFor()
    await page.reload()
    await page.getByText('Connected to documents',{exact:true}).waitFor()
    await button('Deploy…').click()
    await page.getByRole('combobox',{name:'Database server'}).selectOption('dedicated')
    await field('Resource name').fill('notes-data')
    await field('Administrator password').fill(password)
    const review = await submit('Review deployment','/definitions/'+saved.reference.id+'/1/review')
    assert.equal(review.application.members[0].resourceKind,'mongodb')
    await deploy(review)
    const origin = 'http://127.0.0.1:'+(await current('harbor-notes')).hostPort
    const note = randomUUID()
    await until(async ()=>(await fetch(origin+'/notes')).ok,'Notes ready')
    const write = await fetch(origin+'/notes',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({text:note})})
    assert.equal(write.status,200)
    assert.equal((await (await fetch(origin+'/notes')).json()).rows[0].text,note)
    console.log('Harbor Notes · reopened version, private MongoDB write and read passed')
    await brokers()
  } catch (error) {
    await page.screenshot({path:resolve(directory,'guided-failure.png'),fullPage:true}).catch(()=>{})
    console.error((await screenText(page)).replaceAll(password,'[hidden]').slice(0,1200))
    throw error
  } finally {await page.close()}
  async function brokers() {
    const service = name => {
      const row = descriptions.find(d=>d.service===name)
      return {service:name,image:{sourceId:source.id,repository:row.repository,reference:row.digest,container:{restart:'no',variables:[]}}}
    }
    const wire = (consumer,provider,port=1883)=>[
      {consumer,provider,port,variable:'BROKER_HOST',format:'host'},
      {consumer,provider,port,variable:'BROKER_PORT',format:'port'}
    ]
    const reject = async (names,connections,pattern)=>{
      const result = await post('/review',{name:'Invalid',services:names.map(service),connections})
      assert.equal(result.status(),400)
      assert.match((await result.json()).error,pattern)
    }
    await reject(['orders'],[],/needs Order events/)
    await reject(['orders','shipping','mosquitto'],[...wire('orders','shipping'),...wire('shipping','mosquitto')],/verified provider/)
    await reject(['orders','mosquitto'],wire('orders','mosquitto',8883),/connection inputs/)
    await reject(['orders','shipping','mosquitto','emqx'],[...wire('orders','mosquitto'),...wire('shipping','emqx')],/shared connection/)
    console.log('Review rejected missing, wrong role, wrong port and split broker')
    for (const broker of ['Mosquitto','EMQX']) {
      const slug = broker.toLowerCase()
      await page.goto(compose)
      await field('Application name').fill('Events on '+broker)
      await submit('Orders publisher','/inspect')
      await submit('Shipping subscriber','/inspect')
      await button('Choose provider').first().press('Enter')
      await button('Add Mosquitto').waitFor()
      await button('Add EMQX').waitFor()
      await page.setViewportSize({width:375,height:812})
      await screen('provider-picker-narrow')
      await page.setViewportSize({width:1440,height:960})
      await screen('provider-picker')
      await submit('Add '+broker,'/inspect')
      await button('Choose provider').click()
      await button('Use '+slug).click()
      await page.getByText('Connected to '+slug).nth(1).waitFor()
      await page.getByText('3 services · 2 connections').waitFor()
      await screen('connected-'+slug)
      await page.getByRole('button',{name:/ needs /}).first().click()
      await button('Disconnect').click()
      await button('Choose provider').click()
      await button('Use '+slug).click()
      assert.equal(await page.locator('.pc-node').count(),3)
      let version
      if (broker==='Mosquitto') {
        version = await submit('Save version','/definitions')
        await page.getByText('Saved version 1',{exact:true}).waitFor()
        await page.reload()
        await page.getByText('Connected to '+slug).nth(1).waitFor()
        await button('Deploy…').click()
      } else version = await submit('Deploy…','/definitions')
      const path = '/definitions/'+version.reference.id+'/1/review'
      let review = await submit('Review deployment',path)
      assert.equal(review.application.members.length,3)
      assert.equal(review.application.members[0].service,slug)
      assert.ok(review.application.members.every(m=>!m.launch.containerPort))
      for (const consumer of ['orders','shipping']) {
        for (const edge of wire(consumer,slug)) assert.ok(review.application.connections.some(e=>
          Object.keys(edge).every(key=>e[key]===edge[key])))
      }
      if (broker==='Mosquitto') {
        const reduced = structuredClone(descriptions)
        reduced.find(d=>d.service===slug).offer.features=['QoS 1']
        await writeFile(file,JSON.stringify(reduced))
        const choices = (await read('/sources')).composer.find(d=>d.image.service==='orders').choices
        assert.match(choices.find(c=>c.service===slug).reason,/retained messages/)
        assert.equal((await post('',{ticket:review.ticket})).status(),409)
        await reject(['orders',slug],wire('orders',slug),/retained messages/)
        await writeFile(file,JSON.stringify(descriptions))
        await button('Back to inputs').click()
        review=await submit('Review deployment',path)
      }
      await deploy(review)
      const subscriber = (await current('shipping')).containerId
      await until(()=>docker('logs',subscriber).includes('1:0:orders/placed/v1:order-17'),'Subscriber did not receive a QoS 1 order')
      const retained = docker('exec',subscriber,'sh','-ec',
        'mosquitto_sub -h "$BROKER_HOST" -p "$BROKER_PORT" -V mqttv5 -t orders/placed/v1 -q 1 -C 1 -W 10 -F "%q:%r:%t:%p"')
      assert.equal(retained,'1:1:orders/placed/v1:order-17')
      console.log(broker,'· live delivery and retained replay at QoS 1 passed')
      await button('Remove application').click()
      await submit('Confirm removal','/'+review.application.id+'/remove')
      await until(async ()=>!(await read('/applications')).some(o=>o.receipt.application.id===review.application.id),'Removing '+broker)
    }
  }
}
