import { useState, type FormEvent } from 'react'
import { request } from '../api'
import { EmptyState } from '../design/Primitives'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'
import type { ExternalLaunch, ImageReview, RuntimeSources } from './registryImage'

export function RegistryImageReview({ base, token, sources, canLaunch, launching, launchError, onLaunch, onInspect }: {
  base: string; token: string; sources: RuntimeSources; canLaunch: boolean; launching: boolean; launchError: string
  onLaunch: (draft: ExternalLaunch) => Promise<boolean>; onInspect: () => void
}) {
  const [sourceId, chooseSource] = useState(sources.sources[0]?.id ?? '')
  const source = sources.sources.find(item => item.id === sourceId)
  const [repository, setRepository] = useState('')
  const [reference, setReference] = useState('')
  const [name, setName] = useState('')
  const [publishEndpoint, setPublishEndpoint] = useState(false)
  const [port, setPort] = useState('8080')
  const [appPath, setPath] = useState('/')
  const [review, setReview] = useState<ExternalLaunch>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  async function resolve(event: FormEvent) {
    event.preventDefault()
    if (!source || pending) return
    setPending(true)
    setError('')
    try {
      const settings = { id: crypto.randomUUID(), name: name.trim(), containerPort: publishEndpoint ? Number(port) : null,
        appPath: publishEndpoint ? appPath.trim() : null }
      const result = await request<ImageReview>(base + '/review', { method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF': token },
        body: JSON.stringify({...settings, sourceId: source.id, repository: repository.trim(), reference: reference.trim()}) })
      setReview({ ...settings, review: result })
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not resolve this image.') }
    finally { setPending(false) }
  }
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
          <dt>Endpoint</dt><dd>{review.containerPort ? <>Loopback → {review.containerPort}/tcp <code>{review.appPath}</code></> : 'No published port'}</dd>
        </dl>
        {launchError && <p className="notice" role="alert">{launchError}</p>}
        {!canLaunch && <p role="status">Launch requires an available runtime on an authorized target.</p>}
        <div className="harbor-actions">
          <button type="button" className="harbor-primary-action" disabled={!canLaunch || launching}
            onClick={async () => { if (await onLaunch(review)) onInspect() }}>{launching ? 'Submitting…' : 'Confirm deployment'}</button>
          <button type="button" disabled={launching} onClick={() => setReview(undefined)}>Edit inputs</button>
        </div>
      </> : <form onSubmit={resolve} className="registry-image-fields">
        <fieldset disabled={pending}>
          <label htmlFor="runtime-source">Registry source</label>
          <select id="runtime-source" value={source.id} onChange={event => { chooseSource(event.target.value); setRepository('') }}>
            {sources.sources.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
          </select>
          <small>{source.registry}{source.namespace && '/' + source.namespace}</small>
          <label>Repository<input className="field" placeholder={source.namespace ? source.namespace + '/app' : 'team/app'}
            value={repository} onChange={event => setRepository(event.target.value)} required/></label>
          <label>Tag or digest<input className="field" value={reference} onChange={event => setReference(event.target.value)} required/></label>
          <label>Deployment name<input className="field" maxLength={100} value={name} onChange={event => setName(event.target.value)} required/></label>
          <label className="registry-endpoint-toggle"><input type="checkbox" checked={publishEndpoint}
            onChange={event => setPublishEndpoint(event.target.checked)}/>Publish a loopback HTTP endpoint</label>
          {publishEndpoint && <><label>Container port<input className="field" type="number" min="1" max="65535" value={port} onChange={event => setPort(event.target.value)} required/></label>
          <label>Application path<input className="field" maxLength={300} value={appPath} onChange={event => setPath(event.target.value)} required/></label></>}
          <button className="primary">{pending ? 'Resolving image…' : 'Review deployment'}</button>
        </fieldset>
        {error && <p className="notice" role="alert">{error}</p>}
      </form>}
    <div className="harbor-actions"><button type="button" disabled={launching} onClick={onInspect}>Back to deployments</button></div>
  </section>
}
