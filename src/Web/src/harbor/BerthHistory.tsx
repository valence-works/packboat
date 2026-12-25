import { useEffect, useState, type MouseEvent, type ReactNode } from 'react'
import { HttpError, request } from '../api'
import { type BerthRun } from '../builds/WorkshopCargo'
import { OrchardFacts } from '../runtime/OrchardTemplate'
import './berth-history.css'

type LaunchRecord = { isLatest: boolean; run: BerthRun & { finishedAt?: string | null } }
type JournalRead = { records: LaunchRecord[]; readAt: number }
type Result = { key: string; data?: JournalRead; error?: string; unavailable?: boolean }

const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i
// Keep recent successful reads within this signed-in page, including SPA navigation.
// Never persist journal content in browser storage or share it between identity scopes.
const recent = new Map<string, JournalRead>()
const cacheKey = (scope: string, url: string) => JSON.stringify([scope, url])
function remember(scope: string, url: string, data: JournalRead) {
  const key = cacheKey(scope, url)
  recent.delete(key)
  recent.set(key, data)
  if (recent.size > 80) recent.delete(recent.keys().next().value!)
}

function forgetScope(scope: string) {
  for (const key of recent.keys()) if (JSON.parse(key)[0] === scope) recent.delete(key)
}

export function JournalLink({ href, onOpen, children }: { href?: string; onOpen: () => void; children: ReactNode }) {
  function follow(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    onOpen()
  }
  return href ? <a href={href} onClick={follow}>{children}</a> : <button type="button" onClick={onOpen}>{children}</button>
}

function recordedPhase(run: LaunchRecord['run']) {
  const transitional = ['Pulling', 'Creating', 'Starting', 'Stopping', 'Removing', 'Restarting'].includes(run.status)
  return run.error && transitional ? `Command error during ${run.status.toLowerCase()}` : run.status
}

function RecordDetails({ record }: { record: LaunchRecord }) {
  const { run } = record
  const source = run.launch.source
  const separator = run.image.lastIndexOf('@')
  const digest = separator < 0 ? undefined : run.image.slice(separator + 1)
  return <>
    <h3>Launch record</h3>
    <p>{record.isLatest ? 'Latest recorded launch' : 'Archived launch'} · {recordedPhase(run)}</p>
    {run.error && <div className="berth-history-diagnostic"><h4>Recorded diagnostic</h4><pre>{run.error}</pre></div>}
    <dl className="harbor-facts">
      <dt>Launch ID</dt><dd><code>{run.launch.id}</code></dd>
      {run.launch.publicationId && <><dt>Publication ID</dt><dd><code>{run.launch.publicationId}</code></dd></>}
      {run.launch.name && <><dt>Workload name</dt><dd>{run.launch.name}</dd></>}
      {source && <><dt>Source reference</dt><dd><code>{source.registry}/{source.repository}</code> · <code>{source.reference}</code></dd>
        <dt>Source digest</dt><dd><code>{source.sourceDigest}</code></dd><dt>Platform</dt><dd>{source.platform}</dd>
        <dt>Verification</dt><dd>{source.verification}</dd></>}
      {source?.container?.volume && <><dt>Volume at review</dt><dd>{source.container.volume.name} · {source.container.volume.state} at {source.container.volume.mountPath}</dd></>}
      {source?.container?.serviceName && <><dt>Service name</dt><dd><code>{source?.container.serviceName}</code></dd></>}
      {source?.container?.dependency && <><dt>Connects to</dt><dd><code>{source?.container.dependency.name}</code></dd></>}
      {source?.container && <><dt>Restart policy</dt><dd>{source.container.restart}</dd></>}
      {source?.template && <OrchardFacts binding={source.template} recorded/>}
      <dt>Reviewed image</dt><dd><code>{separator < 0 ? run.image : run.image.slice(0, separator)}</code></dd>
      {digest && <><dt>Digest</dt><dd><code>{digest}</code></dd></>}
      <dt>Container port</dt><dd>{run.launch.containerPort == null ? 'No port requested' : run.launch.containerPort + '/tcp'}</dd>
      {run.launch.appPath && <><dt>App path</dt><dd><code>{run.launch.appPath}</code></dd></>}
      <dt>Recorded occupancy</dt><dd>{run.containerId ? 'Container retained' : 'No container recorded'}</dd>
      {run.containerId && <><dt>Container ID</dt><dd><code>{run.containerId}</code></dd></>}
      {run.containerName && <><dt>Container name</dt><dd><code>{run.containerName}</code></dd></>}
      {run.hostPort != null && <><dt>Recorded host port</dt><dd>{run.hostPort}/tcp</dd></>}
      {run.exitCode != null && <><dt>Exit code</dt><dd>{run.exitCode}</dd></>}
      {run.finishedAt && <><dt>Container finished</dt><dd><time dateTime={run.finishedAt}>{run.finishedAt}</time></dd></>}
      {run.health && <><dt>Recorded health</dt><dd>{run.health}</dd></>}
    </dl>
  </>
}

