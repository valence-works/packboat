import { useEffect, useRef, useState } from 'react'
import { Difference } from '../runtime/CodeFile'
import type { TemplatePage } from './Templates'
import { code, text, useOpen, type Template } from './templateApi'

// The API explains these to programs. Here somebody changes the name on the page or in the file.
const explained: Record<string, string> = {
  'name-taken': 'Another template of your organization has almost the same name, so Packboat can’t tell them apart. Choose another name.',
  'name-needed': 'Your organization has more than one template with this name. Open the one that you mean in the list and edit it there, or choose another name.'
}

/** Without the name of the template that was opened, this is a new one. */
type Save = { file: string; name?: string; basedOn?: number; title?: string }
type Conflict = Save & { opened: boolean; question: string; theirs?: string }

/** The title in a file that the API could read. For a rare way of writing it this finds nothing, and then nobody is asked to replace anything. */
function titleIn(file: string) {
  const [, single, double, plain] = /^name:[ \t]*(?:'((?:[^'\n]|'')*)'|"([^"\\\n]*)"|(.*?))[ \t]*(?: #.*)?$/m.exec(file.replace(/\r\n?/g, '\n')) ?? []
  return single?.replaceAll("''", "'") ?? double ?? plain ?? ''
}

/** The one of the organization that a file with this title is about, as the API sees it. */
export const withTitle = (templates: Template[], title: string) =>
  templates.find(row => row.source === 'organization' && row.title.toLowerCase() === title.trim().toLowerCase())

/** Saves a template and opens it. It never replaces one of the organization without asking. */
export function useSaving({ calls, navigate, at }: TemplatePage) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [conflict, setConflict] = useState<Conflict>()
  const button = useRef<HTMLButtonElement>(null), open = useOpen()
  const clear = () => { setError(''); setConflict(undefined) }

  /** What is there now. Saving after this question replaces only that. */
  async function compare(save: Save): Promise<Conflict | undefined> {
    const opened = save.name !== undefined
    const name = save.name ?? withTitle(await calls.list(), save.title ?? titleIn(save.file))?.name
    const theirs = name ? await calls.read(name).catch(reason => { if (code(reason) !== 'unknown-template') throw reason }) : undefined
    if (theirs?.source === 'organization') return { file: save.file, name, basedOn: theirs.version, opened, theirs: theirs.file,
      question: (opened ? 'Somebody else saved this template while you were editing.' : 'Your organization already has a template with this name.') + ' This is what saving yours would change. Replace it?' }
    if (opened) return { file: save.file, name, basedOn: 0, opened, question: 'Somebody else removed this template in the meantime. Save yours anyway?' }
  }
  async function attempt(save: Save) {
    setBusy(true)
    clear()
    try {
      const { name } = await calls.save(save.file, save.name, save.basedOn)
      if (open.current) navigate(at({ name }))
    }
    catch (reason) {
      try {
        if (code(reason) === 'newer-version') {
          const next = await compare(save)
          if (next) setConflict(next)
          else setError('Your organization already has a template with this name. Open it in the list and edit it there, or choose another name.')
        } else setError(explained[code(reason) ?? ''] ?? text(reason))
      } catch (reason) { setError(text(reason)) }
      setBusy(false)
    }
  }
  return {
    busy, error, clear, setError,
    /** The button that saves. The keyboard returns to it when somebody keeps what is there. */
    button,
    save: (file: string, name?: string, basedOn = 0, title?: string) => attempt({ file, name, basedOn, title }),
    question: conflict && <ReplaceQuestion conflict={conflict} keep={() => { clear(); button.current?.focus() }}
      replace={() => void attempt({ file: conflict.file, name: conflict.name, basedOn: conflict.basedOn })}/>
  }
}

function ReplaceQuestion({ conflict, keep, replace }: { conflict: Conflict; keep: () => void; replace: () => void }) {
  const first = useRef<HTMLButtonElement>(null)
  useEffect(() => first.current?.focus(), [])
  return <div role="alertdialog" aria-labelledby="replace-template" className="notice pt-question">
    <span id="replace-template">{conflict.question}</span>
    {conflict.theirs !== undefined && <Difference label="What saving yours would change" before={conflict.theirs} after={conflict.file}/>}
    <span className="pa-actions"><button type="button" ref={first} className="secondary" onClick={keep}>{conflict.opened ? 'Keep editing' : 'Keep it'}</button>
      <button type="button" className="secondary" onClick={replace}>{conflict.opened ? 'Save mine' : 'Replace it'}</button></span></div>
}
