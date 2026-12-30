import { useEffect, useState } from 'react'
import { request } from '../api'
import { EntityIcon } from '../design/Primitives'
import { useSignalMotion } from '../design/HealthSignals'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import type { Edge } from './application'
import { azureBadge, ChangeDetails, ChangeState, changeAzure, ConfirmChange, earlier, names, text, time, type Change } from './AzureChange'
import { between, duration, minute, Versions, Week, type Blank, type Problem } from './AzureHistory'
import { AzureMail } from './AzureMail'
import { azureVersion, type Application } from './azurePlaces'
import { operateRoute, copiesText, type VersionSummary } from './definitions'
import { OutputDrawer, useDeployOutput } from './DeployOutput'
import { stepsOf } from './AzureProgress'
import { ServiceGraph, type Layout, type Node } from './ServiceGraph'
import { imageKind, resourceKind } from './serviceKind'

type Canvas = {
  release: string // what ran when this was read
  nowUtc: string; version: number; services: { name: string; image: string; http: boolean }[]; resources: { name: string; kind: string }[]
  connections: { consumer: string; provider: string; variable?: string }[]; layout?: Layout
  liveUtc?: string; deployed: boolean; suspect: boolean; before?: { version: number; sinceUtc: string }; watchedUtc?: string; unwatched: Blank[]; problems: Problem[]
  troubles: { service: string; sinceUtc: string; found: boolean; already: boolean }[]
}

// The worker calls the server that all applications in an environment share by this name.
const databaseServer = 'database server'

