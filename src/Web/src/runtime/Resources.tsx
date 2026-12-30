import { useState } from 'react'
import { EnvironmentSettings } from './EnvironmentSettings'
import { GrantManager, useDatabaseAccess } from './DatabaseAccess'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { message, post, type Application, type Client, type DockerEnvironment, type Edge, type Observation, type Receipt, type Review } from './application'
import type { RuntimeSources } from './registryImage'
import { AzureDatabases, NoDatabases } from './AzureDatabases'
import type { AzurePlaces } from './azurePlaces'

type Props = {
  organization:string; navigate:(next:WorkspaceLocation) => void; client:Client; sources?:RuntimeSources; azure:AzurePlaces
  items?:Observation[]; error:string; refresh:() => void
}

export function BootstrapFields({name, setName, password, setPassword}: {
  name:string; setName:(s:string)=>void; password:string; setPassword:(s:string)=>void
}) {
  return <>
    <label>Server name<input className="field" placeholder="team-data" maxLength={43} value={name} onChange={e => setName(e.target.value)}/></label>
    <small>Use a unique network name, starting with a lowercase letter. Digits and hyphens are allowed.</small>
    <label>Administrator password<input type="password" autoComplete="new-password" className="field" maxLength={128}
      value={password} onChange={e => setPassword(e.target.value)}/></label>
    <small>Use at least 12 characters. Store it safely for the retained volume. Only the database receives this password. Docker operators can inspect its environment.</small>
  </>
}

export function Resources({environments,owner,...props}:Props & {environments:DockerEnvironment[];owner:boolean}) {
  const [id,select] = useState('')
  const env = environments.find(e=>e.id===id)
  const items = props.items?.filter(o=>(o.receipt.application.environment?.id ?? '')===id && (!o.target || o.target.id==='local-docker'))
  return <ScopedResources key={id} {...props} items={items} client={{...props.client,environmentId:id}}
    environment={env} selector={environments.length>0 && <label>Environment<select className="field" value={id} onChange={e=>select(e.target.value)}>
      <option value="">Local · workspace default</option>
      {environments.map(e=><option key={e.id} value={e.id} disabled={!e.compatible || !owner && !e.assigned}>
        {e.name}{!e.compatible?' · different engine':!e.assigned?' · owner setup required':''}
      </option>)}
    </select></label>}/>
}

