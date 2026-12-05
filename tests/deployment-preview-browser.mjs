import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { resolve } from 'node:path'

export async function checkDeploymentPreviewBrowser({ owner, developer, outsider, portalUrl, organizationId, projectId, service, directory }) {
  const api = portalUrl + '/api/orgs/' + organizationId + '/system'
  const inventory = async () => (await developer.context.request.get(api)).json()
  const before = await inventory()
  const app = before.placements.find(p => p.serviceId === service.id && p.projectId === projectId)
  assert.ok(app)
  const env = before.environments.find(e => e.id === app.environmentId)
  const context = await developer.context.browser().newContext({
    storageState: await developer.context.storageState(), viewport: { width: 1440, height: 980 }, reducedMotion: 'reduce',
  })
  const writes = [], errors = []
  const page = await context.newPage()
  page.on('request', req => {
    if (new URL(req.url()).pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(req.method())) writes.push(req.method())
  })
  page.on('pageerror', err => errors.push(err.message))
  const url = view => portalUrl + '/?' + new URLSearchParams({ view, organization: organizationId, project: projectId })
  const review = page.getByRole('region', {name:'HTTP monitoring preview'})
  const actions = review.getByRole('list', {name:'Planned changes'})
  try {
    await page.goto(url('releases'))
    await page.getByRole('link',{name:'Preview monitoring',exact:true}).click()
    await review.getByRole('combobox',{name:'Environment',exact:true}).selectOption(env.id)
    await review.getByRole('combobox',{name:'Application',exact:true}).selectOption(app.id)
    const submit = review.getByRole('button',{name:'Preview changes',exact:true})
    await submit.focus()
    await page.keyboard.press('Enter')
    await actions.waitFor()
    const workbench = page.url()
    const query = new URL(workbench).searchParams
    const plan = await (await developer.context.request.get(api + '/deployment-previews/http-monitor/v1?' +
      new URLSearchParams({environment:env.id,application:app.id}))).json()
    assert.equal(query.get('reviewedPlan'),plan.fingerprint)
    assert.equal(query.get('previewApplication'),app.id)
    for (const step of plan.steps) assert.ok((await actions.innerText()).includes(step.title),step.title)
    await page.screenshot({path:resolve(directory,'deployment-preview-workbench.png'),animations:'disabled'})
    const legacy = new URL(workbench)
    legacy.searchParams.set('view','harbor-change-preview')
    await page.goto(legacy.href)
    await actions.waitFor()
    assert.equal(page.url(),workbench)
    assert.equal(new URL(page.url()).searchParams.get('reviewedPlan'),plan.fingerprint)
    await page.reload()
    await actions.waitFor()
    await page.setViewportSize({width:320,height:780})
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),'Compact deployment review overflows')
    await review.getByRole('link',{name:'Change selection'}).click()
    assert.equal(await review.getByRole('combobox',{name:'Application',exact:true}).inputValue(),app.id)
    await review.getByRole('link',{name:'Return to deployments'}).click()
    assert.equal(new URL(page.url()).searchParams.get('view'),'deployments')
    await page.goto(url('deployments'))
    await page.getByRole('link',{name:'Preview monitoring',exact:true}).click()
    await review.getByRole('combobox',{name:'Environment',exact:true}).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('view'),'deployment-preview')
    assert.deepEqual(await inventory(),before)
    const missing = new URL(legacy)
    missing.searchParams.set('previewApplication',randomUUID())
    await page.goto(missing.href)
    await review.getByRole('alert').waitFor()
    assert.equal(await actions.count(),0)
    const foreign = await outsider.context.newPage()
    try {
      await foreign.goto(workbench)
      await foreign.getByRole('heading',{name:'Organization unavailable'}).waitFor()
      assert.equal(await foreign.getByRole('list',{name:'Planned changes'}).count(),0)
    } finally { await foreign.close() }

    // Only the explicit owner fixture below changes the configuration.
    const rename = async (name, expectedRevision) => {
      const result = await owner.context.request.put(api + '/environments/' + env.id,{
        headers:{'X-CSRF':owner.csrfToken}, data:{name,expectedRevision},
      })
      assert.equal(result.status(),200)
      return result.json()
    }
    const changed = await rename('Preview revision ' + randomUUID().slice(0,8),env.revision)
    try {
      await page.goto(legacy.href)
      await review.getByRole('heading',{name:'Saved configuration changed'}).waitFor()
      assert.equal(new URL(page.url()).searchParams.get('reviewedPlan'),plan.fingerprint)
      await review.getByRole('button',{name:'Refresh preview'}).click()
      await actions.waitFor()
      assert.notEqual(new URL(page.url()).searchParams.get('reviewedPlan'),plan.fingerprint)
    } finally { await rename(env.name,changed.revision) }

    assert.deepEqual(writes,[])
    assert.deepEqual(errors,[])
    console.log('Monitoring preview: both entry points, ordered plan, keyboard, phone, shared fingerprint, reload, stale review, cancellation and scoped reads passed with zero browser API writes.')
  } finally { await context.close() }
}
