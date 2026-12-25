import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function proveSavedResource({page,org,root,portalUrl,resource,directory,read,post,current,submit,observe,remember,newOwner,password,withWriter}) {
  const button = name => page.getByRole('button',{name,exact:true})
  const field = name => page.getByLabel(name,{exact:true})
  const combo = name => page.getByRole('combobox',{name,exact:true})
  await page.goto(portalUrl+'/?view=applications&application=compose&organization='+org)
  await field('Application name').fill('Harbor Notes')
  await button('+ Add image').click()
  await combo('Registry').selectOption('local')
  await field('Image').fill('harbor-notes:bindings')
  await field('Service name').fill('notes-web')
  await submit('Inspect','/inspect')
  await combo('Access').selectOption('http')
  await field('Readiness path').fill('/notes')
  await button('Add resource').press('Enter')
  await combo('Resource').selectOption('later-mongodb')
  await field('Requirement name').fill('documents')
  await field('Database name').fill('notes')
  await button('Connect resource').click()
  const v1 = await submit('Save version','/definitions')
  assert.deepEqual(v1.definition.resources,[{name:'documents',kind:'mongodb'}])
  const path = '/definitions/'+v1.reference.id+'/1'
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  await page.reload()
  await button('Deploy…').click()
  await page.getByText('documents · server',{exact:true}).waitFor()
  assert.ok(await button('Review deployment').isDisabled())
  const empty = await post('/applications'+path+'/review',{secrets:[],resources:[],storage:[]})
  assert.equal(empty.status(),400)
  assert.equal((await read('/applications')).length,1)
  await combo('Database server').selectOption({label:'shared'})
  const {application} = await submit('Review deployment',path+'/review')
  assert.deepEqual(application.definition,v1.reference)
  const [server,web] = application.members
  assert.equal(server.owned,false)
  assert.equal(server.launch.id,resource.members[0].launch.id)
  assert.equal(web.launch.source.sourceDigest,v1.definition.services[0].image.digest)
  await page.getByRole('heading',{name:'Review Harbor Notes'}).waitFor()
  await page.screenshot({path:resolve(directory,'saved-resource-review.png'),fullPage:true})
  remember(application)
  await submit('Deploy application','')
  const {receipt} = await observe(application.id,'Ready')
  assert.deepEqual(receipt.application.definition,v1.reference)
  const before = await current('notes-web')
  const origin = 'http://127.0.0.1:'+before.hostPort
  const note = 'proof-'+randomUUID()
  const written = await fetch(origin+'/notes',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({text:note})})
  assert.equal(written.status,200)
  assert.equal((await written.json()).rows[0].text,note)
  const fresh = await newOwner()
  try {
    const saved = await (await fresh.context.request.get(root+'/applications'+path)).json()
    assert.deepEqual(saved,v1)
    for (const raw of [password,'shared',server.launch.id,application.connections[0].binding.username,application.connections[0].binding.database])
      assert.ok(!JSON.stringify(saved).includes(raw))
    const verifyNote = async () => {
      const result = await fresh.context.request.get(origin+'/notes')
      assert.equal(result.status(),200)
      assert.deepEqual((await result.json()).rows.map(n=>n.text),[note])
    }
    await verifyNote()
    await page.getByRole('link',{name:'Version 1',exact:true}).click()
    await field('Application name').fill('Harbor Notes updated')
    const v2 = await submit('Save new version','/definitions')
    assert.deepEqual(v2.reference,{id:v1.reference.id,version:2})
    const after = await current('notes-web')
    assert.equal(after.containerId,before.containerId)
    assert.equal(after.image,before.image)
    assert.deepEqual((await observe(application.id,'Ready')).receipt.application.definition,v1.reference)
    await verifyNote()
    const evidence = {saved:v1.reference,newer:v2.reference,deployment:application.id,reviewed:web.launch.source.digest,
      applied:receipt.application.definition,resourceLaunch:server.launch.id,container:after.containerId,image:after.image,
      writeAndIndependentRead:true,unchangedAfterSave:true}
    await writeFile(resolve(directory,'saved-resource.json'),JSON.stringify(evidence,null,2)+'\n')
    console.log('Saved resource: missing assignment refused, v1 wrote and read a unique note, fresh session read it before and after v2. Container and image unchanged.')
  } finally { await fresh.context.close() }
  if (withWriter) return withWriter({writer:receipt.application, v1, note, before})
  assert.ok((await post('/applications/'+application.id+'/remove')).ok())
  await observe(application.id,'Removed')
}
