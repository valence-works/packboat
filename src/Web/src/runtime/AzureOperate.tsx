import { useEffect, useState } from 'react'
import { request } from '../api'
import { Panel } from '../design/Primitives'
import { useSignalMotion } from '../design/HealthSignals'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import type { Edge } from './application'
import { azureBadge, ChangeDetails, ChangeState, changeAzure, ConfirmChange, earlier, postAzure, text, time, type Change } from './AzureChange'
import { azurePlace, azureVersion, type Application } from './azurePlaces'
import { azureRoute, copiesText, versionRoute, type VersionSummary } from './definitions'
import { ServiceGraph, type Layout, type Node } from './ServiceGraph'
import { imageKind, resourceKind } from './serviceKind'

type Problem = { service: string; state: 'Degraded' | 'Down'; reason?: string; version: number; sinceUtc: string; untilUtc?: string }
type Canvas = {
  version: number; services: { name: string; image: string; http: boolean }[]; resources: { name: string; kind: string }[]
  connections: { consumer: string; provider: string; variable?: string }[]; layout?: Layout
  liveUtc?: string; deployed: boolean; suspect: boolean; before?: { version: number; sinceUtc: string }; watchedUtc?: string; missedMinutes: number; problems: Problem[]
  troubles: { service: string; sinceUtc: string; found: boolean; already: boolean }[]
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
  const [asked, setAsked] = useState<{ action: Change; release: string; operation: string }>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const motion = useSignalMotion()
  const { operation, health, current, previous, busy } = row
  const url = `${root}/azure-applications/${row.environmentId}/${row.definitionId}`
  // The list is read all the time. The rest only changes with a check or a deployment.
  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const read = () => void request<Canvas>(url, { signal: abort.signal }).then(value => { setCanvas(value); setUnread('') }).catch(reason => {
      if (abort.signal.aborted) return
      setUnread(text(reason))
      timer = setTimeout(read, 5000)
    })
    read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, operation.id, operation.status, health?.checkedUtc, health?.state])

  const healths = new Map(health?.services.map(service => [service.service, service]))
  const steps = new Map(busy || !current ? operation.services.map(service => [service.service, service.state]) : [])
  const copies = new Map(current?.services.map(service => [service.name, service.copies]))
  const troubles = new Map(canvas?.troubles.map(trouble => [trouble.service, trouble]))
  const since = (service: string) => troubles.has(service) ? short(between(troubles.get(service)!.sinceUtc)) : 'now'
  function meta(service: string) {
    const known = healths.get(service)
    if (!known) return steps.get(service) ?? health?.state ?? 'Not running'
    return known.state + ' · ' + (known.state === 'Ready' ? copiesText(copies.get(service) ?? 1) : since(service))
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
  const state = tab ? healths.get(tab) : undefined
  const trouble = state && state.state !== 'Ready' ? troubles.get(state.service) : undefined
  // Packboat can't know that a deployment caused it, but shortly after one, going back is the first thing to try.
  const suspect = !!canvas?.suspect && !!troubled
  const manage = canManage && !busy && !!row.environment
  // The question is about what ran when it was asked. A change by somebody else takes it away.
  const confirm = manage && asked?.release === row.release && asked.operation === operation.id ? asked.action : undefined
  const ask = (action: Change) => setAsked({ action, release: row.release, operation: operation.id })
  const problems = canvas?.problems ?? []
  const recent = problems.filter(problem => between(problem.untilUtc ?? problem.sinceUtc) < 7 * day || !problem.untilUtc)

  async function change(replace: boolean) {
    setPending(true)
    setError('')
    try {
      await postAzure(root, token, changeAzure(row, asked!.action), { release: asked!.release, replace })
      setAsked(undefined)
      refresh()
    } catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  const page = (id: string, label: string) => <WorkspaceLink className="pc-text" route={location(id)} navigate={navigate}>{label}</WorkspaceLink>

  return <article className="pa-detail pd-operate" aria-label={`${row.name} in ${row.environment ?? 'a removed environment'}`} data-signal-motion={motion.animate ? 'on' : 'off'}>
    {canvas ? <ServiceGraph nodes={nodes} edges={edges} layout={canvas.layout ?? undefined} selection={tab} select={choose} chooseEdge={i => choose('link-' + i)}/>
      : <p role="status">{unread ? 'The services could not be read. Trying again…' : 'Loading services…'}</p>}
    <Panel>
      <div>
        <div className="pa-row"><h2>{azurePlace(row)} <span role="status">{azureBadge(row)}</span></h2></div>
        <small>{!!azureVersion(row) && `Version ${azureVersion(row)}`}{health?.checkedUtc && ` · Checked ${time(health.checkedUtc)}`}</small>
      </div>
      {confirm ? <ConfirmChange key={confirm} row={row} action={confirm} pending={pending} change={replace => void change(replace)} cancel={() => { setAsked(undefined); setError('') }}/>
        : (row.address || manage) && <div className="pa-actions">
          {manage && previous && <button className={suspect ? 'primary' : 'secondary'} onClick={() => ask('rollback')}>Roll back to {earlier(row)}</button>}
          {row.address && <a className={suspect && manage && previous ? 'secondary' : 'primary'} href={row.address} target="_blank" rel="noreferrer">Open app ↗</a>}
        </div>}
      {error && <p className="notice" role="alert">{error}</p>}
      {canvas && unread && <p className="notice" role="status">{unread} The history can be out of date. Trying again…</p>}
      {!troubled && <ChangeState row={row}/>}
      <div className="pa-inspector" aria-live="polite">
        {selected ? <div className="pa-facts">
          <h3>{selected.name} {state && badge(state.state)}</h3>
          {state?.reason && <strong>{state.reason}</strong>}
          {trouble && <p>{story(row, canvas!, trouble)}</p>}
          <Links edges={edges} name={selected.name}/>
          {!healths.has(selected.name) && canvas?.resources.some(resource => resource.name === selected.name) && <small>Packboat doesn’t check the database server yet.</small>}
        </div> : edge && <div className="pa-facts">
          <h3>{edge.consumer} → {edge.provider}</h3>
          {edge.variable && <code>{edge.variable}</code>}
          <p>{nodes.some(node => node.name === edge.provider && node.down) ? `${edge.provider} is down, so ${edge.consumer} can’t use it.` : 'Packboat checks the services, not the connection itself.'}</p>
        </div>}
      </div>
      {/* What is wrong now comes before a change that failed earlier. */}
      {troubled && <ChangeState row={row}/>}
      {!!canvas?.watchedUtc && <section className="pa-history" aria-label="Problems">
        <h3>Last 7 days</h3>
        {recent.length ? <Problems rows={recent} now={healths}/> : <p>No problems seen{between(canvas.watchedUtc) < 7 * day && ` since the first check, ${time(canvas.watchedUtc)}`}.</p>}
        {canvas.missedMinutes > 0 && <small>Packboat didn’t check for {duration(canvas.missedMinutes * minute)} of this time.</small>}
        {problems.length > recent.length && <details><summary>Earlier</summary><Problems rows={problems.filter(problem => !recent.includes(problem))} now={healths}/></details>}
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
    {manage && !confirm && <div className="pa-actions"><button className="secondary" onClick={() => ask('remove')}>Remove from Azure…</button></div>}
  </article>
}

const short = (ms: number) => ms < minute ? 'now' : ms < hour ? Math.floor(ms / minute) + ' min' : ms < 2 * day ? Math.floor(ms / hour) + ' h' : Math.floor(ms / day) + ' days'

function Links({ edges, name }: { edges: Edge[]; name: string }) {
  const users = [...new Set(edges.filter(edge => edge.provider === name).map(edge => edge.consumer))]
  const uses = [...new Set(edges.filter(edge => edge.consumer === name).map(edge => edge.provider))]
  return <>{!!users.length && <p>Used by {names(users)}.</p>}{!!uses.length && <p>Uses {names(uses)}.</p>}</>
}

function Problems({ rows, now }: { rows: Problem[]; now: Map<string, { state: string }> }) {
  return <ul>{rows.map(row => <li key={row.service + row.sinceUtc}><strong>{row.service}</strong>{' '}
    <small>{row.untilUtc ? `${row.state} for ${duration(between(row.sinceUtc, row.untilUtc))}, ${time(row.sinceUtc)}` : `${now.get(row.service)?.state ?? row.state} since ${time(row.sinceUtc)}`}, v{row.version}{row.reason && ` · ${row.reason}`}</small></li>)}</ul>
}

/** Since when a service has trouble, and what Packboat saw around the last deployment. It never says that one caused the other. */
function story(row: Application, { liveUtc, deployed, before }: Canvas, { sinceUtc, found, already }: Canvas['troubles'][number]) {
  const again = row.previous?.version.version === row.current?.version.version
  const late = liveUtc ? between(liveUtc, sinceUtc) : 0
  const after = liveUtc && deployed ? `, ${late < 2 * minute ? 'right' : duration(late)} after ${again ? 'the last deployment' : `v${row.current?.version.version} went live`}` : ''
  const name = earlier(row).replace(/^the/, 'The')
  return `${found ? 'Found at' : 'Since'} ${time(sinceUtc)}${after}.` + (already && row.previous ? ` ${name} had problems with it too.`
    : before && liveUtc && row.previous && between(before.sinceUtc, liveUtc) > 5 * minute ? ` Packboat saw no problem with ${earlier(row)} in the ${duration(between(before.sinceUtc, liveUtc))} before.` : '')
}
