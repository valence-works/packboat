import { useEffect, useState, type FormEvent } from 'react'
import { callApi, request, type Organization } from '../api'

type Connection = { id: string; shortName: string; name: string; provider: string; account: string; group: string; region: string; app?: string }
type RegistryOperation = {
  id: string; shortName?: string; actor: string; connectionId: string; target: string; status: string; scopeChanged?: boolean; error?: string;
  input: { name: string; registryName: string }; description?: string; host?: string; preview?: { changes: Record<string, number> }
}
type RegistryState = { connections: Connection[]; operations: RegistryOperation[] }

const statusLabels: Record<string, string> = {
  PreviewQueued: 'Generating Pulumi preview…', ReadyToApply: 'Awaiting approval', ApplyQueued: 'Creating registry…',
  Succeeded: 'Ready to use', Failed: 'Failed', Discarded: 'Discarded',
}

export function RegistryProvisioning({ organization, token, onRegistryCreated, facilityId, showUnavailable }: {
  organization: Organization; token: string; onRegistryCreated: () => void; facilityId?: string; showUnavailable?: boolean
}) {
  const url = `/api/orgs/${organization.id}/workspace/registry-provisioning`
  const historyUrl = facilityId ? url + '?resource=' + encodeURIComponent(facilityId) : url
  const [state, setState] = useState<RegistryState>()
  const [connectionName, setConnectionName] = useState('')
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const [refresh, setRefresh] = useState(0)

  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let previous: RegistryOperation[] | undefined
    async function read() {
      try {
        const value = await request<RegistryState>(historyUrl, { signal: abort.signal })
        if (abort.signal.aborted) return
        if (value.operations.some(job => job.status === 'Succeeded' && previous?.find(old => old.id === job.id)?.status !== 'Succeeded'))
          onRegistryCreated()
        previous = value.operations
        setError('')
        setState(value)
        if (value.operations.some(job => job.status === 'PreviewQueued' || job.status === 'ApplyQueued')) timer = setTimeout(() => void read(), 2000)
      } catch (reason) {
        if (!abort.signal.aborted) setError(reason instanceof Error ? reason.message : 'Registry provisioning is unavailable.')
      }
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [historyUrl, refresh, onRegistryCreated])

  async function submit(path: string, body?: object) {
    setError('')
    setPending(true)
    try {
      await callApi(path, { token, organization: organization.slug, method: 'POST', body })
      setRefresh(count => count + 1)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
    finally { setPending(false) }
  }

  function preview(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const azureName = fields.get('registryName')
    // Trying again after a failure keeps the short name.
    const failed = state?.operations.find(job => job.status === 'Failed' && job.input.registryName === azureName && job.connectionId === connection?.id)
    void submit('/azure-registries', { name: failed?.shortName ?? null, title: fields.get('name'), azureName, connection: fields.get('connection') })
  }

  const connection = state?.connections.find(item => item.shortName === connectionName) ?? state?.connections[0]
  if (!connection && !state?.operations.length && !error) {
    if (!facilityId && !showUnavailable) return null
    const message = facilityId ? 'No provider operation is recorded for this registry.' : 'No cloud connection is configured for this organization.'
    return <p className="text-sm text-muted" role="status">{state ? message : 'Loading provider history…'}</p>
  }

  const jobs = (state?.operations ?? []).filter(job => !facilityId || job.id === facilityId)
  return <section className="panel grid min-w-0 gap-4" aria-labelledby="create-registry">
    <h2 id="create-registry">{facilityId ? 'Provider history' : 'Create a container registry'}</h2>
    {connection && !facilityId && <form className="grid gap-3" onSubmit={preview}>
      <label className="grid gap-1">Cloud connection<select name="connection" value={connection.shortName} onChange={event => setConnectionName(event.target.value)}>
        {state?.connections.map(item => <option value={item.shortName} key={item.id}>{item.name}</option>)}
      </select></label>
      <p className="text-sm text-muted wrap-anywhere">Azure subscription {connection.account} · {connection.group} · {connection.region}</p>
      <label className="grid gap-1">Display name<input className="field" name="name" required maxLength={100} /></label>
      <label className="grid gap-1">Azure registry name<input className="field" name="registryName" required minLength={5} maxLength={50} pattern="[a-z0-9]{5,50}" /></label>
      <button className="secondary justify-self-start" disabled={pending}>Preview with Pulumi</button>
    </form>}
    {error && <p className="notice" role="alert">{error}</p>}
    {facilityId && state && !jobs.length && <p className="text-sm text-muted">No provider operation is recorded for this registry.</p>}
    {!!jobs.length && <ul className="divide-y divide-line" aria-live="polite">
      {jobs.map(job => {
        const source = state?.connections.find(item => item.id === job.connectionId)
        return <li key={job.id} className="grid gap-2 py-3 last:pb-0">
          <p className="wrap-anywhere"><strong>{job.input.name}</strong> · {statusLabels[job.status] ?? job.status}</p>
          <code className="text-sm text-muted wrap-anywhere">{job.host ?? job.input.registryName}</code>
          {source && !job.scopeChanged && <p className="text-sm text-muted">{source.provider} · {source.region}</p>}
          {job.scopeChanged && <p className="notice">The cloud connection changed after this operation was requested.</p>}
          {job.status === 'ReadyToApply' && <>
            {job.description && <p>{job.description}</p>}
            <code className="text-sm text-muted wrap-anywhere">{job.target}</code>
            <p className="text-sm">Pulumi preview: {Object.entries(job.preview?.changes ?? {}).map(([action, count]) => `${count} ${action.toLowerCase()}`).join(', ') || 'No changes'}</p>
            <div className="flex flex-wrap gap-2">
              <button type="button" className="primary" disabled={pending || job.scopeChanged} onClick={() => void submit(`/infrastructure-changes/${job.id}/approve`)}>Approve and create</button>
              <button type="button" className="secondary" disabled={pending} onClick={() => void submit(`/infrastructure-changes/${job.id}/discard`)}>Discard preview</button>
            </div>
          </>}
          {job.error && <p className="notice" role="alert">{job.error} <code>{job.id}</code></p>}
          {facilityId && <dl className="harbor-facts">
            <dt>Operation ID</dt><dd><code>{job.id}</code></dd>
            <dt>Requested by</dt><dd>{job.actor}</dd>
            <dt>Provider target</dt><dd><code>{job.target}</code></dd>
          </dl>}
        </li>
      })}
    </ul>}
  </section>
}
