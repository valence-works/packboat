import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode, type Ref } from 'react'
import { HttpError, request, type Organization } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'
import { HealthSignal, SignalMotionControl, useSignalMotion } from '../design/HealthSignals'
import { DistrictMap, type MapSite } from '../harbor/district/DistrictMap'
import { buildDistrict, initialDistrict } from '../harbor/district/scene'
import { connectedViews, type ConnectedView, type WorkspaceLocation } from '../workspace/navigation'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import '../harbor/district/district.css'
import { IncidentAssessment, Severity, type ImpactEvent, type RunImpact, type ServiceKey } from './IncidentAssessment'
import './connected-services.css'

const services = {
  orchard: { name: 'Orchard Core', role: 'CMS application', icon: 'deployment', art: 'workshop', lot: 'workshop' },
  postgres: { name: 'PostgreSQL', role: 'Application database', icon: 'database', art: 'archive', lot: 'secondWorkshop' },
  kuma: { name: 'Uptime Kuma', role: 'HTTP monitor', icon: 'endpoint', art: 'runner', lot: 'yard' },
} as const
type Service = ServiceKey
const keys: Service[] = ['orchard', 'postgres', 'kuma']
type Summary = { runId: string; completedUtc: string; platform: string }
type ContainerRecord = { image: string; before: string; after: string; volume: string }
const phases = { initial: 'Initial check', outage: 'Orchard stopped', recovered: 'Orchard recovered', reopened: 'Kuma reopened' }
type Heartbeat = { phase: keyof typeof phases; id: number; status: 'Up' | 'Down'; observedUtc: string }
type Run = Summary & { schemaVersion: number; startedUtc: string; services: Record<Service, ContainerRecord>;
  tablesBefore: number; tablesAfter: number; route: string; heartbeats: Heartbeat[] }
type Navigate = (route: WorkspaceLocation, replace?: boolean) => void
const utc = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'medium', timeZone: 'UTC' })
function time(value: string) {
  // The SQL summary carries a UTC DateTime; some providers serialize it without an offset.
  const instant = /(?:Z|[+-]\d{2}:\d{2})$/i.test(value) ? value : value + 'Z'
  return utc.format(new Date(instant)) + ' UTC'
}
function Time({ value }: { value: string }) { return <time dateTime={value}>{time(value)}</time> }

type Read<T> = { key: string; value?: T; problem?: string }
function useObservation<T>(path: string | undefined, revision: number, scope = '') {
  const key = JSON.stringify([path, revision, scope])
  const [result, setResult] = useState<Read<T>>()
  useEffect(() => {
    if (!path) return
    const controller = new AbortController()
    request<T>(path, { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setResult({ key, value })
    }, reason => {
      if (controller.signal.aborted) return
      const status = reason instanceof HttpError ? reason.status : 0
      const problem = status === 401 ? 'Your session has ended. Sign in again to read the record.'
        : status === 403 ? 'Your membership does not grant access to this record.'
        : status === 404 ? 'This record is unavailable in this organization.' : 'The recorded observations could not be read.'
      setResult({ key, problem })
    })
    return () => controller.abort()
  }, [path, key])
  return result?.key === key ? result : undefined
}

const district = buildDistrict(initialDistrict(), { secondWorkshop: true })
const sites: MapSite[] = keys.map(key => {
  const item = services[key]
  return { placement: district.facilities.find(f => f.id === item.lot)!, title: item.name, label: item.name, description: '', artwork: item.art }
})
type SelectionProps = { selected: Service; select: (service: Service) => void; event: ImpactEvent }

function Harbor({ selected, select, event }: SelectionProps) {
  const [pan, setPan] = useState({ x: 0, y: 0 })
  const marked = useMemo(() => sites.map((site, index) => ({ ...site, recordedSeverity: event.services[keys[index]].severity })), [event])
  return <section aria-label="Recorded service district" className="pb-panel cs-district">
    <h2>Service district</h2><p>The three facilities represent the containers in this run.</p>
    <div className="cs-district-map"><DistrictMap scene={district} sites={marked} selected={marked.find(site => site.placement.id === services[selected].lot)}
      zoom={100} pan={pan} onPan={setPan} labels onSelect={id => { const service = keys.find(key => services[key].lot === id); if (service) select(service) }}/></div>
  </section>
}

