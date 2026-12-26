import { useEffect, useState } from 'react'
import { request } from '../api'
import { Panel } from '../design/Primitives'
import { useSignalMotion } from '../design/HealthSignals'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import type { Edge } from './application'
import { azureBadge, ChangeDetails, ChangeState, changeAzure, ConfirmChange, postAzure, text, time, type Change } from './AzureChange'
import { azurePlace, azureVersion, type Application } from './azurePlaces'
import { azureRoute, copiesText, versionRoute, type VersionSummary } from './definitions'
import { ServiceGraph, type Layout, type Node } from './ServiceGraph'
import { imageKind, resourceKind } from './serviceKind'

type Problem = { service: string; state: 'Degraded' | 'Down'; reason?: string; version: number; sinceUtc: string; untilUtc?: string }
type Canvas = {
  version: number; services: { name: string; image: string; http: boolean }[]; resources: { name: string; kind: string }[]
  connections: { consumer: string; provider: string; variable?: string }[]; layout?: Layout
  liveUtc?: string; deployed: boolean; before?: { version: number; sinceUtc: string }; watchedUtc?: string; problems: Problem[]
}

const minute = 60000, hour = 60 * minute, day = 24 * hour
const count = (value: number, unit: string) => `${value} ${unit}${value === 1 ? '' : 's'}`
export function duration(ms: number) {
  if (ms < minute) return 'less than a minute'
  if (ms < hour) return count(Math.floor(ms / minute), 'minute')
  return ms < 2 * day ? count(Math.floor(ms / hour), 'hour') : count(Math.floor(ms / day), 'day')
}
const between = (from: string, to: string | number = Date.now()) => new Date(to).getTime() - new Date(from).getTime()
const names = (list: string[]) => list.join(', ').replace(/, ([^,]*)$/, ' and $1')

