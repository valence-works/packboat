import { useEffect, useState } from 'react'
import { request, type Organization } from '../api'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { useSignalMotion } from '../design/HealthSignals'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import type { RuntimeSources } from './registryImage'
import './applications.css'

import { ApplicationImport } from './ApplicationImport'
import { SavedApplications, VersionEditor } from './SavedApplications'
import { EnvironmentSecrets } from './EnvironmentSecrets'
import { EnvironmentSettings } from './EnvironmentSettings'
import { versionRoute } from './definitions'
import { accessLabel, MemberFacts } from './ApplicationComposer'
import { Resources, BindingInspector } from './Resources'
import { ServiceGraph } from './ServiceGraph'
import { CreateApplication } from './examples/Starters'
import { address, connections, post, message, type Observation, type Client, type Receipt, type Target } from './application'

type Navigation = { navigate: (next: WorkspaceLocation) => void; organization: Organization }
type Action = 'remove' | 'ungroup' | 'recover'

function badge(status: string) {
  const tone = ['Ready', 'Running'].includes(status) ? 'success' : status === 'Failed' ? 'error'
    : ['Degraded', 'Stopped', 'Missing', 'Replaced', 'Exited', 'Access changed'].includes(status) ? 'warning' : 'neutral'
  return <StatusBadge tone={tone}>{status}</StatusBadge>
}