function ServiceButton({ id, selected, select, detail, event, failureCue, buttonRef, iconSize = 56 }: SelectionProps & {
  id: Service; detail?: string; failureCue?: boolean; buttonRef?: Ref<HTMLButtonElement>; iconSize?: number
}) {
  const service = services[id]
  return <button type="button" ref={buttonRef} className="cs-service" aria-label={service.name} aria-description={event.services[id].severity + '. ' + event.services[id].detail} aria-pressed={selected === id} onClick={() => select(id)}>
    <span className="cs-service-art"><EntityIcon kind={service.icon} size={iconSize}/>
      {failureCue && <HealthSignal kind="fire"/>}</span><span className="cs-service-label"><strong>{service.name}</strong><small>{detail ?? service.role}</small></span><Severity value={event.services[id].severity}/>
  </button>
}

function Workbench({ run, total, ...selection }: SelectionProps & { run: Run; total: number }) {
  const notes = { orchard: 'Blog site reopened after replacement', postgres: run.tablesBefore + ' tables before · ' + run.tablesAfter + ' after',
    kuma: total + ' recorded heartbeats' }
  return <section aria-label="Recorded service inventory" className="pb-panel cs-inventory"><h2>Service inventory</h2>
    <p>Inspect the original and replacement containers and the data each service retained.</p>
    <div className="cs-services">{keys.map(id => <ServiceButton key={id} id={id} detail={notes[id]} iconSize={38} {...selection}/>)}</div>
  </section>
}

function Business({ route, layered, ...selection }: SelectionProps & { route: string; layered: boolean }) {
  const { event, select } = selection
  const orchard = useRef<HTMLButtonElement>(null)
  const motion = useSignalMotion()
  const critical = layered && ['Critical', 'Failed'].includes(event.services.orchard.severity)
  const degraded = layered && event.relationships.http.severity === 'Degraded'

  return <section aria-label="Recorded dependencies" className="pb-panel cs-deps" data-signal-motion={layered && motion.animate ? 'on' : 'off'}>
    <h2>Service relationships</h2>
    <p>{layered ? 'Historical observations on controlled Docker. Current runtime health is unknown.' : 'Dependencies exercised on the recorded Docker target.'}</p>
    {layered && <SignalMotionControl motion={motion} label="Animate recorded signals"/>}
    {critical && <p className="cs-fault-location"><strong>Recorded direct failure</strong>
      <button type="button" className="project-text-link" onClick={() => {
        select('orchard')
        orchard.current?.focus()
      }}>Inspect Orchard Core</button>
    </p>}
    <div className="cs-diagram" role="group" aria-label="Uptime Kuma checks Orchard Core over HTTP. Orchard Core uses PostgreSQL.">
      <ServiceButton id="kuma" {...selection}/>
      <div className="cs-edge" data-relationship="http" data-severity={event.relationships.http.severity}>
        <span>Checks HTTP</span><code>GET {route}</code>
        {degraded && <span className="cs-impact-label"><HealthSignal kind="smoke"/>Dependency impact</span>}
        <Severity value={event.relationships.http.severity}/><i aria-hidden="true"/>
      </div>
      <ServiceButton id="orchard" {...selection} buttonRef={orchard} failureCue={critical}/>
      <div className="cs-edge" data-relationship="database" data-severity={event.relationships.database.severity}>
        <span>Uses database</span><Severity value={event.relationships.database.severity}/><i aria-hidden="true"/>
      </div>
      <ServiceButton id="postgres" {...selection}/>
    </div>
    <p className="cs-contract"><strong>Database boundary</strong> PostgreSQL stores the Orchard site. Uptime Kuma used SQLite for its own monitoring history.</p>
  </section>
}

