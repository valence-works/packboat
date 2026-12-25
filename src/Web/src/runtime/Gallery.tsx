import { useState } from 'react'
import { EntityIcon, Panel } from '../design/Primitives'
import { bindings, inspectChoice, match, mismatch, requirements, type Description } from './Guidance'
import type { Client, Draft, Edge } from './application'
import type { RuntimeSources } from './registryImage'
import { ServiceInputs } from './ServiceInputs'
import './gallery.css'

export type Profile = { name:string; values:Record<string,string>; include?:string[] }
export type Listing = { version:string; summary:string; profiles:Profile[]; passwordInputs?:Record<string,string> }

// Expand the selected profile into the same ordinary drafts and validated connections as manual edits.
// Never pick an arbitrary provider from the workspace. A starter names its own members explicitly.
export async function expandProfile(client:Client,sources:RuntimeSources,rows:Draft[],entry:Description,profile?:Profile) {
  const members:Draft[]=[]
  const edges:Edge[]=[]
  const catalog=sources.composer ?? []
  for (const id of [entry.image.service,...(profile?.include??[])]) {
    const next=catalog.find(c=>c.image.service===id)
    if (!next) throw Error('A service in this profile is unavailable. Check your registry access or choose another profile.')
    members.push(await inspectChoice(client,sources,next,[...rows,...members],next===entry?profile:undefined))
  }
  if (members.length>1) {
    for (const req of requirements(members,[],catalog)) {
      const options=members.flatMap(row=>{
        const provider=match(row,catalog)!
        return provider.image.offers.filter(o=>!mismatch(req,provider,o,row)).map(offer=>({row,provider,offer}))
      })
      if (options.length!==1) throw Error('Choose a single compatible provider for '+req.need.name+' in this profile.')
      const {row,provider,offer}=options[0]
      edges.push(...bindings(req,row,provider,offer,edges))
    }
    const invalid=requirements(members,edges,catalog).find(r=>r.reason)
    if (invalid) throw Error(invalid.reason)
  }
  return {members,edges}
}

