import { publishRegistryFixture } from './registry-image.mjs'
import assert from 'node:assert/strict'
import { resolve } from 'node:path'

export async function proveExternalImage({ owner, other, portalUrl, repositoryHost, registry, docker, until, localImages, containers, directory, reviewOnly = false }) {
  const org = owner.project.organizationId
  const root = portalUrl + '/api/orgs/' + org + '/runtime'
  const page = await owner.context.newPage()
  const requests = []
  page.on('request', req => {
    if (req.url().startsWith(root) && req.method() === 'POST') requests.push(new URL(req.url()).pathname)
  })
  try {
    assert.equal((await other.context.request.get(root + '/sources')).status(), 404)
    const denied = await other.context.newPage()
    try {
      await denied.goto(portalUrl + '/?' + new URLSearchParams({ view: 'deployments', organization: org }))
      await denied.getByRole('heading', { name: 'Organization unavailable' }).waitFor()
      assert.equal(await denied.getByRole('region', { name: 'Organization deployments' }).count(), 0)
    } finally { await denied.close() }
    const sourceResponse = await owner.context.request.get(root + '/sources')
    assert.equal(sourceResponse.status(), 200)
    const available = await sourceResponse.json()
    const source = available.sources.find(item => item.registry === repositoryHost)
    assert.ok(source)
    const repository = source.namespace + '/registry'
    const tag = repositoryHost + '/' + repository + ':fixture'
    localImages.push(tag)
    await publishRegistryFixture(docker, registry, tag, directory)
    await page.goto(portalUrl + '/?' + new URLSearchParams({ view: 'deployments', organization: org }))
    const harbor = page.getByRole('region', { name: 'Organization deployments' })
    await harbor.getByRole('link', { name: 'Advanced standalone deployment' }).click()
    await page.getByLabel('Registry source', { exact: true }).selectOption(source.id)
    await page.getByLabel('Repository', { exact: true }).fill(repository)
    await page.getByLabel('Tag or digest').fill('fixture')
    await page.getByLabel('Deployment name').fill('Test registry')
    await page.getByLabel('Service name', {exact:true}).fill('') // Exercise the standalone path.
    await page.getByLabel('Publish a loopback HTTP endpoint').check()
    await page.getByLabel('Container port').fill('5000')
    await page.getByLabel('Application path').fill('/v2/')
    const resolving = page.waitForResponse(response => response.url() === root + '/review' && response.request().method() === 'POST')
    await page.getByRole('button', { name: 'Review deployment' }).click()
    const review = page.getByRole('region', { name: 'Registry image deployment' })
    await review.getByText('Unknown · external registry image', { exact: true }).waitFor()
    const digest = await review.locator('dt').filter({ hasText: 'Exact deployment digest' }).locator('+ dd').innerText()
    assert.match(digest, /^sha256:[a-f0-9]{64}$/)
    assert.deepEqual(requests.map(path => path.split('/').at(-1)), ['review'])
    const resolution = await resolving
    const { id, name, containerPort, appPath } = resolution.request().postDataJSON()
    const reviewed = { id, name, containerPort, appPath, review: await resolution.json() }
    const confirmation = data => owner.context.request.post(root + '/berth', { headers: { 'X-CSRF': owner.csrfToken }, data })
    for (const edit of [{ name: name + ' edited' }, { containerPort: 5050 }, { appPath: '/another/' }, { id: crypto.randomUUID() }]) {
      const altered = await confirmation({ ...reviewed, ...edit })
      assert.equal(altered.status(), 400)
      assert.match((await altered.json()).error, /inputs changed/)
    }
    assert.equal((await (await owner.context.request.get(root + '/berth')).json()).run, null)
    if (reviewOnly) {
      for (const width of [1440,320]) {
        await page.setViewportSize({width,height:width===320 ? 880 : 960})
        assert.equal(await page.locator('.harbor-map').count(),0)
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1))
        await page.screenshot({path:resolve(directory,'task-first-registry-review-'+width+'.png'),animations:'disabled',fullPage:true})
      }
      assert.equal(requests.length,1)
      console.log('External OCI review: exact digest on desktop and at 320px with no deployment command.')
      return { digest, launches:0 }
    }
    await review.getByRole('button', { name: 'Confirm deployment' }).click()
    const inspector = harbor.getByRole('region', { name: 'Organization deployment receipt' })
    const endpoint = inspector.getByRole('link', { name: 'Open app' })
    await endpoint.waitFor({ timeout: 90000 })
    await inspector.getByText('External registry image', { exact: true }).waitFor()
    const run = (await (await owner.context.request.get(root + '/berth')).json()).run
    assert.equal((await confirmation(reviewed)).status(), 202)
    assert.ok(run.containerId)
    containers.push(run.containerId)
    assert.equal(run.launch.source.digest, digest)
    assert.equal(run.launch.publicationId, null)
    assert.ok(run.image.endsWith('@' + digest))
    const app = await endpoint.getAttribute('href')
    await until(async () => (await fetch(app).catch(() => null))?.ok, 'Registry API did not answer on its mapped port')
    await inspector.getByRole('button', { name: 'View logs' }).click()
    await inspector.getByLabel('Container logs').filter({ hasText: /listening|GET \/v2\//i }).waitFor()
    await inspector.getByRole('button', { name: 'Overview' }).click()
    await page.reload()
    await endpoint.waitFor()
    assert.equal(await endpoint.getAttribute('href'), app)
    await page.screenshot({path:resolve(directory, 'external-image-running.png'), animations:'disabled'})
    await inspector.getByRole('button', { name: 'Stop container' }).click()
    await inspector.getByText('Stopped', { exact: true }).waitFor()
    await inspector.getByRole('button', { name: 'Restart container' }).click()
    await endpoint.waitFor()
    assert.equal((await (await owner.context.request.get(root + '/berth')).json()).run.containerId, run.containerId)
    await inspector.getByRole('button', { name: 'Stop container' }).click()
    await inspector.getByText('Stopped', { exact: true }).waitFor()
    await inspector.getByRole('button', { name: 'Remove container' }).click()
    await inspector.getByRole('button', { name: 'Confirm removal' }).click()
    await inspector.getByText('No active deployment',{exact:true}).waitFor()
    assert.equal(docker('ps', '-aq', '--filter', 'id=' + run.containerId), '')
    await inspector.getByRole('button', { name: 'History', exact: true }).click()
    await inspector.getByRole('link', { name: new RegExp(run.launch.id) }).click()
    await page.reload()
    await inspector.getByText('Archived launch', { exact: false }).or(inspector.getByText('Latest recorded launch', { exact: false })).first().waitFor()
    await inspector.getByText(digest, { exact: true }).first().waitFor()
    assert.equal(new URL(page.url()).searchParams.get('launch'), run.launch.id)
    assert.equal((await other.context.request.get(root + '/berth/launches/' + run.launch.id)).status(), 404)
    console.log('External OCI: authorized registry image, explicit digest review, HTTP, logs, restart, removal and cross-organization isolation passed.')
    return resolution.request().postDataJSON()
  } finally { await page.close() }
}
