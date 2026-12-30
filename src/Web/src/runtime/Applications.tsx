import { useEffect, useRef, useState } from 'react'
import { request, type Organization } from '../api'
import { EmptyState, Panel } from '../design/Primitives'
import { useSignalMotion } from '../design/HealthSignals'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { useLeaving } from '../workspace/LeaveQuestion'
import type { RuntimeSources } from './registryImage'
import './applications.css'

import { LocalWebsites, type Directory } from './LocalWebsites'
import { ApplicationImport } from './ApplicationImport'
import { ApplicationHeader } from './ApplicationHeader'
import { ApplicationList, badge, NotRunning } from './ApplicationList'
import { VersionEditor } from './VersionEditor'
import { EnvironmentSecrets } from './EnvironmentSecrets'
import { EnvironmentSettings } from './EnvironmentSettings'
import { azurePlace, azureStatus, azureVersion, leftBehind, useAzure } from './azurePlaces'
import { AzureOperate } from './AzureOperate'
import { EnvironmentValues } from './EnvironmentValues'
import { azureTarget, deployRoute, operateRoute, versionPath, versionRoute, type Coverage, type SavedDefinition, type VersionRef, type VersionSummary } from './definitions'
import { accessLabel, MemberFacts } from './ApplicationComposer'
import { templateCalls } from '../templates/templateApi'
import { Resources, BindingInspector } from './Resources'
import { ServiceGraph, type Layout } from './ServiceGraph'
import { imageKind, resourceKind } from './serviceKind'
import { CreateApplication } from './examples/Starters'
import { address, compositionSize, connections, post, message, received, type Observation, type Client, type Receipt, type Target } from './application'

type Navigation = { navigate: (next: WorkspaceLocation) => void; organization: Organization }
type Action = 'remove' | 'ungroup' | 'recover'

