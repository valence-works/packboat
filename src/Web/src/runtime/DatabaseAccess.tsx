import { useEffect, useState } from 'react'
import { request } from '../api'
import { message, post, type Application, type Client, type Draft, type Edge } from './application'
import type { SavedDefinition, VersionRef } from './definitions'

type Recipient = {version:VersionRef;name:string;consumer:string;requirement:string;kind:string;image:{repository:string;digest:string}}
type Grant = {id:string;recipient:Recipient;scope:string;allocation:{id:string;serverLaunch:string;physicalName:string};source:string;state:string}
type Access = {owner:boolean;grants:Grant[];recipients:Recipient[]}
type Use = {app:Application;edge:Edge;status:string}
const label = (r:Recipient) => r.name+' · v'+r.version.version+' · '+r.consumer+' / '+r.requirement
const recipientKey = (r:Recipient) => [r.version.id,r.version.version,r.consumer,r.requirement].join('/')

export function useDatabaseAccess(root:string,enabled:boolean,environmentId?:string) {
  const [data,setData] = useState<Access>()
  const [error,setError] = useState('')
  const [retry,refresh] = useState(0)
  useEffect(()=>{
    setData(undefined);setError('')
    if (!enabled) return
    const controller = new AbortController()
    request<Access>(root+'/applications/grants'+(environmentId?'?environmentId='+environmentId:''),{signal:controller.signal})
      .then(result=>{if (!controller.signal.aborted) setData(result)})
      .catch(reason=>{if (!controller.signal.aborted) setError(message(reason))})
    return ()=>controller.abort()
  },[root,enabled,retry,environmentId])
  return {data,error,refresh:()=>refresh(n=>n+1)}
}

export function GrantManager({client,access,kind,launch,uses,refresh}:{
  client:Client;access:Access;kind:string;launch:string;uses:Use[];refresh:()=>void
}) {
  const [sharing,setSharing] = useState(false)
  const [source,pick] = useState('')
  const [to,select] = useState('')
  const [removal,confirm] = useState<{id:string;bindings:string[]}>()
  const [error,setError] = useState('')
  const [busy,setBusy] = useState(false)
  const grants = access.grants.filter(g=>g.allocation.serverLaunch===launch)
  const writers = uses.filter(u=>!u.edge.binding?.grantId && u.edge.binding?.allocation && ['Running','Ready'].includes(u.status))
  const writer = writers.find(u=>u.edge.binding?.allocation?.id===source)
  const eligible = access.recipients.filter(r=>r.kind===kind && r.version.id!==writer?.app.definition?.id)
  const recipient = eligible.find(r=>recipientKey(r)===to)
  function close() {setSharing(false);pick('');select('');confirm(undefined);setError('')}
  async function submit() {
    setBusy(true);setError('')
    try {
      if (removal) await post(client,'/grants/revoke',removal)
      else if (writer && recipient) await post(client,'/grants',{
        writer:writer.app.id,revision:writer.app.revision,allocation:source,version:recipient.version,
        consumer:recipient.consumer,requirement:recipient.requirement
      })
      close();refresh()
    } catch (reason) {setError(message(reason))}
    finally {setBusy(false)}
  }
  if (!access.owner) return null
  return <div className="pc-fields">
    {grants.map(g=>{
      const users = uses.filter(u=>u.edge.binding?.grantId===g.id)
      return <div key={g.id} className="pa-review pc-fields pr-bindings">
        <h3>Read-only access · {label(g.recipient)}</h3>
        <span>{g.source} · {g.scope} · {g.allocation.physicalName.slice(-6)} · Local Docker</span>
        <small>{g.state==='Revoking' ? 'Revocation pending. Restore the server and retry.' :
          users.length ? 'In use by '+users.map(u=>u.edge.consumer).join(', ') : 'Available for this version, including redeployments.'}</small>
        {removal?.id===g.id ? <>
          <span>End access for this version? Running readers lose access and may fail readiness. Data and other accounts stay in place.</span>
          <div className="pa-actions"><button className="primary" disabled={busy} onClick={submit}>Confirm revocation</button>
            <button className="secondary" disabled={busy} onClick={close}>Cancel</button></div>
        </> : !sharing && !removal && <div><button className="secondary"
          onClick={()=>confirm({id:g.id,bindings:users.map(u=>u.edge.binding!.id!)})}>{g.state==='Revoking'?'Retry revocation':'Revoke access'}</button></div>}
      </div>
    })}
    {sharing ? <div className="pa-review pc-fields pr-bindings">
      <h3>Share an existing database</h3>
      <label>Database to share<select className="field" value={source} onChange={e=>{pick(e.target.value);select('')}}>
        <option value="">Choose a database</option>
        {writers.map(u=><option key={u.edge.binding!.allocation!.id} value={u.edge.binding!.allocation!.id}>
          {u.app.name} · {u.edge.consumer} · {u.edge.binding!.scope} · {u.edge.binding!.database?.slice(-6)}</option>)}
      </select></label>
      {writer && <label>Allow read-only access for<select className="field" value={to} onChange={e=>select(e.target.value)}>
        <option value="">Choose a saved service and requirement</option>
        {eligible.map(r=><option key={recipientKey(r)} value={recipientKey(r)}>{label(r)}</option>)}
      </select></label>}
      {writer && !eligible.length && <small>Save another application with a compatible database requirement first.</small>}
      {writer && recipient && <>
        <strong>{recipient.name} v{recipient.version.version} can read all records in {writer.app.name} · {writer.edge.binding!.scope}.</strong>
        <span>Local Docker only. Redeploying this version keeps permission. A new version needs another grant.</span>
        <details><summary>Image and database identifiers</summary>
          <code>{recipient.image.repository}@{recipient.image.digest}</code><br/><code>{writer.edge.binding!.database}</code></details>
      </>}
      <div className="pa-actions">
        <button className="primary" disabled={!writer || !recipient || busy} onClick={submit}>Confirm grant</button>
        <button className="secondary" disabled={busy} onClick={close}>Cancel</button>
      </div>
    </div> : !removal && !!writers.length && <div><button className="secondary" onClick={()=>setSharing(true)}>Grant read-only access</button></div>}
    {error && <div role="alert">{error} <button className="pc-text" onClick={refresh}>Refresh access</button></div>}
  </div>
}