function ScopedResources({organization,navigate,client,sources,azure,items,error,refresh,environment,selector}:Props & {
  environment?:DockerEnvironment;selector:React.ReactNode
}) {
  const [connection,editConnection] = useState<string>()
  const [creating,create] = useState(false)
  const [kind,pick] = useState('')
  const [name,setName] = useState('')
  const [password,setPassword] = useState('')
  const [review,setReview] = useState<Review>()
  const [removing,remove] = useState('')
  const [busy,setBusy] = useState(false)
  const [failure,setFailure] = useState('')
  const providers = sources?.databaseProviders ?? []
  const access = useDatabaseAccess(client.root,!!sources?.canManage && !!sources.enabled && !!items?.some(o=>o.receipt.application.resourceOnly),client.environmentId)
  const rows = (items ?? []).flatMap(item => item.receipt.application.members.flatMap((member,i) =>
    member.resourceKind && member.owned ? [{item,member,i}] : []))
  function clear() {
    setReview(undefined); setName(''); setPassword(''); setFailure(''); create(false); remove('')
  }
  async function submit(id?:string) {
    setBusy(true); setFailure('')
    try {
      if (id) await post(client,'/'+id+'/remove',{})
      else if (review) await post(client,'',{ticket:review.ticket})
      else {
        const resource = {kind:kind || providers[0]?.id,password}
        setReview(await post<Review>(client,'/review',{name,resourceOnly:true,services:[{service:name,resource}],connections:[]}))
        return
      }
      clear(); refresh()
    } catch (reason) { setFailure(message(reason)) }
    finally { setBusy(false) }
  }
  const application = (app:Application, className = 'pc-text') => <WorkspaceLink className={className} navigate={navigate}
    route={{view:'applications',organization,runtimeApplication:app.id}}>{app.name}</WorkspaceLink>
  const launch = review?.application.members[0].launch
  if (connection && environment) return <section className="pb-applications"><h1>Shared connection</h1>
    <EnvironmentSettings client={client} environments={[environment]} server={connection} change={()=>{}}
      close={()=>{editConnection(undefined);refresh()}}/>
  </section>
  return <section className="pb-applications" aria-label="Databases">
    <header className="pa-row pc-heading"><div><h1>Databases</h1>
      {sources && <p>{sources.enabled ? 'Applications get private databases by default. Share data through a separate read-only account.' : 'Each service that needs a database gets one of its own.'}</p>}</div>
      {sources?.canManage && sources.enabled && !!providers.length && !creating &&
        <button className="primary" onClick={() => {clear();create(true)}}>Create database server</button>}
    </header>
    {selector}
    {error && <p role="alert" className="notice">{error} <button className="secondary" onClick={refresh}>Retry</button></p>}
      {access.error && <p role="alert" className="notice">{access.error} <button className="secondary" onClick={access.refresh}>Refresh access</button></p>}
    {failure && <p role="alert" className="notice">{failure}</p>}
    {!sources || !items ? !error && <p role="status">Loading databases…</p> : !sources.enabled ? !sources.azure && <NoDatabases organization={organization} navigate={navigate}/> : <>
      {!sources.canManage && <small>Ask a workspace owner to create or remove a database server.</small>}
      {!providers.length && <small>No approved database images are available for this workspace.</small>}
      {creating && <Panel className="pc-review"><div className="pc-fields">
        {launch ? <>
          <h2>Review {name}</h2><p>Shared database server · {review?.target ?? sources.target} · Private network</p>
          {review?.application.environment?.firstUse && <p>This first deployment connects {environment?.name} to the local Docker engine.</p>}
          <code>{launch.source.image}@{launch.source.digest}</code>
          <p>New volume · {launch.source.container?.volume?.name} · retained after removal</p>
          <small>Applications can connect after startup. Removing a connected application leaves this server running.</small>
        </> : <>
          <h2>Create a database server</h2>
          <label>Provider<select className="field" value={kind || providers[0]?.id} onChange={e => pick(e.target.value)}>
            {providers.map(p => <option value={p.id} key={p.id}>{p.name}</option>)}</select></label>
          <BootstrapFields {...{name,setName,password,setPassword}}/>
        </>}
        <div className="pa-actions">
          <button className="primary" disabled={busy || !name || password.length<12} onClick={() => submit()}>
            {busy ? 'Working…' : review ? 'Create server' : 'Review server'}</button>
          {review && <button className="secondary" disabled={busy} onClick={() => {setReview(undefined);setFailure('')}}>Back to editing</button>}
          <button className="secondary" disabled={busy} onClick={clear}>Cancel</button>
        </div>
      </div></Panel>}
      {!rows.length && !creating && <EmptyState title="No database servers yet" icon="database">Create a server that applications can share, or add a database while you compose an application.</EmptyState>}
      {rows.map(({item,member,i}) => {
        const app = item.receipt.application
        const provider = providers.find(p => p.id === member.resourceKind)
        const consumers = items.flatMap(o => {
          const consumerApp = o.receipt.application
          if (!consumerApp.members.some(m => m.launch.id === member.launch.id)) return []
          return (consumerApp.connections ?? []).filter(e => e.binding && e.provider === member.service)
            .map(edge => ({app:consumerApp,edge,status:o.status}))
        })
        const state = app.resourceOnly && item.receipt.phase !== 'Active' ? item.status : item.states[i]
        const granted = access.data?.grants.some(g=>g.allocation.serverLaunch===member.launch.id)
        return <Panel key={member.launch.id}><div className="pc-fields">
          <div className="pa-row"><div className="pa-actions"><EntityIcon kind="database" size={48}/>
            <div><h2>{member.service} <StatusBadge tone={state === 'Running' ? 'success' : 'warning'}>{state}</StatusBadge></h2>
              <small>{provider?.name ?? member.resourceKind} · {app.resourceOnly ? 'Shared database server' : <>Dedicated to {application(app)}</>}</small></div></div>
            {!client.environmentId && item.states[i] !== 'Missing' && item.states[i] !== 'Replaced' &&
              <WorkspaceLink className="secondary" navigate={navigate} route={{view:'deployments',organization,runtimeService:member.service}}>Inspect deployment</WorkspaceLink>}
          </div>
          <div className="pa-actions"><span>Private endpoint · <code>{member.service}{provider && ':'+provider.port}</code></span>
            <span>Volume · <code>{member.launch.source.container?.volume?.name}</code></span></div>
          {item.receipt.error && <p role="alert">{item.receipt.error}</p>}
          <div className="pa-review pc-fields pr-bindings"><h3>{consumers.length} {consumers.length === 1 ? 'binding' : 'bindings'}</h3>
            {consumers.map(({app:owner,edge,status}) => <div className="pa-row pb-open" key={owner.id+edge.consumer}>
              <span>{application(owner,'pc-text pb-open-link')}{owner.name !== edge.consumer && ' · '+edge.consumer}{edge.binding?.grantId && ' · Read only'}</span>
              <details><summary>Database · {edge.binding?.scope} · {edge.binding?.database?.slice(-6)}</summary><code>{edge.binding?.database}</code>
                {edge.binding?.allocation && <p>Allocation ID · <code>{edge.binding.allocation.id}</code></p>}</details>
              <StatusBadge tone={['Ready','Running'].includes(status) ? 'success' : 'warning'}>{status}</StatusBadge>
            </div>)}
            {consumers.length ? <small>Stopping this server interrupts every consumer above. {app.resourceOnly && 'Removal is blocked while connected.'}</small>
              : <small>No applications are using this server.</small>}
          </div>
          {environment && app.resourceOnly && access.data?.owner && <div className="pa-actions">
            <button className="secondary" disabled={busy || creating || state!=='Running'} onClick={()=>editConnection(member.launch.id)}>Shared connection</button>
          </div>}
          {app.resourceOnly && access.data && <GrantManager client={client} access={access.data} kind={member.resourceKind!}
            launch={member.launch.id} uses={consumers} refresh={()=>{access.refresh();refresh()}}/>}
          {app.resourceOnly && granted && <small>Revoke read-only access before removing this server.</small>}
          {app.resourceOnly && <div className="pa-actions">
            {!client.environmentId && state === 'Running' && sources.canManage && <WorkspaceLink className="secondary" navigate={navigate}
              route={{view:'applications',organization,runtimeApplication:'compose'}}>New application</WorkspaceLink>}
            {sources.canManage && !['Deploying','Removing'].includes(state) && (removing === app.id ? <>
              <span>Remove {member.service} and keep its volume?</span>
              <button className="secondary" disabled={busy || granted || !!consumers.length} onClick={() => submit(app.id)}>Confirm removal</button>
              <button className="secondary" onClick={clear}>Cancel</button>
            </> : <button className="secondary" disabled={!!consumers.length || granted || creating || busy} onClick={() => remove(app.id)}>Remove server</button>)}
          </div>}
        </div></Panel>
      })}
    </>}
    {sources?.azure && <AzureDatabases alone={!sources.enabled} {...{azure,organization,navigate,refresh}}/>}
  </section>
}

