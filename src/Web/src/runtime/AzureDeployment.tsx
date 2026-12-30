import { useEffect, useRef, useState, type FormEvent } from 'react'
import { request, type Organization } from '../api'
import { EmptyState, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { changeAzure, text } from './AzureChange'
import { useAzure, type Directory } from './azurePlaces'
import { azureTarget, copiesText, operateRoute, sizeText, type VersionRef } from './definitions'
import './applications.css'
import './webServer.css'

type Version = VersionRef & { name: string; shortName: string }
// What a check through the public API says, for what somebody chose.
type Review = {
  plan: string; version: number; currentVersion?: number; publicService?: string; publicServices: string[]; address?: string
  secrets: { service: string; name: string; saved: boolean; about?: string | null }[]; settings: { service: string; name: string; value: string | null; fromEnvironment: boolean; publicAddress: boolean }[]
  services: { name: string; image: string; new: boolean; changes: string[]; copies: number; cpu: number; memory: number; folder?: string; database?: string }[]
  stops: string[]; changedOutside: string[]; place: AzurePlace; asked: { version: number; publicService?: string; private: boolean; replace: boolean }
}
type AzurePlace = Directory['environments'][number]
type Choice = { version: string; environment: string; site?: string; replace?: boolean }

const versionKey = (version: VersionRef) => version.id + '-' + version.version
const secretKey = (secret: { service: string; name: string }) => secret.service + '/' + secret.name
const sum = (review: Review, part: 'cpu' | 'memory') => review.services.reduce((total, service) => total + service.copies * service[part], 0)

/** Reviews a saved version for an Azure environment and deploys it there. */
export default function AzureDeployment({ organization, token, route, navigate }: {
  organization: Organization; token: string; route: string; navigate: (next: WorkspaceLocation) => void
}) {
  const root = `/api/orgs/${organization.id}/runtime`
  const { environments, loading, failed, canManage } = useAzure(root, true, 0)
  const [versions, setVersions] = useState<Version[]>()
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const [, linked, place = ''] = azureTarget(route)!
  const [choice, setChoice] = useState<Choice>({ version: linked, environment: place })
  const [review, setReview] = useState<Review>()
  const focus = useRef<HTMLHeadingElement>(null)
  const location = (runtimeApplication?: string): WorkspaceLocation => ({ view: 'applications', organization: organization.id, runtimeApplication })

  // Only people who may deploy can read the saved versions.
  useEffect(() => {
    if (!canManage) return
    const abort = new AbortController()
    request<Version[]>(root + '/applications/definitions', { signal: abort.signal }).then(setVersions)
      .catch(reason => { if (!abort.signal.aborted) setError(text(reason)) })
    return () => abort.abort()
  }, [root, canManage])
  const shown = useRef(!!review)
  useEffect(() => {
    if (shown.current !== !!review) focus.current?.focus()
    shown.current = !!review
  }, [review])

  const chosen = (from: Choice) => ({ version: versions?.find(row => versionKey(row) === from.version), place: environments.find(row => row.id === from.environment) ?? environments[0] })
  const { version } = chosen(choice)
  async function send<T>(version: Version, place: AzurePlace, what: 'check' | 'deploy', body: object, done: (result: T) => void) {
    setPending(true)
    setError('')
    try { done(await changeAzure<T>({ token, organization: organization.slug }, version.shortName, place.shortName, what, body)) }
    catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  function check(next: Choice) {
    const { version, place } = chosen(next)
    if (!version) return
    if (review && place.id !== review.place.id) { setReview(undefined); return setError('That environment is no longer available. Choose another one.') }
    next = { ...next, environment: place.id }
    setChoice(next)
    const asked = { version: version.version, publicService: next.site || undefined, private: next.site === '', replace: !!next.replace }
    void send<Review>(version, place, 'check', asked, answer => setReview({ ...answer, place, asked }))
  }
  // Somebody who already chose the place continues with the review.
  const started = useRef(false)
  useEffect(() => {
    if (started.current || !place || !versions || loading) return
    started.current = true
    if (environments.some(row => row.id === place)) return check(choice)
    setChoice({ ...choice, environment: '' })
    setError('That environment is no longer available. Choose another one.')
  }, [environments, versions])
  function deploy(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const secrets: Record<string, Record<string, string>> = {}
    for (const secret of review!.secrets) {
      const value = String(form.get(secretKey(secret)) ?? '')
      if (value) (secrets[secret.service] ??= {})[secret.name] = value
    }
    // Only what somebody just saw, in the place where they saw it. The list of environments can change in the meantime.
    const { place, asked, plan } = review!
    void send(version!, place, 'deploy', { ...asked, secrets, basedOn: plan }, () => navigate(location(operateRoute(version!.id, place.id))))
  }

  return <section className="pb-applications ws-page">
    <div><WorkspaceLink route={location()} navigate={navigate} className="pc-text">← Applications</WorkspaceLink></div>
    <h1>Deploy to Azure</h1>
    {[error, failed && 'Azure could not be checked. Trying again.'].filter(Boolean).map(message => <p className="notice" role="alert" key={message as string}>{message}</p>)}
    {loading || canManage && !versions ? !failed && !error && <p role="status">Loading versions…</p>
      : canManage === false ? <EmptyState title="Deployment access required">Ask a workspace owner to deploy an application.</EmptyState>
      : !environments.length ? !failed && <EmptyState title="No environment in Azure yet" icon="environment"
        action={<WorkspaceLink className="secondary" route={{ view: 'environments', organization: organization.id }} navigate={navigate}>Open Environments</WorkspaceLink>}>
        A workspace owner creates one first. Applications run inside an environment.</EmptyState>
      : review ? <form className="pa-form" onSubmit={deploy}>
        <Panel className="pa-detail">
          <h2 tabIndex={-1} ref={focus}>{version!.name} · v{review.version} in {review.place.name}</h2>
          <p>{review.currentVersion ? `This replaces v${review.currentVersion}. All services start next to the old ones, and visitors switch over only when every new one is healthy.`
            : 'All services must be healthy before the address opens.'} Azure charges for {sum(review, 'cpu')} {sum(review, 'cpu') === 1 ? 'core' : 'cores'} and {sum(review, 'memory')} GB of memory, all the time.</p>
          {!!review.publicServices.length && <label>Public address<select className="field" value={review.publicService ?? ''} disabled={pending}
            onChange={event => check({ ...choice, site: event.target.value })}>
            {review.publicServices.map(name => <option key={name} value={name}>{name}</option>)}
            <option value="">None, only reachable inside this environment</option>
          </select></label>}
          {review.address && <p>{review.address}</p>}
          {review.settings.filter(value => value.publicAddress).map(value => <p key={secretKey(value)}><code>{value.name}</code> gets this address.</p>)}
          <ul className="pa-services">{review.services.map(service => <li key={service.name} className="pa-row">
            <div><strong>{service.name}</strong> <small>{service.image.split('@')[0]}</small>
              <p>{copiesText(service.copies)} · {sizeText(service)}{service.copies > 1 && ' each'}</p>
              {service.folder && <p>Keeps the files in <code>{service.folder}</code> in Azure</p>}
              {service.database && <p>Uses its own PostgreSQL database <code>{service.database}</code></p>}</div>
            <StatusBadge tone={service.changes.length ? 'warning' : 'neutral'}>{service.new ? 'New' : service.changes.length ? 'Changes: ' + service.changes.join(', ') : 'No change'}</StatusBadge>
          </li>)}
          {review.stops.map(name => <li key={name} className="pa-row"><strong>{name}</strong><StatusBadge tone="warning">Stops</StatusBadge></li>)}</ul>
          {review.currentVersion && review.services.some(service => service.folder) && <p>Packboat makes a snapshot of the files first. A rollback doesn’t bring old files back. You can restore a snapshot in Azure.</p>}
          {review.currentVersion && review.services.some(service => service.database) && <p>A new version may change the tables of its database. A rollback doesn’t undo that. Azure keeps backups of the PostgreSQL server for 7 days.</p>}
          {review.settings.some(value => value.fromEnvironment) && <details><summary>Values for {review.place.name}</summary>
            {review.settings.filter(value => value.fromEnvironment).map(value => <p key={secretKey(value)}>{value.service} · <code>{value.name}{value.value === null ? '' : '=' + value.value}</code></p>)}</details>}
        </Panel>
        {!!review.secrets.length && <Panel className="pa-detail" title="Secrets">
          <p>Packboat writes a value to the Key Vault of {review.place.name} and doesn’t keep it.</p>
          <div className="ws-fields">{review.secrets.map(secret => <label key={secretKey(secret)}>{secret.service} · {secret.name}{secret.about && <small>{secret.about}</small>}
            <input className="field" type="password" name={secretKey(secret)} required={!secret.saved} maxLength={8192} autoComplete="new-password"
              placeholder={secret.saved ? 'Keep the saved value' : ''}/></label>)}</div>
        </Panel>}
        {!!review.changedOutside.length && <div className="notice">
          <p>Somebody changed {review.changedOutside.join(', ')} in Azure outside Packboat. Check what they changed before you replace it.</p>
          <label className="pa-check"><input type="checkbox" checked={!!choice.replace} disabled={pending}
            onChange={event => check({ ...choice, replace: event.target.checked })}/>Replace those changes</label>
        </div>}
        <div className="pa-actions">
          <button className="primary" disabled={pending || !!review.changedOutside.length && !choice.replace}>Deploy</button>
          <button type="button" className="secondary" disabled={pending} onClick={() => { setReview(undefined); setError('') }}>Back</button>
        </div>
      </form>
      : <form className="pa-form" onSubmit={event => { event.preventDefault(); check(choice) }}>
        <Panel className="pa-detail">
          <h2 tabIndex={-1} ref={focus}>Deploy a version</h2>
          <div className="ws-fields">
            <label>Saved version<select className="field" required disabled={pending} value={versions!.some(row => versionKey(row) === choice.version) ? choice.version : ''}
              onChange={event => setChoice({ ...choice, version: event.target.value, site: undefined, replace: false })}>
              <option value="">Choose a version</option>
              {versions!.map(row => <option key={versionKey(row)} value={versionKey(row)}>{row.name} · v{row.version}</option>)}
            </select></label>
            <label>Environment<select className="field" disabled={pending} value={choice.environment} onChange={event => setChoice({ ...choice, environment: event.target.value, site: undefined, replace: false })}>
              {environments.map(row => <option key={row.id} value={row.id}>{row.name}</option>)}
            </select></label>
          </div>
          <div className="pa-actions"><button className="primary" disabled={pending || !choice.version}>{pending ? 'Checking…' : 'Review'}</button>
            <WorkspaceLink className="secondary" route={location('version-' + linked)} navigate={next => { document.getElementById('workspace-main')?.focus({ preventScroll: true }); navigate(next) }}>Cancel</WorkspaceLink></div>
        </Panel>
      </form>}
  </section>
}
