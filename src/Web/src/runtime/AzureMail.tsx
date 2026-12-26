import { useEffect, useState } from 'react'
import { request } from '../api'
import { postAzure, text } from './AzureChange'
import type { Application } from './azurePlaces'

type Mail = { email?: string; error?: string; state: 'Off' | 'TurningOn' | 'On' | 'TurningOff' | 'Failed' }

/** Azure tests the address and sends the e-mail, so this also works while Packboat is off. */
export function AzureMail({ row, root, token }: { row: Application; root: string; token: string }) {
  const path = `/${row.environmentId}/${row.definitionId}/mail`
  const [mail, setMail] = useState<Mail>()
  const [asking, setAsking] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const waiting = !!mail && ['TurningOn', 'TurningOff', 'Failed'].includes(mail.state)
  useEffect(() => {
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    const read = () => void request<Mail>(`${root}/azure-applications${path}`, { signal: abort.signal }).then(setMail).catch(() => undefined)
      // The worker changes it in Azure within some seconds. Later on, somebody else or a new version may change it.
      .finally(() => { if (!abort.signal.aborted) timer = setTimeout(read, waiting || !mail ? 3000 : 30000) })
    read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [root, path, waiting, !mail])

  async function change(email: string | null) {
    setPending(true)
    setError('')
    try {
      setMail(await postAzure<Mail>(root, token, path, { email }))
      setAsking(false)
    } catch (reason) { setError(text(reason)) }
    finally { setPending(false) }
  }
  if (!mail || mail.state === 'Off' && !row.address) return null
  const off = <button className="secondary" disabled={pending} onClick={() => void change(null)}>Turn off</button>
  return <section className="pa-history" aria-label="E-mail">
    <h3>E-mail when it is down</h3>
    {asking ? <form className="pa-form" onSubmit={event => { event.preventDefault(); void change(String(new FormData(event.currentTarget).get('email'))) }}>
      <label>Send it to<input className="field" name="email" type="email" required maxLength={254} autoFocus autoComplete="email" defaultValue={mail.email ?? ''}/></label>
      <p>Azure opens the public address from three places every 15 minutes, also while Packboat is off. It sends an e-mail when two of them fail, usually within 20 minutes, and another one when the address works again.</p>
      <p>Azure charges about $4.40 a month for this. It first tells the receiver by e-mail that they were added.</p>
      <div className="pa-actions"><button className="primary" disabled={pending}>Turn on</button>
        <button type="button" className="secondary" disabled={pending} onClick={() => { setAsking(false); setError('') }}>Cancel</button></div>
    </form> : <>
      <p role="status">{mail.state === 'Off' ? 'Off.' : mail.state === 'TurningOff' ? 'Turning off…' : mail.state === 'Failed' ? `Not changed in Azure yet. ${mail.error} Trying again…`
        : !row.address ? `Waits until this application has a public address. It then goes to ${mail.email}.`
        : mail.state === 'On' ? `Azure sends it to ${mail.email}.` : `Turning on for ${mail.email}…`}</p>
      <div className="pa-actions">
        {row.address && mail.state !== 'TurningOff' && <button className="secondary" onClick={() => setAsking(true)}>{mail.email ? 'Change…' : 'Turn on…'}</button>}
        {!!mail.email && off}
      </div>
    </>}
    {error && <p className="notice" role="alert">{error}</p>}
  </section>
}
