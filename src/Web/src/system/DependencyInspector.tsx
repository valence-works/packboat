import { useEffect, useState, type ReactNode, type Ref } from 'react'
import { request, type Organization } from '../api'
import { connectionChange, endpointHealthTitle } from '../deployment-preview/contract'
import { EntityIcon } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { useLocalDocker } from '../workspace/localDocker'
import type { WorkspaceLocation } from '../workspace/navigation'
import { kinds, type BusinessNode, type SystemInventory } from './businessGraph'
import { placementLocation, type MapGraph, type Navigate, type SelectedResource } from './operationsSelection'

export const asTime = (value: string) => <time dateTime={value}>{new Date(value).toLocaleString()}</time>

function MonitorObservation({ organization, execution, showSource }: { organization: string; execution: string; showSource: boolean }) {
  type Snapshot = { status: string; plan: {reconnectionPolicy?: string}; connectionState?: string; lastReconnection?: {reconnectedUtc:string}; availability: { state: string; connection?: string; observedAt?: string; httpStatus?: number } | null }
  const [snapshot, setSnapshot] = useState<Snapshot>(), [error, setError] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    async function read() {
      try {
        const value = await request<Snapshot>('/api/orgs/' + organization + '/system/monitoring/executions/' + execution, {signal:controller.signal})
        if (!controller.signal.aborted) { setSnapshot(value); setError(false) }
      } catch { if (!controller.signal.aborted) setError(true) }
      if (!controller.signal.aborted) timer = setTimeout(read, 10000)
    }
    void read()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [organization, execution])
  return <section aria-label="Monitoring evidence"><h3>Monitoring deployment</h3>
    <p>{snapshot?.status ?? 'Reading receipt…'}</p><code className="bm-record">{execution}</code>
    <h3>{endpointHealthTitle(snapshot?.availability?.connection, error)}</h3><p>{error ? 'Observation unavailable' : snapshot?.availability?.state ?? 'Awaiting observation'}
      {!error && snapshot?.availability?.httpStatus ? ' · HTTP ' + snapshot.availability.httpStatus : ''}</p>
    {!error && <p>{connectionChange(snapshot?.availability?.connection, snapshot?.connectionState, snapshot?.plan.reconnectionPolicy)}</p>}
    {snapshot?.lastReconnection && <p>Relay reconnected {asTime(snapshot.lastReconnection.reconnectedUtc)}</p>}
    {!error && snapshot?.availability?.observedAt && <small>
      {showSource && 'Monitoring execution endpoint sample · '}{asTime(snapshot.availability.observedAt)}
    </small>}
    {showSource && <p className="bm-muted">This sample applies to the bound HTTP endpoint.</p>}</section>
}

