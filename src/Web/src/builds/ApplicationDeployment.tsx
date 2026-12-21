import { useEffect, useRef, useState } from 'react'
import { request } from '../api'

type Binding = { id: string; name: string; environment: string; connection: string; consumers: string[] }
type Status = {
  databases?: { id: string; name: string }[]
  binding?: Binding
  previous?: Binding
  restoring?: boolean
  recovery?: boolean
  message?: string
  instances: { id: string; url: string; state: string; binding?: Binding }[]
  change?: string
  approval?: string
  platform?: string
}

type Placement = { id: string; name: string }
type Props = {
  url: string; token: string; reference: string; titles: Record<string, string>; images: { id: string }[]
}

export function ApplicationDeployment({ bound, ...props }: Props & { bound: boolean }) {
  const [placements, setPlacements] = useState<Placement[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    if (!bound) return
    let active = true
    request<{ placements: Placement[] }>(props.url + '?placements=true')
      .then(result => { if (active) setPlacements(result.placements) })
      .catch(e => { if (active) setError(e.message) })
    return () => { active = false }
  }, [bound, props.url])
  if (!bound) return <Deployment {...props} />
  if (error) return <p role="alert">{error} Reload to check environments again.</p>
  if (!placements) return <p>Checking environments…</p>
  if (!placements.length) return <p>No environments have been prepared for this release.</p>
  return placements.map(placement => <Deployment key={placement.id} {...props} placement={placement}/>)
}

