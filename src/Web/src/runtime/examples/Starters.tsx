import { useState, useEffect } from 'react'
import { EntityIcon, Panel } from '../../design/Primitives'
import { request } from '../../api'
import { message, post, type Client, type Review, type Observation, type Receipt } from '../application'
import type { ContainerService, RuntimeSources } from '../registryImage'
import { ReviewPlan } from '../ApplicationComposer'

// Optional local sample. It uses exactly the same application API as manual composition.
export function CreateApplication({client, sources, items, select}: {
  client: Client; sources: RuntimeSources; items: Observation[]; select: (id?: string) => void
}) {
  const [services, setServices] = useState<ContainerService[]>()
  const [mode, setMode] = useState<'group' | 'deploy'>()
  const [name, setName] = useState('')
  const [prefix, setPrefix] = useState('')
  const [serviceId, setServiceId] = useState('')
  const [databaseId, setDatabaseId] = useState('')
  const [ownService, setOwnService] = useState(false)
  const [ownDatabase, setOwnDatabase] = useState(false)
  const [username, setUsername] = useState('admin')
  const [password, setPassword] = useState('')
  const [review, setReview] = useState<Review>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const hasExample = sources.localExample === 'harbor-notes' && sources.sources.some(source => source.id === 'local')
  const canPullMongo = sources.sources.some(source => source.id === 'docker-hub')
  const running = services?.filter(s => s.status === 'Running' && !s.managedResource) ?? []
  const pairs = running.filter(s => running.some(d => s.dependency === d.serviceName))
  const service = pairs.find(s => s.launchId === serviceId)
  const target = running.find(d => d.serviceName === service?.dependency)
  const databases = running.filter(d => d.image === 'docker.io/library/mongo')
  const deploy = mode === 'deploy'
  const owns = (id?: string) => items.some(item => item.receipt.application.members.some(m => m.owned && m.launch.id === id))

  useEffect(() => {
    const controller = new AbortController()
    request<ContainerService[]>(client.root + '/services', {signal:controller.signal}).then(setServices)
      .catch(reason => { if (!controller.signal.aborted) setError(message(reason)) })
    return () => controller.abort()
  }, [client.root])

  function choose(id: string) {
    setServiceId(id)
    setName(pairs.find(s => s.launchId === id)?.name ?? '')
    setOwnService(false)
    setOwnDatabase(false)
  }
  function start(fresh: boolean) {
    setMode(fresh ? 'deploy' : 'group')
    setError('')
    if (!fresh) { choose(pairs[0].launchId); return }
    let i = 1
    while (items.some(item => item.receipt.application.name === (i === 1 ? 'Harbor Notes' : 'Harbor Notes ' + i)) ||
      services?.some(s => s.occupied && ['-web','-db'].some(suffix => s.serviceName === 'harbor-notes' + (i === 1 ? '' : '-' + i) + suffix))) i++
    setName('Harbor Notes' + (i === 1 ? '' : ' ' + i))
    setPrefix('harbor-notes' + (i === 1 ? '' : '-' + i))
  }
  async function submit() {
    setBusy(true)
    setError('')
    const ref = (s: ContainerService, owned = false) => ({service:s.serviceName, launchId:s.launchId, owned})
    try {
      if (!review) {
        const shared = databases.find(d => d.launchId === databaseId)
        const db = shared?.serviceName ?? prefix+'-db'
        const web = prefix+'-web'
        const local = sources.sources.find(s => s.id === 'local')
        const input = deploy ? {
          services:[
            shared ? ref(shared) : { service:db, image:{ sourceId:'docker-hub', repository:'library/mongo', reference:'8.0',
              container:{restart:'no', user:'mongodb', volume:prefix+'-data',mountPath:'/data/db',variables:[
                {name:'MONGO_INITDB_ROOT_USERNAME',value:username},{name:'MONGO_INITDB_ROOT_PASSWORD',value:password,secret:true}]}}},
            {service:web, readinessPath:'/notes', image:{sourceId:'local',repository:local?.namespace+'/harbor-notes',reference:'1.0',
              containerPort:8080, appPath:'/', container:{restart:'no', variables:[
                {name:'MONGO_USER',value:username},{name:'MONGO_PASSWORD',value:password,secret:true}]}}}
          ], connections:[{consumer:web,provider:db,variable:'MONGO_HOST',format:'host',port:27017}]
        } : {
          services:[ref(target!,ownDatabase),{...ref(service!,ownService),
            readinessPath:hasExample && service?.image.endsWith('/harbor-notes') ? '/notes' : null}],connections:[]
        }
        setReview(await post<Review>(client, '/review', {name:name.trim(), ...input}))
      } else {
        const receipt = await post<Receipt>(client, '', {ticket:review.ticket})
        setPassword('')
        select(receipt.application.id)
      }
    } catch (reason) { setError(message(reason)) }
    finally { setBusy(false) }
  }
  return <Panel title={review ? undefined : mode ? deploy ? 'Deploy Harbor Notes' : 'Group existing services' : 'Choose a starting point'}>
    <form className="pa-form" onSubmit={event => {event.preventDefault(); if (!busy && mode) void submit()}}>
      {!services ? !error && <p role="status">Finding connected services…</p> : !mode ? <>
        <button type="button" className="pa-choice" disabled={!pairs.length} onClick={() => start(false)}>
          <EntityIcon kind="blueprint" size={40}/><span><strong>Group existing services</strong>
            <small>{pairs.length ? 'Keep a connected pair running without restarting either container.' : 'Requires two running services with a declared connection.'}</small></span>
        </button>
        {hasExample && <button type="button" className="pa-choice" onClick={() => start(true)}>
          <EntityIcon kind="deployment" size={44}/><span><strong>Deploy Harbor Notes</strong>
            <small>Start the web app with a new MongoDB database or connect a running one.</small></span>
        </button>}
      </> : review ? <ReviewPlan app={review.application} target={sources.target}/> : <fieldset disabled={busy} className="pa-fields">
        {!deploy && <label>Connected services<select className="field" value={serviceId} onChange={e => choose(e.target.value)}>
          {pairs.map(s => <option key={s.launchId} value={s.launchId}>{s.name} ({s.serviceName}) → {s.dependency}</option>)}
        </select></label>}
        <label>Application name<input className="field" required maxLength={80} value={name} onChange={e => setName(e.target.value)}/></label>
        {deploy ? <>
          <label>Service prefix<input className="field" required maxLength={40} value={prefix} onChange={e => setPrefix(e.target.value)}/></label>
          <small>Web service <code>{prefix}-web</code>{!databaseId && <> · Database <code>{prefix}-db</code> · Volume <code>{prefix}-data</code></>}</small>
          <label>MongoDB service<select className="field" value={databaseId} onChange={e => setDatabaseId(e.target.value)}>
            <option value="" disabled={!canPullMongo}>Create new MongoDB · Owned</option>
            {databases.map(d => <option key={d.launchId} value={d.launchId}>{d.serviceName} · Shared</option>)}
          </select></label>
          {!databaseId && !canPullMongo && <p className="notice">Docker Hub is unavailable. Select a running MongoDB service.</p>}
          <p>{databaseId ? 'Use the current credentials for this database. Packboat leaves the database unchanged.'
            : 'Local example only. Both services use the database administrator account. MongoDB 8.0 is internal to the workspace. Keep the credentials to reuse its data volume. If the volume already exists, use its original credentials.'}</p>
          <label>Database username<input className="field" required autoComplete="off" value={username} onChange={e => setUsername(e.target.value)}/></label>
          <label>Database password<input className="field" required type="password" autoComplete="new-password" value={password} onChange={e => setPassword(e.target.value)}/></label>
        </> : service && target && <>
          <p>Both services are shared by default. Only take ownership if removing this application should also remove the selected containers.</p>
          <label className="pa-check"><input type="checkbox" disabled={owns(service.launchId)} checked={ownService} onChange={e => setOwnService(e.target.checked)}/>Own {service.serviceName}{owns(service.launchId) && ' (already owned)'}</label>
          <label className="pa-check"><input type="checkbox" disabled={owns(target.launchId)} checked={ownDatabase} onChange={e => setOwnDatabase(e.target.checked)}/>Own {target.serviceName}{owns(target.launchId) && ' (already owned)'}</label>
        </>}
      </fieldset>}
      {error && <p role="alert" className="notice">{error}</p>}
      <div className="pa-actions">
        {mode && <button className="primary" type="submit" disabled={busy || (deploy && !databaseId && !canPullMongo)}>{busy ? 'Working…' : review ? deploy ? 'Deploy application' : 'Group services' : 'Review application'}</button>}
        {mode && <button className="secondary" type="button" disabled={busy} onClick={() => {setError(''); if (review) setReview(undefined); else {setPassword(''); setMode(undefined)} }}>Back</button>}
        <button className="secondary" type="button" disabled={busy} onClick={() => select()}>Cancel</button>
      </div>
    </form>
  </Panel>
}