/** One application in one Azure environment, drawn as it was designed, with the health of each service. */
export function AzureOperate({ row, root, organization, token, canManage, history, location, navigate, refresh }: {
  row: Application; root: string; organization: string; token: string; canManage: boolean; history: VersionSummary[]
  location: (id?: string) => WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; refresh: () => void
}) {
  const [canvas, setCanvas] = useState<Canvas>()
  const [unread, setUnread] = useState('')
  const [chosen, choose] = useState<string>()
  const [asked, setAsked] = useState<{ action: Change; release: string; operation: string; from: string }>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const motion = useSignalMotion()
  const { operation, health, current, previous, busy } = row
  const url = `${root}/azure-applications/${row.environmentId}/${row.definitionId}`
  // The list is read all the time. The rest only changes with a check or a deployment, or because the checks stopped.
  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const read = () => void request<Canvas>(url, { signal: abort.signal }).then(value => {
      setCanvas({ ...value, release: row.release })
      setUnread('')
      timer = setTimeout(read, 5 * minute)
    }).catch(reason => {
      if (abort.signal.aborted) return
      setUnread(text(reason))
      timer = setTimeout(read, 5000)
    })
    read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, operation.id, operation.status, health?.checkedUtc, health?.state])

  const healths = new Map(health?.services.map(service => [service.service, service]))
  const steps = busy || !current ? stepsOf(row) : undefined
  const copies = new Map(current?.services.map(service => [service.name, service.copies]))
  const troubles = new Map(canvas?.troubles.map(trouble => [trouble.service, trouble]))
  function meta(service: string) {
    const known = healths.get(service)
    if (!known) return health?.state ?? (busy ? 'Waiting' : 'Not running')
    return known.state + (known.state === 'Ready' ? ' · ' + copiesText(copies.get(service) ?? 1) : '')
  }
  const server = healths.get(databaseServer)
  const isDatabase = (name?: string) => !!canvas?.resources.some(resource => resource.name === name)
  const nodes: Node[] = canvas ? [...canvas.services.map(service => {
    const known = healths.get(service.name)
    return {
      id: service.name, name: service.name, image: service.image, kind: imageKind(service.image, service.http),
      warning: known?.state === 'Degraded', down: known?.state === 'Down' || steps?.get(service.name)?.tone === 'bad',
      meta: meta(service.name), step: steps?.get(service.name)
    }
  }), ...canvas.resources.map(resource => ({
    id: resource.name, name: resource.name, image: resource.kind === 'postgresql' ? 'PostgreSQL' : resource.kind, kind: resourceKind(resource.kind),
    warning: server?.state === 'Degraded', down: server?.state === 'Down', meta: server?.state ?? (health && health.state !== 'Ready' ? health.state : 'Database')
  }))] : []
  const edges: Edge[] = canvas?.connections.map(link => ({ consumer: link.consumer, provider: link.provider, variable: link.variable ?? '', format: 'host', port: null })) ?? []
  // Without the database server, the services that use it fail too. So that one comes first.
  const worst = (state: string) => health?.services.find(service => service.state === state)
  const troubled = server && server.state !== 'Ready' ? server : worst('Down') ?? worst('Degraded')
  const tab = chosen && (nodes.some(node => node.id === chosen) || edges.some((_, i) => chosen === 'link-' + i)) ? chosen : (troubled?.service === databaseServer ? canvas?.resources[0]?.name : troubled?.service) ?? nodes[0]?.id
  const selected = nodes.find(node => node.id === tab)
  const edge = tab?.startsWith('link-') && !selected ? edges[Number(tab.slice(5))] : undefined
  const state = isDatabase(tab) ? server : tab ? healths.get(tab) : undefined
  const trouble = state && state.state !== 'Ready' ? troubles.get(state.service) : undefined
  // Packboat can't know that a deployment caused it, but shortly after one, going back is the first thing to try.
  const suspect = canvas?.release === row.release && canvas.suspect && !!troubled && troubled !== server
  const manage = canManage && !busy && !!row.environmentShortName && !!row.environment
  // The question is about what ran when it was asked. A change by somebody else takes it away.
  const confirm = manage && asked?.release === row.release && asked.operation === operation.id ? asked.action : undefined
  const ask = (action: Change) => { setError(''); setAsked({ action, release: row.release, operation: operation.id, from: row.broughtBy }) }
  useEffect(() => setError(''), [row.release, operation.id])
  const urgent = manage && !!previous && suspect
  // Only people who may deploy can read it.
  const output = useDeployOutput(root, canManage ? row : undefined, nodes.filter(node => isDatabase(node.name) || row.operation.services.some(service => service.service === node.name)))
  // The marked block and the open output are about the same service.
  function inspect(id: string) {
    choose(id)
    if (output.open && output.blocks.some(block => block.name === id)) output.pick(id)
  }
  const changes = <ChangeState row={row} picked={output.open ? output.service : undefined} pick={output.row && (name => { choose(name); output.press(name) })}/>

  async function change(replace: boolean) {
    setPending(true)
    setError('')
    // Stay with this environment, also when the page picked it. Afterwards it tells what is still there.
    if (asked!.action === 'remove') navigate(location(operateRoute(row.definitionId, row.environmentId)))
    try {
      await changeAzure({ token, organization }, row.shortName, row.environmentShortName!, asked!.action, { from: asked!.from, replace })
      setAsked(undefined)
      refresh()
    } catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }

  return <article className="pa-detail pd-azure" aria-label={`${row.name} in ${row.environment ?? 'a removed environment'}`} data-signal-motion={motion.animate ? 'on' : 'off'}>
    <div className="pc-board">
      {canvas ? <ServiceGraph nodes={nodes} edges={edges} layout={canvas.layout ?? undefined} selection={tab} select={inspect} chooseEdge={i => choose('link-' + i)}/>
        : <p role="status">{unread ? 'The services could not be read. Trying again…' : 'Loading services…'}</p>}
      <OutputDrawer of={{ ...output, pick: name => { choose(name); output.pick(name) } }}/>
    </div>
    <section className="pd-side" aria-label="How it runs">
      <div className="pd-head"><EntityIcon kind="environment" size={36}/>
        <div><small>Environment · Azure</small><h2>{row.environment ?? 'Removed environment'} <span role="status">{azureBadge(row)}</span></h2></div>
        <small>{!!azureVersion(row) && `Version ${azureVersion(row)}`}{health?.checkedUtc && ` · Checked ${time(health.checkedUtc)}`}</small>
      </div>
      {confirm ? <ConfirmChange key={confirm} row={row} action={confirm} pending={pending} change={replace => void change(replace)} cancel={() => {
        setAsked(undefined)
        setError('')
        // The button that asked is back.
        requestAnimationFrame(() => document.querySelector<HTMLElement>(`[data-ask=${confirm}]`)?.focus())
      }}/>
        : (row.address || urgent) && <div className="pa-actions">
          {urgent && <button className="primary" data-ask="rollback" onClick={() => ask('rollback')}>Roll back to {earlier(row)}</button>}
          {row.address && <><a className={urgent ? 'secondary' : 'primary'} href={row.firstPage} target="_blank" rel="noreferrer">Open app ↗</a><small>{new URL(row.address).host}</small></>}
        </div>}
      {error && <p className="notice" role="alert">{error}</p>}
      {canvas && unread && <p className="notice" role="status">{unread} The history can be out of date. Trying again…</p>}
      {!troubled && changes}
      <div className="pa-inspector" aria-live="polite">
        {selected ? <div className="pa-facts">
          <h3>{selected.name} {state && badge(state.state)}</h3>
          {state?.reason && <strong>{state.reason}</strong>}
          {state?.uncounted && <small>{state.countedUtc ? `Azure hasn’t said how many requests failed since ${time(state.countedUtc)}.` : 'Azure doesn’t say how many requests failed.'}</small>}
          {trouble && <p>{story(row, canvas!, trouble)}</p>}
          <Links edges={edges} name={selected.name}/>
          {isDatabase(selected.name) && <small>One database server serves every application in {row.environment ?? 'this environment'}.</small>}
        </div> : edge && <div className="pa-facts">
          <h3>{edge.consumer} → {edge.provider}</h3>
          {edge.variable && <code>{edge.variable}</code>}
          <p>{nodes.some(node => node.name === edge.provider && node.down) ? `${edge.provider} is down, so ${edge.consumer} can’t use it.` : 'Packboat checks the services, not the connection itself.'}</p>
        </div>}
      </div>
      {/* What is wrong now comes before a change that failed earlier. */}
      {troubled && changes}
      {!!canvas?.watchedUtc && <Week nowUtc={canvas.nowUtc} problems={canvas.problems} watchedUtc={canvas.watchedUtc} unwatched={canvas.unwatched}/>}
      {canManage && !!current && <AzureMail row={row} root={root} token={token}/>}
      {canManage && <Versions row={row} history={history} liveUtc={canvas?.release === row.release ? canvas.liveUtc : undefined} manage={manage} back={manage && previous && !urgent && !confirm ? () => ask('rollback') : undefined}
        location={location} navigate={navigate}/>}
      <ChangeDetails row={row} title={manage ? 'Details and removal' : 'Details'}>
        {manage && !confirm && <button className="secondary" data-ask="remove" onClick={() => ask('remove')}>Remove from Azure…</button>}</ChangeDetails>
    </section>
  </article>
}

