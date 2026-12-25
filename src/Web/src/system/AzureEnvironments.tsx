import { useEffect, useRef, useState, type FormEvent } from 'react'
import { request, type Organization } from '../api'
import { StatusBadge } from '../design/Primitives'

type Connection = { id: string; name: string; account: string; group: string; region: string }
type Setup = {
  id: string; environmentId: string; name: string; status: 'PreviewQueued' | 'ReadyToApply' | 'ApplyQueued' | 'Succeeded' | 'Failed'
  connectionId: string; scopeChanged: boolean; description?: string; error?: string; domain?: string
  postgres: boolean; files: boolean; canAddPostgres: boolean; adds: boolean
  resources?: { kind: string; name: string }[]
}
type State = { connections: Connection[]; oneServer: boolean; unassigned: string[]; operations: Setup[] }

const badges = {
  PreviewQueued: ['neutral', 'Preparing the plan'], ReadyToApply: ['warning', 'Waiting for your approval'], ApplyQueued: ['neutral', 'Creating in Azure'],
  Succeeded: ['success', 'Ready'], Failed: ['error', 'Failed'],
} as const
const busy = (setup: Setup) => setup.status === 'PreviewQueued' || setup.status === 'ApplyQueued'

/** Lets an owner create the Azure infrastructure of an environment. Nothing is created before they approve the plan. */
export function AzureEnvironments({ organization, token, onReady }: { organization: Organization; token: string; onReady: () => void }) {
  const url = `/api/orgs/${organization.id}/workspace/environment-provisioning`
  const [state, setState] = useState<State>()
  const [readError, setReadError] = useState('')
  const [error, setError] = useState('')
  const [open, setOpen] = useState(false)
  const [pending, setPending] = useState(false)
  const [connectionId, setConnectionId] = useState('')
  const [refresh, setRefresh] = useState(0)
  const heading = useRef<HTMLHeadingElement>(null)
  const ready = useRef(onReady)
  ready.current = onReady

  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let previous: Setup[] | undefined
    async function read() {
      try {
        const value = await request<State>(url, { signal: abort.signal })
        if (abort.signal.aborted) return
        if (previous && value.operations.some(row => row.status === 'Succeeded' && previous!.some(old => old.id === row.id && old.status !== 'Succeeded')))
          ready.current()
        previous = value.operations
        setState(value)
        setReadError('')
        if (value.operations.some(busy)) timer = setTimeout(() => void read(), 2500)
      } catch (reason) {
        if (abort.signal.aborted) return
        setReadError(reason instanceof Error ? reason.message : 'The Azure environments could not be read.')
        // Creation continues on the server, so keep following it through a short interruption.
        if (previous?.some(busy)) timer = setTimeout(() => void read(), 5000)
      }
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, refresh])

  async function send(path: string, body: object = {}) {
    setPending(true)
    setError('')
    try {
      await request(url + path, { method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
      setOpen(false)
      // The button that was used disappears, so keep the keyboard position here.
      heading.current?.focus()
      setRefresh(count => count + 1)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
    finally { setPending(false) }
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    void send('', { connectionId: connection?.id, name: new FormData(event.currentTarget).get('name'), postgres: new FormData(event.currentTarget).has('postgres') })
  }

  const connection = state?.connections.find(row => row.id === connectionId) ?? state?.connections[0]
  // One row per environment: the newest request that still says something.
  const setups = (state?.operations ?? []).filter((row, index, all) =>
    all.findIndex(other => other.environmentId === row.environmentId) === index)
  if (!connection && !setups.length && !readError && !state?.oneServer) return null

  return <section className="panel grid min-w-0 gap-4" aria-labelledby="azure-environments">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <h2 id="azure-environments" ref={heading} tabIndex={-1}>Azure</h2>
      {connection && <button type="button" className="secondary" aria-expanded={open} onClick={() => { setOpen(!open); setError('') }}>
        {open ? 'Close' : 'Create in Azure'}</button>}
    </div>
    {[error, readError].filter(Boolean).map(message => <p className="notice" role="alert" key={message}>{message}</p>)}
    {state?.oneServer && !connection && <p>Packboat has no access to Azure yet. Someone who manages this server can run <code>sudo packboat azure connect</code> there.</p>}
    {open && connection && <form className="grid gap-3" aria-label="Create an environment in Azure" onSubmit={submit}>
      {state!.connections.length > 1 && <label className="grid gap-1">Azure connection<select value={connection.id} onChange={event => setConnectionId(event.target.value)}>
        {state!.connections.map(row => <option value={row.id} key={row.id}>{row.name}</option>)}
      </select></label>}
      <p className="text-sm text-muted wrap-anywhere">{connection.name}: resource group {connection.group}, {connection.region}, subscription {connection.account}</p>
      <label className="grid gap-1">Environment name<input className="field" name="name" required maxLength={120} pattern=".*\S.*" autoFocus
        list="unassigned-environments" placeholder="staging" /></label>
      <datalist id="unassigned-environments">{state!.unassigned.map(name => <option key={name} value={name} />)}</datalist>
      <label className="flex items-center gap-2"><input type="checkbox" name="postgres" />Add a PostgreSQL server</label>
      <p className="text-sm text-muted">Applications that need a database share this server, each service with a database of its own. You can also add it later.</p>
      <button className="primary justify-self-start" disabled={pending}>Show the plan</button>
      <p className="text-sm text-muted">Nothing is created until you approve the plan.</p>
    </form>}
    {!!setups.length && <ul className="divide-y divide-line">
      {setups.map(row => {
        const place = state?.connections.find(item => item.id === row.connectionId)
        return <li key={row.id} className="grid gap-3 py-3 first:pt-0 last:pb-0" aria-label={row.name}>
        <div className="flex flex-wrap items-center gap-2" role="status"><strong className="wrap-anywhere">{row.name}</strong>
          <StatusBadge tone={badges[row.status][0]}>{badges[row.status][1]}</StatusBadge></div>
        {row.status === 'ApplyQueued' && <p className="text-sm text-muted">This usually takes several minutes. You can leave this page.</p>}
        {row.domain && <p className="text-sm text-muted wrap-anywhere">Apps get an address under <code>{row.domain}</code>.{(row.postgres || row.files) && ` It has ${[row.postgres && 'a PostgreSQL server', row.files && 'file storage'].filter(Boolean).join(' and ')}.`}</p>}
        {row.canAddPostgres && place && !row.scopeChanged &&
          <button type="button" className="secondary justify-self-start" disabled={pending} onClick={() => void send(`/${row.id}/postgres`)}>Add PostgreSQL</button>}
        {row.status === 'ReadyToApply' && <>
          {row.scopeChanged ? <p className="notice">The Azure connection changed after this plan was made. Discard it and request a new one.</p> : <>
            <p>{row.adds ? 'A private PostgreSQL server for the applications in this environment. What runs there now keeps running.' : row.description}</p>
            <h3 className="font-semibold wrap-anywhere">Pulumi will create{place && ` in resource group ${place.group}, ${place.region}`}</h3>
            <dl className="grid gap-x-4 gap-y-1 text-sm sm:grid-cols-[auto_1fr]">{(row.resources ?? []).map(resource => <div className="contents" key={resource.kind + resource.name}>
              <dt className="font-semibold">{resource.kind}</dt><dd className="mb-2 wrap-anywhere sm:mb-0">{resource.name}</dd></div>)}</dl>
            {!row.resources?.length && <p className="text-sm">Everything already exists. Approving connects it to this environment.</p>}
            {row.postgres && <p className="text-sm">Azure charges for the PostgreSQL server and its storage for as long as it exists, even when no app uses it. It keeps backups for 7 days.</p>}
            {!row.adds && <p className="text-sm">Azure charges for a load balancer and at least one public IP address for as long as this environment exists, even when no app runs. Apps, files, stored logs and secrets are charged by use.</p>}
          </>}
          <div className="flex flex-wrap gap-2">
            <button type="button" className="primary" disabled={pending || row.scopeChanged} onClick={() => void send(`/${row.id}/apply`)}>Approve and create</button>
            <button type="button" className="secondary" disabled={pending} onClick={() => void send(`/${row.id}/discard`)}>Discard</button>
          </div>
        </>}
        {row.status === 'Failed' && <>
          <p className="notice">{row.error}</p>
          <p className="text-sm text-muted">Trying again continues with what Azure already created. If you stop, those resources stay in your resource group{row.adds && ' and the environment works as before'}. Request ID <code>{row.id}</code></p>
          <div className="flex flex-wrap gap-2">
            {place && <button type="button" className="secondary" disabled={pending} onClick={() => void send(`/${row.id}/retry`)}>Try again</button>}
            <button type="button" className="secondary" disabled={pending} onClick={() => void send(`/${row.id}/abandon`)}>Stop trying</button>
          </div>
        </>}
      </li>
      })}
    </ul>}
  </section>
}
