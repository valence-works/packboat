import { useState } from 'react'
import { BootstrapFields } from './Resources'
import { blank, type Observation, type Draft, type Edge } from './application'
import type { DatabaseProvider } from './registryImage'

export function ResourcePicker({consumers, initial, providers, items, services, accept, cancel}:{
  consumers:Draft[]; initial:string; providers:DatabaseProvider[]; items:Observation[]; services:Draft[]
  accept:(row:Draft,edge:Edge)=>void; cancel:()=>void
}) {
  const available = items.filter(o => o.receipt.application.resourceOnly && o.status === 'Running')
    .map(o => o.receipt.application.members[0]).filter(m => providers.some(p => p.id === m.resourceKind))
  const [consumer,select] = useState(initial)
  const [choice,pick] = useState(available[0]?.launch.id ?? providers[0].id)
  const [name,setName] = useState('')
  const [password,setPassword] = useState('')
  const [scope,setScope] = useState('app')
  const [custom,setPrefix] = useState<string>()
  const existing = available.find(m => m.launch.id === choice)
  const definition = providers.find(p => p.id === (existing?.resourceKind ?? choice)) ?? providers[0]
  const prefix = custom ?? definition.prefix
  const service = existing?.service ?? name
  const previous = services.find(d => d.service === service)
  const collision = !!previous && (!existing || previous.launchId !== existing.launch.id)
  function apply() {
    const row:Draft = previous ?? {...blank(''),service, image:definition.name, resourceKind:definition.id,
      launchId:existing?.launch.id,resource:existing ? undefined : {kind:definition.id,password}}
    accept(row,{consumer,provider:row.key,variable:prefix+'HOST',format:'host',port:definition.port,binding:{scope,prefix}})
  }
  return <div className="pc-fields">
    <h3>Add resource</h3>
    <label>Connect service<select className="field" value={consumer} onChange={e => select(e.target.value)}>
      {consumers.map(d => <option key={d.key} value={d.key}>{d.service || 'New service'}</option>)}</select></label>
    <label>Resource<select className="field" value={choice} onChange={e => {pick(e.target.value); setPrefix(undefined)}}>
      <optgroup label="Workspace resources">{available.map(m => <option key={m.launch.id} value={m.launch.id}>{m.service}</option>)}</optgroup>
      <optgroup label="Dedicated to this application">{providers.map(p => <option key={p.id} value={p.id}>New {p.name}</option>)}</optgroup>
    </select></label>
    {!available.length && <small>To share a server across applications, create it in Resources first.</small>}
    {existing ? <small>{definition.name} · Shared server. Other applications keep their own databases and accounts.</small> : <>
      <small>This application owns the server. Removing the application keeps the volume.</small>
      <BootstrapFields {...{name,setName,password,setPassword}}/>
    </>}
    {collision && <p role="alert">This service name is already in the draft.</p>}
    <div className="pc-two"><label>Database name<input className="field" maxLength={24} value={scope} onChange={e => setScope(e.target.value)}/></label>
      <label>Variable prefix<input className="field" maxLength={40} value={prefix} onChange={e => setPrefix(e.target.value)}/></label></div>
    <small>Use lowercase letters, digits and underscores for the database. Packboat adds a unique suffix and creates a user with access only to that database.</small>
    <div className="pc-info">Consumer settings<code>{prefix}HOST · {prefix}DATABASE · {prefix}USER · {prefix}PASSWORD (secret)</code></div>
    <div className="pa-actions"><button type="button" className="primary" onClick={apply}
      disabled={!scope || collision || !service || (!existing && password.length<12)}>Connect resource</button>
      <button type="button" className="secondary" onClick={cancel}>Cancel connection</button></div>
  </div>
}
