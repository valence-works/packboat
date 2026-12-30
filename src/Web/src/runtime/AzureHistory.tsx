import type { ReactNode } from 'react'
import { StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { time } from './AzureChange'
import { Dot } from './AzureProgress'
import { serverNow, type Application } from './azurePlaces'
import { azureRoute, versionRoute, type VersionSummary } from './definitions'

export type Problem = { service: string; state: 'Degraded' | 'Down'; reason?: string; version: number; sinceUtc: string; untilUtc?: string }

export type Blank = { sinceUtc: string; untilUtc: string }

export const minute = 60000
const hour = 60 * minute, day = 24 * hour
const count = (value: number, unit: string) => `${value} ${unit}${value === 1 ? '' : 's'}`
export function duration(ms: number) {
  if (ms < minute) return 'less than a minute'
  if (ms < hour) return count(Math.floor(ms / minute), 'minute')
  return ms < 2 * day ? count(Math.floor(ms / hour), 'hour') : count(Math.floor(ms / day), 'day')
}
export const between = (from: string, to: string | number = serverNow()) => new Date(to).getTime() - new Date(from).getTime()

/** Today and the six days before it, in the time zone of whoever looks. */
function week(nowUtc: string, problems: Problem[], watchedUtc: string, unwatched: Blank[]) {
  return [6, 5, 4, 3, 2, 1, 0].map(ago => {
    const from = new Date(serverNow())
    from.setHours(0, 0, 0, 0)
    from.setDate(from.getDate() - ago)
    const to = new Date(from)
    to.setDate(to.getDate() + 1)
    const seen = problems.filter(problem => new Date(problem.sinceUtc) < to && (!problem.untilUtc || new Date(problem.untilUtc) >= from))
    // Of the part of this day between the first check and the answer. Nobody knows what came after the answer.
    const start = Math.max(from.getTime(), new Date(watchedUtc).getTime()), end = Math.min(to.getTime(), new Date(nowUtc).getTime())
    const missed = unwatched.reduce((sum, blank) => sum + Math.max(0, Math.min(end, new Date(blank.untilUtc).getTime()) - Math.max(start, new Date(blank.sinceUtc).getTime())), 0)
    const down = seen.filter(problem => problem.state === 'Down')
    // Of a problem that lasted for days, only its worst state is known and not on which of those days that was.
    const within = down.some(problem => new Date(problem.sinceUtc) >= from && new Date(problem.untilUtc ?? nowUtc) <= to)
    const unseen = end - start - missed < minute, state = down.length ? 'down' : seen.length ? 'degraded' : unseen ? 'unknown' : 'fine'
    return { from, state, missed, gap: unseen || missed > 0, says: (down.length && !within ? 'part of a longer problem, down at worst' : meaning[state]) + (missed && state !== 'unknown' ? ', not checked all the time' : '') }
  })
}
const meaning: Record<string, string> = { down: 'down', degraded: 'degraded', fine: 'no problems', unknown: 'not checked' }

export function Week({ nowUtc, problems, watchedUtc, unwatched }: { nowUtc: string; problems: Problem[]; watchedUtc: string; unwatched: Blank[] }) {
  const days = week(nowUtc, problems, watchedUtc, unwatched), name = (at: Date, weekday: 'long' | 'short') => at.toLocaleDateString([], { weekday })
  const recent = problems.filter(problem => !problem.untilUtc || new Date(problem.untilUtc) >= days[0].from)
  const missed = days.reduce((sum, day) => sum + day.missed, 0)
  return <section className="pa-history" aria-label="Problems">
    <h3>Last 7 days</h3>
    <div className="pd-week" role="img" aria-label={days.map(({ from, says }) => name(from, 'long') + ' ' + says).join(', ')}>
      {days.map(({ from, state, gap, says }) => <span key={from.getTime()} data-state={state} data-gap={gap || undefined} title={name(from, 'long') + ': ' + says}>{name(from, 'short')}</span>)}</div>
    {recent.length ? <Problems rows={recent}/> : <small>No problems seen{between(watchedUtc) < 7 * day && ` since the first check, ${time(watchedUtc)}`}.</small>}
    {missed > 0 && <small>Packboat didn’t check for {duration(missed)} of this time.</small>}
    {problems.length > recent.length && <details><summary>Earlier problems</summary><Problems rows={problems.filter(problem => !recent.includes(problem))}/></details>}
  </section>
}

// The days above count every problem. A service that keeps going up and down would fill the page.
const listed = 100
function Problems({ rows }: { rows: Problem[] }) {
  // The time belongs to the whole problem. It wasn't down all that time.
  return <><ul>{rows.slice(0, listed).map(row => <li key={row.service + row.sinceUtc}><strong>{row.service}</strong>{' '}
    <small>{row.state === 'Down' ? 'Problems' : 'Degraded'} {row.untilUtc ? `for ${duration(between(row.sinceUtc, row.untilUtc))}, ${time(row.sinceUtc)}` : `since ${time(row.sinceUtc)}`}{row.state === 'Down' && ', down at worst'}, v{row.version}{row.reason && ` · ${row.reason}`}</small></li>)}</ul>
    {rows.length > listed && <small>Only the newest {listed} are listed.</small>}</>
}

/** Which version runs here, and which one somebody can go back to. The others lead to their design, where people deploy. */
export function Versions({ row, history, liveUtc, manage, back, location, navigate }: {
  row: Application; history: VersionSummary[]; liveUtc?: string; manage: boolean
  back?: () => void // goes back to what ran before, unless the page already offers that somewhere else
  location: (id?: string) => WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const live = row.current?.version.version, before = row.previous?.version.version
  const coming = row.busy && row.operation.action !== 'Remove' ? row.operation.version?.version : undefined
  const open = (id: string, className: string, label: ReactNode) => <WorkspaceLink className={className} route={location(id)} navigate={navigate}>{label}</WorkspaceLink>
  const button = (what: string) => back && <button type="button" className="secondary" data-ask="rollback" onClick={back}>Roll back<span className="sr-only"> to {what}</span></button>
  const line = (version: VersionSummary) => {
    const { version: number } = version, here = number === live, soon = number === coming && !here
    return <li key={number} className="pd-version pb-open"><Dot tone={here ? 'good' : soon ? 'busy' : 'wait'}/>
      <span>{open(versionRoute(version), 'pb-open-link', 'Version ' + number)}
        <small>{here && liveUtc ? 'Live since ' + time(liveUtc) : 'Saved ' + time(version.createdUtc)}</small></span>
      {here && <StatusBadge tone="success">Live</StatusBadge>}{soon && <StatusBadge>On its way</StatusBadge>}
      {manage && open(azureRoute(version, row.environmentId), 'pc-text', here ? 'Deploy again' : 'Deploy v' + number)}
      {!here && number === before && button('v' + number)}</li>
  }
  // The version that runs here can be an old one.
  const first = history.filter((version, i) => i < 3 || [live, before, coming].includes(version.version)), rest = history.filter(version => !first.includes(version))
  // Deploying a version again changes its settings and not its number.
  const same = before !== undefined && (before === live || !history.some(version => version.version === before))
  if (!history.length && !same) return null
  return <section className="pa-history" aria-label="Versions">
    <h3>Versions</h3>
    <ul>{first.map(line)}
      {same && back && <li className="pd-version"><Dot tone="wait"/><span><strong>{before === live ? 'The deployment before' : 'Version ' + before}</strong><small>{before === live ? `Version ${live} with its earlier settings` : 'Ran here before'}</small></span>
        {button(before === live ? 'the deployment before' : 'v' + before)}</li>}</ul>
    {!!rest.length && <details><summary>Earlier versions</summary><ul>{rest.map(line)}</ul></details>}
  </section>
}