export default function Applications({ organization, route, token, navigate, webServers }: Navigation & { route: WorkspaceLocation; token: string; webServers?:boolean }) {
  const root = '/api/orgs/' + organization.id + '/runtime'
  const templates = templateCalls(organization, token)
  const [sources, setSources] = useState<RuntimeSources>()
  const [web,setWeb]=useState<Directory>()
  const [all, setItems] = useState<Observation[]>()
  const [targets,setTargets] = useState<Target[]>([])
  const [targetError,setTargetError] = useState('')
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [removing, setRemoving] = useState<string>()
  const [versions,setVersions] = useState<VersionSummary[]>()
  const [versionsError,setVersionsError] = useState('')
  const [coverage,setCoverage] = useState<Coverage>()
  const [draft,setDraft] = useState(false)
  // Where a deployment just began. The next answer about Azure shows it.
  const [started,setStarted] = useState('')
  // Older links name a list for each task, or a gallery. They open the one list, and the canvas.
  // A design without a version has the panel at an address of its own.
  const unsaved = /^(compose|image)-deploy$/.exec(route.runtimeApplication ?? '')?.[1]
  const id = ['design','deploy','operate','azure'].includes(route.runtimeApplication ?? '') ? undefined : route.runtimeApplication === 'gallery' ? 'compose' : unsaved ?? route.runtimeApplication
  const library = route.view === 'applications' && !id
  const [,inAzureVersion,asked] = azureTarget(id) ?? []
  const opened = /^([a-f0-9-]{36})-([1-9][0-9]*)$/.exec(inAzureVersion ?? /^(?:version|deploy)-(.+)$/.exec(id ?? '')?.[1] ?? '')
  const reference:VersionRef|undefined = opened ? {id:opened[1],version:Number(opened[2])} : undefined
  const [,operating,place] = /^operate-([a-f0-9-]{36})(?:-in-([a-f0-9-]{36}))?$/.exec(id ?? '') ?? []
  const items = all?.filter(o => !o.receipt.application.resourceOnly)
  const values = /^values-([a-f0-9-]{36})$/.exec(id ?? '')?.[1]
  const deploying = !!unsaved || !!id?.startsWith('deploy-') || !!inAzureVersion
  const editing = id?.startsWith('extend-') ? id.slice(7) : undefined
  const version = deploying && !unsaved || !!id?.startsWith('version-')
  const secrets = id?.startsWith('secrets-')
  const settings = id?.startsWith('settings-')
  const creating = id === 'requirements' || secrets || settings || !!values || version || id === 'new' || id === 'image' || id === 'compose' || !!editing
  // Composing and saving need only a registry. Everything else on this page needs a deployment target.
  const designing = id === 'compose' || !!values || version || !!operating
  const location = (runtimeApplication?: string): WorkspaceLocation => ({ view:'applications', organization:organization.id, runtimeApplication })
  const {leave,question:leaveQuestion} = useLeaving(draft,route.view+' '+id,navigate)
  const loaded = useRef(false)
  const azure = useAzure(root,!!sources?.azure && route.view === 'applications',refresh)
  const select = (value?: string) => { setItems(undefined); navigate(location(value)); setRefresh(x => x + 1) }

  useEffect(() => {
    const controller = new AbortController()
    const {signal} = controller
    let timer: ReturnType<typeof setTimeout>
    async function read() {
      try {
        const access = await request<RuntimeSources>(root + '/sources', { signal })
        if (values && access.canManage) {
          // Values belong to the saved application. Don't wait for the runner.
          if (signal.aborted) return
          setSources(access);setCoverage('editor');setTargetError('');setError('')
          return
        }
        const observe = access.enabled
        let available:Target[] = []
        let warning = ''
        let lost = false
        let partial = false
        const groups = observe ? await request<Observation[]>(root + '/applications', { signal }).catch(reason => {
          // Designs stay available while the runner can't be reached.
          if (!((library || designing) && access.canManage || access.azure && (library || operating))) throw reason
          lost = true
          warning = 'Running applications could not be checked. Their status is unknown.'
          return []
        }) : []
        if (observe && !lost && (route.view === 'applications' || route.view === 'resources')) {
          try {
            const known = await request<Target[]>(root+'/applications/targets',{signal})
            available = known.filter(t=>t.enabled)
            if (available.length<known.length) {
              partial = true
              const lostNames = known.filter(t=>!t.enabled).map(t=>t.name).join(', ')
              if (route.view==='applications' && (!creating || version)) warning = lostNames+' could not be reached. '+(version ? 'You can deploy there once it answers.' : 'Applications there are not listed.')
            }
            if (!creating || version) for (const env of available.find(t=>t.id==='local-docker')?.environments ?? []) {
              if (!env.assigned) continue
              if (!env.compatible) {
                partial = true
                if (!creating && route.view==='applications') warning = env.name+' is connected to a different Docker engine. Its applications are not listed.'
                continue
              }
              try {
                const rows = await request<Observation[]>(root+'/applications?environmentId='+env.id,{signal})
                groups.push(...rows.map(row=>({...row,target:{id:'local-docker',name:env.name+' · Local Docker',enabled:true}})))
              } catch {partial=true;warning='Some environment deployments could not be checked. Their status is unknown.'}
            }
            if (!creating && route.view === 'applications') for (const target of available.filter(t=>t.id !== 'local-docker')) {
              const rows = await request<Observation[]>(root+'/applications?target='+encodeURIComponent(target.id),{signal})
              groups.push(...rows.map(row=>({...row,target})))
            }
          } catch { partial = true; warning = 'Some deployment targets could not be checked. Their status is unknown.' }
        }
        let directory:Directory|undefined
        if (observe && !lost && route.view==='applications' && !creating) {
          try { directory=await request<Directory>(root+'/applications/websites',{signal}) }
          catch { warning='Website status is unavailable. Check the local runner.' }
        }
        if (signal.aborted) return
        setWeb(directory)
        setTargets(available)
        setTargetError(warning)
        setSources(access)
        setCoverage(creating ? 'editor' : lost || partial ? 'partial' : 'complete')
        setItems(groups)
        setError('')
        loaded.current = true
        if (observe && !creating)
          timer = setTimeout(read, groups.some(g => ['Deploying', 'Removing', 'Changing'].includes(g.status)) ? 1200 : 5000)
      } catch (reason) {
        if (signal.aborted) return
        // Someone may be typing in the editor. Keep it open and say what failed.
        if (creating && loaded.current) setTargetError(message(reason))
        else setError(message(reason))
      }
    }
    void read()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [root, refresh, creating, designing, version, !!values, route.view, library])

  useEffect(() => {
    if (!sources?.canManage || route.view !== 'applications') return
    const controller = new AbortController()
    request<VersionSummary[]>(root+'/applications/definitions',{signal:controller.signal})
      .then(rows => {setVersions(rows);setVersionsError('')})
      .catch(reason => {if (!controller.signal.aborted) setVersionsError(message(reason))})
    return () => controller.abort()
  },[root,sources?.canManage,route.view,id,refresh])

  useEffect(() => {
    if (removing && items && !items.some(o => o.receipt.application.id === removing)) {
      setRemoving(undefined)
      if (id === removing) navigate({view:'applications', organization:organization.id})
    }
  }, [removing, items, id, navigate, organization.id])

  const running = operating && !place ? items?.filter(item => item.receipt.application.definition?.id === operating) : undefined
  const selected = running ? running[0] : id ? items?.find(item => item.receipt.application.id === (editing ?? id)) : undefined
  const definition = reference?.id ?? operating ?? values ?? selected?.receipt.application.definition?.id
  const history = versions?.filter(v=>v.id===definition).sort((a,b)=>b.version-a.version) ?? []
  const siblings = items?.filter(item => definition && item.receipt.application.definition?.id === definition) ?? []
  const inAzure = azure.applications.filter(row => row.definitionId === definition)
  const removed = azure.removed.filter(row => row.definitionId === definition)
  const operated = !operating || selected ? undefined : place ? inAzure.find(row => row.environmentId === place) : inAzure[0]
  // The answer to a deployment can come after its row, or while somebody looks at another application.
  const arrived = azure.applications.some(row => operateRoute(row.definitionId,row.environmentId) === started)
  useEffect(()=>{if (arrived) setStarted('')},[arrived])
  // An open draft stays when the last environment disappears. The panel says that the place is gone.
  const deployable = !!sources?.enabled || azure.environments.length > 0 || draft
  const connected = !!sources?.enabled || !!sources?.azure
  // This page can't see what a web server runs.
  const known = (sources?.enabled ? coverage==='complete' : !webServers) && !azure.failed && !azure.loading
  const named = version || !!operating || !!values || !creating && !!id
  const missing = version && !reference || (!!operating && !!items && !selected || !!values) && !!versions && !history.length
  const environments = targets.find(t=>t.id==='local-docker')?.environments?.filter(e=>e.assigned && e.compatible) ?? []
  const destination = selected?.receipt.application.environment?.id ?? environments[0]?.id
  if (route.view === 'resources') return <Resources organization={organization.id} navigate={navigate} client={{root,token}}
    environments={targets.find(t=>t.id==='local-docker')?.environments ?? []} owner={organization.role==='Owner'}
    sources={sources} items={all} error={error || targetError} refresh={() => setRefresh(x => x+1)}/>
  return <section className="pb-applications" aria-label="Applications">
    {named ? <ApplicationHeader view={values ? 'values' : version ? 'design' : 'operate'} location={location} navigate={navigate} leave={leave}
      canManage={!!sources?.canManage} version={reference ?? history[0] ?? selected?.receipt.application.definition}
      name={history.find(v=>v.version===reference?.version)?.name ?? selected?.receipt.application.name ?? history[0]?.name ?? inAzure[0]?.name ?? 'Application'}>
        {!version && !values && sources?.canManage && organization.role==='Owner' && selected?.receipt.application.environment && destination && <div className="pa-actions">
          <WorkspaceLink className="secondary" route={location('secrets-'+destination)} navigate={navigate}>Shared secrets</WorkspaceLink>
          <WorkspaceLink className="secondary" route={location('settings-'+destination)} navigate={navigate}>Shared settings</WorkspaceLink>
        </div>}
      </ApplicationHeader>
    : <header className="pa-row pc-heading"><div>
      {creating && <WorkspaceLink route={location(editing)} navigate={leave} className="pc-text">← {editing ? 'Application' : 'Applications'}</WorkspaceLink>}
      <h1>{id === 'requirements' ? 'Import requirements' : secrets ? 'Shared secrets' : settings ? 'Shared settings' : editing ? 'Extend '+(selected?.receipt.application.name ?? 'application') : id === 'image' ? 'Deploy an image' :
        id === 'new' ? 'Create application' : creating ? 'New application' : 'Applications'}</h1>
      {!id && <p>Services that run together. Open one to design, deploy or check on it.</p>}
    </div>
      {!id && sources?.canManage && <WorkspaceLink route={location('compose')} navigate={navigate} className="primary">New application</WorkspaceLink>}
    </header>}
    {leaveQuestion}
    {targetError && <p className="notice" role="status">{targetError}{creating && <> <button className="pc-text" onClick={() => setRefresh(x => x+1)}>Retry</button></>}</p>}
    {azure.failed && (!id || deploying || operating) && <p className="notice" role="status">Azure could not be checked. Its status is unknown. <button className="pc-text" onClick={() => setRefresh(x => x+1)}>Retry</button></p>}
    {operated && versionsError && <p className="notice" role="status">The saved versions could not be read, so you can’t deploy from here now. <button className="pc-text" onClick={() => setRefresh(x => x+1)}>Retry</button></p>}
    {error ? <div role="alert" className="notice">{error} <button className="secondary" onClick={() => setRefresh(x => x+1)}>Retry</button></div>
      : values && sources?.canManage && !missing ? <EnvironmentValues key={id} onDraft={setDraft} client={{root,token}} id={values} organization={organization.id} navigate={navigate}/>
      : missing ? <EmptyState title="Application unavailable">Check the link or return to the list.</EmptyState>
      : !sources || !items || !creating && coverage==='editor' ? <p role="status">Loading applications…</p>
      : !sources.enabled && !(sources.canManage && (!id || designing) || sources.azure && (!id || operating))
        ? <EmptyState icon="target" title="Local Docker is unavailable">
          {sources.canManage ? 'This page needs a local runner. You can still design applications and save versions.' : 'Connect a local runner to manage applications.'}
        </EmptyState>
      : creating && !sources.canManage ? <EmptyState title="Deployment access required">Ask a workspace owner to deploy an application.</EmptyState>
      : !id ? !versions && sources.canManage ? versionsError
          ? <div role="alert" className="notice">{versionsError} <button className="secondary" onClick={() => setRefresh(x => x+1)}>Retry</button></div>
          : <p role="status">Loading applications…</p>
        : <ApplicationList azure={azure} webServers={webServers} sources={sources} items={items} complete={known} versions={versions}
          websites={web && <LocalWebsites key={root} directory={web} client={{root,token}} items={items} manage={sources.canManage}
            refresh={updated=>{if(updated) setWeb(updated); setRefresh(x=>x+1)}}/>}
          destination={organization.role==='Owner' && sources.canManage ? destination : undefined} location={location} navigate={navigate}/>
      : (deploying && !deployable || operating && !selected) && azure.loading ? <p role="status">Checking Azure…</p>
      : deploying && !deployable && azure.failed ? <EmptyState title="Azure is unavailable" icon="environment">You can choose where to deploy once Azure answers.</EmptyState>
      : place && started===id && !operated ? <p role="status">Starting the deployment…</p>
      : (operating && !selected && !inAzure.length && (!siblings.length || azure.failed)) || (deploying && !deployable) ? <NotRunning version={history[0]} removed={removed} enabled={deploying ? deployable : connected} known={known} webServers={webServers} location={location} navigate={navigate}/>
      : id === 'requirements' ? <ApplicationImport owner={organization.role==='Owner'} client={{root,token}} sources={sources}
          status={placement=>navigate({view:'deployments',organization:organization.id,runtimePlacement:placement})}/>
      : secrets ? organization.role === 'Owner' && environments.some(e=>e.id===id!.slice(8))
        ? <EnvironmentSecrets key={id} client={{root,token,environmentId:id!.slice(8)}} environments={environments}
            change={next=>select('secrets-'+next)} close={()=>select()}/>
        : <EmptyState title="Shared secrets unavailable">Ask a workspace owner to manage secrets for a connected environment.</EmptyState>
      : settings ? organization.role === 'Owner' && environments.some(e=>e.id===id!.slice(9))
        ? <EnvironmentSettings key={id} client={{root,token,environmentId:id!.slice(9)}} environments={environments}
            change={next=>select('settings-'+next)} close={()=>select()}/>
        : <EmptyState title="Shared settings unavailable">A workspace owner can manage settings for a connected Docker environment.</EmptyState>
      : editing && !selected ? <EmptyState title="Application unavailable"/>
      : id === 'new' ? <CreateApplication client={{root,token}} sources={sources} items={items} select={select}/>
      : creating ? <>{deploying && !sources.enabled && webServers && <p><WorkspaceLink route={location('server')} navigate={leave} className="pc-text">Deploy to your web server instead</WorkspaceLink></p>}
        <VersionEditor leave={()=>leave(location())} organization={organization.slug} azure={{places:azure.environments,running:inAzure.map(row=>({id:row.environmentId,version:row.current?.version.version})),asked,loading:azure.loading,failed:azure.failed,
          deployed:(ref,environment,here)=>{const next=operateRoute(ref.id,environment);setStarted(next);if (here) navigate(location(next));setRefresh(x=>x+1)}}} onDraft={setDraft} added={(row,here)=>{
          setVersions(rows=>rows && [...rows.filter(v=>v.id!==row.id || v.version!==row.version),row])
          if (!here) setRefresh(x=>x+1)
        }} owner={organization.role==='Owner'} route={deploying && reference ? versionRoute(reference) : id} deploymentOnly={deploying} location={location} navigate={navigate} targets={targets} items={all!} client={{root,token}} templates={templates} sources={sources} quick={id === 'image'} base={editing ? selected?.receipt.application : undefined} select={select}/></>
      : <>
        {siblings.length + inAzure.length > (selected || operated ? 1 : 0) && <nav aria-label="Deployments of this application" className="pa-actions">
          {siblings.map(({receipt:{application:app},status,target}) =>
            <WorkspaceLink key={app.id} route={location(app.id)} navigate={navigate} current={selected?.receipt.application.id === app.id} className="secondary">
              {target?.name ?? sources.target}{app.definition && ' · v'+app.definition.version}{' '}{badge(status)}
            </WorkspaceLink>)}
          {inAzure.map(row => <WorkspaceLink key={row.environmentId} route={location(operateRoute(row.definitionId, row.environmentId))} navigate={navigate} current={operated === row} className="secondary">
            {azurePlace(row)}{azureVersion(row) && ' · v'+azureVersion(row)}{' '}{badge(azureStatus(row))}</WorkspaceLink>)}
        </nav>}
        {selected ? <ApplicationDetail key={selected.receipt.application.id + selected.receipt.application.revision} item={selected} items={items} web={web} history={history} place={selected.target?.name ?? sources.target} client={{root,token,target:selected.receipt.application.environment ? undefined : selected.target?.id,
          environmentId:selected.receipt.application.environment?.id}} organization={organization}
          navigate={navigate} canManage={sources.canManage} onChange={phase => {
            if (phase === 'Removed') select()
            else { if (phase === 'Removing') setRemoving(selected.receipt.application.id); setRefresh(x => x+1) }
          }}/>
          : operated ? <AzureOperate key={operated.environmentId + operated.definitionId} row={operated} root={root} organization={organization.slug} token={token} canManage={sources.canManage} history={history}
              location={location} navigate={navigate} refresh={() => setRefresh(x => x+1)}/>
          : place ? <EmptyState title="Not running in this environment" icon="target" action={history[0] && <WorkspaceLink className="primary" route={location(deployRoute(history[0]))} navigate={navigate}>Deploy</WorkspaceLink>}>
            {removed.filter(row => row.environmentId === place).map(row => leftBehind(row) + ' ')}See the other places above.</EmptyState>
          : <EmptyState title="Application unavailable">Check the destination or return to the deployment list.</EmptyState>}
      </>}
  </section>
}

const kubernetesAdvice:Record<string,string> = {
  'Pull failed':'Check the registry address, image digest and cluster pull access.',
  'Inputs missing':'Ask the operator to check the required namespace Secrets.',
  'Unschedulable':'Check node architecture, available CPU, memory and scheduling rules.',
  'Restarting':'Check startup settings and service dependencies.',
  'Rollout blocked':'Check admission rules, quotas and workload events in the namespace.',
  'Workload changed':'Check the image and replica count against the reviewed deployment.',
  'Isolation missing':'Ask the operator to restore the namespace default deny ingress policy.',
  'Unready':'Check the readiness endpoint and dependencies.',
  'Missing':'An owned resource is missing. Check the namespace before redeploying.',
  'Replaced':'An owned resource was replaced. Ask the operator to reconcile it.'
}

function ApplicationDetail({item, items, web, history, place, client, organization, navigate, canManage, onChange}: Navigation & {
  item: Observation; items: Observation[]; web?: Directory; history:VersionSummary[]; place:string; client: Client; canManage: boolean; onChange: (phase:string) => void
}) {
  const {receipt:{application:app, error:failure}, states, status, ports, checks} = item
  const edges = connections(app)
  // An operator-owned database is part of the diagram, never a launch or a removal candidate.
  const grants = app.members.flatMap(m => m.databaseGrant ? [m.databaseGrant] : [])
  const diagramEdges = [...edges,...grants.map(g=>({
    consumer:g.consumer,provider:g.requirement,variable:g.binding.prefix+'HOST',format:'host' as const,port:null
  }))]
  const [tab, inspect] = useState(edges.length ? 'link-0' : app.members[0].service)
  const [action, confirm] = useState<Action>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const motion = useSignalMotion()
  const [layout,setLayout] = useState<Layout>()
  const design = canManage && app.definition ? versionPath(app.definition) : undefined
  useEffect(() => {
    if (!design) return
    const controller = new AbortController()
    // Show services where the design put them. Without positions the diagram arranges itself.
    request<SavedDefinition>(client.root+'/applications'+design,{signal:controller.signal})
      .then(({layout:saved})=>{
        if (!saved) return
        // The design places a database by its requirement. Here it goes by its server or grant.
        setLayout(Object.fromEntries([...Object.entries(saved),
          ...edges.flatMap(e=>e.binding?.requirement && saved[e.binding.requirement] ? [[e.provider,saved[e.binding.requirement]]] : []),
          ...grants.flatMap(g=>saved[g.requirement] ? [['grant:'+g.id,saved[g.requirement]]] : [])]))
      }).catch(()=>{})
    return () => controller.abort()
  },[client.root,design])
  const owned = app.members.filter(m => m.owned).map(m => m.service)
  const shared = app.members.filter(m => !m.owned).map(m => m.service)
  const usage = app.members.flatMap(member => {
    const others = items.map(i => i.receipt.application).filter(other =>
      other.id !== app.id && other.members.some(m => m.launch.id === member.launch.id))
    return others.length ? [{member,others}] : []
  })
  const site=web?.sites.find(s=>s.current.application===app.id || s.previous?.application===app.id)
  const blocked = !!site || usage.some(u => u.member.owned)
  const transition = ['Deploying','Removing','Changing','Recovery','Needs review'].includes(status)
  const index = app.members.findIndex(m => m.service === tab)
  const selected = app.members[index]
  const edgeIndex = tab.startsWith('link-') ? Number(tab.slice(5)) : -1
  const edge = edges[edgeIndex]
  const database = grants.find(g=>'grant:'+g.id===tab) ?? grants[edgeIndex-edges.length]
  const inspectable = selected && !['Missing','Replaced','Removed'].includes(states[index])
  const open = selected?.launch.appPath && ports[index] ? index : app.members.findIndex((m,i) => m.launch.appPath && ports[i])
  const nodes = app.members.map((m,i) => {
    const state = status === 'Deploying' && states[i] === 'Missing' ? 'Pending' : states[i]
    const {image,reference} = m.launch.source
    return {id:m.service, name:m.service, image:image+(reference.startsWith('sha256:') ? '@' : ':')+reference,
      kind:m.resourceKind ? resourceKind(m.resourceKind) : imageKind(image,!!m.launch.appPath), warning:checks[i] === 'Failed',
      state, meta:(m.owned ? 'Owned' : 'Shared')+' · '+(checks[i] === 'Failed' && state==='Running' ? 'Unready' : state)}
  })
  const diagramNodes = [...nodes,...grants.map(g=>({
    id:'grant:'+g.id,name:g.requirement,image:g.host,kind:resourceKind(g.requirement),meta:accessLabel(g),
    warning:states[app.members.findIndex(m=>m.service===g.consumer)]==='Access changed'
  }))]
  async function apply(choice: Action) {
    setBusy(true)
    setError('')
    try {
      const result = await post<Receipt>(client, '/' + app.id + '/' + choice, {})
      confirm(undefined)
      onChange(result.phase)
    } catch (reason) { setError(message(reason)) }
    finally { setBusy(false) }
  }
  return <div className="pa-detail pd-operate" data-signal-motion={motion.animate ? 'on' : 'off'}>
    <ServiceGraph nodes={diagramNodes} edges={diagramEdges} layout={layout} selection={tab} select={inspect} chooseEdge={i => inspect('link-'+i)}/>
    <Panel>
      <div>
        <div className="pa-row"><h2>{place} {badge(status)}</h2></div>
        <small>{app.definition && 'Version '+app.definition.version+' · '}{app.settingsVersion && app.environment?.name+' values v'+app.settingsVersion+' · '}{compositionSize(app.members)}</small>
      </div>
      <div className="pa-actions">
        {open >= 0 && <a className="primary" href={'http://127.0.0.1:'+ports[open]+app.members[open].launch.appPath} target="_blank" rel="noreferrer">Open app ↗</a>}
        {canManage && !item.target && item.receipt.phase === 'Active' && states.every(s => s === 'Running') &&
          <WorkspaceLink className="secondary" route={{view:'applications',organization:organization.id,runtimeApplication:'extend-'+app.id}} navigate={navigate}>Add services</WorkspaceLink>}
      </div>
      {status === 'Recovery' && canManage && <button className="secondary" disabled={busy} onClick={() => apply('recover')}>Recover binding</button>}
      {failure && <p className="notice" role="alert">{failure}</p>}
      {item.target?.id==='kubernetes' && status==='Deploying' && <p className="pc-info" role="status">
        Starting services · {states.filter(s=>s==='Running').length} of {states.length} running
      </p>}
      {item.target?.id==='kubernetes' && status==='Degraded' && !states.includes('Access changed') ?
        [...new Set(states)].filter(s=>s!=='Running' && s!=='Pending').map(s=>
          <div key={s} className="notice" role="status">
            <strong>{s} · {app.members.filter((_,i)=>states[i]===s).map(m=>m.service).join(', ')}</strong>
            <p>{kubernetesAdvice[s] ?? 'Inspect the workload in the selected namespace.'}</p>
          </div>) :
      status === 'Degraded' && (states.some(s => s !== 'Running') || checks.includes('Failed')) &&
        <p className="notice" role="status">{states.includes('Access changed')
          ? 'Database access changed. Check the grant with the namespace operator. Existing Pods may still have access.'
          : states.some(s => s !== 'Running') ? 'Connection unavailable' : 'HTTP readiness failed'}</p>}
      {usage.map(({member,others}) => <div key={member.service} className="pc-usage">
        <strong>{member.service}</strong> · Also used by {others.map((other,i) => <span key={other.id}>{i > 0 && ', '}
          <WorkspaceLink route={{view:'applications',organization:organization.id,runtimeApplication:other.id}}
            navigate={navigate} className="pc-text">{other.name}</WorkspaceLink></span>)}.
        {member.owned ? ' Removal is blocked while this service is shared.' : ' This service stays running if you remove this application.'}
      </div>)}
      <div className="pa-inspector" aria-live="polite">
        {selected ? <>
          <MemberFacts member={selected}/>
          <div className="pc-fields">
            {badge(states[index])}
            {checks[index] && <small>HTTP readiness · {checks[index]}</small>}
            {ports[index] && <code>127.0.0.1:{ports[index]}</code>}
            {inspectable && !item.target && <WorkspaceLink className="secondary" route={{view:'deployments', organization:organization.id, runtimeService:selected.service}} navigate={navigate}>Inspect deployment</WorkspaceLink>}
          </div>
        </> : database ? <div className="pa-facts">
          <h3>{database.consumer} → {database.requirement}</h3>
          <code>{database.binding.prefix}HOST={database.host}</code>
          <span>{accessLabel(database)} · Allocation {database.allocation.slice(0,8)}</span>
          <small>The namespace operator manages this database and its credentials. Removing this application keeps the database.</small>
        </div> : edge && <div className="pa-facts">
          <h3>{edge.consumer} → {edge.provider}</h3>
          {edge.variable && <code>{received(edge,edge.binding && item.connectionHosts?.[edge.consumer] || address(edge,app))}</code>}
          <span>{edge.port ? 'Internal port '+edge.port : 'Workspace network'} · <span>{checks[app.members.findIndex(m => m.service === edge.consumer)] === 'Passed' ?
            'HTTP readiness passed' : 'Declared connection'}</span></span>
          {edge.binding && !app.environment && <WorkspaceLink route={{view:'resources',organization:organization.id}} navigate={navigate} className="pc-text">View databases and consumers</WorkspaceLink>}
          {edge.binding ? <BindingInspector key={tab} edge={edge} app={app} client={client} onChange={onChange}
            enabled={canManage && !item.target && item.receipt.phase === 'Active' && states.every(s => s === 'Running')}/>
            : <small>A running provider alone does not verify connectivity.</small>}
        </div>}
      </div>
      {canManage && history.length>0 && <section className="pa-history" aria-label="Versions">
        <h3>Versions</h3>
        <ul>{history.map(v=><li key={v.version} className="pa-row">
          <WorkspaceLink className="pc-text" route={{view:'applications',organization:organization.id,runtimeApplication:versionRoute(v)}} navigate={navigate}>Version {v.version}</WorkspaceLink>
          {v.version===app.definition?.version ? <strong>Running here</strong> :
            <WorkspaceLink className="pc-text" route={{view:'applications',organization:organization.id,runtimeApplication:deployRoute(v)}} navigate={navigate}>Deploy v{v.version}</WorkspaceLink>}</li>)}</ul>
        {history.length>1 && <small>Another version runs beside this one. Remove this deployment first to reuse its names and place. Named volumes are kept.</small>}
      </section>}
    </Panel>
    {!item.target && (site || (web?.port && open>=0)) && <Panel className="pa-row">
      <span>{site ? (site.current.application===app.id ? 'Disconnect the website before removing this deployment.' :
        'Release this rollback destination before removal.') : 'Give a web service a local HTTPS address.'}</span>
      <WorkspaceLink className="secondary" route={{view:'applications',organization:organization.id}} navigate={navigate}>Manage websites</WorkspaceLink>
    </Panel>}
    {error && !action && <p role="alert">{error}</p>}
    {canManage && (!transition || item.target?.id === 'kubernetes' && status === 'Deploying') && <div className="pa-actions">
      {!action ? <>
        {!item.target && !app.members.some(m => m.resourceKind) && <button className="secondary" disabled={!!site} onClick={() => confirm('ungroup')}>Ungroup</button>}
        {!!owned.length && <button className="secondary" disabled={blocked} onClick={() => confirm('remove')}>Remove application</button>}
      </> : <Panel title={action === 'remove' ? 'Remove ' + app.name + '?' : 'Ungroup ' + app.name + '?'}>
        <p>{app.environment ? 'Remove '+owned.join(', ')+' from '+item.target?.name+'? Named volumes and other environments stay in place.'
          : item.target ? 'Remove the workloads, network rules, Services and Secrets created for '+owned.join(', ')+' from '+item.target.name+'? Existing databases and other deployments stay in place.'
          : action === 'ungroup' ? 'Remove the grouping and leave all containers and data unchanged.'
          : 'Stop and remove ' + owned.join(', ') + '. ' + (shared.length ? 'Keep ' + shared.join(', ') + '. ' : '') + (edges.some(e => e.binding) ? 'Revoke scoped access. ' : '') + 'Named volumes are retained.'}</p>
        <div className="pa-actions">
          <button className="primary" disabled={busy || action === 'remove' && blocked} onClick={() => apply(action)}>{action === 'remove' ? 'Confirm removal' : 'Confirm ungroup'}</button>
          <button className="secondary" disabled={busy} onClick={() => { confirm(undefined); setError('') }}>Cancel</button>
        </div>
        {error && <p role="alert">{error}</p>}
      </Panel>}
    </div>}
  </div>
}
