import { useEffect, useRef, useState, type ReactNode } from 'react'
import { callProject, request, type Project } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'
import { ProjectDeployments } from './ProjectDeployments'

type Candidate = {
  id: string; buildId: string; packageId: string; version: string; digest: string; publishedUtc: string
}
type Promotion = {
  id: string; publicationId: string; previousDigest: string | null; digest: string; actorName: string
  completedUtc: string | null; status: 'Pending' | 'Succeeded' | 'Failed'; error: string | null
}
type ReleaseState = {
  destination: string | null; stableDigest?: string | null; registryUnavailable?: boolean; canPromote: boolean
  candidates?: Candidate[]; promotions?: Promotion[]
}
type Setting = null | boolean | number | string | Setting[] | { [key: string]: Setting }
type BuildSnapshot = {
  candidate: Candidate; baseImage: string; baseDigest: string; packages: { id: string; versions: string[] }[]; shellSettings: Setting
}
type Comparison = {
  destination: string; stableDigest: string | null; registryUnavailable: boolean
  baseline: BuildSnapshot | null; proposed: BuildSnapshot
}
type Maintainer = { id: string; name: string | null; isOwner: boolean; assigned: boolean }

const formatDate = (value: string) => new Date(value).toLocaleString()
const shortDigest = (digest: string) => digest.slice(0, 19)
const describe = (error: unknown) => error instanceof Error ? error.message : 'The request failed.'

