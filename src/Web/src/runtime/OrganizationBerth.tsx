import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { useEffect, useState } from 'react'
import { HttpError, request, type Organization } from '../api'
import { berthReserved, useLocalBerth } from '../builds/WorkshopCargo'
import { EmptyState } from '../design/Primitives'
import { HarborRuntimeInspector } from '../harbor/HarborRuntimeInspector'
import { observeBerth } from '../harbor/observeBerth'
import { ConnectionReview } from './ConnectionReview'
import { ApplicationTemplate } from './OrchardTemplate'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'
import { RegistryImageReview } from './RegistryImageReview'
import type { RuntimeSources } from './registryImage'
import '../harbor/district/district.css'
import { workspaceHref, type WorkspaceLocation } from '../workspace/navigation'
import './runtime.css'

const essentials = 'elsa-essentials-development'
type ScopedDeployment = {
  environment: string; serviceName: string; targetId: string; canLink: boolean
  scopedPlacement: { serviceId: string; environmentId: string; revision: number; localLaunchId: string | null }
}

export default function OrganizationBerth({ organization, subject, token, route, navigate }: {
  organization: Organization; subject: string | null; token: string
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const root = '/api/orgs/' + organization.id
  const runtimeRoot = root + '/runtime'
  const scope = route.runtimePlacement
  const base = scope ? runtimeRoot + '/placements/' + encodeURIComponent(scope) : runtimeRoot
  const runtime = useLocalBerth(base, token)
  const [sources, setSources] = useState<RuntimeSources>()
  const [error, setError] = useState('')
  const [retry, setRetry] = useState(0)
  const [binding, setBinding] = useState<ScopedDeployment>()
  const [legacyLaunch, setLegacyLaunch] = useState<string>()
  const [bindingError, setBindingError] = useState('')
  const [linkError, setLinkError] = useState('')
  const [bindingRefresh, setBindingRefresh] = useState(0)
  const [linking, setLinking] = useState(false)
  const run = runtime.state?.run
  const launched = run?.launch.id
  const activeTemplate = run?.launch.source?.template?.id
  useEffect(() => {
    const controller = new AbortController()
    setError('')
    request<RuntimeSources>(runtimeRoot + '/sources', { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setSources(value)
    }).catch(reason => {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : 'Registry sources are unavailable.')
    })
    return () => controller.abort()
  }, [runtimeRoot, retry])
  useEffect(() => {
    if (!scope || !runtime.state?.enabled || route.template) return
    const controller = new AbortController()
    const options = { signal: controller.signal }
    async function readPlacement() {
      const value = await request<ScopedDeployment>(base + '/templates/' + encodeURIComponent(activeTemplate ?? essentials), options)
      if (options.signal.aborted) return
      setBinding(value)
      setBindingError('')
      const attached = value.scopedPlacement.localLaunchId
      if (attached && attached === launched) setLinkError('')
      if (!attached || attached === launched) return
      try {
        await request(base + '/berth/launches/' + encodeURIComponent(attached), options)
      } catch (reason) {
        if (!(reason instanceof HttpError) || reason.status !== 404) throw reason
        if (!options.signal.aborted) setLegacyLaunch(attached)
      }
    }
    setLegacyLaunch(undefined)
    void readPlacement().catch(reason => {
      if (!options.signal.aborted) setBindingError(reason instanceof Error ? reason.message : 'The deployment link is unavailable.')
    })
    return () => controller.abort()
  }, [scope, activeTemplate, base, launched, runtime.state?.enabled, route.template, bindingRefresh])
  async function linkPlacement() {
    if (!binding?.targetId || !scope || !launched || linking) return
    setLinking(true)
    setLinkError('')
    const selection = binding.scopedPlacement
    try {
      const saved = await request<ScopedDeployment['scopedPlacement']>(root + '/system/placements/' + encodeURIComponent(scope), {
        method:'PUT', headers:{ 'X-CSRF':token, 'Content-Type':'application/json' },
        body: JSON.stringify({ serviceId:selection.serviceId, environmentId:selection.environmentId, projectId:null,
          hostedDeploymentId:null, localLaunchId:launched, target:binding.targetId, expectedRevision:selection.revision }),
      })
      setBinding({ ...binding, scopedPlacement:saved })
    } catch (reason) {
      setLinkError(reason instanceof Error ? reason.message : 'The deployment could not be linked.')
      setBinding(undefined)
      setBindingRefresh(value => value + 1)
    }
    finally { setLinking(false) }
  }
  const observation = observeBerth(runtime.state, Boolean(runtime.error))
  function openDeployments() {
    navigate({ view:'deployments', organization:organization.id, runtimePlacement:scope })
  }
  const enabled = sources?.enabled && runtime.state?.enabled
  const canLaunch = Boolean(enabled && sources.canManage && runtime.state?.canLaunchHere && !runtime.error && !berthReserved(runtime.state?.run))
  function historyRoute(launch?: string, open = true): WorkspaceLocation {
    return { view: 'deployments', organization: organization.id, runtimePlacement: scope, harbor: open ? { launch, berthTab: 'history' } : undefined }
  }
  const placementActions = scope && <>
    <div className="harbor-actions">
      {binding && canLaunch && !legacyLaunch && <WorkspaceLink className="harbor-primary-action" route={{...route,template:essentials}} navigate={navigate}>Review Essentials template</WorkspaceLink>}
      {binding && canLaunch && !legacyLaunch && <WorkspaceLink route={{...route,template:'elsa-workbench-postgresql'}} navigate={navigate}>Review Workbench PostgreSQL</WorkspaceLink>}
      {legacyLaunch && <WorkspaceLink route={{view:'deployments', organization:organization.id,
        harbor:{launch:legacyLaunch,berthTab:'history'}}} navigate={navigate}>Inspect recorded organization launch</WorkspaceLink>}
      {binding?.canLink && run?.status === 'Running' && binding.scopedPlacement.localLaunchId !== launched &&
        <button type="button" className="harbor-primary-action" onClick={() => void linkPlacement()} disabled={linking}>{linking ? 'Linking deployment…' : 'Link deployment to placement'}</button>}
      {binding?.scopedPlacement.localLaunchId === launched && launched && <span className="pb-status" data-tone="success" role="status">Deployment linked</span>}
      {bindingError && <button type="button" onClick={() => setBindingRefresh(value => value + 1)}>Refresh placement</button>}
    </div>
    {linkError && <p className="notice" role="alert">{linkError}</p>}
    {bindingError && <p className="notice" role="alert">{bindingError}</p>}
  </>
  const connection = sources?.connections?.find(item => item.id === scope)
  const unavailable = error || !sources || !sources.enabled
  const sourceNotice = error ? <><p role="alert">{error}</p><button className="secondary" onClick={() => setRetry(retry + 1)}>Retry</button></>
    : !sources ? <p role="status">Loading deployment target…</p>
    : <EmptyState icon="target" title="No deployment target available">A trusted local Docker target is required to deploy a registry image.</EmptyState>
  return <section className="placement-deployment grid gap-3" aria-label="Organization deployments">
    {!scope && !route.template && !route.registryImage && <nav aria-label="Deployment tasks" className="flex flex-wrap gap-2">
      {sources?.enabled && sources.canManage &&
        <WorkspaceLink route={{view:'deployments', organization:organization.id, registryImage:true}} navigate={navigate} className="primary">Deploy a registry image</WorkspaceLink>}
      <WorkspaceLink route={{view:'marketplace', organization:organization.id, catalog:'applications'}} navigate={navigate} className="secondary">Application templates</WorkspaceLink>
      <WorkspaceLink route={{view:'deployment-preview',organization:organization.id}} navigate={navigate} className="secondary">Preview monitoring</WorkspaceLink>
      {sources?.connections?.map(item => <WorkspaceLink key={item.id} className="secondary" navigate={navigate}
        route={{view:'deployments', organization:organization.id, runtimePlacement:item.id}}>
        {item.application} · {item.environment} connections
      </WorkspaceLink>)}
    </nav>}
    {connection ? <ConnectionReview key={base} base={base} token={token} owner={organization.role === 'Owner'}
        application={connection.application} environment={connection.environment}/>
      : route.template ? <ApplicationTemplate key={route.template} template={route.template} base={base} token={token} workbench={Boolean(scope)}
          canLaunch={Boolean(runtime.state?.enabled && runtime.state.canManage && !runtime.error && !berthReserved(runtime.state.run))}
          launching={runtime.busy} launchError={runtime.actionError} onLaunch={runtime.launch} onInspect={openDeployments}/>
      : unavailable ? <section className="pb-panel placement-deployment-panel" aria-label="Deployment target">
          <PlacementDeploymentHeader title={scope ? 'Placement deployment' : 'Deployments'} step="receipt"/>
          {sourceNotice}
          {route.registryImage && <WorkspaceLink route={historyRoute(undefined, false)} navigate={navigate}>Back to deployments</WorkspaceLink>}
        </section>
      : route.registryImage && !scope && sources ? <RegistryImageReview base={base} token={token} sources={sources} launching={runtime.busy}
          canLaunch={canLaunch} launchError={runtime.actionError} onLaunch={runtime.launch} onInspect={openDeployments}/>
      : <HarborRuntimeInspector historyScope={subject ? JSON.stringify([subject, organization.id, scope ?? 'organization-berth']) : undefined}
          launchId={route.harbor?.launch} historyOpen={route.harbor?.berthTab === 'history' || Boolean(route.harbor?.launch)}
          onHistory={(id, open = true) => navigate(historyRoute(id, open))} historyHref={id => workspaceHref(historyRoute(id))} organizationRuntime
          placement={scope ? { environment: binding?.environment, application: binding?.serviceName, actions: placementActions } : undefined}
          projectName={organization.name} base={base} runtime={runtime} observed={observation}/>}
  </section>
}