function Heartbeats({ run, events, selected, select }: { run: Run; events: ImpactEvent[]; selected?: number; select: (id: number) => void }) {
  return <section className="pb-panel cs-beats" aria-label="Heartbeat history">
    <h2>Heartbeat history</h2><p>Select a recorded Uptime Kuma check of Orchard’s <code>GET {run.route}</code> to inspect its impact.</p>
    <ol>{events.map(event => {
      const row = run.heartbeats.find(beat => beat.id === event.heartbeatId)
      return <li key={event.heartbeatId} data-phase={row?.phase}><button type="button" className="cs-beat"
        aria-label={'Inspect heartbeat #' + event.heartbeatId} aria-description={event.label + '. ' + event.status + '. ' + time(event.observedUtc)}
        aria-pressed={selected === event.heartbeatId} onClick={() => select(event.heartbeatId)}>
        <span><StatusBadge tone={event.status === 'Up' ? 'success' : 'error'}>{event.status}</StatusBadge><small>Heartbeat #{event.heartbeatId}</small></span>
        <strong>{row ? phases[row.phase] ?? event.label : event.label}</strong><Time value={event.observedUtc}/>
      </button></li>
    })}</ol>
  </section>
}

function Evidence({ run, selected, event }: { run: Run; selected: Service; event: ImpactEvent }) {
  const item = services[selected], service = run.services[selected]
  return <aside className="pb-inspector cs-evidence" aria-label="Service evidence">
    <div className="pb-entity-heading"><EntityIcon kind={item.icon} size={44}/><div><p className="pb-kicker">Service evidence</p><h2>{item.name}</h2></div></div>
    <div className="cs-service-impact" data-service={selected}><Severity value={event.services[selected].severity}/><p>{event.services[selected].detail}</p></div>
    {selected === 'orchard' ? <p>The Blog site reopened using its retained site data and PostgreSQL database after both containers were replaced.</p>
      : selected === 'postgres' ? <p>Orchard used PostgreSQL. The application database contained <strong>{run.tablesBefore} tables</strong> before replacement and <strong>{run.tablesAfter}</strong> after reopening.</p>
      : <p>The upstream Uptime Kuma dashboard configured an anonymous <code>GET {run.route}</code> check. Its SQLite history survived container replacement.</p>}
    <dl><dt>Retained volume</dt><dd><code>{service.volume}</code></dd>
      <dt>{selected === 'kuma' ? 'Database support' : 'Recorded dependency'}</dt>
      <dd>{selected === 'kuma' ? 'Uptime Kuma 2.5.13 supports SQLite or MariaDB. PostgreSQL is unsupported for Kuma’s own data.' : selected === 'postgres' ? 'Used by Orchard Core' : 'Uses PostgreSQL. Uptime Kuma observes its HTTP route.'}</dd>
    </dl>
    <details key={selected}><summary>Container and image IDs</summary><dl>
      <dt>Original container</dt><dd><code>{service.before}</code></dd><dt>Replacement container</dt><dd><code>{service.after}</code></dd>
      <dt>Image reference</dt><dd><code>{service.image}</code></dd>
    </dl></details>
  </aside>
}

