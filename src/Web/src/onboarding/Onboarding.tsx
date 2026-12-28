import { useEffect, useState, type FormEvent } from 'react'
import { callApi, HttpError, request, type Organization, type Session } from '../api'
import { OrganizationMembers, rolesToGive, type CreatedInvitation, type Role } from './OrganizationMembers'

const inviteKey = 'nuplane.organization-invite'

export function readInvitation(): string | null {
  const hash = new URLSearchParams(location.hash.slice(1))
  if (hash.has('invite')) {
    const token = hash.get('invite')!
    sessionStorage.setItem(inviteKey, token)
    history.replaceState(null, '', location.pathname + location.search)
    return token
  }
  return sessionStorage.getItem(inviteKey)
}

export function clearInvitation() {
  sessionStorage.removeItem(inviteKey)
}

type Preview = { organization: string; role: string }

function post<T>(path: string, csrfToken: string, body: object, signal?: AbortSignal) {
  return request<T>(path, {
    method: 'POST', headers: { 'X-CSRF': csrfToken, 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal,
  })
}

export function AcceptInvitation({ token, csrfToken, onClose }: {
  token: string; csrfToken: string; onClose: (accepted: boolean) => void
}) {
  const [preview, setPreview] = useState<Preview>()
  const [error, setError] = useState('')
  const [wrongAccount, setWrongAccount] = useState(false)
  const [busy, setBusy] = useState(false)

  function showError(reason: unknown) {
    setError(reason instanceof Error ? reason.message : 'Could not open this invitation.')
    setWrongAccount(reason instanceof HttpError && reason.status === 403)
  }

  useEffect(() => {
    const controller = new AbortController()
    post<Preview>('/api/invitations/preview', csrfToken, { token }, controller.signal)
      .then(setPreview, reason => { if (!controller.signal.aborted) showError(reason) })
    return () => controller.abort()
  }, [token, csrfToken])

  async function accept() {
    setBusy(true)
    try {
      await post('/api/invitations/redeem', csrfToken, { token })
      onClose(true)
    } catch (reason) { showError(reason) }
    finally { setBusy(false) }
  }

  return <section className="panel grid justify-items-start gap-3">
    <h1>Organization invitation</h1>
    {error ? <>
      <p className="notice" role="alert">{error}</p>
      {wrongAccount && <p>Use <strong>Sign out</strong> above, then sign in with the invited account to try again.</p>}
    </> : preview ? <>
      <p>Join <strong>{preview.organization}</strong> as a {preview.role.toLowerCase()}.</p>
      <button type="button" className="primary" disabled={busy} onClick={() => void accept()}>Accept invitation</button>
    </> : <p>Checking invitation…</p>}
    <button type="button" className="secondary" disabled={busy} onClick={() => onClose(false)}>Back to portal</button>
  </section>
}

function InviteForm({ title, button, sendsInvitations, submit, children }: {
  title: string; button: string; sendsInvitations: boolean; submit: (form: FormData) => Promise<CreatedInvitation>; children: React.ReactNode
}) {
  const [invite, setInvite] = useState<CreatedInvitation>()
  const [error, setError] = useState('')
  const [copyStatus, setCopyStatus] = useState('')
  const [busy, setBusy] = useState(false)
  const sent = !!invite?.invitation.sentAt

  async function issue(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    setBusy(true)
    setInvite(undefined)
    setError('')
    setCopyStatus('')
    try {
      setInvite(await submit(new FormData(form)))
      form.reset()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not create the invitation.') }
    finally { setBusy(false) }
  }

  async function copy(link: string) {
    try {
      await navigator.clipboard.writeText(link)
      setCopyStatus('Invitation link copied.')
    } catch { setCopyStatus('Select and copy the link from the field.') }
  }

  return <section className="panel">
    <h2>{title}</h2>
    <form className="mt-3 flex flex-wrap items-end gap-3" onSubmit={event => void issue(event)}>
      {children}
      <button className="primary" disabled={busy}>{button}</button>
    </form>
    {error && <p className="notice mt-3" role="alert">{error}</p>}
    {invite && sent && <p className="mt-3 text-success" role="status">
      Invitation emailed to <strong>{invite.invitation.email}</strong>.
    </p>}
    {invite && !sent && sendsInvitations && <p className="notice mt-3" role="alert">
      Email delivery could not be confirmed. Share the link yourself, or resend the invitation.
    </p>}
    {invite && !sent && <div className="mt-3 grid gap-2">
      <p>Share this private link with <strong>{invite.invitation.email}</strong>. It expires {new Date(invite.invitation.expiresAt).toLocaleDateString()}.</p>
      <div className="flex flex-wrap items-end gap-2">
        <label className="grid min-w-48 flex-1 gap-1">Invitation link
          <input className="field" readOnly value={invite.link} onFocus={event => event.currentTarget.select()} />
        </label>
        <button type="button" className="secondary" onClick={() => void copy(invite.link)}>Copy link</button>
      </div>
      {copyStatus && <p role="status">{copyStatus}</p>}
    </div>}
  </section>
}

export function OrganizationSetup({ session, organization, onMembershipChanged }: {
  session: Session; organization?: Organization; onMembershipChanged: () => void
}) {
  const token = session.csrfToken
  const sendsInvitations = session.sendsInvitations
  const slug = organization?.permissions.includes('access:manage') ? organization.slug : undefined
  const [invitationsRevision, setInvitationsRevision] = useState(0)
  const [roles, setRoles] = useState<Role[]>()
  const [error, setError] = useState('')

  useEffect(() => {
    if (!slug) return
    const controller = new AbortController()
    callApi<Role[]>('/roles', { token, organization: slug, signal: controller.signal }).then(setRoles, reason => {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : 'Could not load the roles.')
    })
    return () => controller.abort()
  }, [token, slug])

  return <>
    {session.canProvisionOrganizations && <InviteForm title="Create an organization" button="Create and invite owner" sendsInvitations={sendsInvitations}
      submit={async form => (await callApi<{ invitation: CreatedInvitation }>('/organizations', { token, method: 'POST', body: {
        name: String(form.get('slug')).trim().toLowerCase(), title: form.get('name'), owner: form.get('ownerEmail'), sampleProject: form.has('sampleProject'),
      } })).invitation}>
      <label className="grid gap-1">Organization name<input className="field" name="name" maxLength={160} required /></label>
      <label className="grid gap-1">Organization slug<input className="field" name="slug" minLength={3} maxLength={60} required /></label>
      <label className="grid gap-1">Owner email<input className="field" type="email" name="ownerEmail" maxLength={254} required /></label>
      <label className="flex items-center gap-2"><input type="checkbox" name="sampleProject" /> Include the sample project</label>
    </InviteForm>}
    {session.canProvisionOrganizations && <details>
      <summary>Replace a first-owner invitation</summary>
      <div className="mt-3">
        <InviteForm title="Replace first-owner invitation" button="Replace invitation" sendsInvitations={sendsInvitations}
          submit={form => callApi<CreatedInvitation>(`/organizations/${encodeURIComponent(String(form.get('slug')).trim().toLowerCase())}/first-owner`,
            { token, method: 'POST', body: { email: form.get('ownerEmail') } })}>
          <label className="grid gap-1">Existing organization slug<input className="field" name="slug" minLength={3} maxLength={80} required /></label>
          <label className="grid gap-1">First-owner email<input className="field" type="email" name="ownerEmail" maxLength={254} required /></label>
        </InviteForm>
      </div>
    </details>}
    {error && <p className="notice" role="alert">{error}</p>}
    {organization && slug && roles && <>
      <OrganizationMembers organization={organization} token={token} roles={roles} sendsInvitations={sendsInvitations} invitationsRevision={invitationsRevision}
        onMembershipChanged={onMembershipChanged} />
      <InviteForm title="Invite a member" button="Create invitation" sendsInvitations={sendsInvitations} submit={async form => {
        const invite = await callApi<CreatedInvitation>('/invitations', { token, organization: slug, method: 'POST', body: { email: form.get('email'), roles: [form.get('role')] } })
        setInvitationsRevision(value => value + 1)
        return invite
      }}>
        <label className="grid gap-1">Invitee email<input className="field" type="email" name="email" maxLength={254} required /></label>
        <div className="grid gap-1">
          <label htmlFor="invitation-role">Invitation role</label>
          <select name="role" id="invitation-role" defaultValue="developer">{rolesToGive(roles, organization).map(({ name }) => <option key={name}>{name}</option>)}</select>
        </div>
      </InviteForm>
    </>}
  </>
}