type Change = {ticket:string; before:string; after:string; consumer:string; resource:string; digest:string; unaffected:string[]}
export function BindingInspector({edge,app,enabled,client,onChange}: {
  edge:Edge; app:Application; enabled:boolean; client:Client; onChange:(phase:string)=>void
}) {
  const binding = edge.binding!
  const [scope,setScope] = useState(binding.scope)
  const [open,setOpen] = useState(false)
  const [review,setReview] = useState<Change>()
  const [error,setError] = useState('')
  const [busy,setBusy] = useState(false)
  const consumer = app.members.find(m => m.service === edge.consumer)!
  if (binding.grantId) return <div className="pc-fields">
    <strong>Read only · {binding.requirement} · v{app.definition?.version}</strong>
    <details><summary>Database · {binding.scope} · Read only</summary><code>{binding.database}</code>
      <p>Scoped user · <code>{binding.username}</code></p><p>Allocation ID · <code>{binding.allocation?.id}</code></p></details>
    <small>Workspace owners manage this permission in Databases.</small>
  </div>
  const canChange = consumer.readinessPath && !consumer.launch.source.container?.volume && !app.connections?.some(e => e.provider === edge.consumer)
  async function submit() {
    setBusy(true); setError('')
    const path = '/'+app.id+'/binding'
    try {
      if (review) {
        const result = await post<Receipt>(client,path,{ticket:review.ticket})
        setReview(undefined); setOpen(false); onChange(result.phase)
      } else setReview(await post<Change>(client,path+'/review',{scope,consumer:edge.consumer,revision:app.revision}))
    } catch (reason) { setError(message(reason)); setReview(undefined) }
    finally { setBusy(false) }
  }
  return <div className="pc-fields">
    <details><summary>Database · {binding.scope} · Scoped access</summary>
      <code>{binding.database}</code><br/>Scoped user · <code>{binding.username}</code>
      {binding.allocation && <p>Allocation ID · <code>{binding.allocation.id}</code></p>}</details>
    {enabled && !canChange && <small>Changing a binding requires a stateless HTTP service with a readiness path and no dependents.</small>}
    {enabled && canChange && (!open ? <div className="pa-actions">
      <button className="secondary" onClick={() => {setScope(binding.scope);setOpen(true)}}>Change binding</button>
      {binding.previousScope && <button className="secondary" onClick={() => {setScope(binding.previousScope!);setOpen(true)}}>Restore previous database</button>}
    </div> : <div className="pa-review pc-fields pr-bindings">
      {review ? <>
        <h3>Review binding change</h3>
        <p>Replace only <strong>{review.consumer}</strong> using its current image and a new scoped account. Its local port may change.</p>
        {review.before === review.after ? <p>Rotate credentials for <strong>{scope}</strong>. Keep the same database.</p>
          : <p>Database · <strong>{binding.scope} → {scope}</strong></p>}
        <p>Keep running · {[review.resource,...review.unaffected].join(', ')}</p>
        <details><summary>Image and database identifiers</summary>
          <code>{review.digest}</code><br/><code>{review.before} → {review.after}</code></details>
        <small>Existing data stays in place. A failed readiness check restores the previous container.</small>
      </> : <>
        <label>Database name<input className="field" value={scope} maxLength={24} onChange={e => setScope(e.target.value)}/></label>
        <small>Keep the current name to rotate credentials. A different name opens a separate database. Use a previous name to reconnect to its data.</small>
      </>}
      {error && <p role="alert">{error}</p>}
      <div className="pa-actions">
        <button className="primary" disabled={busy || !scope} onClick={submit}>{review ? 'Apply change' : 'Review change'}</button>
        <button className="secondary" disabled={busy} onClick={() => {setError('');if (review) setReview(undefined); else setOpen(false)}}>{review ? 'Back' : 'Cancel'}</button>
      </div>
    </div>)}
  </div>
}
