import {useState} from 'react'
import {EntityIcon, Panel, StatusBadge} from '../design/Primitives'
import {message, post, type Client, type Observation} from './application'
import './websites.css'

type Destination = {application:string; launch:string; name:string; service:string; path:string; digest:string}
type Site = {label:string; revision:string; current:Destination; previous?:Destination}
export type Directory = {port?:number; sites:Site[]}
type Action = 'connect'|'switch'|'rollback'|'disconnect'|'retire'
type Review = {ticket:string; plan:{edit:{action:Action; label:string}; port:number; before?:Site; destination?:Destination}}
const titles = {connect:'Connect website',switch:'Switch deployment',rollback:'Roll back',disconnect:'Disconnect website',retire:'Release previous deployment'}
const confirmations = {connect:'Confirm connection',switch:'Confirm switch',rollback:'Confirm rollback',disconnect:'Confirm disconnect',retire:'Confirm release'}
const host=(label:string,port:number)=>label+'.packboat.localhost:'+port
const address=(s:Site,port:number)=>'https://'+host(s.label,port)+s.current.path

export function LocalWebsites({directory,client,items,manage,refresh}:{
  directory:Directory;client:Client;items:Observation[];manage:boolean;refresh:(updated?:Directory)=>void
}) {
  const {port,sites}=directory
  const [edit,editing]=useState<{action:Action;site?:Site}>()
  const [label,setLabel]=useState('')
  const [launch,choose]=useState('')
  const [review,show]=useState<Review>()
  const [busy,working]=useState(false)
  const [error,fail]=useState('')
  const [notice,announce]=useState('')
  if (!port) return sites.length ? <p className="notice">Local HTTPS is disabled. Ask the runner operator to enable it to manage existing websites.</p> : null
  const active=items.filter(o=>!o.target && o.receipt.phase==='Active' && !o.receipt.application.resourceOnly).flatMap(o=>{
    const app=o.receipt.application
    return app.members.flatMap((m,i)=>m.owned && !m.resourceKind && m.launch.appPath &&
      o.states[i]==='Running' && o.ports[i] && o.checks[i]!=='Failed'
      ? [{application:app.id,service:m.service,launch:m.launch.id,name:app.name}] : [])
  })
  const free=active.filter(d=>!sites.some(s=>s.current.application===d.application || s.previous?.application===d.application))
  function cancel() { editing(undefined);show(undefined);fail('') }
  function start(action:Action,site?:Site) {
    cancel(); announce('')
    setLabel(site?.label ?? '')
    choose(action==='rollback'?site!.previous!.launch : action==='switch'||action==='connect'?free[0]?.launch??'':site!.current.launch)
    editing({action,site})
  }
  async function check() {
    if (!edit) return
    const to=edit.action==='rollback'?edit.site?.previous:edit.action==='disconnect'||edit.action==='retire'
      ?edit.site?.current:free.find(o=>o.launch===launch)
    if (!to) { fail('Select a running web deployment.');return }
    working(true);fail('')
    try {
      show(await post<Review>(client,'/websites/review',{action:edit.action,label,revision:edit.site?.revision,
        application:to.application,service:to.service}))
    } catch (e) {fail(message(e))} finally {working(false)}
  }
  async function apply() {
    if (!review) return
    working(true);fail('')
    try {
      const updated=await post<Directory>(client,'/websites',{ticket:review.ticket})
      const {edit:{label,action},destination}=review.plan
      announce(action==='disconnect' ? label+' disconnected. The deployment is still running.' :
        action==='retire' ? 'Previous deployment released. It is still running.' : label+' now points to '+destination!.name+'.')
      cancel();refresh(updated)
    } catch (e) {fail(message(e));show(undefined);refresh()} finally {working(false)}
  }
  return <Panel className="pw-websites">
    <div className="pa-row">
      <div><h2>Local websites</h2><p>HTTPS on this computer only. Other services stay private.</p></div>
      {manage && !edit && !!free.length && <button className="primary" onClick={()=>start('connect')}>Connect website</button>}
    </div>
    {!sites.length && !free.length && <small>Deploy an application with a Local HTTP endpoint to connect a website.</small>}
    {notice && <p role="status">{notice}</p>}
    {edit && <fieldset className="pw-editor" disabled={busy}>
      <legend>{review?'Review website':titles[edit.action]}</legend>
      {review ? <>
        <strong>https://{host(review.plan.edit.label,review.plan.port)}</strong>
        {review.plan.before && <span>Current · {review.plan.before.current.name} / {review.plan.before.current.service}</span>}
        {edit.action!=='retire' && review.plan.destination && <span>Destination · {review.plan.destination.name} / {review.plan.destination.service}</span>}
        {review.plan.before?.previous && edit.action!=='rollback' && <span>Released from rollback · {review.plan.before.previous.name} / {review.plan.before.previous.service}</span>}
        <p>{edit.action==='disconnect'?'The address will stop working. Deployments and data stay in place.':
          edit.action==='retire'?'This releases the rollback destination for removal. Its containers stay running.':
          edit.action==='connect'?'This HTTP service will be available over HTTPS on this computer.':
          'New requests go to the selected deployment. The current deployment stays available for rollback.'}</p>
        {review.plan.destination && <details><summary>Image digest</summary><code>{review.plan.destination.digest}</code></details>}
        <div className="pa-actions">
          <button className="primary" onClick={apply}>{confirmations[edit.action]}</button>
          <button className="secondary" onClick={()=>show(undefined)}>Back</button>
          <button className="pc-text" onClick={cancel}>Cancel</button>
        </div>
      </> : <>
        {edit.action==='connect' ? <label>Subdomain<input className="field" placeholder="my-app" maxLength={63} autoComplete="off"
          value={label} onChange={e=>{setLabel(e.target.value.toLowerCase());fail('')}}/></label> : null}
        <strong>https://{host(label||'my-app',port)}</strong>
        {edit.action==='connect'||edit.action==='switch' ? <label>Web deployment
          <select className="field" value={launch} onChange={e=>choose(e.target.value)}>
            {!free.some(d=>d.launch===launch) && <option value="">Select a deployment</option>}
            {free.map(d=><option key={d.launch} value={d.launch}>{d.name} · {d.service}</option>)}
          </select></label> : <p>{edit.action==='rollback'?'Restore '+edit.site!.previous!.name:
            edit.action==='retire'?'Release '+edit.site!.previous!.name+' from rollback':'Disconnect '+edit.site!.current.name}</p>}
        <div className="pa-actions">
          <button className="primary" disabled={!label||!launch} onClick={check}>Review website</button>
          <button className="secondary" onClick={cancel}>Cancel</button>
        </div>
      </>}
      {error && <p role="alert" className="notice">{error}</p>}
    </fieldset>}
    <div className="pw-sites">{sites.map(s=>{
      const available=active.some(d=>d.launch===s.current.launch)
      return <article aria-label={s.label+' website'} key={s.label}>
        <div className="pa-row"><EntityIcon kind="deployment" size={38}/>
          <StatusBadge tone={available?'success':'warning'}>{available?'Running':'Unavailable'}</StatusBadge></div>
        <div><strong>{s.current.name}</strong><small>{s.current.service} · Local Docker</small></div>
        <a href={address(s,port)} target="_blank" rel="noreferrer">{host(s.label,port)} ↗</a>
        {s.previous && <small>Previous · {s.previous.name}</small>}
        {manage && !edit && <div className="pa-actions">
          {s.previous && <button className="secondary" onClick={()=>start('rollback',s)}>Roll back</button>}
          {!!free.length && <button className="secondary" onClick={()=>start('switch',s)}>Switch deployment</button>}
          {s.previous && <button className="pc-text" onClick={()=>start('retire',s)}>Release previous</button>}
          <button className="pc-text" onClick={()=>start('disconnect',s)}>Disconnect</button>
        </div>}
      </article>
    })}</div>
    <details><summary>About local HTTPS</summary><small>These addresses use a private development certificate. Use the local preview browser or a client configured with the preview certificate authority. No public DNS records are created.</small></details>
  </Panel>
}
