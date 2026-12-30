import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { HttpError, request } from '../api'
import { StatusBadge } from '../design/Primitives'
import { changeAzure, text } from './AzureChange'
import type { Directory } from './azurePlaces'
import { copiesText, sizeText, type VersionRef } from './definitions'

// What a check through the public API says, for what somebody chose.
export type AzureCheck = {
  plan: string; version: number; currentVersion?: number; publicService?: string; publicServices: string[]; address?: string
  secrets: { service: string; name: string; saved: boolean; about?: string | null }[]; settings: { service: string; name: string; value: string | null; fromEnvironment: boolean; publicAddress: boolean }[]
  services: { name: string; image: string; new: boolean; changes: string[]; copies: number; cpu: number; memory: number; folder?: string; database?: string }[]
  stops: string[]; changedOutside: string[]
}
export type AzurePlace = Directory['environments'][number]
type Choice = { site?: string; replace?: boolean }

const key = (secret: { service: string; name: string }) => secret.service + '/' + secret.name
const sum = (review: AzureCheck, part: 'cpu' | 'memory') => review.services.reduce((total, service) => total + service.copies * service[part], 0)

/** Shows what a saved version changes in an Azure environment, and deploys it there. Give it a key, so another version or place starts over. */
export function AzureReview({ root, organization, token, version, place, environments, secrets, type, seen, setBusy, deployed, refused, settled, cancel }: {
  root: string; organization: string; token: string; version: VersionRef; place: AzurePlace
  /** The address of the page where an owner adds a database server. */
  environments: string
  /** Typed values stay in the editor, so looking at the design doesn't lose them. */
  secrets: Record<string, string>; type: (secret: string, value: string) => void
  seen: (review?: AzureCheck) => void; setBusy: (busy: boolean) => void
  deployed: (change: { id: string; requestedAt: string }) => void
  /** Somebody went back to the design before this answer came. */
  refused: (reason: string) => void
  /** A check has an answer, so the button that asked for it may be gone. */
  settled: () => void; cancel: ReactNode
}) {
  const [name, setName] = useState('')
  const [choice, setChoice] = useState<Choice>({})
  const [review, setReview] = useState<AzureCheck>()
  // The choice that this review answers. After a check that failed, it isn't the one on the screen.
  const [answered, setAnswered] = useState<Choice>()
  const [error, setError] = useState('')
  // Adding a server takes minutes and happens elsewhere, so the design and the typed values stay here in the meantime.
  const [needsServer, setNeedsServer] = useState(false)
  // Another answer to a question replaces the check that is still running.
  const [checking, setChecking] = useState(true)
  const latest = useRef(0)
  const caller = { token, organization }
  const asked = (choice: Choice) => ({ version: version.version, publicService: choice.site || undefined, private: choice.site === '', replace: !!choice.replace })

  async function check(next: Choice, application = name) {
    const asking = ++latest.current
    const current = () => asking === latest.current
    setChoice(next)
    setChecking(true)
    setNeedsServer(false)
    setError('')
    try {
      // The public API calls an application by its short name.
      if (!application) {
        const rows = await request<(VersionRef & { shortName: string })[]>(root + '/applications/definitions')
        application = rows.find(row => row.id === version.id)?.shortName ?? ''
        if (!current()) return
        setName(application)
      }
      const answer = await changeAzure<AzureCheck>(caller, application, place.shortName, 'check', asked(next))
      if (!current()) return
      setReview(answer)
      setAnswered(next)
      seen(answer)
    } catch (reason) {
      if (!current()) return
      setError(text(reason))
      setNeedsServer(reason instanceof HttpError && reason.code === 'no-database-server')
    }
    finally { if (current()) setChecking(false) }
  }
  useEffect(() => {
    void check({})
    return () => { latest.current++; seen(undefined) }
  }, [])
  useEffect(() => { if (!checking) settled() }, [checking])
  async function deploy(event: FormEvent) {
    event.preventDefault()
    const values: Record<string, Record<string, string>> = {}
    for (const secret of review!.secrets) {
      const value = secrets[key(secret)]
      if (value) (values[secret.service] ??= {})[secret.name] = value
    }
    const asking = latest.current
    setBusy(true)
    setError('')
    try {
      // Only what somebody just saw.
      deployed(await changeAzure<{ id: string; requestedAt: string }>(caller, name, place.shortName, 'deploy', { ...asked(choice), secrets: values, basedOn: review!.plan }))
    } catch (reason) { if (asking === latest.current) setError(text(reason)); else refused(text(reason)) }
    finally { setBusy(false) }
  }

  const failed = error && <p className="notice" role="alert">{error} {needsServer && <a className="pc-text" href={environments} target="_blank" rel="noreferrer">Open Environments ↗</a>} <button type="button" className="pc-text" disabled={checking} onClick={() => void check(choice)}>Check again</button></p>
  if (!review) return <>{failed || <p role="status">Checking what changes in {place.name}…</p>}<div className="pc-foot pa-actions">{cancel}</div></>
  const supplied = review.settings.filter(value => value.fromEnvironment)
  return <form className="pc-fields" onSubmit={event => void deploy(event)}>
    {failed}
    <section className="pc-fields">
      <h3>What changes</h3>
      <ul className="pa-services">{review.services.map(service => <li key={service.name} data-service={service.name}>
        <div className="pa-row"><strong>{service.name}</strong>
          <StatusBadge tone={service.changes.length ? 'warning' : 'neutral'}>{service.new ? 'New' : service.changes.length ? 'Changes: ' + service.changes.join(', ') : 'No change'}</StatusBadge></div>
        <small>{copiesText(service.copies)} · {sizeText(service)}{service.copies > 1 && ' each'}</small>
        {service.folder && <p>Keeps the files in <code>{service.folder}</code> in Azure</p>}
        {service.database && <p>Uses its own PostgreSQL database <code>{service.database}</code></p>}
      </li>)}
      {review.stops.map(name => <li key={name} className="pa-row"><strong>{name}</strong><StatusBadge tone="warning">Stops</StatusBadge></li>)}</ul>
      <p>{review.currentVersion ? `Version ${review.currentVersion} keeps serving until every new service is healthy.`
        : 'All services must be healthy before the address opens.'} Azure charges for {sum(review, 'cpu')} {sum(review, 'cpu') === 1 ? 'core' : 'cores'} and {sum(review, 'memory')} GB of memory, all the time.</p>
      {review.currentVersion && review.services.some(service => service.folder) && <p>Packboat makes a snapshot of the files first. A rollback doesn’t bring old files back. You can restore a snapshot in Azure.</p>}
      {review.currentVersion && review.services.some(service => service.database) && <p>A new version may change the tables of its database. A rollback doesn’t undo that. Azure keeps backups of the PostgreSQL server for 7 days.</p>}
    </section>
    {(!!review.publicServices.length || review.address) && <section className="pc-fields">
      {!!review.publicServices.length && <label>Public address<select className="field" value={choice.site ?? review.publicService ?? ''}
        onChange={event => void check({ ...choice, site: event.target.value })}>
        {review.publicServices.map(name => <option key={name} value={name}>{name}</option>)}
        <option value="">None, only reachable inside {place.name}</option>
      </select></label>}
      {review.address && <small>{review.address}</small>}
      {review.settings.filter(value => value.publicAddress).map(value => <p key={key(value)}><code>{value.name}</code> gets this address.</p>)}
    </section>}
    {!!supplied.length && <details><summary>Values for {place.name}</summary>
      {supplied.map(value => <p key={key(value)}>{value.service} · <code>{value.name}{value.value === null ? '' : '=' + value.value}</code></p>)}</details>}
    {!!review.secrets.length && <section className="pc-fields">
      <h3>Secrets</h3>
      <small>Packboat writes a value to the Key Vault of {place.name} and doesn’t keep it.</small>
      {review.secrets.map(secret => <label key={key(secret)} data-service={secret.service}>{secret.service} · {secret.name}{secret.about && <small>{secret.about}</small>}
        <input className="field" type="password" value={secrets[key(secret)] ?? ''} onChange={event => type(key(secret), event.target.value)} required={!secret.saved} maxLength={8192} autoComplete="new-password"
          placeholder={secret.saved ? 'Keep the saved value' : ''}/></label>)}
    </section>}
    {!!review.changedOutside.length && <div className="notice">
      <p>Somebody changed {review.changedOutside.join(', ')} in Azure outside Packboat. Check what they changed before you replace it.</p>
      <label className="pa-check"><input type="checkbox" checked={!!choice.replace}
        onChange={event => void check({ ...choice, replace: event.target.checked })}/>Replace those changes</label>
    </div>}
    <div className="pc-foot pa-actions">
      <button className="primary" disabled={checking || answered !== choice || !!review.changedOutside.length && !choice.replace}>Deploy to {place.name}</button>
      {cancel}
    </div>
  </form>
}
