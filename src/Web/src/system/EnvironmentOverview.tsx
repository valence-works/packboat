import { useLayoutEffect, useMemo, useRef, useState } from 'react'
import type { Organization } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'
import { badge } from '../runtime/ApplicationList'
import { azureStatus, azureVersion, useAzure } from '../runtime/azurePlaces'
import { operateRoute } from '../runtime/definitions'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { EnvironmentListLocation, WorkspaceLocation } from '../workspace/navigation'
import { AzureAttention, AzureEnvironmentDetails, AzureEnvironmentForm, useAzureSetups } from './AzureEnvironments'
import { asTime, DependencyInspector } from './DependencyInspector'
import { OperationsLinks, useOperationsContext } from './OperationsContext'
import { nodeKey, type BusinessNode, type Identity } from './businessGraph'
import { placementLocation, selectionLocation, type MapGraph, type Navigate } from './operationsSelection'
import './environment-overview.css'

type EnvironmentRow = Identity & { placements: number; services: number }

function environmentRows(environments: Identity[], graph: MapGraph): EnvironmentRow[] {
  const counts = new Map<string, { placements: number; services: Set<string> }>()
  for (const node of graph.nodes.values()) {
    const placement = node.placement
    if (!placement?.environment || !placement.service) continue
    const id = placement.environment.id
    const count = counts.get(id) ?? { placements: 0, services: new Set<string>() }
    count.placements++
    count.services.add(placement.service.id)
    counts.set(id, count)
  }
  return environments.map(environment => ({ ...environment, placements: counts.get(environment.id)?.placements ?? 0,
    services: counts.get(environment.id)?.services.size ?? 0 }))
}

