import { useEffect, useState } from 'react'
import { Panel } from '../design/Primitives'
import { CodeFile } from '../runtime/CodeFile'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { useSaving } from './saving'
import { CopyInstructions, Heading, type TemplatePage } from './Templates'
import { text, type TemplateContent } from './templates'

/** Adds a template from a file, or edits the file of one. */
export function TemplateFile({ page, name }: { page: TemplatePage; name?: string }) {
  const { calls, at, leave } = page
  const [opened, setOpened] = useState<TemplateContent>()
  const [file, setFile] = useState('')
  const [failed, setFailed] = useState('')
  const { busy, error, clear, save, question, button } = useSaving(page)
  useEffect(() => {
    if (!name) return
    const abort = new AbortController()
    calls.read(name, abort.signal).then(content => { setOpened(content); setFile(content.file) })
      .catch(reason => { if (!abort.signal.aborted) setFailed(text(reason)) })
    return () => abort.abort()
  }, [name])
  return <>
    <Heading page={page} title={!name ? 'Add a template' : 'Edit ' + (opened?.title ?? 'template')}>
      <p>{!name ? 'Paste a file or upload one, for example from another Packboat.'
        : opened?.source === 'packboat' && 'This saves a version for your organization. It takes the place of the one from Packboat.'}</p></Heading>
    {!name && <div className="pa-actions"><CopyInstructions/></div>}
    {!name || opened ? <Panel className="pc-fields">
      <CodeFile keepsComments label="Template file" name={(name ?? 'template') + '.yaml'} text={file} error={error} busy={busy} setText={next => { setFile(next); clear(); page.onDraft(next !== (opened?.file ?? '')) }}/>
      {question}
      {/* The version of Packboat's own templates is 0, which says that the organization must not have it yet. */}
      <div className="pa-actions"><button type="button" ref={button} className="primary" disabled={busy || !file.trim()} onClick={() => void save({ file, name, basedOn: opened?.version })}>{busy ? 'Saving…' : 'Save template'}</button>
        <WorkspaceLink route={at(name ? { name } : undefined)} navigate={leave} className="secondary">Cancel</WorkspaceLink></div>
    </Panel> : failed ? <p role="alert" className="notice">{failed}</p> : <p role="status">Opening file…</p>}
  </>
}
