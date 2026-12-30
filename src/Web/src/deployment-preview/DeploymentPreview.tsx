import { useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { HttpError, request, type Organization } from '../api'
import { EmptyState, EntityIcon } from '../design/Primitives'
import type { Placement, SystemInventory } from '../system/businessGraph'
import type { WorkspaceLocation } from '../workspace/navigation'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { ChangeStep, DeploymentPreview } from './contract'
import { useLocalDocker } from '../workspace/localDocker'
import { MonitoringSetup, MonitoringReview } from './MonitoringDeployment'
import { HarborConstruction } from './HarborConstruction'
import './preview.css'

type Navigate = (next: WorkspaceLocation, replace?: boolean) => void
type Props = { token: string; organization: Organization; route: WorkspaceLocation; navigate: Navigate }
type Selection = NonNullable<WorkspaceLocation['preview']>
type Read<T> = { path: string; scope: string; revision: number; value?: T; error?: string }

function readError(error: unknown) {
  if (error instanceof HttpError) {
    if (error.status === 401) return 'Your session has ended. Sign in again to continue.'
    if (error.status === 403 || error.status === 404) return 'This configuration is unavailable or you no longer have access to it.'
    if (error.status === 400 || error.status === 409) return error.message
  }
  return 'Packboat could not read the saved configuration. You can try again.'
}

// A result stays associated with the exact request, including an explicit retry.
function useRead<T>(path: string, revision: number, scope: string) {
  const [result, setResult] = useState<Read<T>>()
  useEffect(() => {
    const controller = new AbortController()
    request<T>(path, { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setResult({ path, scope, revision, value })
    }, reason => {
      if (!controller.signal.aborted) setResult({ path, scope, revision, error: readError(reason) })
    })
    return () => controller.abort()
  }, [path, revision, scope])
  return result?.path === path && result.scope === scope && result.revision === revision ? result : undefined
}

type OpenExecution = {
  id: string; application: string; environment: string; applicationName: string; environmentName: string;
  path: string; status: string; approvedUtc: string
}

function OpenExecutions({ base, route, navigate }: { base: string; route: WorkspaceLocation; navigate: Navigate }) {
  const title = useId()
  const [revision, retry] = useState(0)
  const result = useRead<OpenExecution[]>(base + '/monitoring/executions/open', revision, route.view)
  if (!result || result.value?.length === 0) return null
  return <section className="pb-panel dp-recovery dp-open-executions" aria-labelledby={title}>
    <h2 id={title}>Open monitoring deployments</h2>
    {result.error ? <><p role="alert">Could not read open monitoring deployments. {result.error}</p>
      <button type="button" className="dp-text-link" onClick={() => retry(value => value + 1)}>Retry open deployments</button></> :
      <ul>{result.value?.map(item => <li key={item.id} className="pb-open">
        <WorkspaceLink route={{ ...route, preview: { application: item.application, environment: item.environment, execution: item.id } }}
          navigate={navigate} className="dp-text-link pb-open-link">Inspect {item.applicationName} · {item.environmentName} · GET {item.path}</WorkspaceLink>
        <span>{item.status} · Approved <time dateTime={item.approvedUtc}>{new Date(item.approvedUtc).toLocaleString()}</time></span>
      </li>)}</ul>}
  </section>
}

function previewPath(base: string, selection: Selection) {
  const query = new URLSearchParams({ environment: selection.environment!, application: selection.application! })
  if (selection.monitor) query.set('monitor', selection.monitor)
  return base + '/deployment-previews/http-monitor/v1?' + query
}

function Configure({ route, navigate, environment }: { route: WorkspaceLocation; navigate: Navigate; environment?: string }) {
  return <WorkspaceLink className="dp-text-link" route={{ view: 'system-configuration', organization: route.organization,
    project: route.project, business: environment ? { environment } : undefined }} navigate={navigate}>Configure environments and services</WorkspaceLink>
}

function Choices({ inventory, route, navigate, base, onReload, deployment }: {
  inventory: SystemInventory; route: WorkspaceLocation; navigate: Navigate; base: string; onReload: () => void; deployment?: ReactNode
}) {
  const selection = route.preview ?? {}
  const field = useId()
  const environment = inventory.environments.find(item => item.id === selection.environment)
  const services = new Map(inventory.services.map(item => [item.id, item.name]))
  const projects = new Map(inventory.projects.map(item => [item.id, item.name]))
  const label = (item: Placement) => (services.get(item.serviceId) ?? 'Unavailable service') + ' · ' + (item.projectId ? projects.get(item.projectId) ?? 'Unavailable project' : 'Direct deployment')
  const placements = inventory.placements.filter(item => item.environmentId === environment?.id)
    .sort((a, b) => label(a).localeCompare(label(b)) || a.id.localeCompare(b.id))
  const application = placements.find(item => item.id === selection.application)
  const monitors = placements.filter(item => item.id !== application?.id)
  const monitor = monitors.find(item => item.id === selection.monitor)
  const badEnvironment = Boolean(selection.environment && !environment)
  const badApplication = Boolean(selection.application && !application)
  const badMonitor = Boolean(selection.monitor && !monitor)
  const valid = Boolean(environment && application && !badMonitor)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const active = useRef<AbortController | null>(null)

  useEffect(() => {
    setBusy(false)
    setError('')
    return () => active.current?.abort()
  }, [base, route.view, selection.environment, selection.application, selection.monitor])

  function change(next: Selection) {
    active.current?.abort()
    navigate({ ...route, preview: next }, true)
  }
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (!valid || busy) return
    const controller = new AbortController()
    active.current = controller
    setBusy(true)
    setError('')
    try {
      const result = await request<DeploymentPreview>(previewPath(base, selection), { signal: controller.signal })
      if (!controller.signal.aborted) navigate({ ...route, preview: { ...selection, fingerprint: result.fingerprint } })
    } catch (reason) {
      if (!controller.signal.aborted) setError(readError(reason))
    } finally { if (!controller.signal.aborted) setBusy(false) }
  }
  const configure = inventory.canManage && <Configure route={route} navigate={navigate} environment={environment?.id}/>
  if (!inventory.environments.length && !selection.environment) return <div className="pb-panel dp-blank">
    <EmptyState title="No saved environments" icon="environment" action={configure}>A saved environment with an application is needed for this preview.
      {!inventory.canManage && ' An organization owner can configure one.'}</EmptyState></div>

  return <form className="pb-panel dp-chooser" onSubmit={submit} aria-label="Monitoring preview choices">
    <div className="dp-chooser-heading"><EntityIcon kind="endpoint" size={40}/><div>
      <h2>Choose what to monitor</h2><p>Review how an HTTP monitor would connect to an application in a saved environment.</p>
    </div></div>
    <div className="dp-inputs">
      <div><label htmlFor={field + '-environment'}>Environment</label><select id={field + '-environment'} className="field" value={selection.environment ?? ''} onChange={event => change({ environment: event.target.value || undefined })}>
        <option value="">Select an environment</option>{badEnvironment && <option value={selection.environment} disabled>Unavailable environment</option>}
        {inventory.environments.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select></div>
      <div><label htmlFor={field + '-application'}>Application</label><select id={field + '-application'} className="field" value={selection.application ?? ''} disabled={!environment || !placements.length}
        onChange={event => change({ ...selection, application: event.target.value || undefined, fingerprint: undefined })}>
        <option value="">Select an application</option>{badApplication && <option value={selection.application} disabled>Unavailable application</option>}
        {placements.map(item => <option key={item.id} value={item.id}>{label(item)}</option>)}
      </select></div>
      <div><label htmlFor={field + '-monitor'}>Monitoring service</label><select id={field + '-monitor'} className="field" value={selection.monitor ?? ''} disabled={!application}
          onChange={event => change({ ...selection, monitor: event.target.value || undefined, fingerprint: undefined })}>
        <option value="">New monitoring service</option>{badMonitor && <option value={selection.monitor} disabled>Unavailable monitoring selection</option>}
        {monitors.map(item => <option key={item.id} value={item.id}>{label(item)}</option>)}
      </select></div>
    </div>
    {(badEnvironment || badApplication || badMonitor) && <p className="notice" role="alert">
      {badEnvironment ? 'The selected environment is unavailable.' : badApplication ? 'The selected application is unavailable in this environment.'
        : 'Choose a different monitoring service or select New monitoring service.'} Review your choices before continuing.
    </p>}
    {environment && !placements.length && <div className="dp-help" role="status"><strong>No applications are configured in this environment.</strong>
      <p>Choose another environment{inventory.canManage ? ' or configure a service placement.' : ' or ask an organization owner to configure a service placement.'}</p>{configure}</div>}
    {!environment && !inventory.placements.length && inventory.environments.length > 0 && <div className="dp-help">
      <p>No application placements are available to review in this organization.</p>{configure || 'An organization owner can configure a placement.'}</div>}
    {error && <div className="notice" role="alert">{error} <button type="button" className="dp-text-link" onClick={onReload}>Reload choices</button></div>}
    {deployment}
    <div className="dp-submit"><button className={deployment ? "secondary" : "primary"} type="submit" disabled={!valid || busy}>{busy ? 'Reading configuration…' : 'Preview changes'}</button>
      <span>Preview only. No resources will be changed.</span></div>
  </form>
}

function Action({ step }: { step: ChangeStep }) {
  return <span className="dp-action" data-action={step.action}>{step.action}</span>
}

function Prerequisites({ step, steps }: { step: ChangeStep; steps: ChangeStep[] }) {
  if (!step.dependsOn.length) return null
  const indices = step.dependsOn.map(id => steps.findIndex(item => item.id === id) + 1)
  return <small className="dp-prerequisite">Requires {indices.length === 1 ? 'step' : 'steps'} {indices.join(' and ')}</small>
}

function Sequence({ preview, selected, onSelect }: { preview: DeploymentPreview; selected?: string; onSelect?: (id: string) => void }) {
  return <ol className={'dp-sequence' + (onSelect ? ' dp-compact-sequence' : '')} aria-label="Planned changes">
    {preview.steps.map((step, index) => <li key={step.id}>
      {onSelect ? <button type="button" aria-pressed={step.id === selected} onClick={() => onSelect(step.id)}>
        <span className="dp-index">{index + 1}</span><span>{step.title}</span><Action step={step}/></button>
        : <><span className="dp-index" aria-hidden="true">{index + 1}</span><div className="dp-step-copy">
          <div className="dp-step-title"><h3>{step.title}</h3><Action step={step}/></div>
          <p>{step.detail}</p><Prerequisites step={step} steps={preview.steps}/>
        </div></>}
    </li>)}
  </ol>
}

function Impact({ preview }: { preview: DeploymentPreview }) {
  const requirements = { HttpEndpoint: 'Application endpoint', MonitorArtifact: 'Monitoring image', RetainedStorage: 'Persistent storage' }
  return <div className="dp-impact">
    <section className="dp-impact-panel" aria-label="Data and access"><h2>Data and access</h2>
      <dl><dt>Monitoring data</dt><dd>{preview.dataPolicy}</dd><dt>Credentials</dt>
        <dd>{preview.secretReferences.length ? <ul>{preview.secretReferences.map(ref => <li key={ref.resource + ':' + ref.id}>{ref.resource} · <code>{ref.id}</code></li>)}</ul> : 'None requested for this HTTP check.'}</dd></dl>
    </section>
    <section className="dp-impact-panel dp-requirements" aria-label="Unresolved requirements"><h2>Before deployment</h2>
      {preview.requirements.length ? <ul>{preview.requirements.map(item => <li key={item.kind + item.resource}><strong>{requirements[item.kind]}</strong><span>{item.detail}</span></li>)}</ul> : <p>No outstanding requirements were reported.</p>}
    </section>
  </div>
}

function Evidence({ preview }: { preview: DeploymentPreview }) {
  const names = new Map([['application', preview.application.name], ['monitor', preview.monitor?.name ?? 'New monitoring service']])
  return <details className="dp-evidence"><summary>Review details</summary><dl>
    <dt>HTTP endpoint binding</dt><dd>{names.get(preview.binding.source) ?? preview.binding.source} → {names.get(preview.binding.target) ?? preview.binding.target}</dd>
    <dt>Environment revision</dt><dd>{preview.environment.revision}</dd>
    <dt>Application project</dt><dd>{preview.application.projectName} · placement revision {preview.application.revision}</dd>
    {preview.monitor && <><dt>Monitoring project</dt><dd>{preview.monitor.projectName} · placement revision {preview.monitor.revision}</dd></>}
    <dt>Blueprint</dt><dd>{preview.blueprint} · version {preview.version}</dd><dt>Reviewed fingerprint</dt><dd><code>{preview.fingerprint}</code></dd>
  </dl></details>
}

function Reviewed({ preview, harbor, selection, setSelection, children }: { preview: DeploymentPreview; harbor: boolean;
  selection: string; setSelection: (id: string) => void; children: ReactNode }) {
  const step = preview.steps.find(item => item.id === selection) ?? preview.steps[0]
  const focusHeading = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    if (document.activeElement === document.body) focusHeading.current?.focus({ preventScroll: true })
  }, [])
  return <>
    <div className="dp-review-context"><div><EntityIcon kind="environment" size={25}/><strong>{preview.environment.name}</strong>
      <span aria-hidden="true">/</span><strong>{preview.application.name}</strong><span>({preview.application.projectName})</span></div>{children}</div>
    {harbor ? <><div className="dp-harbor-workspace">
      <div className="dp-construction"><HarborConstruction preview={preview} selectedStep={step.id} onSelectStep={setSelection}/></div>
      <aside className="pb-panel dp-inspector" aria-label="Change inspector"><p className="pb-kicker">Change inspector</p>
        <h2 ref={focusHeading} tabIndex={-1}>{step.title}</h2><Action step={step}/><p className="dp-selected-detail" aria-live="polite">{step.detail}</p>
        <Prerequisites step={step} steps={preview.steps}/>
        <h3>Planned changes</h3><Sequence preview={preview} selected={step.id} onSelect={setSelection}/>
      </aside>
    </div><Impact preview={preview}/></> : <div className="dp-workbench-review">
      <section className="pb-panel dp-plan"><h2 ref={focusHeading} tabIndex={-1}>Planned changes</h2><Sequence preview={preview}/></section><Impact preview={preview}/>
    </div>}
    <Evidence preview={preview}/>
  </>
}