export default function EnvironmentOverview({ organization, route, navigate, token }: {
  organization: Organization; token: string; route: WorkspaceLocation; navigate: Navigate
}) {
  const scope = route.business?.environment
  const requested = route.business?.node
  const contextRoute = scope && !requested ? { ...route, business: { environment: scope, node: nodeKey('environment', scope) } } : route
  const context = useOperationsContext(organization, contextRoute)
  const { data, fullGraph, graph, loading, readAt, error, missingEnvironment } = context
  const rows = useMemo(() => data && fullGraph ? environmentRows(data.environments, fullGraph) : [], [data, fullGraph])
  const [reads, setReads] = useState(0)
  const azure = useAzure(`/api/orgs/${organization.id}/runtime`, true, reads)
  // The button that was used disappears after a request, and what follows appears right below the heading.
  const setups = useAzureSetups(organization, token, Boolean(data?.canManage), refresh, () => pageHeading.current?.focus())
  const inAzure = (environment: string) => azure.applications.filter(application => application.environmentId === environment)
  // Without service placements, only Azure knows whether something runs there.
  const unknown = (row: EnvironmentRow) => !row.placements && !inAzure(row.id).length && (azure.loading || azure.failed)
  // Services on a server and their placements say nothing about an environment in Azure.
  const isAzure = (row: EnvironmentRow) => inAzure(row.id).length > 0 || setups.setups.some(setup => setup.environmentId === row.id)
  const azureOnly = (row: EnvironmentRow) => !row.placements && isAzure(row)
  const azureApplications = (row: EnvironmentRow) => inAzure(row.id).length ? azureLinks(row.id) : azure.loading || azure.failed || !setups.created(row.id) ? '–' : 'None yet'
  const count = (row: EnvironmentRow, value: number) => azureOnly(row) ? '–' : row.placements || !unknown(row) && !inAzure(row.id).length ? value : '–'
  const list = route.environmentList ?? {}
  const query = list.query?.trim().toLocaleLowerCase() ?? ''
  const shown = rows.filter(row => row.name.toLocaleLowerCase().includes(query)
    && (!list.placements || unknown(row) || (row.placements > 0 || inAzure(row.id).length > 0) === (list.placements === 'with')))
  const selected = scope || requested ? context.selection : undefined
  const activeEnvironment = selected?.environment?.id ?? (selected?.selected.kind === 'environment' ? selected.selected.id : undefined)
  const hidden = activeEnvironment && !shown.some(row => row.id === activeEnvironment)
  const narrowed = Boolean(list.query || list.placements)
  const heading = useRef<HTMLHeadingElement>(null)
  const pageHeading = useRef<HTMLHeadingElement>(null)
  const search = useRef<HTMLInputElement>(null)
  const pendingFocus = useRef(false)

  useLayoutEffect(() => {
    if (pendingFocus.current && heading.current) {
      heading.current.focus()
      pendingFocus.current = false
    }
  }, [selected?.selected.key, selected?.environment?.id])

  function updateList(change: EnvironmentListLocation, replace = false) {
    navigate({ ...route, environmentList: { ...list, ...change } }, replace)
  }

  function destination(node: BusinessNode): WorkspaceLocation {
    return node.kind === 'placement' ? placementLocation(contextRoute, node) : selectionLocation(contextRoute, node, fullGraph)
  }

  function inspect(next: WorkspaceLocation) {
    if (next.view !== route.view) document.getElementById('workspace-main')?.focus({ preventScroll: true })
    else if (next.business?.node === contextRoute.business?.node && next.business?.environment === scope) heading.current?.focus()
    else pendingFocus.current = true
    navigate(next)
  }

  function environmentLocation(row: EnvironmentRow): WorkspaceLocation {
    return { ...route, operation: undefined, business: { environment: row.id, node: nodeKey('environment', row.id) } }
  }

  function environmentLink(row: EnvironmentRow, card = false) {
    const target = environmentLocation(row)
    return <WorkspaceLink route={target} navigate={inspect} current={activeEnvironment === row.id}
      className={(card ? 'primary' : 'project-text-link') + ' pb-open-link'}>{card ? <>Open environment<span className="sr-only"> {row.name}</span></> : row.name}</WorkspaceLink>
  }

  function mapLink(row: EnvironmentRow) {
    return <WorkspaceLink route={{ ...environmentLocation(row), view:'business-map' }} navigate={inspect} className="project-text-link">
      View map<span className="sr-only"> for {row.name}</span>
    </WorkspaceLink>
  }

  function refresh() {
    context.refresh()
    setReads(value => value + 1)
  }

  function azureLinks(environment: string) {
    return inAzure(environment).map(application => <span className="env-azure" key={application.definitionId}>
      <WorkspaceLink route={{ view: 'applications', organization: organization.id, runtimeApplication: operateRoute(application.definitionId, environment) }} navigate={inspect} className="project-text-link">
        {application.name}{azureVersion(application) && ` · v${azureVersion(application)}`}</WorkspaceLink> {badge(azureStatus(application))}</span>)
  }

  const observation = (row: EnvironmentRow) => isAzure(row)
    ? <div className="env-table-azure"><AzureEnvironmentDetails azure={setups} environment={row.id}/><div>Applications in Azure: {azureApplications(row)}</div></div>
    : <StatusBadge>Unavailable</StatusBadge>

  return <section className="env-page" aria-labelledby="env-overview-heading">
    <header className="env-heading">
      <div><h1 id="env-overview-heading" ref={pageHeading} tabIndex={-1}>Environments</h1><p>Find environments and see what runs there.</p></div>
      <div className="env-actions">
        {data?.canManage && <WorkspaceLink route={{ ...route, view: 'system-configuration', operation: undefined }}
          className="secondary" navigate={navigate}>Configure environments and services</WorkspaceLink>}
        {setups.connections.length > 0 && <button type="button" className={setups.open ? 'secondary' : 'primary'} aria-expanded={setups.open}
          onClick={() => setups.setOpen(!setups.open)}>{setups.open ? 'Close' : 'Create in Azure'}</button>}
        <button type="button" className="secondary" aria-disabled={loading} onClick={() => {
          if (loading) return
          refresh()
          setups.reload()
        }}>{loading ? 'Reading environments…' : 'Refresh environments'}</button>
      </div>
    </header>
    {setups.errors.map(message => <p className="notice" role="alert" key={message}>{message}</p>)}
    <p role="status" className={setups.news ? 'env-news' : 'sr-only'}>{setups.news}</p>
    {setups.missing && <p>Packboat has no access to Azure yet. Someone who manages this server can run <code>sudo packboat azure connect</code> there.</p>}
    {setups.open && <AzureEnvironmentForm azure={setups}/>}
    <AzureAttention azure={setups}/>
    {azure.loading && <p role="status">Checking Azure…</p>}
    {azure.failed && <p className="notice" role="status">Azure could not be checked. Applications there may be missing or their status outdated.</p>}
    {error && <p className="notice" role="alert">{error}{data && ' Showing the last successful read.'}</p>}
    {!data && loading && <p role="status">Reading configured environments…</p>}
    {data && <div className="env-directory">
      <div className="env-list">
        {rows.length ? <>
          <div className="env-toolbar">
            <label>Search environments<input ref={search} type="search" className="field" maxLength={120} value={list.query ?? ''}
              onChange={event => updateList({ query: event.target.value }, true)}/></label>
            <label>Applications and services<select value={list.placements ?? ''} onChange={event => {
              const value = event.target.value
              updateList({ placements: value === 'with' || value === 'without' ? value : undefined })
            }}>
              <option value="">All environments</option><option value="with">With</option><option value="without">Without</option>
            </select></label>
            <div className="env-view" role="group" aria-label="Environment view">
              <button type="button" className="secondary" aria-pressed={!list.layout} onClick={() => updateList({ layout: undefined })}>Cards</button>
              <button type="button" className="secondary" aria-pressed={list.layout === 'table'} onClick={() => updateList({ layout: 'table' })}>Table</button>
            </div>
          </div>
          <div className="env-result"><p role="status">{shown.length} of {rows.length} environments</p>
            {narrowed && <button type="button" className="project-text-link" onClick={() => {
              search.current?.focus()
              updateList({ query: undefined, placements: undefined })
            }}>Clear filters</button>}
            {readAt && <small>Configuration read {asTime(readAt)}</small>}
          </div>
          {!shown.length ? <EmptyState title="No matching environments" icon="environment">Change the search or clear the filters.</EmptyState>
            : list.layout === 'table' ? <table className="env-table" aria-label="Configured environments">
              <thead><tr><th scope="col">Environment</th><th scope="col">Service placements</th><th scope="col">Logical services</th><th scope="col" className="env-table-runtime">Runtime observation</th></tr></thead>
              <tbody>{shown.map(row => <tr key={row.id} className="pb-open" data-selected={activeEnvironment === row.id || undefined}>
                <th scope="row">
                  <span className="env-cell"><EntityIcon kind="environment" size={30}/><span>{environmentLink(row)}{mapLink(row)}</span></span>
                  <span className="env-table-compact-runtime">Runtime observation {observation(row)}</span>
                </th>
                <td>{count(row, row.placements)}</td><td>{count(row, row.services)}</td><td className="env-table-runtime">{observation(row)}</td>
              </tr>)}</tbody>
            </table> : <ul className="env-cards" aria-label="Configured environments">
              {shown.map(row => <li key={row.id} className="pb-panel env-card pb-open" data-selected={activeEnvironment === row.id || undefined}>
                <div className="env-card-title"><EntityIcon kind="environment" size={54}/><h2>{row.name}</h2></div>
                <AzureEnvironmentDetails azure={setups} environment={row.id}/>
                {azureOnly(row) ? <dl><div className="env-observation"><dt>Applications in Azure</dt>
                  <dd>{azureApplications(row)}</dd></div></dl>
                  : <dl>{inAzure(row.id).length > 0 && <div className="env-observation"><dt>Applications in Azure</dt><dd>{azureLinks(row.id)}</dd></div>}
                    <div><dt>Service placements</dt><dd>{count(row, row.placements)}</dd></div>
                    <div><dt>Logical services</dt><dd>{count(row, row.services)}</dd></div>
                    <div className="env-observation"><dt>Runtime observation</dt><dd><StatusBadge>Unavailable</StatusBadge></dd></div>
                  </dl>}
                <div className="env-card-actions">{environmentLink(row, true)}{mapLink(row)}</div>
              </li>)}
            </ul>}
        </> : <EmptyState title="No configured environments" icon="environment">An organization owner can create an environment in configuration.</EmptyState>}
      </div>
      {(scope || requested) && <div className="ops-context env-inspector">
        {selected && graph ? <>
          {hidden && <p className="notice" role="status">The selected environment is outside the filtered results.</p>}
          <OperationsLinks route={contextRoute} selection={selected} navigate={navigate}/>
          <DependencyInspector organization={organization} selection={selected} graph={graph} data={data} route={contextRoute}
            navigate={inspect} destination={destination} titleRef={heading}
            applications={selected.selected.kind === 'environment' && inAzure(selected.selected.id).length ? azureLinks(selected.selected.id) : undefined}/>
        </> : <EmptyState icon="environment" title={missingEnvironment ? 'Environment unavailable' : 'Resource unavailable'}>
          Select an environment or resource you can access.
        </EmptyState>}
        <WorkspaceLink className="project-text-link" route={{ ...route, business: undefined }} navigate={next => { pageHeading.current?.focus(); navigate(next) }}>Clear resource selection</WorkspaceLink>
      </div>}
    </div>}
  </section>
}
