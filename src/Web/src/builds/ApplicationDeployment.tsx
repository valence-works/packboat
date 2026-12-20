import { useEffect, useState } from 'react'
import { request } from '../api'

type Status = {
  instances: { id: string; url: string; state: string }[]
  change?: string
  approval?: string
  platform?: string
}

export function ApplicationDeployment({ url, token, reference, titles, images }: {
  url: string; token: string; reference: string; titles: Record<string, string>; images: { id: string }[]
}) {
  const [status, setStatus] = useState<Status>()
  const [pending, setPending] = useState('')
  const [error, setError] = useState('')
  const [remove, setRemove] = useState(false)
  const [reload, setReload] = useState(0)
  useEffect(() => {
    let active = true
    request<Status>(url).then(result => { if (active) setStatus(result) })
      .catch(e => { if (active) setError(e.message) })
    return () => { active = false }
  }, [url, reload])

  function refresh() {
    setRemove(false)
    setError('')
    setStatus(undefined)
    setReload(reload + 1)
  }

  async function submit(action: 'review' | 'deploy' | 'remove') {
    if (pending) return
    setPending(action)
    setError('')
    try {
      const result = await request<Status>(url, {
        method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({ action, reference, approval: action === 'remove' ? status?.change : status?.approval }),
      })
      setStatus(result)
    } catch (e) {
      setStatus(undefined)
      setError(e instanceof Error ? e.message : 'Refresh deployment status.')
    } finally { setPending(''); setRemove(false) }
  }

  const deployed = !!status?.instances.length
  const ready = deployed && images.every(image => status?.instances.some(i => i.id === image.id && i.state === 'Ready'))
  return <section aria-label="Local deployment" className="grid min-w-0 gap-2 border-t border-line pt-3">
    <strong>Local Docker{deployed && (ready ? ' · Ready' : ' · Check targets')}</strong>
    {!status && !error && <p>Checking deployment…</p>}
    {error && <div role="alert">{error} <button onClick={refresh}>Refresh status</button></div>}
    {pending === 'deploy' && <p role="status">Pulling the pinned images and checking each endpoint. This can take up to two minutes.</p>}
    {status && !deployed && <>
      {status.approval && <>
        <p>Run {images.map(i => titles[i.id] ?? i.id).join(' + ')} on {status.platform} using the published digests.</p>
        <p>Uses the installed development settings and automatic loopback ports. Removing the deployment deletes its temporary data.</p>
      </>}
      <div className="flex flex-wrap gap-2">
        <button className="primary" disabled={!!pending} onClick={() => void submit(status.approval ? 'deploy' : 'review')}>
          {pending === 'deploy' ? 'Deploying…' : pending === 'review' ? 'Checking…' : status.approval ? 'Deploy release' : 'Review deployment'}
        </button>
        {status.approval && <button disabled={!!pending} onClick={refresh}>Cancel</button>}
      </div>
    </>}
    {deployed && <>
      {images.map(image => {
        const instance = status?.instances.find(i => i.id === image.id)
        return <div key={image.id} className="flex flex-wrap items-center justify-between gap-2">
          <span>{titles[image.id] ?? image.id} · {instance?.state ?? 'Missing'}</span>
          {instance?.state === 'Ready' && <a href={instance.url} target="_blank" rel="noreferrer">Open {titles[image.id] ?? image.id} ↗</a>}
        </div>
      })}
      {remove && <p>Remove these containers and their temporary data? The published release stays available.</p>}
      <div className="flex flex-wrap gap-2">
        <button disabled={!!pending} onClick={refresh}>{remove ? 'Cancel' : 'Refresh status'}</button>
        <button disabled={!!pending} onClick={() => remove ? void submit('remove') : setRemove(true)}>
          {pending ? 'Removing…' : remove ? 'Confirm removal' : 'Remove deployment'}
        </button>
      </div>
    </>}
  </section>
}
