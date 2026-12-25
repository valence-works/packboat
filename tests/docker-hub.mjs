import assert from 'node:assert/strict'
import { randomBytes, randomUUID } from 'node:crypto'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

// Opt-in. Uses the public registry and an isolated organization with an empty deployment slot.
export async function proveDockerHub({ owner, portalUrl, directory, docker, containers, volumes, checkLoopback, withMongo }) {
  const org = owner.project.organizationId
  const root = portalUrl + '/api/orgs/' + org + '/runtime'
  const page = await owner.context.newPage()
  const key = 'mongo-' + randomUUID()
  const password = randomBytes(24).toString('hex')
  const ids = [], receipts = []
  const button = name => page.getByRole('button', { name, exact:true })
  const field = name => page.getByLabel(name, { exact:true })
  const read = async path => {
    const response = await page.request.get(root + path)
    assert.equal(response.status(), 200)
    const body = await response.text()
    assert.ok(!body.includes(password), 'Secret present in a receipt')
    return JSON.parse(body)
  }
  async function review() {
    const result = page.waitForResponse(r => r.url() === root + '/review' && r.request().method() === 'POST')
    await button('Review deployment').click()
    const response = await result
    const text = await response.text()
    assert.ok(!text.includes(password), 'Review exposed a secret')
    if (!response.ok()) throw new Error('Review failed ' + response.status() + ' ' + text.slice(0,200))
    await button('Confirm deployment').waitFor()
    return JSON.parse(text)
  }
  async function deploy(retained) {
    await page.goto(portalUrl + '/?view=registries&organization=' + org)
    await page.getByRole('link', {name:'Deploy from Docker Hub'}).click()
    await page.getByRole('heading',{name:'Deploy an image'}).waitFor()
    assert.equal(await page.getByRole('combobox',{name:'Registry',exact:true}).inputValue(),'docker-hub')
    await page.goto(portalUrl + '/?view=deployments&organization=' + org)
    await page.getByRole('link',{name:'Advanced standalone deployment'}).click()
    await button('Use MongoDB example').press('Enter')
    assert.equal(await field('Container port').inputValue(), '27017')
    assert.equal(await field('Mount path').inputValue(), '/data/db')
    assert.equal(await field('Secret value').getAttribute('type'), 'password')
    await field('Volume name').fill(key)
    await field('Secret value').fill(password)
    if (!retained) {
      await field('Repository').fill('mongo')
      await page.setViewportSize({width:375, height:830})
      await page.screenshot({path:resolve(directory,'mongo-form.png'),fullPage:true})
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      await page.setViewportSize({width:1360,height:940})
    }
    const reviewed = await review()
    assert.equal(reviewed.registry,'docker.io')
    assert.equal(reviewed.repository,'library/mongo')
    const storage = reviewed.container.volume
    assert.equal(storage.state,retained ? 'Retained' : 'New')
    assert.equal(storage.name,key)
    assert.equal(reviewed.container.secrets,'MONGO_INITDB_ROOT_PASSWORD')
    assert.ok(!(await page.locator('main').innerText()).includes(password))
    if (retained) {
      assert.equal(storage.id,receipts[0].volume)
      assert.equal(reviewed.digest,receipts[0].digest)
    } else {
      await button('Edit inputs').click()
      assert.equal(await field('Volume name').inputValue(),key)
      assert.ok(await field('Secret value').inputValue() === password)
      await field('Mount path').fill('/../bad')
      const failed = page.waitForResponse(r => r.url() === root + '/review')
      await button('Review deployment').click()
      assert.equal((await failed).status(),400)
      await page.getByRole('alert').filter({hasText:'absolute container path'}).waitFor()
      await field('Mount path').fill('/data/db')
      Object.assign(reviewed, await review())
      volumes.push({name:'packboat-' + org.replaceAll('-','') + '-data-' + key, org, id:reviewed.container.volume.id, template:'registry-image'})
    }
    await page.screenshot({path:resolve(directory,retained ? 'mongo-reuse.png' : 'mongo-review.png'),fullPage:true})
    // Reject a modified launch before letting the original confirmation reach Packboat.
    await page.route(root + '/berth', async route => {
      if (route.request().method() !== 'POST') return route.continue()
      const request = route.request()
      assert.ok(!request.postData().includes(password))
      const changed = request.postDataJSON()
      changed.review.container.volume.mountPath = '/other'
      const refused = await page.request.post(root + '/berth', {headers:{'X-CSRF': owner.csrfToken}, data:changed})
      assert.equal(refused.status(),400)
      await route.continue()
    })
    const submitted = page.waitForResponse(r => r.url() === root + '/berth' && r.request().method() === 'POST')
    await button('Confirm deployment').click()
    assert.equal((await submitted).status(),202)
    await page.unroute(root + '/berth')
    let run
    for (let i=0;i<200;i++) {
      run = (await read('/services/mongodb/berth')).run
      if (run?.containerId && !containers.includes(run.containerId)) containers.push(run.containerId)
      if (['Running','Failed','Exited','Dead'].includes(run?.status)) break
      await delay(1000)
    }
    assert.equal(run.status, 'Running', run.error || run.status)
    assert.ok(!ids.includes(run.containerId))
    ids.push(run.containerId)
    assert.equal(run.image, 'docker.io/library/mongo@' + reviewed.digest)
    assert.equal(docker('port',run.containerId,'27017/tcp'), '127.0.0.1:' + run.hostPort)
    await page.getByText('127.0.0.1:' + run.hostPort,{exact:true}).waitFor()
    assert.equal(await page.getByRole('link',{name:/Open app/}).count(),0)
    const command = `const a=db.getSiblingDB('admin'); if(!a.auth(process.env.MONGO_INITDB_ROOT_USERNAME,process.env.MONGO_INITDB_ROOT_PASSWORD).ok) quit(2);
      const c=db.getSiblingDB('packboat').witness;
      ${retained ? '' : "c.updateOne({_id:'proof'},{$set:{value:42}},{upsert:true});"}
      print(c.findOne({_id:'proof'}).value)`
    let verified = false
    for (let i=0;i<35;i++) {
      try {
        if (docker('exec',run.containerId,'mongosh','--quiet','--norc','--eval',command) === '42') { verified=true; break }
      } catch { /* The entrypoint initializes the database before serving clients. */ }
      await delay(1000)
    }
    assert.ok(verified,'MongoDB authentication or data verification failed')
    if (checkLoopback) await checkLoopback(run.hostPort,password,retained)
    await page.reload()
    await page.getByText('127.0.0.1:' + run.hostPort,{exact:true}).waitFor()
    await page.screenshot({path:resolve(directory,'mongo-running.png'),fullPage:true})
    const logs = await read('/services/mongodb/berth/' + run.launch.id + '/logs')
    assert.match(logs.text,/hidden/)
    receipts.push({digest:reviewed.digest, platform:reviewed.platform, volume:reviewed.container.volume.id, state:reviewed.container.volume.state})
    if (retained && withMongo) await withMongo({ page, read, root, mongo:run, password })
    await button('Stop container').click()
    await button('Remove container').click()
    await page.getByText(/will be retained/).waitFor()
    await button('Confirm removal').click()
    await page.getByText('No active deployment',{exact:true}).waitFor()
    await read('/services/mongodb/berth/launches')
    console.log('MongoDB', reviewed.platform, reviewed.digest, reviewed.container.volume.state, 'authenticated data verified')
  }
  try {
    assert.ok(!(await read('/services/mongodb/berth')).run?.containerId,'This proof needs an free mongodb service name')
    await deploy(false)
    await deploy(true)
  } finally { await page.close() }
}