function Deployment({ url, token, reference, titles, images, placement }: Props & { placement?: Placement }) {
  const statusUrl = placement ? url + '?placement=' + placement.id : url
  const [status, setStatus] = useState<Status>()
  const [database, setDatabase] = useState('')
  const [pending, setPending] = useState('')
  const [error, setError] = useState('')
  const review = useRef<HTMLDivElement>(null)
  const [changing, setChanging] = useState(false)
  const [remove, setRemove] = useState(false)
  const [reload, setReload] = useState(0)
  useEffect(() => {
    let active = true
    request<Status>(statusUrl).then(result => { if (active) setStatus(result) })
      .catch(e => { if (active) setError(e.message) })
    return () => { active = false }
  }, [statusUrl, reload])

  useEffect(() => {
    if (changing && status?.approval) review.current?.focus()
  }, [changing, status?.approval])

  function refresh() {
    setChanging(false)
    setRemove(false)
    setError('')
    setStatus(undefined)
    setReload(reload + 1)
  }

  async function submit(action: 'review' | 'deploy' | 'remove' | 'review-change' | 'apply-change' | 'recover', selected = database) {
    if (pending) return
    setPending(action)
    setError('')
    try {
      const result = await request<Status>(url, {
        method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({ action, reference, placement: placement?.id, database: selected || undefined,
          approval: action === 'remove' || action === 'recover' ? status?.change : status?.approval }),
      })
      if (action === 'remove' || action === 'apply-change' || action === 'recover') { setDatabase(''); refresh() }
      else setStatus({ ...result, databases: status?.databases, previous: status?.previous })
    } catch (e) {
      setStatus(undefined)
      setError(e instanceof Error ? e.message : 'Refresh deployment status.')
    } finally { setPending(''); setRemove(false) }
  }

  const deployed = !!status?.instances.length
  const binding = status?.instances[0]?.binding ?? status?.binding
  const ready = deployed && images.every(image => status?.instances.some(i => i.id === image.id && i.state === 'Ready'))
  return <section aria-label={placement ? placement.name + ' deployment' : 'Local deployment'} className="grid min-w-0 gap-2 border-t border-line pt-3">
    <div className="flex flex-wrap items-center justify-between gap-2">
      {placement && <h3 className="font-semibold">{placement.name}</h3>}
      <strong>Local Docker{deployed && (ready ? ' · Ready' : ' · Check targets')}</strong>
    </div>
    {!status && !error && <p>Checking deployment…</p>}
    {error && <div role="alert">{error} <button onClick={refresh}>Refresh status</button></div>}
    {status?.message && !changing && !remove && <p role="status">{status.message}</p>}
    {(!deployed || (changing && !status?.previous)) && status?.databases && (status.databases.length ?
      <label className="grid gap-1">{changing ? 'New PostgreSQL database' : 'PostgreSQL database'}
        <select className="field min-w-0" value={database} disabled={!!pending} onChange={event => {
          setDatabase(event.target.value)
          setStatus({ ...status, approval: undefined, binding: undefined })
        }}>
          <option value="">Choose a prepared database</option>
          {status.databases.map(db => <option key={db.id} value={db.id}>{db.name}</option>)}
        </select>
      </label> : <p>No approved PostgreSQL databases are available for this release.</p>)}
    {binding && <div className="grid gap-1 rounded-lg border border-line p-3">
      <strong>{changing ? 'Current PostgreSQL database' : 'PostgreSQL · read and write'}</strong>
      <p>{binding.connection} → {binding.name}</p>
      <p>Shared by {binding.consumers.join(' and ')}</p>
      {!deployed && <p>Packboat will initialize this empty database. Removing this deployment keeps the database.</p>}
    </div>}
    {pending === 'deploy' && <p role="status">Pulling the pinned images and checking each endpoint. This can take up to two minutes.</p>}
    {status && !deployed && <>
      {status.approval && <>
        <p>Run {images.map(i => titles[i.id] ?? i.id).join(' + ')} on {status.platform} using the published digests.</p>
        <p>Uses the installed local settings and automatic loopback ports. Removing the deployment deletes temporary container data.</p>
      </>}
      <div className="flex flex-wrap gap-2">
        <button className="primary" disabled={!!pending || (!!status.databases && !status.databases.some(db => db.id === database))} onClick={() => void submit(status.approval ? 'deploy' : 'review')}>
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
      {status?.recovery ? <>
        <p role="alert">This change has not finished. Recover the original deployment before making another change.</p>
        <div className="flex flex-wrap gap-2">
          <button disabled={!!pending} onClick={refresh}>Refresh status</button>
          <button disabled={!!pending} onClick={() => void submit('recover')}>{pending ? 'Recovering…' : 'Retry recovery'}</button>
        </div>
      </> : changing ? <>
        {status?.approval && status.binding && binding && <div ref={review} tabIndex={-1} className="grid gap-1 rounded-lg border border-line p-3">
          <strong>{binding.name} → {status.binding.name}</strong>
          <p>Moves {binding.consumers.join(' and ')} together. Other environments stay unchanged.</p>
          <p>{status.restoring ? 'Restores the retained server and its existing data.' : 'Starts with an empty database.'} No data is copied or merged.</p>
          <p>{placement?.name} will briefly stop. If startup fails, Packboat will try to restart {binding.name} and check readiness.</p>
        </div>}
        {pending === 'apply-change' && <p role="status">Switching databases and checking readiness. Recovery can take several minutes.</p>}
        <div className="flex flex-wrap gap-2">
          <button className="primary" disabled={!!pending || !database} onClick={() => void submit(status?.approval ? 'apply-change' : 'review-change')}>
            {pending ? (pending === 'apply-change' ? 'Switching…' : 'Checking…') : !status?.approval ? 'Review change' : status.restoring ? 'Restore database' : 'Apply change'}
          </button>
          <button disabled={!!pending} onClick={refresh}>Cancel</button>
        </div>
      </> : <>
        {remove && <p>Remove {placement ? 'the deployment in ' + placement.name : 'this deployment'} and its temporary data? {status?.previous && 'The retained container will also be removed. '}The published release{binding ? ' and PostgreSQL database remain' : ' stays'} available.</p>}
        <div className="flex flex-wrap gap-2">
          {!remove && ready && binding && !!status?.databases?.length && <button disabled={!!pending} onClick={() => {
            setChanging(true)
            setDatabase(status.previous?.id ?? '')
            if (status.previous) void submit('review-change', status.previous.id)
          }}>{status.previous ? 'Review restore to ' + status.previous.name : 'Change database'}</button>}
          <button disabled={!!pending} onClick={refresh}>{remove ? 'Cancel' : 'Refresh status'}</button>
          <button disabled={!!pending} onClick={() => remove ? void submit('remove') : setRemove(true)}>
            {pending ? 'Removing…' : remove ? 'Confirm removal' : 'Remove deployment'}
          </button>
        </div>
      </>}
    </>}
  </section>
}
