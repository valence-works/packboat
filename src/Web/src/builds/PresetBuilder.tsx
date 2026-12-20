import { useEffect, useState } from 'react'
import { HttpError, request } from '../api'
import { ApplicationReleases } from './ApplicationReleases'
import { EntityIcon } from '../design/Primitives'

type Selection = { preset: string; capabilities: string[]; reviewId: string; approval: string }
type Target = {
  id: string; platform: string; baseImage: string
  packages: { id: string; version: string }[]
  closure: { id: string }[]
  settings: { feature: string; name: string; value: boolean }[]
}
type Review = {
  selection: Selection
  plan: { targets: Target[]; reasons: { sourceKind: string; source: string; kind: string; id: string; target: string }[] }
}
type Latest = {
  reviewId: string; capabilities: string[]; state: 'Accepted' | 'Running' | 'Succeeded' | 'Failed'
  images?: { id: string; manifestDigest: string }[]
}
type Profile = {
  available: boolean; preset: { id: string; revision: string }; title: string; description: string
  counts: Record<string, { packages: number; features: number }>
  targets: Record<string, string>; capabilities: { id: string; title: string; contributions: string[] }[]
  latest?: Latest
}

export function PresetBuilder({ base, token, canPublish }: { base: string; token: string; canPublish: boolean }) {
  const url = base + '/preset'
  const [profile, setProfile] = useState<Profile>()
  const [selected, setSelected] = useState<string[]>([])
  const [editing, setEditing] = useState(false)
  const [review, setReview] = useState<Review>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const [retry, setRetry] = useState(0)
  const latest = profile?.latest
  const running = latest?.state === 'Accepted' || latest?.state === 'Running'

  useEffect(() => {
    let disposed = false
    let timer: number
    async function refresh() {
      try {
        const next = await request<Profile>(url)
        if (disposed) return
        if (!next.available) { setProfile(undefined); return }
        setProfile(next)
        if (!running && next.latest) setSelected(next.latest.capabilities)
        if (running && ['Accepted', 'Running'].includes(next.latest?.state ?? ''))
          timer = window.setTimeout(refresh, 1500)
      } catch (e) {
        if (!disposed && !(e instanceof HttpError && e.status === 404))
          setError('The preset service is unavailable. You can still build from packages.')
      }
    }
    void refresh()
    return () => { disposed = true; window.clearTimeout(timer) }
  }, [url, running, retry])

  async function submit() {
    if (!profile || pending || running) return
    setPending(true)
    setError('')
    try {
      const result = await request<Review | { reviewId: string }>(url, {
        method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify(review?.selection ?? { preset: profile.preset.id, capabilities: selected }),
      })
      if ('reviewId' in result) {
        setEditing(false)
        setProfile({ ...profile, latest: { reviewId: result.reviewId, capabilities: selected, state: 'Accepted' } })
        setReview(undefined)
      } else setReview(result)
    } catch (e) {
      setReview(undefined)
      setError(e instanceof Error ? e.message : 'Review the preset again.')
    } finally { setPending(false) }
  }

  if (!profile && !error) return null
  const download = url + '/' + latest?.reviewId + '/'
  return <section className="panel grid min-w-0 gap-4 wrap-anywhere" aria-label="Application preset">
    {profile && <>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex min-w-0 items-center gap-3">
          <EntityIcon kind="project" size={44}/>
          <div><p className="pb-kicker">Application preset</p><h2>{profile.title}</h2></div>
        </div>
        {!editing && !running && <button className="primary" onClick={() => setEditing(true)}>
          {latest ? 'Configure preset' : 'Use ' + profile.title}
        </button>}
      </div>
      <p className="text-sm text-muted">{profile.description}</p>
      {editing && !running && <>
        <fieldset className="grid gap-2" disabled={pending}>
          <legend className="mb-2 font-semibold">Optional capabilities</legend>
          {profile.capabilities.map(c => <label key={c.id} className="flex cursor-pointer items-start gap-3 rounded-lg border border-line p-3">
            <input type="checkbox" checked={selected.includes(c.id)} className="mt-1" onChange={event => {
              setSelected(event.target.checked ? [...selected, c.id] : selected.filter(id => id !== c.id))
              setReview(undefined); setError('')
            }}/>
            <span><strong>{c.title}</strong><span className="block text-sm text-muted">
              {c.contributions.map(s => s.split('/').pop()?.replaceAll('-', ' ')).join(' · ')}
            </span></span>
          </label>)}
        </fieldset>
        {review && <div className="grid gap-3" aria-label="Preset review" role="region">
          <h3>Review images</h3>
          {review.plan.targets.map(target => {
            const reasons = review.plan.reasons.filter(r => r.sourceKind === 'contribution' && r.target === target.id)
            const baseline = profile.counts[target.id]
            const added = target.closure.length - baseline.features
            const addedPackages = target.packages.length - baseline.packages
            const packages = target.packages.filter(pkg => reasons.some(r => r.kind === 'package' && r.id === pkg.id))
            return <div key={target.id} className="grid gap-2 border-t border-line pt-3 text-sm">
              <strong>{profile.targets[target.id]} · {target.platform}</strong>
              <p>{target.packages.length} packages · {target.closure.length} features</p>
              {selected.length > 0 && (reasons.length === 0 ? <p className="text-muted">Unchanged from the preset</p> :
                <p className="font-medium">Adds {addedPackages} package{addedPackages === 1 ? '' : 's'} and {added} feature{added === 1 ? '' : 's'}</p>)}
              <details><summary className="cursor-pointer">Packages, features and sources</summary>
                <p className="my-2">{target.baseImage}</p>
                {packages.map(pkg => <p key={pkg.id}><strong>{pkg.id} {pkg.version}</strong></p>)}
                {target.settings.map(s => <p key={s.feature + s.name}>{s.feature} · {s.name} = {String(s.value)}</p>)}
                {reasons.map(r => <p key={r.kind + r.source + r.id}>{r.id} ← {r.source}</p>)}
                <p className="mt-2"><strong>Packages</strong></p>
                <p>{target.packages.map(p => p.id + ' ' + p.version).join(', ')}</p>
                <p className="mt-2"><strong>Features</strong></p>
                <p>{target.closure.map(f => f.id).join(', ')}</p>
              </details>
            </div>
          })}
          <p className="text-sm text-muted">Revision {profile.preset.revision.slice(0, 8)} · Builds local OCI archives. Publication and deployment are separate.</p>
        </div>}
        <div className="flex flex-wrap gap-2">
          <button className="primary" disabled={pending} onClick={() => void submit()}>
            {pending ? (review ? 'Submitting…' : 'Planning…') : review ? 'Build images' : 'Review preset'}
          </button>
          <button disabled={pending} onClick={() => { setEditing(false); setReview(undefined); setError(''); setSelected(latest?.capabilities ?? []) }}>Cancel</button>
        </div>
      </>}
      {latest && !editing && <div aria-live="polite" className="grid min-w-0 gap-2 border-t border-line pt-3 text-sm">
        <strong>Latest preset build · {[profile.title, ...profile.capabilities.filter(c => latest.capabilities.includes(c.id)).map(c => c.title)].join(' + ')}</strong>
        {running && <p>{latest.state === 'Accepted' ? 'Queued' : 'Building and checking images with Rivetline…'}</p>}
        {latest.state === 'Failed' && <p role="alert">Build failed. Check the installed inputs and review again.</p>}
        {latest.state === 'Succeeded' && <>
          <p>Image archives verified</p>
          {latest.images?.map(image => <div key={image.id} className="grid gap-1">
            <a href={download + image.id + '.oci.tar'} download>Download {profile.targets[image.id]} OCI</a>
            <code className="text-xs text-muted">{image.manifestDigest}</code>
          </div>)}
          <div className="flex flex-wrap gap-4"><a href={download + 'plan.json'} download>Keelchart plan</a>
            <a href={download + 'distribution.lock.json'} download>Build lock</a>
            <a href={download + 'build-receipt.json'} download>Build receipt</a></div>
        </>}
      </div>}
      {!editing && <ApplicationReleases key={latest?.reviewId} url={url} token={token} titles={profile.targets}
        build={latest?.state === 'Succeeded' ? latest.reviewId : undefined} canPublish={canPublish}/>}
    </>}
    {error && <div role="alert">{error} <button onClick={() => { setError(''); setRetry(retry + 1) }}>Reload preset</button></div>}
  </section>
}