function Review({ base, route, navigate, inventory, onReload }: {
  base: string; route: WorkspaceLocation; navigate: Navigate; inventory: SystemInventory; onReload: () => void
}) {
  const selection = route.preview!
  const [revision, setRevision] = useState(0)
  const path = previewPath(base, selection)
  const [step, setStep] = useState('monitor')
  const result = useRead<DeploymentPreview>(path, revision, route.view)
  const preview = result?.value
  const edit = <WorkspaceLink route={{ ...route, preview: { ...selection, fingerprint: undefined } }} navigate={navigate} className="dp-text-link">Change selection</WorkspaceLink>
  if (!result) return <p role="status" className="dp-message">Checking the reviewed configuration…</p>
  if (result.error || !preview) return <div className="pb-panel dp-recovery"><h2>Preview unavailable</h2>
    <p role="alert">{result.error}</p><div className="dp-controls"><button type="button" className="secondary" onClick={onReload}>Try again</button>{edit}
      {inventory.canManage && <Configure route={route} navigate={navigate}/>}</div></div>
  if (preview.fingerprint !== selection.fingerprint) return <div className="pb-panel dp-recovery">
    <h2>Saved configuration changed</h2><p role="status">The selected configuration now differs from the version you reviewed. Refresh the preview to see the current changes.</p>
    <div className="dp-controls"><button type="button" className="primary" onClick={() =>
      navigate({ ...route, preview: { ...selection, fingerprint: preview.fingerprint } })}>Refresh preview</button>{edit}</div>
    <details className="dp-evidence"><summary>Previous review details</summary><p>Reviewed fingerprint</p><code>{selection.fingerprint}</code></details>
  </div>
  return <Reviewed preview={preview} harbor={route.view === 'harbor-change-preview'} selection={step} setSelection={setStep}>
    <div className="dp-controls">{edit}<button type="button" className="dp-text-link" onClick={() => setRevision(value => value + 1)}>Check for changes</button></div>
  </Reviewed>
}

