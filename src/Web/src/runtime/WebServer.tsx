import { useEffect, useRef, useState } from 'react'
import { request, type Organization } from '../api'
import { EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import type { ImagePin, VersionRef } from './definitions'
import './applications.css'
import './webServer.css'

type Version = VersionRef & {name:string}
type Release = {name:string; version:VersionRef; image:ImagePin; port:number; path:string; readiness?:string; inputs:{name:string;secret:boolean}[]}
type Site = {label:string; current:Release; previous?:Release; connected:boolean}
type Server = {name:string; domain:string; revision:string; prefix?:string; seen?:string; expires:string; platform?:string; port:number
  pending?:string; healthy?:string[]; online:boolean; gateway:boolean; error?:string; sites:Site[]}
type Directory = {server:Server|null; lab:boolean}
const changes = {
  deploy:['Deploy website','Start the selected version and route HTTPS traffic after its HTTP check passes.'],
  update:['Update','Check the replacement before switching traffic. Keep the current release for rollback.'],
  rollback:['Roll back','Restore the previous release on this hostname. Keep the current release for recovery.'],
  disconnect:['Disconnect','Stop routing new requests. Both releases stay on the server.'],
  connect:['Reconnect','Check the current release and restore its HTTPS route.'],
  remove:['Remove website','Delete the website containers and their private networks. This cannot be undone.']
} as const
type Action = keyof typeof changes
type Review = {ticket:string; host:string; name:string; port:number; current?:Release; destination?:Release; previous?:Release}
const versionKey = (v:VersionRef) => v.id+'-'+v.version
const suffix = (port:number) => port===443?'':':'+port

function ReleaseDetails({release:r}:{release:Release}) {
  const keys = r.inputs.filter(i=>i.secret)
  return <div className="ws-release">
    <strong>{r.name} · v{r.version.version}</strong>
    <code>{r.image.registry}/{r.image.repository}@{r.image.digest}</code>
    <span>HTTP port {r.port} · Check {r.readiness || r.path}</span>
    {r.inputs.length>0 && <span>Inputs · {r.inputs.map(i=>i.name+(i.secret?' (secret)':'')).join(', ')}</span>}
    {keys.length>0 && <span>Supply secret values on the server in a private root-owned JSON file at <code>/var/lib/packboat-server/secrets/{r.version.id}/{r.version.version}.json</code></span>}
  </div>
}

export default function WebServer({organization,token,navigate}:{
  organization:Organization; token:string; navigate:(next:WorkspaceLocation)=>void
}) {
  const root='/api/orgs/'+organization.id+'/runtime'
  const url=root+'/server'
  const owner=organization.role==='Owner'
  const [data,setData]=useState<Directory>()
  const [retry,refresh]=useState(0)
  const [loadingError,failed]=useState(false)
  const [busy,working]=useState(false)
  const [error,warn]=useState('')
  const [name,setName]=useState('')
  const [domain,setDomain]=useState('')
  const [code,setCode]=useState('')
  const [reveal,show]=useState(false)
  const [forget,confirmForget]=useState(false)
  const [versions,list]=useState<Version[]>([])
  const [version,choose]=useState('')
  const [label,setLabel]=useState('')
  const [action,edit]=useState<Action>()
  const [review,preview]=useState<Review>()
  const focus=useRef<HTMLHeadingElement>(null)
  const s=data?.server
  const canChange=!!s?.online && s.gateway && !s.pending && !busy && !loadingError
  const route=(runtimeApplication:string):WorkspaceLocation=>({view:'applications',organization:organization.id,runtimeApplication})
  useEffect(()=>{
    const controller=new AbortController()
    let timer:number
    async function read() {
      try {
        const current=await request<Directory>(url,{signal:controller.signal})
        if(controller.signal.aborted) return
        setData(current)
        failed(false)
        if(current.server?.seen || !current.server) {setCode('');show(false)}
      } catch { if(!controller.signal.aborted) failed(true) }
      if(!controller.signal.aborted) timer=window.setTimeout(read,3000)
    }
    void read()
    return ()=>{controller.abort();window.clearTimeout(timer)}
  },[url,retry])
  useEffect(()=>{focus.current?.focus()},[action,review,forget])
  async function perform(task:()=>Promise<void>) {
    working(true);warn('')
    try { await task();refresh(n=>n+1) }
    catch(e) { warn(e instanceof Error?e.message:'Could not reach Packboat.') }
    finally { working(false) }
  }
  function post<T>(path:string,body:unknown) {
    return request<T>(url+'/'+path,{method:'POST',headers:{'X-CSRF':token,'Content-Type':'application/json'},body:JSON.stringify(body)})
  }
  function cancel() {
    edit(undefined);preview(undefined);confirmForget(false);warn('')
  }
  function begin(next:Action,site?:Site) {
    void perform(async()=>{
      const rows=await request<Version[]>(root+'/applications/definitions')
      list(rows.filter(v=>!site || (v.id===site.current.version.id && v.version!==site.current.version.version)))
      choose('');setLabel(site?.label??'');edit(next)
    })
  }
  function check(next:Action,host:string) {
    const v=versions.find(row=>versionKey(row)===version)
    void perform(async()=>{
      const result=await post<Review>('review',{revision:s?.revision,action:next,label:host,
        version:(next==='deploy'||next==='update') && v?{id:v.id,version:v.version}:undefined})
      edit(next);setLabel(host);preview(result)
    })
  }
  function forgetServer() {
    void perform(async()=>{await post(s!.revision+'/forget',{});setCode('');setData(undefined);cancel()})
  }
  return <section className="pb-applications ws-page">
    <div><WorkspaceLink route={route('deploy')} navigate={navigate} className="pc-text">← Applications</WorkspaceLink></div>
    <header className="pa-row">
      <h1>Web server</h1>
      {s?.seen && !action && !forget && owner && <button className="primary" disabled={!canChange} onClick={()=>begin('deploy')}>Deploy website</button>}
    </header>
    {loadingError && <p className="notice" role="alert">Cannot refresh server status. Changes are paused until Packboat reconnects.</p>}
    {!data && !loadingError && <p role="status">Reading server…</p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {data && !s && <Panel className="pa-detail">
      <div className="pa-actions"><EntityIcon kind="target" size={40}/><h2>Add a server</h2></div>
      <p>Use a dedicated Linux host with Docker, Python 3.10+ and systemd. The agent calls Packboat and runs Caddy for HTTPS.</p>
      {owner ? <form className="pa-form" onSubmit={e=>{e.preventDefault();void perform(async()=>{
        const result=await post<{code:string}>('register',{name:name.trim(),domain:domain.trim().toLowerCase()})
        setCode(result.code);show(false)
      })}}>
        <div className="ws-fields">
          <label>Server name<input className="field" required value={name} onChange={e=>setName(e.target.value)} maxLength={64} placeholder="Demo server"/></label>
          <label>DNS zone<input className="field" required value={domain} onChange={e=>setDomain(e.target.value)} placeholder={data.lab?'apps.packboat.test':'apps.example.org'}/></label>
        </div>
        <p>{data.lab?'Local test only. Use a .test zone and a private certificate on port 8443.':'Use a zone you control. Point each website’s DNS record to this server and reserve ports 80 and 443 for Caddy.'}</p>
        <div><button className="primary" disabled={busy || loadingError}>Get pairing code</button></div>
      </form> : <p>A workspace owner can add a server.</p>}
    </Panel>}
    {s && !s.seen && <Panel className="pa-detail">
      <h2>Waiting for {s.name}</h2>
      <p>{s.domain} · {Date.parse(s.expires)<=Date.now()?'Pairing expired. Cancel setup and request a new code.':'Pairing expires at '+new Date(s.expires).toLocaleTimeString()}</p>
      {owner && <>
        <p>1. <a className="pc-text" href={url+'/installer'} download>Download the agent</a>, inspect it and transfer it to your dedicated server.</p>
        <p>2. Run this on the server. It installs a root service and a dedicated Caddy container. Enter the registry namespace you trust when prompted.</p>
        <code className="ws-command">sudo python3 -I packboat-server.py install --portal {window.location.origin} --workspace {organization.id} --zone {s.domain} {data.lab?'--local':'--public'}</code>
        <p>3. Enter the one-time pairing code at the prompt. Anyone with it can claim this server.</p>
        {code ? <div className="pa-actions"><button className="secondary" onClick={()=>show(!reveal)}>{reveal?'Hide code':'Show pairing code'}</button>
          {reveal && <code aria-label="Pairing code">{code}</code>}</div> : <p>The code is no longer visible. Cancel setup to start again.</p>}
        <div><button className="secondary" disabled={busy} onClick={forgetServer}>Cancel setup</button></div>
      </>}
    </Panel>}
    {s?.seen && <>
      <Panel className="pa-detail">
        <div className="pa-row">
          <h2><EntityIcon kind="target" size={32}/>{s.name}</h2>
          <StatusBadge tone={s.online && s.gateway && !loadingError?'success':'warning'}>{loadingError?'Status unknown':!s.online?'Offline':s.gateway?'Online':'Starting gateway'}</StatusBadge>
        </div>
        <p>{s.domain} · {s.platform} · Docker + Caddy · {data?.lab?'Local HTTPS on 8443':'Public HTTPS'}</p>
        <small>Allowed images · {s.prefix} · Last contact {new Date(s.seen).toLocaleTimeString()}</small>
        {!s.online && <p>Check the agent on the server. Existing routes can keep serving while it is offline.</p>}
        {s.pending && <p role="status">Waiting for the server to finish “{changes[s.pending as Action]?.[0]}”…</p>}
        {s.error && <p className="notice" role="alert">{s.error}</p>}
      </Panel>
      {forget ? <Panel className="pa-detail">
        <h2 tabIndex={-1} ref={focus}>Forget this server?</h2>
        <p>Revoke the agent’s access. The service and Caddy remain installed on the machine.</p>
        <div className="pa-actions"><button disabled={busy} className="primary" onClick={forgetServer}>Revoke access</button>
          <button className="secondary" onClick={cancel}>Cancel</button></div>
      </Panel> : action && review ? <Panel className="pa-detail">
        <h2 tabIndex={-1} ref={focus}>Review · {changes[action][0]}</h2>
        <strong>{review.host}{suffix(review.port)} · {review.name}</strong>
        <p>{changes[action][1]}</p>
        {review.current && <p>Current · {review.current.name} v{review.current.version.version}</p>}
        {review.destination && <ReleaseDetails release={review.destination}/>}
        {action==='remove' && review.previous && <p>Also remove {review.previous.name} v{review.previous.version.version}</p>}
        {action==='update' && review.previous && <p>After a successful switch, retire v{review.previous.version.version}.</p>}
        {data?.lab?<p>Local test only. The server uses a private certificate.</p>:<p>DNS is managed separately. Check the public record and HTTPS after deployment.</p>}
        <div className="pa-actions">
          <button className="primary" disabled={!canChange} onClick={()=>void perform(async()=>{
            await post('apply',{ticket:review.ticket});setData({...data!,server:{...s,pending:action}});cancel()
          })}>{action==='deploy'?'Confirm deployment':action==='remove'?'Confirm removal':'Confirm '+changes[action][0].toLowerCase()}</button>
          <button className="secondary" disabled={busy} onClick={()=>{
            if(action==='update'||action==='deploy') {preview(undefined);warn('')}
            else cancel()
          }}>Back</button>
        </div>
      </Panel> : action ? <form className="pa-form" onSubmit={e=>{e.preventDefault();check(action,label)}}>
        <Panel className="pa-detail">
          <h2 tabIndex={-1} ref={focus}>{changes[action][0]}</h2>
          <p>Choose a saved application with one stateless HTTP service and restart set to Unless stopped.</p>
          <div className="ws-fields">
            <label>Saved version<select className="field" required value={version} onChange={e=>choose(e.target.value)}>
              <option value="">Choose a version</option>
              {versions.map(v=><option key={versionKey(v)} value={versionKey(v)}>{v.name} · v{v.version}</option>)}
            </select></label>
            <label>Subdomain<input className="field" required readOnly={action==='update'} maxLength={63} value={label} onChange={e=>setLabel(e.target.value.toLowerCase())} placeholder="cafe"/></label>
          </div>
          <p>https://{label || '…'}.{s.domain}{suffix(s.port)}</p>
          {!versions.length && <p>No versions to choose from. <WorkspaceLink route={route('design')} navigate={navigate} className="pc-text">Save an application version</WorkspaceLink></p>}
          <div className="pa-actions"><button className="primary" disabled={!canChange || !version || !label}>Review deployment</button>
            <button type="button" className="secondary" disabled={busy} onClick={cancel}>Cancel</button></div>
        </Panel>
      </form> : <>
        <h2>Websites</h2>
        {!s.sites.length && <Panel className="pa-detail"><p>No websites yet. Deploy a saved version to assign its first hostname.</p>
          {owner && <div><button className="secondary" disabled={busy || !!s.pending} onClick={()=>confirmForget(true)}>Forget server</button></div>}</Panel>}
        {s.sites.map(site=>{
          const host=site.label+'.'+s.domain+suffix(s.port)
          const status=!site.connected?'Disconnected':loadingError||!s.online?'Unknown':s.healthy?.includes(site.label)?'HTTP ready':'Check failed'
          return <Panel className="pa-detail" key={site.label}>
            <div className="pa-row">
              <h3>{site.current.name} · v{site.current.version.version}</h3>
              <StatusBadge tone={status==='HTTP ready'?'success':status==='Check failed'?'warning':'neutral'}>{status}</StatusBadge>
            </div>
            <div>{site.connected?<a className="pc-text" target="_blank" rel="noreferrer" href={'https://'+host+site.current.path}>{host} ↗</a>:host}</div>
            <details><summary>Release details</summary><ReleaseDetails release={site.current}/>
              {site.previous && <p>Previous · v{site.previous.version.version}</p>}</details>
            {owner && <div className="pa-actions">
              {site.connected && <button className="secondary" disabled={!canChange} onClick={()=>begin('update',site)}>Update</button>}
              {(site.connected?(site.previous?['rollback','disconnect']:['disconnect']):['connect','remove']).map(key=>
                <button key={key} className="secondary" disabled={!canChange} onClick={()=>check(key as Action,site.label)}>{changes[key as Action][0]}</button>)}
            </div>}
          </Panel>
        })}
      </>}
    </>}
  </section>
}
