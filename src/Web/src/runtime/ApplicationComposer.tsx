import { useEffect, useState } from 'react'
import { request } from '../api'
import { EntityIcon, Panel } from '../design/Primitives'
import type { ContainerService, RuntimeSources } from './registryImage'
import { address, blank, compositionSize, connections, imageInput, message, post, type Application, type Client, type Draft,
  type DatabaseGrant, type Edge, type Observation, type Member, type SecretOption, type Receipt, type Review, type Target } from './application'
import { assignments, describe, restore, valuesRoute, versionPath, type SavedDefinition } from './definitions'
import { readWorkspaceLocation, workspaceHref } from '../workspace/navigation'
import { AssignResource, ResourcePicker } from './ResourcePicker'
import { ServiceEditor } from './ServiceEditor'
import { ImageCatalog, Shelf, type Catalog } from './ImageCatalog'
import { bindings, createsCycle, inspectChoice, match, mismatch, needKey, Needs, pending, ProviderPicker, requirements,
  type Description, type Offer, type Requirement } from './Guidance'
import { Gallery, PasswordSetup, expandProfile, type Profile } from './Gallery'
import { ServiceGraph } from './ServiceGraph'

export const accessLabel = (grant:DatabaseGrant) => grant.access === 'read' ? 'Read only' : 'Read and write'

function ClusterDatabase({row,choices,requirement,change}:{row:Draft;choices?:DatabaseGrant[];requirement?:Requirement;change:(patch:Partial<Draft>)=>void}) {
  const available = choices?.filter(g=>g.requirement === row.requirement)
  const grant = available?.find(g=>g.id === row.launchId)
  return <>
    <h3>{row.requirement} · {row.image}</h3>
    {requirement && <small>{requirement.row.service} needs {requirement.need.protocol} · {requirement.need.role}</small>}
    <label>Database access<select className="field" disabled={!available?.length} value={grant?.id ?? ''}
      onChange={e=>change({launchId:e.target.value || undefined})}>
      <option value="">{available ? 'Choose an existing database' : 'Checking access…'}</option>
      {available?.map(g=><option key={g.id} value={g.id}>{g.host} · {accessLabel(g)} · {g.allocation.slice(0,8)}</option>)}
    </select></label>
    {available?.length === 0 && <p role="status">No compatible grant. Ask the namespace operator for access to {row.requirement} for this saved version.</p>}
    {grant && <small>{grant.consumer} → {grant.host} · {accessLabel(grant)}</small>}
    <small>The namespace operator manages credentials and data. Removing the application keeps the database.</small>
  </>
}

export function MemberFacts({member}: {member:Member}) {
  const {source,containerPort,appPath} = member.launch
  const settings = source.container, volume = settings?.volume
  return <div className="pa-facts">
    <strong>{member.service} · {member.owned ? 'Owned' : 'Shared'}</strong>
    <code>{source.image}{source.reference.startsWith('sha256:') ? '@' : ':'}{source.reference}</code>
    <span>{source.platform} · {member.networkName ? 'Workload '+member.networkName+(containerPort ? ' · Internal port '+containerPort : '') :
      containerPort ? (appPath ? 'Local HTTP' : 'Local TCP') + ' → ' + containerPort + (appPath ?? '') : 'Private network'}</span>
    {member.databaseGrant && <span>Database · {member.databaseGrant.requirement} → {member.databaseGrant.host} · {accessLabel(member.databaseGrant)}
      <br/>Allocation · {member.databaseGrant.allocation.slice(0,8)} · Retained on removal</span>}
    {member.readinessPath && <span>Readiness · GET {member.readinessPath}</span>}
    {volume && <span>Volume {volume.name} at <code>{volume.mountPath}</code>{member.create && ' · ' + volume.state + ' at review'}</span>}
    {settings?.variables && <span>Variables · {settings.variables}</span>}
    {settings?.secrets && <span>Secrets · {settings.secrets} (hidden)</span>}
    {member.descriptor && <details><summary>{member.descriptor.origin} · {member.descriptor.name}</summary>
      <code>{member.descriptor.digest}</code></details>}
    <details><summary>Image digest and runtime</summary><code>{source.digest}</code>
      <p>Restart · {settings?.restart} · User · {settings?.user || 'Image default'}</p></details>
  </div>
}

