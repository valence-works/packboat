import { useEffect, useRef, useState, type ReactNode } from 'react'
import { request, type OperationKind, type Project, type StoredPackage } from '../api'
import { LiveWork, ProgressBadge, QueueMessage, useLiveWork } from './LiveWork'
import { ImportedBuilds } from './ApplicationReleases'
import { PresetBuilder } from './PresetBuilder'
import { ReleaseWorkshop } from './ReleaseWorkshop'
import { reviewedShells } from './FeatureSettings'
import { AutomaticBuildWatch } from './AutomaticBuildWatch'
import { PublicationDestinationReview } from './PublicationDestinationReview'
import { projectViews, type ProjectView } from '../workspace/navigation'
import { EmptyState, EntityIcon } from '../design/Primitives'

export function BuildProject({ project, subject, token, view, operationId, onSelect, packageAction, packageFeeds, editBuildPlan, releaseAction, operationLink, projectPicker, publicationLinks,
  canBuild, canPublish, configureProject, publicationReview, onPublicationReview }: {
  project: Project; subject: string | null; token: string; view: ProjectView | 'packages' | 'workshop'; operationId: string | null;
  onSelect: (kind: OperationKind, id: string, replace?: boolean) => void
  editBuildPlan: (plan?: string) => ReactNode
  packageAction: (primary: boolean) => ReactNode; packageFeeds: ReactNode
  releaseAction: (id: string) => ReactNode
  operationLink: (kind: OperationKind, id: string, label: string) => ReactNode
  publicationLinks: (id: string, digest: string) => ReactNode
  projectPicker: ReactNode; canBuild: boolean; canPublish: boolean
  configureProject?: (build?: string) => ReactNode
  publicationReview?: boolean
  onPublicationReview: (open: boolean, build: string) => void
}) {
  const [file, setFile] = useState<File>()
  const [actionError, setActionError] = useState<{ message: string; href: string }>()
  const [openedLog, setOpenedLog] = useState<{ id: string; view: ProjectView | 'workshop' | 'packages' }>()
  const [submitting, setSubmitting] = useState<OperationKind>()
  const [busy, setBusy] = useState(false)
  const pendingCommand = useRef(false)
  const inWorkshop = view === 'workshop'
  const operationHeading = useRef<HTMLHeadingElement>(null)
  const focusOperation = useRef(false)
  const base = `/api/orgs/${project.organizationId}/projects/${project.id}`

  const [feed, setFeed] = useState<{ enabled: boolean; name: string | null }>()
  const [packages, setPackages] = useState<StoredPackage[]>()
  const [libraryError, setLibraryError] = useState('')
  const [packageRevision, setPackageRevision] = useState(0)
  const [feedPackage, setFeedPackage] = useState('')
  const [feedVersion, setFeedVersion] = useState('')
  const [versions, setVersions] = useState<string[]>()
  const error = actionError?.href === location.href ? actionError.message : ''

  useEffect(() => {
    const requestScope = new AbortController()
    void request<{ enabled: boolean; name: string | null }>(`${base}/feed`, { signal: requestScope.signal })
      .then(setFeed, () => undefined)
    return () => requestScope.abort()
  }, [base, project.revision])

  const phase = projectViews.find(item => item.view === view)
  const showLog = openedLog?.view === view && (!operationId || openedLog.id === operationId)
  const { snapshot, selectionReady, connection, reconnect } = useLiveWork(base, operationId, inWorkshop ? 'all' : phase?.kind, showLog)
  const operation = selectionReady ? snapshot?.selected ?? undefined : undefined
  useEffect(() => {
    if (view !== 'packages') setFile(undefined)
    if (view !== 'packages' && !operation?.isProfile) return
    const abort = new AbortController()
    request<StoredPackage[]>(`${base}/packages`, { signal: abort.signal }).then(values => {
      setLibraryError('')
      setPackages(values)
    }, reason => { if (!abort.signal.aborted) setLibraryError(reason instanceof Error ? reason.message : 'Could not load packages.') })
    return () => abort.abort()
  }, [base, view, packageRevision, operation?.isProfile])

  const id = operation?.id ?? operationId
  const logsOpen = showLog && id === openedLog?.id
  const log = logsOpen ? snapshot?.log : null
  const logPlaceholder = operation?.status === 'Succeeded' || operation?.status === 'Failed'
    ? 'No log output.' : 'Waiting for log output…'

  useEffect(() => {
    if (operationId && operation?.id === operationId && phase && operation.kind !== phase.kind)
      onSelect(operation.kind, operationId, true)
  }, [operation, operationId, onSelect, phase])

  useEffect(() => {
    if (!focusOperation.current) return
    focusOperation.current = false
    operationHeading.current?.focus({ preventScroll: true })
  }, [phase, operationId])

  function select(kind: OperationKind, nextId: string) {
    setActionError(undefined)
    if (id !== nextId) setOpenedLog(undefined)
    onSelect(kind, nextId)
  }

  async function post(path: string, upload?: File) {
    return request<{ id: string }>(base + path, {
      method: 'POST',
      headers: upload ? { 'X-CSRF': token, 'Content-Type': 'application/octet-stream' } : { 'X-CSRF': token },
      body: upload,
    })
  }

  async function run(kind: OperationKind, action: () => Promise<{ id: string }>) {
    if (pendingCommand.current) return
    pendingCommand.current = true
    const from = location.href
    setBusy(true)
    setSubmitting(kind)
    setActionError(undefined)
    try {
      const next = await action()
      if (location.href === from) {
        focusOperation.current = next.id !== operationId
        select(kind, next.id)
      }
    } catch (reason) {
      if (location.href === from)
        setActionError({ href: from, message: reason instanceof Error ? reason.message : 'Request failed.' })
    }
    finally { pendingCommand.current = false; setBusy(false); setSubmitting(undefined) }
  }

  async function findVersions() {
    const from = location.href
    setBusy(true)
    setActionError(undefined)
    setVersions(undefined)
    try {
      const available = await request<string[]>(`${base}/feed/versions?${new URLSearchParams({ packageId: feedPackage })}`)
      setVersions(available)
      if (available.length) setFeedVersion(available[0])
    } catch (reason) {
      if (location.href === from)
        setActionError({ href: from, message: reason instanceof Error ? reason.message : 'Could not read package versions.' })
    }
    finally { setBusy(false) }
  }

  const plan = operation?.result?.plan
  const rootPackageId = operation?.rootPackageId?.toLowerCase()
  const directIds = new Set(operation?.directPackageIds?.map(value => value.toLowerCase()) ?? [rootPackageId])
  const roots = plan?.packages.filter(pkg => directIds.has(pkg.id.toLowerCase())) ?? []
  const dependencies = plan?.packages.filter(pkg => !directIds.has(pkg.id.toLowerCase())) ?? []
  const stalePlan = Boolean(plan && (operation?.result?.projectRevision ?? 0) !== project.revision)
  const image = operation?.kind === 'Publish' ? operation.result?.image : undefined
  const registry = image?.split('/')[0]
  const registryLogin = registry?.endsWith('.azurecr.io') ? `az acr login --name ${registry.split('.')[0]}\n` : ''
  if (view === 'packages') return <div className="grid min-w-0 gap-5">
    <header className="flex flex-wrap items-end justify-between gap-3">
      <div><h1>Packages</h1><p className="mt-1 text-sm text-muted wrap-anywhere">{project.name}</p></div>
      {canBuild && <div className="flex flex-wrap gap-2">{packageFeeds}{editBuildPlan()}{packageAction(false)}</div>}
      {projectPicker}
    </header>
    {canBuild && <div className="workspace-columns">
      <section className="panel min-w-0">
        <h2>Upload a NuGet package</h2>
        <form className="mt-3 flex flex-wrap items-end gap-3" onSubmit={event => {
          event.preventDefault()
          if (file) void run('Plan', async () => {
            const packageVersion = await post('/packages', file)
            setPackageRevision(count => count + 1)
            return post(`/plans/${packageVersion.id}`)
          })
        }}>
          <label className="grid min-w-0 gap-1">Package archive
            <input type="file" accept=".nupkg" onChange={event => setFile(event.target.files?.[0])} />
          </label>
          <button className="primary" disabled={!file || busy}>Review build plan</button>
        </form>
      </section>
      {feed?.enabled && <section className="panel min-w-0">
        <h2>Use a package from the connected feed</h2>
        <p className="mt-1 text-sm text-muted wrap-anywhere">{feed.name}</p>
        <form className="mt-3 flex flex-wrap items-end gap-3" onSubmit={event => {
          event.preventDefault()
          void run('Plan', async () => {
            const pkg = await request<{ id: string }>(`${base}/packages/from-feed`, {
              method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF': token },
              body: JSON.stringify({ packageId: feedPackage, version: feedVersion }),
            })
            setPackageRevision(count => count + 1)
            return post(`/plans/${pkg.id}`)
          })
        }}>
          <label className="grid gap-1">Package ID<input className="field" name="packageId" maxLength={100} required value={feedPackage}
            onChange={event => { setFeedPackage(event.target.value); setVersions(undefined) }} /></label>
          <button className="secondary" type="button" disabled={busy || !feedPackage.trim()} onClick={() => void findVersions()}>Find versions</button>
          <label className="grid gap-1">Version<input className="field" name="version" maxLength={100} required value={feedVersion}
            onChange={event => setFeedVersion(event.target.value)} /></label>
          <button className="primary" disabled={busy || !feedPackage.trim() || !feedVersion.trim()}>Review feed build plan</button>
        </form>
        {versions && (versions.length > 0 ? <label className="mt-3 grid max-w-xs gap-1">Available versions
          <select value={versions.includes(feedVersion) ? feedVersion : ''} onChange={event => setFeedVersion(event.target.value)}>
            <option value="" disabled>Select a version</option>{versions.map(value => <option key={value}>{value}</option>)}
          </select>
        </label> : <p className="mt-3 text-sm text-muted" role="status">This package has no published versions.</p>)}
      </section>}
    </div>}
    {error && <p className="notice" role="alert">{error}</p>}
    <section className="panel min-w-0" aria-label="Package library">
      <h2 className="pb-entity-heading"><EntityIcon kind="package" size={36}/>Package library</h2>
      {libraryError ? <p className="notice mt-3" role="alert">{libraryError}</p> : packages ?
        packages.length > 0 ? <ul className="mt-2 divide-y divide-line">
          {packages.map(pkg => <li key={pkg.id} className="grid grid-cols-[auto_minmax(0,1fr)] items-start gap-x-3 gap-y-2 py-4 sm:grid-cols-[auto_minmax(0,1fr)_auto]">
            <EntityIcon kind="package" size={39}/>
            <div className="min-w-0">
              <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
                <h3 className="text-lg font-semibold wrap-anywhere">{pkg.title}</h3>
                <span className="text-xs text-muted wrap-anywhere">Version {pkg.version}</span>
              </div>
              {pkg.description && <p className="mt-1 max-w-prose whitespace-pre-line text-sm wrap-anywhere">{pkg.description}</p>}
              <details className="mt-2">
                <summary className="w-fit">Technical details</summary>
                <dl className="mt-2 grid max-w-prose gap-y-1 text-sm sm:grid-cols-[auto_minmax(0,1fr)] sm:gap-x-4">
                  <dt className="text-muted">Package ID</dt><dd><code className="wrap-anywhere">{pkg.packageId}</code></dd>
                  <dt className="text-muted">Source</dt><dd className="wrap-anywhere">{pkg.sourceFeed || 'Uploaded archive'}</dd>
                  <dt className="text-muted">SHA-512 checksum</dt><dd><code className="text-xs wrap-anywhere">{pkg.sha512}</code></dd>
                </dl>
              </details>
            </div>
            {canBuild && <button type="button" className="secondary col-start-2 justify-self-start sm:col-start-3" disabled={busy}
              onClick={() => void run('Plan', () => post(`/plans/${pkg.id}`))}
              aria-label={`Plan from package ${pkg.title}, version ${pkg.version}`}>Plan from package</button>}
          </li>)}
        </ul> : <EmptyState title="No packages for this service yet." icon="package"/> : <p className="mt-2" role="status">Loading packages…</p>}
    </section>
  </div>

  const activePhase = projectViews.find(item => item.kind === operation?.kind) ?? phase ?? projectViews[0]
  const heading = (inWorkshop || operation?.isProfile) && plan ? 'Build Manifest' : operation?.kind === 'Build' ? 'Build record' : image ? 'Published candidate' : activePhase.label
  const emptyMessage: Record<OperationKind, string> = {
    Plan: canBuild ? 'Choose a package to review the inputs for a new image.' : 'No build plans yet.',
    Build: 'No image builds yet. Builds appear here after a plan is submitted for building.',
    Publish: 'No candidates yet. Publish a verified image build to create one.',
  }
  const loadingMessage = connection === 'unavailable' ? 'Live updates are unavailable.' : 'Loading builds…'
  const canStartBuild = operation?.kind === 'Plan' && operation.status === 'Succeeded' && plan && canBuild && !operation.automaticBaselineId
  const canStartPublication = operation?.kind === 'Build' && operation.status === 'Succeeded' && canPublish
  const reviewingPublication = canStartPublication && operation.publicationDeferred && publicationReview
  function startPublication() {
    if (!id) return
    if (operation?.publicationDeferred) onPublicationReview(true, id)
    else void run('Publish', () => post(`/publications/${id}`))
  }
  const needsExplicitBuild = operation && operation.kind !== 'Publish' && operation.automaticBaselineId &&
    (operation.status === 'Failed' || operation.result?.automaticReviewReason)
  const canAddPackages = view === 'project' && canBuild
  const latestBuild = snapshot?.items.reduce<Project['latestBuild']>((latest, item) =>
    item.kind === 'Build' && (!latest || item.id === latest.id || item.createdUtc > latest.createdUtc) ? item : latest,
  project.latestBuild) ?? project.latestBuild

  return <div className="project-workspace">
    <header className="project-heading">
      <h1 className="pb-entity-heading wrap-anywhere"><EntityIcon kind="project" size={44}/>{project.name}</h1>
      {canAddPackages && !project.needsBaseImage && <div className="flex flex-wrap gap-2">{packageAction(!id)}</div>}
    </header>
    {project.needsBaseImage && <div className="notice flex flex-wrap items-center gap-2" role="status">
      <span>Choose a base image before reviewing a build plan.</span>
      {configureProject ? configureProject() : <span>Ask an organization owner to configure this service.</span>}
      {canAddPackages && packageAction(false)}
    </div>}
    {inWorkshop && <ReleaseWorkshop project={project} subject={subject} base={base} token={token} releaseAction={releaseAction}
      busy={busy} submitting={submitting} observing={Boolean(operationId && !selectionReady)} operation={operation}
      operationKind={operation?.kind} operationUnavailable={Boolean(operationId && selectionReady && !operation)}
      connection={connection} packageLabel={operation?.rootPackageId ?? undefined} requestError={error} stalePlan={stalePlan}
      onReview={canBuild ? archive => void run('Plan', async () => {
        const version = await post('/packages', archive)
        setPackageRevision(value => value + 1)
        return post(`/plans/${version.id}`)
      }) : undefined}
      onBuild={canStartBuild ? () => void run('Build', () => post(`/builds/${id}`)) : undefined}
      onPublish={canStartPublication ? startPublication : undefined}
      publishLabel={operation?.publicationDeferred ? 'Review publication' : undefined}
      onInspect={operation ? () => { operationHeading.current?.focus(); operationHeading.current?.scrollIntoView({ block: 'center' }) } : undefined}
      onReconnect={reconnect} />}
    {!inWorkshop && error && <p className="notice" role="alert">{error}</p>}
    <div className="workspace-build">
      <div className="project-stage">
        {view === 'project' && !operationId && canBuild && <PresetBuilder key={base} base={base} token={token} canPublish={canPublish} />}
        {view === 'project' && !operationId && canBuild && <ImportedBuilds key={base + '/imports'} base={base} token={token} canPublish={canPublish} />}
        <section className="panel project-operation" aria-label="Operation details">
          <div className="project-operation-header">
            <div className="flex flex-wrap items-center gap-2">
              <EntityIcon kind={activePhase.kind === 'Plan' ? 'manifest' : activePhase.kind === 'Build' ? 'build' : 'candidate'} size={36}/><h2 ref={operationHeading} tabIndex={-1}>{heading}</h2>
              {id && <span aria-live="polite" data-testid="operation-status">
                {operation?.result?.automaticReviewReason ? 'Needs explicit build' : operation
                  ? <ProgressBadge status={operation.status} stage={operation.stage} />
                  : selectionReady ? 'Operation unavailable' : loadingMessage}
              </span>}
            </div>
            {!inWorkshop && canStartBuild && <button type="button" className="primary" disabled={busy || stalePlan}
              onClick={() => void run('Build', () => post(`/builds/${id}`))}>Build image</button>}
            {!inWorkshop && canStartPublication && !reviewingPublication && <button type="button" className="primary" disabled={busy}
              onClick={startPublication}>{operation.publicationDeferred ? 'Review publication' : 'Publish candidate'}</button>}
          </div>
          {!id && <p className="text-sm text-muted" role="status">{selectionReady ? emptyMessage[activePhase.kind] : loadingMessage}</p>}
          {!id && inWorkshop && canBuild && <div className="mt-3 flex flex-wrap items-center gap-x-4 gap-y-2 text-sm">
            <span>Most applications use several packages. Combine them in the build plan.</span>{editBuildPlan()}</div>}
          {operation?.kind === 'Plan' && operation.status !== 'Succeeded' && operation.status !== 'Failed' &&
            <p className="text-sm text-muted">Preparing the build manifest. The image build is a separate action after resolution.</p>}
          {operation && <div className="text-sm text-muted empty:hidden"><QueueMessage status={operation.status} /></div>}
          {operation?.error && <p className="notice" role="alert">{operation.error}</p>}
          {id && reviewingPublication && <PublicationDestinationReview key={`publication-review-${id}`}
            url={`${base}/publication-review/${id}`} configure={configureProject?.(id)} busy={busy}
            onConfirm={revision => void run('Publish', () => post(`/publications/${id}?destinationRevision=${revision}`))}
            onOpen={publication => { focusOperation.current = true; select('Publish', publication) }}
            onRefresh={() => setActionError(undefined)}
            onCancel={() => { setActionError(undefined); onPublicationReview(false, id); operationHeading.current?.focus() }} />}
          {operation?.parentId && operation.kind !== 'Plan' && <div className="text-sm">
            {operation.kind === 'Build' ? operationLink('Plan', operation.parentId, 'Review source plan')
              : operationLink('Build', operation.parentId, 'View source build')}
          </div>}
          {operation?.automaticBaselineId && operation.kind !== 'Publish' && <p className="text-sm text-muted">
            Automatic build using {operationLink('Build', operation.automaticBaselineId, 'the verified explicit baseline')}.
          </p>}
          {operation?.result?.automaticReviewReason && <div className="grid gap-3">
            <p className="notice">{operation.result.automaticReviewReason}</p>
            {!!operation.result.dependencyChanges?.length && <ul aria-label="Dependency changes" className="divide-y divide-line">
              {operation.result.dependencyChanges.map(change => <li key={change.packageId} className="flex flex-wrap gap-2 py-2">
                <strong>{change.packageId}</strong> <code>{change.previousVersion ?? 'Absent'} → {change.proposedVersion ?? 'Absent'}</code>
                {change.archiveChanged && <span>Archive contents changed</span>}
              </li>)}
            </ul>}
          </div>}
          {canBuild && operation?.isProfile && (needsExplicitBuild || operation.status === 'Failed') && editBuildPlan(operation.id)}
          {canBuild && !operation?.isProfile && needsExplicitBuild &&
            <button type="button" className="primary justify-self-start" disabled={busy}
              onClick={() => void run('Plan', () => post(`/plans/${operation.packageId}`))}>Review explicit build</button>}
          {canBuild && !operation?.isProfile && operation?.status === 'Failed' && operation.kind !== 'Plan' && !needsExplicitBuild &&
            <button type="button" className="secondary justify-self-start" disabled={busy}
              onClick={() => void run('Plan', () => post(`/plans/${operation.packageId}`))}>Review a new plan</button>}
          {plan && id && <>
            {stalePlan && <p className="notice">Service settings changed. Review a new plan before building.</p>}
            <div className="flex flex-wrap items-center justify-between gap-2"><h3 className="text-sm font-semibold">Image ingredients</h3>
              {canBuild && editBuildPlan(id)}</div>
            <ul className="project-ingredients">
              <li>
                <span className="project-resource-icon"><EntityIcon kind="baseImage" size={40}/></span>
                <div className="min-w-0 wrap-anywhere">
                  <strong>{plan.baseImage ?? plan.baseImageDigest?.split('@')[0] ?? 'Base image'}</strong>
                  <p className="text-sm text-muted">Base image · <code>{plan.platform}</code></p>
                </div>
              </li>
              {roots.map(rootPackage => <li key={rootPackage.id}>
                <span className="project-resource-icon"><EntityIcon kind="package" size={40}/></span>
                <div className="min-w-0 wrap-anywhere">
                  <strong>{operation.isProfile ? packages?.find(p => p.packageId.toLowerCase() === rootPackage.id.toLowerCase() && p.version === rootPackage.version)?.title ?? rootPackage.id : rootPackage.id}</strong>
                  {operation.isProfile && <small className="block text-muted">{rootPackage.id}</small>}
                  <p className="text-sm text-muted">Resolved version · <code>{rootPackage.version}</code></p>
                </div>
              </li>)}
            </ul>
            {operation?.isProfile && dependencies.length > 0 && <details className="project-details"><summary>Resolved dependencies ({dependencies.length})</summary>
              <ul>{dependencies.map(pkg => <li key={pkg.id} className="flex flex-wrap justify-between gap-2"><span>{pkg.id}</span><strong>{pkg.version}</strong></li>)}</ul></details>}
            {operation?.isProfile && operation.shellSettings && <section aria-label="Enabled features"><h3>Enabled features</h3>
              {reviewedShells(operation.shellSettings).map(shell => <p key={shell.name}><strong>{shell.name}</strong> · {shell.enabled?.join(', ') || (shell.enabled ? 'None enabled' : 'See reviewed shell settings')}</p>)}
            </section>}
            {operation?.shellSettings && <details className="project-details"><summary>Reviewed shell features and settings</summary>
              <pre className="mt-2 whitespace-pre-wrap wrap-anywhere">{JSON.stringify(JSON.parse(operation.shellSettings), null, 2)}</pre></details>}
            {operation?.result?.destination && <dl className="project-destination">
              <dt>Destination</dt><dd><code className="wrap-anywhere">{operation.result.destination}</code></dd>
            </dl>}
            <details className="project-details" key={`technical-${id}`}>
              <summary>Technical details</summary>
              <div className="grid gap-3 pt-2">
                {plan.baseImageDigest && <dl className="grid gap-1">
                  <dt className="text-sm text-muted">Base image digest</dt><dd><code className="wrap-anywhere">{plan.baseImageDigest}</code></dd>
                </dl>}
                {!operation?.isProfile && dependencies.length > 0 && <div>
                  <h4 className="mb-1 text-sm font-semibold">Resolved {roots.length ? 'dependencies' : 'packages'} ({dependencies.length})</h4>
                  <ul className="divide-y divide-line border-y border-line">
                    {dependencies.map(pkg => <li key={pkg.id} className="flex flex-wrap justify-between gap-x-3 py-1.5 text-sm wrap-anywhere">
                      <span>{pkg.id}</span><code>{pkg.version}</code>
                    </li>)}
                  </ul>
                </div>}
                <a className="secondary justify-self-start" href={`${base}/operations/${id}/inputs`}>Download build inputs</a>
              </div>
            </details>
          </>}
          {operation?.kind === 'Build' && operation.status === 'Succeeded' &&
            <p className="text-success">Host started offline and configured shells activated.</p>}
          {image && id && <div className="min-w-0">
            <p className="mb-2 font-semibold">Run locally</p>
            <pre data-testid="candidate-commands" className="whitespace-pre-wrap wrap-anywhere">{`${registryLogin}docker pull ${image}\ndocker run --rm -p 127.0.0.1:8080:8080 ${image}`}</pre>
            <div className="mt-3 flex flex-wrap gap-2">
              {releaseAction(id)}
              {image.includes('@') && publicationLinks(id, image.split('@')[1])}
              <a className="secondary" href="http://127.0.0.1:8080/demo/hello" target="_blank" rel="noreferrer">Open sample endpoint</a>
            </div>
          </div>}
          {operation && id && <details className="project-details" key={id} open={logsOpen} onToggle={event => {
            setOpenedLog(event.currentTarget.open ? { id, view } : undefined)
          }}>
            <summary>View operation logs</summary>
            <div className="mt-2 grid grid-cols-1 gap-2">
              <pre aria-label="Live operation log" className="max-h-72 overflow-auto">{log ? log.text || logPlaceholder : 'Loading log…'}</pre>
              <a className="justify-self-start text-sm font-semibold text-brand" href={`${base}/operations/${id}/logs`} target="_blank" rel="noreferrer">
                {log?.truncated ? 'Showing the latest output. Open full log' : 'Open full log'}
              </a>
            </div>
          </details>}
          {activePhase.kind === 'Plan' && latestBuild && <div className="project-operation-footer">
            <div className="flex flex-wrap items-center gap-2 text-sm">Latest build <ProgressBadge {...latestBuild} /></div>
            {operationLink('Build', latestBuild.id, 'View build')}
          </div>}
        </section>
        {(inWorkshop || activePhase.kind !== 'Publish') && <AutomaticBuildWatch project={project} base={base} token={token} />}
      </div>
      <LiveWork items={snapshot?.items} connection={connection} selectedId={id} publicationsOnly={!inWorkshop && activePhase.kind === 'Publish'}
        onSelect={select} onReconnect={reconnect} />
    </div>
  </div>
}
