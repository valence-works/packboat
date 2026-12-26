import { useEffect, useRef, useState, type FormEvent } from 'react'
import { HttpError, request, type Organization } from '../api'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import { azureStatus, unread } from './azurePlaces'
import { azureRoute, copiesText, sizeText, type VersionRef } from './definitions'
import './applications.css'
import './webServer.css'

type Version = VersionRef & { name: string }
type Release = { id: string; version: VersionRef; settings?: number; services: { name: string; app: string; public: boolean; folder?: string; database?: string }[] }
type State = 'Waiting' | 'Starting' | 'Healthy' | 'Serving' | 'Stopped' | 'Failed'
type Operation = {
  id: string; action: 'Deploy' | 'Rollback' | 'Remove'; version?: VersionRef; actor: string; requestedUtc: string; completedUtc?: string
  status: 'Running' | 'Succeeded' | 'Failed'; error?: string; services: { service: string; state: State; detail?: string }[]; changed?: string[]
}
type Health = {
  state: 'Ready' | 'Degraded' | 'Down' | 'Checking' | 'Unknown'; checkedUtc?: string
  services: { service: string; state: 'Ready' | 'Degraded' | 'Down'; reason?: string; sinceUtc: string }[]
}
type Application = {
  definitionId: string; environmentId: string; name: string; environment?: string; address?: string; busy: boolean
  release: string; current?: Release; previous?: Release; operation: Operation; health?: Health
}
export type Directory = { canManage: boolean; environments: { id: string; name: string; domain: string }[]; applications: Application[] }
type Review = {
  ticket: string; environment: string; name: string; version: number; from?: number; site?: string; sites: string[]; address?: string
  secrets: { service: string; name: string; saved: boolean }[]; values: { service: string; name: string; value: string; fromEnvironment: boolean }[]
  services: { name: string; image: string; public: boolean; copies: number; cpu: number; memory: number; folder?: string; database?: string; changes?: string[] }[]; stops: string[]; changed?: string[]
}
type Choice = { version: string; environment: string; site?: string; replace?: boolean }

const versionKey = (version: VersionRef) => version.id + '-' + version.version
const rowKey = (row: Application) => row.environmentId + '/' + row.definitionId
const secretKey = (secret: { service: string; name: string }) => secret.service + '/' + secret.name
const sum = (review: Review, part: 'cpu' | 'memory') => review.services.reduce((total, service) => total + service.copies * service[part], 0)
const failed = { Deploy: 'The deployment failed', Rollback: 'The rollback failed', Remove: 'The removal failed' } as const
const tones = { Waiting: 'neutral', Starting: 'neutral', Healthy: 'success', Serving: 'success', Stopped: 'neutral', Failed: 'error' } as const
// A state can last for days, so the day is there when it isn't today.
const time = (utc: string) => {
  const at = new Date(utc)
  return at.toDateString() === new Date().toDateString() ? at.toLocaleTimeString([], { timeStyle: 'short' }) : at.toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })
}
const text = (reason: unknown) => reason instanceof HttpError ? reason.message : 'Could not reach Packboat.'

