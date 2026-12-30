import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { request } from '../api'
import { Icon } from '../design/Icon'
import { EntityIcon } from '../design/Primitives'
import type { ServiceKind } from './serviceKind'
import { clock, Dot, stepsOf } from './AzureProgress'
import type { Application } from './azurePlaces'

type Line = { atUtc: string; source: 'Packboat' | 'Azure' | 'Program'; text: string; problem: boolean; copy?: number }
type Output = { operation: string; services: { service: string; lines: Line[] }[] }
export type Block = { name: string; kind: ServiceKind }
/** Which output somebody looks at. Until they choose, a failure opens the service that failed. */
type Choice = { about: string; open: boolean; service?: string }

/** The last lines about every service of this change. It reads until the change ended, and then once more. */
function useOutput(root: string, row?: Application) {
  const [output, setOutput] = useState<Output>()
  const [lost, setLost] = useState(false)
  const url = row && `${root}/azure-applications/${row.environmentId}/${row.definitionId}/output`
  useEffect(() => {
    if (!url) return
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    async function read() {
      const limit = AbortSignal.timeout(10000)
      let missed = false
      try {
        const next = await request<Output>(url!, { signal: AbortSignal.any([controller.signal, limit]) })
        if (controller.signal.aborted) return
        setOutput(next)
        setLost(false)
      } catch {
        if (controller.signal.aborted) return
        setLost(missed = true)
      }
      // The last lines say how it ended, so that read has to succeed.
      if (row!.busy || missed) timer = setTimeout(() => void read(), row!.busy ? 2000 : 5000)
    }
    void read()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [url, row?.operation.id, row?.busy])
  return { lines: output && output.operation === row?.operation.id ? new Map(output.services.map(({ service, lines }) => [service, lines])) : undefined, lost }
}

export function useDeployOutput(root: string, row: Application | undefined, blocks: Block[]) {
  // A removal starts nothing, so nothing prints.
  const shown = row?.operation.action === 'Remove' ? undefined : row
  const { lines, lost } = useOutput(root, shown)
  const [choice, setChoice] = useState<Choice>()
  const failed = shown?.operation.services.find(service => service.state === 'Failed')?.service
  const about = shown ? shown.operation.id + (failed ?? '') : ''
  const chosen = choice?.about === about ? choice : undefined
  const steps = shown ? stepsOf(shown) : undefined
  const service = chosen?.service ?? failed ?? [...steps ?? []].find(([, step]) => step.tone === 'busy')?.[0] ?? shown?.operation.services[0]?.service ?? ''
  // A change that ended before anything started has nothing to tell, and neither has one from before Packboat kept this.
  const visible = shown && (shown.busy || lost || !!lines?.size), open = !!visible && (chosen?.open ?? !!failed)
  // Without a choice the output follows the service that is busy.
  const pick = (next: string) => setChoice({ about, open: true, service: next })
  const toggle = (next: boolean) => setChoice({ about, open: next, service: next ? service : chosen?.service })
  return {
    row: visible ? shown : undefined, steps, blocks, service, lines: lines?.get(service), read: !!lines, lost, open, pick, toggle,
    /** From a list that can be far from the lines. A second press closes them again, but only lines that somebody can see. */
    press: (next: string) => {
      const find = () => document.querySelector('[data-output]'), at = find()?.getBoundingClientRect()
      const middle = at && (at.top + at.bottom) / 2
      if (open && service === next && middle && middle > 0 && middle < innerHeight) return toggle(false)
      pick(next)
      requestAnimationFrame(() => find()?.scrollIntoView({ block: 'nearest' }))
    }
  }
}
export type DeployOutputState = ReturnType<typeof useDeployOutput>

/** The lines of one service. It stays at the newest one until somebody scrolls up to read. */
export function OutputLines({ of: { row, service, lines, lost, read, steps } }: { of: DeployOutputState }) {
  const box = useRef<HTMLDivElement>(null)
  const last = useRef(true)
  // The first line that somebody sees, and where it stands. Old lines disappear above it.
  const first = useRef<{ line: HTMLElement; at: number }>(undefined)
  useLayoutEffect(() => { last.current = true; first.current = undefined }, [service])
  useLayoutEffect(() => {
    const at = box.current
    if (!at) return
    if (last.current) at.scrollTop = at.scrollHeight
    else if (first.current?.line.isConnected) at.scrollTop = first.current.line.offsetTop - first.current.at
  }, [service, lines])
  function scrolled(at: HTMLDivElement) {
    last.current = at.scrollHeight - at.scrollTop - at.clientHeight < 24
    const line = [...at.children].find((child): child is HTMLElement => child instanceof HTMLElement && child.offsetTop + child.offsetHeight > at.scrollTop)
    first.current = line && { line, at: line.offsetTop - at.scrollTop }
  }
  if (!row) return null
  const start = new Date(row.operation.requestedUtc).getTime()
  return <div ref={box} className="pd-lines" role="region" aria-label={'Output of ' + service} tabIndex={0}
    onScroll={event => scrolled(event.currentTarget)}>
    {lost && <p role="status">Packboat can’t read the output now. {row.busy ? 'The deployment itself continues.' : 'Trying again…'}</p>}
    {!steps?.has(service) ? <p>Azure runs this server and shows no output for it.</p>
      : lines?.map(line => <div key={[line.atUtc, line.source, line.copy, line.text].join()} data-source={line.source} data-problem={line.problem || undefined}>
        <span>{clock(new Date(line.atUtc).getTime() - start)}</span>
        <span>{line.source === 'Program' ? service + (line.copy ? ' ' + line.copy : '') : line.source}</span><span>{line.text}</span></div>)
      ?? (read && <p>{row.busy ? 'Nothing yet.' : 'This deployment kept no output of ' + service + '.'}</p>)}
  </div>
}

/** What happens behind the blocks: closed until somebody asks for it, or until something fails. */
export function OutputDrawer({ of }: { of: DeployOutputState }) {
  const { row, blocks, steps, service, lines, open, pick, toggle } = of
  if (!row) return null
  const newest = lines?.at(-1)
  return <section className="pd-output" aria-label="Output" data-output>
    <button type="button" className="pd-output-bar" aria-expanded={open} onClick={() => toggle(!open)}>
      <Icon name="chevron"/><strong>{row.busy ? 'Output' : 'Output of the last deployment'}</strong>{!open && newest && <code>{service} · {newest.text}</code>}</button>
    {open && <>
      <div className="pd-output-tabs" role="group" aria-label="Output of">{blocks.map(({ name, kind }) =>
        <button key={name} type="button" aria-pressed={name === service} onClick={() => pick(name)}>
          <EntityIcon kind={kind} size={18}/>{name}{steps?.has(name) && <><Dot tone={steps.get(name)!.tone}/><span className="sr-only">{steps.get(name)!.text}</span></>}</button>)}</div>
      <OutputLines of={of}/>
    </>}
  </section>
}
