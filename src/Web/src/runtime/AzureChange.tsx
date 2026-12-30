import { useState } from 'react'
import { callApi, HttpError } from '../api'
import { AzureProgress, headline } from './AzureProgress'
import { badge } from './ApplicationList'
import { azureStatus, type Application } from './azurePlaces'

export type Change = 'rollback' | 'remove'

export const text = (reason: unknown) => reason instanceof HttpError ? reason.message : 'Could not reach Packboat.'
export const changeAzure = <T,>(caller: { token: string; organization: string }, application: string, environment: string, what: 'check' | 'deploy' | Change, body: object) =>
  callApi<T>(`/applications/${application}/environments/${environment}/${what}`, { ...caller, method: 'POST', body })
export const names = (list: string[]) => list.join(', ').replace(/, ([^,]*)$/, ' and $1')
// A state can last for days, so the day is there when it isn't today.
export const time = (utc: string) => {
  const at = new Date(utc)
  return at.toDateString() === new Date().toDateString() ? at.toLocaleTimeString([], { timeStyle: 'short' }) : at.toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })
}
export const azureBadge = (row: Application) =>
  badge(azureStatus(row) + (row.busy && row.operation.action === 'Deploy' && row.operation.version ? ` v${row.operation.version.version}` : ''))

/** What a rollback brings back. Deploying a version again changes its settings and not its number. */
export const earlier = ({ current, previous }: Application) => previous?.version.version === current?.version.version ? 'the deployment before' : 'v' + previous?.version.version

/** How a running or failed change goes, or that nobody knows how the application does. */
export function ChangeState({ row }: { row: Application }) {
  const { operation, health } = row
  return <>
    {health?.state === 'Unknown' && <p>There is no recent check of this application. {health.checkedUtc ? `The last one was at ${time(health.checkedUtc)}. ` : ''}{row.address ? 'It may still work: open its address to see.' : 'It may still work.'}</p>}
    {/* After a success the services all serve, so only a running or failed change needs the details. */}
    {operation.status === 'Failed' && <strong>{headline(row).text}</strong>}
    {operation.status !== 'Succeeded' && <AzureProgress row={row}/>}
  </>
}

export function ChangeDetails({ row: { health, operation, current } }: { row: Application }) {
  return <details><summary>Details</summary>
    {health?.checkedUtc && <p>Checked every minute. Last check {time(health.checkedUtc)}.</p>}
    <p>{operation.actor} · {new Date(operation.requestedUtc).toLocaleString()} · Request ID <code>{operation.id}</code></p>
    {current?.services.map(service => <p key={service.name}>{service.name} · Container App <code>{service.app}</code></p>)}</details>
}

export function ConfirmChange({ row, action, pending, change, cancel }: {
  row: Application; action: Change; pending: boolean; change: (replace: boolean) => void; cancel: () => void
}) {
  const { current, previous, operation } = row
  const [replace, setReplace] = useState(false)
  const kept = [current?.services.some(service => service.folder) && 'files', current?.services.some(service => service.database) && 'databases'].filter(kind => typeof kind === 'string')
  return <div className="pa-detail">
    <p>{action === 'remove' ? 'Deletes the Container Apps of this application. ' + `The ${names([...kept, 'secrets'])} stay in Azure, so you can deploy it again.`
      : `Starts v${previous?.version.version} again with the settings, secrets, copies and size it had. ${kept.length ? `Its ${kept.join(' and ')} stay as they are now. ` : ''}Visitors switch over when it is healthy.`}</p>
    {!!operation.changed?.length && <label className="pa-check"><input type="checkbox" checked={replace} onChange={event => setReplace(event.target.checked)}/>
      Replace what somebody changed in Azure ({operation.changed.join(', ')})</label>}
    <div className="pa-actions">
      <button className="primary" autoFocus disabled={pending || !!operation.changed?.length && !replace} onClick={() => change(replace)}>
        {action === 'remove' ? 'Remove from Azure' : `Go back to ${earlier(row)}`}</button>
      <button className="secondary" disabled={pending} onClick={cancel}>Cancel</button></div>
  </div>
}
