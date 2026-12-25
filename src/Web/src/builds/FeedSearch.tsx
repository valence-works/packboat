import { useEffect, useRef, useState, type ReactNode } from 'react'
import { request, type StoredPackage } from '../api'

export interface Feed { id: string; name: string }
interface Hit { id: string; version: string | null; description?: string; title?: string; updateAvailable?: boolean }
interface Matches { feedId: string; name: string; packages: Hit[]; error?: string }
export interface Discovery {
  q: string; source: string; prerelease: boolean; picked?: { id: string; feedId: string; version?: string; limit?: number }
}
export const newSearch: Discovery = { q: '', source: '', prerelease: false }

export function PackageAvailability({ base, pkg, prerelease }: { base: string; pkg: StoredPackage; prerelease: boolean }) {
  const [hit, setHit] = useState<Hit>()
  const [state, setState] = useState('Checking…')
  const [attempt, retry] = useState(0)
  useEffect(() => {
    if (!pkg.feedId) return
    const abort = new AbortController()
    setHit(undefined); setState('Checking…')
    const query = new URLSearchParams({ q: pkg.packageId, feedId: pkg.feedId, prerelease: String(prerelease), selectedVersion: pkg.version })
    request<Matches[]>(base + '/feeds/search?' + query, { signal: abort.signal }).then(groups => {
      if (abort.signal.aborted) return
      const group = groups.find(g => g.feedId === pkg.feedId)
      setHit(group?.packages.find(p => p.id.toLowerCase() === pkg.packageId.toLowerCase()))
      setState(group?.error ?? (prerelease ? 'No listed match' : 'No stable match'))
    }, () => { if (!abort.signal.aborted) setState('Feed unavailable') })
    const refresh = () => { if (!document.hidden) retry(v => v + 1) }
    const timer = window.setInterval(refresh, 60000)
    document.addEventListener('visibilitychange', refresh)
    return () => { abort.abort(); clearInterval(timer); document.removeEventListener('visibilitychange', refresh) }
  }, [base, pkg.id, pkg.feedId, pkg.packageId, pkg.version, prerelease, attempt])
  if (!pkg.feedId) return <span className="text-sm text-muted">{pkg.sourceFeed ? 'Source unavailable' : 'No feed for archive'}</span>
  return hit?.version ? <><strong>{hit.version}</strong>{hit.updateAvailable && <small className="plan-update">Update available</small>}</>
    : <><span className="text-sm text-muted">{hit ? 'Unknown' : state}</span>{state !== 'Checking…' && <button className="plan-text" onClick={() => retry(v => v + 1)}>Check again</button>}</>
}

