import { useEffect, useRef, useState, type FormEvent } from 'react'
import { request } from '../api'
import { EmptyState, Panel } from '../design/Primitives'
import { downloadFile } from '../runtime/CodeFile'
import { versionRoute, type VersionSummary } from '../runtime/definitions'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { Heading, type TemplatePage } from './Templates'
import { byService, code, questionKey, text, useOpen, type Template, type TemplateContent, type TemplateImage } from './templateApi'

/** Asks what a template needs and makes an application from it. */
export function UseTemplate({ page, name }: { page: TemplatePage; name: string }) {
  const { calls, organization, at, navigate, leave } = page
  const [template, setTemplate] = useState<TemplateContent & Partial<Template>>()
  const [images, setImages] = useState<TemplateImage[]>()
  const [unchecked, setUnchecked] = useState('')
  const [round, check] = useState(0)
  const [error, setError] = useState('')
  const [failed, setFailed] = useState<{ missing: boolean; text: string }>()
  const [busy, setBusy] = useState(false)
  const [removing, confirm] = useState(false)
  const open = useOpen()
  const alert = useRef<HTMLParagraphElement>(null), remover = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    const abort = new AbortController()
    Promise.all([calls.read(name, abort.signal), calls.list(abort.signal)])
      .then(([content, all]) => setTemplate({ ...all.find(row => row.name === name), ...content }))
      .catch(reason => { if (!abort.signal.aborted) setFailed({ missing: code(reason) === 'unknown-template', text: text(reason) }) })
    return () => abort.abort()
  }, [organization.slug, name])
  useEffect(() => {
    // This asks every registry, so the questions don't wait for it.
    const abort = new AbortController()
    calls.images(name, abort.signal).then(rows => { setImages(rows); setUnchecked('') }).catch(reason => { if (!abort.signal.aborted) setUnchecked(text(reason)) })
    return () => abort.abort()
  }, [organization.slug, name, round])
  useEffect(() => { if (error) alert.current?.focus() }, [error])
  if (failed) return <><Heading page={page} title="Templates"/>{failed.missing ? <EmptyState title="Template unavailable">Somebody may have removed it. Choose another one from the list.</EmptyState>
    : <p role="alert" className="notice">{failed.text}</p>}</>
  if (!template) return <><Heading page={page} title="Templates"/><p role="status">Opening template…</p></>

  const own = template.source === 'organization'
  const unusable = images?.filter(row => row.problem) ?? []
  const several = new Set([...template.questions, ...template.secrets].map(row => row.service)).size > 1
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const filled = (key: string) => String(form.get(key) ?? '').trim()
    setBusy(true)
    setError('')
    try {
      const made = await calls.use(name, {
        title: filled('title'),
        // An open question stays open, so each environment can fill it in.
        answers: byService(template!.questions.map(row => ({ ...row, value: String(form.get('answer ' + questionKey(row)) ?? '') })).filter(row => row.value)),
        images: Object.fromEntries(unusable.map(row => [row.service, filled('image ' + row.service)]).filter(([, value]) => value))
      })
      // The application exists now. When this fails, it is still in the list of applications.
      const versions = await request<(VersionSummary & { shortName: string })[]>(`/api/orgs/${organization.id}/runtime/applications/definitions`).catch(() => [])
      const version = versions.find(row => row.shortName === made.name)
      if (open.current) navigate({ view: 'applications', organization: organization.id, runtimeApplication: version && versionRoute(version) })
    } catch (reason) {
      setError(text(reason))
      setBusy(false)
      // Perhaps an image can't be reached any more. Then this shows a field for another one.
      if (code(reason) !== 'name-taken') check(round + 1)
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
        {template.questions.map(row => <label key={questionKey(row)}>{row.about ?? row.name}
          <input className="field" name={'answer ' + questionKey(row)} maxLength={2048} autoComplete="off" disabled={busy}/>
          <small>{several && row.service + ' · '}{row.name}</small></label>)}
        {!!template.questions.length && <p><small>What you leave open is filled in for each environment, under Environment values.</small></p>}
        {unchecked ? <p role="status"><small>Packboat couldn’t check whether you can use the images. {unchecked} <button type="button" className="pc-text" onClick={() => { setUnchecked(''); check(round + 1) }}>Retry</button></small></p>
          : !images && <p role="status"><small>Checking whether you can use the images…</small></p>}
        {unusable.map(row => <label key={row.service}>Another image for {row.service}
          <input className="field" name={'image ' + row.service} placeholder={row.image.split('@')[0]} autoComplete="off" spellCheck={false} disabled={busy}/>
          <small>{row.problem} Name an image that you can use, or leave this open to try {row.image.split('@')[0]} again.</small></label>)}
        {!!template.secrets.length && <div><h3 className="pt-title">You need this when you deploy</h3>
          <ul className="pt-needs">{template.secrets.map(row => <li key={questionKey(row)}>{row.about ?? row.name}{row.about && <small>{several && row.service + ' · '}{row.name}</small>}</li>)}</ul></div>}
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
