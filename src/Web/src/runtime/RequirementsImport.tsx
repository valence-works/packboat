import { useState } from 'react'
import { request } from '../api'
import type { Change } from './ConnectionReview'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'

export function RequirementsImport({ initial, path, owner, token, name, reload }: {
  initial: Change; path: string; owner: boolean; token: string; name: string; reload: () => void
}) {
  const [change, setChange] = useState(initial)
  const [file, setFile] = useState<File>()
  const [busy, setBusy] = useState(false)
  const preview = change.state === 'preview'
  const deployed = change.state === 'deployed'
  const uncertain = change.state === 'unknown' || change.state === 'blocked'
  const shared = new Set(change.consumers?.map(item => item.proposed)).size === 1

  async function submit() {
    if (!file || busy || !owner) return
    if (!file.size || file.size > 16384) { setChange({state:'invalid'}); return }
    setBusy(true)
    try {
      const manifest = new TextDecoder('utf-8', { fatal:true, ignoreBOM:true }).decode(await file.arrayBuffer())
      const result = await request<Change>(path + (preview ? '/apply' : '/review'), {
        method:'POST', headers:{ 'X-CSRF':token, 'Content-Type':'application/json' },
        body: JSON.stringify({ manifest, review:change.review }),
      })
      setChange(result)
      if (result.state === 'deployed') setFile(undefined)
    } catch { setChange({state:preview ? 'unknown' : 'invalid'}) }
    finally { setBusy(false) }
  }

  return <section className="pb-panel placement-deployment-panel connection-review" aria-label="Application requirements">
    <PlacementDeploymentHeader name={name} step={preview ? 'review' : deployed ? 'receipt' : 'inputs'}
      title={preview ? 'Review deployment' : deployed ? 'Deployment receipt' : 'Import application requirements'}/>
    {uncertain ? <p role="alert">Deployment status is uncertain. Check the placement before trying again.</p>
      : deployed ? <p role="status">Packboat verified application readiness at deployment.</p>
      : preview ? <p>Packboat will initialize {shared ? 'one shared PostgreSQL database' : 'separate PostgreSQL databases'} and start the approved local image.</p>
      : !owner ? <p>An organization owner can import and deploy this application.</p>
      : <>
        <p>Choose <strong className="break-all">application-requirements.json</strong> from a verified Rivetline build. Packboat resolves the connections for this environment.</p>
        <label>Requirements file <input className="max-w-full" type="file" accept=".json,application/json" disabled={busy}
          onChange={event => { setFile(event.target.files?.[0]); setChange(initial) }}/></label>
        {file && <p className="break-all">Selected file · {file.name}</p>}
        {change.state === 'invalid' && <p role="alert">Cannot review these requirements. Check the approved image, manifest and PostgreSQL assignments. Use a JSON file up to 16 KiB.</p>}
        {change.state === 'stale' && <p role="alert">The review is out of date. Check the assignments and review again.</p>}
      </>}
    {change.consumers && <div className="placement-deployment-facts">{change.consumers.map(row => {
      const label = row.consumer.split('/').pop()!
      return <section key={row.consumer}>
        <h2>{label.charAt(0).toUpperCase() + label.slice(1)}</h2>
        <dl className="harbor-facts">
          <dt>Connection</dt><dd>{row.logical}</dd>
          <dt>PostgreSQL database</dt><dd><strong>{row.proposed}</strong></dd>
        </dl>
      </section>
    })}</div>}
    {change.imageDigest && <details className="placement-deployment-technical"><summary>Deployment details</summary>
      <dl className="harbor-facts"><dt>Image digest</dt><dd><code>{change.imageDigest}</code></dd></dl>
    </details>}
    <div className="flex flex-wrap gap-2">
      {deployed || uncertain ? <button className="secondary" onClick={reload}>Check status</button>
        : owner && <>
          <button className="primary" disabled={busy || !file} onClick={submit}>
            {preview ? 'Deploy application' : 'Review deployment'}
          </button>
          {file && <button className="secondary" disabled={busy} onClick={reload}>Cancel</button>}
        </>}
    </div>
    {busy && <p role="status">{preview ? 'Starting the application and checking readiness…' : 'Checking requirements…'}</p>}
  </section>
}