export function FeedSearch({ base, feeds, token, initialQuery, discovery, change, selected = [], importPackage, done, disabled, onImporting, action }: {
  base: string; feeds: Feed[]; token: string; initialQuery?: string; disabled: boolean
  discovery?: Discovery; change?: (value: Discovery) => void; selected?: StoredPackage[]
  importPackage?: (pkg: { id: string }, feedId: string) => Promise<void>; done?: () => void; onImporting?: (busy: boolean) => void
  action?: ReactNode
}) {
  const [local, setLocal] = useState({ ...newSearch, q: initialQuery ?? '' })
  const filters = discovery ?? local
  const update = change ?? setLocal
  const { q, source, prerelease, picked } = filters
  const [attempt, retry] = useState(0)
  const [matches, setMatches] = useState<Matches[]>()
  const [searchError, setSearchError] = useState('')
  const [history, setHistory] = useState<string[]>()
  const limit = picked?.limit ?? 200
  const pages = useRef<{ key: string; versions: string[]; more: boolean } | null>(null)
  const [reading, setReading] = useState(false)
  const [more, setMore] = useState(false)
  const [historyError, setHistoryError] = useState('')
  const [importError, setImportError] = useState<{ packageId: string; feedId: string; message: string }>()
  const [adding, setAdding] = useState(false)
  const select = useRef<HTMLSelectElement>(null)
  const prereleaseToggle = useRef<HTMLInputElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)
  const focusVersion = useRef(false)
  const available = !source || feeds.some(f => f.id === source)
  const feed = feeds.find(f => f.id === picked?.feedId)
  const current = selected.find(p => p.packageId.toLowerCase() === picked?.id.toLowerCase())
  const sameSource = current && current.feedId === feed?.id
  const pickedHit = matches?.find(g => g.feedId === picked?.feedId)?.packages.find(p => p.id.toLowerCase() === picked?.id.toLowerCase())
  const version = [picked?.version, sameSource ? current.version : undefined, pickedHit?.version].find(v => v && history?.includes(v)) ?? history?.[0]
  const noStableMatches = !prerelease && !!matches?.length && matches.every(group => !group.error && !group.packages.length)
  useEffect(() => {
    const abort = new AbortController()
    setMatches(undefined); setSearchError(''); setImportError(undefined)
    if (!q.trim() || !feeds.length || !available) return
    const timer = setTimeout(() => {
      const query = new URLSearchParams({ q: q.trim(), prerelease: String(prerelease) })
      if (source) query.set('feedId', source)
      request<Matches[]>(base + '/feeds/search?' + query, { signal: abort.signal }).then(rows => {
        if (!abort.signal.aborted) setMatches(rows.sort((a, b) => Number(!!b.packages.length) - Number(!!a.packages.length)))
      }, reason => { if (!abort.signal.aborted) setSearchError(reason.message) })
    }, 250)
    return () => { clearTimeout(timer); abort.abort() }
  }, [base, q, source, prerelease, feeds.length, available, attempt])
  useEffect(() => {
    const abort = new AbortController()
    setHistoryError(''); setImportError(undefined)
    if (!picked || !feed) { pages.current = null; setHistory(undefined); setMore(false); return }
    const key = JSON.stringify([base, picked.id, feed.id, prerelease, attempt])
    const previous = pages.current?.key === key ? pages.current : undefined
    setHistory(previous?.versions); setMore(previous?.more ?? false); setReading(true)
    const packageId = picked.id, feedId = feed.id
    async function read() {
      const versions = [...previous?.versions ?? []]
      let hasMore = previous?.more ?? true
      while (hasMore && versions.length < limit) {
        const query = new URLSearchParams({ packageId, feedId, prerelease: String(prerelease), skip: String(versions.length) })
        const page = await request<string[]>(base + '/feed/versions?' + query, { signal: abort.signal })
        versions.push(...page)
        hasMore = page.length === 200
      }
      if (!abort.signal.aborted) {
        pages.current = { key, versions, more: hasMore }
        setHistory(versions); setMore(hasMore)
      }
    }
    void read().catch(e => { if (!abort.signal.aborted) setHistoryError(e.message) })
      .finally(() => { if (!abort.signal.aborted) setReading(false) })
    return () => abort.abort()
  }, [base, picked?.id, feed?.id, prerelease, attempt, limit])
  useEffect(() => { if (history && focusVersion.current) { select.current?.focus({ preventScroll: true }); focusVersion.current = false } }, [history])
  function choose(id: string, feedId: string, button: HTMLButtonElement) {
    trigger.current = button; focusVersion.current = true
    update({ ...filters, picked: { id, feedId } })
    if (picked?.id === id && picked.feedId === feedId) { select.current?.focus({ preventScroll: true }); focusVersion.current = false }
  }
  async function add(packageId: string, feedId: string, selectedVersion: string) {
    if (!importPackage) return
    setAdding(true); onImporting?.(true); setImportError(undefined)
    try {
      const pkg = await request<{ id: string }>(base + '/packages/from-feed', { method: 'POST',
        headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: JSON.stringify({ feedId, packageId, version: selectedVersion }) })
      await importPackage(pkg, feedId)
    } catch (reason) { setImportError({ packageId, feedId, message: (reason as Error).message }) }
    finally { setAdding(false); onImporting?.(false) }
  }
  const inspector = picked && feed && <aside className="plan-inspector" aria-label="Version history"><div><small>Version history</small><h3>{pickedHit?.title || picked.id}</h3><small>{pickedHit?.title && pickedHit.title !== picked.id ? picked.id + ' · ' : ''}{feed.name}</small></div>
        <div className="plan-actions">{current && <div><small>In plan</small><strong>{current.version}</strong></div>}
          <div><small>Latest eligible</small><strong>{pickedHit?.version ?? 'Unknown'}</strong></div></div>
        {historyError ? <p role="alert">{historyError} <button className="secondary" onClick={() => retry(v => v + 1)}>Retry versions</button></p>
          : !history ? <p role="status">Reading versions…</p> : history.length ? <label>Choose an exact version<select ref={select} aria-label="Choose an exact version" value={version}
            onChange={e => update({ ...filters, picked: { ...picked, version: e.target.value } })}>{history.map(v => <option key={v} value={v}>{v}</option>)}</select></label>
          : <p>No eligible versions for this filter.</p>}
        {more && <button className="secondary" disabled={reading} onClick={() => update({ ...filters, picked: { ...picked, limit: limit + 200 } })}>Show older versions</button>}
        {importPackage && version && <><button className="primary" disabled={sameSource && current.version === version}
          onClick={() => void add(picked.id, feed.id, version)}>{sameSource && current.version === version ? 'Already in plan' : current ? 'Use ' + version : 'Add ' + version + ' to plan'}</button>
          </>}
        {!pickedHit && importError?.packageId === picked.id && importError.feedId === feed.id && <p role="alert">{importError.message}</p>}
        <button className="plan-text" onClick={() => { update({ ...filters, picked: undefined }); trigger.current?.focus({ preventScroll: true }) }}>Close version history</button>
      </aside>
  return <section className="plan-discovery grid min-w-0 gap-4" aria-label="Find packages">
    <div className="plan-heading"><h2>Find packages</h2>{(action || done) && <div className="plan-actions">{action}
      {done && <button className="secondary" disabled={adding} onClick={done}>Done · {selected.length} in plan</button>}</div>}</div>
    {!feeds.length ? <p>No package feeds are available to this service.</p> : <fieldset disabled={disabled || adding} className="grid min-w-0 gap-4">
      <div className="plan-filters">
        <label>Search packages<input type="search" className="field" placeholder="Package name or ID" maxLength={100}
          value={q} onChange={e => update({ ...filters, q: e.target.value, picked: undefined })}/></label>
        <label>Package source<select aria-label="Package source" value={source} onChange={e => update({ ...filters, source: e.target.value, picked: undefined })}>
          <option value="">All available feeds</option>{!available && <option value={source}>Unavailable source</option>}
          {feeds.map(f => <option key={f.id} value={f.id}>{f.name}</option>)}</select></label>
        <label className="plan-check"><input ref={prereleaseToggle} type="checkbox" checked={prerelease} onChange={e => update({ ...filters, prerelease: e.target.checked, picked: undefined })}/>Include prerelease versions</label>
      </div>
      {!q.trim() && <p className="text-sm text-muted">Search by package name or exact ID.</p>}
      {importPackage && <p className="text-sm text-muted">Adding a version imports its archive into the package library.</p>}
      {!available && <p role="alert">This source is unavailable. Choose another source to search.</p>}
      <div className="min-w-0">
        {available && q.trim() && !matches && !searchError && <p role="status">Searching feeds…</p>}
        {searchError && <p role="alert">{searchError} <button className="secondary" onClick={() => retry(v => v + 1)}>Retry</button></p>}
        {noStableMatches && <div className="notice plan-actions">
          <p>No stable releases found.</p>
          <button className="secondary" onClick={() => {
            prereleaseToggle.current?.focus()
            update({ ...filters, prerelease: true, picked: undefined })
          }}>Search prerelease versions</button>
        </div>}
        {matches?.map(group => <section key={group.feedId} className="plan-source"><h3>{group.name}</h3>
          {group.error && <p>{group.error} <button className="plan-text" onClick={() => retry(v => v + 1)}>Retry search</button></p>}
          {!group.error && !group.packages.length && !noStableMatches && <p className="text-sm text-muted">{prerelease ? 'No matching packages.' : 'No stable releases found.'}</p>}
          {group.packages.map(hit => {
            const pin = selected.find(p => p.packageId.toLowerCase() === hit.id.toLowerCase())
            const latest = hit.version
            const alreadySelected = pin?.feedId === group.feedId && pin.version === latest
            const expanded = picked?.feedId === group.feedId && picked.id.toLowerCase() === hit.id.toLowerCase()
            return <div key={hit.id} className="min-w-0">
              <div className="plan-result"><div>
                <button type="button" className="plan-package-name" aria-expanded={expanded} onClick={e => choose(hit.id, group.feedId, e.currentTarget)}>{hit.title || hit.id}</button>
                {hit.description && <p>{hit.description}</p>}{hit.title && hit.title !== hit.id && <small>{hit.id}</small>}
                {pin && <small className="plan-pin">In plan · {pin.version}{pin.feedId !== group.feedId && ' · another source'}</small>}
              </div><div className="grid justify-items-start gap-2"><div><small>Latest eligible</small><strong>{latest ?? 'Unknown'}</strong></div>
                {importPackage && latest && <button type="button" className="secondary" disabled={alreadySelected}
                  aria-label={(alreadySelected ? 'Already in plan ' : pin ? 'Use latest ' : 'Add latest ') + (hit.title || hit.id)}
                  onClick={() => void add(hit.id, group.feedId, latest)}>{alreadySelected ? 'Already in plan' : pin ? 'Use latest' : 'Add latest'}</button>}
              </div></div>
              {importError?.packageId === hit.id && importError.feedId === group.feedId && <p role="alert" className="notice">{importError.message}</p>}
              {expanded && inspector}
            </div>
          })}
          {!group.packages.length && /^[a-z0-9_][a-z0-9_.-]*$/i.test(q.trim()) && <button className="secondary" onClick={e => choose(q.trim(), group.feedId, e.currentTarget)}>Look up exact ID {q.trim()}</button>}
          {picked?.feedId === group.feedId && !pickedHit && inspector}
        </section>)}
      {!matches?.some(group => group.feedId === picked?.feedId) && inspector}
      </div>
    </fieldset>}
  </section>
}
