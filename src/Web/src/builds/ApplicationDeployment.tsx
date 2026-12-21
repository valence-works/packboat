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

type Placement = { id: string; name: string; selected?: string }
type Environments = { placements: Placement[]; available?: string[] }
type SetupReview = { approval: string; connection: string; consumers: string[]; database: string }
type Props = {
  buildId: string; url: string; token: string; reference: string; titles: Record<string, string>; images: { id: string }[]
}

export function ApplicationDeployment({ bound, ...props }: Props & { bound: boolean }) {
  const [environments, setEnvironments] = useState<Environments>()
  const [error, setError] = useState('')
  const [reload, setReload] = useState(0)
  useEffect(() => {
    if (!bound) return
    let active = true
    request<Environments>(props.url + '?placements=true')
      .then(result => { if (active) setEnvironments(result) })
      .catch(e => { if (active) setError(e.message) })
    return () => { active = false }
  }, [bound, props.url, reload])
  function refresh() {
    setError(''); setEnvironments(undefined); setReload(reload + 1)
  }
  if (!bound) return <Deployment {...props} />
  if (error) return <p role="alert">{error} <button onClick={refresh}>Refresh environments</button></p>
  if (!environments) return <p>Checking environments…</p>
  const { placements, available = [] } = environments
  if (!placements.length && !available.length)
    return <p>No environments are available. Ask the operator to install a matching deployment profile.</p>
  return <>
    {placements.map(placement => <Deployment key={placement.id} {...props} placement={placement}
      unchanged={placements.filter(item => item.id !== placement.id).map(item => item.name)}/>)}
    {available.map(name => <Setup key={name} {...props} name={name} refresh={refresh}
      created={placement => setEnvironments(current => current && ({
        placements: [...current.placements, placement], available: current.available?.filter(item => item !== name),
      }))}/>)}
  </>
}

function Setup({ url, token, reference, name, created, refresh }: Props & {
  name: string; created: (placement: Placement) => void; refresh: () => void
}) {
  const [review, setReview] = useState<SetupReview>()
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  async function submit() {
    if (pending) return
    setPending(true)
    try {
      const result = await request<SetupReview | { placement: Placement; database: string }>(url, {
        method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({ action: review ? 'setup' : 'review-setup', reference, environment: name, approval: review?.approval }),
      })
      if ('placement' in result) created({ ...result.placement, selected: result.database })
      else setReview(result)
    } catch (e) {
      setReview(undefined)
      setError(e instanceof Error ? e.message : 'Refresh and review setup again.')
    } finally { setPending(false) }
  }
  return <section aria-label={name + ' setup'} className="grid min-w-0 gap-2 border-t border-line pt-3">
    <div className="flex flex-wrap justify-between gap-2"><h3 className="font-semibold">{name}</h3><span>Local Docker</span></div>
    {error ? <div role="alert">{error} <button onClick={refresh}>Refresh environments</button></div> : <>
      {review ? <div className="grid gap-1 rounded-lg border border-line p-3">
        <strong>{review.connection} → {review.database}</strong>
        <p>Shared by {review.consumers.join(' and ')}</p>
        <p>Packboat will create a private PostgreSQL server for {name}, generate credentials and prepare two empty databases. The second is for testing changes.</p>
        <p>Stopping the database container erases its data. You’ll review deployment separately.</p>
      </div> : <p>Set up an isolated PostgreSQL database for this release.</p>}
      <div className="flex flex-wrap gap-2">
        <button className="primary" disabled={pending} onClick={() => void submit()}>
          {pending ? (review ? 'Creating PostgreSQL…' : 'Checking…') : review ? 'Create PostgreSQL' : 'Review setup'}
        </button>
        {review && <button disabled={pending} onClick={() => setReview(undefined)}>Cancel</button>}
      </div>
    </>}
  </section>
}

function Deployment({ buildId, url, token, reference, titles, images, placement, unchanged = [] }: Props & { placement?: Placement; unchanged?: string[] }) {
  const statusUrl = placement ? url + '?placement=' + placement.id : url
  const [status, setStatus] = useState<Status>()
  const [database, setDatabase] = useState(placement?.selected ?? '')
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
    if (changing) setDatabase('')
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
          <strong>{placement?.name} · Build {buildId.slice(0, 8)}</strong>
          <p>{binding.connection} · {binding.name} → {status.binding.name}</p>
          <p>Moves {binding.consumers.join(' and ')} together. The release and image stay the same.</p>
          {unchanged.length > 0 && <p>Unchanged · {unchanged.join(', ')}</p>}
          <p>{status.restoring ? 'Restarts the retained deployment with its saved data.' : 'Starts with an empty database.'} No data is copied or merged.</p>
          <p>{placement?.name} will briefly stop. If startup fails, Packboat will try to restart the current deployment and check readiness.</p>
          <p>After a successful switch, you can review a return to {binding.name}.</p>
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
