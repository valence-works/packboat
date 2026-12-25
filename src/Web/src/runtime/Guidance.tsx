import { blank, imageInput, post, type Client, type Draft, type Edge, type ImageInfo } from './application'
import type { RuntimeSources } from './registryImage'

export type Need = { name:string; protocol:string; role:string; features:string[]; host:string; port?:string; prefix?:string; shared?:string }
export type Offer = { protocol:string; roles:string[]; features:string[]; port:number }
export type Descriptor = {
  gallery?:import('./Gallery').Listing
  name:string; service:string; registry:string; repository:string; digest:string; httpPort?:number; resource?:string
  needs:Need[]; offers:Offer[]; settings?:import('./ServiceInputs').Setting[]
}
type Choice = {host:string;service:string;port:number;reason?:string}
export type Description = {metadata:import('./ServiceInputs').ServiceMetadata;sourceId:string;image:Descriptor;workspace:boolean;choices:Choice[]}
export type Requirement = {
  row:Draft; need:Need; description:Description; provider?:Draft; reason?:string; port?:number
  shared?:{row:Draft;port:number}
}
export function match(row:Draft, catalog:Description[]) {
  const inspected = row.info?.source, image = inspected ?? row.pin
  return catalog.find(({image:i}) => row.resourceKind ? i.resource === row.resourceKind :
    !i.resource && i.registry === image?.registry && i.repository === image.repository &&
    i.digest === (inspected?.sourceDigest ?? row.pin?.digest))
}

export function mismatch(req:Requirement,entry:Description,offer:Offer,row?:Draft) {
  if (row === req.row) return 'Choose a different service.'
  const choice = req.description.choices.find(c=>c.host===req.need.host && c.service===entry.image.service && c.port===offer.port)
  if (!choice) return 'No verified provider description.'
  if (choice.reason) return choice.reason
  if (req.shared && (req.shared.row!==row || req.shared.port!==offer.port))
    return 'Use '+req.shared.row.service+' on port '+req.shared.port+' for the shared connection.'
}

export function requirements(rows:Draft[], edges:Edge[], catalog:Description[]) {
  const results:Requirement[] = []
  const shared = new Map<string,{row:Draft;port:number}>()
  for (const row of rows) {
    const description = match(row,catalog)
    if (!description) continue
    const links = edges.filter(e=>e.consumer===row.key)
    for (const need of description.image.needs) {
      const host = links.find(e=>e.variable===need.host)
      const provider = rows.find(p=>p.key===host?.provider)
      const req:Requirement = {row,need,description,provider}
      results.push(req)
      if (!host || !provider) continue
      const entry = match(provider,catalog)
      const port = need.port ? links.find(e=>e.provider===provider.key && e.variable===need.port && e.format==='port')?.port :
        host.port ?? entry?.image.offers[0]?.port
      const offer = entry?.image.offers.find(o=>o.port===port)
      if (!entry || !entry.image.offers.length) req.reason='Provider has no matching description.'
      else if (!offer || host.format!=='host' || (host.binding?.prefix ?? null)!==(need.prefix ?? null) ||
        host.port!=null && host.port!==port) req.reason='Check the host and port inputs.'
      else if (need.role==='read-write' && provider.readOnly?.some(g=>g.consumer===row.service)) req.reason='Read and write access required.'
      else {
        req.port=offer.port
        req.reason=mismatch(req,entry,offer,provider)
        if (need.shared && !req.reason && !shared.has(need.shared)) shared.set(need.shared,{row:provider,port:offer.port})
      }
    }
  }
  for (const req of results) {
    req.shared = req.need.shared ? shared.get(req.need.shared) : undefined
    if (req.shared && req.provider && (req.shared.row!==req.provider || req.shared.port!==req.port))
      req.reason='Use '+req.shared.row.service+' for the shared connection.'
  }
  return results
}

export const pending = (r:Requirement) => !r.provider || !!r.reason
export const needKey = (r:Pick<Requirement,'row'|'need'>) => 'need-'+r.row.key+'-'+r.need.host
// Only what still needs a decision. The canvas shows the rest.
export function Needs({items,rows,catalog,choose,connect}:{items:Requirement[];rows:Draft[];catalog:Description[];choose:(id:string)=>void;connect:Connect}) {
  const open=items.filter(pending)
  if (!open.length) return null
  return <section className="pc-needs" aria-label="Connection requirements">
    {open.map(r=>{
      const {existing,additions}=providers(r,rows,catalog)
      const single=!r.provider && !existing.length && additions.length===1 ? additions[0] : undefined
      return <div className="pa-row" key={needKey(r)} role="group" aria-label={(r.row.service || r.description.image.name)+' · '+r.need.name}>
      <span><strong>{r.row.service || r.description.image.name}</strong> needs {r.need.name}
        <small>{r.reason || r.need.protocol}</small>
      </span>
      <span className="pa-actions">
        {single && <button className="primary" type="button" aria-label={'Add '+single.label+' for '+(r.row.service || r.description.image.name)}
          onClick={()=>connect(single.entry,single.offer,r)}>Add {single.label}</button>}
        <button className={single?'pc-text':'secondary'} type="button" onClick={()=>choose(needKey(r))}>Choose provider</button>
      </span>
    </div>})}
  </section>
}

