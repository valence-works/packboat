import { useEffect, useState } from 'react'
import { serverNow, type Application } from './azurePlaces'

type Tone = 'busy' | 'wait' | 'good' | 'bad'
/** What one service does now. The time only runs for a step that isn't finished. */
export type Step = { text: string; tone: Tone; since?: string; detail?: string }

const at = (utc: string) => new Date(utc).getTime()
export const clock = (ms: number) => {
  const seconds = Math.max(0, Math.floor(ms / 1000)), two = (value: number) => String(value).padStart(2, '0')
  const hours = Math.floor(seconds / 3600), minutes = Math.floor(seconds / 60) % 60
  return (hours ? hours + ':' + two(minutes) : minutes) + ':' + two(seconds % 60)
}
/** Ticks by itself, so nothing else on the page has to. A screen reader hears the steps and not every second. */
export function Elapsed({ since }: { since: string }) {
  const [, tick] = useState(0)
  useEffect(() => {
    const timer = setInterval(() => tick(value => value + 1), 1000)
    return () => clearInterval(timer)
  }, [])
  return <span className="pd-clock" aria-hidden="true">{clock(serverNow() - at(since))}</span>
}

export const Dot = ({ tone }: { tone: Tone }) => <i className="pd-dot" data-tone={tone} aria-hidden="true"/>

const broken = ({ operation }: Application) => operation.services.find(service => service.state === 'Failed')
const ready = ({ operation }: Application) => operation.services.filter(service => service.state === 'Healthy' || service.state === 'Serving').length

/** Everything before the program runs. After that, a detail says how it runs. */
const prepares = (detail?: string) => detail && (detail.startsWith('Getting ') || detail.startsWith('Azure is getting '))

/** The three things that happen one after another: start every service, wait until all are healthy, and move the visitors. */
const phases = ['Start', 'Check', 'Switch over']
function phaseOf({ operation: { status, services } }: Application) {
  if (status === 'Succeeded') return phases.length
  if (!services.length || services.some(service => service.state === 'Waiting' || service.state === 'Starting' && prepares(service.detail))) return 0
  return services.some(service => service.state === 'Serving') || services.every(service => service.state === 'Healthy') ? 2 : 1
}

export function stepsOf(row: Application): Map<string, Step> {
  const { operation, health, current, busy } = row
  const going = busy && !broken(row) && !row.unread
  const switching = going && phaseOf(row) === 2 ? operation.services.find(service => service.state === 'Healthy') : undefined
  // Visitors move to one service after another, so this step began when the one before it ended.
  const latest = operation.services.flatMap(service => service.sinceUtc ?? []).sort((a, b) => at(a) - at(b)).at(-1)
  return new Map(operation.services.map((service): [string, Step] => [service.service, (() => {
    const since = service.sinceUtc
    if (service.state === 'Failed') return { text: 'Failed', tone: 'bad', detail: service.detail }
    if (service === switching) return { text: 'Switching over', tone: 'busy', since: latest }
    if (busy && row.unread) return { text: 'Unknown', tone: 'wait' }
    if (service.state === 'Serving') return { text: 'Live', tone: 'good' }
    if (service.state === 'Stopped') return { text: 'Stopped', tone: 'wait' }
    if (going) switch (service.state) {
      case 'Healthy': return { text: 'Healthy', tone: 'good' }
      case 'Starting': return { text: !service.detail ? 'Starting' : prepares(service.detail) ? service.detail.startsWith('Azure') ? 'Getting its image' : 'Getting ready'
        : service.detail.startsWith('It stopped') ? 'Starting again' : 'Checking', tone: 'busy', since,
        // Getting ready says it all. How a program runs needs more than one word.
        detail: prepares(service.detail) ? undefined : service.detail }
      case 'Waiting': return service.detail ? { text: 'Database setup', tone: 'busy', since } : { text: 'Waiting', tone: 'wait' }
    }
    if (busy) return { text: service.state === 'Waiting' ? 'Not started' : current ? 'Going back' : 'Stopping', tone: 'wait' }
    // Only a check since then can tell that the version before still works.
    return current && health?.services.some(known => known.service === service.service && known.state === 'Ready')
      ? { text: `Version ${current.version.version} serves`, tone: 'good' } : { text: 'Not live', tone: 'wait' }
  })()]))
}

