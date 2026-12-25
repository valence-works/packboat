import assert from 'node:assert/strict'
import { resolve } from 'node:path'

export async function checkSystemManagement({ owner, developer, outsider, portalUrl, directory, organizationId, projectId }) {
  const api = `${portalUrl}/api/orgs/${organizationId}/system`
  const href = view => `${portalUrl}/?${new URLSearchParams({ view, organization: organizationId })}`
  const context = await owner.context.browser().newContext({ storageState: await owner.context.storageState(), viewport: { width: 1440, height: 900 } })
  const page = await context.newPage()
  const configuration = page.getByRole('region', { name: 'System configuration' })
  const inventory = async () => (await owner.context.request.get(api)).json()
  try {
    await page.goto(href('environments'))
    await page.getByRole('link', { name: 'Configure environments and services' }).click()
    const env = configuration.getByRole('form', { name: 'Environment identity' })
    const service = configuration.getByRole('form', { name: 'Service identity' })
    await env.getByLabel('Environment name').fill('Review courtyard')
    await env.getByRole('button', { name: 'Create environment' }).click()
    await configuration.getByText('Environment saved.',{exact:true}).waitFor()
    await service.getByLabel('Service name').fill('Custom storefront')
    await service.getByRole('button', { name: 'Create service' }).click()
    await configuration.getByText('Service saved.',{exact:true}).waitFor()
    const before = await inventory()
    const environmentId = before.environments.find(e => e.name === 'Review courtyard').id
    const serviceId = before.services.find(s => s.name === 'Custom storefront').id
    await env.getByRole('combobox',{name:'Environment to configure',exact:true}).selectOption(environmentId)
    // Another session renames the record after this form chose its revision.
    const updated = await owner.context.request.put(`${api}/environments/${environmentId}`, {headers:{'X-CSRF':owner.csrfToken},data:{name:'Review waterfront',expectedRevision:1}})
    assert.equal(updated.status(),200)
    await env.getByLabel('Environment name').fill('Stale name')
    await env.getByRole('button',{name:'Rename environment'}).click()
    await configuration.getByRole('alert').getByRole('button',{name:'Reload configuration'}).click()
    await page.waitForFunction(() => document.querySelector('input[name=name]')?.value === 'Review waterfront')
    const placement = configuration.getByRole('region', {name:'Configure service placement'})
    await placement.getByRole('combobox',{name:'Logical service',exact:true}).selectOption(serviceId)
    await placement.getByRole('combobox',{name:'Environment',exact:true}).selectOption(environmentId)
    await placement.getByRole('combobox',{name:'Image project',exact:true}).selectOption(projectId)
    await placement.getByRole('button',{name:'Save placement'}).click()
    await configuration.getByText('Placement saved.', {exact:true}).waitFor()
    const saved = (await inventory()).placements.find(p => p.serviceId === serviceId && p.environmentId === environmentId)
    assert.equal(saved.projectId,projectId)
    await page.screenshot({path:resolve(directory,'system-configuration.png'), fullPage:true})
    await page.setViewportSize({width:320,height:780})
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),'Compact configuration overflowed')
    await page.setViewportSize({width:1440,height:900})
    await configuration.getByRole('link',{name:'Inspect business map'}).click()
    await page.getByRole('heading',{name:'Business map'}).waitFor()
    await page.reload()
    await page.getByRole('link',{name:'Configure environments and services'}).click()
    await placement.getByRole('combobox',{name:'Logical service',exact:true}).selectOption(serviceId)
    await placement.getByRole('combobox',{name:'Environment',exact:true}).selectOption(environmentId)
    assert.equal(await placement.getByRole('combobox',{name:'Image project',exact:true}).inputValue(),projectId)
    await placement.getByRole('button',{name:'Detach placement'}).click()
    await placement.getByRole('button',{name:'Cancel',exact:true}).click()
    assert.ok((await inventory()).placements.some(p=>p.id === saved.id))
    await placement.getByRole('button',{name:'Detach placement'}).click()
    await placement.getByRole('button',{name:'Confirm detach'}).click()
    await configuration.getByText('Placement detached.', {exact:true}).waitFor()
    assert.ok(!(await inventory()).placements.some(p=>p.id === saved.id))
    for (const [actor, heading] of [[developer,'Owner access required'],[outsider,'Organization unavailable']]) {
      const denied = await actor.context.newPage()
      try { await denied.goto(href('system-configuration')); await denied.getByRole('heading',{name:heading}).waitFor(); assert.equal(await denied.getByRole('form',{name:'Service identity'}).count(),0) }
      finally { await denied.close() }
    }
  } finally { await context.close() }
  console.log('Workbench configuration passed: create identities, stale rename, explicit placement, durable reopening, detach review and scoped entry.')
}
