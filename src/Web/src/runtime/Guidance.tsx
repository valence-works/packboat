import { blank, imageInput, post, type Client, type Draft, type Edge, type ImageInfo } from './application'
import type { RuntimeSources } from './registryImage'

type Need = { name:string; protocol:string; role:string; features:string[]; host:string; port?:string; prefix?:string; shared?:string }
export type Description = {
  sourceId:string
  image:{ name:string; service:string; registry:string; repository:string; digest:string; httpPort?:number; resource?:string
    need?:Need; offer?:{ protocol:string; port:number } }
  choices?:{service:string;reason?:string}[]
}
type Requirement = { row:Draft; need:Need; description:Description; provider?:Draft; reason?:string; shared?:Draft }
function match(row:Draft, catalog:Description[]) {
  const inspected = row.info?.source, image = inspected ?? row.pin
  return catalog.find(({image:i}) => row.resourceKind ? i.resource === row.resourceKind :
    !i.resource && i.registry === image?.registry && i.repository === image.repository &&
    i.digest === (inspected?.sourceDigest ?? row.pin?.digest))
}

export function requirements(rows:Draft[], edges:Edge[], catalog:Description[]) {
  const results:Requirement[] = []
  const shared = new Map<string,Draft>()
  for (const row of rows) {
    const description = match(row,catalog), need = description?.image.need
    if (!description || !need) continue
    const links = edges.filter(e=>e.consumer===row.key)
    const host = links.find(e=>e.variable===need.host)
    const provider = rows.find(p=>p.key===host?.provider)
    const offer = provider && match(provider,catalog)?.image
    const choice = description.choices?.find(c=>c.service===offer?.service)
    const reason = !host ? undefined : !choice ? 'Provider has no matching description.' : choice.reason ||
      (host.format!=='host' || (host.binding?.prefix ?? null) !== (need.prefix ?? null) || host.port != null && host.port!==offer?.offer?.port ||
        need.port && !links.some(e=>e.provider===host.provider && e.variable===need.port && e.format==='port' && e.port===offer?.offer?.port)
        ? 'Check the host and port inputs.' :
        need.role==='read-write' && provider?.readOnly?.some(g=>g.consumer===row.service) ? 'Read and write access required.' : undefined)
    if (need.shared && provider && !reason && !shared.has(need.shared)) shared.set(need.shared,provider)
    results.push({row,need,description,provider,reason})
  }
  for (const req of results) {
    req.shared = req.need.shared ? shared.get(req.need.shared) : undefined
    if (req.shared && req.provider && req.shared!==req.provider) req.reason='Use '+req.shared.service+' for the shared connection.'
  }
  return results
}

export const pending = (r:Requirement) => !r.provider || !!r.reason
export const needKey = (row:Draft) => 'need-'+row.key
export function Needs({items,choose}:{items:Requirement[];choose:(id:string)=>void}) {
  if (!items.length) return null
  return <section className="pc-needs" aria-label="Connection requirements">
    {items.map(r=><div className="pa-row" key={r.row.key} role="group" aria-label={(r.row.service || r.description.image.name)+' · '+r.need.name}>
      <span><strong>{r.row.service || r.description.image.name}</strong> · {r.need.name}
        <small>{r.reason || (r.provider ? 'Connected to '+(r.provider.requirement ?? r.provider.service) : 'Needs a provider')}</small>
      </span>
      <button className={pending(r)?'secondary':'pc-text'} type="button" onClick={()=>choose(needKey(r.row))}>
        {pending(r)?'Choose provider':'Inspect connection'}</button>
    </div>)}
  </section>
}

