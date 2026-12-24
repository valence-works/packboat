import { RequirementsImport } from './RequirementsImport'
import { useEffect, useState } from 'react'
import { request } from '../api'
import { StatusBadge } from '../design/Primitives'
import { PlacementDeploymentHeader } from './PlacementDeploymentHeader'

export type Change = {
  metadata?:import('./ServiceInputs').ServiceMetadata
  state: 'available' | 'review' | 'stale' | 'blocked' | 'unknown' | 'recovered' | 'current' | 'applied' | 'import' | 'preview' | 'invalid' | 'deployed' | 'download-failed'
  consumers?: { consumer: string; current: string; proposed: string; logical?: string }[]
  imageDigest?: string
  review?: string
  options?: { recipeUrl: string; offline: boolean; builds: { id: string; createdAt: string }[]; databases: { id: string; name: string }[] }
  build?: string
  ready?: boolean
}

export function ConnectionReview({ base, token, owner, application, environment }: {
  base: string; token: string; owner: boolean; application: string; environment: string
}) {
  const [change, setChange] = useState<Change>()
  const [busy, setBusy] = useState<'review' | 'apply'>()
  const [refresh, setRefresh] = useState(0)
  const path = base + '/connection-change'
  useEffect(() => {
    const controller = new AbortController()
    setChange(undefined)
    request<Change>(path, { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setChange(value)
    }).catch(() => {
      if (!controller.signal.aborted) setChange({state:'unknown'})
    })
    return () => controller.abort()
  }, [path, refresh])

  if (!change) return <p role="status">Checking deployment connections…</p>
  const {state, consumers, imageDigest} = change
  if (state === 'import' || state === 'deployed') return <RequirementsImport
    initial={change} path={path} owner={owner} token={token} name={[application,environment,'Local Docker'].join(' · ')}
    reload={() => setRefresh(x => x+1)}/>
  const reviewing = state === 'review'
  const done = state === 'applied' || state === 'current'
  const blocked = state === 'blocked' || state === 'unknown'

  async function submit(action: 'review' | 'apply') {
    if (busy || !owner || (action === 'apply' && !change?.review)) return
    setBusy(action)
    try {
      setChange(await request<Change>(path + '/' + action, {
        method:'POST', headers:{ 'X-CSRF':token, 'Content-Type':'application/json' },
        body: JSON.stringify({ review: action === 'apply' ? change?.review : null }),
      }))
    } catch { setChange({state:'unknown'}) }
    finally { setBusy(undefined) }
  }

  return <section className="pb-panel placement-deployment-panel connection-review" aria-label="Deployment connections">
    <PlacementDeploymentHeader title={reviewing ? 'Review connection change' : 'Deployment connections'}
      name={[application,environment,'Local Docker'].filter(Boolean).join(' · ')} step={reviewing ? 'review' : 'receipt'} recordId={state}/>
    {state === 'stale' && <p className="notice" role="alert">This review has expired. Nothing was applied. Review the latest assignments to continue.</p>}
    {state === 'recovered' && <p className="notice" role="alert">The replacement failed. Packboat restored the previous deployment and verified readiness. Check the destination before reviewing again.</p>}
    {state === 'applied' && <p role="status">Connection change applied. The replacement is ready.</p>}
    {state === 'current' && <p role="status">The deployment uses the proposed connections.</p>}
    {blocked && <p role="alert">{state === 'blocked'
      ? 'Packboat could not validate the proposed connections. Ask the local operator to check the placement and database assignments.'
      : 'Deployment status is uncertain. Check again or ask the local operator to inspect the running application before retrying.'}</p>}
    {state === 'available' && <p>A PostgreSQL connection change is available for review.</p>}
    {consumers && <div className="placement-deployment-facts">{consumers.map(item => {
      const changed = item.current !== item.proposed
      const name = item.consumer.split('/').pop()!
      return <section key={item.consumer}>
        <div className="flex items-center justify-between flex-wrap gap-2">
          <h2>{name.charAt(0).toUpperCase() + name.slice(1)}</h2>
          {reviewing && <StatusBadge tone={changed ? 'warning' : 'neutral'}>{changed ? 'Will change' : 'Unchanged'}</StatusBadge>}
        </div>
        <dl className="harbor-facts">
          <dt>Current</dt><dd>{done ? item.proposed : item.current}</dd>
          {reviewing && changed && <><dt>Proposed</dt><dd><strong>{item.proposed}</strong></dd></>}
        </dl>
      </section>
    })}</div>}
    {reviewing && <section className="connection-recovery">
      <h2>Restart and recovery</h2>
      <p>The whole application will briefly stop. Packboat will start the same image with the new connection.</p>
      <p>If startup fails, Packboat will restart the previous container and check readiness. It cannot copy data or undo database writes. Make sure the destination is prepared.</p>
    </section>}
    {imageDigest && <details className="placement-deployment-technical"><summary>Deployment details</summary>
      <dl className="harbor-facts"><dt>Image digest</dt><dd><code>{imageDigest}</code></dd>
        {consumers?.map(item => <div className="contents" key={item.consumer}><dt>Consumer</dt><dd>{item.consumer}</dd></div>)}</dl>
    </details>}
    <div className="flex flex-wrap gap-2">
      {blocked || done ? <button className="secondary" onClick={() => setRefresh(x => x+1)}>Check status</button>
        : !owner ? <p>An organization owner can review and apply this change.</p>
        : reviewing ? <>
          <button className="primary" disabled={!!busy} onClick={() => submit('apply')}>{busy ? 'Applying change…' : 'Apply and restart'}</button>
          <button className="secondary" disabled={!!busy} onClick={() => setRefresh(x => x+1)}>Cancel</button>
        </> : <button className="primary" disabled={!!busy} onClick={() => submit('review')}>
          {busy ? 'Checking connections…' : state === 'available' ? 'Review change' : 'Review again'}</button>}
    </div>
    {busy === 'apply' && <p role="status">Waiting for the application to become ready. Recovery runs automatically if startup fails.</p>}
  </section>
}