/** One line that says how it goes, for a title, a button and a screen reader. Somebody with several environments also needs to know where. */
export function headline(row: Application, where = ''): { text: string; tone: Tone } {
  const { operation, busy, current } = row, version = 'version ' + operation.version?.version, name = 'Version ' + operation.version?.version
  if (operation.status === 'Failed' || broken(row)) return { tone: 'bad', text: (operation.action === 'Remove' ? 'The removal failed' : operation.action === 'Rollback' ? 'The rollback failed'
    // The same version still runs with its earlier settings.
    : operation.version?.version === current?.version.version ? 'The deployment failed' : name + ' didn’t go live') + where }
  if (!busy) return { text: name + ' is live' + where, tone: 'good' }
  const text = operation.action === 'Remove' ? 'Removing from ' + (row.environment ?? 'Azure') : (operation.action === 'Rollback' ? 'Going back to ' : 'Deploying ') + version + where
  return row.unread ? { text: text + ', status unknown', tone: 'wait' } : { text, tone: 'busy' }
}
export const healthy = (row: Application) => row.operation.services.length && row.operation.action !== 'Remove' && !row.unread ? `${ready(row)} of ${row.operation.services.length} healthy` : ''

/** How a change in Azure goes, or how it ended. A press on a service picks it, when somebody wants to know which. */
export function AzureProgress({ row, picked, pick }: { row: Application; picked?: string; pick?: (service: string) => void }) {
  const { operation, current, busy } = row
  const stuck = broken(row), phase = phaseOf(row), failed = operation.status === 'Failed'
  const removing = operation.action === 'Remove', steps = [...stepsOf(row)]
  const now = [headline(row).text, ...busy && !removing && !stuck && !row.unread ? [phases[phase]] : [], ...steps.filter(([, step]) => step.tone === 'busy' || step.tone === 'bad').map(([name, step]) => name + ' ' + step.text)]
  return <section className="pd-progress" aria-label="Progress">
    <span className="sr-only" role="status">{now.join('. ')}.</span>
    {!removing && !stuck && !failed && !row.unread && <ol className="pd-phases">{phases.map((name, i) =>
      <li key={name} data-state={i < phase ? 'done' : i === phase ? 'now' : undefined} aria-current={i === phase ? 'step' : undefined}>{name}</li>)}</ol>}
    {busy && !row.unread && <p className="pd-running"><Elapsed since={operation.requestedUtc}/>
      {!removing && !stuck && row.tookSeconds != null && <small>The last one took {clock(row.tookSeconds * 1000)}.</small>}</p>}
    {failed ? <p className="notice">{operation.error}</p>
      : !busy ? operation.completedUtc && <p>It took {clock(at(operation.completedUtc) - at(operation.requestedUtc))}.</p>
      : row.unread ? <p>Packboat can’t read how it goes now. The change itself continues.</p>
      : removing ? <p>The Container Apps are being deleted. This usually takes a few minutes.</p>
      : stuck ? <p>{stuck.service} failed. {current ? `Packboat makes sure that visitors stay on version ${current.version.version}.` : 'Packboat stops the other services.'} This can take a few minutes.</p>
      : <p>{current ? `Version ${current.version.version} stays in place until every new service is healthy.` : 'The address opens when every service is healthy.'}</p>}
    {!!operation.services.length && <ul className="pa-services" aria-label="Services">{steps.map(([name, step]) =>
      <li key={name} data-service={name} className={pick && 'pb-open'}><div className="pa-row">
        {pick ? <button type="button" className="pb-open-link" aria-pressed={name === picked} onClick={() => pick(name)}><span className="sr-only">Output of </span><strong>{name}</strong></button> : <strong>{name}</strong>}
        <span className="pd-step" data-tone={step.tone}><Dot tone={step.tone}/>{step.text}{step.since && <Elapsed since={step.since}/>}</span></div>
        {step.detail && <small>{step.detail}</small>}</li>)}</ul>}
  </section>
}
