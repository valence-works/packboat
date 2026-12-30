import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { HttpError, request, type Organization } from '../api'
import type { HostedOperation } from '../builds/hostedDeployments'
import { EntityIcon } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { useLocalDocker } from '../workspace/localDocker'
import type { WorkspaceLocation } from '../workspace/navigation'
import type { Identity, Placement, SystemInventory } from './businessGraph'

type Choice = { id: string; name: string }
type Save = (path: string, value: object | null, message: string) => Promise<boolean>

function Options({ rows }: { rows: Choice[] }) {
  return rows.map(({ id, name }) => <option key={id} value={id}>{name}</option>)
}

function IdentityEditor({ kind, rows, save }: { kind: 'Environment' | 'Service'; rows: Identity[]; save: Save }) {
  const [selected, setSelected] = useState('')
  const row = rows.find(item => item.id === selected)
  const createId = useRef(crypto.randomUUID())
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const name = String(new FormData(form).get('name') ?? '').trim()
    if (!name) return
    const path = kind === 'Environment' ? 'environments' : 'services'
    if (await save(`${path}/${row?.id ?? createId.current}`, { name, expectedRevision: row?.revision ?? 0 }, `${kind} saved.`)) {
      createId.current = crypto.randomUUID()
      form.reset()
      setSelected('')
    }
  }
  return <form className="panel grid content-start gap-3" aria-label={`${kind} identity`} onSubmit={submit}>
    <h2 className="flex items-center gap-2"><EntityIcon kind={kind === 'Environment' ? 'environment' : 'stack'}/>{kind === 'Environment' ? 'Environments' : 'Logical services'}</h2>
    <label className="grid min-w-0 gap-1">{kind} to configure<select className="w-full min-w-0" value={selected} onChange={event => setSelected(event.target.value)}>
      <option value="">Create new</option><Options rows={rows}/></select></label>
    <label className="grid min-w-0 gap-1">{kind} name<input key={`${row?.id}/${row?.revision}`} className="field min-w-0" name="name" defaultValue={row?.name} required maxLength={120} pattern=".*\S.*"/></label>
    <button className="secondary justify-self-start">{row ? `Rename ${kind.toLowerCase()}` : `Create ${kind.toLowerCase()}`}</button>
  </form>
}

function PlacementEditor({ org, data, save }: { org: string; data: SystemInventory; save: Save }) {
  const localDocker = useLocalDocker()
  const [service, setService] = useState(''), [environment, setEnvironment] = useState('')
  const current = data.placements.find(p => p.serviceId === service && p.environmentId === environment)
  return <section className="panel grid gap-3" aria-label="Configure service placement">
    <h2 className="flex items-center gap-2"><EntityIcon kind="deployment"/>Service placements</h2>
    <p>Choose the image project{localDocker && ' or running organization deployment'} for this service and environment.</p>
    <div className="grid gap-3 sm:grid-cols-2"><label className="grid min-w-0 gap-1">Logical service<select className="w-full min-w-0" value={service} onChange={e => setService(e.target.value)}>
      <option value="">Choose a service</option><Options rows={data.services}/></select></label>
    <label className="grid min-w-0 gap-1">Environment<select className="w-full min-w-0" value={environment} onChange={e => setEnvironment(e.target.value)}>
      <option value="">Choose an environment</option><Options rows={data.environments}/></select></label></div>
    {service && environment && <PlacementForm key={`${service}/${environment}/${current?.id}/${current?.revision}`} org={org}
      projects={data.projects} serviceId={service} environmentId={environment} current={current} save={save}/>}
  </section>
}

