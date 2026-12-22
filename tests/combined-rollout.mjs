import assert from 'node:assert/strict'
import {writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

export async function verify(rows,baseline,valid,invalid,label) {
  assert.deepEqual(rows[2],baseline[2])
  for(const [index,row] of rows.entries()){
    assert.equal(row.digest,baseline[index].digest)
    assert.equal(row.allocation,baseline[index].allocation)
    const endpoint='http://127.0.0.1:'+row.port
    assert.equal(await (await fetch(endpoint+'/label')).text(),index===2?'private':label)
    const authorized=async token=>(await fetch(endpoint+'/authorized',{headers:{authorization:'Bearer '+token}})).status
    assert.equal(await authorized(valid),index===2?403:204)
    assert.equal(await authorized(invalid),403)
  }
}

export async function configure({state,send,read,scope,secrets,manage,initialToken,nextToken,baseline,directory}) {
  const snapshot=async()=>read('/applications/settings'+scope)
  async function apply(path,ticket,status='Applied'){
    const op=await send(path,{ticket})
    for(let i=0;i<140;i++){
      const current=await snapshot()
      if(current.outcome?.operation===op.operation && current.outcome.status!=='Applying'){
        assert.equal(current.outcome.status,status)
        return current.outcome
      }
      await delay(400)
    }
    throw Error('Timed out waiting for '+status)
  }
  await verify(baseline,baseline,initialToken,nextToken,'original')
  const source=(await secrets()).sources[0]
  assert.equal(source.grants.length,2)
  await manage({action:'Stage',source:source.id,value:nextToken})
  const rotation=await send('/secrets/review',{source:source.id,revision:(await secrets()).revision})
  assert.equal(rotation.impact.length,2)
  await apply('/secrets/apply',rotation.ticket)
  const rotated=await state()
  await verify(rotated,baseline,nextToken,initialToken,'original')
  const change=async(value,expected)=>{
    const {catalog,fields}=await snapshot()
    const choices=fields.filter(f=>f.slot.variable==='DISPLAY_LABEL').map(({slot})=>slot.service==='customer-web'
      ? {slot,mode:'Override',override:'private'} : {slot,mode:'Follow'})
    assert.equal(choices.length,3)
    const plan=await send('/settings/review',{revision:catalog.revision,name:'LABEL',suggested:false,value,choices})
    assert.equal(plan.impact.filter(i=>i.before!==i.after).length,2)
    return apply('/settings/apply',plan.ticket,expected)
  }
  const interrupted=await change('check-failure','Recovery')
  const review=await send('/settings/review-recovery',{})
  assert.equal(review.operation,interrupted.operation)
  assert.ok(review.history.some(e=>e.service==='notes-web' && e.action==='Replacement ready'))
  assert.ok(review.history.some(e=>e.service==='report-web' && e.action==='Could not verify the replacement'))
  const recovery=await apply('/settings/recover',review.ticket,'Restored')
  // Docker can reassign ephemeral loopback ports when the original containers restart.
  const restored=await state()
  const stable=rows=>rows.map(({port,...identity})=>identity)
  assert.deepEqual(stable(restored),stable(rotated))
  await verify(restored,baseline,nextToken,initialToken,'original')
  await change('approved','Applied')
  const updated=await state()
  await verify(updated,baseline,nextToken,initialToken,'approved')
  assert.deepEqual((await secrets()).sources[0].grants,source.grants)
  const record=JSON.stringify({baseline,rotated,recovery,restored,updated,authenticationChecked:true,grantsUnchanged:true},null,2)
  assert.ok(!record.includes(initialToken) && !record.includes(nextToken))
  await writeFile(resolve(directory,'combined-rollout.json'),record+'\n')
  console.log('Same three applications rotated a credential, recovered a failed second consumer and applied a setting. Data, grants and override verified.')
}
