import { Fragment, useEffect, useState } from 'react'
import { request } from '../api'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'
import type { ExternalLaunch, ImageReview, OrchardBinding, PostgresLayout } from './registryImage'

type Description = Omit<OrchardBinding, 'volumeId' | 'placement'> & {
  name: string; registry: string; repository: string; reference: string; digest: string; sourceDigest: string
  platform: string; targetPlatform: string | null; compatible: boolean; enabled: boolean; canManage: boolean
  containerPort: number; appPath: string; contractAvailable: boolean; contractDigest: string
  contract: { settings: { environment: Record<string, string> } }
  placement?: string; environment?: string; serviceName?: string; engineId?: string; targetId?: string
}

export function OrchardFacts({ binding, recorded = false }: { binding: OrchardBinding | Description; recorded?: boolean }) {
  return <>
    {binding.contractDigest && <><dt>Template contract</dt><dd><code>{binding.contractDigest}</code></dd></>}
    <StorageFacts binding={binding} recorded={recorded}/>
    <dt>HTTP probe</dt><dd><code>{binding.readinessPath}</code></dd>
    <ProjectionFacts binding={binding}/>
  </>
}

function ProjectionFacts({ binding }: {binding: OrchardBinding | Description}) {
  const projection = binding.environmentProjection
  if (!projection) return null
  const target = binding.projectionTarget
  const preparation = target?.auxiliarySqlite
  return <>
    <dt>PostgreSQL layout</dt><dd>{projection.layout === 'shared-primary' ? 'Shared primary' : 'Paired diagnostics'}</dd>
    {target && <><dt>Migration policy</dt><dd>{target.disposableBootstrap
      ? <><code>AutoMigrate</code> · Applies schema migrations to verified empty disposable stores</>
      : <><code>Validate</code> · Checks the schema at startup</>}</dd></>}
    {preparation && <><dt>Auxiliary SQLite preparation</dt><dd>Revision {preparation.revision}
      <details><summary>Preparation identity</summary>
        <dl className="harbor-facts">
          <dt>Preparation</dt><dd><code>{preparation.id}</code></dd>
          <dt>SHA-256</dt><dd><code>{preparation.sha256}</code></dd>
        </dl>
      </details>
    </dd></>}
    {projection.assignments.map(({ slot, selection, connection }) => {
      const name = slot === 'primary-persistence' ? 'Shared' : 'Diagnostics'
      return <Fragment key={slot}>
        <dt>{name} connection</dt><dd>{selection.kind === 'explicit' ? 'Explicit assignment' : 'Environment default'}
          {' · '}revision {selection.revision}
          <details><summary>{name} connection identity</summary>
          <dl className="harbor-facts">
            <dt>Assignment</dt><dd><code>{selection.id}</code> · revision {selection.revision}</dd>
            <dt>Connection</dt><dd><code>{connection.id}</code> · revision {connection.revision}</dd>
            <dt>Resource</dt><dd><code>{connection.resourceId}</code> · revision {connection.resourceRevision}</dd>
            <dt>Access reference</dt><dd><code>{connection.secretReference.id}</code> · revision {connection.secretReference.revision}</dd>
          </dl>
          </details>
        </dd>
      </Fragment>
    })}
  </>
}

function StorageFacts({ binding, recorded = false }: { binding: OrchardBinding | Description; recorded?: boolean }) {
  return <>
    <dt>Docker volume</dt><dd><code>{binding.volumeName}</code></dd>
    <dt>{recorded ? 'Storage at review' : 'Storage status'}</dt><dd>{binding.storageState}</dd>
    <dt>Mounted at</dt><dd><code>{binding.mountPath}</code></dd>
    {binding.database && <><dt>Database</dt><dd>{binding.database} · <code>{binding.databasePath}</code></dd></>}
    {binding.recipe && <><dt>Setup recipe</dt><dd>{binding.recipe}</dd></>}
  </>
}

