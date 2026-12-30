import { useEffect, useRef, useState } from 'react'
import { request } from '../api'
import { text } from './AzureChange'
import type { Application } from './azurePlaces'

type Mail = { email?: string; error?: string; state: 'Off' | 'TurningOn' | 'Unconfirmed' | 'Unsure' | 'On' | 'TurningOff' | 'Failed' }

/** Azure tests the address and sends the e-mail, so this also works while Packboat is off. */
export function AzureMail({ row, root, token }: { row: Application; root: string; token: string }) {
  const url = `${root}/azure-applications/${row.environmentId}/${row.definitionId}/mail`
  const [mail, setMail] = useState<Mail>()
  const [unread, setUnread] = useState('')
  const [asking, setAsking] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const said = useRef<HTMLParagraphElement>(null)
  const [closed, setClosed] = useState<object>()
  // The button that had the focus is gone. An effect, because this can show later than the next frame.
  useEffect(() => { if (closed) said.current?.focus() }, [closed])
  const soon = !mail || !!unread || mail.state === 'TurningOff' || mail.state === 'TurningOn' && !!row.address && !row.busy
  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const read = () => void request<Mail>(url, { signal: abort.signal }).then(value => { setMail(value); setUnread('') })
      .catch(reason => { if (!abort.signal.aborted) setUnread(text(reason)) })
      // The worker changes it in Azure within some seconds. Later on, somebody else or a new version may change it.
      .finally(() => { if (!abort.signal.aborted) timer = setTimeout(read, soon ? 3000 : 15000) })
    read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [url, soon])

  function ask(open: boolean) {
    setError('')
    setAsking(open)
    if (!open) setClosed({})
  }
  async function change(email: string | null, again = false) {
    setPending(true)
    setError('')
    try {
      setMail(await request<Mail>(url, { method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: JSON.stringify({ email, again }) }))
      if (asking) ask(false)
      else if (again) setClosed({})
    } catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  if (mail?.state === 'Off' && !row.address || !mail && !row.address) return null
  const on = !!mail?.email && mail.state !== 'TurningOff'
  // Without a public address there is nothing to test, so then it can only go off.
  const fixed = pending || !!unread || !mail || mail.state === 'TurningOff' || !on && !row.address
  function describe() {
    if (unread) return `Packboat can’t read this setting now. ${unread} Trying again…`
    switch (mail?.state) {
      case undefined: return 'Reading…'
      case 'Off': return 'Off. Azure charges about $4.40 a month for it.'
      case 'TurningOff': return 'Turning off…'
      case 'Failed': return `Not finished in Azure yet. ${mail!.error} Trying again…`
    }
    const email = mail!.email
    if (!row.address) return `Waits until this application has a public address. It then goes to ${email}.`
    if (mail!.state === 'On') return `Azure sends it to ${email}.`
    if (mail!.state === 'Unsure') return `Azure sends it to ${email}, if somebody confirmed that address. Azure doesn’t say now whether that happened.`
    if (mail!.state === 'Unconfirmed') return `Nothing is sent until ${email} is confirmed. Azure sent a code to it, which works for 30 minutes. This page can take a minute to notice it.`
    return `Turning on for ${email}${row.busy ? ' after this change' : ''}…`
  }
  return <section className="pa-history" aria-label="E-mail">
    <div className="pd-switch"><h3>E-mail me when it is down</h3>
      <button type="button" role="switch" aria-checked={on} aria-label="E-mail me when it is down" aria-disabled={fixed} onClick={() => { if (!fixed) on ? void change(null) : ask(true) }}/></div>
    {asking ? <form className="pa-form" onSubmit={event => { event.preventDefault(); void change(String(new FormData(event.currentTarget).get('email'))) }}>
      <label>Send it to<input className="field" name="email" type="email" required maxLength={254} autoFocus autoComplete="email" defaultValue={mail?.email ?? ''}/></label>
      <p>Azure first sends a code to a new address. Somebody must enter it within 30 minutes, on the page that the e-mail links to.</p>
      <p>Azure then opens the public address from three places every 15 minutes, also while Packboat is off. It sends an e-mail when two of them fail, usually within 20 minutes, and another one when the address works again. Azure charges about $4.40 a month for this.</p>
      <div className="pa-actions"><button className="primary" disabled={pending}>{mail?.email ? 'Save' : 'Turn on'}</button>
        <button type="button" className="secondary" disabled={pending} onClick={() => ask(false)}>Cancel</button></div>
    </form> : <>
      <p role="status" tabIndex={-1} ref={said}>{describe()}</p>
      {mail && !unread && <div className="pa-actions">
        {(mail.state === 'Unconfirmed' || mail.state === 'Unsure') && <button className="secondary" disabled={pending} onClick={() => void change(mail.email!, true)}>Send a new code</button>}
        {row.address && mail.state !== 'TurningOff' && !!mail.email && <button type="button" className="pc-text" disabled={pending} onClick={() => ask(true)}>Change…</button>}
      </div>}
    </>}
    {error && <p className="notice" role="alert">{error}</p>}
  </section>
}
