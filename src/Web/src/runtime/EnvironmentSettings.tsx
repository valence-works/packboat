import { useEffect, useState } from 'react'
import { request } from '../api'
import { Panel, StatusBadge } from '../design/Primitives'
import { post, message, type Client, type DockerEnvironment } from './application'

type Slot = { application:string; service:string; variable:string }
type Field = { slot:Slot; applicationName:string; default:string; supported:boolean; allocation?:string; role?:string }
type Choice = { slot:Slot; mode:string; pin?:number; override?:string }
type Source = { name:string; values:string[]; choices:Choice[] }
type Outcome = { operation:string; status:string; message:string; forwardOnly?:boolean }
type Snapshot = { connection?:{server:string;name:string;aliases:string[]}; catalog:{revision:number; sources:Source[]; suggested?:string}; fields:Field[]; outcome?:Outcome }
type Impact = { slot:Slot; applicationName:string; before:string; after:string; mode:string; version?:number; digest:string }
type Review = { ticket?:string; version:number; impact:Impact[]; suggested?:string }
type Props = { server?:string; client:Client; environments:DockerEnvironment[]; change:(id:string)=>void; close:()=>void }
const key = (s:Slot) => [s.application,s.service,s.variable].join('/')
const title = (f:Field|Impact) => f.applicationName+' / '+f.slot.service+' · '+f.slot.variable
const find = (source:Source,slot:Slot) => source.choices.find(c=>key(c.slot)===key(slot))
const effective = (source:Source,choice:Choice) => choice.override ?? source.values[(choice.pin ?? source.values.length)-1]
const label = (mode:string, version?:number) => mode==='Saved'?'Saved value':mode+(version?' · v'+version:'')

export function EnvironmentSettings({client,environments,change,close,server}:Props) {
  const {root,environmentId} = client
  const environment = environments.find(e=>e.id===environmentId)!
  const [snapshot,setSnapshot] = useState<Snapshot>()
  const [error,setError] = useState('')
  const [refresh,load] = useState(0)
  const [selected,select] = useState<string>()
  const [busy,working] = useState(false)
  const [editing,markEditing] = useState(false)
  const [pending,setPending] = useState<Outcome>()
  useEffect(()=>{
    const controller = new AbortController()
    let timer:ReturnType<typeof setTimeout>
    async function read() {
      try {
        const data = await request<Snapshot>(root+'/applications/settings?environmentId='+environmentId+(server?'&server='+server:''),{signal:controller.signal})
        if (controller.signal.aborted) return
        setSnapshot(data)
        setPending(undefined)
        setError('')
        if (data.outcome?.status==='Applying') timer=setTimeout(read,700)
      } catch (reason) { if (!controller.signal.aborted) setError(message(reason)) }
    }
    void read()
    return ()=>{ controller.abort(); clearTimeout(timer) }
  },[root,environmentId,refresh,server])
  function reload() { markEditing(false); setError(''); setSnapshot(undefined); load(x=>x+1) }
  async function send(path:string,body:unknown,name?:string) {
    working(true)
    try {
      const result = await post<Outcome>(client,path,body)
      setPending(result)
      select(name)
      reload()
    } finally {working(false)}
  }
  const outcome = pending ?? snapshot?.outcome
  const sources = snapshot?.catalog.sources ?? []
  const current = sources.find(s=>s.name===(selected ?? snapshot?.catalog.suggested ?? sources[0]?.name))
  const blocked = busy || outcome?.status==='Applying' || outcome?.status==='Recovery'
  return <div className="pc-fields" onChange={()=>markEditing(true)}>
    {server ? <div className="pa-actions"><button className="secondary" disabled={busy} onClick={close}>← Resources</button>
      <strong>{environment.name}</strong></div> : <div className="pc-two">
      <label>Environment<select className="field" disabled={busy} value={environmentId} onChange={e=>change(e.target.value)}>
        {environments.map(e=><option key={e.id} value={e.id}>{e.name}</option>)}
      </select></label>
      {snapshot && !blocked && <label>Shared setting<select className="field" value={current?.name ?? ''} onChange={e=>select(e.target.value)}>
        {sources.map(s=><option key={s.name} value={s.name}>{s.name} · v{s.values.length}{snapshot.catalog.suggested===s.name?' · Suggested':''}</option>)}
        <option value="">New setting</option>
      </select></label>}
    </div>}
    {error && <div role="alert" className="notice">{error} <button className="secondary" onClick={reload}>Refresh</button></div>}
    {!snapshot && !outcome && !error && <p role="status">Loading settings…</p>}
    {outcome && (!editing || blocked) && <div role="status" className={['Recovery','Restored'].includes(outcome.status)?'notice':'pa-review'}>
      <strong>{environment.name} · {outcome.status}</strong> {outcome.message}{' '}
      {outcome.status==='Recovery' && <button className="secondary" disabled={busy} onClick={()=>
        send('/settings/recover',{operation:outcome.operation},selected).catch(reason=>setError(message(reason)))}>{outcome.forwardOnly?'Finish cleanup':'Recover services'}</button>}
    </div>}
    {snapshot && (!blocked || busy && outcome?.status!=='Recovery') && <Editor key={current?.name ?? ''} snapshot={snapshot}
      current={current} environment={environment.name} client={client} close={close} refresh={reload}
      apply={(ticket,name)=>send('/settings/apply',{ticket},name)}/>}
  </div>
}

