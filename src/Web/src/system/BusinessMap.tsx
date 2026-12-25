import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { Organization } from '../api'
import { EmptyState, EntityIcon } from '../design/Primitives'
import { HealthSignal, useSignalMotion } from '../design/HealthSignals'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { kinds, nodeKey, type Binding, type BusinessNode, type NodeKind } from './businessGraph'
import { asTime, DependencyInspector } from './DependencyInspector'
import { MapEnvironmentLayer, MapLayerHeading, MapRelationshipList } from './EnvironmentMapLayers'
import { observedRelationship, PlacementEndpointEvidence, usePlacementEndpoint } from './PlacementEndpointEvidence'
import { EnvironmentControl, OperationsLinks, useOperationsContext } from './OperationsContext'
import { environmentLocation, selectionLocation, type MapGraph, type Navigate } from './operationsSelection'
import './business-map.css'

const art = { service: 'stack', placement: 'deployment', project: 'project', environment: 'environment', feed: 'feed', registry: 'registry' } as const

function DependencyDiagram({ selected, graph, degraded, destination, navigate }: {
  selected: BusinessNode; graph: MapGraph; degraded?: Binding; destination: (node: BusinessNode) => WorkspaceLocation; navigate: Navigate
}) {
  const field = useRef<HTMLDivElement>(null)
  const [lines, setLines] = useState<string[]>([])
  const incoming = graph.bindings.filter(edge => edge.target === selected.key)
  const outgoing = graph.bindings.filter(edge => edge.source === selected.key)
  useLayoutEffect(() => {
    const diagram = field.current!
    const elements = new Map(Array.from(diagram.querySelectorAll<HTMLElement>('[data-map-node]')).map(el => [el.dataset.mapNode!, el]))
    function redraw() {
      const area = diagram.getBoundingClientRect()
      if (area.width < 600) { setLines([]); return }
      const paths = graph.bindings.filter(edge => edge.source === selected.key || edge.target === selected.key).flatMap(edge => {
        const a = elements.get(edge.source)?.getBoundingClientRect(), b = elements.get(edge.target)?.getBoundingClientRect()
        if (!a || !b) return []
        const start = a.right - area.left, end = b.left - area.left - 2
        const from = a.top + a.height / 2 - area.top, to = b.top + b.height / 2 - area.top, middle = (start + end) / 2
        return [`M ${start} ${from} H ${middle} V ${to} H ${end}`]
      })
      setLines(paths)
    }
    const observer = new ResizeObserver(redraw)
    observer.observe(diagram)
    for (const element of elements.values()) observer.observe(element)
    redraw()
    return () => observer.disconnect()
  }, [selected.key, graph])
  function neighbors(edges: Binding[], inbound: boolean) {
    return <div className="bm-column"><h3>{inbound ? 'Incoming bindings' : 'Outgoing bindings'}</h3>
      <div className="bm-node-list">{edges.length ? edges.map(edge => {
        const other = graph.nodes.get(inbound ? edge.source : edge.target)!
        return <div data-map-node={other.key} key={other.key + edge.label} className="bm-node">
          <WorkspaceLink route={destination(other)} navigate={navigate}>
            <span className="bm-node-kind"><EntityIcon kind={art[other.kind]} size={23}/>{kinds[other.kind]}</span>
            <strong>{other.name}</strong><span className="bm-relation">{edge.label}</span>
            {edge === degraded && <span className="bm-observed-state"><HealthSignal kind="smoke"/>Degraded HTTP dependency</span>}
          </WorkspaceLink>
        </div>
      }) : <p className="bm-no-binding">None configured</p>}</div>
    </div>
  }
  return <section className="bm-diagram" aria-label="Configured dependency map">
    <div className="bm-diagram-field" ref={field}>
      <svg className="bm-edges" aria-hidden="true"><defs><marker id="bm-arrow" viewBox="0 0 8 8" refX="7" refY="4" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M1 1L7 4L1 7" fill="none" stroke="currentColor"/></marker></defs>
        {lines.map((d, i) => <path key={i} d={d} fill="none" stroke="currentColor" markerEnd="url(#bm-arrow)"/>)}</svg>
      {neighbors(incoming, true)}
      <div className="bm-column bm-center"><h3>Selected resource</h3><div className="bm-node-list">
        <div className="bm-current" data-map-node={selected.key}>
          <EntityIcon kind={art[selected.kind]} size={44}/><span className="bm-node-kind">{kinds[selected.kind]}</span><strong>{selected.name}</strong>
        </div>
      </div></div>
      {neighbors(outgoing, false)}
    </div>
  </section>
}

