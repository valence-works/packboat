import { useEffect, useImperativeHandle, useRef, useState, type DragEvent, type ReactNode, type Ref } from 'react'
import { HttpError, request, type Project } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'
import { readWorkspaceLocation, workspaceHref } from '../workspace/navigation'
import type { ExternalImage, ExternalLaunch } from '../runtime/registryImage'
import type { LaunchDraft, WorkshopSelection } from './workshopSelection'

export const imageDragType = 'application/x-packboat-image-digest'
export function dragCargoImage(event: DragEvent, digest?: string) {
  if (!digest) return event.preventDefault()
  event.dataTransfer.setData(imageDragType, digest)
  event.dataTransfer.effectAllowed = 'copy'
}

export type CargoReviewTarget = { digest: string; open: () => void }

export type BerthRun = {
  launch: { id: string; publicationId: string | null; containerPort: number | null; appPath: string | null; name?: string; source?: ExternalImage | null }
  image: string
  status: 'Pulling' | 'Creating' | 'Created' | 'Starting' | 'Running' | 'Stopping' | 'Stopped' | 'Exited' | 'Failed'
    | 'Removing' | 'Removed' | 'Dead' | 'Paused' | 'Restarting' | 'Unknown'
  containerId?: string | null
  containerName?: string | null
  readiness?: string | null
  health?: string | null
  hostPort?: number
  exitCode?: number
  error?: string
}
type BerthState = { enabled: boolean; canManage: boolean; canLaunchHere: boolean; run: BerthRun | null }
export type Candidate = { id: string; buildId: string; packageId: string; version: string; digest: string; publishedUtc: string }
type Cargo = { destination: string | null; stableDigest?: string | null; registryUnavailable?: boolean; candidates?: Candidate[] }
type Availability = 'Available' | 'Missing' | 'Unavailable'

const activeStatuses = new Set(['Pulling', 'Creating', 'Starting', 'Stopping', 'Removing', 'Restarting'])
const berthLabels: Record<BerthRun['status'], string> = {
  Pulling: 'Pulling image', Creating: 'Creating container', Created: 'Created', Starting: 'Starting container', Running: 'Running', Stopping: 'Stopping container',
  Stopped: 'Stopped', Exited: 'Exited', Failed: 'Launch needs attention', Removing: 'Removing container', Removed: 'Removed',
  Dead: 'Dead', Paused: 'Paused', Restarting: 'Restarting', Unknown: 'Unknown',
}
const denied = (error: unknown) => error instanceof HttpError && [401, 403, 404].includes(error.status)
const message = (error: unknown) => error instanceof Error ? error.message : 'The request failed.'
export const berthLabel = (run?: BerthRun | null) => run ? berthLabels[run.status] : 'Empty'

export const berthReserved = (run?: BerthRun | null) => Boolean(run && (run.containerId || activeStatuses.has(run.status)))

