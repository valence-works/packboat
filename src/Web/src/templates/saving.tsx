import { useEffect, useRef, useState } from 'react'
import { Difference } from '../runtime/CodeFile'
import type { TemplatePage } from './Templates'
import { code, questionKey, text, type Template } from './templates'

// The API explains these to programs. Here somebody changes the name on the page or in the file.
const explained: Record<string, string> = {
  'name-taken': 'Another template of your organization has almost the same name, so Packboat can’t tell them apart. Choose another name.',
  'name-needed': 'Your organization has more than one template with this name. Open the one that you mean in the list and edit it there, or choose another name.'
}
type Save = {
  file: string
  /** The template that was opened. Without it, this is a new one. */
  name?: string; basedOn?: number
  /** The title in the file and what the file asks for, if the page knows. */
  title?: string; asks?: string[]
}
type Conflict = Save & { question: string; theirs?: string }

/** The one of the organization that a file with this title is about, as the API sees it. */
export const withTitle = (templates: Template[], title: string) =>
  templates.find(row => row.source === 'organization' && row.title.toLowerCase() === title.trim().toLowerCase())

/** Saves a template and opens it. It never replaces one of the organization without asking. */
export function useSaving({ calls, navigate, at }: TemplatePage) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [conflict, setConflict] = useState<Conflict>()
  const button = useRef<HTMLButtonElement>(null)
  const clear = () => { setError(''); setConflict(undefined) }

  /** What replacing would undo. */
  async function compare(save: Save): Promise<Conflict> {
    if (!save.name) {
      const row = save.title && withTitle(await calls.list(), save.title)
      const lost = row ? (await calls.read(row.name)).questions.map(questionKey).filter(key => !save.asks?.includes(key)) : []
      return { ...save, question: 'Your organization already has a template with this name. ' + (lost.length ? `It asks for ${lost.join(', ')}, and yours doesn’t. ` : '') + 'Replace it?' }
    }
    const theirs = await calls.read(save.name).catch(reason => { if (code(reason) !== 'unknown-template') throw reason })
    return theirs?.source === 'organization'
      ? { ...save, theirs: theirs.file, question: 'Somebody else saved this template while you were editing. This is what saving yours would change. Replace theirs?' }
      : { ...save, question: 'Somebody else removed this template while you were editing. Save yours anyway?' }
  }
  async function attempt(save: Save) {
    setBusy(true)
    clear()
    try { navigate(at({ name: (await calls.save(save.file, save.name, save.basedOn)).name })) }
    catch (reason) {
      try {
        if (save.basedOn !== undefined && code(reason) === 'newer-version') setConflict(await compare(save))
        else setError(explained[code(reason) ?? ''] ?? text(reason))
      } catch (reason) { setError(text(reason)) }
      setBusy(false)
    }
  }
  return {
    busy, error, clear, setError,
    /** The button that saves. The keyboard returns to it when somebody keeps what is there. */
    button,
    save: (save: Save) => attempt({ basedOn: 0, ...save }),
    question: conflict && <ReplaceQuestion conflict={conflict} keep={() => { clear(); button.current?.focus() }}
      replace={() => void attempt({ ...conflict, basedOn: undefined })}/>
  }
}

function ReplaceQuestion({ conflict, keep, replace }: { conflict: Conflict; keep: () => void; replace: () => void }) {
  const first = useRef<HTMLButtonElement>(null)
  useEffect(() => first.current?.focus(), [])
  return <div role="alertdialog" aria-labelledby="replace-template" className="notice pt-question">
    <span id="replace-template">{conflict.question}</span>
    {conflict.theirs !== undefined && <Difference label="What saving yours would change" before={conflict.theirs} after={conflict.file}/>}
    <span className="pa-actions"><button type="button" ref={first} className="secondary" onClick={keep}>{conflict.name ? 'Keep editing' : 'Keep it'}</button>
      <button type="button" className="secondary" onClick={replace}>{conflict.name ? 'Save mine' : 'Replace it'}</button></span></div>
}
