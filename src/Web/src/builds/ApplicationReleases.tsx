import { useEffect, useState } from 'react'
import { ApplicationDeployment } from './ApplicationDeployment'
import { request } from '../api'

type Publication = {
  reference: string
  release: {
    buildId: string; preset: string; revision: string; capabilities: string[]; repository: string
    images: { id: string; reference: string; platform: string }[]
    evidence: Record<string, string>
  }
}
type Review = Publication & { revision: number; published: boolean }

function Details({ item, titles, preview }: { item: Publication; preview?: boolean; titles: Record<string, string> }) {
  const { release } = item
  const [copied, setCopied] = useState('')
  async function copy() {
    try { await navigator.clipboard.writeText(item.reference); setCopied('Copied') }
    catch { setCopied('Select the reference above to copy it manually.') }
  }
  return <div className="grid min-w-0 gap-2 text-sm">
    <strong>{preview ? 'Proposed release reference' : 'Release reference'}</strong>
    <code className="select-all rounded-lg border border-line p-2 text-xs">{item.reference}</code>
    {!preview && <div className="flex flex-wrap items-center gap-2">
      <button onClick={() => void copy()}>Copy reference</button>
      {copied && <span role="status">{copied}</span>}
    </div>}
    <details>
      <summary className="cursor-pointer">Images · {release.images.map(i => titles[i.id] ?? i.id).join(' · ')}</summary>
      {release.images.map(image => <div key={image.id} className="mt-2 grid gap-1">
        <strong>{titles[image.id] ?? image.id} · {image.platform}</strong>
        <code className="select-all text-xs text-muted">{image.reference}</code>
      </div>)}
    </details>
    <details>
      <summary className="cursor-pointer">Composition and build evidence</summary>
      <p>{release.preset} · {release.revision.slice(0, 8)}</p>
      {release.capabilities.length > 0 && <p>{release.capabilities.join(' · ')}</p>}
      <p>Build {release.buildId}</p>
      {Object.entries(release.evidence).map(([name, digest]) => <p key={name}>{name} · <code className="text-xs">{digest}</code></p>)}
    </details>
  </div>
}

export function ImportedBuilds({ base, token, canPublish }: { base: string; token: string; canPublish: boolean }) {
  const [builds, setBuilds] = useState<{ buildId: string; title: string }[]>([])
  const [failed, setFailed] = useState(false)
  const url = base + '/preset'
  useEffect(() => {
    let active = true
    request<typeof builds>(url + '/imports').then(items => { if (active) setBuilds(items) })
      .catch(e => { if (active && e.status !== 404) setFailed(true) })
    return () => { active = false }
  }, [url])
  if (failed) return <p role="alert">Could not load imported builds. Reload this project to retry.</p>
  return builds.map(item => <section key={item.buildId} aria-label={item.title}
    className="panel grid min-w-0 gap-3 wrap-anywhere">
    <div><p className="pb-kicker">Imported build</p><h2>{item.title}</h2></div>
    <p className="text-sm text-muted">Rivetline · {item.buildId.slice(0, 8)} · Use the verified image without rebuilding.</p>
    <ApplicationReleases url={url} token={token} build={item.buildId} titles={{}} canPublish={canPublish} imported/>
  </section>)
}

export function ApplicationReleases({ url, token, build, titles, canPublish, imported, preset }: {
  url: string; token: string; imported?: boolean; preset?: string; build?: string; titles: Record<string, string>; canPublish: boolean
}) {
  const [history, setHistory] = useState<Publication[]>()
  const [review, setReview] = useState<Review>()
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const [reload, setReload] = useState(0)
  useEffect(() => {
    let active = true
    request<Publication[]>(url + '/releases').then(items => { if (active) setHistory(items) })
      .catch(() => { if (active) setError('Could not load application releases.') })
    return () => { active = false }
  }, [url, reload])

  async function submit() {
    if (pending || !build || !canPublish) return
    setPending(true)
    setError('')
    try {
      const result = await request<Review>(url + '/' + build + '/release', review ? {
        method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({ reference: review.reference, revision: review.revision }),
      } : undefined)
      if (result.published) {
        setHistory([result, ...(history ?? []).filter(item => item.reference !== result.reference)])
        setReview(undefined)
      } else setReview(result)
    } catch (e) {
      setReview(undefined)
      setError(e instanceof Error ? e.message : 'Review this build again.')
    } finally { setPending(false) }
  }

  const deployment = (item: Publication) => <ApplicationDeployment buildId={item.release.buildId} url={url + '/' + item.release.buildId + '/deployment'}
    bound={!!item.release.evidence['application-requirements.json']} token={token} reference={item.reference} titles={titles} images={item.release.images}/>
  const current = history?.find(item => item.release.buildId === build)
  const previous = imported ? [] : history?.filter(item => item !== current && item.release.preset === preset && item.release.evidence['plan.json'])
  return <div className="grid min-w-0 gap-3 text-sm" aria-live="polite">
    {history && build && !current && (canPublish ? <>
      {review && <div className="grid min-w-0 gap-2 border-t border-line pt-3">
        <h3 className="font-semibold">Review application release</h3>
        <p>Publish all images and build evidence to the local registry as one immutable release. Nothing will be deployed.</p>
        <Details item={review} titles={titles} preview/>
      </div>}
      <div className="flex flex-wrap gap-2">
        <button className="primary" disabled={pending} onClick={() => void submit()}>
          {pending ? (review ? 'Publishing…' : 'Checking…') : review ? 'Publish release' : 'Review release'}
        </button>
        {review && <button disabled={pending} onClick={() => setReview(undefined)}>Cancel</button>}
      </div>
    </> : <p>A project publisher can publish this build.</p>)}
    {error && <p role="alert">{error} {!history && <button onClick={() => { setError(''); setReload(reload + 1) }}>Retry</button>}</p>}
    {current && <section aria-label="Published application release" className="grid min-w-0 gap-2 border-t border-line pt-3">
      <h3 className="font-semibold">Application release published</h3>
      <p>All images are pinned by digest.</p>
      <Details item={current} titles={titles}/>
      {deployment(current)}
    </section>}
    {!!previous?.length && <details>
      <summary className="cursor-pointer">Earlier application releases ({previous.length})</summary>
      {previous.map(item => <section key={item.reference} aria-label={`Application release ${item.release.buildId}`} className="mt-3 border-t border-line pt-3">
        <h3 className="mb-1 font-semibold">{item.release.preset} · {item.release.buildId.slice(0, 8)}</h3>
        <Details item={item} titles={titles}/>
        {deployment(item)}
      </section>)}
    </details>}
  </div>
}
