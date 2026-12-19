import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { createInterface } from 'node:readline'

export async function proveConnectionChange({ owner, reader, other, portalUrl, root, directory, authority, token }) {
  assert.ok(process.env.ACS, 'Set ACS to the application-capability-spec checkout.')
  const org = owner.project.organizationId
  const placement = randomUUID(), service = randomUUID(), environment = randomUUID()
  const scope = portalUrl + '/api/orgs/' + org
  const endpoint = scope + '/runtime/placements/' + placement + '/connection-change'
  const headers = { 'X-CSRF': owner.csrfToken }
  const api = owner.context.request
  async function create(path, data) {
    const response = await api.put(scope + '/system/' + path, {headers, data:{...data, expectedRevision:0}})
    assert.equal(response.status(), 201, await response.text())
  }
  await create('services/' + service, {name:'Purchase approvals'})
  await create('environments/' + environment, {name:'Development'})
  await create('placements/' + placement, {serviceId:service, environmentId:environment, projectId:null, hostedDeploymentId:null})
  const child = spawn('python3', ['-B', 'tools/RequirementsPilot/ui_fixture.py', process.env.ACS, authority, org, placement, environment],
    {cwd:root, env:{...process.env, PACKBOAT_PILOT_TOKEN:token}, stdio:['pipe','pipe','inherit']})
  const exit = new Promise(resolve => child.on('exit',resolve))
  const lines = createInterface({input:child.stdout})[Symbol.asyncIterator]()
  async function step(action) {
    if (action !== 'ready') child.stdin.write(action + '\n')
    const {value} = await lines.next()
    if (action === 'verify') return JSON.parse(value)
    assert.equal(value, action)
  }
  const page = await owner.context.newPage()
  const route = portalUrl + '/?' + new URLSearchParams({view:'deployments', organization:org, placement})
  const button = name => page.getByRole('button',{name,exact:true})
  const snapshot = name => page.screenshot({path:resolve(directory, name + '.png'),animations:'disabled',fullPage:true})
  try {
    await step('ready')
    console.log('Pilot running')
    assert.equal((await other.context.request.get(endpoint)).status(),404)
    assert.equal((await api.post(endpoint + '/review',{data:{}})).status(),400)
    for (const action of ['review','apply']) {
      const result = await reader.context.request.post(endpoint + '/' + action, {headers:{'X-CSRF':reader.csrfToken}, data:{}})
      assert.equal(result.status(),403)
    }
    const memberView = await (await reader.context.request.get(endpoint)).json()
    assert.equal(memberView.state, 'available')
    assert.ok(!memberView.review)
    assert.doesNotMatch(JSON.stringify(memberView), /secretReference|password|accessSha|connectionStrings|containerId/i)
    assert.equal((await api.post(endpoint + '/apply',{headers,data:{}})).status(),400)
    const invalid = await api.post(endpoint + '/apply',{headers,data:{review:'expired'}})
    assert.equal((await invalid.json()).state,'stale')
    await reader.page.goto(route)
    await reader.page.getByText('An organization owner can review', {exact:false}).waitFor()
    assert.equal(await reader.page.getByRole('button',{name:'Review change'}).count(),0)
    await page.setViewportSize({width:1440,height:900})
    await page.goto(portalUrl + '/?' + new URLSearchParams({view:'deployments', organization:org}))
    await page.getByRole('link',{name:'Purchase approvals · Development connections'}).click()
    const reviewResponse = page.waitForResponse(response => response.url() === endpoint + '/review')
    await button('Review change').click()
    const preview = await (await reviewResponse).json()
    assert.ok(preview.review)
    assert.deepEqual(preview.consumers, [
      {consumer:'example/decisions',current:'decisions_current',proposed:'decisions_next'},
      {consumer:'example/workflows',current:'development_approval',proposed:'development_approval'},
    ])
    await page.getByText('Will change',{exact:true}).waitFor()
    await page.getByText('Unchanged',{exact:true}).waitFor()
    await page.getByText('decisions_next',{exact:true}).waitFor()
    await snapshot('connections-review')
    await button('Cancel').click()
    await button('Review change').click()
    await button('Apply and restart').waitFor()
    await page.setViewportSize({width:320,height:820})
    await snapshot('connections-mobile')
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    await page.setViewportSize({width:1440,height:900})
    await step('drift')
    await button('Apply and restart').click()
    await page.getByText(/review has expired/).waitFor()
    await step('unchanged')
    console.log('Stale review refused')
    await button('Review again').click()
    await button('Apply and restart').click()
    await page.getByText(/restored the previous deployment/).waitFor({timeout:180000})
    await snapshot('connections-recovered')
    await page.reload()
    await page.getByText(/restored the previous deployment/).waitFor()
    await step('prepare')
    console.log('Recovered and prepared destination')
    await button('Review again').click()
    await button('Apply and restart').click()
    await page.getByText(/Connection change applied/).waitFor({timeout:180000})
    await snapshot('connections-applied')
    await page.reload()
    await page.getByText(/uses the proposed connections/).waitFor()
    await page.getByText('decisions_next',{exact:true}).waitFor()
    assert.equal(await button('Apply and restart').count(),0)
    const result = await step('verify')
    await writeFile(resolve(directory,'connections.json'), JSON.stringify({...result, staleRefused:true, recovered:true,
      readOnly:true, outsideOrganizationRefused:true, reloaded:true},null,2)+'\n')
    console.log('Connection review, recovery, application and database checks passed')
  } catch (error) {
    await snapshot('connections-error').catch(()=>{})
    console.error((await page.locator('main').innerText({timeout:1500}).catch(()=>'' )).slice(0,800))
    throw error
  } finally {
    child.stdin.end()
    assert.equal(await exit,0,'Fixture failed')
    await page.close()
  }
}