/** Deploys saved versions to an Azure environment, and updates, rolls back or removes what runs there. */
export default function AzureApplications({ organization, token, route, navigate }: {
  organization: Organization; token: string; route?: string; navigate: (next: WorkspaceLocation) => void
}) {
  const root = `/api/orgs/${organization.id}/runtime`
  const url = root + '/azure-applications'
  const [data, setData] = useState<Directory>()
  const [versions, setVersions] = useState<Version[]>()
  const [readError, setReadError] = useState('')
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [pending, setPending] = useState(false)
  // A link from a saved version opens the form with that version.
  const [, linked, place = ''] = /^azure-(.+?)(?:-in-([a-f0-9-]{36}))?$/.exec(route ?? '') ?? []
  const [choice, setChoice] = useState<Choice | undefined>(linked ? { version: linked, environment: place } : undefined)
  const [review, setReview] = useState<Review>()
  const [confirm, setConfirm] = useState<{ row: string; action: 'rollback' | 'remove' }>()
  const focus = useRef<HTMLHeadingElement>(null)
  const location = (runtimeApplication?: string): WorkspaceLocation => ({ view: 'applications', organization: organization.id, runtimeApplication })

  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    async function read() {
      let wait = 15000
      try {
        // An answer that never comes would leave an old status on the page.
        const value = await request<Directory>(url, { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(10000)]) })
        if (abort.signal.aborted) return
        setData(value)
        setReadError('')
        if (value.applications.some(row => row.busy)) wait = 2000
        else if (value.applications.some(row => row.health?.state === 'Checking')) wait = 5000
      } catch (reason) {
        if (abort.signal.aborted) return
        // A rollout continues on the server, so keep following it through a short interruption.
        setReadError(text(reason))
        wait = 5000
      }
      timer = setTimeout(() => void read(), wait)
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, refresh])
  // Only people who may deploy can read the saved versions.
  const canManage = data?.canManage
  useEffect(() => {
    if (!canManage) return
    const abort = new AbortController()
    request<Version[]>(root + '/applications/definitions', { signal: abort.signal }).then(setVersions)
      .catch(reason => { if (!abort.signal.aborted) setError(text(reason)) })
    return () => abort.abort()
  }, [root, canManage])
  const step = review ? 'review' : choice ? 'choose' : 'list'
  const shown = useRef(step)
  useEffect(() => {
    if (shown.current !== step) focus.current?.focus()
    shown.current = step
  }, [step])

  async function send<T>(path: string, body: object, done: (result: T) => void) {
    setPending(true)
    setError('')
    try { done(await request<T>(url + path, { method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: JSON.stringify(body) })) }
    catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  function close() {
    setChoice(undefined)
    setReview(undefined)
    setConfirm(undefined)
    setError('')
    setRefresh(count => count + 1)
    if (linked) navigate(location(azureRoute()))
  }
  function check(next: Choice) {
    const version = versions?.find(row => versionKey(row) === next.version)
    if (!version) return
    setChoice(next)
    void send<Review>('/review', { version: { id: version.id, version: version.version }, environmentId: next.environment || data!.environments[0].id,
      site: next.site || undefined, private: next.site === '', replace: next.replace }, setReview)
  }
  // Somebody who already chose the place continues with the review.
  const started = useRef(false)
  useEffect(() => {
    if (started.current || !choice || !place || !versions || !data) return
    started.current = true
    if (data.environments.some(row => row.id === place)) return check(choice)
    setChoice({ ...choice, environment: '' })
    setError('That environment is no longer available. Choose another one.')
  }, [data, versions])
  function deploy(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const secrets = review!.secrets.map(({ service, name }) => ({ service, name, value: String(form.get(service + '/' + name) ?? '') })).filter(secret => secret.value)
    void send('', { ticket: review!.ticket, secrets }, close)
  }
  const change = (row: Application, action: 'rollback' | 'remove', replace: boolean) =>
    void send(`/${row.environmentId}/${row.definitionId}/${action}`, { release: row.release, replace }, close)

  return <section className="pb-applications ws-page">
    <div><WorkspaceLink route={location()} navigate={navigate} className="pc-text">← Applications</WorkspaceLink></div>
    <header className="pa-row">
      <h1>Applications in Azure</h1>
      {data?.canManage && !!data.environments.length && !choice && <button className="primary" onClick={() => { setError(''); setConfirm(undefined); setChoice({ version: '', environment: '' }) }}>Deploy a version</button>}
    </header>
    {[error, readError].filter(Boolean).map(message => <p className="notice" role="alert" key={message}>{message}</p>)}
    {!data || data.canManage && !versions ? !readError && !error && <p role="status">Loading applications…</p>
      : !data.environments.length && !data.applications.length ? <EmptyState title="No environment in Azure yet" icon="environment"
        action={<WorkspaceLink className="secondary" route={{ view: 'environments', organization: organization.id }} navigate={navigate}>Open Environments</WorkspaceLink>}>
        A workspace owner creates one first. Applications run inside an environment.</EmptyState>
      : review && choice ? <form className="pa-form" onSubmit={deploy}>
        <Panel className="pa-detail">
          <h2 tabIndex={-1} ref={focus}>{review.name} · v{review.version} in {review.environment}</h2>
          <p>{review.from ? `This replaces v${review.from}. All services start next to the old ones, and visitors switch over only when every new one is healthy.`
            : 'All services must be healthy before the address opens.'} Azure charges for {sum(review, 'cpu')} {sum(review, 'cpu') === 1 ? 'core' : 'cores'} and {sum(review, 'memory')} GB of memory, all the time.</p>
          {!!review.sites.length && <label>Public address<select className="field" value={review.site ?? ''} disabled={pending}
            onChange={event => check({ ...choice, site: event.target.value })}>
            {review.sites.map(name => <option key={name} value={name}>{name}</option>)}
            <option value="">None, only reachable inside this environment</option>
          </select></label>}
          {review.address && <p>{review.address}</p>}
          <ul className="ws-services">{review.services.map(service => <li key={service.name} className="pa-row">
            <div><strong>{service.name}</strong> <small>{service.image.split('@')[0]}</small>
              <p>{copiesText(service.copies)} · {sizeText(service)}{service.copies > 1 && ' each'}</p>
              {service.folder && <p>Keeps the files in <code>{service.folder}</code> in Azure</p>}
              {service.database && <p>Uses its own PostgreSQL database <code>{service.database}</code></p>}</div>
            <StatusBadge tone={service.changes?.length ? 'warning' : 'neutral'}>{!service.changes ? 'New' : service.changes.length ? 'Changes: ' + service.changes.join(', ') : 'No change'}</StatusBadge>
          </li>)}
          {review.stops.map(name => <li key={name} className="pa-row"><strong>{name}</strong><StatusBadge tone="warning">Stops</StatusBadge></li>)}</ul>
          {review.from && review.services.some(service => service.folder) && <p>Packboat makes a snapshot of the files first. A rollback doesn’t bring old files back. You can restore a snapshot in Azure.</p>}
          {review.from && review.services.some(service => service.database) && <p>A new version may change the tables of its database. A rollback doesn’t undo that. Azure keeps backups of the PostgreSQL server for 7 days.</p>}
          {review.values.some(value => value.fromEnvironment) && <details><summary>Values for {review.environment}</summary>
            {review.values.filter(value => value.fromEnvironment).map(value => <p key={secretKey(value)}>{value.service} · <code>{value.name}={value.value}</code></p>)}</details>}
        </Panel>
        {!!review.secrets.length && <Panel className="pa-detail" title="Secrets">
          <p>Packboat writes a value to the Key Vault of {review.environment} and doesn’t keep it.</p>
          <div className="ws-fields">{review.secrets.map(secret => <label key={secretKey(secret)}>{secret.service} · {secret.name}
            <input className="field" type="password" name={secretKey(secret)} required={!secret.saved} maxLength={8192} autoComplete="new-password"
              placeholder={secret.saved ? 'Keep the saved value' : ''}/></label>)}</div>
        </Panel>}
        {!!review.changed?.length && <div className="notice">
          <p>Somebody changed {review.changed.join(', ')} in Azure outside Packboat. Check what they changed before you replace it.</p>
          <label className="pa-check"><input type="checkbox" checked={!!choice.replace} disabled={pending}
            onChange={event => check({ ...choice, replace: event.target.checked })}/>Replace those changes</label>
        </div>}
        <div className="pa-actions">
          <button className="primary" disabled={pending || !!review.changed?.length && !choice.replace}>Deploy</button>
          <button type="button" className="secondary" disabled={pending} onClick={() => { setReview(undefined); setError('') }}>Back</button>
        </div>
      </form>
      : choice && versions ? <form className="pa-form" onSubmit={event => { event.preventDefault(); check(choice) }}>
        <Panel className="pa-detail">
          <h2 tabIndex={-1} ref={focus}>Deploy a version</h2>
          <div className="ws-fields">
            <label>Saved version<select className="field" required value={versions.some(row => versionKey(row) === choice.version) ? choice.version : ''}
              onChange={event => setChoice({ ...choice, version: event.target.value, site: undefined, replace: false })}>
              <option value="">Choose a version</option>
              {versions.map(row => <option key={versionKey(row)} value={versionKey(row)}>{row.name} · v{row.version}</option>)}
            </select></label>
            <label>Environment<select className="field" value={choice.environment} onChange={event => setChoice({ ...choice, environment: event.target.value, site: undefined, replace: false })}>
              {data.environments.map(row => <option key={row.id} value={row.id}>{row.name}</option>)}
            </select></label>
          </div>
          {!versions.length && <p>No saved versions yet. <WorkspaceLink route={location('compose')} navigate={navigate} className="pc-text">Compose application</WorkspaceLink></p>}
          <div className="pa-actions"><button className="primary" disabled={pending || !choice.version || !data.environments.length}>{pending ? 'Checking…' : 'Review'}</button>
            <button type="button" className="secondary" disabled={pending} onClick={close}>Cancel</button></div>
        </Panel>
      </form>
      : <>
        <h2 tabIndex={-1} ref={focus} className="sr-only">Deployed applications</h2>
        {!data.applications.length && <EmptyState title="Nothing deployed yet" icon="deployment">Deploy a saved version to give it an address in Azure.</EmptyState>}
        {(readError ? data.applications.map(unread) : data.applications).map(row => <Deployed key={rowKey(row)} row={row} canManage={data.canManage} pending={pending}
          update={() => { setError(''); setChoice({ version: row.current ? versionKey(row.current.version) : row.operation.version ? versionKey(row.operation.version) : '', environment: row.environmentId }) }}
          confirm={confirm?.row === rowKey(row) ? confirm.action : undefined} ask={action => { setError(''); setConfirm(action && { row: rowKey(row), action }) }}
          change={(action, replace) => change(row, action, replace)}/>)}
      </>}
  </section>
}

