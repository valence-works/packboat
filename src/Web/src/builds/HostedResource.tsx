import { useState } from 'react'
import { HttpError, request } from '../api'
import { describeCloudError, type HostedDeployments, type HostedRegistration, type HostedTarget } from './hostedDeployments'

type RegistrationReview = { id: string; organizationId: string; organizationName: string; target: HostedTarget; observedUtc: string; ticket: string }
const timestamp = (value: string) => <time dateTime={value}>{new Date(value).toLocaleString()}</time>

export function HostedResource({ root, token, target, hosted }: {
  root: string; token: string; target: HostedTarget; hosted: HostedDeployments
}) {
  const [review, setReview] = useState<RegistrationReview>()
  const [accepted, setAccepted] = useState<HostedRegistration>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const { registration, observation, registry } = hosted.inventory!
  const record = registration ?? accepted
  const observed = !hosted.error && observation && (observation.canRegister || observation.state !== 'Unavailable')
  const path = root + '/deployments/registration'

  async function submit(confirm?: RegistrationReview) {
    setBusy(true)
    setError('')
    const options = { method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
      body: confirm ? JSON.stringify(confirm) : undefined }
    try {
      if (confirm) {
        setAccepted(await request<HostedRegistration>(path, options))
        setReview(undefined)
        hosted.refresh()
      } else setReview(await request<RegistrationReview>(path + '/review', options))
    } catch (reason) {
      setError(describeCloudError(reason))
      if (reason instanceof HttpError && [401, 403, 404, 409].includes(reason.status)) setReview(undefined)
      hosted.refresh()
    } finally { setBusy(false) }
  }

  return <section className="grid gap-3 border-y border-line py-3" aria-label="Existing provider resource">
    <h3 className="font-semibold">Existing Container App</h3>
    <dl className="grid min-w-0 gap-2 text-sm wrap-anywhere">
      <div><dt className="font-semibold">Source</dt><dd>{record ? 'Registered with Packboat' : observed ? 'Discovered through provider observation' : 'Configured provider target'}</dd></div>
      <div><dt className="font-semibold">Lifecycle ownership</dt><dd>Externally managed Container App</dd></div>
      <div><dt className="font-semibold">Provider resource ID</dt><dd><code>{target.resourceId}</code></dd></div>
      <div><dt className="font-semibold">Provider observation</dt><dd>{hosted.error || !observation
        ? 'Current observation unavailable' : <>{observation.state === 'Unavailable'
          ? observation.canRegister ? 'Resource verified · runtime revision unavailable' : 'Current observation unavailable'
          : observation.state === 'Serving' ? 'Serving' : 'No confirmed serving revision'} · {timestamp(observation.observedUtc)}</>}</dd></div>
      {registry && <div><dt className="font-semibold">Registry</dt><dd>{registry.name} · {registry.provisioningOperationId
        ? 'Packboat-provisioned registry' : 'Registered registry connection'}</dd></div>}
      {record && <div><dt className="font-semibold">Local registration</dt>
        <dd>{record.actor} · {timestamp(record.registeredUtc)} · <code>{record.id}</code></dd></div>}
    </dl>
    {record && <div><button type="button" className="secondary" onClick={hosted.refresh}>Refresh provider observation</button></div>}
    {error && <p className="notice" role="alert">{error}</p>}
    {!record && (review ? <div role="region" aria-label="Registration review" className="grid gap-2 rounded-lg border border-line p-3">
      <h4 className="font-semibold">Review Container App registration</h4>
      <p>Register <strong>{review.target.app}</strong> in <strong>{review.organizationName}</strong> using {review.target.name}.
        Packboat will save a local reference. Your cloud team keeps its existing lifecycle ownership.</p>
      <code className="text-sm wrap-anywhere">{review.target.resourceId}</code>
      <p className="text-sm">Verified {timestamp(review.observedUtc)}</p>
      <div className="flex flex-wrap gap-2">
        <button type="button" className="primary" disabled={busy} onClick={() => void submit(review)}>Confirm local registration</button>
        <button type="button" className="secondary" disabled={busy} onClick={() => { setReview(undefined); setError('') }}>Cancel registration</button>
      </div>
    </div> : <div className="flex flex-wrap items-center gap-2">
      <button type="button" className="secondary" disabled={busy || !observed || !observation?.canRegister} onClick={() => void submit()}>Review resource registration</button>
      <button type="button" className="secondary" disabled={busy} onClick={hosted.refresh}>Refresh provider observation</button>
      {!observation?.canRegister && <span className="text-sm text-muted">Registration requires a verified, settled provider resource.</span>}
    </div>)}
    {busy && <p role="status">{review ? 'Confirming registration…' : 'Reading provider resource…'}</p>}
  </section>
}
