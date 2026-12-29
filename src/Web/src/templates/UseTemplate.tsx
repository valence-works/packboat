import { useEffect, useRef, useState, type FormEvent } from 'react'
import { request } from '../api'
import { EmptyState, Panel } from '../design/Primitives'
import { downloadFile } from '../runtime/CodeFile'
import { versionRoute, type VersionSummary } from '../runtime/definitions'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { Heading, type TemplatePage } from './Templates'
import { readChoices, TemplateQuestions, useImages } from './TemplateQuestions'
import { code, text, useOpen, type Template, type TemplateContent } from './templateApi'

/** Asks what a template needs and makes an application from it. */
export function UseTemplate({ page, name }: { page: TemplatePage; name: string }) {
  const { calls, organization, at, navigate, leave } = page
  const [template, setTemplate] = useState<TemplateContent & Partial<Template>>()
  const [error, setError] = useState('')
  const [failed, setFailed] = useState<{ missing: boolean; text: string }>()
  const [busy, setBusy] = useState(false)
  const [removing, confirm] = useState(false)
  const open = useOpen()
  const images = useImages(calls, organization.slug, name)
  const alert = useRef<HTMLParagraphElement>(null), remover = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    const abort = new AbortController()
    Promise.all([calls.read(name, abort.signal), calls.list(abort.signal)])
      .then(([content, all]) => setTemplate({ ...all.find(row => row.name === name), ...content }))
      .catch(reason => { if (!abort.signal.aborted) setFailed({ missing: code(reason) === 'unknown-template', text: text(reason) }) })
    return () => abort.abort()
  }, [organization.slug, name])
  useEffect(() => { if (error) alert.current?.focus() }, [error])
  if (failed) return <><Heading page={page} title="Templates"/>{failed.missing ? <EmptyState title="Template unavailable">Somebody may have removed it. Choose another one from the list.</EmptyState>
    : <p role="alert" className="notice">{failed.text}</p>}</>
  if (!template) return <><Heading page={page} title="Templates"/><p role="status">Opening template…</p></>

  const own = template.source === 'organization'
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    try {
      const made = await calls.use(name, {
        title: String(form.get('title') ?? '').trim(), ...readChoices(form, template!, images.unusable)
      })
      // The application exists now. When this fails, it is still in the list of applications.
      const versions = await request<(VersionSummary & { shortName: string })[]>(`/api/orgs/${organization.id}/runtime/applications/definitions`).catch(() => [])
      const version = versions.find(row => row.shortName === made.name)
      if (open.current) navigate({ view: 'applications', organization: organization.id, runtimeApplication: version && versionRoute(version) })
    } catch (reason) {
      setError(text(reason))
      setBusy(false)
      // Perhaps an image can't be reached any more. Then this shows a field for another one.
      if (code(reason) !== 'name-taken') images.again()
    }
  }
  async function remove() {
    setBusy(true)
    setError('')
    try {
      await calls.remove(name)
      if (open.current) navigate(at())
    }
    catch (reason) { setError(text(reason)); setBusy(false) }
  }
  return <>
    <Heading page={page} title={template.title}>
      {template.summary && <p>{template.summary}</p>}
      <p>{own ? 'From your organization' : 'From Packboat'}{template.category && ' · ' + template.category}{template.website && <> · <a className="pc-text" href={template.website} target="_blank" rel="noreferrer">Website ↗</a></>}</p>
    </Heading>
    {error && <p ref={alert} tabIndex={-1} role="alert" className="notice">{error}</p>}
    {template.problem ? <p className="notice">This Packboat can’t read the template. {template.problem}</p> : <form className="pa-form" onSubmit={submit} onChange={() => page.onDraft(true)}>
      <Panel className="pc-fields" title="Start an application">
        <label>Application name<input className="field" name="title" required maxLength={80} defaultValue={template.title} disabled={busy}/></label>
        <TemplateQuestions template={template} images={images} busy={busy}/>
        <div className="pa-actions"><button className="primary" disabled={busy}>{busy ? 'Creating…' : 'Create application'}</button>
          <small>Nothing runs yet. You see the design first.</small></div>
      </Panel>
    </form>}
    <div className="pa-actions">
      <button type="button" className="secondary" onClick={() => downloadFile(name + '.yaml', template.file)}>Download file</button>
      <WorkspaceLink route={at({ task: 'file', name })} navigate={leave} className="secondary">{own ? 'Edit' : 'Make your own version'}</WorkspaceLink>
      {own && <button ref={remover} type="button" className="secondary" disabled={busy} onClick={() => confirm(true)}>Remove</button>}
    </div>
    {removing && <div role="alertdialog" aria-labelledby="remove-template" className="notice pa-row">
      <span id="remove-template">Remove {template.title}? Applications that were made from it stay.</span>
      <span className="pa-actions"><button autoFocus type="button" className="secondary" disabled={busy} onClick={() => { confirm(false); remover.current?.focus() }}>Keep</button>
        <button type="button" className="secondary" disabled={busy} onClick={remove}>Remove template</button></span></div>}
  </>
}