export function useLocalBerth(base: string, token: string) {
  const [state, setState] = useState<BerthState>()
  const [error, setError] = useState('')
  const [actionError, setActionError] = useState('')
  const [busy, setBusy] = useState(false)
  const pending = useRef(false)
  const url = base + '/berth'

  useEffect(() => {
    if (busy) return
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    async function read() {
      try {
        const value = await request<BerthState>(url, { signal: abort.signal })
        if (abort.signal.aborted) return
        setState(value)
        setError('')
        if (value.enabled) timer = setTimeout(read, value.run && activeStatuses.has(value.run.status) ? 700 : 2500)
      } catch (reason) {
        if (abort.signal.aborted) return
        if (denied(reason)) { setState(undefined); setActionError('') }
        setError(message(reason))
        timer = setTimeout(read, 3500)
      }
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [busy, url])

  async function send(path: string, body?: LaunchDraft | ExternalLaunch) {
    if (pending.current) return false
    pending.current = true
    setBusy(true)
    setActionError('')
    try {
      const run = await request<BerthRun>(url + path, {
        method: 'POST',
        headers: { 'X-CSRF': token, ...(body ? { 'Content-Type': 'application/json' } : {}) },
        body: body && JSON.stringify(body),
      })
      setState(previous => previous && { ...previous, run })
      return true
    } catch (reason) {
      setActionError(message(reason))
      return false
    } finally {
      pending.current = false
      setBusy(false)
    }
  }

  return {
    state, error, actionError, busy, launch: (draft: LaunchDraft | ExternalLaunch) => send('', draft),
    stop: (id: string) => send(`/${id}/stop`),
    restart: (id: string) => send(`/${id}/restart`),
    remove: (id: string) => send(`/${id}/remove`),
  }
}

export function CargoYard({ base, project, selection, update, targetRef, onTargetReady, newestPublication, canLaunch, berthOccupied, launchBusy, onLaunch, releaseAction, exactSelection, publication, onChooseImage, sourceBuildLink, publicationActions, searchFeeds }: {
  publicationActions?: (candidate: Candidate) => ReactNode; sourceBuildLink?: (id: string) => ReactNode; exactSelection?: boolean; publication?: string; onChooseImage?: (candidate: Candidate) => void
  project: Project; selection: WorkshopSelection; update: (patch: Partial<WorkshopSelection>) => void
  searchFeeds?: (query: string) => void
  targetRef: Ref<CargoReviewTarget | null>; onTargetReady: (digest?: string) => void
  base: string; newestPublication?: string; canLaunch: boolean; berthOccupied: boolean; launchBusy: boolean
  onLaunch: (request: LaunchDraft) => Promise<boolean>; releaseAction: (id: string) => ReactNode
}) {
  const [cargo, setCargo] = useState<Cargo>()
  const [error, setError] = useState('')
  const [filter, setFilter] = useState('')
  const [page, setPage] = useState<number>()
  const reviewHeading = useRef<HTMLHeadingElement>(null)
  const { review } = selection
  const setReview = (review?: LaunchDraft) => update({ review })
  const [availability, setAvailability] = useState<{ id: string; status: Availability }>()
  const [revision, setRevision] = useState(0)
  const releases = base + '/releases'
  const context = { project: project.id, organization: project.organizationId, environment: readWorkspaceLocation().environment }

  useEffect(() => {
    const abort = new AbortController()
    setError('')
    void request<Cargo>(releases, { signal: abort.signal }).then(value => {
      if (!abort.signal.aborted) setCargo(value)
    }, reason => {
      if (abort.signal.aborted) return
      if (denied(reason)) { setCargo(undefined); setAvailability(undefined) }
      setError(message(reason))
    })
    return () => abort.abort()
  }, [releases, newestPublication, revision])

  const publicationMatch = publication ? cargo?.candidates?.find(candidate => candidate.id === publication &&
    (!selection.digest || candidate.digest === selection.digest)) : undefined
  const byDigest = new Map<string, Candidate>()
  for (const candidate of cargo?.candidates ?? []) {
    if (!byDigest.has(candidate.digest)) byDigest.set(candidate.digest, candidate)
  }
  if (publicationMatch) byDigest.set(publicationMatch.digest, publicationMatch)
  const images = [...byDigest.values()]
  const digestMatch = images.find(image => image.digest === selection.digest)
  const selected = publication ? publicationMatch : exactSelection && selection.digest ? digestMatch
    : digestMatch ?? images.find(image => image.id === newestPublication) ?? images[0]
  const missingSelection = Boolean(exactSelection && (selection.digest || publication) && !selected)
  const candidateId = selected?.id

  useEffect(() => {
    if (!candidateId) return
    const abort = new AbortController()
    const report = (status: Availability) => {
      if (!abort.signal.aborted) setAvailability({ id: candidateId, status })
    }
    void request<{ status: Availability }>(`${releases}/candidates/${candidateId}/availability`, { signal: abort.signal })
      .then(value => report(value.status), () => report('Unavailable'))
    return () => abort.abort()
  }, [candidateId, releases, revision])

  const tag = (image: Candidate) => 'candidate-' + image.buildId.replaceAll('-', '')
  const filtered = images.filter(image => `${image.packageId} ${image.version} ${tag(image)} ${image.digest} ${image.digest === cargo?.stableDigest ? 'stable' : ''}`
    .toLowerCase().includes(filter.trim().toLowerCase()))
  const pageSize = 12
  const selectedPage = exactSelection && selected ? Math.floor(Math.max(0, filtered.indexOf(selected)) / pageSize) : 0
  const activePage = Math.min(page ?? selectedPage, Math.max(0, Math.ceil(filtered.length / pageSize) - 1))
  useEffect(() => { if (exactSelection) setPage(undefined) }, [exactSelection, selection.digest, publication])
  const availabilityStatus = candidateId && availability?.id === candidateId ? availability.status : undefined
  const image = selected && cargo?.destination ? `${cargo.destination}@${selected.digest}` : undefined
  const currentReview = review?.publicationId === candidateId ? review : undefined

  const ready = Boolean(canLaunch && !error && !berthOccupied && !launchBusy && availabilityStatus === 'Available')
  function openReview() {
    if (!selected || !ready) return
    onChooseImage?.(selected)
    update({ digest: selected.digest, review: currentReview ?? { id: crypto.randomUUID(), publicationId: selected.id,
      containerPort: 8080, appPath: selected.packageId.toLowerCase() === 'acme.hello' ? '/demo/hello' : '/' } })
    requestAnimationFrame(() => reviewHeading.current?.focus())
  }
  useImperativeHandle<CargoReviewTarget | null, CargoReviewTarget | null>(targetRef, () => ready && selected ? { digest: selected.digest, open: openReview } : null)
  const dragDigest = ready ? selected?.digest : undefined
  useEffect(() => { onTargetReady(dragDigest); return () => onTargetReady(undefined) }, [dragDigest, onTargetReady])

  const inventoryTitle = "Published images"
  return <section className="workshop-inspector grid min-w-0 gap-4" aria-label={inventoryTitle}>
    <div className="flex flex-wrap items-center justify-between gap-2">
      <div className="pb-entity-heading"><EntityIcon kind="registry" size={36} /><div><h2>{inventoryTitle}</h2>
        {cargo?.destination && <p className="text-sm text-muted wrap-anywhere">{cargo.destination}</p>}</div></div>
      <button type="button" className="secondary" onClick={() => { setAvailability(undefined); setRevision(value => value + 1) }}>Refresh registry</button>
    </div>
    {error && <p className="notice" role="alert">{error}</p>}
    {cargo && missingSelection && <p className="notice" role="status">This image is unavailable in this project’s published inventory.</p>}
    {!cargo ? !error && <p role="status">Loading images…</p> : !images.length ? <EmptyState title="Published images will appear here." icon="candidate" /> : <>
      <label className="grid max-w-md gap-1">Search images
        <input type="search" className="field" placeholder="Package, version, tag, or digest" value={filter}
          onChange={event => { setFilter(event.target.value); setPage(0) }} />
      </label>
      {filtered.length ? <ul className="workshop-cargo-list">
        {filtered.slice(activePage * pageSize, (activePage + 1) * pageSize).map(candidate => <li key={candidate.digest}>
          <button type="button" className="workshop-crate" aria-pressed={candidate.digest === selected?.digest}
            draggable={ready && selected?.digest === candidate.digest}
            onDragStart={event => dragCargoImage(event, dragDigest === candidate.digest ? dragDigest : undefined)}
            onClick={() => {
              if (candidate.digest !== selection.digest || (publication && publication !== candidate.id)) update({ digest: candidate.digest, review: undefined })
              onChooseImage?.(candidate)
            }}>
            <EntityIcon kind="candidate" size={48} />
            <span className="min-w-0">
              <strong className="block wrap-anywhere">{candidate.packageId} {candidate.version}</strong>
              <small>{candidate.digest === cargo.stableDigest ? 'Stable · ' : ''}{candidate.digest.slice(0, 19)}…</small>
            </span>
          </button>
        </li>)}
      </ul> : <div className="grid gap-2"><p>No images match your search.</p>{searchFeeds && filter.trim() && <button className="secondary"
        type="button" onClick={() => searchFeeds(filter.trim())}>Search package feeds for “{filter.trim()}”</button>}</div>}
      {filtered.length > pageSize && <nav aria-label="Image pages" className="flex items-center gap-3">
        <button type="button" className="secondary disabled:opacity-50" disabled={activePage === 0} onClick={() => setPage(activePage - 1)}>Previous</button>
        <span className="text-sm">Page {activePage + 1} of {Math.ceil(filtered.length / pageSize)}</span>
        <button type="button" className="secondary disabled:opacity-50" disabled={(activePage + 1) * pageSize >= filtered.length}
          onClick={() => setPage(activePage + 1)}>Next</button>
      </nav>}
      {selected && image && <div className="panel grid min-w-0 gap-3">
        <div className="flex flex-wrap items-baseline justify-between gap-2">
          <h3 className="font-bold wrap-anywhere">{selected.packageId} {selected.version}</h3>
          <p role="status"><StatusBadge tone={availabilityStatus === 'Available' ? 'success' : availabilityStatus ? 'warning' : 'neutral'}>
            {availabilityStatus === 'Available' ? 'Available in registry' :
            availabilityStatus === 'Missing' ? 'Digest missing from registry' :
              availabilityStatus === 'Unavailable' ? 'Registry availability unknown' : 'Checking registry…'}</StatusBadge></p>
        </div>
        <p className="text-sm text-muted">Published <time dateTime={selected.publishedUtc}>{new Date(selected.publishedUtc).toLocaleString()}</time></p>
        {sourceBuildLink ? sourceBuildLink(selected.buildId) : <a className="project-text-link justify-self-start"
          href={workspaceHref({ ...context, view: 'builds', operation: selected.buildId })}>View source build</a>}
        <a className="project-text-link justify-self-start"
          href={workspaceHref({ ...context, view: 'candidates', operation: selected.id })}>Open publication in Workbench</a>
        <span className="text-sm wrap-anywhere">Published tag · <code>{tag(selected)}</code></span>
        <code className="text-sm wrap-anywhere">docker pull {image}</code>
        <div className="flex flex-wrap gap-2">
          {releaseAction(selected.id)}
          {publicationActions?.(selected)}
          {canLaunch && availabilityStatus === 'Available' && !currentReview && <button type="button" className="primary"
            disabled={!ready} onClick={openReview}>Launch container</button>}
        </div>
        {berthOccupied && canLaunch && <p className="text-sm text-muted">The runtime is occupied. Inspect it before launching another container.</p>}
        {currentReview && <form aria-label="Review launch" className="grid gap-3 border-t border-line pt-3" onSubmit={async event => {
          event.preventDefault()
          if (ready && await onLaunch(currentReview)) setReview(undefined)
        }}>
          <h3 className="font-bold" ref={reviewHeading} tabIndex={-1}>Review launch</h3>
          <p className="text-sm">Local Docker · Host port assigned on 127.0.0.1</p>
          <p className="text-sm wrap-anywhere">Container name · <code>{'packboat-' + [project.organizationId, project.id, currentReview.id].map(value => value.replaceAll('-', '')).join('-')}</code></p>
          <code className="text-sm wrap-anywhere">{image}</code>
          <div className="flex flex-wrap gap-3">
            <label className="grid gap-1">Container port
              <input className="field w-32" type="number" min={1} max={65535} required value={currentReview.containerPort}
                onChange={event => setReview({ ...currentReview, containerPort: Number(event.target.value) })} />
            </label>
            <label className="grid min-w-0 gap-1">App path
              <input className="field" required maxLength={300} value={currentReview.appPath}
                onChange={event => setReview({ ...currentReview, appPath: event.target.value })} />
            </label>
          </div>
          <div className="flex flex-wrap gap-2">
            <button type="submit" className="primary" disabled={!ready}>Launch</button>
            <button type="button" className="secondary" disabled={launchBusy} onClick={() => setReview(undefined)}>Cancel</button>
          </div>
        </form>}
      </div>}
    </>}
  </section>
}

export function BerthInspector({ base, runtime, onBrowse }: {
  base: string; runtime: ReturnType<typeof useLocalBerth>; onBrowse: () => void
}) {
  const run = runtime.state?.run
  const id = run?.launch.id
  const [showLogs, setShowLogs] = useState(false)
  const [reviewRemoval, setReviewRemoval] = useState(false)
  const canAct = Boolean(runtime.state?.canManage && !runtime.error && !runtime.busy)
  const [log, setLog] = useState('')

  useEffect(() => {
    if (!showLogs || !id || !run?.containerId) return
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    async function read() {
      try {
        const value = await request<{ text: string }>(`${base}/berth/${id}/logs`, { signal: abort.signal })
        if (!abort.signal.aborted) setLog(value.text || 'No container output yet.')
      } catch (reason) {
        if (!abort.signal.aborted) setLog(message(reason))
      }
      if (!abort.signal.aborted && run?.status === 'Running') timer = setTimeout(read, 2000)
    }
    setLog('')
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [base, id, run?.status, run?.containerId, showLogs])

  return <section className="workshop-inspector grid min-w-0 grid-cols-1 gap-3" aria-label="Local runtime">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <div className="pb-entity-heading"><EntityIcon kind="target" size={36} /><h2>Local runtime</h2></div>
      <button type="button" className="secondary" onClick={onBrowse}>View images</button>
    </div>
    {runtime.error && <p className="notice" role="alert">{runtime.error}{runtime.state && ' Showing the last known state.'}</p>}
    {!runtime.state ? !runtime.error && <p role="status">Connecting to Local Docker…</p> : !runtime.state.enabled
      ? <p>Local Docker is unavailable in this workspace.</p>
      : !run ? !runtime.error && <EmptyState title="No container running" icon="candidate">Choose a published image to launch a container.</EmptyState> : <>
        <p><strong>{berthLabel(run)}</strong> · Local Docker{run.exitCode != null && <> · Exit code {run.exitCode}</>}</p>
        <code className="text-sm wrap-anywhere">{run.image}</code>
        <p className="text-sm wrap-anywhere">Container port {run.launch.containerPort}/tcp · App path <code>{run.launch.appPath}</code></p>
        {run.containerName && <p className="text-sm wrap-anywhere">Container name <code>{run.containerName}</code></p>}
        {run.containerId && <p className="text-sm text-muted wrap-anywhere">Container ID <code>{run.containerId}</code></p>}
        {run.status === 'Running' && <p className="text-sm">{run.health ? `Docker health check: ${run.health}` : 'Application readiness unknown'}</p>}
        {run.error && <p role="alert" className="notice">{run.error}</p>}
        <div className="flex flex-wrap items-center gap-2">
          {!runtime.error && run.status === 'Running' && run.hostPort && <>
            <code className="text-sm wrap-anywhere">127.0.0.1:{run.hostPort} → {run.launch.containerPort}/tcp</code>
            <a className="secondary" href={`http://127.0.0.1:${run.hostPort}${run.launch.appPath}`} target="_blank" rel="noreferrer">Open app</a>
          </>}
          {runtime.state.canManage && run.status === 'Running' && <button type="button" className="secondary" disabled={!canAct}
            onClick={() => void runtime.stop(run.launch.id)}>Stop container</button>}
          {runtime.state.canManage && run.containerId && ['Stopped', 'Exited', 'Created'].includes(run.status) &&
            <button type="button" className="secondary" disabled={!canAct} onClick={() => void runtime.restart(run.launch.id)}>
              {run.status === 'Created' ? 'Start container' : 'Restart container'}
            </button>}
          {runtime.state.canManage && run.containerId && ['Stopped', 'Exited', 'Created', 'Dead'].includes(run.status) &&
            (reviewRemoval ? <div className="grid gap-2">
              <p>Remove this container and its writable data? The published image stays in its registry.</p>
              <div className="flex flex-wrap gap-2">
                <button type="button" className="secondary" disabled={!canAct} onClick={async () => {
                  if (await runtime.remove(run.launch.id)) setReviewRemoval(false)
                }}>Confirm removal</button>
                <button type="button" className="secondary" onClick={() => setReviewRemoval(false)}>Cancel</button>
              </div>
            </div> : <button type="button" className="secondary" disabled={!canAct} onClick={() => setReviewRemoval(true)}>Remove container</button>)}
        </div>
        {Boolean(run.containerId) && !activeStatuses.has(run.status) && <details className="min-w-0" open={showLogs} onToggle={event => setShowLogs(event.currentTarget.open)}>
          <summary>View container logs</summary>
          <pre className="mt-2 max-h-60 overflow-auto wrap-anywhere whitespace-pre-wrap" aria-label="Container logs">{log || 'Loading logs…'}</pre>
        </details>}
      </>}
  </section>
}