export function Gallery({catalog,busy,error,empty,close,add,resource,deployable=true,describable=true}:{
  deployable?:boolean; describable?:boolean
  catalog:Description[]; busy:boolean; error:string; empty:boolean; close:()=>void
  add:(d:Description,p?:Profile,quick?:boolean)=>void; resource?:(kind:string)=>void
}) {
  const [query,filter]=useState('')
  const [chosen,select]=useState('')
  const [index,profile]=useState(0)
  const visible=catalog.filter(({image:d})=>[d.name,d.service,d.gallery?.summary,...d.needs.map(n=>n.protocol),
    ...d.offers.map(o=>o.protocol)].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const entry=visible.find(e=>e.image.service===chosen) ?? visible[0]
  const image=entry?.image
  const listing=image?.gallery
  const selected=listing?.profiles[index] ?? listing?.profiles[0]
  const included=selected?.include?.map(id=>catalog.find(d=>d.image.service===id)?.image.name)
  const unavailable=included?.some(n=>!n)
  return <fieldset className="pg-gallery" aria-label="Service gallery" disabled={busy}>
    <div className="pa-row">
      <h2>Service gallery</h2>
      <input className="field" type="search" aria-label="Find a service" placeholder="Find a service or protocol"
        value={query} onChange={e=>{filter(e.target.value);profile(0)}}/>
      <button className="secondary" type="button" onClick={close}>{empty?'Open blank canvas':'Back to design'}</button>
    </div>
    <div className="pg-layout">
      <section className="pg-choices" aria-label="Available services">
        {visible.map(({image:d,workspace})=><button type="button" key={d.service} aria-pressed={image===d}
          onClick={()=>{select(d.service);profile(0)}}>
          <EntityIcon kind={d.resource?'database':d.needs.length ? d.httpPort?'deployment':'runner' : d.offers.some(o=>o.roles.includes('publish'))?'feed':'storage'} size={38}/>
          <strong>{d.name}</strong>
          <small>{d.gallery?.version ?? (workspace?'Workspace':'Operator')} · {d.offers[0]?.protocol ?? 'Worker'}</small>
        </button>)}
        {!visible.length && <p role="status">{catalog.length?'No matching services. Try a protocol or a different name.':
          describable?'No services available. Open the canvas to describe an authorized image in the image catalog.':
          'No services available. This installation has no image catalog. Add an image on the canvas instead.'}</p>}
      </section>
      {image && <Panel className="pc-fields pg-detail">
        <h2>{image.name}</h2>
        <p>{listing?.summary ?? (image.needs.length?'Connect this service to the providers it requires.':'Add this service to your application.')}</p>
        {listing && listing.profiles.length>1 && <label>Launch profile
          <select className="field" value={index} onChange={e=>profile(Number(e.target.value))}>
            {listing.profiles.map((p,i)=><option value={i} key={p.name}>{p.name}</option>)}
          </select>
        </label>}
        {selected && listing?.profiles.length===1 && <strong>{selected.name}</strong>}
        {included?.length ? <div className="pg-includes"><strong>Included services</strong>
          {included.map((n,i)=><span key={i}>{n ?? 'Unavailable service'}</span>)}</div> :
          image.needs.length>0 && <div>Needs {image.needs.map(n=>n.name).join(', ')}</div>}
        {unavailable && <p role="alert">Check registry access or select a different profile.</p>}
        <div className="pa-actions">
          {deployable && empty && image.resource && resource && <button type="button" className="primary" onClick={()=>resource(image.resource!)}>Deploy service</button>}
          {deployable && empty && !image.resource && !image.needs.length && !included?.length &&
            <button type="button" className="primary" onClick={()=>add(entry,selected,true)}>Deploy service</button>}
          <button type="button" className={deployable && empty && !image.needs.length?'secondary':'primary'} disabled={unavailable}
            onClick={()=>add(entry,selected)}>Add to design</button>
        </div>
        {busy && <span role="status">Checking images…</span>}
        {error && <p role="alert" className="notice">{error}</p>}
        <details><summary>Image and interfaces</summary>
          <code>{image.registry}/{image.repository}@{image.digest}</code>
          <ServiceInputs metadata={entry.metadata}/>
          {selected && Object.entries(selected.values).map(([k,v])=><code key={k}>{k} = {v}</code>)}
        </details>
      </Panel>}
    </div>
  </fieldset>
}

// Only new, blank, explicitly declared operator inputs can receive a generated password.
// Never copy an existing value or a secret grant, even when replacing a provider.
export function PasswordSetup({rows,edges,catalog,update}:{
  rows:Draft[];edges:Edge[];catalog:Description[];update:(rows:Draft[])=>void
}) {
  const mapped=(row:Draft,key:string)=>{
    const d=match(row,catalog)
    const input=d && !d.workspace && d.image.gallery?.passwordInputs?.[key]
    return input && row.variables.find(v=>v.name===input && v.secret)
  }
  const groups=new Map<object,{provider:string; names:string[]; inputs:object[]; complete:boolean}>()
  for (const req of requirements(rows,edges,catalog)) {
    if (req.reason || !req.provider || !req.port) continue
    const server=mapped(req.provider,String(req.port))
    const client=mapped(req.row,req.need.host)
    if (!server || !client) continue
    const g=groups.get(server) ?? {provider:req.provider.service,names:[] as string[],inputs:[server],complete:!server.grant && !server.value}
    g.names.push(req.row.service)
    g.inputs.push(client)
    g.complete &&= !client.value && !client.grant
    groups.set(server,g)
  }
  const blank=[...groups.values()].filter(g=>g.complete)
  if (!blank.length) return null
  function generate() {
    const values=new Map<object,string>()
    for (const group of blank) {
      const password=crypto.randomUUID().replaceAll('-','')
      for (const v of group.inputs) values.set(v,password)
    }
    update(rows.map(row=>({...row,variables:row.variables.map(v=>values.has(v)?{...v,value:values.get(v)!}:v)})))
  }
  return <section className="pg-includes">
    <strong>New connection passwords</strong>
    {blank.map(g=><span key={g.provider}>{g.provider} → {g.names.join(', ')}</span>)}
    <small>Generate one password per connection for the services listed. Existing entries stay unchanged.</small>
    <button className="secondary" type="button" onClick={generate}>Generate connection passwords</button>
  </section>
}
