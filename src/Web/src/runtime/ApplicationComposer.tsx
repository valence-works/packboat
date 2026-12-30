import { DestinationPicker } from './Destination'
import { AzureReview, type AzureCheck, type AzurePlace } from './AzureReview'
import { AzureProgress, Dot, headline, healthy, stepsOf } from './AzureProgress'
import { OutputDrawer, OutputLines, useDeployOutput } from './DeployOutput'
import type { Application as AzureApplication } from './azurePlaces'
import { ChosenPlace, DeployPanel } from './DeployPanel'
import { useEffect, useRef, useState } from 'react'
import { HttpError, request } from '../api'
import { Icon } from '../design/Icon'
import { EntityIcon, Panel } from '../design/Primitives'
import { providerLabel, unusable, type ContainerService, type RuntimeSources } from './registryImage'
import { address, blank, compositionSize, connections, imageInput, message, post, received, suggestedName, type Application, type ImageInfo, type Client, type Draft,
  type DatabaseGrant, type Edge, type Observation, type Member, type SecretOption, type Receipt, type Review, type Target } from './application'
import { CodeFile, Difference, fileName } from './CodeFile'
import { assignments, describe, explained, replaceDesign, restore, signature, valuesRoute, versionPath, withInputs, type Definition, type SavedDefinition, type VersionRef } from './definitions'
import { readWorkspaceLocation, workspaceHref } from '../workspace/navigation'
import { AssignResource, ResourcePicker } from './ResourcePicker'
import { ServiceEditor } from './ServiceEditor'
import { ImageCatalog, type Catalog } from './ImageCatalog'
import { bindings, createsCycle, inspectChoice, match, mismatch, needKey, Needs, pending, ProviderPicker, requirements,
  type Description, type Offer, type Requirement } from './Guidance'
import { AddTemplate } from '../templates/AddTemplate'
import type { TemplateCalls } from '../templates/templateApi'
import type { TemplateChoices } from '../templates/TemplateQuestions'
import { ServiceGraph, type Layout, type Point } from './ServiceGraph'
import { Palette, paletteItems, type Build, type PaletteItem } from './Palette'
import { draftKind } from './serviceKind'

export const accessLabel = (grant:DatabaseGrant) => grant.access === 'read' ? 'Read only' : 'Read and write'

function ClusterDatabase({row,named,choices,requirement,change}:{row:Draft;named?:string;choices?:DatabaseGrant[];requirement?:Requirement;change:(patch:Partial<Draft>)=>void}) {
  const available = choices?.filter(g=>g.requirement === row.requirement)
  const grant = available?.find(g=>g.id === row.launchId)
  // No operator can offer such names, so don't send people to one.
  if (named) return <>
    <h3>{row.requirement} · {row.image}</h3>
    <p role="status">{named} gives its database settings names of its own. Kubernetes only offers names with a prefix, so choose another place or change the application.</p>
  </>
  return <>
    <h3>{row.requirement} · {row.image}</h3>
    {requirement && <small>{requirement.row.service} needs {requirement.need.protocol} · {requirement.need.role}</small>}
    <label>Database access<select className="field" disabled={!available?.length} value={grant?.id ?? ''}
      onChange={e=>change({launchId:e.target.value || undefined,resource:undefined})}>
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
    {settings?.command && <span>Starts with · <code>{(JSON.parse(settings.command) as string[]).map(part => JSON.stringify(part)).join(' ')}</code></span>}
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
        {e.variable ? received(e,address(e,app)) : 'Depends on '+e.provider}
        {e.binding && <><br/>{e.binding.grantId ? 'Existing database · read only · '+e.binding.requirement : 'Private database · read and write'}
          <br/>Database · {e.binding.database}<br/>Scoped user · {e.binding.username}</>}</code>)}
    </section>)}
    {app.members[0]?.networkName
      ? <small>Cluster-internal access only. Database credentials stay in the namespace. {readiness ? 'The cluster operator controls network policy enforcement.' : 'Deleted Pods are not automatically replaced.'} Review expires in 15 minutes.</small>
      : <small>Only owned services are removed with this application. Named volumes are retained. Docker operators can inspect the environment. This review expires in 15 minutes.</small>}
  </div>
}

const withoutInputs = (d:Draft):Draft => ({...d,volume:'',launchId:undefined,resource:undefined,readOnly:undefined,
  service:d.requirement ?? d.service,variables:d.variables.map(v=>v.secret ? {...v,value:'',grant:undefined,pin:undefined} : v)})
