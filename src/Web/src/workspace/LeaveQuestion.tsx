import { useEffect, useRef, useState } from 'react'
import { leaving as shell } from './leaving'
import type { WorkspaceLocation } from './navigation'

/** Leaving a page drops what was typed there, so this asks first, also when somebody uses the menu.
 * @param page What is open now. The question goes away with it. */
export function useLeaving(draft: boolean, page: string, navigate: (next: WorkspaceLocation) => void) {
  const [next, setNext] = useState<WorkspaceLocation>()
  const asked = useRef<HTMLElement>(undefined)
  const ask = (next: WorkspaceLocation) => { asked.current = document.activeElement as HTMLElement; setNext(next) }
  const stay = () => { setNext(undefined); asked.current?.focus() }
  useEffect(() => {
    if (!draft) return
    shell.ask = ask
    return () => { shell.ask = undefined }
  }, [draft])
  useEffect(() => setNext(undefined), [page])
  // Saving answers the question too.
  useEffect(() => { if (!draft && next) stay() }, [draft])
  return {
    leave: (next: WorkspaceLocation) => draft ? ask(next) : navigate(next),
    question: next && <div role="alertdialog" aria-labelledby="leave-design" className="notice pa-row">
      <span id="leave-design">Leave without saving? What you entered here will be lost.</span>
      <span className="pa-actions"><button autoFocus className="secondary" onClick={stay}>Keep editing</button>
        <button className="secondary" onClick={() => { document.getElementById('workspace-main')?.focus({ preventScroll: true }); navigate(next) }}>Leave</button></span></div>
  }
}