export function ReviewPlan({app, target, readiness, settings}: {app: Application; target:string; readiness?:Review['readiness']; settings?:Review['settings']}) {
  const cluster = !!app.members[0]?.networkName
  const retained = app.members.flatMap(m=>m.databaseGrant ? [m.databaseGrant.host] : [])
  return <div className="pc-fields">
    <h2>Review {app.name}</h2>
    <p>{target} · {app.definition && <>Version {app.definition.version} · </>}{compositionSize(app.members)} in startup order. Existing containers stay running.</p>
    {readiness && <section aria-label="Deployment readiness" className="pc-readiness">
      <h3>Deployment readiness</h3>
      <ul>
        <li>Namespace connected and runner permissions checked</li>
        <li>Default deny ingress policy present · Private ports follow the diagram</li>
        <li>{readiness.images.length} images verified for {readiness.platform} · Pull access is tested at startup</li>
        {!!retained.length && <li>Database grants and Service assignments checked</li>}
      </ul>
      <small>Per service · Request {readiness.cpuRequest} CPU and {readiness.memoryRequest} memory · Limit {readiness.cpuLimit} CPU and {readiness.memoryLimit} memory</small>
    </section>}
    {cluster && <div className="pc-info">
      {readiness ? 'Kubernetes will keep one replica per service running and replace lost Pods.' :
        'Packboat will create a Pod per service and private Services for connected ports.'}
      {!!retained.length && <> The namespace supplies database access through <strong>{[...new Set(retained)].join(', ')}</strong>. The database stays in place on removal.</>}
      {' '}Deploying does not copy data between targets.
    </div>}
    {app.environment && <div className="pc-info">Private network for {app.environment.name}. Other environments stay unchanged.{' '}
      {app.environment.firstUse && <strong>Deploying will associate this environment with this Docker engine.</strong>}</div>}
    {app.members.map((member,i) => <section key={member.service} className="pa-review">
      <h3>{i+1}. {member.create ? 'Create' : 'Keep'} {member.service}</h3>
      <MemberFacts member={member}/>
      {readiness?.images.filter(i=>i.service===member.service).map(i=><details key={i.service}>
        <summary>Image pull · {i.access}</summary><code>{i.image}</code>
      </details>)}
      {!!settings?.some(s=>s.service===member.service) && <dl className="pa-resolved" aria-label={member.service+' settings'}>
        {settings.filter(s=>s.service===member.service).map(s=><div key={s.name}><dt>{s.name}</dt>
          <dd>{s.value || 'Empty text'} <small>{s.fromEnvironment ? app.environment?.name+' v'+app.settingsVersion : 'Default'}</small></dd></div>)}
      </dl>}
      {app.secretLinks?.filter(l=>l.service===member.service).map(l=>
        <small key={l.variable}>{l.variable} · {l.pinned?'Pin':'Follow'} · {l.sourceName} v{l.version}</small>)}
      {connections(app).filter(e => e.consumer === member.service).map(e => <code className="pc-binding" key={e.variable}>
        {e.variable ? e.variable+'='+address(e,app) : 'Depends on '+e.provider}
        {e.binding && <><br/>{e.binding.grantId ? 'Existing database · read only · '+e.binding.requirement : 'Private database · read and write'}
          <br/>Database · {e.binding.database}<br/>Scoped user · {e.binding.username}</>}</code>)}
    </section>)}
    {app.members[0]?.networkName
      ? <small>Cluster-internal access only. Database credentials stay in the namespace. {readiness ? 'The cluster operator controls network policy enforcement.' : 'Deleted Pods are not automatically replaced.'} Review expires in 15 minutes.</small>
      : <small>Only owned services are removed with this application. Named volumes are retained. Docker operators can inspect the environment. This review expires in 15 minutes.</small>}
  </div>
}