export function ProjectReleases({ project, token, owner, selectedId, onSelect, publicationLinks, back }: {
  project: Project; token: string; owner: boolean; selectedId?: string; onSelect: (id: string) => void; back: ReactNode
  publicationLinks: (id: string, digest: string) => ReactNode
}) {
  const root = `/api/orgs/${project.organizationId}/projects/${project.id}`
  const base = root + '/releases'
  const [state, setState] = useState<ReleaseState>()
  const [comparison, setComparison] = useState<Comparison>()
  const [error, setError] = useState('')
  const [compareError, setCompareError] = useState('')
  const [promotionError, setPromotionError] = useState('')
  const [busy, setBusy] = useState(false)
  const [refresh, setRefresh] = useState(0)
  const [confirmation, setConfirmation] = useState<Comparison>()
  const confirmDialog = useRef<HTMLDialogElement>(null)
  const pending = state?.promotions?.some(item => item.status === 'Pending') ?? false

  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    async function read() {
      try {
        const updated = await request<ReleaseState>(base, { signal: abort.signal })
        if (abort.signal.aborted) return
        setState(updated)
        setError('')
        if (updated.promotions?.some(item => item.status === 'Pending')) timer = setTimeout(() => void read(), 2000)
      } catch (reason) {
        if (abort.signal.aborted) return
        setError(describe(reason))
        timer = setTimeout(() => void read(), 4000)
      }
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [base, refresh])

  useEffect(() => {
    if (!selectedId) return
    const abort = new AbortController()
    void request<Comparison>(`${base}/candidates/${selectedId}`, { signal: abort.signal }).then(value => {
      if (abort.signal.aborted) return
      setComparison(value)
      setCompareError('')
    }, reason => {
      if (!abort.signal.aborted) setCompareError(describe(reason))
    })
    return () => abort.abort()
  }, [base, selectedId, state?.stableDigest, state?.registryUnavailable, refresh])

  useEffect(() => { if (confirmation) confirmDialog.current?.showModal() }, [confirmation])

  const selected = comparison?.proposed.candidate.id === selectedId ? comparison : undefined

  async function promote() {
    if (!confirmation) return
    const view = confirmation
    setBusy(true)
    setPromotionError('')
    try {
      const { candidate } = view.proposed
      const change = await callProject<{ id: string; requestedBy: string }>(project, token, '/stable', { method: 'POST',
        body: { digest: candidate.digest, basedOn: view.stableDigest ?? '', repository: view.destination } })
      // The registry can take a while to answer, and until then this shows that the change is on its way.
      const queued: Promotion = { id: change.id, publicationId: candidate.id, previousDigest: view.stableDigest, digest: candidate.digest,
        actorName: change.requestedBy, completedUtc: null, status: 'Pending', error: null }
      setState(current => current ? { ...current, promotions: [queued, ...(current.promotions ?? [])] } : current)
      confirmDialog.current?.close()
      setRefresh(count => count + 1)
    } catch (reason) {
      confirmDialog.current?.close()
      setPromotionError(describe(reason))
      setRefresh(count => count + 1)
    } finally { setBusy(false) }
  }

  return <div className="grid min-w-0 gap-5">
    <header className="flex flex-wrap items-start justify-between gap-3">
      <div className="pb-entity-heading"><EntityIcon kind="release" size={54} />
        <div><h1>Releases</h1><p className="mt-1 text-sm text-muted wrap-anywhere">{project.name}</p></div></div>
      {back}
    </header>
    {error && <p className="notice" role="alert">{error}</p>}
    {promotionError && <p className="notice" role="alert">{promotionError}</p>}
    {!state ? <p role="status">Loading releases…</p> : !state.destination ? <div className="panel">
      <EmptyState title="No release destination" icon="registry">Configure a destination registry to manage releases.</EmptyState></div>
      : <>
        <section className="panel grid min-w-0 gap-3" aria-labelledby="stable-tag">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 id="stable-tag">Stable</h2>
            <button type="button" className="secondary" onClick={() => setRefresh(count => count + 1)}>Refresh registry</button>
          </div>
          <code className="text-sm text-muted wrap-anywhere">{state.destination}:stable</code>
          <p aria-live="polite">{state.registryUnavailable ? 'The registry is unavailable.' : state.stableDigest
            ? <code data-testid="stable-digest" className="wrap-anywhere">{state.stableDigest}</code> : 'Stable has no digest yet.'}</p>
          {pending && <p role="status">Moving the stable tag…</p>}
        </section>

        <div className="workspace-columns">
          <section className="panel min-w-0" aria-labelledby="candidate-history">
            <h2 id="candidate-history">Published candidates</h2>
            {state.candidates?.length ? <ul className="mt-3 divide-y divide-line">
              {state.candidates.map(item => <li key={item.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
                <div className="pb-entity-heading min-w-0"><EntityIcon kind="candidate" size={42} /><div className="min-w-0">
                  <p className="font-semibold wrap-anywhere">{item.packageId} {item.version}{item.digest === state.stableDigest && <span className="ml-2"><StatusBadge tone="success">Stable</StatusBadge></span>}</p>
                  <p className="text-sm text-muted"><code title={item.digest}>{shortDigest(item.digest)}</code> · {formatDate(item.publishedUtc)}</p>
                </div></div>
                <div className="flex flex-wrap items-center gap-2">{publicationLinks(item.id,item.digest)}
                <button type="button" className="secondary" aria-pressed={selectedId === item.id} onClick={() => {
                  setCompareError('')
                  setPromotionError('')
                  onSelect(item.id)
                }}>Compare <span className="sr-only">{item.packageId} {item.version} {shortDigest(item.digest)}</span></button></div>
              </li>)}
            </ul> : <EmptyState title="No published candidates" icon="candidate">Publish a verified candidate to start a release.</EmptyState>}
          </section>

          <section className="panel min-w-0" aria-labelledby="promotion-history">
            <h2 id="promotion-history">Promotion history</h2>
            {state.promotions?.length ? <ol className="mt-3 divide-y divide-line" aria-live="polite">
              {state.promotions.map(item => <li key={item.id} className="grid min-w-0 gap-1 py-3">
                <p className="flex flex-wrap items-center gap-2 font-semibold wrap-anywhere">{item.actorName}
                  <StatusBadge tone={item.status === 'Succeeded' ? 'success' : item.status === 'Failed' ? 'error' : 'neutral'}>{item.status}</StatusBadge></p>
                <p className="text-sm"><code title={item.previousDigest ?? undefined}>{item.previousDigest ? shortDigest(item.previousDigest) : 'No stable digest'}</code>
                  {' → '}<code title={item.digest}>{shortDigest(item.digest)}</code></p>
                {item.completedUtc && <time dateTime={item.completedUtc} className="text-sm text-muted">{formatDate(item.completedUtc)}</time>}
                {item.error && <p className="notice" role="alert">{item.error}</p>}
              </li>)}
            </ol> : <EmptyState title="No promotions recorded for this service." icon="release" />}
          </section>
        </div>

        {selectedId && <section className="panel grid min-w-0 gap-4" aria-labelledby="release-comparison">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <h2 id="release-comparison">Compare with stable</h2>
            {selected && state.canPromote && !state.registryUnavailable && !selected.registryUnavailable && !pending &&
              selected.stableDigest !== selected.proposed.candidate.digest &&
              <button type="button" className="primary" onClick={() => setConfirmation(selected)}>Promote to stable</button>}
          </div>
          {compareError ? <p className="notice" role="alert">{compareError}</p> : selected
            ? <ComparisonDetails value={selected} root={root} />
            : <p role="status">Loading comparison…</p>}
        </section>}
      </>}
    {owner && <ProjectDeployments root={root} token={token} key={`${root}/${selectedId ?? ''}`} candidate={selected ? {
      id: selected.proposed.candidate.id, image: `${selected.destination}@${selected.proposed.candidate.digest}`,
    } : undefined} />}
    {owner && <Maintainers project={project} base={base} token={token} />}
    <dialog ref={confirmDialog} aria-labelledby="confirm-stable" onClose={() => setConfirmation(undefined)} onCancel={event => {
      if (busy) event.preventDefault()
    }} className="m-auto max-h-[90vh] w-[min(36rem,calc(100%-2rem))] overflow-auto rounded-xl border border-line bg-surface p-5 text-ink shadow-lg backdrop:bg-black/50">
      {confirmation && <div className="grid gap-4">
        <h2 id="confirm-stable">Confirm promotion to stable</h2>
        <p><code className="text-sm wrap-anywhere">{confirmation.destination}:stable</code></p>
        <dl className="grid gap-3">
          <div><dt className="font-semibold">Current digest</dt><dd><code className="wrap-anywhere">{confirmation.stableDigest ?? 'No stable digest'}</code></dd></div>
          <div><dt className="font-semibold">Proposed digest</dt><dd><code className="wrap-anywhere">{confirmation.proposed.candidate.digest}</code></dd></div>
        </dl>
        <div className="flex flex-wrap justify-end gap-3">
          <button type="button" className="secondary" autoFocus disabled={busy} onClick={() => confirmDialog.current?.close()}>Cancel</button>
          <button type="button" className="primary" disabled={busy} onClick={() => void promote()}>{busy ? 'Submitting…' : 'Confirm promotion'}</button>
        </div>
      </div>}
    </dialog>
  </div>
}

function ComparisonDetails({ value, root }: { value: Comparison; root: string }) {
  const { baseline, proposed } = value
  const previous = new Map(baseline?.packages.map(item => [item.id.toLowerCase(), item]))
  const candidate = new Map(proposed.packages.map(item => [item.id.toLowerCase(), item]))
  const changes = [...new Set([...previous.keys(), ...candidate.keys()])].sort()
    .map(id => ({ id: candidate.get(id)?.id ?? previous.get(id)!.id,
      previous: previous.get(id)?.versions.join(', '), proposed: candidate.get(id)?.versions.join(', ') }))
    .filter(row => row.previous !== row.proposed)
  const currentSettings = baseline && formatSettings(baseline.shellSettings)
  const candidateSettings = formatSettings(proposed.shellSettings)

  return <div className="grid min-w-0 gap-4">
    <p className="flex flex-wrap items-center gap-x-4 gap-y-2">
      <span className="font-semibold text-success">Offline verification passed</span>
      <a className="font-semibold text-brand" href={`${root}/operations/${proposed.candidate.buildId}/logs`} target="_blank" rel="noreferrer">View candidate build logs</a>
      {baseline && <a className="font-semibold text-brand" href={`${root}/operations/${baseline.candidate.buildId}/logs`} target="_blank" rel="noreferrer">View stable build logs</a>}
    </p>
    {!baseline && <p className="text-muted">{value.registryUnavailable ? 'The registry is unavailable.' : value.stableDigest
      ? 'Stable points to a digest with no published build record for this service. Showing candidate inputs.' : 'This is the first release. Showing candidate inputs.'}</p>}
    <div><h3 className="mb-2 font-semibold">Package versions</h3>
      {changes.length ? <div className="overflow-x-auto"><table className="w-full min-w-70 text-left text-sm">
        <thead className="border-b border-line"><tr><th className="p-2">Package</th><th className="p-2">Stable</th><th className="p-2">Candidate</th></tr></thead>
        <tbody className="divide-y divide-line">{changes.map(row => <tr key={row.id}><th scope="row" className="p-2 wrap-anywhere">{row.id}</th>
          <td className="p-2"><code className="wrap-anywhere">{row.previous ?? '—'}</code></td>
          <td className="p-2"><code className="wrap-anywhere">{row.proposed ?? '—'}</code></td></tr>)}</tbody>
      </table></div> : <p className="text-sm text-muted">Package versions match stable.</p>}
    </div>
    <div><h3 className="mb-2 font-semibold">Base image</h3>
      {baseline?.baseDigest === proposed.baseDigest && baseline.baseImage === proposed.baseImage ? <p className="text-sm text-muted">Base image matches stable.</p>
        : <div className="workspace-columns">{baseline && <BaseImage title="Stable" value={baseline} />}<BaseImage title="Candidate" value={proposed} /></div>}
    </div>
    <div><h3 className="mb-2 font-semibold">CShells settings</h3>
      {currentSettings === candidateSettings ? <p className="text-sm text-muted">CShells settings match stable.</p>
        : <div className="workspace-columns">{currentSettings && <div className="min-w-0"><h4 className="mb-1 text-sm">Stable</h4>
          <pre className="max-h-72 overflow-auto">{currentSettings}</pre></div>}
          <div className="min-w-0"><h4 className="mb-1 text-sm">Candidate</h4><pre className="max-h-72 overflow-auto">{candidateSettings}</pre></div></div>}
    </div>
  </div>
}

function BaseImage({ title, value }: { title: string; value: BuildSnapshot }) {
  return <div className="min-w-0 text-sm"><h4 className="font-semibold">{title}</h4>
    <code className="block wrap-anywhere">{value.baseImage}</code><code className="wrap-anywhere">{value.baseDigest}</code></div>
}

function formatSettings(settings: Setting) {
  function ordered(value: Setting): Setting {
    if (Array.isArray(value)) return value.map(ordered)
    if (value === null || typeof value !== 'object') return value
    return Object.fromEntries(Object.keys(value).sort().map(key => [key, ordered(value[key])]))
  }
  return JSON.stringify(ordered(settings), null, 2)
}

function Maintainers({ project, base, token }: { project: Project; base: string; token: string }) {
  const [members, setMembers] = useState<Maintainer[]>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function load() {
    try {
      setError('')
      setMembers(await request<Maintainer[]>(`${base}/maintainers`))
    } catch (reason) { setError(describe(reason)) }
  }

  async function update(item: Maintainer) {
    setBusy(true)
    try {
      await callProject(project, token, '/maintainers/' + item.id, { method: item.assigned ? 'DELETE' : 'PUT' })
      await load()
    } catch (reason) { setError(describe(reason)) }
    finally { setBusy(false) }
  }

  return <details className="panel" onToggle={event => { if (event.currentTarget.open) void load() }}>
    <summary className="cursor-pointer font-semibold">Maintainers</summary>
    {error && <p className="notice mt-3" role="alert">{error}</p>}
    <p className="mt-3 text-sm text-muted">Maintainers can promote verified candidates to stable. Organization owners maintain every service.</p>
    {members && <ul className="mt-2 divide-y divide-line">
      {members.map(item => <li key={item.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
        <span className="min-w-0 wrap-anywhere">{item.name ?? 'Organization member'}</span>
        {item.isOwner ? <span className="text-sm text-muted">Organization owner</span>
          : <button type="button" className="secondary" disabled={busy} onClick={() => void update(item)}>
            {item.assigned ? 'Remove maintainer' : 'Make maintainer'}<span className="sr-only"> {item.name}</span>
          </button>}
      </li>)}
    </ul>}
  </details>
}
