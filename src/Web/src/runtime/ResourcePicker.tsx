import { useState } from 'react'
import { BootstrapFields } from './Resources'
import { AllocationPicker } from './DatabaseAccess'
import type { SavedDefinition } from './definitions'
import { blank, type Observation, type Draft, type Edge } from './application'
import type { DatabaseProvider } from './registryImage'

export function ResourcePicker({consumers, initial, providers, items, services, accept, cancel, allowDeferred, designOnly, refuse}:{
  /** Why this service can't use that kind of database. */
  refuse:(consumer:string,kind:string)=>string | undefined
  designOnly?:boolean; allowDeferred:boolean; consumers:Draft[]; initial:string; providers:DatabaseProvider[]; items:Observation[]; services:Draft[]
  accept:(row:Draft,edge:Edge)=>void; cancel:()=>void
}) {
  const available = items.filter(o => o.receipt.application.resourceOnly && o.status === 'Running')
    .map(o => o.receipt.application.members[0]).filter(m => providers.some(p => p.id === m.resourceKind))
  const [consumer,select] = useState(initial)
  const usable = (kind?:string | null) => !refuse(initial,kind ?? '')
  const [choice,pick] = useState(() => {
    const first = (providers.find(p => usable(p.id)) ?? providers[0]).id
    return designOnly ? 'later-'+first : available.find(m => usable(m.resourceKind))?.launch.id ?? first
  })
  const deferred = choice.startsWith('later-')
  const [requirement,setRequirement] = useState(() => {
    let candidate = 'store'
    for (let i=2; services.some(d=>d.service === candidate || d.requirement === candidate); i++) candidate='store-'+i
    return candidate
  })
  const [name,setName] = useState('')
  const [password,setPassword] = useState('')
  const [scope,setScope] = useState('app')
  const [custom,setPrefix] = useState<string>()
  const existing = available.find(m => m.launch.id === choice)
  const definition = providers.find(p => p.id === (existing?.resourceKind ?? (deferred ? choice.slice(6) : choice))) ?? providers[0]
  const refused = refuse(consumer,definition.id)
  const prefix = custom ?? definition.prefix
  const service = deferred ? requirement : existing?.service ?? name
  const previous = services.find(d => d.service === service)
  const collision = !!previous && (!existing || previous.launchId !== existing.launch.id)
  function apply() {
    const row:Draft = previous ?? {...blank(''),service, image:definition.name, resourceKind:definition.id,
      requirement:allowDeferred ? requirement : undefined,launchId:existing?.launch.id,resource:existing || deferred ? undefined : {kind:definition.id,password}}
    accept(row,{consumer,provider:row.key,variable:prefix+'HOST',format:'host',port:definition.port,binding:{scope,prefix}})
  }
  return <div className="pc-fields">
    <h3>Add resource</h3>
    <label>Connect service<select className="field" value={consumer} onChange={e => select(e.target.value)}>
      {consumers.map(d => <option key={d.key} value={d.key}>{d.service || 'New service'}</option>)}</select></label>
    <label>Resource<select className="field" value={choice} onChange={e => {pick(e.target.value); setPrefix(undefined)}}>
      {allowDeferred && <optgroup label="Choose the server at deployment">{providers.map(p=>
        <option key={p.id} value={'later-'+p.id}>{p.name} · choose later</option>)}</optgroup>}
      {!designOnly && <><optgroup label="Shared servers">{available.map(m => <option key={m.launch.id} value={m.launch.id}>{m.service}</option>)}</optgroup>
      <optgroup label="Dedicated to this application">{providers.map(p => <option key={p.id} value={p.id}>New {p.name}</option>)}</optgroup></>}
    </select></label>
    {refused && <p role="alert" className="notice">{refused}</p>}
    {!designOnly && !available.length && <small>To share a server across applications, create it under Databases first.</small>}
    {deferred ? <>
      <label>Requirement name<input className="field" value={requirement} maxLength={48} onChange={e=>setRequirement(e.target.value)}/></label>
      <small>Save this requirement now. Choose a shared or dedicated server when you deploy.</small>
    </> : existing ? <small>{definition.name} · Shared server. Other applications keep their own databases and accounts.</small> : <>
      <small>This application owns the server. Removing the application keeps the volume.</small>
      <BootstrapFields {...{name,setName,password,setPassword}}/>
    </>}
    {collision && <p role="alert">This service name is already in the draft.</p>}
    <div className="pc-two"><label>Database name<input className="field" maxLength={24} value={scope} onChange={e => setScope(e.target.value)}/></label>
      <label>Variable prefix<input className="field" maxLength={40} value={prefix} onChange={e => setPrefix(e.target.value)}/></label></div>
    <small>Use lowercase letters, digits and underscores for the database. Packboat adds a unique suffix and creates a user with access only to that database.</small>
    <div className="pc-info">Consumer settings<code>{prefix}HOST · {prefix}DATABASE · {prefix}USER · {prefix}PASSWORD (secret)</code></div>
    <div className="pa-actions"><button type="button" className="primary" onClick={apply}
      disabled={!!refused || !scope || collision || !service || (!existing && !deferred && password.length<12)}>Connect resource</button>
      <button type="button" className="secondary" onClick={cancel}>Cancel connection</button></div>
  </div>
}

export function AssignResource({row,items,change,root,saved,environmentId}:{
  environmentId?:string;
  root:string; saved?:SavedDefinition
  row:Draft; items:Observation[]; change:(patch:Partial<Draft>)=>void
}) {
  const available = items.filter(o => o.receipt.application.resourceOnly && o.status === 'Running')
    .map(o => o.receipt.application.members[0]).filter(m => m.resourceKind === row.resourceKind)
  return <>
    <h3>{row.requirement} · {row.image}</h3>
    <label>Database server<select className="field" value={row.launchId ?? (row.resource ? 'dedicated' : '')} onChange={e=>{
      const existing = available.find(m => m.launch.id === e.target.value)
      change({service:existing?.service ?? '',launchId:existing?.launch.id,readOnly:undefined,
        resource:existing ? undefined : {kind:row.resourceKind!,password:''}})
    }}>
      <option value="" disabled>Choose for this deployment</option>
      {available.map(m => <option key={m.launch.id} value={m.launch.id}>{m.service}</option>)}
      <option value="dedicated">New dedicated server</option>
    </select></label>
    {row.resource && <BootstrapFields name={row.service} setName={service=>change({service})}
      password={row.resource.password} setPassword={password=>change({resource:{kind:row.resourceKind!,password}})}/>}
    {row.launchId && saved ? <AllocationPicker key={environmentId} {...{row,change,root,saved,environmentId}}/> :
      <small>Each consumer gets a private database by default.{!saved && ' Save a version to use a read-only grant.'}</small>}
  </>
}