export function AllocationPicker({root,saved,row,change,environmentId}:{
  environmentId?:string;
  root:string;saved:SavedDefinition;row:Draft;change:(patch:Partial<Draft>)=>void
}) {
  const {data,error,refresh} = useDatabaseAccess(root,true,environmentId)
  const matches = data?.grants.filter(g=>g.state==='Active' && g.recipient.version.id===saved.reference.id &&
    g.recipient.version.version===saved.reference.version && g.recipient.requirement===row.requirement &&
    g.allocation.serverLaunch===row.launchId) ?? []
  if (error) return <small role="alert">{error} <button className="pc-text" onClick={refresh}>Retry</button></small>
  if (!data) return <small>Checking read-only access…</small>
  return <>{saved.definition.connections.filter(e=>e.provider===row.requirement).map(e=>{
    const available = matches.filter(g=>g.recipient.consumer===e.consumer)
    const value = row.readOnly?.find(r=>r.consumer===e.consumer)?.grantId ?? ''
    if (!available.length && !value) return <small key={e.consumer}>{e.consumer} will get a private database. To share data, ask the workspace owner to grant this version read-only access in Databases.</small>
    return <label key={e.consumer}>Database access for {e.consumer}
      <select className="field" value={value} onChange={event=>{
        const remaining = row.readOnly?.filter(r=>r.consumer!==e.consumer) ?? []
        change({readOnly:event.target.value ? [...remaining,{consumer:e.consumer,grantId:event.target.value}] : remaining})
      }}>
        <option value="">New private database · read and write</option>
        {value && !available.some(g=>g.id===value) && <option disabled value={value}>Grant unavailable · review required</option>}
        {available.map(g=><option value={g.id} key={g.id}>Use existing allocation · {g.source} · {g.scope} · {g.allocation.physicalName.slice(-6)} · read only</option>)}
      </select>
    </label>
  })}</>
}
