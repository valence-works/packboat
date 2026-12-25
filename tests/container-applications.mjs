import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { screenText } from './browser.mjs'

export async function proveApplications({ owner, other, directory, root, read, password, mongo, notes, containers, volumes, docker }) {
  const org = owner.project.organizationId
  const page = await owner.context.newPage()
  const url = new URL(root).origin + '/?view=applications&organization=' + org
  const button = name => page.getByRole('button', {name,exact:true})
  const field = name => page.getByLabel(name, {exact:true})
  const post = (path, data = {}) => page.request.post(root + path,{headers:{'X-CSRF':owner.csrfToken},data})
  const current = async name => (await read('/services/' + name + '/berth')).run
  const create = async title => {
    await page.getByRole('link',{name:'Group services or use an example',exact:true}).click()
    await page.getByRole('button',{name:title}).press('Enter')
  }
  async function submit(name, path) {
    const result = page.waitForResponse(r => r.url() === root + '/applications' + path && r.request().method() === 'POST')
    await button(name).click()
    const response = await result
    const text = await response.text()
    assert.ok(!text.includes(password))
    if (path !== '/review') assert.ok(!response.request().postData().includes(password))
    if (!response.ok()) throw Error(name + ' ' + response.status() + ' ' + text.slice(0,200))
    return JSON.parse(text)
  }
  async function observe(id, status) {
    let last
    for (let i=0;i<100;i++) {
      last = (await read('/applications')).find(o => o.receipt.application.id === id)
      if (!last && status === 'Removed') return
      if (last?.status === 'Failed') throw Error(last.receipt.error)
      if (last?.status === status) return last
      await delay(500)
    }
    throw Error('Expected ' + status + ', observed ' + last?.status + ' ' + last?.states)
  }
  async function unchanged() {
    for (const [name, run] of [['notes',notes],['mongodb',mongo]]) {
      const now = await current(name)
      assert.equal(now.containerId,run.containerId)
      assert.equal(now.status,'Running')
    }
  }
  async function remove(id) {
    await button('Remove application').click()
    await submit('Confirm removal','/' + id + '/remove')
    await observe(id,'Removed')
    await unchanged()
  }
  const created = new Set()
  async function remember() {
    for (const name of created) {
      const run = await current(name).catch(()=>null)
      if (run?.containerId && !containers.includes(run.containerId)) containers.push(run.containerId)
    }
  }
  async function deploy(prefix, database, secret, expected) {
    await page.goto(url)
    await create(/Deploy Harbor Notes/)
    await field('Application name').fill('Notes ' + prefix)
    await field('Service prefix').fill(prefix)
    if (database) await page.getByRole('combobox',{name:'MongoDB service',exact:true}).selectOption(database.launch.id)
    await field('Database password').fill(secret)
    const review = await submit('Review application','/review')
    assert.ok(!JSON.stringify(review).includes(secret))
    await button('Deploy application').waitFor()
    assert.ok(!(await page.locator('main').innerText()).includes(secret))
    const [db, web] = review.application.members
    assert.equal(db.owned,!database)
    assert.equal(db.create,!database)
    assert.ok(web.owned && web.create)
    assert.equal(web.launch.source.container.dependency.launchId,db.launch.id)
    if (!database) {
      const volume = db.launch.source.container.volume
      assert.equal(db.launch.containerPort,null)
      volumes.push({name:'packboat-' + org.replaceAll('-','') + '-data-' + volume.name,org,id:volume.id,template:'registry-image'})
      created.add(db.service)
    }
    created.add(web.service)
    const result = await submit('Deploy application','')
    const id = result.application.id
    assert.equal(id,review.application.id)
    const item = await observe(id,expected)
    await remember()
    assert.deepEqual(item.states,['Running','Running'])
    assert.ok(!JSON.stringify(item).includes(secret))
    await page.getByText(expected === 'Ready' ? 'HTTP readiness passed' : 'HTTP readiness failed',{exact:true}).waitFor()
    await unchanged()
    return {id, db, web, ticket:review.ticket}
  }
  try {
    await page.goto(url)
    await create(/Group existing services/)
    assert.equal(await field('Own notes').isChecked(),false)
    assert.equal(await field('Own mongodb').isChecked(),false)
    const {application,ticket} = await submit('Review application','/review')
    assert.deepEqual(application.members.map(m=>m.launch.id),[mongo.launch.id,notes.launch.id])
    assert.equal((await post('/applications',{ticket:'invalid'})).status(),409)
    await submit('Group services','')
    await page.getByText('HTTP readiness passed',{exact:true}).waitFor()
    await page.reload()
    await page.getByRole('button',{name:/mongodb.*Shared/}).press('Enter')
    await page.getByRole('link',{name:'Inspect deployment',exact:true}).waitFor()
    await page.getByRole('button',{name:'notes → mongodb',exact:true}).press('Enter')
    await page.getByRole('heading',{name:'notes → mongodb',exact:true}).waitFor()
    assert.equal((await other.context.request.get(root + '/applications')).status(),404)
    assert.equal((await post('/services/mongodb/berth/' + mongo.launch.id + '/remove')).status(),409)
    await unchanged()
    const old = await post('/applications/review', {name:'Stale grouping',services:[{service:'mongodb',launchId:mongo.launch.id},
      {service:'notes',launchId:notes.launch.id}],connections:[]})
    assert.equal(old.status(),200)
    const control = '/services/mongodb/berth/' + mongo.launch.id + '/'
    assert.equal((await post(control + 'stop')).status(),202)
    await page.getByText('Connection unavailable',{exact:true}).waitFor()
    for (let n=0;n<60 && (await current('mongodb')).status !== 'Stopped';n++) await delay(500)
    assert.equal((await current('mongodb')).status,'Stopped')
    assert.equal((await post('/applications',{ticket:(await old.json()).ticket})).status(),409)
    assert.equal((await post(control + 'remove')).status(),409)
    assert.equal((await post(control + 'restart')).status(),202)
    await observe(application.id,'Ready')
    await page.getByText('HTTP readiness passed',{exact:true}).waitFor()
    await unchanged()
    await button('Ungroup').click()
    await submit('Confirm ungroup','/' + application.id + '/ungroup')
    await observe(application.id,'Removed')
    assert.equal((await post('/applications',{ticket})).status(),409)
    await unchanged()
    console.log('Applications preserved existing containers, detected a stopped database, rejected a stale review and recovered.')
    const fresh = await deploy('pair',null,password,'Ready')
    const database = await current(fresh.db.service)
    const app = await owner.context.newPage()
    try {
      await app.goto(await page.getByRole('link',{name:/Open app/}).getAttribute('href'))
      await app.getByText('Connected to MongoDB · pair-db',{exact:true}).waitFor()
      await app.getByLabel('New note').fill('A new berth')
      await app.getByRole('button',{name:'Save note'}).press('Enter')
      const note = app.getByRole('listitem').filter({hasText:'A new berth'})
      await note.waitFor()
      await app.reload()
      await note.waitFor()
    } finally { await app.close() }
    for (const width of [375,1366]) {
      await page.setViewportSize({width,height:900})
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
      await page.screenshot({path:resolve(directory,'application-' + width + '.png'),fullPage:true})
    }
    console.log('Applications deployed two owned containers and read a saved note after reload.')
    const shared = await deploy('reuse',database,password,'Ready')
    await page.getByText(/Also used by/).waitFor()
    await page.screenshot({path:resolve(directory,'application-shared.png'),fullPage:true})
    await page.goto(url + '&application=' + fresh.id)
    await page.getByText(/Removal is blocked/).waitFor()
    assert.ok(await button('Remove application').isDisabled())
    assert.equal((await post('/applications/' + fresh.id + '/remove')).status(),409)
    await page.goto(url + '&application=' + shared.id)
    await remove(shared.id)
    assert.equal((await current('pair-db')).containerId,database.containerId)
    await observe(fresh.id,'Ready')
    const failed = await deploy('wrong',mongo,'deliberately-incorrect','Degraded')
    await page.screenshot({path:resolve(directory,'application-degraded.png'),fullPage:true})
    await remove(failed.id)
    await page.goto(url + '&application=' + fresh.id)
    await remove(fresh.id)
    assert.equal((await current('pair-web')).status,'Removed')
    assert.equal((await current('pair-db')).status,'Removed')
    assert.ok(docker('volume','inspect','--format','{{.Name}}',volumes.at(-1).name))
    assert.equal((await read('/applications')).length,0)
    console.log('Applications detected unavailable credentials, protected shared use and retained owned storage.')
  } catch (reason) {
    console.error('Application screen', (await screenText(page)).replaceAll(password,'[hidden]').slice(0,1000))
    throw reason
  } finally { await remember(); await page.close() }
}
