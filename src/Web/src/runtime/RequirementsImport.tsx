import { ServiceInputs, type ServiceMetadata } from './ServiceInputs'
import { useState } from 'react'
import { request } from '../api'
import type { Change } from './ConnectionReview'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'

export function RequirementsImport({ initial, path, owner, token, name, reload, selection, status }: {
  selection?:{metadata:ServiceMetadata;file:File}; status?:()=>void
  initial: Change; path: string; owner: boolean; token: string; name: string; reload: () => void
}) {
  const [change, setChange] = useState(initial)
  const [file, setFile] = useState<File | undefined>(selection?.file)
  const options = initial.options
  const [build, setBuild] = useState(options?.builds[0]?.id ?? '')
  const [database, setDatabase] = useState(options?.databases[0]?.id ?? '')
  const selected = options ? !!(build && database) : !!file
  const [busy, setBusy] = useState(false)
  const preview = change.state === 'preview'
  const deployed = change.state === 'deployed'
  const uncertain = change.state === 'unknown' || change.state === 'blocked'
  const shared = new Set(change.consumers?.map(item => item.proposed)).size === 1

  async function submit() {
    if (!selected || busy || !owner) return
    if (file && (!file.size || file.size > 16384)) { setChange({state:'invalid'}); return }
    setBusy(true)
    try {
      const manifest = file ? new TextDecoder('utf-8', { fatal:true, ignoreBOM:true }).decode(await file.arrayBuffer()) : undefined
      const result = await request<Change>(path + (preview ? '/apply' : '/review'), {
        method:'POST', headers:{ 'X-CSRF':token, 'Content-Type':'application/json' },
        body: JSON.stringify({ manifest, selection:options ? { build, database } : undefined, review:change.review }),
      })
      setChange(result)
      if (result.state === 'deployed') setFile(undefined)
    } catch { setChange({state:preview ? 'unknown' : 'invalid'}) }
    finally { setBusy(false) }
  }

  return <section className="pb-panel placement-deployment-panel connection-review" aria-label="Application requirements">
    <PlacementDeploymentHeader name={name} step={preview ? 'review' : deployed ? 'receipt' : 'inputs'}
      title={preview ? 'Review deployment' : deployed ? 'Deployment receipt' : options ? 'Import from Rivetline' : 'Import application requirements'}/>
    {uncertain ? <p role="alert">Deployment status is uncertain. Check the placement before trying again.</p>
      : deployed ? <p role="status">{change.build
        ? change.ready ? 'Application ready. The running application passed its readiness check.' : 'Readiness could not be confirmed. Check the local application and database.'
        : 'Packboat verified application readiness at deployment.'}</p>
      : preview ? <p>{options && 'Packboat will download and verify the image archive. '}Packboat will initialize {shared ? 'one shared PostgreSQL database' : 'separate PostgreSQL databases'} and start the approved local image.</p>
      : !owner ? <p>An organization owner can import and deploy this application.</p>
      : <>
        {options ? <>
          <p>Choose a verified build and a database for this environment. <a className="underline" href={options.recipeUrl} target="_blank" rel="noreferrer">Open recipe in Rivetline ↗</a></p>
          <div className="placement-deployment-facts registry-image-fields">
          {options.offline ? <p role="alert">Rivetline Studio is unavailable. Reconnect and refresh builds.</p>
            : !options.builds.length ? <p role="status">Build the approved recipe in Studio, then refresh builds.</p>
            : <label>Verified build
                <select disabled={busy} value={build} onChange={event => { setBuild(event.target.value); setChange(initial) }}>
                  {options.builds.map(b => <option key={b.id} value={b.id}>{new Date(b.createdAt).toLocaleString()} · {b.id.slice(0,8)}</option>)}
                </select>
              </label>}
          {!options.databases.length ? <p role="alert">No PostgreSQL databases are assigned to this environment.</p>
            : <label>PostgreSQL database
                <select disabled={busy} value={database} onChange={event => { setDatabase(event.target.value); setChange(initial) }}>
                  {options.databases.map(d => <option key={d.id} value={d.id}>{d.name}</option>)}
                </select>
              </label>}
          </div>
          <p className="mb-3">Workflows and Decisions will share the selected database. Packboat checks that it’s empty during review.</p>
        </> : selection ? <p>Selected file · {selection.file.name}</p> : <>
          <p>Choose <strong className="break-all">application-requirements.json</strong> from a verified Rivetline build. Packboat resolves the connections for this environment.</p>
          <label>Requirements file <input className="max-w-full" type="file" accept=".json,application/json" disabled={busy}
          onChange={event => { setFile(event.target.files?.[0]); setChange(initial) }}/></label>
          {file && <p className="break-all">Selected file · {file.name}</p>}
        </>}
        {change.state === 'invalid' && <p role="alert">Cannot review these requirements. {options ? 'Refresh builds and choose an available empty database.' : 'Check the approved image, manifest and PostgreSQL assignments. Use a JSON file up to 16 KiB.'}</p>}
        {change.state === 'download-failed' && <p role="alert">The image could not be verified and loaded. Check Studio and Docker, then review again.</p>}
        {change.state === 'stale' && <p role="alert">The review is out of date. Check the assignments and review again.</p>}
      </>}
    {(change.metadata || selection) && <ServiceInputs metadata={change.metadata ?? selection!.metadata}/>}
    {change.build && <p>Rivetline build <code>{change.build.slice(0,8)}</code></p>}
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
      <dl className="harbor-facts">{change.build && <><dt>Build ID</dt><dd><code>{change.build}</code></dd></>}<dt>Image digest</dt><dd><code>{change.imageDigest}</code></dd></dl>
    </details>}
    <div className="flex flex-wrap gap-2">
      {deployed || uncertain ? <button className="secondary" onClick={status ?? reload}>{change.build ? 'Check readiness' : 'Check status'}</button>
        : owner && <>
          <button className="primary" disabled={busy || !selected} onClick={submit}>
            {preview ? 'Deploy application' : 'Review deployment'}
          </button>
          {options && !preview && <button className="secondary" disabled={busy} onClick={reload}>Refresh builds</button>}
          {(file || preview) && <button className="secondary" disabled={busy} onClick={reload}>Cancel</button>}
        </>}
    </div>
    {busy && <p role="status">{preview ? options ? 'Importing the image, starting the application and checking readiness…' : 'Starting the application and checking readiness…' : 'Checking requirements…'}</p>}
  </section>
}
