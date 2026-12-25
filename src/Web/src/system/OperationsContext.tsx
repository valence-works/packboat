import { useEffect, useMemo, useState, type ReactNode } from 'react'
import { HttpError, request, type Organization } from '../api'
import { EmptyState } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { businessGraph, filterBusinessGraph, nodeKey, type SystemInventory } from './businessGraph'
import { DependencyInspector } from './DependencyInspector'
import { environmentLocation, selectionLocation, selectResource, type Navigate, type SelectedResource } from './operationsSelection'
import './business-map.css'

export function useOperationsContext(organization: Organization, route: WorkspaceLocation) {
  const [snapshot, setSnapshot] = useState<{ data?: SystemInventory; readAt?: string; error?: string }>()
  const [generation, setGeneration] = useState(0)
  const [loading, setLoading] = useState(true)
  const selectedEnvironment = route.business?.environment, requested = route.business?.node
  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    request<SystemInventory>('/api/orgs/' + organization.id + '/system', { signal: controller.signal }).then(value => {
      if (controller.signal.aborted) return
      if (value.organizationId !== organization.id) setSnapshot({ error: 'The requested organization is unavailable.' })
      else setSnapshot({ data: value, readAt: new Date().toISOString() })
    }, reason => {
      if (controller.signal.aborted) return
      const denied = reason instanceof HttpError && [401,403,404].includes(reason.status)
      setSnapshot(previous => ({ ...(denied ? {} : previous),
        error: denied ? 'The organization resources are unavailable.' : 'The configured resources could not be refreshed.' }))
    }).finally(() => { if (!controller.signal.aborted) setLoading(false) })
    return () => controller.abort()
  }, [organization.id, generation])
  const data = snapshot?.data?.organizationId === organization.id ? snapshot.data : undefined
  const fullGraph = useMemo(() => data ? businessGraph(data) : undefined, [data])
  const graph = useMemo(() => fullGraph ? filterBusinessGraph(fullGraph, selectedEnvironment) : undefined, [selectedEnvironment, fullGraph])
  const missingEnvironment = Boolean(data && selectedEnvironment && !data.environments.some(env => env.id === selectedEnvironment))
  const nodes = useMemo(() => [...(graph?.nodes.values() ?? [])]
    .sort((a,b) => a.name.localeCompare(b.name) || a.key.localeCompare(b.key)), [graph])
  const first = graph?.nodes.get(nodeKey('project', route.project ?? '')) ?? nodes.find(node => node.kind === 'service')
    ?? nodes.find(node => node.kind === 'project') ?? nodes[0]
  const key = requested ?? first?.key
  const selection = key && fullGraph && graph && !missingEnvironment ? selectResource(fullGraph, graph, key, selectedEnvironment) : undefined
  return { data, fullGraph, graph, nodes, selection, selected: selection?.selected, missingEnvironment, loading,
    readAt: snapshot?.readAt, error: snapshot?.error, refresh: () => setGeneration(i => i + 1) }
}

export function EnvironmentControl({ data, route, missing, change }: {
  data: SystemInventory; route: WorkspaceLocation; missing: boolean; change: (environment?: string) => void
}) {
  const current = route.business?.environment
  return <label>Environment<select value={current ?? ''} onChange={event => change(event.target.value || undefined)}>
    <option value="">All environments</option>{missing && <option value={current}>Unavailable environment</option>}
    {data.environments.map(env => <option key={env.id} value={env.id}>{env.name}</option>)}
  </select></label>
}

export function OperationsLinks({ route, selection, navigate }: {
  route: WorkspaceLocation; selection: SelectedResource; navigate: Navigate
}) {
  const project = selection.realization?.projectId ?? selection.selected.projectId
    ?? (route.view === 'environments' || route.mapLayer ? undefined : route.project)
  const environment = selection.environment ?? (selection.selected.kind === 'environment' ? selection.selected : undefined)
  const business = route.view === 'environments' && environment
    ? { environment: environment.id, node: selection.selected.key }
    : route.business
  function follow(next: WorkspaceLocation) {
    // The contextual links remount, while the workspace landmark stays in the document.
    if (next.view !== route.view) document.getElementById('workspace-main')?.focus({ preventScroll: true })
    navigate(next)
  }
  // These lead to another page, so they must not look like tabs of this one.
  return <nav className="ops-also" aria-label="Resource views"><span>Also in</span>
    {environment && route.view !== 'environments' && <WorkspaceLink route={{ ...route, view: 'environments', operation: undefined, harbor: undefined,
      business: { environment: environment.id, node: selection.selected.key } }} className="project-text-link" navigate={follow}>Environments</WorkspaceLink>}
    {route.view !== 'business-map' && <WorkspaceLink route={{ ...route, view: 'business-map', project, business, operation: undefined, harbor: undefined }}
      className="project-text-link" navigate={follow}>Business map</WorkspaceLink>}
    {project && route.view !== 'releases' && <WorkspaceLink route={{ ...route, view: 'releases', project, operation: undefined, harbor: undefined }}
      className="project-text-link" navigate={follow}>Releases</WorkspaceLink>}
  </nav>
}

export function ProjectOperationsContext({ organization, route, navigate, children }: {
  organization: Organization; route: WorkspaceLocation; navigate: Navigate; children: ReactNode
}) {
  const context = useOperationsContext(organization, route)
  const { data, graph, selection, loading, error, missingEnvironment } = context
  const project = selection?.realization?.projectId ?? selection?.selected.projectId
  const scopedService = selection && (selection.selected.kind === 'service' || selection.selected.kind === 'placement') && selection.environment
  const blocked = Boolean(scopedService && !project)
  const differentProject = Boolean(project && project !== route.project)
  const compatible = selection && !blocked && !differentProject
  return <div className="ops-workspace">
    <div className="ops-context" aria-label="Selected resource context">
      {data && <div className="bm-controls"><EnvironmentControl data={data} route={route} missing={missingEnvironment}
        change={environment => navigate(environmentLocation(route, environment, context.fullGraph))}/></div>}
      {error && <p className="notice" role="alert">{error}{data && ' Showing the last successful read.'}</p>}
      {error && <button className="secondary" type="button" onClick={context.refresh} disabled={loading}>Retry reading resources</button>}
      {selection && data && graph ? <>
        <OperationsLinks route={route} selection={selection} navigate={navigate}/>
        <DependencyInspector organization={organization} selection={selection} graph={graph} data={data}
          route={route} navigate={navigate} destination={node => selectionLocation(route, node, context.fullGraph)}/>
      </> : !error && (loading ? <p role="status">Reading configured resources…</p> : <EmptyState icon="connection"
        title={missingEnvironment ? 'Environment unavailable' : 'Resource unavailable'}>Choose an environment or reopen the Business map.</EmptyState>)}
      <WorkspaceLink className="project-text-link" route={{ ...route, business: undefined }} navigate={navigate}>Clear resource selection</WorkspaceLink>
    </div>
    <div className="ops-content">
      {compatible ? children : blocked ? <p className="notice" role="status">Nothing in Build matches this service in the selected environment.</p>
        : differentProject ? <WorkspaceLink route={{ ...route, project, operation: undefined, harbor: undefined }} navigate={navigate}
          className="secondary">Open it in Build</WorkspaceLink> : null}
    </div>
  </div>
}