export default function BusinessMap({ organization, route, navigate }: { organization: Organization; route: WorkspaceLocation; navigate: Navigate }) {
  const layer = route.mapLayer
  const scope = route.business?.environment
  const requested = route.business?.node
  const mapRoute: WorkspaceLocation = layer && scope && !requested
    ? { ...route, business: { environment: scope, node: nodeKey('environment', scope) } }
    : route
  const context = useOperationsContext(organization, mapRoute)
  const { data, fullGraph, graph, nodes, selected, selection, loading, readAt, error, refresh, missingEnvironment } = context
  const relationship = (layer === 'resources' || layer === 'evidence') ? observedRelationship(graph, selection) : undefined
  const endpoint = usePlacementEndpoint(organization.id, relationship, readAt)
  const motion = useSignalMotion()
  const titleRef = useRef<HTMLHeadingElement>(null)
  const layerHeading = useRef<HTMLHeadingElement>(null)
  const focus = useRef<'inspector' | 'layer' | undefined>(undefined)
  const destination = (node: BusinessNode) => selectionLocation(mapRoute, node, fullGraph)
  useEffect(() => {
    if (!layer && selected && !requested) navigate(destination(selected), true)
  }, [layer, selected, requested, route, navigate])

  useLayoutEffect(() => {
    const target = focus.current === 'inspector' ? titleRef.current : focus.current === 'layer' ? layerHeading.current : null
    if (target) { target.focus(); focus.current = undefined }
  }, [layer, scope, selected?.key, requested])

  function go(next: WorkspaceLocation, target: 'inspector' | 'layer') {
    if (next.mapLayer === layer && next.business?.node === mapRoute.business?.node && next.business?.environment === scope) {
      (target === 'inspector' ? titleRef.current : layerHeading.current)?.focus()
    } else focus.current = target
    navigate(next)
  }
  const followNode = (next: WorkspaceLocation) => go(next, 'inspector')
  const followLayer = (next: WorkspaceLocation) => go(next, 'layer')
  function chooseEnvironment(environment?: string): WorkspaceLocation {
    const next = { ...mapRoute, mapLayer: environment ? 'resources' as const : 'environments' as const }
    if (!environment) return { ...next, business: { node: selected?.placement?.service?.key ?? (selected?.kind === 'service' ? selected.key : undefined) } }
    if (requested && (selected?.kind === 'service' || selected?.placement?.service)) {
      // The service survives a change of environment. A placement belongs to its original scope.
      return environmentLocation({ ...next, business: { environment: scope, node: selected.key } }, environment, fullGraph)
    }
    return { ...next, business: { environment, node: nodeKey('environment', environment) } }
  }

  return <section className="bm-page" data-layered={layer ? true : undefined} data-signal-motion={motion.animate ? 'on' : 'off'} aria-label="Business map">
    <header className="bm-heading"><div><h1>Business map</h1><p>Configured services, deployments and project resources in {organization.name}.</p>
      <div className="bm-refresh">{readAt && <small>Read {asTime(readAt)}</small>}
        <button type="button" className="project-text-link" aria-disabled={loading} onClick={() => { if (!loading) refresh() }}>
          {loading ? 'Reading map…' : 'Refresh map'}</button></div></div>
      <div className="bm-read">
        <WorkspaceLink route={{ view:'business-connected-services', organization:organization.id, project:route.project, business:mapRoute.business, mapLayer:layer }}
          navigate={next => { document.getElementById('workspace-main')?.focus({ preventScroll: true }); navigate(next) }}
          className="secondary">{layer ? 'Recorded observations' : 'Connected services'}</WorkspaceLink>
        {!layer && organization.role === 'Owner' && <WorkspaceLink route={{ ...route, view: 'system-configuration' }} navigate={navigate} className="secondary">Configure environments and services</WorkspaceLink>}
      </div>
    </header>
    <nav className="ops-links" aria-label="Map views">
      <WorkspaceLink route={{ ...mapRoute, mapLayer: undefined }} current={!layer} navigate={navigate}>Relationships</WorkspaceLink>
      <WorkspaceLink route={{ ...route, mapLayer: layer ?? (scope ? 'resources' : 'environments') }}
        current={Boolean(layer)} navigate={followLayer}>Layered map</WorkspaceLink>
    </nav>
    {error && <p className="notice" role="alert">{error}{data && ' Showing the last successful read.'}</p>}
    {!data && loading && <p role="status">Reading configured resources…</p>}
    {data && graph && fullGraph && <>
      {layer && <nav className="ops-links" aria-label="Map layers">
        <WorkspaceLink route={{ ...mapRoute, mapLayer: 'environments' }} navigate={followLayer} current={layer === 'environments'}>Environments</WorkspaceLink>
        {scope && <WorkspaceLink route={{ ...mapRoute, mapLayer: 'resources' }} navigate={followLayer} current={layer === 'resources'}>Resources</WorkspaceLink>}
        {(layer === 'evidence' || selection?.realization) && scope &&
          <WorkspaceLink route={{ ...mapRoute, mapLayer: 'evidence' }} navigate={followLayer} current={layer === 'evidence'}>Deployment evidence</WorkspaceLink>}
      </nav>}
      {layer === 'environments' ? <MapEnvironmentLayer environments={data.environments} graph={fullGraph} scope={scope}
        destination={chooseEnvironment} navigate={followLayer} heading={layerHeading}/> : <>
      <div className="bm-controls">
        <EnvironmentControl data={data} route={mapRoute} missing={missingEnvironment}
          change={environment => {
            if (!layer) { navigate(environmentLocation(route, environment, fullGraph)); return }
            const next = chooseEnvironment(environment)
            if (next.mapLayer === layer) navigate(next)
            else followLayer(next)
          }}/>
        <label>Inspect resource<select value={selected?.key ?? ''} disabled={!nodes.length || Boolean(missingEnvironment)} onChange={event => {
          const node = graph.nodes.get(event.target.value)
          if (node) navigate(destination(node))
        }}>
          {!selected && <option value="">Select a resource</option>}
          {selected && !graph.nodes.has(selected.key) && <option value={selected.key}>{selected.name}</option>}
          {(Object.keys(kinds) as NodeKind[]).map(kind => {
            const group = nodes.filter(node => node.kind === kind)
            return group.length > 0 && <optgroup key={kind} label={kinds[kind]}>{group.map(node => <option key={node.key} value={node.key}>{node.name}</option>)}</optgroup>
          })}
        </select></label>
      </div>
      {selected && selection ? <div className="bm-workspace">
        <div className="bm-layer-stack">
          {layer && <MapLayerHeading route={mapRoute} selection={selection} graph={graph} heading={layerHeading} navigate={followLayer}/>}
          {relationship && <PlacementEndpointEvidence relationship={relationship} read={endpoint} motion={motion}
            route={mapRoute} navigate={navigate} destination={destination} inspect={followNode}/>}
          {layer !== 'evidence' && <DependencyDiagram selected={selected} graph={graph} destination={destination} navigate={followNode}
            degraded={endpoint?.state === 'Degraded' ? relationship?.edge : undefined}/>}
          {layer === 'resources' && <MapRelationshipList selected={selected} graph={graph} destination={destination} navigate={followNode}/>}
        </div>
        <div className="ops-context">
          <OperationsLinks route={mapRoute} selection={selection} navigate={navigate}/>
          <DependencyInspector organization={organization} selection={selection} graph={graph} data={data} route={mapRoute}
            destination={destination} navigate={navigate} titleRef={titleRef}/>
        </div>
      </div> : <div className="bm-layer-stack">
        {layer && <MapLayerHeading route={mapRoute} graph={graph} heading={layerHeading} navigate={followLayer}/>}
        <div className="pb-panel bm-empty"><EmptyState icon="connection" title={missingEnvironment ? 'Environment unavailable' : requested ? 'Resource unavailable' : 'No configured resources'}>
          {missingEnvironment || requested ? 'Select an environment or resource you can access.' : 'This organization has no recorded services, environments or image projects yet.'}
        </EmptyState>{requested && <WorkspaceLink route={{ ...route, business: { environment: scope } }}
          className="project-text-link" navigate={layer ? followLayer : navigate}>Clear resource selection</WorkspaceLink>}</div>
      </div>}
      </>}
    </>}
  </section>
}
