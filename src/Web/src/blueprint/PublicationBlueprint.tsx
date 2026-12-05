import { useEffect, useState } from 'react'
import { HttpError, request, type Project } from '../api'
import { EmptyState, EntityIcon, Inspector } from '../design/Primitives'
import type { EntityArtKey } from '../design/art/art'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import './blueprint.css'

type Shell = { name: string; path: string | null; features: string[] }
type Package = { id: string; version: string; sha512: string }
type Trace = {
  planId: string; buildId: string; publicationId: string; image: string; digest: string
  package: Package; packages?: Package[]; platform: string | null; baseImageDigest: string | null
  settingsHash: string | null; shells: Shell[]; declaredRoutes: { feature: string; method: string; path: string }[] | null
  endpoints: { packageId?: string; shell: string; feature: string; method: string; path: string }[]
  deployment: { id: string; status: string; revision: string | null } | null
}
type Node = 'package' | 'shell' | 'manifest' | 'build' | 'publication' | 'deployment'
const nodes: Record<Node, { label: string; icon: EntityArtKey }> = {
  package: {label:'Root package',icon:'package'}, shell: {label:'Shell settings',icon:'environment'},
  manifest: {label:'Reviewed manifest',icon:'manifest'}, build: {label:'Verified build',icon:'build'},
  publication: {label:'Published image',icon:'published'}, deployment: {label:'Hosted deployment',icon:'deployment'},
}

