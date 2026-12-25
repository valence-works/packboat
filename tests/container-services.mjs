import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

export async function proveContainerServices({ page, read, root, mongo, password, owner, other, directory, docker, containers, volumes }) {
  const button = name => page.getByRole('button', { name, exact:true })
  const field = name => page.getByLabel(name, { exact:true })
  const service = name => page.getByRole('navigation',{name:'Workspace services'}).getByRole('link',{name})
  const current = async name => (await read('/services/' + name + '/berth')).run
  const post = (path, data) => page.request.post(root + path, { headers:{'X-CSRF': owner.csrfToken}, data })
  async function waitFor(name, status) {
    for (let i=0;i<120;i++) {
      const run = await current(name)
      if (run?.containerId && !containers.includes(run.containerId)) containers.push(run.containerId)
      if (run?.status === status) return run
      if (run?.status === 'Failed') throw Error(run.error)
      await delay(500)
    }
    throw Error(name + ' did not reach ' + status)
  }
  const database = async () => {
    const state = await current('mongodb')
    assert.equal(state.containerId,mongo.containerId)
    assert.equal(state.status,'Running')
  }

  await page.getByRole('link',{name:'Advanced standalone deployment'}).click()
  await page.getByText('Save notes in a running MongoDB service.').waitFor()
  await button('Use Harbor Notes example').press('Enter')
  await field('Host variable').waitFor()
  assert.equal(await field('Service name').inputValue(),'notes')
  assert.equal(await field('Connect to').inputValue(),mongo.launch.id)
  assert.equal(await field('Host variable').inputValue(),'MONGO_HOST')
  await field('Secret value').fill(password)
  const review = page.waitForResponse(r => r.url() === root + '/review')
  await button('Review deployment').click()
  const response = await review
  assert.equal(response.status(),200)
  const draft = response.request().postDataJSON()
  const artifact = await response.json()
  assert.equal(artifact.container.dependency.launchId,mongo.launch.id)
  assert.ok(!JSON.stringify(artifact).includes(password))
  assert.ok(!(await page.locator('main').innerText()).includes(password))
  for (const [changes, status] of [[{serviceName:'bad/name'},400],[{serviceName:'mongodb', dependency:null},409],
    [{volume:mongo.launch.source.container.volume.name,mountPath:'/data'},409],[{dependency:{name:'mongodb',launchId:draft.id}},409]]) {
    assert.equal((await post('/review',{...draft,container:{...draft.container,...changes}})).status(),status)
  }
  const staleId = crypto.randomUUID()
  const pending = await post('/review',{...draft,id:staleId,container:{...draft.container,serviceName:'second-notes'}})
  assert.equal(pending.status(),200)
  const {id,name,containerPort,appPath} = draft
  const confirm = {id,name,containerPort,appPath,review:artifact}
  const edited = structuredClone(confirm)
  edited.review.container.serviceName = 'different'
  assert.equal((await post('/berth',edited)).status(),400)
  await button('Confirm deployment').click()
  await page.waitForURL(url => url.searchParams.get('container') === 'notes')
  const notes = await waitFor('notes','Running')
  assert.equal((await post('/berth',confirm)).status(),202)
  await database()
  assert.deepEqual((await read('/services')).filter(s=>s.occupied).map(s=>s.serviceName).sort(),['mongodb','notes'])
  assert.equal((await other.context.request.get(root + '/services')).status(),404)
  assert.equal((await other.context.request.get(root + '/services/notes/berth')).status(),404)
  assert.equal((await post('/services/mongodb/berth/' + notes.launch.id + '/stop')).status(),409)
  assert.equal((await read('/services/notes/berth/launches'))[0].run.launch.id,notes.launch.id)
  assert.match((await read('/services/notes/berth/' + notes.launch.id + '/logs')).text,/hidden/)
  const networks = container => JSON.parse(docker('inspect','--format','{{json .NetworkSettings.Networks}}',container.containerId))
  const network = 'packboat-services-' + owner.project.organizationId.replaceAll('-','')
  assert.ok(networks(mongo)[network].Aliases.includes('mongodb'))
  assert.ok(networks(notes)[network].Aliases.includes('notes'))
  await page.reload()
  await service(/Harbor Notes.*Running/).waitFor()
  const link = page.getByRole('link',{name:/Open app/})
  const app = await owner.context.newPage()
  const connected = app.getByText('Connected to MongoDB · mongodb',{exact:true})
  const note = 'Keep the dock lights on'
  const saved = app.getByRole('listitem').filter({ hasText:note })
  try {
    await app.goto(await link.getAttribute('href'))
    await connected.waitFor()
    await app.getByLabel('New note').fill(note)
    await app.getByRole('button',{name:'Save note'}).press('Enter')
    await saved.waitFor()
    await app.reload()
    await saved.waitFor()
    await app.screenshot({path:resolve(directory,'notes-app.png')})
    for (const width of [375,1360]) {
      await page.setViewportSize({width,height:900})
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
      await page.screenshot({path:resolve(directory,'services-' + width + '.png'),fullPage:true})
    }
    await button('Stop container').click()
    await waitFor('notes','Stopped')
    await database()
    await button('Restart container').click()
    assert.equal((await waitFor('notes','Running')).containerId,notes.containerId)
    await database()
    await app.goto(await link.getAttribute('href'))
    await saved.waitFor()
    await service(/MongoDB/).press('Enter')
    await page.getByText(/interrupts connections from/).waitFor()
    await button('Stop container').click()
    await waitFor('mongodb','Stopped')
    assert.equal((await post('/berth',{...confirm,id:staleId,review:await pending.json()})).status(),409)
    assert.equal(await current('second-notes'),null)
    assert.equal((await current('notes')).status,'Running')
    await app.reload()
    await app.getByText(/MongoDB unavailable/).waitFor()
    await button('Restart container').click()
    await waitFor('mongodb','Running')
    await database()
    await app.reload()
    await saved.waitFor()
    await service(/Harbor Notes/).click()
    await link.waitFor()
    const { proveApplications } = await import('./container-applications.mjs')
    await proveApplications({ owner, other, directory, root, read, password, mongo, notes, containers, volumes, docker })
    await button('Stop container').click()
    await button('Remove container').click()
    await button('Confirm removal').click()
    await waitFor('notes','Removed')
    await database()
    await service(/MongoDB/).click()
    await page.getByText('127.0.0.1:' + (await current('mongodb')).hostPort,{exact:true}).waitFor()
    console.log('Harbor Notes and MongoDB verified together, including recovery and independent removal.')
  } finally { await app.close() }
}