function PlacementForm({ org, projects, serviceId, environmentId, current, save }: {
  org: string; projects: Choice[]; serviceId: string; environmentId: string; current?: Placement; save: Save
}) {
  const localDocker = useLocalDocker()
  const [project, setProject] = useState(current?.projectId ?? (current?.localLaunchId ? 'direct' : current ? 'template' : ''))
  const [direct, setDirect] = useState<{available:boolean; target?:string; launch?:string; name?:string; scoped?:boolean}>()
  const [directLookup, retryDirect] = useState(0), [directError, setDirectError] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    setDirect(undefined)
    setDirectError(false)
    const scope = current?.localLaunchId && !current.projectId ? '?placement=' + encodeURIComponent(current.id) : ''
    request<NonNullable<typeof direct>>('/api/orgs/' + org + '/system/direct-source' + scope, {signal:controller.signal})
      .then(value => { if (!controller.signal.aborted) setDirect(value) }).catch(() => { if (!controller.signal.aborted) setDirectError(true) })
    return () => controller.abort()
  }, [org, directLookup, current?.id, current?.localLaunchId, current?.projectId])
  const [deployment, setDeployment] = useState(current?.deployment?.id ?? '')
  const [history, setHistory] = useState<{ project: string; operations: HostedOperation[] }>()
  const [lookup, setLookup] = useState(0), [historyError, setHistoryError] = useState('')
  const [confirmDetach, setConfirmDetach] = useState(false)
  const id = useRef(current?.id ?? crypto.randomUUID())
  useEffect(() => {
    if (!project || !lookup) return
    const controller = new AbortController()
    request<{ operations: HostedOperation[] }>(`/api/orgs/${org}/projects/${project}/deployments`, { signal: controller.signal })
      .then(reply => { if (!controller.signal.aborted) setHistory({ project, operations: reply.operations.filter(op => op.status === 'Succeeded' && op.revision) }) })
      .catch(reason => { if (!controller.signal.aborted) setHistoryError(reason.message) })
    return () => controller.abort()
  }, [org, project, lookup])
  function changeProject(next: string) { setProject(next); setDeployment(''); setLookup(0); setHistory(undefined); setHistoryError('') }
  const options = history?.project === project ? history.operations : []
  return <form className="grid gap-3" aria-label="Placement details" onSubmit={event => { event.preventDefault(); void save(`placements/${id.current}`,
    { serviceId, environmentId, projectId: project === 'direct' || project === 'template' ? null : project, ...(project === 'direct' && { localLaunchId:direct?.launch, target:direct?.target }), hostedDeploymentId: deployment || null, expectedRevision: current?.revision ?? 0 }, 'Placement saved.') }}>
    <label className="grid min-w-0 gap-1">Image project<select className="w-full min-w-0" required value={project} onChange={e => changeProject(e.target.value)}>
      <option value="">Choose a project</option><Options rows={projects}/>{(current ? !current.localLaunchId && !current.projectId : localDocker) && <option value="template">Application template · review after saving</option>}{(direct?.available || project === 'direct') && <option value="direct">{direct?.scoped ? 'Placement Berth' : 'Organization Berth'} · {direct?.name || 'previous deployment'}</option>}</select></label>
    {localDocker && project === 'template' && current && <a className="project-text-link" href={'/?' + new URLSearchParams({
      view:'deployments', organization:org, placement:current.id, template:'elsa-essentials-development'
    })}>Review Essentials deployment</a>}
    {directError && <p role="alert">Could not read the running application.{' '}
      <button type="button" className="pb-link" onClick={() => retryDirect(n => n + 1)}>Check again</button></p>}
    <label className="grid min-w-0 gap-1">Recorded hosted deployment<select className="w-full min-w-0" value={deployment} onChange={e => setDeployment(e.target.value)}>
      <option value="">No deployment linked</option>
      {current?.deployment && project === current.projectId && !options.some(op => op.id === current.deployment?.id) && <option value={current.deployment.id}>{current.deployment.revision}</option>}
      {options.map(op => <option key={op.id} value={op.id}>{op.revision} · {op.digest}</option>)}
    </select></label>
    {project && project !== 'direct' && project !== 'template' && <button className="project-text-link justify-self-start" type="button" onClick={() => {setHistoryError(''); setLookup(n => n + 1)}}>Load recent successful deployments</button>}
    {historyError && <p className="notice" role="alert">{historyError}</p>}
    {history?.project === project && !options.length && <p role="status">No successful deployment in recent project history.</p>}
    <div className="flex flex-wrap gap-2"><button className="primary" disabled={!project || project === 'direct' && !direct?.available || !!current?.monitoringExecutionId}>Save placement</button>
      {current && <button className="secondary" type="button" onClick={() => setConfirmDetach(true)}>Detach placement</button>}</div>
    {current && confirmDetach && <div className="notice grid gap-2"><p>Detach this service from this environment? Its project, deployment and data are retained.</p>
      <div className="flex gap-2"><button type="button" className="secondary" onClick={() => setConfirmDetach(false)}>Cancel</button>
        <button type="button" className="secondary" onClick={() => void save(`placements/${current.id}?expectedRevision=${current.revision}`,null,'Placement detached.')}>Confirm detach</button></div></div>}
  </form>
}

