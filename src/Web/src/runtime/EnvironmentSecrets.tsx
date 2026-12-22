import { useEffect, useState } from 'react'
import { request } from '../api'
import { Panel } from '../design/Primitives'
import { post, message, type Client, type DockerEnvironment, type SecretLink } from './application'
import type { VersionRef } from './definitions'

type Recipient = { definition:VersionRef; service:string; variable:string }
type Source = { id:string; name:string; current:number; versions:{number:number;revoked:boolean;issuerRevoked:boolean;restartPending:boolean}[]
  grants:{id:string;recipient:Recipient;revoked:boolean}[] }
type Library = { revision:number; sources:Source[]; recipients:{name:string;recipient:Recipient}[]
  uses:{name:string;link:SecretLink}[]; outcome?:{operation:string;status:string;message:string;forwardOnly?:boolean} }
type Plan = { ticket?:string; name:string; version:number; impact:{applicationName:string; slot:{service:string;variable:string}
  mode:string; before:number; after:number; forwardOnly:boolean; blocker?:string; digest:string}[] }
type Props = { client:Client; environments:DockerEnvironment[]; change:(id:string)=>void; close:()=>void }

function identity(r:Recipient) {return [r.definition.id,r.definition.version,r.service,r.variable].join('/')}
function describe(r:Recipient,lib:Library) {
  const title=lib.recipients.find(t=>identity(t.recipient)===identity(r))?.name ?? 'Unknown application'
  return title+' · v'+r.definition.version+' / '+r.service+' · '+r.variable
}