/** One application in one Azure environment, drawn as it was designed, with the health of each service. */
export function AzureOperate({ row, root, token, canManage, history, location, navigate, refresh }: {
  row: Application; root: string; token: string; canManage: boolean; history: VersionSummary[]
  location: (id?: string) => WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; refresh: () => void
}) {
  const [canvas, setCanvas] = useState<Canvas>()
  const [unread, setUnread] = useState('')
  const [chosen, choose] = useState<string>()
  const [confirm, setConfirm] = useState<Change>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const motion = useSignalMotion()
  const { operation, health, current, previous, busy } = row
  const url = `${root}/azure-applications/${row.environmentId}/${row.definitionId}`
  // The list is read all the time. The rest only changes with a check or a deployment.
  useEffect(() => {
    const abort = new AbortController()
    request<Canvas>(url, { signal: abort.signal }).then(value => { setCanvas(value); setUnread('') })
      .catch(reason => { if (!abort.signal.aborted) setUnread(text(reason)) })
    return () => abort.abort()
  }, [url, operation.id, operation.status, health?.checkedUtc, health?.state])

  const healths = new Map(health?.services.map(service => [service.service, service]))
  const steps = new Map(busy || !current ? operation.services.map(service => [service.service, service.state]) : [])
  const copies = new Map(current?.services.map(service => [service.name, service.copies]))
  function meta(service: string) {
    const known = healths.get(service)
    if (!known) return steps.get(service) ?? health?.state ?? 'Not running'
    return known.state + ' · ' + (known.state === 'Ready' ? copiesText(copies.get(service) ?? 1) : short(between(known.sinceUtc)))
  }
  const nodes: Node[] = canvas ? [...canvas.services.map(service => {
    const known = healths.get(service.name)
    return {
      id: service.name, name: service.name, image: service.image, kind: imageKind(service.image, service.http),
      warning: known?.state === 'Degraded', down: known?.state === 'Down' || steps.get(service.name) === 'Failed',
      meta: meta(service.name)
    }
  }), ...canvas.resources.map(resource => ({ id: resource.name, name: resource.name, image: resource.kind === 'postgresql' ? 'PostgreSQL' : resource.kind, kind: resourceKind(resource.kind), meta: 'Database' }))] : []
  const edges: Edge[] = canvas?.connections.map(link => ({ consumer: link.consumer, provider: link.provider, variable: link.variable ?? '', format: 'host', port: null })) ?? []
  const troubled = health?.services.find(service => service.state === 'Down') ?? health?.services.find(service => service.state === 'Degraded')
  const tab = chosen && (nodes.some(node => node.id === chosen) || edges.some((_, i) => chosen === 'link-' + i)) ? chosen : troubled?.service ?? nodes[0]?.id
  const selected = nodes.find(node => node.id === tab)
  const edge = tab?.startsWith('link-') && !selected ? edges[Number(tab.slice(5))] : undefined
  const trouble = tab ? healths.get(tab) : undefined
  const live = canvas?.liveUtc
  // Packboat can't know that a deployment caused it, but shortly after one, going back is the first thing to try.
  const suspect = !!live && !!canvas?.deployed && !!health?.services.some(service => service.state !== 'Ready' && between(live, service.sinceUtc) < hour)
  const manage = canManage && !busy && !!row.environment
  const problems = canvas?.problems ?? []
  const recent = problems.filter(problem => between(problem.untilUtc ?? problem.sinceUtc) < 7 * day || !problem.untilUtc)

  async function change(replace: boolean) {
    setPending(true)
    setError('')
    try {
      await postAzure(root, token, changeAzure(row, confirm!), { release: row.release, replace })
      setConfirm(undefined)
      refresh()
    } catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  const page = (id: string, label: string) => <WorkspaceLink className="pc-text" route={location(id)} navigate={navigate}>{label}</WorkspaceLink>

  return <article className="pa-detail pd-operate" aria-label={`${row.name} in ${row.environment ?? 'a removed environment'}`} data-signal-motion={motion.animate ? 'on' : 'off'}>
    {canvas ? <ServiceGraph nodes={nodes} edges={edges} layout={canvas.layout ?? undefined} selection={tab} select={choose} chooseEdge={i => choose('link-' + i)}/>
      : unread ? <p className="notice" role="alert">{unread}</p> : <p role="status">Loading services…</p>}
    <Panel>
      <div>
        <div className="pa-row"><h2>{azurePlace(row)} <span role="status">{azureBadge(row)}</span></h2></div>
        <small>{!!azureVersion(row) && `Version ${azureVersion(row)}`}{health?.checkedUtc && ` · Checked ${time(health.checkedUtc)}`}</small>
      </div>
      {confirm && manage ? <ConfirmChange key={confirm} row={row} action={confirm} pending={pending} change={replace => void change(replace)} cancel={() => { setConfirm(undefined); setError('') }}/>
        : (row.address || manage) && <div className="pa-actions">
          {manage && previous && <button className={suspect ? 'primary' : 'secondary'} onClick={() => setConfirm('rollback')}>Roll back to v{previous.version.version}</button>}
          {row.address && <a className={suspect && manage && previous ? 'secondary' : 'primary'} href={row.address} target="_blank" rel="noreferrer">Open app ↗</a>}
        </div>}
      {error && <p className="notice" role="alert">{error}</p>}
      {!troubled && <ChangeState row={row}/>}
      <div className="pa-inspector" aria-live="polite">
        {selected ? <div className="pa-facts">
          <h3>{selected.name} {trouble && badge(trouble.state)}</h3>
          {trouble?.reason && <strong>{trouble.reason}</strong>}
          {trouble && trouble.state !== 'Ready' && <p>Since {time(trouble.sinceUtc)}{live && canvas?.deployed && `, ${between(live, trouble.sinceUtc) < minute ? 'right' : duration(between(live, trouble.sinceUtc))} after v${current?.version.version} went live`}.
            {canvas?.before && live && ` Packboat saw no problem with v${canvas.before.version}, which ran for ${duration(between(canvas.before.sinceUtc, live))} before.`}</p>}
          <Links edges={edges} name={selected.name}/>
          {!healths.has(selected.name) && canvas?.resources.some(resource => resource.name === selected.name) && <small>Packboat doesn’t check the database server yet.</small>}
        </div> : edge && <div className="pa-facts">
          <h3>{edge.consumer} → {edge.provider}</h3>
          {edge.variable && <code>{edge.variable}</code>}
          <p>{healths.get(edge.provider)?.state === 'Down' ? `${edge.provider} is down, so ${edge.consumer} can’t use it.` : 'Packboat checks the services, not the connection itself.'}</p>
        </div>}
      </div>
      {/* What is wrong now comes before a change that failed earlier. */}
      {troubled && <ChangeState row={row}/>}
      {!!canvas?.watchedUtc && <section className="pa-history" aria-label="Problems">
        <h3>Last 7 days</h3>
        {recent.length ? <Problems rows={recent}/> : <p>No problems{between(canvas.watchedUtc) < 7 * day && ` since the first check, ${time(canvas.watchedUtc)}`}.</p>}
        {problems.length > recent.length && <details><summary>Earlier</summary><Problems rows={problems.filter(problem => !recent.includes(problem))}/></details>}
      </section>}
      {canManage && !!history.length && <section className="pa-history" aria-label="Versions">
        <h3>Versions</h3>
        <ul>{history.map(version => <li key={version.version} className="pa-row">
          {page(versionRoute(version), 'Version ' + version.version)}
          {version.version === current?.version.version && <strong>Running here</strong>}
          {manage && page(azureRoute(version, row.environmentId), version.version === current?.version.version ? 'Deploy again' : 'Deploy v' + version.version)}</li>)}</ul>
      </section>}
      <ChangeDetails row={row}/>
    </Panel>
    {manage && !confirm && <div className="pa-actions"><button className="secondary" onClick={() => setConfirm('remove')}>Remove from Azure…</button></div>}
  </article>
}

const short = (ms: number) => ms < minute ? 'now' : ms < hour ? Math.floor(ms / minute) + ' min' : ms < 2 * day ? Math.floor(ms / hour) + ' h' : Math.floor(ms / day) + ' days'

function Links({ edges, name }: { edges: Edge[]; name: string }) {
  const users = [...new Set(edges.filter(edge => edge.provider === name).map(edge => edge.consumer))]
  const uses = [...new Set(edges.filter(edge => edge.consumer === name).map(edge => edge.provider))]
  return <>{!!users.length && <p>Used by {names(users)}.</p>}{!!uses.length && <p>Uses {names(uses)}.</p>}</>
}

function Problems({ rows }: { rows: Problem[] }) {
  return <ul>{rows.map(row => <li key={row.service + row.sinceUtc}><strong>{row.service}</strong>{' '}
    <small>{row.state} {row.untilUtc ? `for ${duration(between(row.sinceUtc, row.untilUtc))}, ${time(row.sinceUtc)}` : `since ${time(row.sinceUtc)}`}, v{row.version}{row.reason && ` · ${row.reason}`}</small></li>)}</ul>
}