function Links({ edges, name }: { edges: Edge[]; name: string }) {
  const users = [...new Set(edges.filter(edge => edge.provider === name).map(edge => edge.consumer))]
  const uses = [...new Set(edges.filter(edge => edge.consumer === name).map(edge => edge.provider))]
  return <>{!!users.length && <p>Used by {names(users)}.</p>}{!!uses.length && <p>Uses {names(uses)}.</p>}</>
}

/** Since when a service has trouble, and what Packboat saw around the last deployment. It never says that one caused the other. */
function story(row: Application, { liveUtc, deployed, before }: Canvas, { service, sinceUtc, found, already }: Canvas['troubles'][number]) {
  // A deployment doesn't touch the database server.
  if (service === databaseServer) return `Trouble ${found ? 'found at' : 'since'} ${time(sinceUtc)}.`
  const again = row.previous?.version.version === row.current?.version.version
  const late = liveUtc ? between(liveUtc, sinceUtc) : 0
  const after = liveUtc && deployed ? `, ${late < 2 * minute ? 'right' : duration(late)} after ${again ? 'the last deployment' : `v${row.current?.version.version} went live`}` : ''
  const name = earlier(row).replace(/^the/, 'The')
  return `Trouble ${found ? 'found at' : 'since'} ${time(sinceUtc)}${after}.` + (already && row.previous ? ` ${name} had problems with it too.`
    : before && liveUtc && row.previous && between(before.sinceUtc, liveUtc) > 5 * minute ? ` Packboat saw no problem${again ? '' : ' with ' + earlier(row)} in the ${duration(between(before.sinceUtc, liveUtc))} before that.` : '')
}
