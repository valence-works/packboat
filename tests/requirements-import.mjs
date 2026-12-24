import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { createInterface } from 'node:readline'

export async function proveConnectionChange({ owner, reader, other, portalUrl, root, directory, authority, token, preview }) {
  const { ACS, RIVETLINE_REQUIREMENTS:file } = process.env
  assert.ok(ACS && file, 'Supply absolute ACS and RIVETLINE_REQUIREMENTS paths')
  const manifest = await readFile(file, 'utf8')
  const org = owner.project.organizationId, service = randomUUID()
  const scope = portalUrl + '/api/orgs/' + org
  const headers = { 'X-CSRF': owner.csrfToken }
  const api = owner.context.request
  async function create(path, data) {
    const response = await api.put(scope + '/system/' + path, {headers, data:{...data, expectedRevision:0}})
    assert.equal(response.status(), 201, await response.text())
  }
  await create('services/' + service, {name:'Purchase approvals'})
  const destinations = []
  for (const name of ['Development', 'Staging']) {
    const environment = randomUUID(), placement = randomUUID()
    await create('environments/' + environment, {name})
    await create('placements/' + placement, {serviceId:service, environmentId:environment, projectId:null, hostedDeploymentId:null})
    destinations.push({name, placement, environment})
  }
  const child = spawn('python3', ['-B', 'tools/RequirementsPilot/import_fixture.py', ACS, authority, org, file,
    ...destinations.flatMap(d => [d.placement,d.environment])],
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
  const button = name => page.getByRole('button',{name,exact:true})
  const snapshot = name => page.screenshot({path:resolve(directory, name + '.png'),animations:'disabled',fullPage:true})
  const list = portalUrl + '/?' + new URLSearchParams({view:'deployments', organization:org})
  let code
  try {
    await step('ready')
    if (preview) {
      await preview()
      return
    }
    for (const {name,placement} of destinations) {
      const endpoint = scope + '/runtime/placements/' + placement + '/connection-change'
      const input = page.getByLabel('Requirements file')
      const review = async () => {
        const response = page.waitForResponse(r => r.url() === endpoint + '/review')
        await button('Review deployment').click()
        const result = await (await response).json()
        assert.equal(result.state,'preview')
        assert.equal(result.metadata.origin,'ACS')
        assert.equal(result.metadata.requirements.length,2)
        assert.equal(result.metadata.planDigest,JSON.parse(manifest).planDigest)
        assert.equal(result.imageDigest, JSON.parse(manifest).targets[0].imageDigest)
        assert.deepEqual(result.consumers.map(c => [c.consumer,c.logical,c.proposed]), ['decisions','workflows'].map(c =>
          ['example/'+c,'primary',name.toLowerCase()+'_approval']))
        assert.doesNotMatch(JSON.stringify(result), /secretReference|password|accessSha|connectionStrings|containerId/i)
        await button('Deploy application').waitFor()
        return result.review
      }
      await page.goto(list)
      await page.getByRole('link',{name:'Purchase approvals · '+name+' connections'}).click()
      await input.waitFor()
      if (name === 'Development') {
        assert.equal((await other.context.request.get(endpoint)).status(),404)
        assert.equal((await api.post(endpoint + '/review',{data:{manifest}})).status(),400)
        for (const action of ['review','apply']) {
          const result = await reader.context.request.post(endpoint + '/' + action, {headers:{'X-CSRF':reader.csrfToken}, data:{manifest}})
          assert.equal(result.status(),403)
        }
        const readOnly=portalUrl+'/?'+new URLSearchParams({view:'applications',organization:org})
        await reader.page.goto(readOnly)
        await reader.page.getByRole('heading',{name:'Application deployments'}).waitFor()
        assert.equal(await reader.page.getByRole('navigation',{name:'Application tasks'}).count(),0)
        assert.equal(await reader.page.getByRole('link',{name:'Choose what to deploy'}).count(),0)
        await reader.page.goto(readOnly+'&application=compose')
        await reader.page.getByText('Deployment access required',{exact:true}).waitFor()
        await reader.page.goto(list + '&placement=' + placement)
        await reader.page.getByText('An organization owner can import', {exact:false}).waitFor()
        assert.equal(await reader.page.locator('input[type=file]').count(),0)
        await page.setViewportSize({width:320,height:820})
        await snapshot('import-file')
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
        await input.setInputFiles({name:'invalid.json',mimeType:'application/json',buffer:Buffer.from('{"schema":"bad"}')})
        await button('Review deployment').click()
        await page.getByText('Cannot review these requirements', {exact:false}).waitFor()
        await input.setInputFiles(file)
        const ticket = await review()
        const changed = await api.post(endpoint+'/apply',{headers,data:{manifest:manifest+' ',review:ticket}})
        assert.equal((await changed.json()).state,'stale')
        await page.setViewportSize({width:320,height:820})
        await snapshot('import-mobile')
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
        await page.setViewportSize({width:1440,height:900})
        await button('Cancel').press('Enter')
        await input.waitFor()
        await input.setInputFiles(file)
        await review()
        await step('drift')
        await button('Deploy application').click()
        await page.getByText('The review is out of date', {exact:false}).waitFor()
      }
      if (name==='Staging') {
        const applications=portalUrl+'/?'+new URLSearchParams({view:'applications',organization:org})
        await page.goto(applications)
        await page.getByRole('navigation',{name:'Application tasks'}).waitFor()
        const tasks=page.getByRole('navigation',{name:'Application tasks'})
        await tasks.getByRole('link',{name:'Operate',exact:true}).press('Enter')
        await page.getByRole('link',{name:'Purchase approvals · Development',exact:true}).waitFor()
        await snapshot('application-tasks')
        await page.setViewportSize({width:360,height:800})
        await snapshot('tasks-mobile')
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
        await page.setViewportSize({width:1440,height:900})
        await tasks.getByRole('link',{name:'Deploy',exact:true}).press('Enter')
        await page.getByRole('link',{name:'Import requirements'}).press('Enter')
        const inspect=async path=>{
          const response=page.waitForResponse(r=>r.url().endsWith('/applications/requirements'))
          await input.setInputFiles(path)
          return (await response).json()
        }
        const {metadata:split}=await inspect(resolve(root,'docs/reviews/requirements-import/split-requirements.json'))
        assert.deepEqual(split.requirements.map(x=>[x.connection,x.source]),[['secondary','explicit'],['primary','default']])
        await page.getByText('secondary',{exact:true}).waitFor()
        const bad={...JSON.parse(manifest),shellCommand:'unsupported'}
        const invalid=await inspect({name:'invalid.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(bad))})
        assert.match(invalid.error,/unsupported/)
        const {metadata:shared,placements}=await inspect(file)
        assert.deepEqual(placements,[placement])
        assert.equal(shared.imageDigest,split.imageDigest)
        assert.notEqual(shared.manifestDigest,split.manifestDigest)
        await page.getByText('Source and settings').click()
        await snapshot('input-inspection')
        await button('Purchase approvals · Staging').press('Enter')
      } else await input.setInputFiles(file)
      const ticket = await review()
      // The import route must carry the review layout on a cold load, before visiting Deployments.
      assert.equal(await page.locator('.placement-deployment-facts').evaluate(el=>getComputedStyle(el).display),'grid')
      await snapshot('import-' + name)
      const applied = page.waitForResponse(r => r.url() === endpoint + '/apply', {timeout:140000})
      await button('Deploy application').click()
      const result = await (await applied).json()
      assert.equal(result.state,'deployed')
      assert.equal((await (await api.post(endpoint + '/apply',{headers,data:{manifest,review:ticket}})).json()).state,'stale')
      if (name==='Staging') {
        await button('Check status').click()
        await page.waitForURL(u=>u.searchParams.get('view')==='deployments' && u.searchParams.get('placement')===placement)
      } else await page.reload()
      await page.getByText('Packboat verified application readiness at deployment.').waitFor()
      await snapshot('receipt-' + name)
      console.log('Verified signed-in import in', name)
    }
    const result = await step('verify')
    await writeFile(resolve(directory,'import.json'), JSON.stringify(result,null,2)+'\n')
    console.log('Verified PostgreSQL isolation and restart readback from both deployments')
  } finally {
    child.stdin.end()
    await page.close()
    code = await exit
  }
  assert.equal(code, 0, 'Import fixture failed during cleanup')
}
