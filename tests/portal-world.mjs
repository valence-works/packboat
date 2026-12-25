import { openMenu, openPage } from './navigation.mjs'
import assert from 'node:assert/strict'
import { join } from 'node:path'
import { writeFile } from 'node:fs/promises'

// Exercise in the real signed-in portal. Direct legacy links are compatibility cases, not the normal journey.
export async function provePortalWorld(context, project, portalUrl, directory, focused) {
  const org = project.organizationId
  const fresh = focused && await focused.freshOwner()
  const page = fresh?.page ?? await context.newPage()
  const writes = [], errors = [], reviews = []
  page.on('request', req => {
    const path = new URL(req.url()).pathname
    if (!path.startsWith('/api/') || ['GET', 'HEAD', 'OPTIONS'].includes(req.method())) return
    if (path.endsWith('/review') && path.includes('/runtime/templates/')) reviews.push(path)
    else writes.push(req.method() + ' ' + path)
  })
  page.on('pageerror', error => errors.push(error.message))
  const href = (view, query={}) => portalUrl + '/?' + new URLSearchParams({ view, organization:org, ...query })
  const params = () => new URL(page.url()).searchParams
  const top = page.getByRole('navigation', { name: 'Packboat', exact:true })
  const crumb = page.getByLabel('Current location')
  const areaNames = ['Applications','Build','Environments','Settings']
  const brand = page.locator('.pb-brand-link')
  const applications = page.getByRole('region',{name:'Applications',exact:true})
  const projects = page.getByRole('heading', {name:'Build',exact:true})
  const projectLink = page.getByRole('list', {name:'Services you build'}).getByRole('link',{name:project.name,exact:true})
  const projectHeading = page.getByRole('heading',{name:project.name,exact:true})
  async function press(link) {
    await link.focus()
    await page.keyboard.press('Enter')
  }
  // The menu closes after each choice on a narrow screen.
  async function pressMenu(link) {
    await openMenu(page)
    await press(link)
  }
  async function conventional() {
    assert.equal(await page.locator('.pb-world,.harbor-map,.workshop-berth-art svg').count(),0)
    assert.equal(await top.getByRole('link',{name:/^(World|Harbor)$/}).count(),0)
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Workspace overflowed')
  }
  async function capture(name) {
    if (!focused) return
    await page.evaluate(async () => {
      window.scrollTo(0,0)
      await Promise.all(Array.from(document.images, img => img.decode().catch(() => undefined)))
    })
    await page.screenshot({path:join(directory,'task-first-'+name+'.png'),animations:'disabled',fullPage:true})
  }
  try {
    if (!fresh) await page.goto(portalUrl)
    const actor = fresh ?? { context }
    const orgs = await (await actor.context.request.get(portalUrl+'/api/organizations')).json()
    const organization = orgs.find(value => value.id === org)
    assert.ok(organization)
    for (const width of [1440,320]) {
      await page.setViewportSize({width,height:width===320 ? 880 : 960})
      if (width === 320) await page.goto(portalUrl)
      await applications.getByRole('heading',{name:'Applications',exact:true}).waitFor()
      await conventional()
      await openMenu(page)
      assert.deepEqual(await top.locator('.pb-tree-area > a').allTextContents(),areaNames)
      for (const name of areaNames) assert.ok(await top.getByRole('link',{name,exact:true}).isVisible())
      await pressMenu(top.getByRole('link',{name:'Build',exact:true}))
      await projects.waitFor()
      assert.equal(params().get('view'),'projects')
      assert.equal(await page.title(),'Build · Packboat')
      await conventional()
      await capture('build-'+width)
      await press(projectLink)
      await projectHeading.waitFor()
      assert.equal(params().get('project'),project.id)
      await conventional()
      const tab = page.getByRole('navigation',{name:'Service pages'})
      await pressMenu(tab.getByRole('link',{name:'Build and publish',exact:true}))
      await page.getByRole('region',{name:'Build and publish',exact:true}).waitFor()
      await conventional()
      assert.equal(await page.getByRole('link',{name:/Show .* in Harbor/}).count(),0)
      await capture('build-and-publish-'+width)
      await page.reload()
      await page.getByRole('region',{name:'Build and publish',exact:true}).waitFor()
      await page.goBack()
      await openMenu(page)
      await tab.getByRole('link',{name:'Build plan',exact:true}).and(page.locator('[aria-current="page"]')).waitFor()
      await page.goForward()
      await page.getByRole('region',{name:'Build and publish',exact:true}).waitFor()
      await crumb.getByText(project.name,{exact:true}).waitFor()
      await pressMenu(top.getByRole('link',{name:'Environments',exact:true}))
      const environments = page.getByRole('region',{name:'Environments',exact:true})
      await environments.waitFor()
      assert.equal(await page.evaluate(()=>document.activeElement?.id),'workspace-main')
      await openMenu(page)
      await top.getByRole('link',{name:'Environments',exact:true}).and(page.locator('[aria-current="page"]')).waitFor()
      if (focused) {
        const staging = environments.getByRole('link',{name:'Open environment Staging',exact:true})
        await press(staging)
        await environments.getByRole('complementary',{name:'Dependency inspector'}).getByRole('heading',{name:'Staging',exact:true}).waitFor()
        const selected = page.url()
        assert.ok(params().get('mapEnvironment'))
        await page.reload()
        await environments.getByRole('complementary',{name:'Dependency inspector'}).getByRole('heading',{name:'Staging',exact:true}).waitFor()
        assert.equal(page.url(),selected)
      }
      await conventional()
      await capture('environments-'+width)
      const previous = page.url()
      await pressMenu(top.getByRole('link',{name:'Build',exact:true}))
      await projects.waitFor()
      assert.equal(params().get('view'),'projects')
      assert.equal(params().has('project'),false)
      await page.goBack()
      await environments.waitFor()
      assert.equal(page.url(),previous)
      await page.goForward()
      await projects.waitFor()
      await pressMenu(top.getByRole('link',{name:'Settings',exact:true}))
      await page.getByRole('heading',{name:'Package feeds',exact:true}).waitFor()
      assert.equal(params().get('view'),'feeds')
      await conventional()
      await capture('settings-'+width)
      await pressMenu(top.getByRole('link',{name:'Applications',exact:true}))
      await openMenu(page)
      assert.deepEqual(await top.locator('[data-area=applications] a').allTextContents(),['Applications','Deployments','Templates'])
      if (width === 1440) {
        // The small menu keeps the pages of an area one step from its icon.
        await page.getByRole('button',{name:'Make the menu small',exact:true}).click()
        const pages = top.locator('[data-area=applications] .pb-tree-pages')
        await page.reload()
        await page.getByRole('button',{name:'Show the full menu',exact:true}).waitFor()
        assert.equal(await pages.isVisible(),false)
        await top.getByRole('link',{name:'Applications',exact:true}).focus()
        await page.keyboard.press('Tab')
        assert.ok(await pages.getByRole('link',{name:'Deployments',exact:true}).evaluate(link => link === document.activeElement))
        await capture('small-menu')
        await page.keyboard.press('Escape')
        await pages.waitFor({state:'hidden'})
        assert.ok(await top.getByRole('link',{name:'Applications',exact:true}).evaluate(link => link === document.activeElement), 'The keyboard position was lost')
        // Choosing the page that is already open must not leave its panel over the content.
        await page.mouse.move(700,400)
        await page.keyboard.press('Tab')
        await page.keyboard.press('Shift+Tab')
        await pages.waitFor()
        await page.keyboard.press('Enter')
        await pages.waitFor({state:'hidden'})
        assert.equal(await page.evaluate(() => document.activeElement.id),'workspace-main')
        await page.getByRole('button',{name:'Show the full menu',exact:true}).click()
      }
      await pressMenu(top.getByRole('link',{name:'Templates',exact:true}))
      await page.getByRole('heading',{name:'Templates',exact:true}).waitFor()
      assert.equal(await page.getByRole('heading',{name:'Discover ingredients'}).count(),0)
      if (focused) {
        const arm64 = focused.docker('version','--format','{{.Server.Arch}}') === 'arm64'
        const app = arm64 ? 'Elsa Essentials Development' : 'Orchard'
        await press(page.getByRole('link',{name:arm64 ? 'Inspect Essentials template' : 'Inspect template',exact:true}))
        const stock = page.getByRole('region',{name:'Application template deployment'})
        const review = 'Review '+app+' deployment'
        await stock.getByRole('button',{name:review,exact:true}).press('Enter')
        await stock.getByRole('heading',{name:review,exact:true}).waitFor()
        await stock.getByRole('button',{name:'Confirm '+app+' deployment',exact:true}).waitFor()
        await conventional()
        await capture('stock-review-'+width)
        await press(stock.getByRole('button',{name:'Back to deployments',exact:true}))
        await page.getByRole('region',{name:'Organization deployment receipt'}).waitFor()
        await press(page.getByRole('link',{name:'Advanced standalone deployment',exact:true}))
        const registry = page.getByRole('region',{name:'Registry image deployment'})
        await registry.getByRole('heading',{name:'Deploy a registry image',exact:true}).waitFor()
        assert.equal(params().get('source'),'registry')
        await page.reload()
        await registry.getByLabel('Registry source').waitFor()
        await conventional()
        await capture('registry-inputs-'+width)
        await page.goBack()
        await page.getByRole('region',{name:'Organization deployment receipt'}).waitFor()
        await page.goForward()
        await registry.waitFor()
      }
      await press(brand)
      await applications.waitFor()
      assert.equal(params().get('view'),'applications')
      assert.equal(params().get('organization'),org)
      assert.equal(params().has('project'),false)
    }
    await page.setViewportSize({width:1440,height:960})
    await page.goto(href('marketplace',{project:project.id,catalog:'applications'}))
    await page.getByRole('heading',{name:'Templates',exact:true}).waitFor()
    await press(page.getByRole('link',{name:'Package library',exact:true}))
    await page.getByRole('heading',{name:'Package library',exact:true}).waitFor()
    assert.equal(params().get('project'),project.id)

    const discardedPreview = 'local-preview-only'
    await page.goto(href('world',{project:project.id,environment:discardedPreview}))
    await projectHeading.waitFor()
    assert.equal(params().has('view'),false)
    assert.equal(params().has('environment'),false)
    await conventional()
    await page.goto(href('world'))
    await projects.waitFor()
    assert.equal(params().get('view'),'projects')
    await conventional()
    await page.goto(href('harbor-review',{project:project.id,facility:'berth',berthTab:'history',zoom:145,study:'construction'}))
    const runtime = page.getByRole('region',{name:'Project runtime receipt',exact:true})
    await runtime.getByRole('heading',{name:'Local runtime'}).waitFor()
    assert.equal(params().get('view'),'project-runtime')
    assert.equal(params().get('project'),project.id)
    assert.equal(params().get('berthTab'),'history')
    assert.equal(params().has('zoom') || params().has('study'),false)
    const address = page.url()
    await page.reload()
    await runtime.waitFor()
    assert.equal(page.url(),address)
    await conventional()
    await press(brand)
    await applications.waitFor()
    await page.goBack()
    await runtime.waitFor()
    assert.equal(page.url(),address)
    await page.goto(href('harbor-review',{project:project.id,study:'studies'}))
    await projectHeading.waitFor()
    assert.equal(params().has('study'),false)
    await conventional()
    await openPage(page,'Environments','Business map')
    await page.getByRole('heading',{name:'Business map',exact:true}).waitFor()
    assert.equal(await page.getByText('Visual studies',{exact:true}).count(),0)
    await conventional()

    if (focused) {
      const resources = await (await actor.context.request.get(portalUrl+'/api/orgs/'+org+'/workspace')).json()
      const registry = resources.resources.find(row => row.kind === 'Registry')
      assert.ok(registry)
      const registryBookmark = href('harbor-review',{project:project.id,facility:'yard',registry:registry.id})
      await page.goto(registryBookmark)
      const selectedRegistry = page.getByRole('complementary',{name:registry.name+' inspector',exact:true})
      await selectedRegistry.getByText(registry.address,{exact:true}).waitFor()
      assert.equal(params().get('view'),'registries')
      assert.equal(params().get('registry'),registry.id)
      await page.reload()
      await selectedRegistry.getByText(registry.address,{exact:true}).waitFor()
      await conventional()
      const another = focused.member.page
      await another.goto(href('world',{project:project.id,environment:discardedPreview}))
      await another.getByRole('heading',{name:project.name,exact:true}).waitFor()
      const select = another.getByLabel('Workspace organization')
      const previous = another.url()
      const other = await select.locator('option').evaluateAll(options=>options.find(option=>!option.selected).value)
      await select.selectOption(other)
      await another.getByRole('region',{name:'Applications',exact:true}).waitFor()
      const next = new URL(another.url()).searchParams
      assert.equal(next.get('view'),'applications')
      assert.equal(next.get('organization'),other)
      assert.equal(next.has('project') || next.has('environment'),false)
      await another.goBack()
      await another.getByRole('heading',{name:project.name,exact:true}).waitFor()
      assert.equal(another.url(),previous)
      await another.goto(href('deployments',{source:'registry'}))
      await another.getByRole('heading',{name:'Deployment access required',exact:true}).waitFor()
      assert.equal(await another.getByRole('region',{name:'Organization deployment harbor'}).count(),0)
    }
    assert.deepEqual(writes,[])
    assert.deepEqual(errors,[])
    if (focused) {
      assert.equal(reviews.length,2)
      await writeFile(join(directory,'task-first-workspace.json'),JSON.stringify({
        widths:[1440,320], freshSignIn:true, selectedEnvironment:'Staging', reviewedStockTemplate:true,
        templateReviewRequests:reviews.length, infrastructureWrites:writes.length, pageErrors:errors.length,
        legacyWorldAndHarborRedirect:true, registryBookmark:true, organizationReturn:true, browserBackForward:true,
      },null,2)+'\n')
    }
    console.log('Task-first workspace: signed-in Projects, environment and deployment entry; conventional project controls; legacy bookmark redirects and native browser history. No infrastructure writes.')
  } finally { if (fresh) await fresh.context.close(); else await page.close() }
}