function Deployed({ row, canManage, pending, update, confirm, ask, change }: {
  row: Application; canManage: boolean; pending: boolean; update: () => void; confirm?: 'rollback' | 'remove'
  ask: (action?: 'rollback' | 'remove') => void; change: (action: 'rollback' | 'remove', replace: boolean) => void
}) {
  const [replace, setReplace] = useState(false)
  const { operation, current, previous } = row
  const kept = [current?.services.some(service => service.folder) && 'files', current?.services.some(service => service.database) && 'databases'].filter(Boolean)
  // After a success the services all serve, so only a running or failed change needs the details.
  const details = operation.status !== 'Succeeded' && operation.services.length > 0
  const trouble = row.health?.services.filter(service => service.state !== 'Ready') ?? []
  return <Panel className="pa-detail">
    <article className="pa-detail" aria-label={`${row.name} in ${row.environment ?? 'a removed environment'}`}>
      <div className="pa-row">
        <h3><EntityIcon kind="deployment" size={32}/> {row.name}{current && ` · v${current.version.version}`} <small>in {row.environment ?? 'a removed environment'}</small></h3>
        <span role="status">{badge(azureStatus(row) + (row.busy && operation.action === 'Deploy' && operation.version ? ` v${operation.version.version}` : ''))}</span>
      </div>
      {row.address && <div><a className="pc-text" target="_blank" rel="noreferrer" href={row.address}>{row.address} ↗</a></div>}
      {!!trouble.length && <ul className="ws-services" aria-label="Services with a problem">{trouble.map(service => <li key={service.service} className="pa-row">
        <div><strong>{service.service}</strong> <small>{service.reason} Since {time(service.sinceUtc)}.</small></div>{badge(service.state)}</li>)}</ul>}
      {row.health?.state === 'Unknown' && <p>There is no recent check of this application. {row.health.checkedUtc ? `The last one was at ${time(row.health.checkedUtc)}. ` : ''}{row.address ? 'It may still work: open its address to see.' : 'It may still work.'}</p>}
      {operation.status === 'Failed' && <p className="notice">{failed[operation.action]}. {operation.error}</p>}
      {row.busy && <p>This usually takes a few minutes. You can leave this page.</p>}
      {details && <ul className="ws-services" aria-label="Services">{operation.services.map(service => <li key={service.service} className="pa-row">
        <div><strong>{service.service}</strong>{service.detail && <> <small>{service.detail}</small></>}</div>
        <StatusBadge tone={tones[service.state]}>{service.state}</StatusBadge></li>)}</ul>}
      <details><summary>Details</summary>
        {row.health?.checkedUtc && <p>Checked every minute. Last check {time(row.health.checkedUtc)}.</p>}
        <p>{operation.actor} · {new Date(operation.requestedUtc).toLocaleString()} · Request ID <code>{operation.id}</code></p>
        {(current?.services ?? []).map(service => <p key={service.name}>{service.name} · Container App <code>{service.app}</code></p>)}</details>
      {canManage && !row.busy && row.environment && (confirm ? <div className="pa-detail">
        <p>{confirm === 'remove' ? 'Deletes the Container Apps of this application. ' + `The ${[...kept, 'secrets'].join(', ').replace(/, ([^,]*)$/, ' and $1')} stay in Azure, so you can deploy it again.`
          : `Starts v${previous?.version.version} again with the settings, secrets, copies and size it had. ${kept.length ? `Its ${kept.join(' and ')} stay as they are now. ` : ''}Visitors switch over when it is healthy.`}</p>
        {!!operation.changed?.length && <label className="pa-check"><input type="checkbox" checked={replace} onChange={event => setReplace(event.target.checked)}/>
          Replace what somebody changed in Azure ({operation.changed.join(', ')})</label>}
        <div className="pa-actions">
          <button className="primary" autoFocus disabled={pending || !!operation.changed?.length && !replace} onClick={() => change(confirm, replace)}>
            {confirm === 'remove' ? 'Remove from Azure' : `Go back to v${previous?.version.version}`}</button>
          <button className="secondary" disabled={pending} onClick={() => ask()}>Cancel</button></div>
      </div> : <div className="pa-actions">
        <button className="secondary" disabled={pending} onClick={update}>{current ? 'Update' : 'Deploy again'}</button>
        {previous && <button className="secondary" disabled={pending} onClick={() => ask('rollback')}>Roll back</button>}
        <button className="secondary" disabled={pending} onClick={() => ask('remove')}>Remove</button>
      </div>)}
    </article>
  </Panel>
}