export function DependencyInspector({ organization, selection, graph, data, route, navigate, destination, titleRef, applications }: {
  organization: Organization; selection: SelectedResource; titleRef?: Ref<HTMLHeadingElement>; graph: MapGraph; data: SystemInventory; route: WorkspaceLocation
  navigate: Navigate; destination: (node: BusinessNode) => WorkspaceLocation; applications?: ReactNode
}) {
  const { selected, realization, environment } = selection
  const localDocker = useLocalDocker()
  const placed = realization?.placement
  const recorded = placed?.deployment
  const incoming = graph.bindings.filter(edge => edge.target === selected.key)
  const placements = graph.servicePlacements.get(selected.key) ?? []
  const environmentPlacements = selected.kind === 'environment' && route.view === 'environments'
    ? incoming.flatMap(edge => {
      const node = graph.nodes.get(edge.source)
      return node?.placement?.environment?.id === selected.id ? [node] : []
    }) : []
  const projectId = realization?.projectId ?? selected.projectId
  return <aside aria-label="Dependency inspector" className="pb-inspector bm-inspector">
    <p className="pb-kicker">Dependency inspector</p><h2 ref={titleRef} tabIndex={-1}>{selected.name}</h2><span className="bm-type">{kinds[selected.kind]}</span>
    {(selected.kind === 'registry' || selected.kind === 'feed') && <section><h3>Configured consumers</h3>
      {incoming.length ? <ul>{incoming.map(edge => {
        const node = graph.nodes.get(edge.source)!
        return <li key={node.key}><WorkspaceLink route={destination(node)} navigate={navigate}>{node.name}</WorkspaceLink></li>
      })}</ul> : <p>No project assignments in this view.</p>}</section>}
    {selected.kind === 'service' && <section><h3>Environment placements</h3>
      {placements.length ? <ul>{placements.map(p => <li key={p.id}><WorkspaceLink route={placementLocation(route, p)} navigate={navigate}>
        {p.placement?.environment?.name ?? 'Environment'} · {p.placement?.project?.name ?? 'Direct deployment'}
      </WorkspaceLink></li>)}</ul> : <p>No configured placements.</p>}</section>}
    {(selected.kind === 'service' || selected.kind === 'placement') && <section aria-label="Environment placement">
      <h3>Environment placement</h3>
      {environment && <p>{environment.name}</p>}
      {realization ? <dl className="bm-facts">
        {selected.kind !== 'placement' && <><dt>Placement ID</dt><dd><code>{realization.id}</code></dd></>}
        <dt>Image project</dt><dd>{placed?.project?.name ?? 'Direct deployment'}</dd>
      </dl> : <p>{environment ? 'No placement is configured for this service in this environment.' : 'Choose an environment to inspect its placement.'}</p>}
    </section>}
    {placed?.monitoringExecutionId && <MonitorObservation key={placed.monitoringExecutionId} organization={organization.id} execution={placed.monitoringExecutionId} showSource={route.mapLayer === 'evidence'}/>}
    {placed && !placed.monitoringExecutionId && <section><h3>Recorded deployment</h3>
      {recorded ? <><p className="bm-record">Revision <strong>{recorded.revision}</strong></p><code className="bm-record">{recorded.image}</code>
        <p>Completed {asTime(recorded.completedUtc)}</p>
        {placed.project && <WorkspaceLink route={{ ...route, project: placed.project.id, view: 'hosted-deployment', operation: recorded.id, harbor: undefined }} navigate={navigate}>Inspect hosted operation</WorkspaceLink>}
      </> : placed.localLaunchId ? <><p>Local Berth launch</p><code className="bm-record">{placed.localLaunchId}</code>
        {localDocker && placed.project && route.mapLayer === 'evidence' && <WorkspaceLink route={{
          ...route, project: placed.project?.id, view: placed.project ? 'project-runtime' : 'deployments', operation: undefined,
          harbor: { facility: placed.project ? 'berth' : undefined, launch: placed.localLaunchId, berthTab: 'history' },
        }} navigate={navigate}>Inspect recorded launch</WorkspaceLink>}
      </> : <p>{!placed.project ? 'No deployment is linked to this placement.' : data.canManage ? 'No hosted operation is linked to this placement.' : 'Hosted operation details require owner access.'}</p>}
      <p className="bm-muted">Live runtime health is available from its runtime inspector when supported.</p></section>}
    {localDocker && realization && placed && !placed.project && !placed.monitoringExecutionId &&
      <WorkspaceLink route={{ view:'deployments', organization:organization.id, runtimePlacement:realization.id,
        template:placed.localLaunchId ? undefined : 'elsa-essentials-development' }} navigate={navigate}>
        {placed.localLaunchId ? 'Open placement deployment' : 'Review Essentials deployment'}
      </WorkspaceLink>}
    {environmentPlacements.length > 0 && <section>
      <h3>Service placements</h3>
      <ul>{environmentPlacements.map(node => <li key={node.key}>
        <WorkspaceLink route={destination(node)} navigate={navigate} className="env-placement">
          <EntityIcon kind="deployment" size={26}/><span>{node.name}</span>
        </WorkspaceLink>
      </li>)}</ul>
    </section>}
    <dl className="bm-facts">
      <dt>Owning organization</dt><dd>{organization.name}</dd>
      <dt>Resource ID</dt><dd><code>{selected.id}</code></dd>
      {selected.revision != null && <><dt>Configuration revision</dt><dd>{selected.revision}</dd></>}
      <dt>Configuration updated</dt><dd>{selected.updatedUtc ? asTime(selected.updatedUtc) : 'Time not recorded'}</dd>
    </dl>
    {applications ? <section><h3>Applications in Azure</h3>{applications}</section>
      : selected.kind === 'environment' && !incoming.length && <p>No service placements are configured in this environment.</p>}
    {route.view === 'business-map' && !route.mapLayer && placed?.environment && (localDocker || placed.monitoringExecutionId) && <WorkspaceLink route={{ view:'deployment-preview', organization:organization.id, project:projectId,
      preview:{ environment:placed.environment.id, application:placed.monitoringExecutionId ? undefined : realization?.id, execution:placed.monitoringExecutionId } }}
      navigate={navigate}>{placed.monitoringExecutionId ? 'View monitoring deployment' : 'Add monitoring to this application'}</WorkspaceLink>}
    {route.view === 'business-map' && projectId && <div className="bm-project-links">
      <WorkspaceLink route={{ ...route, project: projectId, view: 'project', operation: undefined, harbor: undefined }} navigate={navigate}>Open in Build</WorkspaceLink>
    </div>}
  </aside>
}