export async function inspectChoice(client:Client,sources:RuntimeSources,description:Description,rows:Draft[],profile=description.image.gallery?.profiles[0]) {
  const {image,sourceId} = description
  let service = image.service
  for (let i=2;rows.some(d=>d.service===service || d.requirement===service);i++) service=image.service.slice(0,43)+'-'+i
  const namespace = sources.sources.find(s=>s.id===sourceId)?.namespace
  const repository = namespace && image.repository.startsWith(namespace+'/') ? image.repository.slice(namespace.length+1) : image.repository
  const row:Draft = {...blank(sourceId),service,image:repository+'@'+image.digest}
  if (image.resource) return {...row,resourceKind:image.resource,requirement:service,image:image.name}
  row.info = await post<ImageInfo>(client,'/inspect',imageInput(row,sources.sources))
  if (match(row,[description])!==description) throw Error('The image does not match its approved description. Refresh the catalog.')
  if (profile) {
    row.variables=Object.entries(profile.values).map(([name,value])=>({name,value,secret:false}))
    for (const setting of image.settings??[]) {
      if (setting.secret && setting.required) row.variables.push({name:setting.name,value:'',secret:true})
    }
    row.restart='unless-stopped'
  }
  if (image.httpPort) {row.endpoint='http';row.port=String(image.httpPort);row.check='/'}
  return row
}

export function createsCycle(consumer:string,provider:string,edges:Edge[]) {
  const seen = new Set<string>()
  function reaches(from:string):boolean {
    if (from===consumer) return true
    if (seen.has(from)) return false
    seen.add(from)
    return edges.some(e=>e.consumer===from && reaches(e.provider))
  }
  return reaches(provider)
}

export function bindings(req:Requirement,provider:Draft,description:Description,offer:Offer,edges:Edge[]) {
  const {row,need} = req
  const reason = mismatch(req,description,offer,provider)
  if (reason) throw Error(reason)
  if (createsCycle(row.key,provider.key,edges)) throw Error('This connection creates a cycle. Choose another service.')
  const reserved = need.prefix != null ? ['HOST','USER','PASSWORD','DATABASE'].map(k=>need.prefix+k) : [need.host,need.port]
  if (row.variables.some(v=>reserved.includes(v.name)) ||
      edges.some(e=>e.consumer===row.key && (reserved.includes(e.variable) || need.prefix != null && e.binding)))
    throw Error('Remove the conflicting variable or connection first. Your settings were kept.')
  const pair = {consumer:row.key,provider:provider.key,port:offer.port}
  const result:Edge[] = [{...pair,variable:need.host,format:'host'}]
  if (need.prefix != null) result[0].binding={prefix:need.prefix,scope:'app'}
  if (need.port) result.push({...pair,variable:need.port,format:'port'})
  return result
}

export type Connect = (entry:Description,offer:Offer,req:Requirement,row?:Draft)=>void
function providers(item:Requirement,rows:Draft[],catalog:Description[]) {
  const options = catalog.flatMap(entry=>entry.image.offers.map(offer=>({entry,offer,
    label:entry.image.name+(entry.image.offers.length>1?' · '+offer.protocol+' '+offer.port:''),
    key:entry.image.service+'-'+offer.port,reason:mismatch(item,entry,offer)})))
  const existing = rows.flatMap(p=>options.filter(o=>o.entry===match(p,catalog) &&
    !mismatch(item,o.entry,o.offer,p)).map(o=>({...o,p})))
  return {options,existing,additions:options.filter(o=>!o.reason && !existing.some(e=>e.key===o.key))}
}
export function ProviderPicker({item,rows,catalog,connect,close,disconnect}:{
  item:Requirement;rows:Draft[];catalog:Description[];connect:Connect;close:()=>void;disconnect:()=>void
}) {
  const {need,row,shared,provider,reason} = item
  const {options,existing,additions} = providers(item,rows,catalog)
  return <div className="pc-fields">
    <h3>{need.name}</h3>
    <span>{row.service} · {need.role}{need.shared && <> · <code>{need.shared}</code></>}</span>
    <div className="pc-info">{[need.protocol,...need.features].join(' · ')}
      <code>{need.prefix != null ? ['HOST','USER','PASSWORD','DATABASE'].map(k=>need.prefix+k).join(', ') : need.host+' + '+need.port}</code>
    </div>
    {reason && <p role="alert">{reason}</p>}
    {provider ? <>
      <strong>{provider.requirement ?? provider.service} · {item.port ?? 'check port'}</strong>
      <small>{provider.resourceKind ? 'Disconnecting removes the unused resource from this draft.' :
        'Disconnect to change providers. The provider stays on the canvas.'}</small>
      <button type="button" className="secondary" onClick={disconnect}>Disconnect</button>
    </> : <>
      {shared && <small>Use the same provider as the other services on this connection.</small>}
      {existing.map(({p,entry,offer,key})=><button type="button" className="primary" key={p.key+key}
        onClick={()=>connect(entry,offer,item,p)}>Use {p.service}{entry.image.offers.length>1?' · '+offer.port:''}</button>)}
      {additions.map(({entry,offer,key,label})=><button type="button" className={additions.length===1 && !existing.length?'primary':'secondary'} key={key}
        onClick={()=>connect(entry,offer,item)}>Add {label}</button>)}
      {!existing.length && !additions.length && <small>No compatible provider is available in this workspace.</small>}
      {!!additions.length && <small>{need.prefix != null ? 'Choose a server now or when deploying this version.' :
        'Private network only. The provider starts before its consumers.'}</small>}
      {options.some(o=>o.reason && !existing.some(e=>e.key===o.key)) && <details><summary>Why other providers don’t fit</summary>
        {options.filter(o=>o.reason && !existing.some(e=>e.key===o.key)).map(o=><p key={o.key}><strong>{o.label}</strong> · {o.reason}</p>)}</details>}
    </>}
    <button type="button" className="pc-text" onClick={close}>Back to service</button>
  </div>
}