export default function Applications({ organization, route, token, navigate }: Navigation & { route: WorkspaceLocation; token: string }) {
  const root = '/api/orgs/' + organization.id + '/runtime'
  const [sources, setSources] = useState<RuntimeSources>()
  const [all, setItems] = useState<Observation[]>()
  const [targets,setTargets] = useState<Target[]>([])
  const [targetError,setTargetError] = useState('')
  const items = all?.filter(o => !o.receipt.application.resourceOnly)
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [removing, setRemoving] = useState<string>()
  const id = route.runtimeApplication
  const editing = id?.startsWith('extend-') ? id.slice(7) : undefined
  const version = id?.startsWith('version-')
  const secrets = id?.startsWith('secrets-')
  const settings = id?.startsWith('settings-')
  const creating = id === 'requirements' || secrets || settings || version || id === 'new' || id === 'image' || id === 'compose' || !!editing
  const location = (runtimeApplication?: string): WorkspaceLocation => ({ view:'applications', organization:organization.id, runtimeApplication })
  const select = (value?: string) => { setItems(undefined); navigate(location(value)); setRefresh(x => x + 1) }

  useEffect(() => {
    const controller = new AbortController()
    const {signal} = controller
    let timer: ReturnType<typeof setTimeout>
    async function read() {
      try {
        const access = await request<RuntimeSources>(root + '/sources', { signal })
        const groups = access.enabled ? await request<Observation[]>(root + '/applications', { signal }) : []
        let available:Target[] = []
        let warning = ''
        if (access.enabled && (route.view === 'applications' || route.view === 'resources')) {
          try {
            available = (await request<Target[]>(root+'/applications/targets',{signal})).filter(t=>t.enabled)
            if (!creating || version) for (const env of available.find(t=>t.id==='local-docker')?.environments ?? []) {
              if (!env.assigned || !env.compatible) continue
              try {
                const rows = await request<Observation[]>(root+'/applications?environmentId='+env.id,{signal})
                groups.push(...rows.map(row=>({...row,target:{id:'local-docker',name:env.name+' · Local Docker',enabled:true}})))
              } catch {warning='Some environment deployments could not be checked. Their status is unknown.'}
            }
            if (!creating && route.view === 'applications') for (const target of available.filter(t=>t.id !== 'local-docker')) {
              const rows = await request<Observation[]>(root+'/applications?target='+encodeURIComponent(target.id),{signal})
              groups.push(...rows.map(row=>({...row,target})))
            }
          } catch { warning = 'Some deployment targets could not be checked. Their status is unknown.' }
        }
        if (signal.aborted) return
        setTargets(available)
        setTargetError(warning)
        setSources(access)
        setItems(groups)
        setError('')
        if (access.enabled && !creating)
          timer = setTimeout(read, groups.some(g => ['Deploying', 'Removing', 'Changing'].includes(g.status)) ? 1200 : 5000)
      } catch (reason) {
        if (!signal.aborted) setError(message(reason))
      }
    }
    void read()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [root, refresh, creating, version, route.view])

  useEffect(() => {
    if (removing && items && !items.some(o => o.receipt.application.id === removing)) {
      setRemoving(undefined)
      if (id === removing) navigate({view:'applications', organization:organization.id})
    }
  }, [removing, items, id, navigate, organization.id])

  const selected = id ? items?.find(item => item.receipt.application.id === (editing ?? id)) : items?.[0]
  const environments = targets.find(t=>t.id==='local-docker')?.environments?.filter(e=>e.assigned && e.compatible) ?? []
  const destination = selected?.receipt.application.environment?.id ?? environments[0]?.id
  if (route.view === 'resources') return <Resources organization={organization.id} navigate={navigate} client={{root,token}}
    environments={targets.find(t=>t.id==='local-docker')?.environments ?? []} owner={organization.role==='Owner'}
    sources={sources} items={all} error={error || targetError} refresh={() => setRefresh(x => x+1)}/>
  return <section className="pb-applications" aria-label="Applications">
    <header className="pa-row pc-heading"><div>
      {creating && <WorkspaceLink route={location(editing)} navigate={navigate} className="pc-text">← Applications</WorkspaceLink>}
      <h1>{id === 'requirements' ? 'Import requirements' : secrets ? 'Shared secrets' : settings ? 'Shared settings' : editing ? 'Extend '+(selected?.receipt.application.name ?? 'application') : id === 'image' ? 'Deploy an image' :
        version ? 'Saved application' : id === 'compose' ? 'Compose application' : creating ? 'Create application' : 'Applications'}</h1>
    </div>
      {!creating && id && <div className="pa-actions">
        <WorkspaceLink route={location()} navigate={navigate} className="pc-text">All applications</WorkspaceLink>
        {sources?.canManage && organization.role==='Owner' && destination && <>
          <WorkspaceLink className="secondary" route={location('secrets-'+destination)} navigate={navigate}>Shared secrets</WorkspaceLink>
          <WorkspaceLink className="secondary" route={location('settings-'+destination)} navigate={navigate}>Shared settings</WorkspaceLink>
        </>}
      </div>}
    </header>
    {targetError && <p className="notice" role="status">{targetError}</p>}
    {error ? <div role="alert" className="notice">{error} <button className="secondary" onClick={() => setRefresh(x => x+1)}>Retry</button></div>
      : !sources || !items ? <p role="status">Loading applications…</p>
      : !sources.enabled ? <EmptyState icon="target" title="Local Docker is unavailable">Connect a local runner to manage applications.</EmptyState>
      : creating && !sources.canManage ? <EmptyState title="Deployment access required">Ask a workspace owner to deploy an application.</EmptyState>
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
      : creating ? <VersionEditor owner={organization.role==='Owner'} route={id!} location={location} navigate={navigate} targets={targets} items={all!} client={{root,token}} sources={sources} quick={id === 'image'} base={editing ? selected?.receipt.application : undefined} select={select}/>
      : <>
        {sources.canManage && !id && <nav className="pa-tasks" aria-label="Application tasks">
          <section>
            <h2><EntityIcon kind="blueprint"/>Design</h2>
            <p>Connect services and save a reusable version.</p>
            <div className="pa-actions">
              <WorkspaceLink className="secondary" route={location('compose')} navigate={navigate}>Compose application</WorkspaceLink>
              <WorkspaceLink className="pc-text" route={location('new')} navigate={navigate}>Group services or use an example</WorkspaceLink>
            </div>
          </section>
          <section>
            <h2><EntityIcon kind="deployment"/>Deploy</h2>
            <p>Start from an image or a verified build.</p>
            <div className="pa-actions">
              <WorkspaceLink className="primary" route={location('image')} navigate={navigate}>Deploy an image</WorkspaceLink>
              <WorkspaceLink className="pc-text" route={location('requirements')} navigate={navigate}>Import requirements</WorkspaceLink>
            </div>
          </section>
          <section>
            <h2><EntityIcon kind="target"/>Operate</h2>
            <p>Check deployments and manage shared inputs.</p>
            <div className="pa-actions">
              <WorkspaceLink className="secondary" route={{view:'deployments',organization:organization.id}} navigate={navigate}>View deployments</WorkspaceLink>
              {organization.role==='Owner' && destination && <>
                <WorkspaceLink className="pc-text" route={location('secrets-'+destination)} navigate={navigate}>Shared secrets</WorkspaceLink>
                <WorkspaceLink className="pc-text" route={location('settings-'+destination)} navigate={navigate}>Shared settings</WorkspaceLink>
              </>}
            </div>
          </section>
        </nav>}
        {sources.canManage && !id && <SavedApplications root={root} location={location} navigate={navigate}/>}
        {!id && !!sources.connections?.length && <Panel title="Application placements">
          <div className="pa-actions">{sources.connections.map(p=><WorkspaceLink key={p.id} className="secondary"
            route={{view:'deployments',organization:organization.id,runtimePlacement:p.id}} navigate={navigate}>
            {p.application} · {p.environment}
          </WorkspaceLink>)}</div>
        </Panel>}
        {(!!items.length || !!id) && <div className="pa-row pc-subhead"><strong>{items.length} {items.length === 1 ? 'deployment' : 'deployments'}
          {selected && <> · Viewing {selected.target?.name ?? sources.target}</>}</strong>
          {sources.canManage && id && <WorkspaceLink className="pc-text" route={location('new')} navigate={navigate}>Group services or use an example</WorkspaceLink>}</div>}
        {items.length > 1 && <nav aria-label="Your applications" className="pa-actions">
          {items.map(({receipt:{application:app},status,target}) =>
            <WorkspaceLink key={app.id} route={location(app.id)} navigate={navigate} current={selected?.receipt.application.id === app.id} className="secondary">
              {app.name} {(targets.length>1 || items.some(o=>o.target)) && ' · '+(target?.name ?? sources.target)}{' '}{badge(status)}
            </WorkspaceLink>)}
        </nav>}
        {selected ? <ApplicationDetail key={selected.receipt.application.id + selected.receipt.application.revision} item={selected} items={items} client={{root,token,target:selected.receipt.application.environment ? undefined : selected.target?.id,
          environmentId:selected.receipt.application.environment?.id}} organization={organization}
          navigate={navigate} canManage={sources.canManage} onChange={phase => {
            if (phase === 'Removed') select()
            else { if (phase === 'Removing') setRemoving(selected.receipt.application.id); setRefresh(x => x+1) }
          }}/>
          : id ? <EmptyState title="Application unavailable"/>
          : !sources.connections?.length && <EmptyState title="No deployments yet" icon="blueprint">Start with an image from a registry. You can add services to it later.</EmptyState>}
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

function ApplicationDetail({item, items, client, organization, navigate, canManage, onChange}: Navigation & {
  item: Observation; items: Observation[]; client: Client; canManage: boolean; onChange: (phase:string) => void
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
  const owned = app.members.filter(m => m.owned).map(m => m.service)
  const shared = app.members.filter(m => !m.owned).map(m => m.service)
  const usage = app.members.flatMap(member => {
    const others = items.map(i => i.receipt.application).filter(other =>
      other.id !== app.id && other.members.some(m => m.launch.id === member.launch.id))
    return others.length ? [{member,others}] : []
  })
  const blocked = usage.some(u => u.member.owned)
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
      database:!!m.resourceKind, warning:checks[i] === 'Failed',
      state, meta:(m.owned ? 'Owned' : 'Shared')+' · '+(checks[i] === 'Failed' && state==='Running' ? 'Unready' : state)}
  })
  const diagramNodes = [...nodes,...grants.map(g=>({
    id:'grant:'+g.id,name:g.requirement,image:g.host,database:true,meta:accessLabel(g),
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
  return <div className="pa-detail" data-signal-motion={motion.animate ? 'on' : 'off'}>
    <Panel>
      <div className="pa-row">
        <h2>{app.name} {badge(status)}</h2>
        <div className="pa-actions">
          {app.definition && canManage && <WorkspaceLink className="pc-text" route={{view:'applications',organization:organization.id,
            runtimeApplication:versionRoute(app.definition)}} navigate={navigate}>From version {app.definition.version}</WorkspaceLink>}
          {open >= 0 && <a className="secondary" href={'http://127.0.0.1:'+ports[open]+app.members[open].launch.appPath} target="_blank" rel="noreferrer">Open app ↗</a>}
          {canManage && !item.target && item.receipt.phase === 'Active' && states.every(s => s === 'Running') &&
            <WorkspaceLink className="secondary" route={{view:'applications',organization:organization.id,runtimeApplication:'extend-'+app.id}} navigate={navigate}>Add services</WorkspaceLink>}
        </div>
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
      {diagramNodes.length>1 && <ServiceGraph nodes={diagramNodes} edges={diagramEdges} selection={tab} select={inspect} chooseEdge={i => inspect('link-'+i)}/>}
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
          {edge.variable && <code>{edge.variable}={edge.binding ? item.connectionHosts?.[edge.consumer] ?? address(edge,app) : address(edge,app)}</code>}
          <span>{edge.port ? 'Internal port '+edge.port : 'Workspace network'} · <span>{checks[app.members.findIndex(m => m.service === edge.consumer)] === 'Passed' ?
            'HTTP readiness passed' : 'Declared connection'}</span></span>
          {edge.binding && !app.environment && <WorkspaceLink route={{view:'resources',organization:organization.id}} navigate={navigate} className="pc-text">View resources and consumers</WorkspaceLink>}
          {edge.binding ? <BindingInspector key={tab} edge={edge} app={app} client={client} onChange={onChange}
            enabled={canManage && !item.target && item.receipt.phase === 'Active' && states.every(s => s === 'Running')}/>
            : <small>A running provider alone does not verify connectivity.</small>}
        </div>}
      </div>
    </Panel>
    {error && !action && <p role="alert">{error}</p>}
    {canManage && (!transition || item.target?.id === 'kubernetes' && status === 'Deploying') && <div className="pa-actions">
      {!action ? <>
        {!item.target && !app.members.some(m => m.resourceKind) && <button className="secondary" onClick={() => confirm('ungroup')}>Ungroup</button>}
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
