import { useEffect, useRef, useState } from 'react'
import type { Organization } from '../api'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { downloadFile } from '../runtime/CodeFile'
import { useLeaving } from '../workspace/LeaveQuestion'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { TemplatesLocation, WorkspaceLocation } from '../workspace/navigation'
import instructions from './instructions.md?raw'
import { SaveAsTemplate } from './SaveAsTemplate'
import { TemplateFile } from './TemplateFile'
import { templateCalls, text, type Template, type TemplateCalls } from './templateApi'
import { UseTemplate } from './UseTemplate'
import '../runtime/applications.css'
import '../runtime/webServer.css'

export type TemplatePage = {
  organization: Organization; calls: TemplateCalls; canEdit: boolean
  at: (templates?: TemplatesLocation) => WorkspaceLocation; navigate: (next: WorkspaceLocation, replace?: boolean) => void
  /** For links on a page where somebody can type. It asks before their work is lost. */
  leave: (next: WorkspaceLocation) => void
  onDraft: (draft: boolean) => void
}

/** Templates of the organization and of Packboat: use one, move one as a file, or write a new one. */
export default function Templates({ organization, token, route, navigate }: {
  organization: Organization; token: string; route?: TemplatesLocation; navigate: TemplatePage['navigate']
}) {
  const [draft, onDraft] = useState(false)
  const open = [route?.task, route?.name, route?.version].join(' ')
  const { leave, question } = useLeaving(draft, open, navigate)
  useEffect(() => onDraft(false), [open])
  const page: TemplatePage = {
    organization, navigate, leave, onDraft, calls: templateCalls(organization, token), canEdit: organization.permissions.includes('applications:edit'),
    at: templates => ({ view: 'marketplace', organization: organization.id, templates })
  }
  return <section className={'pb-applications' + (route ? ' pt-page' : '')} aria-label="Templates">
    {question}
    {!route ? <TemplateList {...page}/>
      : !page.canEdit ? <><Heading page={page} title="Templates"/><EmptyState title="You can’t use templates yet">Ask an owner of this workspace for permission to edit applications.</EmptyState></>
      : route.task === 'save' ? <SaveAsTemplate key={route.version} page={page} version={route.version!} token={token}/>
      : route.task === 'file' ? <TemplateFile key={route.name ?? ''} page={page} name={route.name}/>
      : <UseTemplate key={route.name} page={page} name={route.name!}/>}
  </section>
}

export function Heading({ page, title, children }: { page: TemplatePage; title: string; children?: React.ReactNode }) {
  return <header className="pa-row pc-heading"><div>
    <WorkspaceLink route={page.at()} navigate={page.leave} className="pc-text">← Templates</WorkspaceLink>
    <h1>{title}</h1>{children}
  </div></header>
}

function TemplateList({ at, navigate, calls, canEdit, organization }: TemplatePage) {
  const [templates, setTemplates] = useState<Template[]>()
  const [error, setError] = useState('')
  const [attempt, retry] = useState(0)
  const [query, search] = useState('')
  useEffect(() => {
    const abort = new AbortController()
    calls.list(abort.signal).then(rows => { setTemplates(rows); setError('') }).catch(reason => { if (!abort.signal.aborted) setError(text(reason)) })
    return () => abort.abort()
  }, [organization.slug, attempt])
  const found = templates?.filter(row => [row.title, row.category, row.summary].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const own = found?.filter(row => row.source === 'organization') ?? [], ours = found?.filter(row => row.source !== 'organization') ?? []
  const list = (rows: Template[], label: string) => <Panel className="pa-saved"><ul className="pa-apps" aria-label={label}>
    {rows.map(row => <TemplateRow key={row.name} row={row} {...{ at, navigate, calls, canEdit }}/>)}</ul></Panel>
  return <>
    <header className="pa-row pc-heading"><div><h1>Templates</h1><p>Start an application from one, or take one along as a file to another Packboat.</p></div>
      {canEdit && <div className="pa-actions"><CopyInstructions/>
        <WorkspaceLink route={at({ task: 'file' })} navigate={navigate} className="primary">Add a template</WorkspaceLink></div>}
    </header>
    {error && <p role="alert" className="notice">{error} <button className="pc-text" onClick={() => retry(attempt + 1)}>Retry</button></p>}
    {!templates ? !error && <p role="status">Loading templates…</p> : <>
      {(templates.length > 6 || query) && <input className="field pa-filter" type="search" aria-label="Find a template" placeholder="Search by name or category"
        value={query} onChange={event => search(event.target.value)}/>}
      {!found!.length && <p role="status">No templates match your search. <button className="pc-text" onClick={() => search('')}>Clear search</button></p>}
      {!query && !own.length && canEdit && <p className="notice">Your organization has no templates yet. Open an application and choose <strong>Save as template</strong>, add a file, or let an AI write one.</p>}
      {!!own.length && <><h2>From your organization</h2>{list(own, 'Templates from your organization')}</>}
      {!!ours.length && <><h2>From Packboat</h2>{list(ours, 'Templates from Packboat')}</>}
    </>}
  </>
}

function TemplateRow({ row, at, navigate, calls, canEdit }: { row: Template } & Pick<TemplatePage, 'at' | 'navigate' | 'calls' | 'canEdit'>) {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  async function download() {
    setBusy(true)
    setError('')
    try { downloadFile(row.name + '.yaml', (await calls.read(row.name)).file) }
    catch (reason) { setError(text(reason)) }
    finally { setBusy(false) }
  }
  return <li className={canEdit ? 'pa-version pb-open' : 'pa-version'}>
    <div className="pa-row">
      <div className="pa-version-title"><EntityIcon kind="blueprint" size={34}/><div>
        {canEdit ? <WorkspaceLink className="pa-app pb-open-link" route={at({ name: row.name })} navigate={navigate}>{row.title}</WorkspaceLink> : <strong>{row.title}</strong>}
        {(row.category || row.savedAt) && <small>{[row.category, row.savedAt && 'Saved ' + new Date(row.savedAt).toLocaleDateString()].filter(Boolean).join(' · ')}</small>}
        {row.summary && <p>{row.summary}</p>}
      </div></div>
      {row.problem && <StatusBadge tone="warning">Can’t be read</StatusBadge>}
      {canEdit && <div className="pa-actions">
        <button type="button" className="pc-text" disabled={busy} onClick={download}>Download<span className="sr-only"> {row.title}</span></button>
        {!row.problem && <WorkspaceLink className="secondary" route={at({ name: row.name })} navigate={navigate}>Use<span className="sr-only"> {row.title}</span></WorkspaceLink>}
      </div>}
    </div>
    {error && <p role="alert" className="notice">{error}</p>}
  </li>
}

/** Everything that an AI needs to write a template. Without access to the clipboard, the text appears to copy by hand. */
export function CopyInstructions() {
  const [state, setState] = useState<'copied' | 'refused'>()
  const area = useRef<HTMLTextAreaElement>(null)
  useEffect(() => { if (state === 'refused') area.current?.select() }, [state])
  return <>
    <button type="button" className="secondary" onClick={() => navigator.clipboard ? navigator.clipboard.writeText(instructions).then(() => setState('copied'), () => setState('refused')) : setState('refused')}>
      Copy instructions for an AI</button>
    {state === 'copied' && <small role="status">Copied. Paste it into your AI tool and name the program you want.</small>}
    {state === 'refused' && <div className="pt-instructions"><small role="status">Your browser doesn’t let Packboat copy. Copy the text yourself.</small><textarea ref={area} className="field" aria-label="Instructions for an AI" readOnly rows={6} value={instructions}/></div>}
  </>
}
