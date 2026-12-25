import { Fragment, useState, type FormEvent } from 'react'
import { registryExamples, type RegistryExample } from './examples/registryImages'
import type { Variable } from './application'
import { request } from '../api'
import { EmptyState } from '../design/Primitives'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'
import type { ContainerService, ExternalLaunch, ImageReview, RuntimeSources } from './registryImage'

export function RegistryImageReview({ base, token, sources, services, standaloneAvailable, canLaunch, launching, launchError, onLaunch, onInspect }: {
  base: string; token: string; sources: RuntimeSources; canLaunch: boolean; launching: boolean; launchError: string
  services: ContainerService[]; standaloneAvailable: boolean
  onLaunch: (draft: ExternalLaunch) => Promise<boolean>; onInspect: (serviceName?: string) => void
}) {
  const [sourceId, chooseSource] = useState(sources.sources[0]?.id ?? '')
  const source = sources.sources.find(item => item.id === sourceId)
  const [repository, setRepository] = useState('')
  const [reference, setReference] = useState('')
  const [name, setName] = useState('')
  const [alias, setAlias] = useState<string>()
  const serviceName = alias ?? name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^[^a-z]+/, '').slice(0, 48).replace(/-+$/, '')
  const [connection, setConnection] = useState('')
  const [hostVariable, setHostVariable] = useState('SERVICE_HOST')
  const running = services.filter(item => item.status === 'Running' && !item.managedResource)
  const dependency = running.find(item => item.launchId === connection)
  const examples = registryExamples(sources, running)
  const hub = sources.sources.find(item => item.id === 'docker-hub' && item.registry === 'docker.io' && !item.namespace)
  const [endpoint, setEndpoint] = useState('none')
  const [storage, setStorage] = useState(false)
  const [volume, setVolume] = useState('')
  const [mountPath, setMountPath] = useState('')
  const [restart, setRestart] = useState('no')
  const [user, setUser] = useState('')
  const [variables, setVariables] = useState<Variable[]>([])
  const [example, setExample] = useState<RegistryExample>()
  const [port, setPort] = useState('8080')
  const [appPath, setPath] = useState('/')
  const [review, setReview] = useState<ExternalLaunch>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  function startExample(item:RegistryExample) {
    chooseSource(item.sourceId)
    setName(item.name)
    setAlias(item.alias)
    setRepository(item.repository)
    setReference(item.tag)
    setEndpoint(item.endpoint)
    setPort(item.port)
    setStorage(!!item.volume)
    setVolume(item.volume ?? '')
    setMountPath(item.mountPath ?? '')
    setUser(item.user ?? '')
    setConnection(item.connection ?? '')
    setHostVariable(item.hostVariable ?? 'SERVICE_HOST')
    setVariables(item.variables)
    setExample(item)
    setError('')
  }
  function changeVariable(index: number, patch: Partial<typeof variables[number]>) {
    setVariables(variables.map((item, i) => i === index ? {...item, ...patch} : item))
  }
  async function resolve(event: FormEvent) {
    event.preventDefault()
    if (!source || pending) return
    if (connection && !dependency) return setError('Select a running service to connect to.')
    setPending(true)
    setError('')
    try {
      const settings = { id: crypto.randomUUID(), name: name.trim(), containerPort: endpoint === 'none' ? null : Number(port),
        appPath: endpoint === 'http' ? appPath.trim() : null }
      const container = { restart, user: user.trim() || null, volume: storage ? volume.trim() : null,
        mountPath: storage ? mountPath.trim() : null, serviceName: serviceName || null,
        dependency: dependency ? { name:dependency.serviceName, launchId:dependency.launchId } : null,
        variables: dependency ? [...variables, { name:hostVariable, value:dependency.serviceName, secret:false }] : variables }
      const result = await request<ImageReview>(base + '/review', { method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF': token },
        body: JSON.stringify({...settings, container, sourceId: source.id, repository: repository.trim(), reference: reference.trim()}) })
      setReview({ ...settings, review: result })
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not resolve this image.') }
    finally { setPending(false) }
  }
  const config = review?.review.container
  const available = canLaunch && (config?.serviceName ? !services.some(item => item.occupied && item.serviceName === config.serviceName) : standaloneAvailable)
    && (!config?.dependency || running.some(item => item.launchId === config.dependency?.launchId))
  return <section className="pb-panel placement-deployment-panel" aria-label="Registry image deployment">
    <PlacementDeploymentHeader title={review ? 'Review deployment' : 'Deploy a registry image'} name="External OCI image" step={review ? 'review' : 'inputs'}/>
    {!sources.canManage ? <EmptyState title="Deployment access required" icon="registry">Ask an organization owner to review a registry image.</EmptyState>
      : !source ? <EmptyState title="No authorized registry sources" icon="registry">An administrator can enable a trusted registry source for this organization.</EmptyState>
      : review ? <>
        <dl className="harbor-facts">
          <dt>Image</dt><dd><code>{review.review.image}</code></dd>
          <dt>Requested reference</dt><dd><code>{review.review.reference}</code></dd>
          <dt>Exact deployment digest</dt><dd><code>{review.review.digest}</code></dd>
          {review.review.sourceDigest !== review.review.digest && <><dt>Source index digest</dt><dd><code>{review.review.sourceDigest}</code></dd></>}
          <dt>Platform</dt><dd>{review.review.platform}</dd>
          <dt>Verification</dt><dd>{review.review.verification} · external registry image</dd>
          <dt>Target</dt><dd>{sources.target}</dd>
          <dt>Deployment name</dt><dd>{review.name}</dd>
          {config?.serviceName && <><dt>Workspace service</dt><dd><code>{config.serviceName}</code> · shared workspace network</dd></>}
          {config?.dependency && <><dt>Connects to</dt><dd><code>{hostVariable}={config.dependency.name}</code></dd></>}
          <dt>Endpoint</dt><dd>{review.containerPort ? <>Loopback {review.appPath ? 'HTTP' : 'TCP'} → {review.containerPort}/tcp <code>{review.appPath}</code></> : 'No published port'}</dd>
          {config?.volume && <><dt>Persistent storage</dt><dd>{config.volume.state} · <code>{config.volume.name}</code> → <code>{config.volume.mountPath}</code></dd></>}
          {config?.user && <><dt>Container user</dt><dd>{config.user}</dd></>}
          {config && <><dt>Restart policy</dt><dd>{config.restart === 'no' ? 'Manual' : config.restart}</dd></>}
          {variables.map(item => <Fragment key={item.name}><dt><code>{item.name}</code></dt>
            <dd>{item.secret ? 'Secret · hidden' : <code>{item.value}</code>}</dd></Fragment>)}
        </dl>
        {config?.volume?.state === 'Retained' && <p className="notice">This image will have access to existing data. Initial setup credentials may no longer apply.</p>}
        {config?.secrets && <p className="notice">Confirm only if you trust this image. The container and local Docker administrators can read its environment. Packboat hides container logs for this deployment.</p>}
        {launchError && <p className="notice" role="alert">{launchError}</p>}
        {!available && <p role="status">Check the local target, service name and selected connection. Each service needs its own free name.</p>}
        <div className="harbor-actions">
          <button type="button" className="harbor-primary-action" disabled={!available || launching}
            onClick={async () => { if (await onLaunch(review)) onInspect(config?.serviceName ?? undefined) }}>{launching ? 'Submitting…' : 'Confirm deployment'}</button>
          <button type="button" disabled={launching} onClick={() => setReview(undefined)}>Edit inputs</button>
        </div>
      </> : <form onSubmit={resolve} className="registry-image-fields">
        <fieldset disabled={pending}>
          {!example && !repository && !name && !reference && !variables.length && !storage && endpoint === 'none' &&
            examples.map(item => <div key={item.name} className="registry-example"><span>{item.description}</span>
              <button type="button" className="secondary" disabled={item.disabled} onClick={() => startExample(item)}>Use {item.name} example</button></div>)}
          {example && repository === example.repository && <p role="status">{example.hint}</p>}
          <div className="registry-grid">
          <div className="registry-source"><label htmlFor="runtime-source">Registry source</label>
          <select id="runtime-source" value={source.id} className="field" onChange={event => { chooseSource(event.target.value); setRepository(''); setExample(undefined); setVariables(variables.map(v => v.secret ? {...v, value:''} : v)) }}>
            {sources.sources.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
          </select>
          <small>{source.registry}{source.namespace && '/' + source.namespace}{source === hub && ' · Public images, no sign-in needed'}</small></div>
          <label>Repository<input className="field" placeholder={source.registry === 'docker.io' ? 'image or team/app' : source.namespace ? source.namespace + '/app' : 'team/app'}
            value={repository} onChange={event => setRepository(event.target.value)} required/></label>
          <label>Tag or digest<input className="field" value={reference} onChange={event => setReference(event.target.value)} required/></label>
          <label>Deployment name<input className="field" maxLength={100} value={name} onChange={event => setName(event.target.value)} required/></label>
          </div>
          <div className="registry-group">
            <h3>Workspace network</h3>
            <div className="registry-grid">
              <label>Service name<input className="field" placeholder="my-service" maxLength={48} value={serviceName}
                onChange={event => { setAlias(event.target.value); if (!event.target.value) setConnection('') }}/></label>
              {serviceName && (running.length > 0 || connection) && <div className="registry-source"><label htmlFor="runtime-connection">Connect to</label>
                <select id="runtime-connection" className="field" value={connection} onChange={event => setConnection(event.target.value)}>
                <option value="">No connection</option>
                {connection && !dependency && <option disabled value={connection}>Service unavailable</option>}
                {running.map(item => <option value={item.launchId} key={item.launchId}>{item.name} · {item.serviceName}</option>)}
              </select></div>}
            </div>
            <small>Named containers can reach each other by service name on this workspace’s Docker network. Clear the name to use the standalone slot.</small>
            {connection && <label>Host variable<input className="field" required maxLength={128} pattern="[A-Za-z_][A-Za-z0-9_]*"
              value={hostVariable} onChange={event => setHostVariable(event.target.value)}/></label>}
            {dependency && <small>Packboat sets <code>{hostVariable}={dependency.serviceName}</code> in this container. Use the service’s internal port.</small>}
          </div>
          <fieldset className="registry-group"><legend>Local endpoint</legend>
            <div className="registry-choices">
              {['none','http','tcp'].map(kind => <label key={kind} className="registry-endpoint-toggle">
                <input type="radio" name="endpoint" aria-label={kind === 'none' ? 'No published port' : 'Publish a loopback ' + kind.toUpperCase() + ' endpoint'}
                  checked={endpoint === kind} onChange={() => setEndpoint(kind)}/>
                {kind === 'none' ? 'None' : kind.toUpperCase()}</label>)}
            </div>
            {endpoint !== 'none' && <><small>Docker assigns a free port on 127.0.0.1. Only this machine can connect through it.</small>
              <div className="registry-grid"><label>Container port<input className="field" type="number" min="1" max="65535" value={port} onChange={event => setPort(event.target.value)} required/></label>
              {endpoint === 'http' && <label>Application path<input className="field" maxLength={300} value={appPath} onChange={event => setPath(event.target.value)} required/></label>}</div></>}
          </fieldset>
          <div className="registry-group">
            <label className="registry-endpoint-toggle"><input type="checkbox" checked={storage} onChange={event => setStorage(event.target.checked)}/>Keep data in a named volume</label>
            {storage && <><small>Use the same volume name to reconnect after removing this container.</small>
              <div className="registry-grid">
                <label>Volume name<input className="field" maxLength={48} required placeholder="app-data" value={volume} onChange={e => setVolume(e.target.value)}/></label>
                <label>Mount path<input className="field" maxLength={200} required placeholder="/data" value={mountPath} onChange={e => setMountPath(e.target.value)}/></label>
              </div></>}
          </div>
          <div className="registry-group">
            <h3>Environment variables</h3>
            {variables.map((item, i) => <div className="registry-variable" key={i}>
              <label>Variable name<input className="field" value={item.name} required maxLength={128} pattern="[A-Za-z_][A-Za-z0-9_]*" placeholder="NAME" onChange={e => changeVariable(i, {name:e.target.value})}/></label>
              <label>{item.secret ? 'Secret value' : 'Value'}<input className="field" autoComplete={item.secret ? 'new-password' : 'off'} type={item.secret ? 'password' : 'text'} value={item.value} required={item.secret} maxLength={2048} onChange={e => changeVariable(i, {value:e.target.value})}/></label>
              <label className="registry-endpoint-toggle"><input type="checkbox" checked={item.secret} onChange={e => changeVariable(i, {secret:e.target.checked})}/>Secret</label>
              <button className="secondary" type="button" aria-label={'Remove variable ' + (item.name || (i+1))} onClick={() => setVariables(variables.filter((_, n) => n !== i))}>Remove</button>
            </div>)}
            <button type="button" className="secondary justify-self-start" disabled={variables.length >= 24} onClick={() => setVariables([...variables, {name:'', value:'', secret:false}])}>Add variable</button>
          </div>
          <details className="registry-group" open={example?.user ? true : undefined}><summary>Container user and restart policy</summary>
            <div className="registry-grid">
              <label>Container user<input className="field" value={user} maxLength={64} onChange={e => setUser(e.target.value)} placeholder="Image default"/></label>
              <label>Restart policy<select className="field" value={restart} onChange={e => setRestart(e.target.value)}>
                <option value="no">Manual</option><option value="on-failure">On failure</option><option value="unless-stopped">Unless stopped</option>
              </select></label>
            </div>
          </details>
          <button className="primary">{pending ? 'Resolving image…' : 'Review deployment'}</button>
        </fieldset>
        {error && <p className="notice" role="alert">{error}</p>}
      </form>}
    <div className="harbor-actions"><button type="button" disabled={launching || pending} onClick={() => onInspect()}>Back to deployments</button></div>
  </section>
}