export function SystemManagement({ organization, token, route, navigate }: {
  organization: Organization; token: string; route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const url = `/api/orgs/${organization.id}/system`
  const [snapshot, setSnapshot] = useState<SystemInventory>(), [refresh, setRefresh] = useState(0)
  const [loading, setLoading] = useState(true), [busy, setBusy] = useState(false), [error,setError] = useState(''), [notice,setNotice] = useState('')
  const lock = useRef(false)
  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    request<SystemInventory>(url,{ signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) {setSnapshot(value); setError(''); setLoading(false)}
    }).catch(reason => {if (!controller.signal.aborted) {setSnapshot(undefined); setError(reason.message); setLoading(false)}})
    return () => controller.abort()
  }, [url, refresh])
  const save: Save = async (path, value, message) => {
    if (lock.current) return false
    lock.current = true; setBusy(true); setError(''); setNotice('')
    try {
      const response = await fetch(`${url}/${path}`, { method: value ? 'PUT' : 'DELETE', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: value ? JSON.stringify(value) : undefined })
      if (!response.ok) throw new HttpError(response.status, (await response.json().catch(() => null))?.error || `Save failed (${response.status}).`)
      setNotice(message); setLoading(true); setRefresh(n => n + 1); return true
    } catch (reason) {
      setError(reason instanceof HttpError && reason.status === 409 ? 'The name, association or revision conflicts with a saved record. Reload the current configuration before editing.' : reason instanceof Error ? reason.message : 'Save could not be confirmed. Reload to check the record.')
      return false
    } finally {lock.current = false; setBusy(false)}
  }
  let content: ReactNode
  if (loading && !snapshot) content = <p role="status">Loading configuration…</p>
  else if (snapshot?.canManage) content = <fieldset disabled={busy || loading} className="grid min-w-0 gap-4">
    <div className="grid gap-4 md:grid-cols-2"><IdentityEditor kind="Environment" rows={snapshot.environments} save={save}/>
      <IdentityEditor kind="Service" rows={snapshot.services} save={save}/></div>
    <PlacementEditor org={organization.id} data={snapshot} save={save}/></fieldset>
  return <section className="grid min-w-0 max-w-5xl gap-4" aria-label="System configuration">
    <header className="flex flex-wrap items-center justify-between gap-3"><div><h1>Environments and services</h1><p>{organization.name}</p></div>
      <WorkspaceLink route={{...route,view:'business-map'}} navigate={navigate} className="secondary">Inspect business map</WorkspaceLink></header>
    {error && <div className="notice" role="alert">{error} <button type="button" className="project-text-link" disabled={busy || loading} onClick={() => setRefresh(n => n+1)}>Reload configuration</button></div>}
    {notice && <p role="status">{notice}</p>}{content}
  </section>
}