export default function DeploymentChangePreview({ organization, route, navigate, token }: Props) {
  const localDocker = useLocalDocker()
  const [revision, setRevision] = useState(0)
  const base = '/api/orgs/' + encodeURIComponent(organization.id) + '/system'
  const selected = route.preview ?? {}
  const result = useRead<SystemInventory>(base, revision, route.view + (selected.fingerprint ? '/review' : '/choose'))
  const inventory = result?.value
  const harbor = route.view === 'harbor-change-preview'
  const location = { ...route, organization: organization.id }
  const review = Boolean(selected.fingerprint)
  const reset = () => setRevision(value => value + 1)
  const savedApplication = inventory?.placements.find(item => item.id === selected.application && item.environmentId === selected.environment)
  const unavailable = !inventory?.environments.some(item => item.id === selected.environment) || !savedApplication ||
    Boolean(selected.monitor && (selected.monitor === selected.application || !inventory?.placements.some(item => item.id === selected.monitor && item.environmentId === selected.environment)))
  return <section className={'dp-page' + (harbor ? ' dp-harbor' : '')} aria-label="HTTP monitoring preview">
    <header className="dp-heading"><div><p className="pb-kicker">{harbor ? 'Harbor construction' : 'Deployment changes'}</p><h1>{selected.execution ? 'Monitoring deployment' : 'Preview HTTP monitoring'}</h1></div>
      <nav className="dp-controls" aria-label="Preview navigation"><WorkspaceLink route={{ ...location, view:localDocker ? 'deployments' : 'applications', preview:undefined }}
        navigate={navigate} className="dp-text-link">Return to {localDocker ? 'deployments' : 'applications'}</WorkspaceLink></nav>
    </header>
    {inventory && !review && !selected.execution && <OpenExecutions base={base} route={location} navigate={navigate}/>}
    {!result ? <p role="status" className="dp-message">Reading environments and services…</p> : result.error || !inventory ?
      <div className="pb-panel dp-recovery"><h2>Configuration unavailable</h2><p role="alert">{result.error}</p>
        <button type="button" className="secondary" onClick={reset}>Try again</button></div> :
      selected.execution ? <MonitoringReview key={organization.id + selected.execution} base={base} token={token}
        route={location} navigate={navigate} canManage={inventory.canManage}/> :
      review && unavailable ? <div className="pb-panel dp-recovery"><h2>Reviewed selection unavailable</h2>
        <p role="alert">An environment or service in this review is unavailable. Choose a placement you can access.</p>
        <div className="dp-controls"><WorkspaceLink route={{ ...location, preview: { ...selected, fingerprint: undefined } }} navigate={navigate}
          className="secondary">Change selection</WorkspaceLink><button type="button" className="dp-text-link" onClick={reset}>Try again</button>
          {inventory.canManage && <Configure route={location} navigate={navigate}/>}</div></div> :
      review ? <Review key={[organization.id, selected.environment, selected.application, selected.monitor, selected.fingerprint].join('/')}
        base={base} route={location} navigate={navigate} inventory={inventory} onReload={reset}/> :
      <Choices inventory={inventory} route={location} navigate={navigate} base={base} onReload={reset}
        deployment={savedApplication && !selected.monitor && <MonitoringSetup key={organization.id + savedApplication.id} base={base} token={token}
          route={location} navigate={navigate} canManage={inventory.canManage}/>}/>}
  </section>
}
