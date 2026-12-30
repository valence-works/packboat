import { useEffect, useRef, useState, type FormEvent } from 'react'
import { callApi, request, type Organization } from '../api'
import { StatusBadge } from '../design/Primitives'

type Connection = { id: string; shortName: string; name: string; account: string; group: string; region: string }
type Setup = {
  id: string; environmentId: string; shortName?: string; name: string; status: 'PreviewQueued' | 'ReadyToApply' | 'ApplyQueued' | 'Succeeded' | 'Failed'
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

/** Follows what an owner creates in Azure. Nothing is created before they approve the plan. */
export function useAzureSetups(organization: Organization, token: string, active: boolean, onReady: () => void, onSent: () => void) {
  const url = `/api/orgs/${organization.id}/workspace/environment-provisioning`
  const [state, setState] = useState<State>()
  const [readError, setReadError] = useState('')
  const [error, setError] = useState<{ message: string; environment?: string }>()
  const [news, setNews] = useState('')
  const [open, setOpen] = useState(false)
  const [pending, setPending] = useState(false)
  const [refresh, setRefresh] = useState(0)
  const previous = useRef<Setup[]>(undefined)
  const ready = useRef(onReady)
  ready.current = onReady

  useEffect(() => {
    if (!active) return
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    async function read() {
      try {
        const value = await request<State>(url, { signal: abort.signal })
        if (abort.signal.aborted) return
        const finished = value.operations.filter(row => row.status === 'Succeeded' && previous.current?.some(old => old.id === row.id && old.status !== 'Succeeded'))
        if (finished.length) {
          // The environment moves to its card, which a filter can hide, so say it here too.
          setNews(finished.map(row => row.adds ? `${row.name} now has a PostgreSQL server.` : `${row.name} is ready.`).join(' '))
          ready.current()
        }
        previous.current = value.operations
        setState(value)
        setReadError('')
        if (value.operations.some(busy)) timer = setTimeout(() => void read(), 2500)
      } catch (reason) {
        if (abort.signal.aborted) return
        setReadError(reason instanceof Error ? reason.message : 'The Azure environments could not be read.')
        // Creation continues on the server, so keep following it through a short interruption.
        if (previous.current?.some(busy)) timer = setTimeout(() => void read(), 5000)
      }
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, active, refresh])

  async function send(path: string, body?: object, environment?: string) {
    setPending(true)
    setError(undefined)
    setNews('')
    try {
      await callApi(path, { token, organization: organization.slug, method: 'POST', body })
      setOpen(false)
      // The button that was used disappears, so the page decides where the keyboard continues.
      onSent()
      setRefresh(count => count + 1)
    } catch (reason) { setError({ message: reason instanceof Error ? reason.message : 'The request failed.', environment }) }
    finally { setPending(false) }
  }

  const create = (body: { name?: string; title?: string; connection: string; postgres: boolean }, environment?: string) =>
    send('/environments', { ...body, name: body.name ?? null }, environment)
  const review = (setup: Setup, answer: 'approve' | 'discard') => send(`/infrastructure-changes/${setup.id}/${answer}`)

  // The newest request of an environment tells its status. What the last finished one created stays true.
  const known = active ? state : undefined
  const setups = (known?.operations ?? []).filter((row, index, all) => all.findIndex(other => other.environmentId === row.environmentId) === index)
  const created = (environment: string) => known?.operations.find(row => row.environmentId === environment && row.status === 'Succeeded')
  return {
    connections: known?.connections ?? [], missing: !!known?.oneServer && !known.connections.length, unassigned: known?.unassigned ?? [], setups, created,
    news: active ? news : '', errors: active ? [!error?.environment && error?.message, readError].filter((message): message is string => Boolean(message)) : [],
    errorAt: (environment: string) => error?.environment === environment ? error.message : undefined,
    open: open && !!known?.connections.length, pending, create, review, reload: () => { setError(undefined); setNews(''); setRefresh(count => count + 1) },
    setOpen: (value: boolean) => { setOpen(value); setError(undefined) },
  }
}
type AzureSetups = ReturnType<typeof useAzureSetups>

export function AzureEnvironmentForm({ azure }: { azure: AzureSetups }) {
  const { connections, unassigned, pending, create } = azure
  const [connectionId, setConnectionId] = useState('')
  const connection = connections.find(row => row.id === connectionId) ?? connections[0]
  if (!connection) return null

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    void create({ title: String(values.get('name')), connection: connection!.shortName, postgres: values.has('postgres') })
  }

  return <form className="panel grid min-w-0 gap-3" aria-label="Create an environment in Azure" onSubmit={submit}>
    {connections.length > 1 && <label className="grid gap-1">Azure connection<select value={connection.id} onChange={event => setConnectionId(event.target.value)}>
      {connections.map(row => <option value={row.id} key={row.id}>{row.name}</option>)}
    </select></label>}
    <p className="text-sm text-muted wrap-anywhere">{connection.name}: resource group {connection.group}, {connection.region}, subscription {connection.account}</p>
    <label className="grid gap-1">Environment name<input className="field" name="name" required maxLength={120} pattern=".*\S.*" autoFocus
      list="unassigned-environments" placeholder="staging" /></label>
    <datalist id="unassigned-environments">{unassigned.map(name => <option key={name} value={name} />)}</datalist>
    <label className="flex items-center gap-2"><input type="checkbox" name="postgres" />Add a PostgreSQL server</label>
    <p className="text-sm text-muted">Applications that need a database share this server, each service with a database of its own. You can also add it later.</p>
    <button className="primary justify-self-start" disabled={pending}>Show the plan</button>
    <p className="text-sm text-muted">Nothing is created until you approve the plan.</p>
  </form>
}

/** Plans to approve, work in progress and failures. An environment that is ready only shows on its card. */
export function AzureAttention({ azure }: { azure: AzureSetups }) {
  const { connections, pending, create, review } = azure
  const setups = azure.setups.filter(row => row.status !== 'Succeeded')
  if (!setups.length) return null

  return <section className="panel grid min-w-0 gap-4" aria-labelledby="azure-setups">
    <h2 id="azure-setups">Setting up in Azure</h2>
    <ul className="divide-y divide-line">
      {setups.map(row => {
        const place = connections.find(item => item.id === row.connectionId)
        return <li key={row.id} className="grid gap-3 py-3 first:pt-0 last:pb-0" aria-label={row.name}>
        <div className="flex flex-wrap items-center gap-2" role="status"><strong className="wrap-anywhere">{row.name}</strong>
          <StatusBadge tone={badges[row.status][0]}>{badges[row.status][1]}</StatusBadge></div>
        {row.status === 'ApplyQueued' && <p className="text-sm text-muted">This usually takes several minutes. You can leave this page.</p>}
        {row.status === 'ReadyToApply' && <>
          {row.scopeChanged ? <p className="notice">The Azure connection changed after this plan was made. Discard it and request a new one.</p> : <>
            <p>{row.adds ? 'A private PostgreSQL server for the applications in this environment. What runs there now keeps running.' : row.description}</p>
            <h3 className="font-semibold wrap-anywhere">Pulumi will create{place && ` in resource group ${place.group}, ${place.region}`}</h3>
            <dl className="grid gap-x-4 gap-y-1 text-sm sm:grid-cols-[auto_1fr]">{(row.resources ?? []).map(resource => <div className="contents" key={resource.kind + resource.name}>
              <dt className="font-semibold">{resource.kind}</dt><dd className="mb-2 wrap-anywhere sm:mb-0">{resource.name}</dd></div>)}</dl>
            {!row.resources?.length && <p className="text-sm">Everything already exists. Approving connects it to this environment.</p>}
            {row.postgres && <p className="text-sm">Azure charges for the PostgreSQL server and its storage for as long as it exists, even when no app uses it. It keeps backups for 7 days.</p>}
            {row.postgres && <p className="text-sm">In some regions Azure refuses this small server for some subscriptions, and only says so after about a minute. Then you need an environment in another region.</p>}
            {!row.adds && <p className="text-sm">Azure charges for a load balancer and at least one public IP address for as long as this environment exists, even when no app runs. Apps, files, stored logs and secrets are charged by use.</p>}
          </>}
          <div className="flex flex-wrap gap-2">
            <button type="button" className="primary" disabled={pending || row.scopeChanged} onClick={() => void review(row, 'approve')}>Approve and create</button>
            <button type="button" className="secondary" disabled={pending} onClick={() => void review(row, 'discard')}>Discard</button>
          </div>
        </>}
        {row.status === 'Failed' && <>
          <p className="notice">{row.error}</p>
          <p className="text-sm text-muted">Trying again continues with what Azure already created. If you stop, those resources stay in your resource group{row.adds && ' and the environment works as before'}. Request ID <code>{row.id}</code></p>
          <div className="flex flex-wrap gap-2">
            {place && <button type="button" className="secondary" disabled={pending} onClick={() =>
              void create({ name: row.shortName, title: row.name, connection: place.shortName, postgres: row.postgres })}>Try again</button>}
            <button type="button" className="secondary" disabled={pending} onClick={() => void review(row, 'discard')}>Stop trying</button>
          </div>
        </>}
      </li>
      })}
    </ul>
  </section>
}

/** What an environment in Azure offers to the applications in it. */
export function AzureEnvironmentDetails({ azure, environment }: { azure: AzureSetups; environment: string }) {
  const setup = azure.setups.find(row => row.environmentId === environment)
  if (!setup) return null
  // An environment that is ready stays ready while something is added to it. The list above tells how that goes.
  const created = azure.created(environment)
  const status = created?.status ?? setup.status
  const offers = [created?.postgres && 'a PostgreSQL server', created?.files && 'file storage'].filter(Boolean).join(' and ')
  const connection = azure.connections.find(row => row.id === setup.connectionId)
  const canAdd = setup.status === 'Succeeded' && setup.canAddPostgres && !setup.scopeChanged
  const error = azure.errorAt(environment)
  return <>
    <StatusBadge tone={badges[status][0]}>{badges[status][1]}</StatusBadge>
    {created?.domain && <p className="env-domain">Apps get an address under <code>{created.domain}</code>.{offers && ` It has ${offers}.`}</p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {canAdd && connection && <button type="button" className="secondary" disabled={azure.pending} onClick={() =>
      void azure.create({ name: setup.shortName, connection: connection.shortName, postgres: true }, environment)}>
      Add PostgreSQL<span className="sr-only"> to {setup.name}</span></button>}
  </>
}
