import { useEffect, useRef, useState, type FormEvent } from 'react'
import { EntityIcon, Panel } from '../design/Primitives'
import type { Definition } from '../runtime/definitions'
import { readChoices, TemplateQuestions, useImages, type TemplateChoices } from './TemplateQuestions'
import { text, useOpen, type Template, type TemplateCalls, type TemplateContent } from './templateApi'

type Server = { name: string; kind: string }
type Props = {
  calls: TemplateCalls; organization: string; servers: Server[]; label: (kind: string) => string; close: () => void
  /** Gets what the template adds. The servers say which one of the design takes the place of one in the template. */
  read: (template: string, choices: TemplateChoices, servers: Record<string, string>) => Promise<Definition>
  /** Puts it in the design as that is now. */
  add: (added: Definition) => void
}

/** Chooses a template and adds its services to the design that is open. */
export function AddTemplate(props: Props) {
  const [chosen, choose] = useState<string>()
  const [templates, setTemplates] = useState<Template[]>()
  const [error, setError] = useState('')
  const [attempt, retry] = useState(0)
  const [query, search] = useState('')
  const title = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    const abort = new AbortController()
    props.calls.list(abort.signal).then(rows => { setTemplates(rows.filter(row => !row.problem)); setError('') }).catch(reason => { if (!abort.signal.aborted) setError(text(reason)) })
    return () => abort.abort()
  }, [props.organization, attempt])
  // The button that led here is gone.
  useEffect(() => title.current?.focus(), [chosen])
  const template = templates?.find(row => row.name === chosen)
  const found = templates?.filter(row => [row.title, row.category, row.summary].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  return <section className="pt-page pa-form" aria-label="Add a template">
    <header className="pa-row pc-heading"><div><h2 ref={title} tabIndex={-1}>{template ? 'Add ' + template.title : 'Add a template'}</h2>
      <p>{template ? template.summary : 'Its services come next to what is in your design.'}</p></div>
      <div className="pa-actions">{template && <button type="button" className="pc-text" onClick={() => choose(undefined)}>Choose another one</button>}
        <button type="button" className="secondary" onClick={props.close}>Back to design</button></div>
    </header>
    {error && <p role="alert" className="notice">{error} <button type="button" className="pc-text" onClick={() => retry(attempt + 1)}>Retry</button></p>}
    {template ? <TemplateForm key={template.name} {...props} name={template.name}/>
      : !templates ? !error && <p role="status">Loading templates…</p> : <>
        {(templates.length > 6 || query) && <input className="field pa-filter" type="search" aria-label="Find a template" placeholder="Search by name or category" value={query} onChange={event => search(event.target.value)}/>}
        {!found!.length && <p role="status">No templates match your search. <button type="button" className="pc-text" onClick={() => search('')}>Clear search</button></p>}
        <ul className="pt-choices" aria-label="Templates">{found!.map(row => <li key={row.name}><button type="button" className="pa-choice" onClick={() => choose(row.name)}>
          <EntityIcon kind="blueprint" size={34}/><span><strong>{row.title}</strong><small>{[row.source === 'organization' && 'Yours', row.summary ?? row.category].filter(Boolean).join(' · ')}</small></span></button></li>)}</ul>
      </>}
  </section>
}

function TemplateForm({ calls, organization, servers, label, read: resolve, add, name }: Props & { name: string }) {
  const [template, setTemplate] = useState<TemplateContent>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [round, read] = useState(0)
  const images = useImages(calls, organization, name)
  const open = useOpen()
  const latest = useRef(add)
  latest.current = add
  const alert = useRef<HTMLParagraphElement>(null)
  useEffect(() => {
    const abort = new AbortController()
    calls.read(name, abort.signal).then(setTemplate).catch(reason => { if (!abort.signal.aborted) setError(text(reason)) })
    return () => abort.abort()
  }, [organization, name, round])
  useEffect(() => { if (error) alert.current?.focus() }, [error])
  const notice = error && <p ref={alert} tabIndex={-1} role="alert" className="notice">{error}</p>
  if (!template) return error ? <>{notice}<p><button type="button" className="secondary" onClick={() => { setError(''); read(round + 1) }}>Retry</button></p></> : <p role="status">Opening template…</p>
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    try {
      const added = await resolve(name, readChoices(form, template!, images.unusable),
        Object.fromEntries(template!.databases.map(row => [row.name, String(form.get('server ' + row.name) ?? '')]).filter(([, server]) => server)))
      // Somebody who went back in the meantime works on the design again, so it must not change under them.
      if (open.current) latest.current(added)
    } catch (reason) {
      if (!open.current) return
      setError(text(reason))
      setBusy(false)
      // Perhaps an image can't be reached any more. Then this shows a field for another one.
      images.again()
    }
  }
  return <form className="pa-form" onSubmit={submit}>
    {notice}
    <Panel className="pc-fields">
      <TemplateQuestions template={template} images={images} busy={busy}>
        {template.databases.map(row => {
          const same = servers.filter(server => server.kind === row.kind)
          return !!same.length && <label key={row.name}>{label(row.kind)} server{template.databases.filter(other => other.kind === row.kind).length > 1 && ' for ' + row.name}<select className="field" name={'server ' + row.name} disabled={busy}>
            {same.map(server => <option key={server.name} value={server.name}>{server.name}, already in your design</option>)}
            <option value="">Add another server</option></select>
            <small>Either way, it gets a database and a password of its own.</small></label>
        })}
      </TemplateQuestions>
      <div className="pa-actions"><button className="primary" disabled={busy}>{busy ? 'Adding…' : 'Add to design'}</button></div>
    </Panel>
  </form>
}
