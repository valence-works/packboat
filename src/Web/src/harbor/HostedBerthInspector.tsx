import { useEffect, useRef, useState } from 'react'
import { HttpError, request } from '../api'
import { DeploymentApproval } from '../builds/DeploymentApproval'
import type { HostedDeployments, HostedObservation, HostedOperation } from '../builds/hostedDeployments'
import type { Candidate } from '../builds/WorkshopCargo'
import { EntityIcon, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { publishedApplicationRoutes, type PublishedEndpoint } from './hostedRoutes'
import type { BerthObservation } from './BerthArtwork'

type Props = {
  root: string; token: string; owner: boolean; hosted: HostedDeployments; registry?: string | null
  route: WorkspaceLocation
  navigate: (next: WorkspaceLocation, replace?: boolean) => void
}

export function hostedArtwork(hosted: HostedDeployments): BerthObservation {
  const observation = hosted.inventory?.observation
  if (hosted.error || observation?.state === 'Unavailable')
    return { phase: 'unavailable', occupied: hosted.lastObserved?.revision ? true : null }
  if (!observation) return { phase: 'unknown', occupied: null }
  return { phase: observation.state === 'Serving' ? 'running' : observation.canReview ? 'failed' : 'unknown', occupied: observation.revision ? true : null }
}

function observedEndpoint(observation: HostedObservation) {
  if (observation.state !== 'Serving' || !observation.endpoint) return
  try {
    const url = new URL(observation.endpoint)
    if (url.protocol === 'https:' && !url.username && !url.password) return url.href
  } catch { /* The provider can omit ingress entirely. */ }
}

type PublicationSelection = { destination: string; proposed: { candidate: Candidate } }
function useExactPublication(root: string, publication?: string, digest?: string) {
  const [lookup, setLookup] = useState<{ key: string; value?: PublicationSelection; error?: string }>()
  const [generation, setGeneration] = useState(0)
  const key = JSON.stringify([root, publication, digest])
  useEffect(() => {
    if (!publication || !digest) return
    const abort = new AbortController()
    request<PublicationSelection>(root + '/releases/candidates/' + encodeURIComponent(publication), { signal: abort.signal }).then(value => {
      if (abort.signal.aborted) return
      const candidate = value.proposed.candidate
      setLookup({ key, value: candidate.id === publication && candidate.digest === digest ? value : undefined })
    }, reason => {
      if (!abort.signal.aborted) setLookup({ key, error: reason instanceof HttpError && [401, 403, 404].includes(reason.status)
        ? undefined : 'The publication could not be read. Refresh to try again.' })
    })
    return () => abort.abort()
  }, [root, publication, digest, key, generation])
  const result = lookup?.key === key ? lookup : undefined
  return { value: result?.value, error: result?.error, pending: Boolean(publication && digest && !result),
    refresh: () => setGeneration(value => value + 1) }
}

function PublishedRoutes({ root, job, endpoint }: { root: string; job: HostedOperation; endpoint: string }) {
  const [routes, setRoutes] = useState<PublishedEndpoint[]>([])
  useEffect(() => {
    const abort = new AbortController()
    request<{ publicationId: string; digest: string; image: string; endpoints?: PublishedEndpoint[] }>(
      root + '/publications/' + encodeURIComponent(job.publicationId) + '/blueprint', { signal: abort.signal }
    ).then(trace => {
      if (!abort.signal.aborted && trace.publicationId === job.publicationId && trace.digest === job.digest && trace.image === job.image)
        setRoutes(trace.endpoints ?? [])
    }, () => { if (!abort.signal.aborted) setRoutes([]) })
    return () => abort.abort()
  }, [root, job.publicationId, job.image, job.digest])
  const links = publishedApplicationRoutes(routes, endpoint)
  return links.length ? <section aria-label="Published application routes" className="grid gap-1">
    <h4 className="font-semibold">Published application routes</h4>
    {links.map(({ path, href }) => <a key={href} href={href} target="_blank" rel="noreferrer" className="project-text-link wrap-anywhere">GET {path}</a>)}
  </section> : null
}

function ProviderObservation({ root, hosted, job }: { root: string; hosted: HostedDeployments; job?: HostedOperation }) {
  const live = !hosted.error && hosted.inventory?.observation
  const unavailable = !live || live.state === 'Unavailable'
  const facts = unavailable ? hosted.lastObserved : live
  const endpoint = live && observedEndpoint(live)
  const servingJob = job?.status === 'Succeeded' && live && live.revision && job.revision === live.revision &&
    job.image === live.image && hosted.inventory?.target?.resourceId === job.target ? job : undefined
  return <section aria-label="Provider observation" className="grid gap-2">
    <h3 className="font-bold">Provider observation</h3>
    <div><StatusBadge tone={unavailable || live.state === 'NotReady' ? 'warning' : 'success'}>
      {unavailable ? 'Observation unavailable' : live.state === 'NotReady' ? 'Not ready' : 'Serving'}
    </StatusBadge></div>
    {live && live.detail && <p className="text-sm wrap-anywhere">{live.detail}</p>}
    {unavailable && !facts && <p className="text-sm text-muted">The current revision and health are unknown.</p>}
    {unavailable && facts && <p className="text-sm text-muted">Last known provider observation</p>}
    {facts && <dl className="harbor-facts">
      <dt>Observed revision</dt><dd><code>{facts.revision ?? 'Unknown'}</code></dd>
      <dt>Observed image</dt><dd><code>{facts.image ?? 'Unknown'}</code></dd>
      <dt>Provider health</dt><dd>{facts.health ?? 'Unknown'}</dd>
      <dt>Observed at</dt><dd><time dateTime={facts.observedUtc}>{new Date(facts.observedUtc).toLocaleString()}</time></dd>
    </dl>}
    {live && live.drift === true && <p role="status" className="notice">The observed image or revision differs from the last successful Packboat deployment on this target.</p>}
    {endpoint && servingJob && <PublishedRoutes key={servingJob.id} root={root} job={servingJob} endpoint={endpoint}/>}
    {endpoint && <a className="secondary justify-self-start" href={endpoint} target="_blank" rel="noreferrer">Open hosted endpoint</a>}
  </section>
}

function OperationDetails({ job }: { job: HostedOperation }) {
  const heading = useRef<HTMLHeadingElement>(null)
  useEffect(() => { heading.current?.focus({ preventScroll: true }) }, [job.id])
  return <section className="grid min-w-0 gap-2" aria-label="Deployment operation">
    <h3 ref={heading} tabIndex={-1} className="font-bold">Deployment operation</h3>
    <div><StatusBadge tone={job.status === 'Succeeded' ? 'success' : job.status === 'Failed' ? 'error' : 'neutral'}>{job.status}</StatusBadge></div>
    <dl className="harbor-facts">
      <dt>Operation ID</dt><dd><code>{job.id}</code></dd>
      <dt>Approved target</dt><dd><code>{job.target}</code></dd>
      <dt>Publication ID</dt><dd><code>{job.publicationId}</code></dd>
      <dt>Requested image</dt><dd><code>{job.image}</code></dd>
      <dt>Requested by</dt><dd>{job.actor} · <time dateTime={job.requestedUtc}>{new Date(job.requestedUtc).toLocaleString()}</time></dd>
      {job.completedUtc && <><dt>Completed</dt><dd><time dateTime={job.completedUtc}>{new Date(job.completedUtc).toLocaleString()}</time></dd></>}
      {job.revision && <><dt>Deployment revision</dt><dd><code>{job.revision}</code></dd></>}
    </dl>
    {job.error && <p className="notice" role="alert">{job.error}</p>}
  </section>
}

export function HostedBerthInspector({ root, token, hosted, owner, registry, route, navigate }: Props) {
  const conventional = route.view === 'hosted-deployment'
  const { inventory, error, refresh } = hosted
  const target = inventory?.target, operation = route.operation, harbor = route.harbor
  const requested = Boolean(harbor?.publication || harbor?.digest)
  const selection = useExactPublication(root, owner && inventory && !operation ? harbor?.publication : undefined, harbor?.digest)
  const candidate = selection.value?.proposed.candidate, destination = selection.value?.destination
  const job = operation && inventory?.operations.find(item => item.id === operation)
  function operationRoute(id: string): WorkspaceLocation {
    return { ...route, operation: id, harbor: { facility: 'hosted-berth', zoom: harbor?.zoom } }
  }
  const linkSource = job ? { id: job.publicationId, digest: job.digest } : operation ? undefined : candidate
  const content = <>
    <div className="pb-entity-heading"><EntityIcon kind="target" size={36}/>
      {conventional ? <h1>Hosted deployment</h1> : <div><p className="pb-kicker">Cloud runtime</p><h2>Hosted Berth</h2></div>}
    </div>
    {!owner ? <p role="status">Hosted deployment access requires an organization owner.</p> : <>
      {error && <p className="notice" role="alert">{error}</p>}
      {!inventory && !error && <p role="status">Reading hosted target…</p>}
      {inventory && (target ? <>
        <strong className="wrap-anywhere">{target.app}</strong>
        <p className="text-sm text-muted wrap-anywhere">{target.name} · {target.group} · {target.container}</p>
        <ProviderObservation root={root} hosted={hosted} job={job || undefined}/>
      </> : <p role="status">No hosted target is currently assigned to this project.</p>)}
      {operation ? job ? <OperationDetails job={job}/> : inventory && <p role="status">{error ? 'Could not check the selected deployment operation. Refresh the hosted target to retry.' :
          hosted.lookupPending ? 'Reading deployment operation…' : 'This deployment operation is unavailable in this project.'}</p> :
        inventory && requested && <section aria-label="Selected publication" className="grid min-w-0 gap-2">
          <h3 className="font-bold">Selected publication</h3>
          {candidate && destination ? <>
            <strong className="wrap-anywhere">{candidate.packageId} {candidate.version}</strong>
            <code className="text-sm wrap-anywhere">{candidate.digest}</code>
            {target && <DeploymentApproval key={candidate.id + target.id + destination} harbor={!conventional} root={root} token={token} hosted={hosted}
              candidate={{ id: candidate.id, image: destination + '@' + candidate.digest }} onQueued={id => navigate(operationRoute(id))}/>}
          </> : <p role="status">{selection.error || (selection.pending ? 'Reading the selected publication…' : 'The exact publication and digest are unavailable in this project.')}</p>}
        </section>}
      {linkSource && <div className="flex flex-wrap gap-2">
        <WorkspaceLink route={conventional ? { ...route, view:'candidates', operation:linkSource.id, harbor:undefined } :
          { ...route, operation: undefined, harbor: { facility: 'yard', publication: linkSource.id, digest: linkSource.digest } }}
          navigate={navigate} className="project-text-link">{conventional ? 'Open published candidate' : 'Open publication in Cargo Yard'}</WorkspaceLink>
        <WorkspaceLink route={{ view: 'blueprint', organization: route.organization, project: route.project, environment: route.environment,
          operation: linkSource.id, deployment: job ? job.id : undefined }} navigate={navigate} className="project-text-link">Open Blueprint</WorkspaceLink>
      </div>}
      {inventory && inventory.operations.length > 0 && <nav aria-label="Hosted deployment history" className="grid gap-2">
        <h3 className="font-bold">Deployment history</h3>
        <ul className="grid gap-2">{inventory.operations.map(item => <li key={item.id}>
          <WorkspaceLink route={operationRoute(item.id)} navigate={navigate} current={item.id === operation} className="project-text-link">
            {item.status} · {item.revision || item.id}
          </WorkspaceLink>
        </li>)}</ul>
      </nav>}
      {!conventional && !operation && !requested && target && registry && <WorkspaceLink route={{ ...route, operation: undefined, harbor: { facility: 'yard' } }}
        navigate={navigate} className="project-text-link">Choose a publication in Cargo Yard</WorkspaceLink>}
      <button type="button" className="secondary justify-self-start" onClick={() => { refresh(); selection.refresh() }}>Refresh hosted target</button>
    </>}
    {conventional && !linkSource && <WorkspaceLink route={{ ...route, view:'candidates', operation:harbor?.publication, harbor:undefined }}
      navigate={navigate} className="project-text-link">Back to candidates</WorkspaceLink>}
  </>
  return conventional
    ? <section aria-label="Hosted deployment" className="pb-panel placement-deployment-panel grid min-w-0 gap-4">{content}</section>
    : <aside aria-label="Hosted Berth" className="pb-inspector harbor-inspector harbor-hosted grid min-w-0">{content}</aside>
}
