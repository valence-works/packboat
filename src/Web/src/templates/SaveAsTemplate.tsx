import { useEffect, useRef, useState, type FormEvent } from 'react'
import { request } from '../api'
import { Panel } from '../design/Primitives'
import { explained, versionRoute, type SavedDefinition } from '../runtime/definitions'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { useSaving, withTitle } from './saving'
import { Heading, type TemplatePage } from './Templates'
import { byService, questionKey, text, type Question, type Template } from './templateApi'

const local = (registry: string) => /^(127\.|localhost(:|$)|\[?::1)/.test(registry)

/** Turns a saved version into a template: which settings to keep, which to ask, and what to say about them. */
export function SaveAsTemplate({ page, version, token }: { page: TemplatePage; version: string; token: string }) {
  const path = `/api/orgs/${page.organization.id}/runtime/applications/definitions/` + version.replace(/-(\d+)$/, '/$1')
  const [saved, setSaved] = useState<SavedDefinition>()
  // What the organization's template with this name already says, so that a newer version doesn't start over.
  const [before, setBefore] = useState<Pick<Template, 'summary' | 'category' | 'website'> & { questions: Question[]; secrets: Question[] }>()
  const [failed, setFailed] = useState('')
  const [attempt, retry] = useState(0)
  // The settings with a value that somebody else has to choose.
  const [asked, ask] = useState<string[]>([])
  const [writing, setWriting] = useState(false)
  const { busy, error, clear, setError, save, question, button } = useSaving(page)
  const alert = useRef<HTMLParagraphElement>(null)
  useEffect(() => {
    const abort = new AbortController()
    async function read() {
      const next = await request<SavedDefinition>(path, { signal: abort.signal })
      const templates = await page.calls.list(abort.signal)
      const row = withTitle(templates, next.definition.name)
      const content = row && !row.problem ? await page.calls.read(row.name, abort.signal) : undefined
      if (abort.signal.aborted) return
      // Under a new name, the words of the template that this came from are a better start than nothing.
      const { summary, category, website } = row ?? templates.find(other => other.name === next.origin?.name && other.source === next.origin.source) ?? {}
      setBefore({ summary, category, website, questions: content?.questions ?? [], secrets: content?.secrets ?? [] })
      // What a template asked for holds somebody's own answers now, so they must not go along unnoticed.
      ask([...content?.questions.map(questionKey) ?? [], ...Object.entries(next.origin?.questions ?? {}).flatMap(([service, names]) => names.map(name => questionKey({ service, name })))])
      setSaved(next)
      setFailed('')
    }
    read().catch(reason => { if (!abort.signal.aborted) setFailed(text(reason)) })
    return () => abort.abort()
  }, [path, attempt])
  useEffect(() => { if (error) alert.current?.focus() }, [error])
  if (!saved) return <><Heading page={page} title="Save as template"/>{failed ? <p role="alert" className="notice">{failed} <button className="pc-text" onClick={() => retry(attempt + 1)}>Retry</button></p> : <p role="status">Opening version…</p>}</>

  const { definition, reference, origin } = saved
  const settings = definition.services.flatMap(service => service.settings.map(setting => ({ service: service.name, ...setting })))
  const open = settings.filter(row => !row.password && !row.address && (row.secret || row.value === null || asked.includes(questionKey(row))))
  const registries = [...new Set(definition.services.map(service => service.image.registry))].filter(registry => !['docker.io', 'mcr.microsoft.com'].includes(registry))
  const here = registries.filter(local), elsewhere = registries.filter(registry => !local(registry))
  const said = (key: string) => [...before?.questions ?? [], ...before?.secrets ?? []].find(row => questionKey(row) === key)?.about
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setWriting(true)
    clear()
    try {
      const { text: file } = await request<{ text: string }>(path + '/template', {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF': token },
        body: JSON.stringify({ name: form.get('name'), summary: form.get('summary'), category: form.get('category'), website: form.get('website'),
          ask: byService(open.map(row => ({ ...row, value: String(form.get('ask ' + questionKey(row)) ?? '') }))) })
      })
      await save(file, undefined, 0, String(form.get('name')))
    } catch (reason) { setError(text(reason)) }
    finally { setWriting(false) }
  }
  const pending = busy || writing
  return <>
    <Heading page={page} title="Save as template"><p>From version {reference.version} of {definition.name}. The application stays as it is.</p></Heading>
    {error && <p ref={alert} tabIndex={-1} role="alert" className="notice">{error}</p>}
    {!!here.length && <p className="notice">The images from {here.join(' and ')} are only on this computer. To use this template on another Packboat, publish them to a registry that it can reach.</p>}
    {!!elsewhere.length && <p className="notice">Whoever uses this template needs access to {elsewhere.join(' and ')}, unless the images there are public.</p>}
    <form className="pa-form" onSubmit={submit} onChange={() => { clear(); page.onDraft(true) }}>
      <Panel className="pc-fields" title="About the template">
        <label>Name<input className="field" name="name" required maxLength={80} defaultValue={definition.name} disabled={pending}/></label>
        <label>What it is, in one sentence<input className="field" name="summary" maxLength={200} defaultValue={before?.summary ?? ''} disabled={pending}/></label>
        <div className="ws-fields"><label>Category<input className="field" name="category" maxLength={40} defaultValue={before?.category ?? ''} placeholder="Websites" disabled={pending}/></label>
          <label>Website<input className="field" name="website" type="url" defaultValue={before?.website ?? ''} pattern="https://.*" title="An address that starts with https://" maxLength={300} placeholder="https://" disabled={pending}/></label></div>
      </Panel>
      {!!settings.length && <Panel className="pc-fields" title="Settings">
        <p>Choose what others fill in themselves. The other values go into the file, so check that none of them is private.</p>
        <ul className="pt-settings">{settings.map(row => {
          const key = questionKey(row), fixed = row.secret || row.value === null || row.address, asks = !row.password && !row.address && (fixed || asked.includes(key))
          return <li key={key}>
            <div className="pa-row"><div><code>{row.name}</code><small>{row.service}{!asks && !row.password && !row.address && ' · ' + (row.value || 'Empty text')}</small></div>
              {fixed ? <small>{row.address ? 'Gets the public address in Azure' : row.password ? 'Secret, made by Packboat' : row.secret ? 'Secret, asked when deploying' : 'Has no value, so it is asked'}</small>
                : <label className="pa-check"><input type="checkbox" checked={asks} disabled={pending} aria-label={'Ask for ' + row.name}
                  onChange={event => ask(event.target.checked ? [...asked, key] : asked.filter(other => other !== key))}/>Ask</label>}</div>
            {asks && <input className="field" name={'ask ' + key} maxLength={300} disabled={pending} aria-label={'What to say about ' + row.name} placeholder="What to fill in, for example: The name of the site."
              defaultValue={said(key) ?? explained(origin, row.service, row.name) ?? ''}/>}
          </li>
        })}</ul>
      </Panel>}
      {question}
      <div className="pa-actions"><button ref={button} className="primary" disabled={pending}>{pending ? 'Saving…' : 'Save template'}</button>
        <WorkspaceLink route={{ view: 'applications', organization: page.organization.id, runtimeApplication: versionRoute(reference) }} navigate={page.leave} className="secondary">Cancel</WorkspaceLink></div>
    </form>
  </>
}