type Props = { gallery?:boolean; openResource?:(provider:string)=>void; onSetup?:(ref:SavedDefinition['reference'])=>void; deploymentOnly?:boolean; owner?:boolean; saved?:SavedDefinition; onSaved?:(saved:SavedDefinition)=>void; items:Observation[]; client:Client; sources:RuntimeSources; base?:Application; quick:boolean; select:(id?:string) => void }
export function ApplicationComposer({client, gallery, openResource, deploymentOnly, onSetup, items, owner, sources:access, base, quick, select, saved, onSaved, targets=[]}: Props & {targets?:Target[]}) {
  const [target,setTarget] = useState('local-docker')
  // Without a target there is nothing to review or assign. The design and its versions still work.
  const designOnly = !access.enabled
  const cluster = target === 'kubernetes'
  const managed = cluster && targets.find(t=>t.id===target)?.managed
  const confirmRecovery = managed && saved?.definition.services.some(s=>s.restart!=='always')
  const [keepRunning,setKeepRunning] = useState(false)
  const [environmentId,setEnvironment] = useState('')
  const environments = targets.find(t=>t.id===target)?.environments ?? []
  const environment = environments.find(e=>e.id===environmentId)
  const scopedItems = items.filter(o=>(o.receipt.application.environment?.id ?? '')===environmentId && (!o.target || o.target.id==='local-docker'))
  const destination = {...client,target:target === 'local-docker' ? undefined : target,environmentId}
  const [browsing,browse] = useState(!!gallery)
  const [library,showLibrary] = useState(false)
  const [changes,setCatalog] = useState<Catalog>()
  const sources = changes ? {...access,...changes} : access
  const [initial] = useState(() => saved && restore(saved.definition,sources))
  const [canvas,setCanvas] = useState(!quick)
  const fresh = () => blank(sources.sources[0]?.id ?? '')
  const [name,setName] = useState(saved?.definition.name ?? base?.name ?? '')
  const [services,setServices] = useState<Draft[]>(() => initial?.rows ?? (base ? base.members.map(m => ({
    ...fresh(),key:m.launch.id,resourceKind:m.resourceKind ?? undefined, service:m.service,launchId:m.launch.id,image:m.launch.source.image
  })) : [fresh()]))
  const [existing,setExisting] = useState<ContainerService[]>()
  const [selected,setSelected] = useState(services[0].key)
  const [edges,setEdges] = useState<Edge[]>(initial?.edges ?? [])
  const [resourceConsumer,setResourceConsumer] = useState('')
  const [editing,setEditing] = useState<Edge>()
  const [review,setReview] = useState<Review>()
  // The same version can move between editing and focused setup without losing in-tab assignments.
  useEffect(()=>{setReview(undefined)},[deploymentOnly])
  const [busy,setBusy] = useState(false)
  const [saving,setSaving] = useState(false)
  const [inspecting,setInspecting] = useState(false)
  const [pinned,setPinned] = useState(() => saved && JSON.stringify(describe(saved.definition.name,services,edges)))
  let changed = false
  if (saved) {
    try { changed = JSON.stringify(describe(name,services,edges)) !== pinned }
    catch { changed = true }
  }
  const missing = services.flatMap(d => [
    ...d.variables.filter(v => v.secret && !v.value && !v.grant).map(v => ({key:d.key,label:d.service+' · '+v.name})),
    ...(d.mount && !d.volume ? [{key:d.key,label:d.service+' · volume'}] : []),
    ...(d.resourceKind && !d.launchId && (!d.resource || !d.service.trim() || d.resource.password.length < 12) ?
      [{key:d.key,label:(d.requirement ?? d.service)+' · server'}] : [])
  ])
  const [error,setError] = useState('')
  const [databases,setDatabases] = useState<DatabaseGrant[]>()
  useEffect(()=>{
    const controller = new AbortController()
    setDatabases(undefined)
    if(cluster && saved?.definition.resources.length) {
      request<DatabaseGrant[]>(client.root+'/applications'+versionPath(saved.reference)+'/grants?target=kubernetes',
        {signal:controller.signal}).then(rows=>{if(!controller.signal.aborted)setDatabases(rows)})
        .catch(()=>{if(!controller.signal.aborted) {
          setDatabases([])
          setError('Could not check database access. Reopen this version to try again.')
        }})
    }
    return ()=>controller.abort()
  },[client.root,saved?.reference.id,saved?.reference.version,cluster])
  const [grants,setGrants] = useState<SecretOption[]>([])
  useEffect(()=>{
    const controller=new AbortController()
    setGrants([])
    if(saved && environment?.assigned && !cluster) {
      request<SecretOption[]>(client.root+'/applications/secrets/available/'+saved.reference.id+'/'+saved.reference.version+
        '?environmentId='+environment.id,{signal:controller.signal}).then(rows=>{
          if (!controller.signal.aborted) setGrants(rows)
        }).catch(()=>{if(!controller.signal.aborted)setError('Could not check secret grants. Reopen this version before using shared secrets.')})
    }
    return ()=>controller.abort()
  },[client.root,saved?.reference.id,saved?.reference.version,environment?.id,environment?.assigned,cluster])
  const [confirmRemoval,askRemoval] = useState(false)
  const ids = new Map(services.map(s => [s.key,s]))
  const current = ids.get(selected)
  const fixed = base?.members.find(m => m.launch.id === current?.launchId)
  const old = base ? connections(base) : []
  const label = (id:string) => ids.get(id)?.requirement || ids.get(id)?.service || 'New service'
  const resolve = (e:Edge) => ({...e,consumer:label(e.consumer),provider:label(e.provider)})
  const graph = [...old,...edges.map(resolve)]
  const pairs = new Set(graph.map(e=>e.consumer+' → '+e.provider)).size
  const index = selected.startsWith('link-') ? Number(selected.slice(5)) : -1
  const ordinary = services.filter(s => !s.resourceKind)
  const candidates = ordinary.filter(s => !s.launchId)
  const reusable = !base && ordinary.length === candidates.length
  const unbound = candidates.filter(s => !edges.some(e => e.binding && e.consumer === s.key))
  const available = existing?.filter(s => s.status === 'Running' && !s.managedResource && !services.some(d => d.service === s.serviceName))
  const catalog = base ? [] : sources.composer ?? []
  const needs = requirements(services,edges,catalog)
  const activeNeed = needs.find(r=>needKey(r)===selected)
  const nodes = services.map(s => {
    const node = {id:s.key,name:s.requirement || s.service,image:s.image,database:!!s.resourceKind}
    const grant = cluster && s.resourceKind ? databases?.find(g=>g.id === s.launchId && g.requirement === s.requirement) : undefined
    if (grant) node.image=grant.host
    const meta = cluster && s.resourceKind ? grant ? accessLabel(grant) : 'Choose access' :
      base?.members.some(m => m.launch.id === s.launchId) ? 'Running' :
      s.launchId ? 'Shared' : s.requirement && !s.resource ? designOnly ? 'Required' : 'Choose server' :
      s.endpoint === 'none' ? 'Private' : (cluster ? 'Internal ' : designOnly ? '' : 'Local ')+s.endpoint.toUpperCase()
    const inputs = needs.filter(r=>r.row===s)
    const entry = match(s,catalog)
    const missing = inputs.filter(pending).length
    const sockets = inputs.map(r=>({
      key:needKey(r),label:r.need.name,variable:r.need.host,connected:!pending(r)
    }))
    const outlets = entry?.image.offers.map(offer=>({
      port:offer.port,protocol:offer.protocol,
      reason:activeNeed && !activeNeed.provider ? mismatch(activeNeed,entry,offer,s) : undefined,
      connect:(key:string)=>{
        const req=needs.find(r=>needKey(r)===key)
        if (!req || req.provider) return choose(s.key)
        void addChoice(entry,offer,req,s)
      }
    }))
    return {...node,meta:missing ? missing+' unresolved' : meta,sockets,outlets}
  })
  useEffect(() => {
    const controller = new AbortController()
    if (deploymentOnly || designOnly) return
    request<ContainerService[]>(client.root+'/services',{signal:controller.signal}).then(setExisting)
      .catch(reason => { if (!controller.signal.aborted) setError(message(reason)) })
    return () => controller.abort()
  },[client.root,deploymentOnly,designOnly])
  function choose(key:string) {
    setSelected(key); askRemoval(false); setError(''); setEditing(undefined)
  }
  function change(patch:Partial<Draft>, key=selected) {
    setServices(all => all.map(d => d.key === key ? {...d,...patch} : d))
    setError('')
  }
  function add(row:Draft) {
    setServices([...services,row]); choose(row.key); setCanvas(true)
  }
  async function addChoice(entry:Description, offer?:Offer, req?:Requirement, existing?:Draft) {
    setInspecting(true);setError('')
    try {
      const row = existing ?? await inspectChoice(client,sources,entry,services)
      const extra = req && offer ? bindings(req,row,entry,offer,edges) : []
      if (!existing) {
        const empty = services.find(pristine)
        setServices(empty ? services.map(d=>d===empty ? row : d) : [...services,row])
      }
      setEdges([...edges,...extra])
      const next = needs.find(r=>r!==req && pending(r))
      if (entry.image.needs.length && !existing) choose(needKey({row,need:entry.image.needs[0]}))
      else if (req && !row.resourceKind) choose(needKey(next ?? req))
      else choose(row.key)
    } catch (reason) {setError(message(reason))}
    finally {setInspecting(false)}
  }
  const pristine = (d:Draft) => !d.image && !d.service && !d.variables.length && !d.mount && !d.volume &&
    !d.user && !d.port && d.endpoint==='none' && d.path==='/' && !d.check && d.restart==='no' &&
    !edges.some(e=>e.provider===d.key || e.consumer===d.key)
  async function addProfile(entry:Description,profile?:Profile,quickStart=false) {
    setInspecting(true);setError('')
    try {
      const currentRows=services.filter(d=>!pristine(d))
      const {members,edges:links}=await expandProfile(client,sources,currentRows,entry,profile)
      if (members.length+currentRows.length>32) throw Error('A design can contain up to 32 services and resources.')
      setServices([...currentRows,...members]);setEdges([...edges,...links])
      setCanvas(!quickStart);browse(false)
      choose(members[0].key)
    } catch (reason) {setError(message(reason))}
    finally {setInspecting(false)}
  }
  function disconnectNeed() {
    if (!activeNeed) return
    const {row,need,provider} = activeNeed
    const next = edges.filter(e=>e.consumer!==row.key || e.variable!==need.host && e.variable!==need.port)
    if (provider?.resourceKind && !next.some(e=>e.provider===provider.key)) setServices(services.filter(d=>d!==provider))
    setEdges(next);choose(row.key)
  }
  function connect() {
    const consumer = current && candidates.includes(current) ? current : candidates[0]
    const provider = ordinary.find(s => s !== consumer)
    if (!consumer || !provider) return
    choose('new-link')
    setEditing({consumer:consumer.key,provider:provider.key,variable:'',port:Number(provider.port) || null,format:'host'})
  }
  function link(i:number) {
    choose('link-'+i)
    if (i>=old.length && !graph[i].binding) setEditing(edges[i-old.length])
  }
  function saveEdge(e:Edge) {
    if (e.consumer === e.provider || (e.format !== 'host' && !e.port) || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(e.variable))
      return setError('Choose two different services, a valid variable name and a port for this format.')
    if (edges.some((edge,i) => i !== index-old.length && edge.consumer === e.consumer && edge.variable === e.variable) ||
      ids.get(e.consumer)?.variables.some(v => v.name === e.variable)) return setError('This variable already has a value. Choose a different name.')
    const next = index < 0 ? [...edges,e] : edges.map((edge,i) => i === index-old.length ? e : edge)
    if (createsCycle(e.consumer,e.provider,next)) return setError('This connection creates a cycle. Choose another service.')
    setEdges(next); choose(e.consumer)
  }
  function changeDestination(nextTarget:string,nextEnvironment:string) {
    setTarget(nextTarget);setEnvironment(nextEnvironment);setKeepRunning(false);setError('')
    const resource=services.find(d=>d.requirement)
    if (resource) choose(resource.key)
    else if (selected==='resource') choose(services[0].key)
    setServices(rows=>rows.map(d=>({...d,volume:'',launchId:undefined,resource:undefined,readOnly:undefined,
      service:d.requirement ?? d.service,variables:d.variables.map(v=>v.secret ? {...v,value:'',grant:undefined,pin:undefined} : v)})))
  }
  async function save() {
    setSaving(true); setError('')
    try {
      const definition = describe(name,services,edges)
      const next = await post<SavedDefinition>(client,'/definitions',{definition,parent:saved?.reference})
      setPinned(JSON.stringify(definition))
      // Reassign the server deliberately when a version changes. Never turn a grant into private access silently.
      setServices(rows=>rows.map(d=>({...d,...(d.readOnly?.length || (cluster && d.requirement) ? {readOnly:undefined,launchId:undefined,service:d.requirement!} : {}),
        variables:d.variables.map(v=>v.grant?{...v,grant:undefined,pin:undefined}:v)})))
      setName(definition.name)
      onSaved?.(next)
    } catch (reason) {setError(message(reason))}
    finally {setSaving(false)}
  }
  async function submit() {
    setBusy(true); setError('')
    try {
      if (review) {
        const receipt = await post<Receipt>(destination,'',{ticket:review.ticket})
        select(receipt.application.id)
        return
      }
      const open = !saved && services.find(d=>d.variables.some(v=>v.perEnvironment))
      if (open) {
        choose(open.key)
        throw Error(reusable ? 'Save a version first. '+open.service+' has a setting that each environment supplies.' :
          'Enter the settings for '+open.service+' here. Only a saved version can take them from an environment.')
      }
      const unresolved = needs.find(pending)
      if (unresolved) {
        setCanvas(true);choose(needKey(unresolved))
        throw Error('Connect '+unresolved.row.service+' to '+unresolved.need.name+' before review.')
      }
      if (!saved && !base) {
        const unassigned = services.find(d => d.requirement && !d.resource && !d.launchId)
        if (unassigned) {
          choose(unassigned.key)
          throw Error('Choose a server before reviewing, or save this version to deploy later.')
        }
      }
      if (saved) {
        if (changed) throw Error('Save your edits as a new version before reviewing.')
        if (missing.length) {
          choose(missing[0].key)
          throw Error('Complete the deployment inputs before review.')
        }
        setReview(await post<Review>(destination,versionPath(saved.reference)+'/review',{
          ...assignments(services,saved.definition),keepRunning:!!managed && keepRunning}))
        return
      }
      const names = new Set<string>()
      for (const row of services) {
        if (!row.service || names.has(row.service) || !row.image.trim() || row.endpoint !== 'none' && !Number(row.port)) {
          choose(row.key); throw new Error('Each service needs a unique name, an image and a port if published.')
        }
        names.add(row.service)
      }
      const body = services.map(d => d.resource ? {service:d.service,resource:d.resource} : d.launchId ? {service:d.service,launchId:d.launchId} : {
        service:d.service, inspectedDigest:d.info?.source.digest, readinessPath:d.endpoint === 'http' && d.check.trim() || null,
        image:{...imageInput(d,sources.sources), containerPort:d.endpoint === 'none' ? null : Number(d.port),
          appPath:d.endpoint === 'http' ? d.path.trim() : null, container:{restart:d.restart,user:d.user.trim() || null,
            volume:d.volume.trim() || null, mountPath:d.mount.trim() || null, variables:d.variables}}
      })
      setReview(await post<Review>(client,'/review',{name:name.trim() || services[0].service, applicationId:base?.id,
        revision:base?.revision, services:body, connections:edges.map(e=>({...e,
          consumer:ids.get(e.consumer)!.service,provider:ids.get(e.provider)!.service}))}))
    } catch (reason) { setError(message(reason)) }
    finally { setBusy(false) }
  }
  const cancel = () => select(base?.id)
  const actions = <div className="pa-actions">
    {!designOnly && <button className="primary" type="button" disabled={busy || !!deploymentOnly && !review && (!!missing.length || needs.some(pending)) || !!confirmRecovery && !keepRunning || selected === 'resource' || !!editing || !!base && services.length === base.members.length}
      onClick={submit}>{busy ? review ? 'Deploying…' : 'Reviewing…' : review ? 'Deploy application' : 'Review deployment'}</button>}
    {reusable && !deploymentOnly && !review && <button className={designOnly ? 'primary' : 'secondary'} type="button" disabled={saving || busy || selected === 'resource' || !!editing || !!saved && !changed}
      onClick={save}>{saving ? 'Saving…' : saved ? 'Save new version' : 'Save version'}</button>}
    {review && <button className="secondary" type="button" disabled={busy} onClick={() => {setReview(undefined);setError('')}}>{deploymentOnly?'Back to inputs':'Back to editing'}</button>}
    <button className="secondary" type="button" disabled={busy} onClick={cancel}>Cancel</button>
  </div>
  if (review) return <Panel className="pc-review"><ReviewPlan app={review.application} target={review.target ?? sources.target} readiness={review.readiness} settings={review.settings}/>
    {error && <p role="alert" className="notice">{error}</p>}{actions}</Panel>
  if (!sources.sources.length) return <Panel title="No authorized image sources"><p>Connect an image registry for this workspace.</p><button className="secondary" onClick={cancel}>Back</button></Panel>
  const targetFields = <>
      {saved && targets.length > 1 ? <label>Deployment target<select className="field" value={target} onChange={e=>changeDestination(e.target.value,'')}>{targets.map(t=><option key={t.id} value={t.id}
        disabled={t.id==='kubernetes' && services.some(d=>d.mount)}>{t.name}</option>)}</select></label>
        : !designOnly && <span className="pc-target"><EntityIcon kind="target" size={24}/>{sources.target}</span>}
      {saved && environments.length>0 && <label>Environment<select className="field" value={environmentId}
        onChange={e=>changeDestination(target,e.target.value)}>
        <option value="">Local · workspace default</option>
        {environments.map(e=><option key={e.id} value={e.id} disabled={!e.compatible || !owner && !e.assigned}>
          {e.name}{!e.compatible ? ' · different engine' : !owner && !e.assigned ? ' · owner setup required' : ''}
        </option>)}
      </select></label>}
  </>
  const targetNotes = <>
      {saved && (targets.length>1 || environments.length>0) && <small>Changing the destination clears deployment secrets, storage and server choices.</small>}
      {environment && <small>Services share a private network in {environment.name}. {environment.assigned ? '' : 'Review the first Docker association before deploying.'}</small>}
      {saved && targets.length>1 && services.some(d=>d.mount) && <small>Kubernetes is unavailable for versions with storage mounts.</small>}
      {cluster && <small>Internal access only. Images and connections follow the saved version. Database access comes from this namespace.</small>}
      {confirmRecovery && <label className="pa-check pc-recovery"><input type="checkbox" checked={keepRunning}
        onChange={e=>setKeepRunning(e.target.checked)}/> Keep services running on Kubernetes
        <small>Required for this target. Replace lost Pods and restart stopped services for this deployment only. Saved restart settings stay unchanged.</small>
      </label>}
  </>
  if (browsing && !deploymentOnly) return <Gallery catalog={catalog} busy={inspecting} empty={!saved && services.every(pristine)} deployable={!designOnly} describable={!!sources.composerRevision}
    error={error} close={()=>{browse(false);setError('')}} add={addProfile} resource={openResource}/>
  if (deploymentOnly && saved) {
    const inputs=services.filter(d=>d.resourceKind || d.mount || d.variables.some(v=>v.secret))
    return <fieldset className="pa-setup" disabled={busy}>
      <div className="pc-fields">
        <Panel title="Destination" className="pc-fields">
          <div className="pc-two">{targetFields}</div>
          {targetNotes}
        </Panel>
        {inputs.length>0 && <Panel className="pc-fields" title="Deployment inputs">
          <small>These choices stay with this deployment. The saved version stays unchanged.</small>
          <PasswordSetup rows={services} edges={edges} catalog={catalog} update={setServices}/>
          {inputs.map(row=>{
            const update=(patch:Partial<Draft>)=>change(patch,row.key)
            return row.resourceKind ? <section key={row.key} className="pc-fields pa-input-group">
              {cluster ? <ClusterDatabase row={row} choices={databases} requirement={needs.find(r=>r.provider===row)} change={update}/>
                : <AssignResource row={row} environmentId={environmentId} root={client.root} saved={saved} items={scopedItems} change={update}/>}
            </section> : <ServiceEditor key={row.key} deploymentOnly grants={grants} sources={sources.sources} client={client}
              draft={row} metadata={match(row,catalog)?.metadata} change={update}/>
          })}
        </Panel>}
        {error && <p role="alert" className="notice">{error}</p>}
        {actions}
      </div>
      <Panel className="pc-fields pa-pin">
        <div className="pa-version-title"><EntityIcon kind="blueprint" size={38}/>
          <div><h2>{saved.definition.name}</h2><small>Saved version {saved.reference.version}</small></div>
        </div>
        <div>{compositionSize(services)} · {pairs} connection{pairs===1?'':'s'}</div>
        {services.some(d=>d.variables.some(v=>!v.secret)) && <a className="pc-text" target="_blank" rel="noreferrer"
          href={workspaceHref({...readWorkspaceLocation(),runtimeApplication:valuesRoute(saved.reference.id)})}>Environment values ↗</a>}
        <details><summary>Services and images</summary>
          {saved.definition.services.map(s=><div className="pa-pinned" key={s.name}><strong>{s.name}</strong>
            <code>{s.image.registry}/{s.image.repository}@{s.image.digest}</code></div>)}
        </details>
        <div className="pa-preflight" role="status">{needs.some(pending) ? 'Open the design to resolve missing connections before deployment.' : missing.length ? <>
          <strong>Still needed</strong>{missing.map(m=><div key={m.label}>{m.label}</div>)}
        </> : confirmRecovery && !keepRunning ? 'Confirm the restart policy to continue.' : 'Inputs complete. Review before deploying.'}</div>
      </Panel>
    </fieldset>
  }
  const editor = current && <ServiceEditor designOnly={designOnly} savable={reusable} metadata={match(current,sources.composer??[])?.metadata} key={current.key} grants={grants} cluster={cluster} sources={sources.sources} draft={current} client={client} change={change}
    locked={!!fixed} remove={!fixed && services.length>1 ? () => askRemoval(true) : undefined}
    connect={ordinary.length>1 && !current.launchId ? connect : undefined}/>
  return <fieldset className="pc-compose" disabled={busy || saving || inspecting}>
    <div className="pa-row pc-top">
      <label>Application name<input className="field" placeholder={services[0]?.service || 'Defaults to service name'} disabled={!!base} value={name} onChange={e => setName(e.target.value)}/></label>
      {targetFields}
      {canvas && actions}
    </div>
    {reusable && <div className="pc-version">
      {targetNotes}
      {saved && <strong role="status">{changed ? 'Editing version ' : 'Saved version '}{saved.reference.version}</strong>}
      <small>{designOnly ? 'Versions include ordinary settings. Supply secret values and storage when you deploy.' :
        changed ? 'Save a new version to review your changes. Running deployments stay unchanged.' :
        'Versions include ordinary settings. Secret values, servers and volume names stay with this deployment.'}</small>
      {saved && !changed && !designOnly && onSetup && <button className="pc-text" type="button" disabled={selected==='resource' || !!editing}
        onClick={()=>{setError('');onSetup(saved.reference)}}>Set up deployment</button>}
      {saved && !designOnly && !!missing.length && <div className="pa-actions"><small>Still needed</small>
        {missing.map(item => <button type="button" key={item.label} className="pc-text" onClick={()=>choose(item.key)}>{item.label}</button>)}
      </div>}
    </div>}
    {error && !(canvas && activeNeed) && <p role="alert" className="notice">{error}</p>}
    {canvas ? <div className="pc-flex">
      <div className="pc-board"><div className="pa-actions pc-tools">
        {!base && !editing && <button type="button" className="secondary" onClick={()=>{browse(true);setError('')}}>Service gallery</button>}
        <button type="button" className="secondary" onClick={() => add(fresh())}>+ Add image</button>
        {!cluster && !!sources.databaseProviders?.length && <button type="button" className="secondary" disabled={!unbound.length}
          onClick={() => {setResourceConsumer(current && unbound.includes(current) ? current.key : unbound[0].key);choose('resource')}}>Add resource</button>}
        {!saved && !designOnly && <button type="button" className="secondary" onClick={() => choose('existing')}>Use existing</button>}
        <button type="button" className="secondary" onClick={connect} disabled={ordinary.length<2 || !candidates.length}>Connect</button>
        <small>{compositionSize(services)} · {pairs} connection{pairs !== 1 && 's'}</small>
      </div>
      {!base && !editing && sources.composerRevision &&
        <Shelf catalog={catalog} checking={inspecting} open={()=>showLibrary(true)} add={d=>addChoice(d)}/>}
      {library && <ImageCatalog client={client} sources={sources} owner={!!owner} close={()=>showLibrary(false)}
        changed={next=>{setCatalog(next);choose(services[0].key)}} add={d=>addChoice(d)}/>}
      <ServiceGraph nodes={nodes} edges={graph} select={choose} selection={activeNeed?.row.key ?? selected} chooseEdge={i=>{
          const input=needs.find(r=>label(r.row.key)===graph[i].consumer && r.need.host===graph[i].variable)
          if (input) choose(needKey(input))
          else link(i)
        }}
        active={activeNeed && !activeNeed.provider ? needKey(activeNeed) : undefined}
        dropImage={key=>{
          const entry=catalog.find(d=>d.image.service===key)
          if (entry && !editing && !busy && !saving && !inspecting) void addChoice(entry)
        }}/>
      {!designOnly && <PasswordSetup rows={services} edges={edges} catalog={catalog} update={setServices}/>}
      <Needs items={needs} choose={choose}/>
      <small className="pc-help">{catalog.length ? 'Drag a requirement to an offer, or select each in turn. Select a service to edit settings.' :
        'Select a service to configure it. Connect sends an address to a consumer through an environment variable.'}</small>
      </div>
      <div className="pc-inspector">
        {activeNeed && error && <p role="alert" className="notice">{error}</p>}
        {activeNeed ? <ProviderPicker item={activeNeed} rows={services} catalog={catalog} connect={addChoice}
          close={()=>choose(activeNeed.row.key)} disconnect={disconnectNeed}/> : confirmRemoval && current ? <div className="pc-fields">
          <h3>Remove {current.service || 'this service'} from the draft?</h3>
          <p>Its connections will be cleared. Running containers stay unchanged.</p>
          <button type="button" className="primary" onClick={() => {
            const links = edges.filter(e => e.consumer !== selected && e.provider !== selected)
            const remaining = services.filter(s => s !== current && (!s.resourceKind ||
              base?.members.some(m => m.launch.id === s.launchId) || links.some(e => e.provider === s.key)))
            if (!remaining.length) remaining.push(fresh())
            setServices(remaining); setEdges(links); choose(remaining[0].key)
          }}>Remove from draft</button><button type="button" className="secondary" onClick={() => askRemoval(false)}>Keep service</button>
        </div> : selected === 'resource' ? <ResourcePicker designOnly={designOnly} allowDeferred={!base} consumers={unbound} initial={resourceConsumer} services={services} items={scopedItems}
          providers={sources.databaseProviders} cancel={() => choose(resourceConsumer)} accept={(row,edge) => {
            if (!ids.has(row.key)) setServices([...services,row])
            setEdges([...edges,edge]);choose('link-'+graph.length)
          }}/> : current?.resourceKind ? <div className="pc-fields">
            {current.requirement && cluster ? (changed ? <p>Save a new version before assigning namespace access.</p> :
              <ClusterDatabase row={current} choices={databases} requirement={needs.find(r=>r.provider===current)} change={change}/>) :
             current.requirement && designOnly ? <>
              <h3>{current.requirement} · {current.image}</h3>
              <small>Choose the server for this requirement when you deploy.</small></> :
             current.requirement ? <AssignResource row={current} environmentId={environmentId} root={client.root} saved={changed ? undefined : saved} items={scopedItems} change={change}/> : <>
            <h3>{current.service}</h3><span>{current.image} · {current.launchId && !fixed?.owned ? 'Workspace resource' : 'Dedicated resource'}</span>
            <small>Private network · Persistent storage</small></>}
            {!fixed && <button type="button" className="secondary" onClick={() => askRemoval(true)}>Remove from draft</button>}
          </div> : selected === 'existing' ? <div className="pc-fields">
          <h3>Use an existing service</h3><small>Shared services keep their current settings and stay running on removal.</small>
          {!available ? <p>Loading services…</p> : !available.length ? <p>No other services are running.</p> :
            available.map(s => <button type="button" className="pa-choice" key={s.launchId} onClick={() =>
              add({...fresh(),service:s.serviceName,launchId:s.launchId,image:s.image})}><EntityIcon kind="deployment"/><span><strong>{s.serviceName}</strong><small>{s.image}</small></span></button>)}
        </div> : editing ? <div className="pc-fields">
          <h3>Connection</h3>
          <label>Consumer<select className="field" value={editing.consumer} onChange={e => setEditing({...editing,consumer:e.target.value})}>
            {candidates.map(d => <option value={d.key} key={d.key}>{label(d.key)}</option>)}</select></label>
          <label>Connect to<select className="field" value={editing.provider} onChange={e => setEditing({...editing,provider:e.target.value,port:Number(ids.get(e.target.value)?.port) || null})}>
            {ordinary.map(d => <option disabled={d.key === editing.consumer} key={d.key} value={d.key}>{label(d.key)}</option>)}</select></label>
          <label>Consumer variable<input className="field" placeholder="SERVICE_HOST" value={editing.variable} onChange={e => setEditing({...editing,variable:e.target.value})}/></label>
          <div className="pc-two"><label>Value<select className="field" value={editing.format} onChange={e => setEditing({...editing,format:e.target.value as Edge['format']})}>
            <option value="host">Host</option><option value="port">Port</option><option value="host-port">Host and port</option>
            <option value="http">HTTP URL</option><option value="https">HTTPS URL</option><option value="tcp">TCP URL</option></select></label>
            <label>Internal port<input className="field" type="number" min="1" max="65535" placeholder={editing.format === 'host' ? 'Optional' : 'Required'}
              value={editing.port ?? ''} onChange={e => setEditing({...editing,port:Number(e.target.value) || null})}/></label></div>
          <div className="pc-info">Inside {label(editing.consumer)}<code>{editing.variable || 'VARIABLE'}={address(resolve(editing))}</code></div>
          <small>The provider starts first. This connection stays on the workspace network.</small>
          <div className="pa-actions"><button type="button" className="primary" onClick={() => saveEdge(editing)}>Apply connection</button>
            {index>=0 && <button type="button" className="pc-text" onClick={() => {setEdges(edges.filter((_,i) => i !== index-old.length));choose(editing.consumer)}}>Disconnect</button>}
            <button type="button" className="pc-text" onClick={() => choose(editing.consumer)}>Discard</button></div>
        </div> : index>=0 && graph[index]?.binding ? <div className="pc-fields">
          <h3>{graph[index].consumer} → {graph[index].provider}</h3>
          <span>Database · {graph[index].binding?.scope}</span><small>Scoped account · Credentials generated on deployment</small>
          <code>Variable prefix · {graph[index].binding?.prefix}</code>
          {index>=old.length && <button className="secondary" type="button" onClick={() => {
            const edge = edges[index-old.length], remaining = edges.filter(e => e !== edge)
            if (!remaining.some(e => e.provider === edge.provider) && !base?.members.some(m => m.launch.id === edge.provider))
              setServices(services.filter(s => s.key !== edge.provider))
            setEdges(remaining);choose(edge.consumer)
          }}>Disconnect resource</button>}
        </div> : index>=0 ? <p>Existing connection · {graph[index]?.consumer} → {graph[index]?.provider}</p> : editor}
      </div>
    </div> : <div className="pc-quick">{editor}
      {needs.some(pending) && <button className="secondary" type="button" onClick={()=>{setCanvas(true);choose(needKey(needs[0]))}}>
        Choose provider for {needs[0].need.name}</button>}
      <button className="pc-text" type="button" onClick={() => setCanvas(true)}>Open on canvas to add services →</button>
      {actions}</div>}
  </fieldset>
}
