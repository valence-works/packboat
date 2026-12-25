import { screenText } from './browser.mjs'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function exercise(url, info, {page, headers}) {
  const {org, placements} = JSON.parse(await readFile(info, 'utf8'))
  const shot = name => page.screenshot({path:resolve(process.env.PACKBOAT_SCREENSHOTS,name+'.png'),fullPage:true,animations:'disabled'})
  const button = name => page.getByRole('button',{name, exact:true})
  const picker = name => page.getByRole('combobox',{name, exact:true})
  let build, firstDatabase
  try {
    for (const {id,name} of placements) {
      const endpoint = url+'/api/orgs/'+org+'/runtime/placements/'+id+'/connection-change'
      await page.goto(url+'/?view=deployments&organization='+org)
      await page.getByRole('link',{name:'Purchase approvals · '+name+' connections'}).click()
      await picker('Verified build').waitFor()
      build ??= await picker('Verified build').inputValue()
      await picker('Verified build').selectOption(build)
      const databases = picker('PostgreSQL database')
      assert.equal(await databases.locator('option').count(),2)
      const dev = name === 'Development'
      const [database] = await databases.selectOption({index:dev ? 1 : 0})
      const selection = {build,database}
      const review = async () => {
        const response = page.waitForResponse(r => r.url()===endpoint+'/review')
        await button('Review deployment').click()
        const result = await (await response).json()
        assert.equal(result.state,'preview')
        assert.equal(result.build,build)
        assert.deepEqual(result.consumers.map(c => [c.logical,c.proposed]),Array(2).fill(['primary',dev?'development_approval_alternate':'staging_approval']))
        return result.review
      }
      if (dev) {
        firstDatabase = database
        await shot('select')
        await page.setViewportSize({width:360,height:800})
        await shot('select-mobile')
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
        await page.setViewportSize({width:1280,height:850})
        const ticket = await review()
        const alternate = await (await page.request.get(endpoint)).json()
        const other = alternate.options.builds.find(b=>b.id!==build)
        for (const changed of [{build,database:alternate.options.databases[0].id}, ...(other ? [{build:other.id,database}] : [])]) {
          const stale = await page.request.post(endpoint+'/apply',{headers,data:{selection:changed,review:ticket}})
          assert.equal((await stale.json()).state,'stale')
        }
        await page.setViewportSize({width:360,height:800})
        await shot('review-mobile')
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth <= innerWidth))
        await button('Cancel').press('Enter')
        await page.setViewportSize({width:1280,height:850})
        await picker('Verified build').selectOption(build)
        await databases.selectOption(database)
      } else {
        const refused = await page.request.post(endpoint+'/review',{headers,data:{selection:{build,database:firstDatabase}}})
        assert.equal((await refused.json()).state,'stale')
      }
      const ticket = await review()
      await shot('review-'+name)
      const response = page.waitForResponse(r=>r.url()===endpoint+'/apply',{timeout:210000})
      await button('Deploy application').click()
      const receipt = await (await response).json()
      assert.equal(receipt.state,'deployed')
      assert.equal(receipt.ready,true)
      const replay = await page.request.post(endpoint+'/apply',{headers,data:{selection,review:ticket}})
      assert.equal((await replay.json()).state,'stale')
      await page.reload()
      await page.getByText('Application ready.',{exact:false}).waitFor()
      await button('Check readiness').click()
      await page.getByText('Application ready.',{exact:false}).waitFor()
      await shot('receipt-'+name)
      console.log(name,build,'ready')
    }
  } catch (error) {
    await shot('failed').catch(()=>{})
    console.error((await screenText(page)).slice(-650))
    throw error
  }
}
