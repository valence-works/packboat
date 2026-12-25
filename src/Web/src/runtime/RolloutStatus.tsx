import { useState } from 'react'
import { message, post, type Client } from './application'

type Entry = { at:string; owner:string; service:string; action:string }
export type Outcome = { operation:string; status:string; message:string; forwardOnly?:boolean; history?:Entry[] }
type Inspection = { operation:string; ticket:string; committed:boolean; history:Entry[]; services:{
  application:string; service:string; running:string; previous:string; candidate:string; digest:string
  previousId?:string; candidateId?:string; action:string; readiness?:string
}[] }

export function RolloutStatus({outcome,client,environment,refresh}:{
  outcome:Outcome; client:Client; environment:string; refresh:(outcome:Outcome)=>void
}) {
  const [review,show] = useState<Inspection>()
  const [error,warn] = useState('')
  const [busy,working] = useState(false)
  const pending = outcome.status==='Recovery'
  const history=review?.history ?? outcome.history
  async function act() {
    working(true); warn('')
    try {
      if (!review) {
        const actual=await post<Inspection>(client,'/settings/review-recovery',{})
        if(actual.operation!==outcome.operation)throw Error('The deployment changed. Refresh and review it again.')
        show(actual)
      } else {
        const result=await post<Outcome>(client,'/settings/recover',{ticket:review.ticket})
        show(undefined); refresh(result)
      }
    } catch (reason) {show(undefined);warn(message(reason))}
    finally {working(false)}
  }
  return <section className="pc-fields">
    <div role="status" className={pending || outcome.status==='Replacement required'?'notice':'pa-review'}>
      <strong>{environment} · {outcome.status}</strong> {outcome.message}
    </div>
    {!!history?.length && <details>
      <summary>Rollout history</summary>
      <ol>{history.map((event,index)=><li key={index}>
        <small>{new Date(event.at).toLocaleTimeString()} · Owner {event.owner.slice(0,8)}</small>
        <div>{event.service && <strong>{event.service} · </strong>}{event.action}</div>
      </li>)}</ol>
    </details>}
    {pending && review && <>
      <h3>Review recovery in {environment}</h3>
      <p>{review.committed?'The new revision was committed. Finish the rollout.':'The new revision was not committed. Restore eligible services to the previous revision.'} Services may briefly be unavailable.</p>
      {review.services.map(item=><div key={item.service} className="pa-review pa-facts">
        <strong>{item.application} / {item.service}</strong>
        <span>Current state · {item.running}</span>
        {item.readiness && <strong className={item.readiness==='Failed'?'notice':undefined}>
          {item.readiness==='Passed'?'Ready':'Readiness check failed'}
        </strong>}
        <small>Previous · {item.previous} · Replacement · {item.candidate}</small>
        <span>{item.action}</span>
        <details><summary>Containers and image</summary>
          {item.previousId && <div>Previous <code>{item.previousId}</code></div>}
          {item.candidateId && <div>Replacement <code>{item.candidateId}</code></div>}
          <div>Image <code>{item.digest}</code></div>
        </details>
      </div>)}
    </>}
    {error && <div role="alert" className="notice">{error}</div>}
    {pending && <div className="pa-actions">
      <button className={review?'primary':'secondary'} disabled={busy} onClick={act}>
        {busy?'Checking services…':!review?'Review recovery':outcome.forwardOnly?'Finish cleanup':'Recover services'}
      </button>
      {review && <button className="secondary" disabled={busy} onClick={()=>show(undefined)}>Cancel recovery</button>}
    </div>}
  </section>
}