export function ApplicationTemplate({ template, base, token, canLaunch, launching, launchError, onLaunch, onInspect, workbench = false }: {
  template: 'orchard-core' | 'elsa-essentials-development' | 'elsa-workbench-postgresql'; base: string; token: string; canLaunch: boolean; launching: boolean; launchError: string
  onLaunch: (input: ExternalLaunch) => Promise<boolean>; onInspect: () => void; workbench?: boolean
}) {
  const orchard = template === 'orchard-core'
  const postgres = template === 'elsa-workbench-postgresql'
  const title = orchard ? 'Orchard Core CMS' : postgres ? 'Elsa Workbench PostgreSQL' : 'Elsa Essentials Development'
  const application = orchard ? 'Orchard' : title
  const url = base + '/templates/' + template
  const [detail, setDetail] = useState<Description>()
  const [layout, setLayout] = useState<PostgresLayout>('shared-primary')
  const [name, setName] = useState(title)
  const [draft, setDraft] = useState<ExternalLaunch>()
  const [confirmationId, setConfirmationId] = useState<string>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    request<Description>(url, {signal: controller.signal}).then(value => {
      if (!controller.signal.aborted) { setDetail(value); setError('') }
    }).catch(reason => {
      if (!controller.signal.aborted) { setDetail(undefined); setError(reason instanceof Error ? reason.message : 'The template is unavailable.') }
    })
    return () => controller.abort()
  }, [url, refresh])

  async function review() {
    if (!detail || pending) return
    setPending(true)
    setError('')
    try {
      const settings = { id: crypto.randomUUID(), name: name.trim() }
      const reviewed = await request<ImageReview>(url + '/review', {method:'POST', headers:{'X-CSRF':token,'Content-Type':'application/json'},
        body: JSON.stringify({...settings, version:detail.version, contractDigest:detail.contractDigest, ...(postgres && { layout })})})
      if (!reviewed.template) throw new Error('The review is missing its storage binding.')
      setDraft({...settings, review:reviewed, containerPort:detail.containerPort, appPath:detail.appPath})
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The deployment could not be reviewed.') }
    finally { setPending(false) }
  }
  const binding = draft?.review.template ?? detail
  const reviewedPlacement = draft?.review.template?.placement
  const environment = reviewedPlacement?.environmentName ?? detail?.environment
  const reviewTitle = environment ? 'Review deployment to ' + environment : 'Review ' + application + ' deployment'
  const confirmTitle = environment ? 'Confirm deployment to ' + environment : 'Confirm ' + application + ' deployment'
  const allowedStorage = detail?.storageState === 'New' || detail?.storageState === 'Retained'
  const service = reviewedPlacement?.serviceName ?? detail?.serviceName
  const engine = reviewedPlacement?.engine ?? detail?.engineId
  const target = reviewedPlacement?.targetId ?? detail?.targetId
  const deploymentDigest = draft?.review.digest ?? detail?.digest
  const sourceDigest = draft?.review.sourceDigest ?? detail?.sourceDigest
  const storageEffect = postgres ? 'Workbench uses the reviewed PostgreSQL stores. The Docker volume holds local application files.' :
    binding?.storageState === 'Retained' ? 'The replacement will reuse this volume and its site data.' :
    orchard ? 'The first launch opens Orchard setup. The template supplies SQLite and the Blog recipe.' :
    'The first launch creates a local SQLite volume for workflow and identity data.'
  const content = <>
    {!detail && !error && <p role="status">Reading template and storage…</p>}
    {detail && binding && <>
      {draft ? <h3>{draft.name}</h3> : <label className="grid gap-1">Deployment name<input className="field" value={name}
        disabled={pending} onChange={event => setName(event.target.value)} maxLength={80}/></label>}
      {workbench ? <>
        <div className="placement-deployment-facts">
          <section aria-label="Destination"><h2>Destination</h2><dl className="harbor-facts">
            <dt>Application</dt><dd>{service ?? 'Unavailable'}</dd>
            <dt>Environment</dt><dd>{environment ?? 'Unavailable'}</dd>
            <dt>Physical target</dt><dd>Local Docker{engine && <> · <code>{engine}</code></>}</dd>
            <dt>Target platform</dt><dd>{detail.targetPlatform ?? 'Unavailable'}</dd>
            <dt>Placement target</dt><dd>{target ? <code>{target}</code> : 'Unavailable'}</dd>
          </dl></section>
          <section aria-label="Artifact"><h2>Artifact</h2><dl className="harbor-facts">
            <dt>Template</dt><dd>{detail.name} · {detail.version}</dd>
            <dt>Upstream image</dt><dd><code>{detail.registry}/{detail.repository}</code></dd>
            <dt>Image platform</dt><dd>{draft?.review.platform ?? detail.platform}</dd>
            <dt>Deployment digest</dt><dd><code>{deploymentDigest}</code></dd>
            {draft && <><dt>Verification</dt><dd>{draft.review.verification} · external registry image</dd></>}
          </dl></section>
          <section aria-label="Storage and bindings"><h2>Storage and bindings</h2>
            {postgres && !draft && <label className="grid gap-1">PostgreSQL layout
              <select value={layout} disabled={pending || !detail.canManage} onChange={event => setLayout(event.target.value as PostgresLayout)}>
                <option value="shared-primary">Shared primary</option>
                <option value="paired-diagnostics">Paired diagnostics</option>
              </select>
            </label>}
            <dl className="harbor-facts"><StorageFacts binding={binding}/><ProjectionFacts binding={binding}/></dl>
            <p>{storageEffect} Removing the container retains its named volume.</p>
          </section>
          <section aria-label="Readiness"><h2>Readiness</h2><dl className="harbor-facts">
            <dt>Platform compatibility</dt><dd>{!detail.targetPlatform ? 'Unavailable' : detail.compatible ? 'Compatible' : 'Incompatible'}</dd>
            <dt>Endpoint</dt><dd>Loopback HTTP · {detail.containerPort}/tcp · <code>{detail.appPath}</code></dd>
            <dt>HTTP probe</dt><dd><code>{binding.readinessPath}</code></dd>
            {!orchard && <><dt>Process profile</dt><dd>{detail.contract.settings.environment.ASPNETCORE_ENVIRONMENT}</dd></>}
          </dl></section>
        </div>
        <details className="placement-deployment-technical">
          <summary>Source and template details</summary>
          <dl className="harbor-facts">
            <dt>Selected reference</dt><dd><code>{draft?.review.reference ?? detail.reference}</code></dd>
            <dt>Source index digest</dt><dd><code>{sourceDigest}</code></dd>
            {binding.contractDigest && <><dt>Template contract</dt><dd><code>{binding.contractDigest}</code></dd></>}
          </dl>
        </details>
      </> : <>
      <dl className="harbor-facts">
        {detail.placement && <>
          <dt>Application</dt><dd>{service}</dd>
          <dt>Environment</dt><dd>{environment}</dd>
          <dt>Template</dt><dd>{detail.name}</dd>
          <dt>Execution target</dt><dd>Local Docker{engine && <> · <code>{engine}</code></>}</dd>
          <dt>Placement target</dt><dd><code>{target}</code></dd>
        </>}
        <dt>Upstream image</dt><dd><code>{detail.registry}/{detail.repository}</code> · {detail.reference}</dd>
        <dt>Source index digest</dt><dd><code>{sourceDigest}</code></dd>
        <dt>Deployment digest</dt><dd><code>{deploymentDigest}</code></dd>
        <dt>Image platform</dt><dd>{detail.platform}</dd>
        <dt>{detail.placement ? 'Execution target platform' : 'Local target'}</dt><dd>{detail.targetPlatform ?? 'Unavailable'}</dd>
        <dt>Endpoint</dt><dd>Loopback HTTP · {detail.containerPort}/tcp · <code>{detail.appPath}</code></dd>
        <OrchardFacts binding={binding}/>
        {!orchard && <><dt>Process profile</dt><dd>{detail.contract.settings.environment.ASPNETCORE_ENVIRONMENT}</dd>
          <dt>Template release</dt><dd>{detail.version}</dd></>}
        {draft && <><dt>Verification</dt><dd>{draft.review.verification} · external registry image</dd></>}
      </dl>
      <p>{storageEffect} Removing the container retains its named volume.</p>
      </>}
      {!detail.enabled ? <p role="status">This template is unavailable on the configured target.</p> :
        !detail.targetPlatform ? <p role="status">The configured local target is unavailable.</p> :
        !detail.compatible ? <p role="status">This image requires {detail.platform}. The selected target reports {detail.targetPlatform ?? 'an unknown platform'}.</p> :
        !detail.contractAvailable ? <p role="status">The selected template contract is unavailable on the local runner.</p> :
        !allowedStorage ? <p role="status">Storage needs attention before launch.</p> :
        !detail.canManage ? <p role="status">Your access permits inspection of this template.</p> :
        !canLaunch ? <p role="status">{detail.placement ? 'An available placement runtime is required.' : 'An available organization runtime is required.'}</p> : null}
      <div className="harbor-actions">
        {draft ? <>
          <button type="button" className="harbor-primary-action" disabled={!canLaunch || launching}
            onClick={async () => { setConfirmationId(draft.id); if (await onLaunch(draft)) onInspect() }}>{confirmTitle}</button>
          <button type="button" disabled={launching} onClick={() => { setDraft(undefined); setRefresh(value => value + 1) }}>Edit inputs</button>
        </> : <button type="button" className="harbor-primary-action"
            disabled={!detail.enabled || !detail.compatible || !detail.contractAvailable || !detail.canManage || !allowedStorage || !canLaunch || postgres && !detail.placement || !name.trim() || pending}
            onClick={() => void review()}>{pending ? 'Resolving deployment…' : reviewTitle}</button>}
      </div>
    </>}
    {error && <div role="alert" className="notice">{error} <button type="button" className="secondary" onClick={() => {setError(''); setRefresh(value => value + 1)}}>Refresh template</button></div>}
    {draft && draft.id === confirmationId && launchError && <p role="alert" className="notice">{launchError}</p>}
    {workbench && launching && <p role="status">Submitting the reviewed deployment…</p>}
    <div className="harbor-actions"><button type="button" disabled={launching} onClick={onInspect}>{workbench ? 'Back to placement deployment' : 'Back to deployments'}</button></div>
  </>
  if (workbench) return <section className="pb-panel placement-deployment-panel" aria-label="Placement deployment review">
    <PlacementDeploymentHeader title={draft ? reviewTitle : environment ? 'Prepare deployment to ' + environment : title}
      step={draft ? 'review' : 'inputs'}/>
    {content}
  </section>
  return <section className="pb-panel placement-deployment-panel" aria-label="Application template deployment">
    <PlacementDeploymentHeader title={draft ? reviewTitle : title} name="Application template" step={draft ? 'review' : 'inputs'}/>
    {content}
  </section>
}