export default function PublicationBlueprint({ project, route, navigate }: {
  project: Project; route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const [trace, setTrace] = useState<Trace>()
  const [error,setError] = useState('')
  const [attempt,setAttempt] = useState(0)
  const [selected,setSelected] = useState<Node>(route.deployment ? 'deployment' : 'publication')
  useEffect(() => {
    if (!route.operation) return
    const controller = new AbortController()
    const query = route.deployment ? '?' + new URLSearchParams({deployment:route.deployment}) : ''
    const url = `/api/orgs/${project.organizationId}/projects/${project.id}/publications/${encodeURIComponent(route.operation)}/blueprint${query}`
    setError('')
    request<Trace>(url, {signal:controller.signal}).then(value => {
      if (!controller.signal.aborted) setTrace(value)
    }, reason => {
      if (!controller.signal.aborted) setError(reason instanceof HttpError && [401,403,404].includes(reason.status)
        ? 'This publication or deployment is unavailable to this account.' : 'The publication records could not be read.')
    })
    return () => controller.abort()
  }, [project.id,project.organizationId,route.operation,route.deployment,attempt])

  const packages = trace?.packages ?? (trace ? [trace.package] : [])
  const nodeLabel = (key: Node) => key === 'package' && packages.length > 1 ? 'Profile packages' : nodes[key].label
  const returnRoute: WorkspaceLocation = route.deployment
    ? {...route, view:'hosted-deployment', operation:route.deployment, deployment:undefined}
    : {...route, view:'candidates', operation:trace?.publicationId ?? route.operation}
  const nodeButton = (key: Node, detail: string) => <button type="button" className="blueprint-node" aria-pressed={selected === key}
    onClick={() => setSelected(key)}><EntityIcon kind={nodes[key].icon} size={52}/><span><strong>{nodeLabel(key)}</strong><small>{detail}</small></span></button>
  const link = (view: WorkspaceLocation['view'], operation: string, label: string) =>
    <WorkspaceLink route={{...route,view,operation,deployment:undefined}} navigate={navigate} className="secondary">{label}</WorkspaceLink>


  return <section className="publication-blueprint" aria-label="Publication Blueprint">
    <header className="blueprint-header"><div className="pb-entity-heading"><EntityIcon kind="blueprint" size={50}/><div>
      <h1>Publication Blueprint</h1><p>{project.name}</p></div></div>
      {(trace || error || !route.operation) && <WorkspaceLink route={returnRoute} navigate={navigate} className="secondary">{route.deployment ? 'Return to deployment' : 'Return to candidates'}</WorkspaceLink>}</header>
    {!route.operation ? <EmptyState icon="candidate" title="Select a published image">Open a published candidate to trace its build.</EmptyState>
      : error ? <div className="panel" role="alert">{error} <button type="button" className="secondary" onClick={() => setAttempt(n => n+1)}>Retry</button></div>
      : !trace ? <p role="status">Reading the publication records…</p> : <div className="blueprint-layout">
        <section className="blueprint-chart" aria-label="Publication relationships">
          <div className="blueprint-flow">
            <section><h2>Inputs</h2>{nodeButton('package', packages.map(p => `${p.id} ${p.version}`).join(', '))}
              {nodeButton('shell',trace.shells.map(shell => shell.name).join(', ') || 'No shell definitions recorded')}</section>
            <span className="blueprint-join blueprint-merge" aria-label="Package and settings are locked in the manifest">→</span>
            <section><h2>Plan</h2>{nodeButton('manifest',trace.platform ?? 'Build plan')}</section>
            <span className="blueprint-join" aria-label="Manifest used by the build">→</span>
            <section><h2>Build</h2>{nodeButton('build',trace.buildId.slice(0,8))}</section>
            <span className="blueprint-join" aria-label="Build produced the published image">→</span>
            <section><h2>Delivery</h2>{nodeButton('publication',trace.digest.slice(0,19))}
              {trace.deployment && <div className="blueprint-deployed"><span className="blueprint-edge">↓ deploys</span>{nodeButton('deployment',trace.deployment.status)}</div>}</section>
          </div>
          <section className="blueprint-routes" aria-label="Declared endpoints"><h2>Declared endpoints</h2>
            {trace.endpoints.length ? <ul>{trace.endpoints.map(r => <li key={JSON.stringify(r)}><EntityIcon kind="endpoint" size={30}/>
              <div><code>{r.method} {r.path}</code><small>{r.shell} shell · {r.feature} feature · {r.packageId ?? trace.package.id}</small></div></li>)}</ul>
              : <p>{trace.declaredRoutes?.length ? 'No recorded shell enables the declared routes.' : 'The selected packages declare no routes.'}</p>}
          </section>
        </section>
        <Inspector title={nodeLabel(selected)} className="blueprint-inspector">
          <EntityIcon kind={nodes[selected].icon} size={54}/>
          {selected === 'package' && <>{packages.map(p => <dl key={p.id}><dt>Package</dt><dd>{p.id} {p.version}</dd><dt>Archive SHA-512</dt><dd><code>{p.sha512}</code></dd></dl>)}{link('workshop',trace.planId,'Open source manifest')}</>}
          {selected === 'shell' && <><dl>{trace.shells.map(shell => <div key={shell.name}><dt>{shell.name}</dt><dd>Path prefix <code>/{shell.path?.replace(/^\/+/, '')}</code></dd>
            <dd>{shell.features.length ? shell.features.join(', ') : 'No enabled features recorded'}</dd></div>)}
            {trace.settingsHash && <><dt>Settings SHA-256</dt><dd><code>{trace.settingsHash}</code></dd></>}</dl>{link('workshop',trace.planId,'Open source manifest')}</>}
          {selected === 'manifest' && <><dl><dt>Plan</dt><dd><code>{trace.planId}</code></dd><dt>Base image digest</dt><dd><code>{trace.baseImageDigest ?? 'Unavailable'}</code></dd></dl>{link('workshop',trace.planId,'Open source manifest')}</>}
          {selected === 'build' && <><dl><dt>Build</dt><dd><code>{trace.buildId}</code></dd><dt>Source plan</dt><dd><code>{trace.planId}</code></dd></dl>{link('builds',trace.buildId,'Open build record')}</>}
          {selected === 'publication' && <><dl><dt>Image</dt><dd><code>{trace.image}</code></dd><dt>Publication</dt><dd><code>{trace.publicationId}</code></dd></dl>{link('candidates',trace.publicationId,'Open publication')}</>}
          {selected === 'deployment' && trace.deployment && <><dl><dt>Deployment outcome</dt><dd>{trace.deployment.status}</dd><dt>Recorded revision</dt><dd><code>{trace.deployment.revision ?? 'No successful revision recorded'}</code></dd><dt>Operation</dt><dd><code>{trace.deployment.id}</code></dd></dl><WorkspaceLink route={returnRoute} navigate={navigate} className="secondary">Inspect hosted deployment</WorkspaceLink></>}
        </Inspector>
      </div>}
  </section>
}