const STARTER = `packboat: 1
name: my-app
services:
  web:
    image: nginx:1.29
    port: 80
    path: /
`
// Where a version can run in Azure, where this application already runs, and which place a link asked for.
export type AzureChoice = {places:AzurePlace[]; rows:AzureApplication[]; asked?:string; loading:boolean; failed:boolean; deployed:()=>void; operate:(row:AzureApplication)=>void}
// A change in one Azure environment that somebody follows here. Until the list has it, only its answer says that it began.
type Follow = {id:string; since:string; seen?:boolean; removing?:boolean}
type Props = { templates?:TemplateCalls; azure?:AzureChoice; organization:string; onDraft?:(draft:boolean)=>void; onSetup?:(ref?:VersionRef,place?:string)=>void; onDesign?:(ref?:VersionRef)=>void; leave?:()=>void; deploymentOnly?:boolean; owner?:boolean; saved?:SavedDefinition; onSaved?:(saved:SavedDefinition,here:boolean)=>void; items:Observation[]; client:Client; sources:RuntimeSources; base?:Application; quick:boolean; select:(id?:string) => void }
// The design from before the panel read an open file, and the place that its deployment inputs were for.
type Before = {name:string;rows:Draft[];edges:Edge[];place:string}
/** Whether the panel takes the place of the design. The style sheet says the same with a container query. */
function useNarrow() {
  const frame = useRef<HTMLFieldSetElement>(null)
  const [narrow,setNarrow] = useState(false)
  useEffect(()=>{
    const page = frame.current?.closest('.pb-applications')
    if (!page) return
    const watcher = new ResizeObserver(([entry])=>setNarrow(entry.contentRect.width<=890))
    watcher.observe(page)
    return ()=>watcher.disconnect()
  },[])
  return [frame,narrow] as const
}
export function ApplicationComposer({templates, azure:cloud, organization, onDraft, client, deploymentOnly, onSetup, onDesign, leave, items, owner, sources:access, base, quick, select, saved, onSaved, targets=[]}: Props & {targets?:Target[]}) {
  const [target,setTarget] = useState('local-docker')
  const azure = cloud?.places ?? []
  // Without a target there is nothing to review or assign. The design and its versions still work.
  const designOnly = !access.enabled
  // The place is chosen on Deploy. The design itself doesn't change with it.
  const remote = target === 'kubernetes'
  const cluster = remote && !!deploymentOnly
  const managed = cluster && targets.find(t=>t.id===target)?.managed
  const confirmRecovery = managed && saved?.definition.services.some(s=>s.restart!=='always')
  const [keepRunning,setKeepRunning] = useState(false)
  const [environmentId,setEnvironment] = useState('')
  const environments = targets.find(t=>t.id===target)?.environments ?? []
  const environment = environments.find(e=>e.id===environmentId)
  // Its servers belong to the chosen place, so the design only names what it needs.
  const later = designOnly || remote || !!environmentId
  const scopedItems = items.filter(o=>(o.receipt.application.environment?.id ?? '')===environmentId && (!o.target || o.target.id==='local-docker'))
  const destination = {...client,target:target === 'local-docker' ? undefined : target,environmentId}
  const [addingTemplate,addTemplates] = useState(false)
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
  const [selected,setSelected] = useState(quick || base ? services[0].key : '')
  const [layout,setLayout] = useState<Layout>(() => Object.fromEntries(services.flatMap(s=>{
    const at = saved?.layout?.[s.requirement ?? s.service]
    return at ? [[s.key,at]] : []
  })))
  const [builds,setBuilds] = useState<Build[]>([])
  const [edges,setLinks] = useState<Edge[]>(initial?.edges ?? [])
  const [undo,setUndo] = useState<{row:Draft;at:number;edges:Edge[]}>()
  // Undo puts one service and its links back where they were, so any later change to the links ends it.
  function setEdges(next:Edge[]) {setLinks(next);setUndo(undefined)}
  const board = useRef<HTMLDivElement>(null)
  const [resourceConsumer,setResourceConsumer] = useState('')
  const [editing,setEditing] = useState<Edge>()
  const [review,setReview] = useState<Review>()
  // The file shows the same design as the canvas. Only one of them is open, so they can't disagree.
  const [code,setCode] = useState<{text:string;applied:string;before?:Before}>()
  // The same version can move between editing and focused setup without losing in-tab assignments.
  const setup = useRef<HTMLHeadingElement>(null)
  const pristine = (d:Draft) => !d.image && !d.service && !d.variables.length && !d.mount && !d.volume &&
    !d.user && !d.command?.length && !d.port && d.endpoint==='none' && d.path==='/' && !d.check && d.restart==='no' &&
    !edges.some(e=>e.provider===d.key || e.consumer===d.key)
  // Its address says that the panel is open, so the browser's Back button closes it. An empty design has nothing to deploy.
  const deploying = !!deploymentOnly && (!!saved || !!code || services.some(s=>!pristine(s)))
  const open = useRef(deploying)
  const picked = useRef(false)
  // The service that failed, to open it in the design.
  const fixing = useRef('')
  // The place that the panel shows, once its change ended.
  const ended = useRef('')
  useEffect(()=>{
    setReview(undefined);setPicking(false)
    const closed = open.current && !deploymentOnly
    open.current = deploying
    if (closed) {
      // A service is fixed on the canvas, so an open file is read for that.
      if (fixing.current && code) void openCanvas()
      setSelected(fixing.current);setCanvas(true);fixing.current=''
      // Somebody saw how it ended, so next time the panel starts with a review.
      if (ended.current) forget(ended.current)
      // What is wrong with an open file is fixed in that file.
      if (!code) {setError('');setConflict(false)}
      // Nobody chose this place, so ask again next time.
      if (!picked.current) setAzureId(id=>azure.some(a=>a.id===id) ? id : undefined)
      if (document.activeElement === document.body) document.getElementById('workspace-main')?.focus({preventScroll:true})
    }
    if (!deploymentOnly) return
    // After a reload there is no design left to deploy, so start with one.
    if (!deploying) return onDesign?.()
    // An open form or picker belongs to the design and would block the review here.
    setEditing(undefined);setSelected('')
    if (remote && services.some(d=>d.mount)) changeTarget('local-docker','')
  },[deploymentOnly])
  // Undefined until somebody chooses. An empty text is a place outside Azure.
  const [azureId,setAzureId] = useState<string>()
  const [picking,setPicking] = useState(false)
  // The answer to a deployment, when somebody closed the panel before it came.
  const [late,setLate] = useState('')
  const [follows,setFollows] = useState<Record<string,Follow>>({})
  const [azureReview,setAzureReview] = useState<AzureCheck>()
  const [azureSecrets,setAzureSecrets] = useState<Record<string,Record<string,string>>>({})
  // The place that a link asked for, or where something goes on or already runs, is what somebody most likely means.
  const reachable = cloud?.rows.filter(row=>azure.some(a=>a.id===row.environmentId)) ?? []
  const wanted = azureId ?? cloud?.asked ?? (reachable.find(row=>row.busy) ?? reachable[0])?.environmentId ?? (designOnly && azure.length===1 ? azure[0].id : undefined) ?? ''
  const azurePlace = deploying ? azure.find(a=>a.id===wanted) : undefined
  // Whatever goes on, also when somebody else started it, and what ended since then. One place never hides another.
  const going = reachable.filter(row=>row.busy || follows[row.environmentId]?.id===row.operation.id)
  const progress = going.find(row=>row.environmentId===azurePlace?.id)
  const waiting = (place:string) => {
    const [follow,row] = [follows[place],reachable.find(row=>row.environmentId===place)]
    return !!follow && !follow.seen && !going.includes(row!) && !(row && new Date(row.operation.requestedUtc)>new Date(follow.since))
  }
  const starting = !!azurePlace && waiting(azurePlace.id)
  const forget = (place='') => setFollows(({[place]:_,...rest})=>rest)
  useEffect(()=>{
    // An older message about a place is no longer true.
    if (going.some(row=>row.busy && follows[row.environmentId]?.id!==row.operation.id)) setLate('')
    for (const row of going) setFollows(all=>all[row.environmentId]?.seen && all[row.environmentId].id===row.operation.id ? all :
      {...all,[row.environmentId]:{id:row.operation.id,since:row.operation.requestedUtc,seen:true,removing:row.operation.action==='Remove'}})
    if (cloud?.loading || cloud?.failed) return
    // Nothing is left to say how a removal ended.
    for (const place of azure) if (follows[place.id]?.removing && !reachable.some(row=>row.environmentId===place.id)) {
      forget(place.id);setLate('The application was removed from '+place.name+'.')
    }
  },[going.map(row=>row.operation.id+row.busy).join(),reachable.length])
  const alive = useRef(true)
  useEffect(()=>{alive.current=true;return ()=>{alive.current=false}},[])
  const [busy,setBusy] = useState(false)
  const [saving,setSaving] = useState(false)
  const [inspecting,setInspecting] = useState(false)
  const [newer,setNewer] = useState<{latest:VersionRef;text:string}>()
  const [onTop,setOnTop] = useState<VersionRef>()
  const [cleared,setCleared] = useState<ReturnType<typeof replaceDesign>['cleared']>()
  const [conflict,setConflict] = useState(false)
  const [pinned,setPinned] = useState(() => saved && signature(describe(saved.definition.name,services,edges)))
  const unapplied = !!code && code.text!==code.applied
  // Following someone else's version is a change by itself, also when it brings the opened one back.
  let changed = false
  if (saved) {
    try { changed = unapplied || !!onTop || signature(describe(name,services,edges)) !== pinned }
    catch { changed = true }
  }
  const settled = useRef(false)
  useEffect(()=>{
    // The button that led here is gone, so continue from the first question.
    if (settled.current && deploying && !busy && !saving && document.activeElement === document.body) setup.current?.focus()
    settled.current = true
  },[deploying,changed,!!review,picking,busy,saving,!!progress,progress?.busy])
  const missing = services.flatMap(d => [
    ...d.variables.filter(v => v.secret && !v.password && !v.value && !v.grant).map(v => ({key:d.key,label:d.service+' · '+v.name})),
    ...(d.mount && !d.volume ? [{key:d.key,label:d.service+' · volume'}] : []),
    ...(d.resourceKind && !d.launchId && (remote || !d.resource || !d.service.trim() || d.resource.password.length < 12) ?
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
  const available = existing?.filter(s => s.status === 'Running' && !s.managedResource && !services.some(d => d.service === s.serviceName))
  const catalog = base ? [] : sources.composer ?? []
  const needs = requirements(services,edges,catalog)
  const activeNeed = needs.find(r=>needKey(r)===selected)
  const chosen = services.filter(s=>!pristine(s))
  const draft = (saved ? changed : base ? services.length>base.members.length || edges.length>0 : services.some(d=>!pristine(d))) ||
    unapplied && code.text!==STARTER || services.some(d=>d.resource || d.volume || d.variables.some(v=>v.secret && v.value)) ||
    Object.values(azureSecrets).some(typed=>Object.values(typed).some(Boolean))
  useEffect(()=>{onDraft?.(draft);return ()=>onDraft?.(false)},[draft])
  const consumers = chosen.filter(s=>candidates.includes(s))
  const unbound = consumers.filter(s => !edges.some(e => e.binding && e.consumer === s.key))
  // An untouched first row only exists so the form has something to edit.
  const refused = edges.flatMap(e=>e.binding ? unusable(ids.get(e.consumer),ids.get(e.provider)?.resourceKind,sources) ?? [] : [])[0]
  // A block has room for one place. With more, the buttons tell them apart. A failure stays until somebody saw it in the panel.
  const active = going.some(row=>row.busy) ? going.filter(row=>row.busy) : going.filter(row=>row.operation.status==='Failed')
  const drawn = deploying ? progress : active.length===1 ? active[0] : undefined
  const steps = drawn && stepsOf(drawn)
  const nodes = services.filter(s=>!pristine(s) || s.key===selected).map(s => {
    const entry = match(s,catalog)
    const node = {id:s.key,name:s.requirement || s.service,image:s.sourceId==='built' ? 'Built here' : s.image,kind:draftKind(s,entry?.image),connectable:!deploying && consumers.includes(s) && chosen.length>1}
    const grant = cluster && s.resourceKind ? databases?.find(g=>g.id === s.launchId && g.requirement === s.requirement) : undefined
    if (grant) node.image=grant.host
    const meta = cluster && s.resourceKind && !azureReview ? grant ? accessLabel(grant) : 'Choose access' :
      base?.members.some(m => m.launch.id === s.launchId) ? 'Running' :
      s.launchId ? s.requirement && later ? 'Required' : 'Shared' : s.requirement && !s.resource ? later || azureReview ? 'Required' : 'Choose server' :
      s.endpoint === 'none' ? 'Private' : (azureReview || designOnly ? '' : cluster ? 'Internal ' : 'Local ')+s.endpoint.toUpperCase()
    const inputs = needs.filter(r=>r.row===s)
    const missing = inputs.filter(pending).length
    const sockets = inputs.map(r=>({
      key:needKey(r),label:r.need.name,variable:r.need.host,connected:pending(r) ? undefined : r.provider!.requirement ?? r.provider!.service
    }))
    const outlets = entry?.image.offers.map(offer=>({
      port:offer.port,protocol:offer.protocol,
      reason:activeNeed && !activeNeed.provider ? mismatch(activeNeed,entry,offer,s) : undefined,
      connect:(key:string)=>{
        if (deploying) return setSelected(s.key)
        const req=needs.find(r=>needKey(r)===key)
        if (!req || req.provider) return choose(s.key)
        void addChoice(entry,offer,req,s)
      }
    }))
    // In a review, a block says what happens to it.
    const change = azureReview?.services.find(row=>row.name===node.name)
    const plan = change && (change.new ? 'New in v' : change.changes.length ? 'Changes in v' : '')
    return {...node,meta:missing ? missing+' unresolved' : plan ? plan+azureReview!.version : change ? 'No change' : meta,step:missing ? undefined : steps?.get(node.name),changes:!!plan,sockets,outlets}
  })
  // Somebody can already change the design meanwhile, and a new block has no output.
  const output = useDeployOutput(client.root,drawn,nodes.filter(node=>steps?.has(node.name) || ids.get(node.id)?.resourceKind))
  // Beside the panel, the marked block is the one whose output is open.
  const heard = deploying && output.row && output.open ? nodes.find(node=>node.name===output.service)?.id : undefined
  const [frame,narrow] = useNarrow()
  useEffect(() => {
    const controller = new AbortController()
    if (deploymentOnly || designOnly) return
    request<ContainerService[]>(client.root+'/services',{signal:controller.signal}).then(setExisting)
      .catch(reason => { if (!controller.signal.aborted) setError(message(reason)) })
    return () => controller.abort()
  },[client.root,deploymentOnly,designOnly])
  useEffect(() => {
    if (base || deploymentOnly) return
    const controller = new AbortController()
    // The canvas works without this list, so a failed read only hides the section.
    request<Build[]>(client.root+'/applications/builds',{signal:controller.signal}).then(setBuilds).catch(()=>{})
    return () => controller.abort()
  },[client.root,base,deploymentOnly])
  const positions = (at=layout) => Object.fromEntries(services.flatMap(s=>at[s.key] ? [[s.requirement ?? s.service,at[s.key]]] : []))
  const placed = JSON.stringify(positions())
  const [stored,setStored] = useState(placed)
  const [unplaced,setUnplaced] = useState(false)
  const [attempt,retry] = useState(0)
  const unsent = useRef<(leaving?:boolean)=>void>(undefined)
  const latest = useRef<(leaving?:boolean)=>void>(undefined)
  const sending = useRef<Promise<unknown>>(Promise.resolve())
  useEffect(() => {
    // Positions belong to the canvas. Moving a block doesn't make a new version.
    if (placed===stored) setUnplaced(false)
    // An edit starts a new version. The last move still belongs to this one.
    if (changed) {unsent.current?.();return}
    unsent.current = latest.current = undefined
    if (!saved || placed===stored) return
    const put = () => request<void>(client.root+'/applications'+versionPath(saved.reference)+'/layout',{method:'PUT',keepalive:true,
      headers:{'X-CSRF':client.token,'Content-Type':'application/json'},body:placed})
    const start = async () => {
      // A newer move took over, or this one has already gone out.
      if (unsent.current!==send) return
      unsent.current = undefined
      await put()
      setStored(placed)
    }
    const send = (leaving=false) => {
      setUnplaced(false)
      // One at a time, so an older position never lands after a newer one. A closing page can't wait.
      sending.current = (leaving ? start() : sending.current.then(start)).catch(()=>{
        // Only the newest position is worth another try.
        if (latest.current===send) {unsent.current = send;setUnplaced(true)}
      })
    }
    unsent.current = latest.current = send
    const timer = setTimeout(send,400)
    return () => clearTimeout(timer)
  },[client.root,client.token,saved,changed,placed,stored,attempt])
  useEffect(() => {
    // Leaving right after a move still saves it.
    const flush = () => unsent.current?.()
    const close = () => unsent.current?.(true)
    window.addEventListener('pagehide',close)
    return () => {window.removeEventListener('pagehide',close);flush()}
  },[])
  function choose(key:string) {
    setSelected(key); setError(''); setEditing(undefined)
    // A blank image row that nobody filled in would block saving once it is out of sight.
    setServices(rows=>{
      const kept = rows.filter(d=>d.key===key || !pristine(d))
      return kept.length===rows.length ? rows : kept.length ? kept : rows.slice(0,1)
    })
  }
  // The pressed button disappears, so hand the focus to the block it was about.
  // An effect, because the block of an answer from the server can appear later than the next frame.
  const [focused,setFocused] = useState<{key?:string}>()
  useEffect(()=>{
    if (focused) (board.current?.querySelector<HTMLElement>('[data-block="'+focused.key+'"]') ??
      board.current?.querySelector<HTMLElement>('.pc-graph'))?.focus()
  },[focused])
  function focusBlock(key?:string) {setFocused({key})}
  // While deploying, a block leads to its part of the panel.
  function show(key:string) {
    setSelected(key)
    const name = ids.get(key)?.requirement ?? ids.get(key)?.service
    if (progress && output.blocks.some(block=>block.name===name)) output.pick(name!)
    document.querySelector('.pc-deploy [data-service="'+CSS.escape(name ?? '')+'"]')?.scrollIntoView({block:'nearest'})
  }
  // A second press closes the output again. On a phone it stands below the services, so bring it into view.
  function listen(name:string) {
    if (output.open && output.service===name) return output.toggle(false)
    output.pick(name)
    requestAnimationFrame(()=>document.querySelector('.pc-deploy [aria-label=Output]')?.scrollIntoView({block:'nearest'}))
  }
  function change(patch:Partial<Draft>, key=selected) {
    setServices(all => all.map(d => d.key === key ? {...d,...patch} : d))
    setError('')
  }
  function add(row:Draft,at?:Point) {
    setServices([...services.filter(d=>!pristine(d)),row]); choose(row.key); setCanvas(true);setUndo(undefined)
    if (at) setLayout(all=>({...all,[row.key]:at}))
  }
  function addImage() {
    const empty = services.find(pristine)
    if (empty) choose(empty.key)
    else add(fresh())
  }
  function remove(row:Draft) {
    const links = edges.filter(e => e.consumer !== row.key && e.provider !== row.key)
    const remaining = services.filter(s => s !== row)
    setServices(remaining.length ? remaining : [fresh()]); setEdges(links); choose('')
    if (!pristine(row)) setUndo({row,at:services.indexOf(row),edges})
    focusBlock()
  }
  function restoreRemoved() {
    if (!undo) return
    setServices([...chosen.slice(0,undo.at),undo.row,...chosen.slice(undo.at)]);setEdges(undo.edges)
    focusBlock(undo.row.key)
  }
  async function addItem(item:PaletteItem,at?:Point) {
    if ('entry' in item) return addChoice(item.entry,undefined,undefined,undefined,at)
    if ('provider' in item) {
      let name = 'store'
      for (let i=2; services.some(d=>d.service===name || d.requirement===name); i++) name='store-'+i
      return add({...blank(''),service:name,requirement:name,resourceKind:item.provider.id,image:item.provider.name},at)
    }
    setInspecting(true);setError('')
    try {
      const {build} = item, space = sources.sources.find(s=>s.id===build.sourceId)?.namespace
      let service = suggestedName(build.name) || 'service'
      for (let i=2,first=service.slice(0,43); services.some(d=>d.service===service || d.requirement===service); i++) service=first+'-'+i
      const row:Draft = {...blank(build.sourceId),service,restart:'unless-stopped',
        image:(space && build.repository.startsWith(space+'/') ? build.repository.slice(space.length+1) : build.repository)+'@'+build.digest}
      row.info = await post<ImageInfo>(client,'/inspect',imageInput(row,sources.sources))
      if (row.info.ports.length) {row.endpoint='http';row.port=String(row.info.ports[0])}
      add(row,at)
    } catch (reason) {setError(message(reason))}
    finally {setInspecting(false)}
  }
  // Pick the most specific link both sides understand, and fall back to a form.
  function linkNodes(from:string,to:string) {
    const consumer = ids.get(from), provider = ids.get(to)
    if (!consumer || !provider || !consumers.includes(consumer)) return
    if (pristine(provider)) return setError('Choose an image for the new service first.')
    const entry = match(provider,catalog)
    for (const req of needs.filter(r=>r.row===consumer && !r.provider)) {
      const offer = entry?.image.offers.find(o=>!mismatch(req,entry,o,provider))
      if (entry && offer) return void addChoice(entry,offer,req,provider)
    }
    if (createsCycle(from,to,edges)) return setError('This connection creates a cycle. Choose another service.')
    if (provider.resourceKind) {
      const kind = sources.databaseProviders.find(p=>p.id===provider.resourceKind)
      if (!kind) return setError('Choose a service that needs '+label(to)+'.')
      const refused = unusable(consumer,provider.resourceKind,sources)
      if (refused) return setError(refused)
      if (edges.some(e=>e.consumer===from && e.binding)) return setError(label(from)+' already has a database. Disconnect it first.')
      const link:Edge = {consumer:from,provider:to,variable:kind.prefix+'HOST',format:'host',port:kind.port,binding:{scope:'app',prefix:kind.prefix}}
      if (consumer.variables.some(v=>['HOST','DATABASE','USER','PASSWORD'].some(s=>v.name===kind.prefix+s)))
        return setError(label(from)+' already sets '+kind.prefix+' variables. Remove them first.')
      setEdges([...edges,link]);choose('link-'+graph.length);return focusBlock(from)
    }
    choose('new-link')
    setEditing({consumer:from,provider:to,variable:'',port:Number(provider.port) || null,format:'host'})
  }
  async function addChoice(entry:Description, offer?:Offer, req?:Requirement, existing?:Draft, at?:Point) {
    setInspecting(true);setError('')
    try {
      const row = existing ?? await inspectChoice(client,sources,entry,services)
      const extra = req && offer ? bindings(req,row,entry,offer,edges) : []
      if (!existing) {
        const empty = services.find(pristine)
        setServices(empty ? services.map(d=>d===empty ? row : d) : [...services,row])
      }
      setEdges([...edges,...extra]);setUndo(undefined)
      if (at) setLayout(all=>({...all,[row.key]:at}))
      const next = needs.find(r=>r!==req && pending(r))
      if (entry.image.needs.length && !existing) choose(needKey({row,need:entry.image.needs[0]}))
      else if (req && !row.resourceKind) choose(needKey(next ?? req))
      else choose(row.key)
    } catch (reason) {setError(message(reason))}
    finally {setInspecting(false)}
  }
  // The names that a template can't get. A database has the name in the design, and perhaps the one of the server that somebody chose for it.
  function readTemplate(template:string,choices:TemplateChoices,servers:Record<string,string>) {
    const databases:Record<string,string[]> = Object.create(null)
    for (const e of edges) if (e.binding) (databases[label(e.provider)] ??= []).push(e.binding.scope)
    return post<{definition:Definition}>(client,'/definitions/template',{template,...choices,servers,
      design:{names:chosen.flatMap(d=>[d.requirement,d.service].filter(Boolean)),passwords:chosen.flatMap(d=>d.variables.flatMap(v=>v.password ?? [])),databases}}).then(r=>r.definition)
  }
  function addTemplate(definition:Definition) {
    const added = restore(definition,sources)
    // Packboat gives everything new a free name, so a server with the same name is the one that is here.
    const here = new Map(added.rows.flatMap(row=>{const old = row.requirement && chosen.find(d=>d.requirement===row.requirement);return old ? [[row.key,old.key] as const] : []}))
    const rows = added.rows.filter(row=>!here.has(row.key))
    if (chosen.length+rows.length>32) throw Error('A design can contain up to 32 services and resources.')
    if (!chosen.length && !name.trim()) setName(definition.name)
    setServices([...chosen,...rows]);setEdges([...edges,...added.edges.map(e=>({...e,provider:here.get(e.provider) ?? e.provider}))])
    setCanvas(true);addTemplates(false);setSelected('');setError('')
    focusBlock(rows[0].key)
  }
  function disconnectNeed() {
    if (!activeNeed) return
    const {row,need} = activeNeed
    const next = edges.filter(e=>e.consumer!==row.key || e.variable!==need.host && e.variable!==need.port)
    setEdges(next);choose(row.key);focusBlock(row.key)
  }
  function connect(from=selected) {
    const consumer = consumers.find(s=>s.key===from) ?? consumers[0]
    const others = chosen.filter(s=>s!==consumer)
    const provider = others.find(s=>!edges.some(e=>e.consumer===consumer?.key && e.provider===s.key)) ?? others[0]
    if (!consumer || !provider) return
    choose('new-link')
    setEditing({consumer:consumer.key,provider:provider.key,variable:'',port:Number(provider.port) || null,format:'host'})
  }
  function discard(edge:Edge) {choose(edge.consumer);focusBlock(edge.consumer)}
  function link(i:number) {
    choose('link-'+i)
    if (i>=old.length && !graph[i].binding) setEditing(edges[i-old.length])
  }
  function saveEdge(e:Edge) {
    if (!ids.has(e.consumer) || !ids.has(e.provider) || e.consumer === e.provider || (e.format !== 'host' && !e.port) || !/^[A-Za-z_][A-Za-z0-9_]{0,127}$/.test(e.variable))
      return setError('Choose two different services, a valid variable name and a port for this format.')
    if (edges.some((edge,i) => i !== index-old.length && edge.consumer === e.consumer && edge.variable === e.variable) ||
      ids.get(e.consumer)?.variables.some(v => v.name === e.variable)) return setError('This variable already has a value. Choose a different name.')
    const next = index < 0 ? [...edges,e] : edges.map((edge,i) => i === index-old.length ? e : edge)
    if (createsCycle(e.consumer,e.provider,next)) return setError('This connection creates a cycle. Choose another service.')
    setEdges(next); choose(e.consumer); focusBlock(e.consumer)
  }
  function changeDestination(place:string,nextEnvironment:string) {
    picked.current = true
    setError('');setPicking(true);setAzureId(place==='azure' ? nextEnvironment : '')
    // Azure asks for its own values, so what was typed for another place can stay.
    if (place!=='azure' && (place!==target || nextEnvironment!==environmentId)) changeTarget(place,nextEnvironment)
  }
  function changeTarget(place:string,nextEnvironment:string) {
    setTarget(place);setEnvironment(nextEnvironment);setUndo(undefined);setKeepRunning(false);setError('')
    const resource=services.find(d=>d.requirement)
    if (resource && !deploying) choose(resource.key)
    else if (selected==='resource') choose('')
    setServices(rows=>rows.map(withoutInputs))
  }
  const writeFile = (definition:Definition) => post<{text:string}>(client,'/definitions/file/write',{definition}).then(r=>r.text)
  async function openCode() {
    setSaving(true); setError('')
    try {
      const text = chosen.length ? await writeFile(describe(name,chosen,edges)) : STARTER
      setCode({text,applied:chosen.length ? text : ''});setCanvas(true);setCleared(undefined);choose('');setUndo(undefined)
    } catch (reason) {setError(message(reason))}
    finally {setSaving(false)}
  }
  // Puts the file on the canvas. An error leaves both as they were.
  async function applyCode() {
    if (!code || !unapplied) return {name,rows:chosen,edges}
    const {definition,text} = await post<{definition:Definition;text:string}>(client,'/definitions/file/read',{text:code.text,parent:saved?.reference})
    const next = replaceDesign(definition,sources,chosen,[...cleared?.changed ?? [],...cleared?.gone ?? []])
    setName(definition.name);setServices(next.rows);setLinks(next.edges);setUndo(undefined);setCleared(designOnly ? undefined : next.cleared)
    setCode({...code,text,applied:text})
    return {name:definition.name,...next}
  }
  async function openCanvas() {
    setSaving(true); setError('')
    try {
      await applyCode()
      setCode(undefined);setNewer(undefined)
    } catch (reason) {setError(message(reason))}
    finally {setSaving(false)}
  }
  // Back to the canvas as it was. What the file would have merged goes too, so the next save must not follow that version.
  function discardCode() {
    if (code?.before) {
      const {rows,edges,place,name} = code.before
      // What somebody typed before stays, unless it was for another place. What they typed since then replaces it.
      const back = rows.map(row=>place===target+environmentId ? row : withoutInputs(row)).map(row=>{
        const now = services.find(d=>(d.requirement ?? d.service)===(row.requirement ?? row.service))
        return now ? withInputs(row,now) : row
      })
      setName(name);setServices(back.length ? back : [fresh()]);setLinks(edges);setUndo(undefined);setCleared(undefined)
    }
    setCode(undefined);setNewer(undefined);setOnTop(undefined);setConflict(false);setError('')
  }
  async function compareNewest() {
    setSaving(true); setError('')
    try {
      const all = await request<VersionRef[]>(client.root+'/applications/definitions')
      const latest = all.filter(v=>v.id===saved!.reference.id).sort((a,b)=>b.version-a.version)[0]
      const {definition} = await request<SavedDefinition>(client.root+'/applications'+versionPath(latest))
      setNewer({latest:{id:latest.id,version:latest.version},text:await writeFile(definition)});setConflict(false)
    } catch (reason) {setError(message(reason))}
    finally {setSaving(false)}
  }
  async function save(review=false) {
    setSaving(true); setError('');setConflict(false)
    try {
      const draft = code ? await applyCode() : {name,rows:services,edges}
      const definition = describe(draft.name,draft.rows,draft.edges)
      const at = Object.fromEntries(draft.rows.flatMap(s=>layout[s.key] ? [[s.requirement ?? s.service,layout[s.key]]] : []))
      const next = await post<SavedDefinition>(client,'/definitions',{definition,parent:onTop ?? saved?.reference,layout:at})
      if (!alive.current) {onSaved?.(next,false);return}
      // The file is saved, so there is nothing left to go back to.
      setCode(open=>open && {...open,before:undefined})
      setNewer(undefined);setOnTop(undefined)
      setStored(JSON.stringify(at));setUndo(undefined)
      setPinned(signature(definition))
      // Reassign the server deliberately when a version changes. Never turn a grant into private access silently.
      setServices(rows=>rows.map(d=>({...d,...(d.readOnly?.length || (remote && d.requirement) ? {resource:remote ? undefined : d.resource,readOnly:undefined,launchId:undefined,service:d.requirement!} : {}),
        variables:d.variables.map(v=>v.grant?{...v,grant:undefined,pin:undefined}:v)})))
      setName(definition.name);setLate('')
      // Somebody who closed the panel meanwhile stays in the design.
      const goOn = review && open.current
      onSaved?.(next,true)
      // Deploying always starts from a saved version, so what runs can be found and repeated.
      if (goOn) onSetup?.(next.reference,azurePlace?.id)
    } catch (reason) {
      setError(message(reason))
      setConflict(!!saved && reason instanceof HttpError && reason.status===409 && reason.message.startsWith('A newer version'))
    }
    finally {setSaving(false)}
  }
  // Opening the panel saves nothing, so somebody can look and go back.
  async function deploy() {
    if (!code && refused) return setError(refused)
    // An open file is read first, so the panel stands beside the design that it is about. What is wrong with the file is fixed in the file.
    if (code) {
      setSaving(true);setError('')
      try {
        await applyCode()
        // Going back opens the file as somebody wrote it. Discarding its changes then also takes them out of the design.
        if (unapplied) setCode({text:code.text,applied:code.text,before:code.before ?? {name,rows:chosen,edges,place:target+environmentId}})
      } catch (reason) {return setError(message(reason))} finally {setSaving(false)}
      if (!alive.current) return
    }
    const unresolved = code ? undefined : needs.find(pending)
    if (unresolved) {
      choose(needKey(unresolved))
      return setError('Connect '+unresolved.row.service+' to '+unresolved.need.name+' before deploying.')
    }
    if (!code && !chosen.length) return setError('Add a service before deploying.')
    // Say what is wrong with the design while it can still be changed.
    if (!code) try {describe(name,services,edges)} catch (reason) {return setError(message(reason))}
    setError('');setLate('')
    // Something that ended is no reason not to deploy there again. What ended in another place stays in sight.
    if (going.some(row=>row.environmentId===wanted && !row.busy)) forget(wanted)
    onSetup?.(saved?.reference)
  }
  async function submit() {
    // Somebody who closes the panel before the answer comes stays in the design.
    const left = () => !alive.current || deploying && !open.current
    setBusy(true); setError('')
    try {
      if (review) {
        const receipt = await post<Receipt>(destination,'',{ticket:review.ticket})
        if (left()) setLate('Version '+saved?.reference.version+' is being deployed. Operate shows how it goes.')
        else select(receipt.application.id)
        return
      }
      const made = !saved && services.find(d=>d.variables.some(v=>v.password))
      if (made) {
        choose(made.key)
        throw Error(reusable ? 'Save a version first. Packboat makes a password for '+made.service+'.' :
          'Choose “Enter it yourself” at the password for '+made.service+'. Packboat only makes one for a saved version.')
      }
      const open = !saved && services.find(d=>d.variables.some(v=>v.perEnvironment))
      if (open) {
        choose(open.key)
        throw Error(reusable ? 'Save a version first. '+open.service+' has a setting that each environment supplies.' :
          'Enter the settings for '+open.service+' here. Only a saved version can take them from an environment.')
      }
      if (refused) throw Error(refused)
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
        const answer = await post<Review>(destination,versionPath(saved.reference)+'/review',{
          ...assignments(services,saved.definition),keepRunning:!!managed && keepRunning})
        if (!left()) setReview(answer)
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
          appPath:d.endpoint === 'http' ? d.path.trim() : null, container:{restart:d.restart,user:d.user.trim() || null,command:d.command,
            volume:d.volume.trim() || null, mountPath:d.mount.trim() || null, variables:d.variables}}
      })
      setReview(await post<Review>(client,'/review',{name:name.trim() || services[0].service, applicationId:base?.id,
        revision:base?.revision, services:body, connections:edges.map(e=>({...e,
          consumer:ids.get(e.consumer)!.service,provider:ids.get(e.provider)!.service}))}))
    } catch (reason) {
      if (!left()) setError(message(reason))
      else if (review) setLate('Version '+saved?.reference.version+' was not deployed. '+message(reason))
    }
    finally { setBusy(false) }
  }
  function closeReview() {
    setReview(undefined);setError('')
    if (deploying) return setup.current?.focus()
    // The canvas takes the focus from here. A form or an open file has no canvas.
    document.getElementById('workspace-main')?.focus({preventScroll:true})
    focusBlock()
  }
  function cancel() {
    // Without an image source there is no design to show.
    if (!sources.sources.length && !base && leave) return leave()
    if (!deploying) return select(base?.id)
    // The draft is still in this editor.
    document.getElementById('workspace-main')?.focus({preventScroll:true})
    onDesign?.(saved?.reference)
    focusBlock()
  }
  const nowhere = designOnly && !azure.length
  const lost = (!!wanted && !azurePlace || nowhere) && !cloud?.loading
  const runs = reachable.find(row=>row.environmentId===azurePlace?.id)
  const settledPlace = !picking && (runs || azurePlace?.id===cloud?.asked) && azurePlace
  // Later news about Azure never moves somebody to another place.
  useEffect(()=>{if (cloud?.asked) {setAzureId(cloud.asked);setPicking(false)}},[cloud?.asked])
  const pin = deploying && azureId===undefined && !!cloud && !cloud.loading && (!!wanted || !designOnly)
  useEffect(()=>{if (pin) setAzureId(wanted)},[pin])
  // Running services and one-off images have no version to deploy from.
  const versioned = reusable && !!onSetup && (!designOnly || azure.length>0) && !deploying && (canvas || !!saved)
  const actions = <div className="pa-actions">
    {versioned && <button className="primary" type="button" disabled={saving || inspecting || selected === 'resource' || !!editing}
      onClick={()=>void deploy()}>Deploy…</button>}
    {!designOnly && !versioned && <button className="primary" type="button" disabled={busy || unapplied || selected === 'resource' || !!editing || !!base && services.length === base.members.length}
      onClick={submit}>{busy ? review ? 'Deploying…' : 'Reviewing…' : review ? 'Deploy application' : 'Review deployment'}</button>}
    {reusable && !review && <button className={designOnly && !versioned ? 'primary' : 'secondary'} type="button" disabled={saving || busy || selected === 'resource' || !!editing || !!saved && !changed}
      onClick={()=>void save()}>{saving ? 'Saving…' : saved ? 'Save new version' : 'Save version'}</button>}
    {/* Back to editing is the only way out of a review of unsaved work, so nothing gets lost. The link above the design asks first. */}
    {review ? <button className="secondary" type="button" disabled={busy} onClick={closeReview}>Back to editing</button>
      : !canvas && <button className="secondary" type="button" disabled={busy} onClick={cancel}>Cancel</button>}
  </div>
  if (review && !deploying) return <Panel className="pc-review"><ReviewPlan app={review.application} target={review.target ?? sources.target} readiness={review.readiness} settings={review.settings}/>
    {error && <p role="alert" className="notice">{error}</p>}{actions}</Panel>
  if (!sources.sources.length && !deploying) return <Panel title="No authorized image sources"><p>Connect an image registry for this workspace.</p><button className="secondary" onClick={cancel}>Back</button></Panel>
  const clearedNotice = !!cleared && cleared.changed.length+cleared.gone.length>0 && <p role="status" className="notice">
    {cleared.changed.length>0 && <>Check the deployment inputs of {cleared.changed.join(', ')}. The file changed what they belong to, so some were cleared. </>}
    {cleared.gone.length>0 && <>The file no longer has {cleared.gone.join(', ')}, so the deployment inputs entered there were cleared. </>}
    <button type="button" className="pc-text" onClick={()=>setCleared(undefined)}>Dismiss</button></p>
  const targetNotes = <>
      {environment && <small>Services share a private network in {environment.name}. {environment.assigned ? '' : 'Review the first Docker association before deploying.'}</small>}
      {saved && targets.length>1 && services.some(d=>d.mount) && <small>Kubernetes is unavailable for versions with storage mounts.</small>}
      {cluster && <small>Internal access only. Images and connections follow the saved version. Database access comes from this namespace.</small>}
      {confirmRecovery && <label className="pa-check pc-recovery"><input type="checkbox" checked={keepRunning}
        onChange={e=>setKeepRunning(e.target.checked)}/> Keep services running on Kubernetes
        <small>Required for this target. Replace lost Pods and restart stopped services for this deployment only. Saved restart settings stay unchanged.</small>
      </label>}
  </>
  if (addingTemplate && templates && !deploying) return <AddTemplate calls={templates} organization={client.root} servers={chosen.flatMap(d=>d.requirement && d.resourceKind ? [{name:d.requirement,kind:d.resourceKind}] : [])}
    label={kind=>providerLabel(kind,sources)} close={()=>{addTemplates(false);focusBlock()}} read={readTemplate} add={addTemplate}/>
  const stop = <button className="secondary" type="button" disabled={busy || saving} onClick={cancel}>Cancel</button>
  const unsaved = !saved || changed
  const next = ((onTop ?? saved?.reference)?.version ?? 0)+1
  const inputs = services.filter(d=>d.resourceKind || d.mount || d.variables.some(v=>v.secret && !v.password))
  const place = <>
    {lost && <p role="alert" className="notice">{cloud?.failed ? 'Azure can’t be reached now. Try again, or choose another place.' : nowhere ? 'There is no environment left to deploy to. Your design stays as it is.' : 'That environment is no longer available. Choose another one.'}</p>}
    {nowhere ? null : settledPlace ? <ChosenPlace name={settledPlace.name} note={'Azure · '+(runs?.current ? 'v'+runs.current.version.version+' runs here' : 'Nothing runs here yet')}
        change={azure.length>1 || !designOnly ? ()=>setPicking(true) : undefined}/>
      : <DestinationPicker targets={targets} azure={azure} local={!designOnly} fallback={sources.target} target={azurePlace ? 'azure' : lost || designOnly ? '' : target} environment={azurePlace?.id ?? environmentId} owner={owner}
        storage={services.some(d=>d.mount)} choose={changeDestination}/>}
    {!settledPlace && !designOnly && (targets.length>1 || environments.length>0) && services.some(d=>d.resource || d.volume || d.variables.some(v=>v.secret && v.value)) &&
      <small>Choosing another place outside Azure clears deployment secrets, storage and server choices.</small>}
  </>
  const compare = conflict && <p><button type="button" className="pc-text" onClick={()=>{
    if (deploying) onDesign?.(saved?.reference)
    void (code ? compareNewest() : openCode().then(compareNewest))
  }}>Compare with the newest version</button></p>
  const problem = error && <><p role="alert" className="notice">{error}</p>{compare}</>
  const begins = (where='') => cloud?.failed ? {text:'Starting the deployment'+where+', status unknown',tone:'wait' as const} : {text:'Starting the deployment'+where,tone:'busy' as const}
  const news = progress ? headline(progress) : starting ? begins() : undefined
  if (deploying) ended.current = progress && !progress.busy ? progress.environmentId : ''
  // Only what was deployed from this version can be fixed or tried again here.
  const mine = progress?.operation.action==='Deploy' && progress.operation.version?.version===saved?.reference.version
  const failed = mine && progress.operation.status==='Failed' ? progress.operation.services.find(s=>s.state==='Failed')?.service : undefined
  const culprit = failed && services.find(s=>(s.requirement || s.service)===failed)
  const afresh = progress && <button className="secondary" type="button" onClick={()=>forget(progress.environmentId)}>{'Deploy version '+(unsaved ? next : saved.reference.version)}</button>
  const elsewhere = progress && <button className={progress.address && progress.operation.status!=='Failed' ? 'secondary' : 'primary'} type="button" onClick={()=>cloud!.operate(progress)}>See how it runs</button>
  // With the panel closed, a button for each place says how it goes there.
  const chips = azure.flatMap(({id:place,name})=>{
    const row = going.find(row=>row.environmentId===place)
    if (!row && !waiting(place)) return []
    const where = azure.length>1 ? ' in '+name : ''
    return [{place,...row ? headline(row,where) : begins(where),count:row?.busy ? healthy(row) : ''}]
  })
  const panel = deploying && <DeployPanel title={news ? <><Dot tone={news.tone}/>{news.text}</> : 'Deploy version '+(unsaved ? next : saved.reference.version)} heading={setup} busy={busy || saving} close={cancel}>
    {review ? <>
      <ReviewPlan app={review.application} target={review.target ?? sources.target} readiness={review.readiness} settings={review.settings}/>{problem}
      <div className="pc-foot pa-actions"><button className="primary" type="button" disabled={busy} onClick={submit}>{busy ? 'Deploying…' : 'Deploy application'}</button>
        <button className="secondary" type="button" disabled={busy} onClick={closeReview}>Back to inputs</button>{stop}</div>
    </> : cloud?.loading ? <><p role="status">Checking Azure…</p><div className="pc-foot pa-actions">{stop}</div></>
    : progress ? <>{place}<AzureProgress row={progress} picked={output.open ? output.service : undefined} pick={output.row && listen}/>
      {narrow && output.open && output.row && <section className="pc-fields" aria-label="Output"><h3>Output of {output.service}</h3><OutputLines of={output}/></section>}
      <div className="pc-foot pa-actions">
        {progress.busy ? <><button className="secondary" type="button" onClick={cancel}>Keep designing</button><small>It continues, also when you leave.</small></>
        : progress.operation.status==='Failed' ? <>
          {culprit && <button className="primary" type="button" onClick={()=>{fixing.current=culprit.key;cancel()}}>Fix {failed}</button>}
          {mine ? <button className={culprit ? 'secondary' : 'primary'} type="button" onClick={()=>forget(progress.environmentId)}>Try again</button> : <>{elsewhere}{afresh}</>}</>
        : <>{progress.address && <a className="primary" href={progress.firstPage} target="_blank" rel="noreferrer">Open app ↗</a>}
          {elsewhere}{(!mine || unsaved) && afresh}</>}
      </div></>
    : starting ? <>{place}<p role="status">The first step shows here in a moment.</p>
      <div className="pc-foot pa-actions"><button className="secondary" type="button" onClick={cancel}>Keep designing</button></div></>
    : unsaved ? <>{place}
      <p className="notice">{saved ? <>You have unsaved changes. They become version {next} when you continue.</> : 'This design becomes version 1 when you continue.'} Go back and nothing is saved.</p>{problem}
      <div className="pc-foot pa-actions"><button type="button" className="primary" disabled={saving} onClick={()=>void save(true)}>{saving ? 'Saving…' : 'Save version '+next+' and review'}</button>{stop}</div>
    </> : lost || designOnly && !azurePlace ? <>{place}<div className="pc-foot pa-actions">{stop}</div></>
    : needs.some(pending) ? <>{place}<p role="status">Go back to the design to resolve missing connections before deployment.</p><div className="pc-foot pa-actions">{stop}</div></>
    : azurePlace ? <>{place}
      <AzureReview key={azurePlace.id+saved.reference.version} root={client.root} token={client.token} organization={organization} version={saved.reference} place={azurePlace}
        secrets={azureSecrets[azurePlace.id] ?? {}} type={(secret,value)=>setAzureSecrets(all=>({...all,[azurePlace.id]:{...all[azurePlace.id],[secret]:value}}))}
        seen={setAzureReview} setBusy={setBusy} deployed={change=>{
          // These values are in the Key Vault now.
          setAzureSecrets(all=>({...all,[azurePlace.id]:{}}))
          setLate('')
          setFollows(all=>({...all,[azurePlace.id]:{id:change.id,since:change.requestedAt}}))
          cloud!.deployed()
        }}
        refused={reason=>setLate('Version '+saved.reference.version+' was not deployed to '+azurePlace.name+'. '+reason)}
        settled={()=>{if (document.activeElement===document.body) setup.current?.focus()}} cancel={stop}/>
    </> : <>{place}
      <div className="pc-fields pd-notes">{targetNotes}</div>
      {clearedNotice}
      {inputs.length>0 && <section className="pc-fields" aria-label="Deployment inputs">
        <h3>Deployment inputs</h3><small>These choices stay with this deployment. The saved version stays unchanged.</small>
        {inputs.map(row=>{
          const update=(patch:Partial<Draft>)=>change(patch,row.key)
          return <div key={row.key} className={row.resourceKind && 'pc-fields pa-input-group'} data-service={row.requirement ?? row.service}>{!row.resourceKind ? <ServiceEditor deploymentOnly about={name=>explained(saved.origin,row.service,name)} grants={grants} sources={sources.sources} client={client}
              draft={row} metadata={match(row,catalog)?.metadata} change={update}/>
            : cluster ? <ClusterDatabase row={row} named={edges.filter(e=>e.provider===row.key && e.binding?.into).map(e=>label(e.consumer))[0]} choices={databases} requirement={needs.find(r=>r.provider===row)} change={update}/>
            : <AssignResource row={row} environmentId={environmentId} root={client.root} saved={saved} items={scopedItems} change={update}/>}</div>
        })}
      </section>}
      {services.some(d=>d.variables.some(v=>!v.secret)) && <a className="pc-text" target="_blank" rel="noreferrer"
        href={workspaceHref({...readWorkspaceLocation(),runtimeApplication:valuesRoute(saved.reference.id)})}>Environment values ↗</a>}
      <div className="pa-preflight" role="status">{missing.length ? <>
        <strong>Still needed</strong>{missing.map(m=><div key={m.label}>{m.label}</div>)}
      </> : confirmRecovery && !keepRunning ? 'Confirm the restart policy to continue.' : 'Inputs complete. Review before deploying.'}</div>
      {problem}
      <div className="pc-foot pa-actions"><button className="primary" type="button" disabled={busy || !!missing.length || !!confirmRecovery && !keepRunning} onClick={submit}>{busy ? 'Reviewing…' : 'Review deployment'}</button>{stop}</div>
    </>}
  </DeployPanel>
  const editor = current && <ServiceEditor designOnly={designOnly} savable={reusable} metadata={match(current,sources.composer??[])?.metadata} key={current.key} grants={grants} cluster={cluster} sources={sources.sources} draft={current} client={client} change={change}
    locked={!!fixed} remove={!fixed && canvas && !(services.length===1 && pristine(current)) ? () => remove(current) : undefined}
    connect={chosen.length>1 && consumers.includes(current) ? ()=>connect() : undefined}/>
  return <fieldset ref={frame} className="pc-compose" data-deploying={deploying || undefined} disabled={busy || saving || inspecting}>
    <div className="pa-row pc-top">
      <label>Application name<input className="field" placeholder={services[0]?.service || 'Defaults to service name'} disabled={!!base || !!code || deploying} value={name} onChange={e => setName(e.target.value)}/></label>
      {reusable && <div className="pc-version">
        {saved && <strong role="status">{changed ? 'Editing version ' : 'Saved version '}{saved.reference.version}</strong>}
      </div>}
      {!versioned && !designOnly && !deploying && <span className="pc-target"><EntityIcon kind="target" size={24}/>{sources.target}</span>}
      {reusable && canvas && !deploying && <div className="pa-tabs" role="group" aria-label="View">
        <button type="button" aria-pressed={!code} disabled={!!editing || selected==='resource'} onClick={()=>{if (code) void openCanvas()}}>Canvas</button>
        <button type="button" aria-pressed={!!code} disabled={!!editing || selected==='resource'} onClick={()=>{if (!code) void openCode()}}>Code</button></div>}
      {!deploying && saved && chips.map(({place,text,tone,count})=><button key={place} type="button" className="secondary pd-chip" data-tone={tone}
        onClick={()=>onSetup?.(saved.reference,place)}><Dot tone={tone}/>{text}{count && <span className="pd-count">· {count}</span>}</button>)}
      <span className="sr-only" role="status">{!deploying && chips.map(chip=>chip.text).join('. ')}</span>
      {canvas && !deploying && actions}
    </div>
    {!code && refused && refused!==error && <p role="alert" className="notice">{refused}</p>}
    {error && !code && !deploying && !(canvas && activeNeed) && <p role="alert" className="notice">{error}</p>}
    {late && <p role="status" className="notice">{late} <button type="button" className="pc-text" onClick={()=>{document.getElementById('workspace-main')?.focus({preventScroll:true});setLate('')}}>Dismiss</button></p>}
    {!deploying && clearedNotice}
    {onTop && <p role="status" className="notice">Your next save follows version {onTop.version}.{' '}
      <button type="button" className="pc-text" disabled={saving} onClick={()=>setOnTop(undefined)}>Follow version {saved!.reference.version} again</button></p>}
    {!deploying && compare}
    {newer && !deploying && <section className="pc-fields pa-newer" aria-label="Newer version">
      <h2>What your file changes in version {newer.latest.version}</h2>
      <p>Lines with − are in version {newer.latest.version} and not in yours. Change your file below until this is what you want.</p>
      <Difference before={newer.text} after={code?.text ?? ''} label={'Changes to version '+newer.latest.version}/>
      {onTop?.version!==newer.latest.version && <div className="pa-actions"><button type="button" className="secondary" onClick={()=>{setOnTop(newer.latest);setError('')}}>Save mine after version {newer.latest.version}</button></div>}
    </section>}
    {code && !deploying ? <div className="pc-code"><CodeFile label="Application file" name={fileName(name || 'application')} text={code.text}
      setText={text=>{setCode({...code,text});setError('')}} error={error} busy={saving}/>
      {(code.before || code.text!==(code.applied || STARTER)) && <button type="button" className="pc-text" disabled={saving} onClick={discardCode}>Discard file changes</button>}
      <small>Settings and secret names are in the file. Secret values, volumes and servers are not. A setting without a value has to be filled in per environment.</small></div>
    : canvas || deploying ? <div className="pc-flex" data-inspecting={!!selected && !deploying || undefined}>
      {!deploying && <Palette items={base || editing ? [] : paletteItems(catalog,cluster ? [] : sources.databaseProviders ?? [],builds)} checking={inspecting}
        add={item=>void addItem(item)} actions={[
          {label:'+ Add image',run:addImage},
          ...templates && !base && !editing ? [{label:'+ Add template',run:()=>{choose('');addTemplates(true)}}] : [],
          ...!cluster && sources.databaseProviders?.length && unbound.length ? [{label:'Add resource',run:()=>{
            setResourceConsumer(current && unbound.includes(current) ? current.key : unbound[0].key);choose('resource')}}] : [],
          ...!saved && !designOnly ? [{label:'Use existing',run:()=>choose('existing')}] : [],
          ...chosen.length>1 && consumers.length ? [{label:'Connect',run:()=>connect()}] : [],
          ...!base && !editing && sources.composerRevision ? [{label:'Image catalog',run:()=>showLibrary(true)}] : [],
        ]}/>}
      {library && !deploying && <ImageCatalog client={client} sources={sources} owner={!!owner} close={()=>showLibrary(false)}
        changed={next=>{setCatalog(next);choose('')}} add={d=>addChoice(d)}/>}
      <div className="pc-board" ref={board}>
      {!deploying && <Needs items={needs} catalog={catalog} rows={services} choose={choose} connect={addChoice}/>}
      <ServiceGraph nodes={nodes} edges={graph} select={deploying ? show : choose} selection={activeNeed?.row.key ?? heard ?? selected} chooseEdge={i=>{
          if (deploying) return setSelected('link-'+i)
          const input=needs.find(r=>label(r.row.key)===graph[i].consumer && r.need.host===graph[i].variable)
          if (input) choose(needKey(input))
          else link(i)
        }}
        active={activeNeed && !activeNeed.provider ? needKey(activeNeed) : undefined}
        layout={layout} move={base || deploying ? undefined : next=>setLayout(all=>({...all,...next}))} link={deploying ? undefined : linkNodes} connectFrom={connect}
        add={busy || saving || inspecting || deploying ? undefined : (key,at)=>{
          const item=paletteItems(catalog,sources.databaseProviders ?? [],builds).find(i=>i.key===key)
          if (item) void addItem(item,at)
        }}
        empty={<div className="pc-empty"><EntityIcon kind="blueprint" size={56}/><h2>Drag a service here to start</h2>
          <p>Pick a service you built, a database or any container image. Packboat fills in what it knows.</p></div>}/>
      {undo && !deploying && <div className="pc-undo" role="status"><span>Removed {undo.row.requirement || undo.row.service || 'the new service'}.</span>
        <button type="button" className="pc-text" onClick={restoreRemoved}>Undo</button></div>}
      {unplaced && <div className="pc-undo" role="status"><span>The new positions were not saved.</span>
        <button type="button" className="pc-text" onClick={()=>{retry(n=>n+1);focusBlock()}}>Try again</button></div>}
      <small className="pc-help">{compositionSize(chosen)} · {pairs} connection{pairs !== 1 && 's'}{!deploying && <span className="pc-drag-help"> · {base ? '' : 'Drag a block to move it. '}Drag a round handle to connect.</span>}</small>
      {!(narrow && deploying) && <OutputDrawer of={output}/>}
      </div>
      {panel}
      {selected && !deploying && <div className="pc-inspector">
        <button type="button" className="pb-tool pc-close" aria-label="Close details" title="Close details" onClick={()=>{const key=activeNeed?.row.key ?? editing?.consumer ?? selected;choose('');focusBlock(key)}}><Icon name="close"/></button>
        {activeNeed && error && <p role="alert" className="notice">{error}</p>}
        {activeNeed ? <ProviderPicker item={activeNeed} rows={services} catalog={catalog} connect={addChoice}
          close={()=>choose(activeNeed.row.key)} disconnect={disconnectNeed}/> : selected === 'resource' ? <ResourcePicker refuse={(consumer,kind)=>unusable(ids.get(consumer),kind,sources)} designOnly={later && !base} allowDeferred={!base} consumers={unbound} initial={resourceConsumer} services={services} items={scopedItems}
          providers={sources.databaseProviders} cancel={() => choose(resourceConsumer)} accept={(row,edge) => {
            if (!ids.has(row.key)) setServices([...services,row])
            setEdges([...edges,edge]);choose('link-'+graph.length)
          }}/> : current?.resourceKind ? <div className="pc-fields">
            {current.requirement && later ? <>
              <h3>{current.requirement} · {current.image}</h3>
              <small>Choose the server for this requirement when you deploy.</small></> :
             current.requirement ? <AssignResource row={current} environmentId={environmentId} root={client.root} saved={changed ? undefined : saved} items={scopedItems} change={change}/> : <>
            <h3>{current.service}</h3><span>{current.image} · {current.launchId && !fixed?.owned ? 'Shared database server' : 'Dedicated database server'}</span>
            <small>Private network · Persistent storage</small></>}
            {!fixed && <button type="button" className="secondary" onClick={() => remove(current)}>Remove service</button>}
          </div> : selected === 'existing' ? <div className="pc-fields">
          <h3>Use an existing service</h3><small>Shared services keep their current settings and stay running on removal.</small>
          {!available ? <p>Loading services…</p> : !available.length ? <p>No other services are running.</p> :
            available.map(s => <button type="button" className="pa-choice" key={s.launchId} onClick={() =>
              add({...fresh(),service:s.serviceName,launchId:s.launchId,image:s.image})}><EntityIcon kind="deployment"/><span><strong>{s.serviceName}</strong><small>{s.image}</small></span></button>)}
        </div> : editing ? <div className="pc-fields">
          <h3>Connection</h3>
          <label>Consumer<select className="field" value={editing.consumer} onChange={e => setEditing({...editing,consumer:e.target.value})}>
            {consumers.map(d => <option value={d.key} key={d.key}>{label(d.key)}</option>)}</select></label>
          <label>Connect to<select className="field" value={editing.provider} onChange={e => setEditing({...editing,provider:e.target.value,port:Number(ids.get(e.target.value)?.port) || null})}>
            {(index<0 ? chosen : ordinary).map(d => <option disabled={d.key === editing.consumer} key={d.key} value={d.key}>{label(d.key)}</option>)}</select></label>
          {ids.get(editing.provider)?.resourceKind ? <>
            <small>Packboat creates a separate database and account, and fills in the variables for {label(editing.consumer)}.</small>
            <div className="pa-actions"><button type="button" className="primary" onClick={() => linkNodes(editing.consumer,editing.provider)}>Apply connection</button>
              <button type="button" className="pc-text" onClick={() => discard(editing)}>Discard</button></div>
          </> : <>
          <label>Consumer variable<input className="field" placeholder="SERVICE_HOST" value={editing.variable} onChange={e => setEditing({...editing,variable:e.target.value})}/></label>
          <div className="pc-two"><label>Value<select className="field" value={editing.format} onChange={e => setEditing({...editing,format:e.target.value as Edge['format']})}>
            <option value="host">Host</option><option value="port">Port</option><option value="host-port">Host and port</option>
            <option value="http">HTTP URL</option><option value="https">HTTPS URL</option><option value="tcp">TCP URL</option></select></label>
            <label>Internal port<input className="field" type="number" min="1" max="65535" placeholder={editing.format === 'host' ? 'Optional' : 'Required'}
              value={editing.port ?? ''} onChange={e => setEditing({...editing,port:Number(e.target.value) || null})}/></label></div>
          <div className="pc-info">Inside {label(editing.consumer)}<code>{editing.variable || 'VARIABLE'}={address(resolve(editing))}</code></div>
          <small>The provider starts first. This connection stays on the workspace network.</small>
          <div className="pa-actions"><button type="button" className="primary" onClick={() => saveEdge(editing)}>Apply connection</button>
            {index>=0 && <button type="button" className="pc-text" onClick={() => {setEdges(edges.filter((_,i) => i !== index-old.length));discard(editing)}}>Disconnect</button>}
            <button type="button" className="pc-text" onClick={() => discard(editing)}>Discard</button></div></>}
        </div> : index>=0 && graph[index]?.binding ? <div className="pc-fields">
          <h3>{graph[index].consumer} → {graph[index].provider}</h3>
          <span>Database · {graph[index].binding?.scope}</span><small>Scoped account · Credentials generated on deployment</small>
          <code>{graph[index].binding?.into ? 'Settings · '+Object.values(graph[index].binding!.into!).filter(Boolean).join(', ') : 'Variable prefix · '+graph[index].binding?.prefix}</code>
          {index<old.length ? graph[index].binding?.connectionString && <code>Connection string · {graph[index].binding?.connectionString}</code> :
            ids.get(edges[index-old.length].provider)?.resourceKind === 'postgresql' && <><label>Connection string setting
              <input className="field" placeholder="Optional" value={edges[index-old.length].binding?.connectionString ?? ''} onChange={e => {
                const edge = edges[index-old.length], connectionString = e.target.value || undefined
                setEdges(edges.map(other => other === edge ? {...edge,binding:{...edge.binding!,connectionString}} : other))
              }}/></label>
            <small>For a program that reads one complete connection string, such as Orchard Core.</small></>}
          {index>=old.length && <button className="secondary" type="button" onClick={() => {
            const edge = edges[index-old.length]
            setEdges(edges.filter(e => e !== edge));discard(edge)
          }}>Disconnect resource</button>}
        </div> : index>=0 ? <p>Existing connection · {graph[index]?.consumer} → {graph[index]?.provider}</p> : editor}
      </div>}
    </div> : <div className="pc-quick">{editor}
      {needs.some(pending) && <button className="secondary" type="button" onClick={()=>{setCanvas(true);choose(needKey(needs[0]))}}>
        Choose provider for {needs[0].need.name}</button>}
      <button className="pc-text" type="button" onClick={() => setCanvas(true)}>Open on canvas to add services →</button>
      {actions}</div>}
  </fieldset>
}