export async function inspectChoice(client:Client,sources:RuntimeSources,description:Description,rows:Draft[]) {
  const {image,sourceId} = description
  let service = image.service
  for (let i=2;rows.some(d=>d.service===service || d.requirement===service);i++) service=image.service+'-'+i
  const namespace = sources.sources.find(s=>s.id===sourceId)?.namespace
  const repository = namespace && image.repository.startsWith(namespace+'/') ? image.repository.slice(namespace.length+1) : image.repository
  const row:Draft = {...blank(sourceId),service,image:repository+'@'+image.digest}
  if (image.resource) return {...row,resourceKind:image.resource,requirement:service,image:image.name}
  row.info = await post<ImageInfo>(client,'/inspect',imageInput(row,sources.sources))
  if (match(row,[description])!==description) throw Error('The image does not match its approved description. Refresh the catalog.')
  if (image.httpPort) {row.endpoint='http';row.port=String(image.httpPort);row.check='/'}
  return row
}

export function bindings({row,need}:Requirement,provider:Draft,description:Description,edges:Edge[]) {
  const port = description.image.offer!.port
  const reserved = need.prefix != null ? ['HOST','USER','PASSWORD','DATABASE'].map(k=>need.prefix+k) : [need.host,need.port]
  if (row.variables.some(v=>reserved.includes(v.name)) ||
      edges.some(e=>e.consumer===row.key && (reserved.includes(e.variable) || need.prefix != null && e.binding)))
    throw Error('Remove the conflicting variable or connection first. Your settings were kept.')
  const pair = {consumer:row.key,provider:provider.key,port}
  const result:Edge[] = [{...pair,variable:need.host,format:'host'}]
  if (need.prefix != null) result[0].binding={prefix:need.prefix,scope:'app'}
  if (need.port) result.push({...pair,variable:need.port,format:'port'})
  return result
}

export function ProviderPicker({item,rows,catalog,connect,close,disconnect}:{
  item:Requirement;rows:Draft[];catalog:Description[];connect:(choice:Description,row?:Draft)=>void;close:()=>void;disconnect:()=>void
}) {
  const {need,row,description,shared,provider,reason} = item
  const options = (description.choices ?? []).map(c=>({...c,entry:catalog.find(d=>d.image.service===c.service)!}))
  const existing = rows.flatMap(p=>{
    const option = options.find(o=>o.entry===match(p,catalog))
    return option && !option.reason && (!shared || p===shared) && !p.resourceKind ? [{p,entry:option.entry}] : []
  })
  const additions = options.filter(o=>!o.reason && !shared && !existing.some(e=>e.entry===o.entry))
  return <div className="pc-fields">
    <h3>{need.name}</h3>
    <span>{row.service} · {need.role}{need.shared && <> · <code>{need.shared}</code></>}</span>
    <div className="pc-info">{[need.protocol,...need.features].join(' · ')}
      <code>{need.prefix != null ? ['HOST','USER','PASSWORD','DATABASE'].map(k=>need.prefix+k).join(', ') : need.host+' + '+need.port}</code>
    </div>
    {reason && <p role="alert">{reason}</p>}
    {provider ? <>
      <strong>{provider.requirement ?? provider.service}</strong>
      <small>{provider.resourceKind ? 'Disconnecting removes the unused resource from this draft.' :
        'Disconnect to change providers. The provider stays on the canvas.'}</small>
      <button type="button" className="secondary" onClick={disconnect}>Disconnect</button>
    </> : <>
      {shared && <small>Use the same provider as the other services on this connection.</small>}
      {existing.map(({p,entry})=><button type="button" className="primary" key={p.key}
        onClick={()=>connect(entry,p)}>Use {p.service}</button>)}
      {additions.map(({entry})=><button type="button" className={additions.length===1 && !existing.length?'primary':'secondary'} key={entry.image.service}
        onClick={()=>connect(entry)}>Add {entry.image.name}</button>)}
      {!existing.length && !additions.length && <small>No compatible provider is available in this workspace.</small>}
      {!!additions.length && <small>{need.prefix != null ? 'Choose a server now or when deploying this version.' :
        'Private network only. The provider starts before its consumers.'}</small>}
      {options.some(o=>o.reason) && <details><summary>Why other providers don’t fit</summary>
        {options.filter(o=>o.reason).map(o=><p key={o.service}><strong>{o.entry.image.name}</strong> · {o.reason}</p>)}</details>}
    </>}
    <button type="button" className="pc-text" onClick={close}>Back to service</button>
  </div>
}