export function BerthHistory({ base, scope, launchId, href, onOpen, observation }: {
  base: string; scope?: string; launchId?: string; href?: (id?: string) => string
  onOpen: (id?: string) => void; observation: string
}) {
  const [result, setResult] = useState<Result>()
  const [revision, refresh] = useState(0)
  const listUrl = base + '/berth/launches'
  const url = launchId ? listUrl + '/' + encodeURIComponent(launchId) : listUrl
  const key = cacheKey(scope ?? '', url)

  useEffect(() => {
    if (launchId && !guid.test(launchId)) {
      setResult({ key, error: 'This launch ID is invalid.' })
      return
    }
    const abort = new AbortController()
    async function read() {
      try {
        const records = launchId
          ? [await request<LaunchRecord>(url, { signal: abort.signal })]
          : await request<LaunchRecord[]>(url, { signal: abort.signal })
        if (abort.signal.aborted) return
        const data = { records, readAt: Date.now() }
        if (scope) {
          remember(scope, url, data)
          // A list response already contains the full reviewed inputs and recorded outcome.
          if (!launchId) for (const record of records) {
            remember(scope, listUrl + '/' + record.run.launch.id, { ...data, records: [record] })
          }
        }
        setResult({ key, data })
      } catch (reason) {
        if (abort.signal.aborted) return
        const status = reason instanceof HttpError ? reason.status : undefined
        const unavailable = reason instanceof TypeError || (status !== undefined && status >= 500)
        if (!unavailable && scope) forgetScope(scope)
        const error = unavailable ? 'The runner journal is unavailable.'
          : status === 401 ? 'Sign in to read this launch journal.'
          : status === 403 || status === 404 ? 'This launch journal or record is unavailable in this workspace.'
          : 'Could not read the launch journal.'
        setResult({ key, error, unavailable, data: unavailable && scope ? recent.get(key) : undefined })
      }
    }
    void read()
    return () => abort.abort()
  }, [key, url, listUrl, scope, launchId, revision, observation])

  const read = result?.key === key ? result : undefined
  return <section key={url} className="berth-history" aria-label="Launch history" tabIndex={0}>
    {launchId && <JournalLink href={href?.()} onOpen={() => onOpen()}>All launches</JournalLink>}
    {!launchId && <h3>Recent launches</h3>}
    {!read && <p role="status">Reading launch journal…</p>}
    {read?.error && <div className="berth-history-message" role="status"><p>{read.error}</p>
      {read.data && <p>Showing the last journal read at <time dateTime={new Date(read.data.readAt).toISOString()}>{new Date(read.data.readAt).toLocaleTimeString()}</time>.</p>}
      {read.unavailable && <button type="button" onClick={() => refresh(value => value + 1)}>Check journal again</button>}
    </div>}
    {read?.data && (launchId ? <RecordDetails record={read.data.records[0]}/> :
      read.data.records.length === 0 ? <p>No launches recorded at this Berth.</p> :
      <ol>{read.data.records.map(({ isLatest, run }) => <li key={run.launch.id}>
        <JournalLink href={href?.(run.launch.id)} onOpen={() => onOpen(run.launch.id)}>
          <span>{recordedPhase(run)}{isLatest && ' · Latest'}</span><code>{run.launch.id}</code>
        </JournalLink>
      </li>)}</ol>)}
  </section>
}