export default function ConnectedServices({ organization, route, navigate, recordAction }: {
  organization: Organization; route: WorkspaceLocation; navigate: Navigate; recordAction?: ReactNode
}) {
  const [revision, retry] = useState(0)
  const base = '/api/orgs/' + organization.id + '/system/connected-service-runs'
  const id = route.observation, service = route.service ?? 'orchard'
  const selected = keys.find(key => key === service)
  const index = useObservation<Summary[]>(base, revision, id)
  const validId = id && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id)
  const path = validId ? base + '/' + encodeURIComponent(id) : undefined
  const detail = useObservation<Run>(path, revision, route.view)
  const impact = useObservation<RunImpact>(path ? path + '/impact' : undefined, revision, route.view)
  const events = impact?.value?.events
  const latest = events?.at(-1)
  const event = route.heartbeat === undefined ? latest : events?.find(item => String(item.heartbeatId) === route.heartbeat)
  const selectHeartbeat = (heartbeat: number) => navigate({ ...route, heartbeat: String(heartbeat) })
  const list = index?.value, run = detail?.value
  const returnView = route.mapLayer || route.view === 'business-connected-services' ? 'business-map'
    : route.project ? 'releases' : 'deployments'
  const returnLabel = route.mapLayer ? 'Return to layered map' : {
    'business-map': 'Return to Business map',
    releases: 'Return to Releases', deployments: 'Return to deployments',
  }[returnView]
  const destination = (observation?: string, nextService?: string) => ({ ...route, observation, service: nextService,
    heartbeat: observation === id ? route.heartbeat : undefined })
  const select = (next: Service) => navigate(destination(id, next))
  const error = index?.problem || detail?.problem || impact?.problem || (id && !validId ? 'This record ID is invalid.' : '')
  useEffect(() => {
    if (list?.length && !id) navigate({ ...route, observation: list[0].runId, service }, true)
  }, [list, id, service, route, navigate])
  const harbor = route.view === 'harbor-connected-services', business = route.view === 'business-connected-services'
  return <div className="cs-page" data-layered={route.mapLayer ? true : undefined}>
    <header className="cs-heading"><div><p className="pb-kicker">{organization.name} · Recorded observations</p><h1>Connected services</h1></div>
      <WorkspaceLink route={{view:returnView, organization:organization.id, project:route.project, business:route.business, mapLayer:route.mapLayer}}
        navigate={next => { document.getElementById('workspace-main')?.focus({ preventScroll: true }); navigate(next) }} className="project-text-link">
        {returnLabel}</WorkspaceLink>
    </header>
    <div className="cs-controls"><nav aria-label="Recorded run views">{(Object.keys(connectedViews) as ConnectedView[]).filter(view=>view !== 'harbor-connected-services').map(view =>
      <WorkspaceLink key={view} route={{ ...route, view }} current={view === route.view} navigate={navigate}>{connectedViews[view]}</WorkspaceLink>)}</nav>
      {list && list.length > 0 && <label>Recorded run<select value={id ?? ''} onChange={event => navigate(destination(event.target.value, service))}>
        {!id && <option value="">Select a recorded run</option>}
        {id && !list.some(row => row.runId === id) && <option value={id}>{id}</option>}
        {list.map(row => <option key={row.runId} value={row.runId}>{time(row.completedUtc)} · {row.platform} · {row.runId}</option>)}
      </select></label>}
      {!harbor && !business && organization.role === 'Owner' && recordAction}
    </div>
    {error ? <div className="pb-panel cs-message"><p role="alert">{error}</p><button type="button" className="secondary" onClick={() => retry(n => n + 1)}>Retry reading records</button></div>
      : !index || (id && (!run || !events)) ? <p role="status">Reading recorded observations…</p>
      : !id && !list?.length ? <EmptyState title="No recorded connected-service runs" icon="stack">This organization has no recorded Orchard, PostgreSQL and Uptime Kuma qualification.</EmptyState>
      : !selected ? <div className="pb-panel cs-message"><p role="alert">This service is unavailable in the selected run.</p><button type="button" className="secondary" onClick={() => select('orchard')}>Select Orchard Core</button></div>
      : run && events && <Fragment>
        <section className="cs-run" aria-label="Recorded target"><div><span>Recorded target</span><strong>Controlled Docker · {run.platform}</strong></div>
          <div><span>Started</span><Time value={run.startedUtc}/></div><div><span>Completed</span><Time value={run.completedUtc}/></div>
          <div><span>Run ID</span><code>{run.runId}</code></div></section>
        <Heartbeats run={run} events={events} selected={event?.heartbeatId} select={selectHeartbeat}/>
        {event ? <div className="cs-analysis">
          <IncidentAssessment event={event}/>
          <div className="cs-service-view">{harbor ? <Harbor selected={selected} select={select} event={event}/> : business ?
            <Business route={run.route} layered={Boolean(route.mapLayer)} selected={selected} select={select} event={event}/> :
            <Workbench run={run} total={events.length} selected={selected} select={select} event={event}/>}
            <Evidence run={run} selected={selected} event={event}/>
          </div>
        </div> : <div className="pb-panel cs-message"><p role="alert">{latest ? 'This heartbeat is unavailable in the selected run.' : 'No heartbeat assessment is available for this run.'}</p>
          {latest && <button type="button" className="secondary" onClick={() => selectHeartbeat(latest.heartbeatId)}>Show latest heartbeat</button>}</div>}
      </Fragment>}
  </div>
}