function Editor({snapshot,current,environment,client,close,refresh,apply}:{
  snapshot:Snapshot; current?:Source; environment:string; client:Client; close:()=>void; refresh:()=>void
  apply:(ticket:string,name:string)=>Promise<void>
}) {
  const {catalog,fields,connection} = snapshot
  const [name,setName] = useState(connection?'HOST':current?.name ?? '')
  const [value,setValue] = useState(current?.values.at(-1) ?? connection?.name ?? '')
  const [suggested,suggest] = useState(!!current && current.name===catalog.suggested)
  const [choices,setChoices] = useState<Record<string,Choice>>({})
  const [review,setReview] = useState<Review>()
  const [busy,working] = useState(false)
  const [error,setError] = useState('')
  const input = (slot:Slot,mode:string,extra:Partial<Choice>={}) =>
    { setError(''); setChoices(old=>({...old,[key(slot)]:{slot,mode,...extra}})) }
  async function act() {
    working(true)
    setError('')
    try {
      if (review?.ticket) await apply(review.ticket,name)
      else setReview(await post<Review>(client,'/settings/review',{
        revision:catalog.revision,name,value,suggested,choices:Object.values(choices),server:connection?.server
      }))
    } catch (reason) { setError(message(reason)); setReview(undefined) }
    finally {working(false)}
  }
  const allocation = (slot:Slot) => {
    const field = fields.find(f=>key(f.slot)===key(slot))
    return field?.allocation && <details><summary>{field.role} · Database</summary><span>Allocation ID</span><code>{field.allocation}</code></details>
  }
  if (review) {
    const changed = review.impact.filter(i=>i.before!==i.after)
    const unchanged = review.impact.filter(i=>i.before===i.after)
    const count = new Set(changed.map(i=>i.slot.application+'/'+i.slot.service)).size
    return <Panel className="pc-review" title={'Review '+(connection?.name ?? name)+' · v'+review.version} eyebrow={environment}>
      {connection ? <p>Endpoint <strong>{value}</strong> · Same server, volume, databases and accounts. No data will move.</p> :
        <p>Shared value <strong>{value}</strong> · Suggested setting <strong>{review.suggested ?? 'None'}</strong></p>}
      {!review.ticket ? <p role="status">No changes to apply.</p> : count ?
        <p>Replace {count} {count===1?'service':'services'} using the same images. Expect a brief interruption and new local ports.
          If readiness fails, Packboat will try to restore the previous containers.</p> :
        <p>Save the selection without replacing any containers.</p>}
      {[changed,unchanged].map((rows,index)=>rows.length>0 && <div className="pc-fields" key={index}>
        <h3>{index?'Unchanged':'Update'}</h3>
        {rows.map(i=><div className="pa-review pa-facts" key={key(i.slot)}>
          <strong>{title(i)}</strong><span>{i.before}{!index && <> → <strong>{i.after}</strong></>}</span>
          <small>{connection && i.mode==='Saved'?'Original endpoint':label(i.mode,i.version)}</small>
          {connection && allocation(i.slot)}
          {!index && <details><summary>Image digest</summary><code>{i.digest}</code></details>}
        </div>)}
      </div>)}
      <div className="pa-actions">
        {review.ticket && <button className="primary" disabled={busy} onClick={act}>{count?'Apply to affected services':'Save selection'}</button>}
        <button className="secondary" disabled={busy} onClick={()=>setReview(undefined)}>Back to editing</button>
        <button className="secondary" disabled={busy} onClick={close}>Cancel</button>
      </div>
    </Panel>
  }
  return <Panel title={connection?.name ?? (current?'Edit '+name+' · v'+current.values.length:'New shared setting')} className="pa-detail">
    {connection ? <>
      <p>Choose a verified name for this server in {environment}. Changes apply to services set to Follow.
        Databases and permissions stay the same.</p>
      <label>Shared endpoint<select className="field" value={value} onChange={e=>setValue(e.target.value)}>
        {connection.aliases.map(alias=><option key={alias}>{alias}</option>)}
      </select></label>
    </> : <><p>Choose which service inputs follow this setting in {environment}. Saved versions stay unchanged. Use ordinary values only.</p>
    <div className="pc-two">
      <label>Setting name<input className="field" value={name} disabled={!!current} placeholder="LOG_LEVEL" onChange={e=>setName(e.target.value)}/></label>
      <label>Shared value<input className="field" value={value} maxLength={2048} onChange={e=>setValue(e.target.value)}/></label>
    </div>
    <label className="pa-check"><input type="checkbox" checked={suggested} onChange={e=>suggest(e.target.checked)}/>Suggest this setting first. Existing selections stay in place.</label></>}
    <h3>Service inputs</h3>
    {!fields.length && <p>{connection?'Connect a saved application to this resource first.':'No ordinary settings on deployed services in this environment.'}</p>}
    {fields.map(f=>{
      const slot = f.slot
      const source = catalog.sources.find(s=>find(s,slot))
      const before = source && find(source,slot)
      const active = source && before ? effective(source,before) : f.default
      const choice = choices[key(slot)] ?? before
      const mode = choice?.mode ?? 'Saved'
      return <div key={key(slot)} className="pc-two pa-review">
        <div className="pa-facts"><strong>{title(f)}</strong><span>Current value · {active || '(empty)'}</span>
          <small>{before && source ? (connection?.name ?? source.name)+' · '+label(before.mode,before.mode==='Follow'?source.values.length:before.pin) : connection?'Original endpoint':'Saved value'}</small>
          {connection && allocation(slot)}
        </div>
        {!f.supported ? <small>Requires a running, stateless HTTP service with readiness and no dependents.</small> :
          source && source!==current ? <small>Managed by {source.name}. Select that setting to change this input.</small> :
          <div className="pc-fields">
            <label>Source for {slot.service} · {slot.variable}<select className="field" value={mode} onChange={e=>{
              const m=e.target.value
              input(slot,m,m==='Override'?{override:active}:m==='Pin'?{pin:current!.values.length}:{})
            }}>
              <option value="Saved">{connection?'Original endpoint':'Saved value'}</option><option value="Follow">Follow</option>
              {current && <option value="Pin">Pin</option>}<option value="Override">Override</option>
            </select></label>
            {mode==='Pin' && current && <label>Pin revision<select className="field" value={choice?.pin}
              onChange={e=>input(slot,'Pin',{pin:Number(e.target.value)})}>
              {current.values.map((v,i)=><option key={i} value={i+1}>v{i+1} · {v}</option>)}
            </select></label>}
            {mode==='Override' && <label>Override for {slot.service} · {slot.variable}{connection ?
              <select className="field" value={choice?.override} onChange={e=>input(slot,'Override',{override:e.target.value})}>
                {connection.aliases.map(alias=><option key={alias}>{alias}</option>)}
              </select> : <input className="field" value={choice?.override ?? ''}
              onChange={e=>input(slot,'Override',{override:e.target.value})}/>}</label>}
            {(mode==='Pin'||mode==='Override') && <div className="pa-actions"><button className="secondary" onClick={()=>input(slot,'Follow')}>Reset</button><small>Follow the shared value</small></div>}
          </div>}
      </div>
    })}
    {error && <div className="notice" role="alert">{error} <button className="secondary" onClick={refresh}>Refresh</button></div>}
    <div className="pa-actions">
      <button className="primary" disabled={busy||!!connection&&!fields.length||!name||!value.trim()||(!current && catalog.sources.some(s=>s.name===name))} onClick={act}>Review change</button>
      <button className="secondary" disabled={busy} onClick={close}>Cancel</button>
      {current && <StatusBadge>Approved v{current.values.length}</StatusBadge>}
    </div>
  </Panel>
}
