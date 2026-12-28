// Bootstrap the isolated local tenant through the normal owner invitation and placement APIs.
import { createRequire } from 'node:module'
import { randomUUID } from 'node:crypto'
import { writeFile } from 'node:fs/promises'
import assert from 'node:assert/strict'
import { secretOf } from '../../tests/people.mjs'
const { chromium } = createRequire(new URL('../../src/Web/package.json', import.meta.url))('playwright')
const [url, file, action] = process.argv.slice(2)
const browser = await chromium.launch({ executablePath: process.env.PORTAL_BROWSER_EXECUTABLE || undefined })
async function signIn(name) {
  const page = await browser.newPage({ viewport:{ width:1280, height:850 } })
  await page.goto(url)
  await page.getByRole('link', {name:'Sign in', exact:true}).click()
  await page.locator('#username').fill(name)
  await page.locator('#password').fill('nuplane-local-only')
  await page.locator('#kc-login').click()
  await page.getByRole('button', {name:'Sign out', exact:true}).waitFor()
  const api = page.request
  const { csrfToken } = await (await api.get(url + '/api/session')).json()
  const headers = { 'X-CSRF': csrfToken }
  async function send(path, data, method='POST') {
    const response = await api.fetch(url + path, { method, headers, data })
    assert.ok(response.ok(), path + ' returned ' + response.status())
    return response
  }
  return { page, send, headers }
}
try {
  if (action === 'setup') {
    const operator = await signIn('portal-operator')
    const { invitation } = await (await operator.send('/api/v1/organizations', {
      name:'local-pilot', title:'Local pilot', owner:'pilot-owner@example.invalid', sampleProject:true
    })).json()
    const { page, send } = await signIn('pilot-owner')
    await send('/api/invitations/redeem', {token:secretOf(invitation.link)})
    const organizations = await (await page.request.get(url + '/api/organizations')).json()
    const org = organizations.find(row => row.slug === 'local-pilot').id, serviceId = randomUUID()
    const put = (path, data) => send('/api/orgs/' + org + '/system/' + path, { ...data, expectedRevision:0 }, 'PUT')
    await put('services/' + serviceId, {name:'Purchase approvals'})
    const placements = []
    for (const name of ['Development','Staging']) {
      const environmentId = randomUUID(), id = randomUUID()
      await put('environments/' + environmentId, {name})
      await put('placements/' + id, {serviceId,environmentId,projectId:null,hostedDeploymentId:null})
      placements.push({name, id, environmentId})
    }
    await writeFile(file, JSON.stringify({org, placements}))
  } else {
    const { exercise } = await import('../../tests/interactive-import.mjs')
    await exercise(url, file, await signIn('pilot-owner'))
  }
} finally { await browser.close() }
