import assert from 'node:assert/strict'
import {readFile,writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'

// Write an application as YAML, see it on the canvas, and save from either side.
export async function proveFile({page,other,org,portalUrl,root,post,directory,image,digest,screen}) {
  const button=name=>page.getByRole('button',{name,exact:true})
  const code=page.getByLabel('Application file',{exact:true})
  const block=name=>page.locator('.pc-node').filter({hasText:name})
  const alert=text=>page.getByRole('alert').getByText(text,{exact:false})
  const selected=()=>code.evaluate(field=>field.value.slice(field.selectionStart,field.selectionEnd))
  const shop=`packboat: 1
name: Pier orders
services:
  web:
    image: ${image}
    port: 8080
    health: /ready
    settings:
      RELEASE: 1.10
      MERCHANT:
    secrets: [API_KEY]
    connections:
      CACHE_ADDRESS: {to: cache, as: host-port}
    database: {server: orders-db, name: orders, prefix: ORDERS_}
  cache:
    image: ${image}
    port: 6379
needs:
  orders-db: postgresql
`
  await page.goto(portalUrl+'/?view=applications&application=compose&organization='+org)
  await button('Code').press('Enter')
  await code.waitFor()
  assert.match(await code.inputValue(),/^packboat: 1\nname: my-app\n/)
  await code.fill('# our shop\n'+shop.replace('port: 6379','prot: 6379'))
  await page.getByText('Packboat doesn’t keep comments',{exact:false}).waitFor()
  await button('Canvas').click()
  await alert('Line 18: Packboat doesn’t know “prot” here.').waitFor()
  assert.equal(await selected(),'    prot: 6379','The wrong line is not selected')
  await screen('code-error')
  await code.fill(shop.replaceAll(image,image.replace(':amd64',':missing')))
  await button('Canvas').click()
  await alert('has no tag missing.').waitFor()
  await code.fill(shop)
  await button('Canvas').click()
  for(const name of ['web','cache','orders-db']) await block(name).waitFor()
  assert.equal(await page.locator('.pc-wire').count(),2)

  // Back in the file, every image has the exact digest behind its tag. Saving works from here.
  await button('Code').click()
  const pinned=shop.replaceAll(image,image+'@'+digest)
  await code.waitFor()
  assert.equal(await code.inputValue(),pinned)
  await button('Save version').click()
  await page.getByText('Saved version 1',{exact:true}).waitFor()
  assert.equal(await code.inputValue(),pinned)
  await screen('code')
  const {id}=(await (await page.request.get(root+'/applications/definitions')).json()).find(row=>row.name==='Pier orders')
  const read=async version=>(await (await page.request.get(root+'/applications/definitions/'+id+'/'+version)).json())
  const {definition}=await read(1)
  assert.deepEqual(definition.services[0].settings,[{name:'RELEASE',secret:false,value:'1.10'},{name:'MERCHANT',secret:false,value:null},{name:'API_KEY',secret:true,value:null}])
  assert.deepEqual([definition.services[1].tag,definition.services[1].image.digest,definition.services[1].restart],['amd64',digest,'always'])

  const [download]=await Promise.all([page.waitForEvent('download'),button('Download pier-orders.yaml').click()])
  assert.equal(download.suggestedFilename(),'pier-orders.yaml')
  assert.equal(await readFile(await download.path(),'utf8'),pinned)

  // Changing a tag and forgetting its digest would keep the old image running.
  await code.fill(pinned.replace(':amd64@',':arm64@'))
  await button('Save new version').click()
  await alert('Line 5: The tag arm64 is a different image than the one after @.').waitFor()

  // An uploaded file is edited like typed text. Someone else saves first, so the difference is shown.
  const changed=resolve(directory,'upload.yaml')
  await writeFile(changed,pinned.replace('RELEASE: 1.10','RELEASE: 1.20').replaceAll('\n','\r\n'))
  await page.getByLabel('Upload a file',{exact:true}).setInputFiles(changed)
  await page.waitForFunction(()=>document.querySelector('.pa-code textarea').value.includes('RELEASE: 1.20'))
  const theirs=structuredClone(definition)
  theirs.services[1].settings=[{name:'LIMIT',secret:false,value:'5'}]
  assert.equal((await post('/applications/definitions',{definition:theirs,parent:{id,version:1}})).status(),200)
  await button('Save new version').click()
  await alert('A newer version was saved.').waitFor()
  await button('Compare with the newest version').click()
  const difference=page.getByRole('region',{name:'Changes to version 2'})
  await difference.waitFor()
  const lines=()=>difference.locator('[data-change]').evaluateAll(rows=>rows.map(row=>row.textContent.trim()))
  assert.deepEqual(await lines(),['-       RELEASE: 1.10','+       RELEASE: 1.20','-     settings:','-       LIMIT: 5'])
  await code.fill((await code.inputValue()).replace('    port: 6379\n','    port: 6379\n    settings:\n      LIMIT: 5\n'))
  assert.deepEqual(await lines(),['-       RELEASE: 1.10','+       RELEASE: 1.20'])
  await screen('code-difference')
  await button('Save mine after version 2').click()
  await button('Save new version').click()
  await page.getByText('Saved version 3',{exact:true}).waitFor()
  await difference.waitFor({state:'detached'})
  const third=(await read(3)).definition
  assert.deepEqual([third.services[0].settings[0].value,third.services[1].settings[0].value],['1.20','5'])

  // The canvas and the file stay one design: an edit on the canvas shows up in the file.
  await button('Canvas').click()
  await block('cache').click()
  await page.getByLabel('Container port',{exact:true}).fill('6380')
  await button('Code').click()
  await code.waitFor()
  assert.match(await code.inputValue(),/port: 6380/)
  await page.setViewportSize({width:390,height:844})
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'The code view overflows on a phone')
  await screen('code-narrow')
  await page.setViewportSize({width:1366,height:900})

  const path='/applications/definitions/file/read'
  assert.equal((await other.context.request.post(root+path,{data:{text:shop},headers:{'X-CSRF':other.csrfToken}})).status(),404)
  assert.equal((await page.request.post(root+path,{data:{text:shop}})).status(),400)
  assert.equal((await post(path,{text:'['.repeat(100000)})).status(),400)
  assert.equal((await post(path,{text:shop.replaceAll(image,'registry.example.com/team/app:1')})).status(),400)
  console.log('One design as canvas and file: errors by line, exact images, download, upload and a conflict with its difference passed')
}
