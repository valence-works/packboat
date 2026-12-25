import assert from 'node:assert/strict'
import {writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {retryNetworkChanges} from './browser.mjs'

export async function exercise({page,signIn,url,directory,read,post,send,visit,website,port,rootCA,pin,
  cafe,cycles,candidate,button,site,picture,confirm,about,until,chromium,restart,docker}) {
  await page.reload()
  await site('cycles').waitFor()
  const keep=process.argv.includes('--keep-preview')
  const browser=await chromium.launch({executablePath:process.env.PORTAL_BROWSER_EXECUTABLE || undefined,
    headless:!keep || !process.argv.includes('--show-preview'),
    handleSIGINT:!keep,handleSIGTERM:!keep,args:['--ignore-certificate-errors-spki-list='+pin,'--host-resolver-rules=MAP *.packboat.localhost 127.0.0.1']})
  try {
    const context=retryNetworkChanges(await browser.newContext())
    const menu=await context.newPage()
    const workshop=await context.newPage()
    await menu.goto(website('cafe'))
    await menu.getByText('Almond croissant').waitFor()
    await workshop.goto(website('cycles'))
    await workshop.getByLabel(/Adjust brakes/).check()
    await workshop.getByText('€ 55',{exact:true}).waitFor()
    await menu.screenshot({path:resolve(directory,'web-cafe.png')})
    await workshop.screenshot({path:resolve(directory,'web-cycles.png')})
    await page.setViewportSize({width:375,height:840})
    await picture('narrow')
    await page.setViewportSize({width:1410,height:990})
    if (keep) {
      const portal=await context.newPage()
      await portal.goto(new URL(url).origin)
      await signIn(portal,'pilot-owner@example.invalid')
      await portal.goto(url)
      await portal.getByRole('article',{name:'cycles website'}).waitFor()
      await portal.bringToFront()
      console.log('Packboat preview',url,'\nWebsites',website('cafe'),website('cycles'),'\nCA',rootCA,'\nLogs',directory)
      await new Promise(done=>{process.once('SIGINT',done);process.once('SIGTERM',done)})
      return
    }

    assert.equal((await visit('unknown')).status,404)
    assert.equal((await visit('cycles','/',{Host:'cafe.packboat.localhost:'+port})).status,421)
    const draft={action:'connect',label:'cafe',application:candidate.id,service:candidate.service}
    for (const label of ['cafe','Two','-bad','foo.bar','other:8000','*','', 'a'.repeat(64)])
      assert.equal((await post('/websites/review',{...draft,label})).status(),409)
    const before=(await read('/applications/websites')).sites.find(s=>s.label==='cafe')
    assert.equal((await post('/'+cafe.id+'/remove',{})).status(),409)
    const change={...draft,action:'switch',revision:before.revision}
    const stale=await send('/websites/review',change)
    assert.equal((await post('/websites',{ticket:'invalid'})).status(),400)
    // A previously healthy replacement must still pass admission after the review.
    docker('stop','-t','1',candidate.container)
    assert.equal((await post('/websites',{ticket:stale.ticket})).status(),409)
    await about('cafe',1)
    await about('cycles',1)
    docker('start',candidate.container)
    await until(async()=> (await read('/applications')).some(o=>o.receipt.application.id===candidate.id && o.status==='Ready'),'Candidate restart')
    await page.reload()
    await button('Switch deployment',site('cafe')).click()
    await button('Review website').click()
    await button('Confirm switch').waitFor()
    await picture('review')
    await button('Back').click()
    await button('Cancel').click()
    await about('cafe',1)
    await button('Switch deployment',site('cafe')).click()
    await confirm('switch')
    await menu.reload()
    await menu.getByText('Pistachio brioche').waitFor()
    await about('cafe',2)
    await about('cycles',1)
    assert.equal((await post('/'+cafe.id+'/remove',{})).status(),409)
    assert.equal((await post('/websites',{ticket:stale.ticket})).status(),409)
    await button('Roll back',site('cafe')).waitFor()
    await picture('switched')
    console.log('Candidate failure, collision, modified and stale review rejected. Café v2 served at the same HTTPS URL.')
    await restart()
    await about('cafe',2)
    await about('cycles',1)
    await page.reload()
    await button('Roll back',site('cafe')).press('Enter')
    await confirm('rollback')
    await menu.reload()
    await menu.getByText('Almond croissant').waitFor()
    await about('cafe',1)
    await about('cycles',1)
    docker('stop','-t','1',cafe.container)
    assert.equal((await visit('cafe')).status,503)
    await about('cycles',1)
    docker('start',cafe.container)
    await until(async()=> (await visit('cafe')).status===200,'Recover the same website after a Docker restart')
    await button('Release previous',site('cafe')).click()
    await confirm('retire')
    await about('cafe',1)
    await button('Disconnect',site('cafe')).click()
    await confirm('disconnect')
    await site('cafe').waitFor({state:'detached'})
    assert.equal((await visit('cafe')).status,404)
    const newReview=await send('/websites/review',{...draft,application:cafe.id,service:cafe.service})
    await send('/websites',{ticket:newReview.ticket})
    const after=(await read('/applications/websites')).sites.find(s=>s.label==='cafe')
    const off=await send('/websites/review',{...draft,action:'disconnect',revision:after.revision,application:cafe.id,service:cafe.service})
    await send('/websites',{ticket:off.ticket})
    assert.equal((await post('/websites',{ticket:newReview.ticket})).status(),409)
    for (const app of [cafe,candidate]) {
      await send('/'+app.id+'/remove',{})
      await until(async()=>!(await read('/applications')).some(o=>o.receipt.application.id===app.id),'Remove '+app.service)
      await about('cycles',1)
    }
    await workshop.reload()
    await workshop.getByRole('heading',{name:'Plan a tune-up.'}).waitFor()
    await writeFile(resolve(directory,'web-result.json'),JSON.stringify({
      origin:'*.packboat.localhost',port,applications:[cafe,candidate,cycles].map(({id,service,digest})=>({id,service,digest})),
      checks:['trusted TLS','host and query','unknown host','SNI mismatch','occupied label','stopped candidate','cancel',
        'other workspace denied','switch','stale review','runner restart','rollback','previous protected','stopped website',
        'Docker restart','release','disconnect','replayed connect','independent removal']
    },null,2))
    console.log('Runner restart, rollback, disconnect, replay rejection and independent removal passed')
  } finally {await browser.close()}
}
