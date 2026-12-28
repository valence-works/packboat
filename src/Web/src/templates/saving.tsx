import { useEffect, useRef, useState } from 'react'
import type { TemplatePage } from './Templates'
import { code, text } from './templates'

// The API explains these to programs. Here somebody changes the name on the page or in the file.
const explained: Record<string, string> = {
  'name-taken': 'Another template of your organization has almost the same name, so Packboat can’t tell them apart. Choose another name.',
  'name-needed': 'Your organization has more than one template with this name. Open the one that you mean in the list and edit it there, or choose another name.'
}

/** Saves a template and opens it. It never replaces one of the organization without asking. */
export function useSaving({ calls, navigate, at }: TemplatePage) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [replaces, setReplaces] = useState<string>()
  const clear = () => { setError(''); setReplaces(undefined) }
  async function attempt(file: string, name?: string, basedOn?: number) {
    setBusy(true)
    clear()
    try { navigate(at({ name: (await calls.save(file, name, basedOn)).name })) }
    catch (reason) {
      const conflict = code(reason)
      if (!name && conflict === 'newer-version') setReplaces(file)
      else setError(explained[conflict ?? ''] ?? text(reason))
      setBusy(false)
    }
  }
  return {
    busy, error, clear, setError,
    /** Without a name, this is a new template. */
    save: (file: string, name?: string, basedOn = 0) => attempt(file, name, basedOn),
    question: replaces !== undefined && <ReplaceQuestion keep={clear} replace={() => void attempt(replaces)}/>
  }
}

function ReplaceQuestion({ keep, replace }: { keep: () => void; replace: () => void }) {
  const first = useRef<HTMLButtonElement>(null)
  useEffect(() => first.current?.focus(), [])
  return <div role="alertdialog" aria-labelledby="replace-template" className="notice pa-row">
    <span id="replace-template">Your organization already has a template with this name. Replace it?</span>
    <span className="pa-actions"><button type="button" ref={first} className="secondary" onClick={keep}>Keep it</button>
      <button type="button" className="secondary" onClick={replace}>Replace it</button></span></div>
}