export function EnvironmentSecrets({client,environments,change,close}:Props) {
  const [data,setData] = useState<Library>()
  const [error,setError] = useState('')
  const [revision,reload] = useState(0)
  const [id,choose] = useState<string>()
  const [busy,working] = useState(false)
  const [name,setName] = useState('')
  const [value,setValue] = useState('')
  const [recipient,select] = useState('')
  const [plan,review] = useState<Plan>()
  const [confirm,ask] = useState<string>()
  const [rotation,track] = useState<string>()
  const {root,environmentId} = client
  const environment=environments.find(e=>e.id===environmentId)!
  useEffect(()=>{
    const controller=new AbortController()
    let timer:ReturnType<typeof setTimeout>
    async function read() {
      try {
        const result=await request<Library>(root+'/applications/secrets?environmentId='+environmentId,{signal:controller.signal})
        if(controller.signal.aborted)return
        setData(result)
        if(result.outcome?.status==='Applying')timer=setTimeout(read,700)
      }catch(reason){if(!controller.signal.aborted)setError(message(reason))}
    }
    void read()
    return ()=>{controller.abort();clearTimeout(timer)}
  },[root,environmentId,revision])
  function reset(next?:string) {
    setError(''); setName(''); setValue(''); select(''); ask(undefined); review(undefined); choose(next); track(undefined)
  }
  function refresh(next?:string,operation?:string) {
    reset(next); track(operation); setData(undefined); reload(r=>r+1)
  }
  const current=data?.sources.find(s=>s.id===(id ?? data.sources[0]?.id))
  const pending=current?.versions.find(v=>!v.revoked && v.number>current.current)
  const uses=data?.uses.filter(u=>u.link.source===current?.id) ?? []
  async function act(action:string,extra:Record<string,unknown>={}) {
    setError('');working(true)
    try{
      const input={source:current?.id,revision:data!.revision}
      if(action==='Review') {
        track(undefined)
        review(await post<Plan>(client,'/secrets/review',input))
      } else if(action==='Apply'||action==='Recover') {
        const result=action==='Apply' ? await post<{operation:string}>(client,'/secrets/apply',{ticket:plan!.ticket}) :
          await post<{operation:string}>(client,'/settings/recover',{operation:data!.outcome!.operation})
        refresh(current?.id,result.operation)
      } else {
        const saved=await post<Source>(client,'/secrets',{...input,action,...extra})
        refresh(saved.id)
      }
    }catch(reason){setError(message(reason));review(undefined)}
    finally{working(false); setValue('')}
  }
  const outcome=data?.outcome
  const forward=plan?.impact.some(i=>i.forwardOnly)
  const affected=uses.filter(u=>current?.versions.some(v=>v.issuerRevoked && v.number===u.link.version))
  const changing=outcome?.status==='Applying'||outcome?.status==='Recovery'
  const action=(key:string,label:string,details:string,execute:()=>void)=> confirm!==key ?
    <button className="secondary" onClick={()=>ask(key)}>{label}</button> :
    <div className="pc-fields"><p>{details}</p><div className="pa-actions">
      <button className="primary" onClick={execute}>Confirm {label.toLowerCase()}</button>
      <button className="secondary" onClick={()=>ask(undefined)}>Cancel</button></div></div>
  const eligible=data?.recipients.filter(r=>!current?.grants.some(g=>!g.revoked && identity(g.recipient)===identity(r.recipient))) ?? []
  const chosen=eligible.find(r=>identity(r.recipient)===recipient)
  const incident=current && current.versions.some(v=>!v.revoked) && <details>
    <summary>Report revocation at issuer</summary>
    <p>Use this only after the issuer has disabled a credential. Packboat cannot revoke it at the issuer.</p>
    {current.versions.filter(v=>!v.revoked).map(v=>{
      const consumers=uses.filter(u=>u.link.version===v.number).map(u=>u.name+' / '+u.link.service)
      return <div key={v.number} className="pa-review pc-fields">
        <strong>{current.name} · v{v.number} · {environment.name}</strong>
        <span>{consumers.join(', ') || 'No current consumers'}</span>
        {action('incident-'+v.number,'Report v'+v.number+' revoked',
          'This cannot be undone. Block delivery and rollback immediately, including pins. Running containers stay up with automatic restart disabled. A replacement needs review.',
          ()=>act('ReportRevocation',{version:v.number}))}
      </div>
    })}
  </details>
  return <fieldset className="pc-fields" disabled={busy}>
    {error && <div role="alert" className="notice">{error} <button className="secondary" onClick={()=>refresh(current?.id)}>Refresh</button></div>}
    {!data && !error && <p role="status">Checking protected revisions…</p>}
    {data && <div className="pc-two">
      <label>Environment<select className="field" value={environmentId} onChange={e=>change(e.target.value)}>
        {environments.map(e=><option key={e.id} value={e.id}>{e.name}</option>)}
      </select></label>
      <label>Shared secret<select className="field" value={current?.id ?? ''} onChange={e=>reset(e.target.value)}>
        {data.sources.map(s=><option key={s.id} value={s.id}>{s.name} · v{s.current}{s.versions.some(v=>v.issuerRevoked && v.number===s.current)?' · Revoked':''}</option>)}
        {!changing && <option value="">New secret</option>}
      </select></label>
    </div>}
    {outcome && (changing || rotation===outcome.operation) && <div role="status" className={outcome.status==='Applied'?'pa-review':'notice'}>
      <strong>{environment.name} · {outcome.status}</strong> {outcome.message}{' '}
      {outcome.status==='Recovery' && <button className="secondary" onClick={()=>act('Recover')}>{outcome.forwardOnly?'Finish cleanup':'Recover services'}</button>}
    </div>}
    {current && !plan && <>
      {affected.length>0 && <div role="alert" className="notice">
        <strong>Replacement required</strong>
        <p>Packboat will not restart these services with a revoked credential. Running containers may have lost access.</p>
        <ul>{affected.map(u=><li key={u.link.grant}>{u.name} / {u.link.service} · {u.link.variable} · {u.link.pinned?'Pin':'Follow'} v{u.link.version}</li>)}</ul>
      </div>}
      {current.versions.filter(v=>v.restartPending).map(v=><div role="alert" className="notice" key={v.number}>
        Delivery of v{v.number} is blocked. Docker automatic restart protection is unconfirmed.{' '}
        <button className="secondary" onClick={()=>act('ReportRevocation',{version:v.number})}>Retry restart protection</button>
      </div>)}
      {changing && incident}
    </>}
    {data && !changing && (plan ? <Panel title={'Review '+plan.name+' · v'+plan.version} eyebrow={environment.name} className="pc-review">
      {forward ? <p className="notice">Forward recovery only. Replace revoked credentials, including the pins shown below. These pins stay pinned to v{plan.version}. Services may be unavailable until replacement succeeds.</p> :
        <p>Only followers receive the new credential. Expect a brief interruption and new local ports. Keep the previous credential valid until readiness succeeds.</p>}
      {!plan.impact.length && <p>No deployments use this secret yet.</p>}
      {plan.impact.map(i=><div className="pa-review pa-facts" key={i.slot.service+i.slot.variable}>
        <strong>{i.blocker?'Needs attention':i.before===i.after?'Unchanged':'Update'} · {i.applicationName} / {i.slot.service}</strong>
        <span>{i.slot.variable} · {i.mode} · v{i.before}{i.forwardOnly && ' revoked'}{i.before!==i.after && ' → v'+i.after}</span>
        {i.blocker && <span>{i.blocker}</span>}<details><summary>Image digest</summary><code>{i.digest}</code></details>
      </div>)}
      {forward ? <p>Expect a brief interruption and new local ports. If the change fails, a service stopped with a revoked credential stays stopped. Review a new attempt to bring it back.</p> :
        <p>On failure Packboat will try to restore the previous containers. The old credential stays available until separately retired.</p>}
      <div className="pa-actions">{plan.ticket && <button className="primary" onClick={()=>act('Apply')}>{forward?'Apply replacement':'Apply rotation'}</button>}
        <button className="secondary" onClick={()=>review(undefined)}>Back to secret</button></div>
    </Panel> : <>
      <Panel title={current?current.name+' · v'+current.current:'New protected secret'} className="pa-detail">
        {current && (uses.length?uses.map(u=><div className="pa-row" key={u.link.grant}>
          <strong>{u.name} / {u.link.service} · {u.link.variable}</strong>
          <span>{u.link.pinned?'Pin':'Follow'} · v{u.link.version}{current.grants.some(g=>g.id===u.link.grant&&g.revoked)?' · Access revoked':''}</span>
        </div>):<p>No consumers in {environment.name}.</p>)}
        {!current && <label>Secret name<input className="field" placeholder="SERVICE_KEY" value={name} onChange={e=>setName(e.target.value)}/></label>}
        {pending ? <div className="pa-actions"><strong>Pending v{pending.number}</strong>
          <button className="primary" onClick={()=>act('Review')}>Review rotation</button></div> :
          <div className="pc-inline"><label>New secret value<input className="field" autoComplete="new-password" type="password"
            value={value} maxLength={2048} onChange={e=>setValue(e.target.value)}/></label>
            <button className="primary" disabled={!value.trim()||(!current&&!name)}
              onClick={()=>current?act('Stage',{value}):act('Create',{name,value})}>{current?'Stage revision':'Create secret'}</button>
          </div>}
        {incident}
        <small>Values are protected on the local runner and cannot be viewed here. Docker administrators can inspect running containers.</small>
        {current?.versions.filter(v=>!v.revoked && v.number!==current.current).map(v=><div className="pa-row" key={v.number}>
          <span>v{v.number} · {v.number>current.current?'Pending':'Earlier revision'}</span>
          {uses.some(u=>u.link.version===v.number)?<small>Still in use</small>:
            action('revision-'+v.number,'Retire v'+v.number,'Stop distributing this revision in Packboat. Rotate or disable it separately at its issuer.',
              ()=>act('Retire',{version:v.number}))}
        </div>)}
      </Panel>
      {current && <Panel title="Workload access" className="pa-detail">
        <p>Grant access to one saved version and input in {environment.name}. Reviewed rotations are included. A new application version needs its own grant.</p>
        {current.grants.filter(g=>!g.revoked).map(g=><div key={g.id} className="pa-row pa-review">
          <strong>{describe(g.recipient,data)}</strong>
          {action(g.id,'Revoke access','Stop future delivery. A running service keeps its credential. Disable it at the issuer to cut off live access.',
            ()=>act('Revoke',{grant:g.id}))}
        </div>)}
        {eligible.length?<div className="pc-inline"><label>Saved secret input<select value={recipient} className="field" onChange={e=>select(e.target.value)}>
          <option value="">Choose version, service and input</option>
          {eligible.map(r=><option key={identity(r.recipient)} value={identity(r.recipient)}>{describe(r.recipient,data)}</option>)}
        </select></label><button className="secondary" disabled={!chosen} onClick={()=>act('Grant',{recipient:chosen!.recipient})}>Grant access</button></div>
          :<small>No additional saved secret inputs available.</small>}
      </Panel>}
      <div><button className="secondary" onClick={close}>Done</button></div>
    </>)}
  </fieldset>
}
