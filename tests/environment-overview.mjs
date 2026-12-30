import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { join } from 'node:path'
import { clickBeside } from './browser.mjs'
import { environmentViewports, verifyEnvironmentSelection } from './environment-selection.mjs'

export async function verifyEnvironmentOverview({owner, developer, outsider, portalUrl, directory, organizationId, service}) {
  const api = portalUrl + '/api/orgs/' + organizationId + '/system'
  const headers = { 'X-CSRF': owner.csrfToken }
  const isolatedId = randomUUID()
  const created = await owner.context.request.put(api + '/environments/' + isolatedId, {
    headers,data:{name:'Empty sandbox',expectedRevision:0},
  })
  assert.equal(created.status(),201)
  const repeated = await owner.context.request.put(api + '/environments/' + isolatedId, {
    headers,data:{name:'Empty sandbox',expectedRevision:0},
  })
  assert.equal(repeated.status(),200)
  assert.equal((await repeated.json()).id,isolatedId)
  const response = await developer.context.request.get(api)
  assert.equal(response.status(),200)
  const data = await response.json()
  const staging = data.environments.find(row=>row.name==='Staging')
  const placement = data.placements.find(row=>row.environmentId===staging.id && row.serviceId===service.id)
  assert.ok(placement)
  const credential = await developer.context.storageState()
  for (const viewport of environmentViewports) {
    const reloadContext = await developer.context.browser().newContext({
      baseURL: portalUrl,
      storageState: { ...credential, origins: [] },
      viewport: { width: viewport.width, height: viewport.height },
      isMobile: viewport.isMobile,
      hasTouch: viewport.hasTouch,
    })
    try {
      const writes = []
      await reloadContext.route('**/api/**', route => {
        const method = route.request().method()
        if (['GET', 'HEAD', 'OPTIONS'].includes(method)) return route.continue()
        writes.push(method)
        return route.abort()
      })
      await verifyEnvironmentSelection(await reloadContext.newPage(), {
        organizationId, environment: { id: isolatedId, name: 'Empty sandbox' }, viewport,
      })
      assert.deepEqual(writes, [])
    } finally {
      await reloadContext.close()
    }
  }
  console.log('Environment selection survived reload at 1440 px and at 320 px with touch emulation.')
  const context = await developer.context.browser().newContext({storageState:{...credential,origins:[]},
    viewport:{width:1440,height:940},reducedMotion:'reduce'})
  const page = await context.newPage()
  const writes = [], errors = []
  page.on('request',req=>{
    if (new URL(req.url()).pathname.startsWith('/api/') && !['GET','HEAD','OPTIONS'].includes(req.method())) writes.push(req.method())
  })
  page.on('pageerror',error=>errors.push(error.message))
  const href = (view, params={}) => portalUrl + '/?' + new URLSearchParams({view,organization:organizationId,...params})
  const screen = page.getByRole('region',{name:'Environments',exact:true})
  const cards = screen.getByRole('list',{name:'Configured environments'})
  const table = page.getByRole('table',{name:'Configured environments'})
  const search = screen.getByRole('searchbox',{name:'Search environments'})
  const filter = screen.getByRole('combobox',{name:'Applications and services'})
  const inspector = screen.getByRole('complementary',{name:'Dependency inspector'})
  const stagingHeading = inspector.getByRole('heading',{name:staging.name,exact:true})
  const rail = page.getByRole('navigation',{name:'Packboat'})
  const snapshot = (name,fullPage=true) => page.screenshot({path:join(directory,'environments-'+name+'.png'),fullPage,animations:'disabled'})
  const focusIs = locator => locator.evaluate(el=>el===document.activeElement)
  async function pressLink(locator) {
    await locator.focus()
    await page.keyboard.press('Enter')
  }
  async function assertContrast(selector, minimum) {
    const ratio = await page.locator(selector).first().evaluate(element=>{
      const color = value => value.match(/[\d.]+/g).slice(0,3).map(Number)
      const luminance = value => color(value).map(v=>{
        const s=v/255
        return s<=.04045?s/12.92:((s+.055)/1.055)**2.4
      }).reduce((sum,v,i)=>sum+v*[.2126,.7152,.0722][i],0)
      const {color:fg,backgroundColor:bg}=getComputedStyle(element)
      const [bright,dark]=[luminance(fg),luminance(bg)].sort((a,b)=>b-a)
      return (bright+.05)/(dark+.05)
    })
    assert.ok(ratio>=minimum,selector+' contrast '+ratio)
  }
  try {
    await page.goto(href('projects'))
    await pressLink(page.getByRole('navigation',{name:'Packboat'}).getByRole('link',{name:'Environments',exact:true}))
    await screen.getByRole('heading',{name:'Environments',exact:true}).waitFor()
    await cards.getByRole('link',{name:'Open environment Empty sandbox',exact:true}).waitFor()
    assert.equal(await screen.getByRole('link',{name:'Configure environments and services'}).count(),0)
    assert.equal(await cards.getByRole('listitem').count(),data.environments.length)
    assert.equal(await cards.getByText('Unavailable',{exact:true}).count(),data.environments.length)
    assert.equal(await cards.locator('img[alt=""]').count(),data.environments.length)
    await assertContrast('.env-card .primary',4.5)
    await search.focus()
    await snapshot('cards',false)
    // The whole card opens the environment, and so does the whole row in the table.
    await clickBeside(cards.getByRole('listitem').filter({has:page.getByRole('heading',{name:'Staging',exact:true})}))
    await stagingHeading.waitFor()
    await page.goBack()
    await inspector.waitFor({state:'detached'})
    const tableControl = screen.getByRole('button',{name:'Table',exact:true})
    await tableControl.focus()
    await page.keyboard.press('Enter')
    await table.waitFor()
    assert.equal(await tableControl.getAttribute('aria-pressed'),'true')
    assert.ok(await focusIs(tableControl))
    const row = table.getByRole('row').filter({has:page.getByRole('rowheader',{name:/Staging/})})
    assert.equal(await row.getByRole('cell').first().textContent(),String(data.placements.filter(p=>p.environmentId===staging.id).length))
    await row.click({position:{x:(await row.boundingBox()).width-7,y:7}})
    await stagingHeading.waitFor()
    await page.goBack()
    await inspector.waitFor({state:'detached'})
    const production = data.environments.find(row=>row.name==='Production')
    await pressLink(table.getByRole('link',{name:'View map for Production'}))
    const map = page.getByRole('region',{name:'Business map',exact:true})
    await map.getByRole('complementary',{name:'Dependency inspector'}).getByRole('heading',{name:production.name,exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('mapEnvironment'),production.id)
    await page.goBack()
    await table.waitFor()
    await search.focus()
    await page.keyboard.type('stag')
    await screen.getByText('1 of '+data.environments.length+' environments',{exact:true}).waitFor()
    assert.ok(await focusIs(search))
    await filter.focus()
    await page.keyboard.press('w')
    await page.keyboard.press('w')
    assert.equal(await filter.inputValue(),'without')
    await screen.getByRole('heading',{name:'No matching environments'}).waitFor()
    await pressLink(screen.getByRole('button',{name:'Clear filters'}))
    assert.ok(await focusIs(search))
    assert.equal(await search.inputValue(),'')
    await pressLink(table.getByRole('link',{name:'Staging',exact:true}))
    await stagingHeading.waitFor()
    assert.ok(await focusIs(stagingHeading))
    assert.equal(new URL(page.url()).searchParams.get('mapEnvironment'),staging.id)
    assert.equal(new URL(page.url()).searchParams.get('mapNode'),'environment:'+staging.id)
    const selection = page.url()
    await snapshot('table-inspector')
    await page.goBack()
    await inspector.waitFor({state:'detached'})
    await page.goForward()
    await stagingHeading.waitFor()
    assert.equal(page.url(),selection)
    const historyLength = await page.evaluate(()=>history.length)
    await pressLink(rail.getByRole('link',{name:'Environments',exact:true}))
    assert.equal(page.url(),selection)
    assert.equal(await page.evaluate(()=>history.length),historyLength)
    await search.fill('production')
    await screen.getByText('The selected environment is outside the filtered results.').waitFor()
    await stagingHeading.waitFor()
    await page.reload()
    await stagingHeading.waitFor()
    assert.equal(await search.inputValue(),'production')
    await filter.selectOption('with')
    assert.equal(await filter.inputValue(),'with')
    await page.goBack()
    assert.equal(await filter.inputValue(),'')
    await page.goForward()
    assert.equal(await filter.inputValue(),'with')
    for (const width of [768,320]) {
      await page.setViewportSize({width,height:900})
      await table.waitFor()
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth+1), 'Environment table overflowed at '+width)
      if (width===768) {
        await page.evaluate(async () => {
          window.scrollTo(0,0)
          await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))
        })
        await snapshot('tablet-table',false)
      }
      if (width===320) {
        const menu = page.getByRole('button',{name:'Menu',exact:true})
        await menu.click()
        await page.getByLabel('Appearance').selectOption('dark')
        await page.getByLabel('Appearance').press('Escape')
        await page.getByLabel('Appearance').waitFor({state:'hidden'})
        assert.ok(await focusIs(menu))
        await assertContrast('.env-table thead th',4.5)
        for (const link of await table.getByRole('link').all()) {
          assert.ok((await link.boundingBox()).height>=24,'Compact environment link target is shorter than 24px')
        }
        await page.evaluate(()=>window.scrollTo(0,0))
        await snapshot('compact-table')
      }
    }
    await pressLink(inspector.getByRole('link',{name:service.name+' · Staging',exact:true}))
    await inspector.getByText(placement.id,{exact:true}).waitFor()
    const resources = screen.getByRole('navigation',{name:'Resource views'})
    await pressLink(resources.getByRole('link',{name:'Business map',exact:true}))
    await map.getByRole('complementary',{name:'Dependency inspector'}).getByText(placement.id,{exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('mapEnvironment'),staging.id)
    assert.equal(await page.evaluate(()=>document.activeElement?.id),'workspace-main')
    await pressLink(map.getByRole('navigation',{name:'Resource views'}).getByRole('link',{name:'Environments',exact:true}))
    await inspector.getByText(placement.id,{exact:true}).waitFor()
    await page.goto(href('environments',{mapNode:'environment:'+staging.id}))
    await stagingHeading.waitFor()
    await pressLink(resources.getByRole('link',{name:'Business map',exact:true}))
    await map.getByRole('complementary',{name:'Dependency inspector'}).getByRole('heading',{name:staging.name,exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('mapEnvironment'),staging.id)
    await page.goto(href('environments',{mapEnvironment:randomUUID()}))
    await screen.getByRole('heading',{name:'Environment unavailable'}).waitFor()
    await pressLink(screen.getByRole('link',{name:'Clear resource selection'}))
    assert.ok(await focusIs(screen.getByRole('heading',{name:'Environments',exact:true})))
    const refresh = screen.getByRole('button',{name:'Refresh environments'})
    const reading = screen.getByRole('button',{name:'Reading environments…'})
    let releaseRead
    const heldRead = new Promise(resolve=>{ releaseRead=resolve })
    await context.route(api,async route=>{
      await heldRead
      await route.fulfill({status:503,body:'Unavailable'})
    })
    await pressLink(refresh)
    try {
      await reading.waitFor()
      assert.equal(await reading.getAttribute('aria-disabled'),'true')
      assert.ok(await focusIs(reading))
    } finally { releaseRead() }
    await screen.getByRole('alert').filter({hasText:'Showing the last successful read.'}).waitFor()
    assert.ok(await focusIs(refresh))
    await context.unroute(api)
    await pressLink(refresh)
    await screen.getByRole('alert').waitFor({state:'detached'})
    assert.ok(await focusIs(refresh))

    const otherPage = await outsider.context.newPage()
    try {
      await otherPage.goto(selection)
      await otherPage.getByRole('heading',{name:'Organization unavailable'}).waitFor()
      assert.equal(await otherPage.getByText(staging.id,{exact:true}).count(),0)
      await otherPage.goto(href('environments',{organization:outsider.project.organizationId}))
      await otherPage.getByRole('heading',{name:'No configured environments'}).waitFor()
    } finally { await otherPage.close() }

    const ownerPage = await owner.context.newPage()
    try {
      await ownerPage.goto(href('environments'))
      await ownerPage.getByRole('link',{name:'Configure environments and services'}).click()
      const form = ownerPage.getByRole('form',{name:'Environment identity'})
      await form.getByLabel('Environment name').fill('Review from directory')
      await form.getByRole('button',{name:'Create environment',exact:true}).click()
      await ownerPage.getByText('Environment saved.',{exact:true}).waitFor()
      await ownerPage.getByRole('navigation',{name:'Packboat'}).getByRole('link',{name:'Environments',exact:true}).click()
      await ownerPage.getByRole('link',{name:'Open environment Review from directory',exact:true}).waitFor()
    } finally { await ownerPage.close() }
    assert.deepEqual(writes,[])
    assert.deepEqual(errors,[])
    console.log('Environment directory: actual counts, cards/table, filtered selection, keyboard focus, reflow, contrast, bookmarks, scoped reads and existing owner actions passed. Zero inspection writes.')
  } finally { await context.close() }
}
