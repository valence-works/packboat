import { useEffect, useState, type FormEvent } from 'react'
import { request, type MembershipRole, type Organization } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'

type Member = {
  id: string; displayName: string | null; email: string | null; role: MembershipRole
  canBuild: boolean; canPublish: boolean; revision: number
  // Roles that this page can't show. Only a program can change them.
  otherRoles: string[] | null
}
type PendingInvitation = { id: string; email: string; role: string; expiresUtc: string; emailSentUtc: string | null }
type Access = { self: string; members: Member[]; invitations: PendingInvitation[]; emailDeliveryEnabled: boolean }
type Confirmation = { kind: 'member' | 'invitation'; id: string }

function memberName(member: Member) {
  return member.displayName ?? member.email ?? `Member ${member.id.slice(0, 8)}`
}

export function OrganizationMembers({ organization, token, invitationsRevision, onMembershipChanged }: {
  organization: Organization; token: string; invitationsRevision: number; onMembershipChanged: () => void
}) {
  const [access, setAccess] = useState<Access>()
  const [editing, setEditing] = useState<string>()
  const [confirmation, setConfirmation] = useState<Confirmation>()
  const [revision, setRevision] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const root = `/api/orgs/${organization.id}/access`

  useEffect(() => {
    const controller = new AbortController()
    request<Access>(root, { signal: controller.signal }).then(setAccess, reason => {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : 'Could not load organization access.')
    })
    return () => controller.abort()
  }, [root, revision, invitationsRevision])

  function refresh() {
    setError('')
    setEditing(undefined)
    setConfirmation(undefined)
    setRevision(value => value + 1)
  }

  async function run(action: () => Promise<void>, message: string) {
    setBusy(true)
    setError('')
    setNotice('')
    try {
      await action()
      setEditing(undefined)
      setConfirmation(undefined)
      setNotice(message)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not update organization access.') }
    finally { setBusy(false) }
  }

  function updateMember(member: Member, role: MembershipRole, canBuild: boolean, canPublish: boolean) {
    void run(async () => {
      const updated = await request<Member>(`${root}/members/${member.id}`, {
        method: 'PUT',
        headers: { 'X-CSRF': token, 'Content-Type': 'application/json' },
        body: JSON.stringify({ role, canBuild, canPublish, revision: member.revision }),
      })
      setAccess(value => value && ({ ...value, members: value.members.map(row => row.id === updated.id ? updated : row) }))
      if (member.id === access?.self) onMembershipChanged()
    }, 'Member access updated.')
  }

  function removeMember(member: Member) {
    void run(async () => {
      await request(`${root}/members/${member.id}?revision=${member.revision}`, { method: 'DELETE', headers: { 'X-CSRF': token } })
      refresh()
      if (member.id === access?.self) onMembershipChanged()
    }, 'Member removed.')
  }

  function revokeInvitation(invitation: PendingInvitation) {
    void run(async () => {
      await request(`${root}/invitations/${invitation.id}`, { method: 'DELETE', headers: { 'X-CSRF': token } })
      setAccess(value => value && ({ ...value, invitations: value.invitations.filter(row => row.id !== invitation.id) }))
    }, 'Invitation revoked.')
  }

  function resendInvitation(invitation: PendingInvitation) {
    void run(async () => {
      const { emailDelivery } = await request<{ emailDelivery: string }>(`${root}/invitations/${invitation.id}/resend`, {
        method: 'POST', headers: { 'X-CSRF': token },
      })
      refresh()
      if (emailDelivery !== 'sent') throw new Error('Email delivery could not be confirmed. You can resend the new invitation.')
    }, 'Invitation emailed with a new link.')
  }

  function isLastOwner(member: Member) {
    // The provider can end what a group gives, so only an owner without one counts.
    const isOwner = (row: Member) => row.otherRoles?.some(role => role === 'owner' || role === 'administrator') ?? row.role === 'Owner'
    return isOwner(member) && access?.members.filter(isOwner).length === 1
  }

  return <>
    {error && <p className="notice" role="alert">{error}</p>}
    {notice && <p className="text-sm text-success" role="status">{notice}</p>}
    <section className="panel" aria-labelledby="access-members-title">
      <header className="flex flex-wrap items-center justify-between gap-2">
        <div className="pb-entity-heading"><EntityIcon kind="team" size={48} /><h2 id="access-members-title">Members</h2></div>
        <button type="button" className="secondary" disabled={busy} onClick={refresh}>Refresh access</button>
      </header>
      {access ? <ul className="mt-2 divide-y divide-line">
        {access.members.map(member => <li key={member.id} className="grid gap-3 py-3 last:pb-0" aria-label={memberName(member)}>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0">
              <strong className="wrap-anywhere">{memberName(member)}</strong>
              {member.id === access.self && <span className="ml-2 text-sm text-muted">(you)</span>}
              {member.email && member.email !== memberName(member) && <p className="text-sm text-muted wrap-anywhere">{member.email}</p>}
            </div>
            <div className="flex flex-wrap items-center gap-2">
              {(member.otherRoles ?? [member.role]).map(role => <StatusBadge key={role}>{role}</StatusBadge>)}
              {!member.otherRoles && <button type="button" className="secondary" disabled={busy} onClick={() => {
                setConfirmation(undefined)
                setEditing(editing === member.id ? undefined : member.id)
              }}>Edit access</button>}
              {!isLastOwner(member) && <button type="button" className="secondary" disabled={busy} onClick={() => {
                setEditing(undefined)
                setConfirmation({ kind: 'member', id: member.id })
              }}>Remove</button>}
            </div>
          </div>
          <p className="text-sm text-muted">
            {member.otherRoles ? 'Change these roles through the API' : member.role === 'Owner' ? isLastOwner(member) ? 'All permissions · Last owner' : 'All permissions'
              : [member.canBuild && 'Build images', member.canPublish && 'Publish candidates'].filter(Boolean).join(' · ') || 'Read-only access'}
          </p>
          {editing === member.id && <MemberEditor key={member.revision} member={member} lastOwner={isLastOwner(member)} busy={busy}
            onSave={(role, build, publish) => updateMember(member, role, build, publish)} onCancel={() => setEditing(undefined)} />}
          {confirmation?.kind === 'member' && confirmation.id === member.id && <Confirm label="Remove member" busy={busy}
            cancel={() => setConfirmation(undefined)} confirm={() => removeMember(member)}>
            Remove <strong>{memberName(member)}</strong> from {organization.name}?
          </Confirm>}
        </li>)}
      </ul> : !error && <p className="mt-3 text-sm text-muted" role="status">Loading members…</p>}
    </section>
    <section className="panel" aria-labelledby="access-invitations-title">
      <div className="pb-entity-heading"><EntityIcon kind="organization" size={44} /><h2 id="access-invitations-title">Pending invitations</h2></div>
      {access ? access.invitations.length ? <ul className="mt-2 divide-y divide-line">
        {access.invitations.map(invite => <li key={invite.id} className="grid gap-3 py-3 last:pb-0" aria-label={invite.email}>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0">
              <strong className="wrap-anywhere">{invite.email}</strong>
              <p className="text-sm text-muted">{invite.role} · Expires <time dateTime={invite.expiresUtc}>{new Date(invite.expiresUtc).toLocaleDateString()}</time></p>
              {invite.emailSentUtc && <p className="text-sm text-muted">Email sent</p>}
            </div>
            <div className="flex flex-wrap gap-2">
              {access.emailDeliveryEnabled && <button type="button" className="secondary" disabled={busy}
                onClick={() => resendInvitation(invite)}>{invite.emailSentUtc ? 'Resend email' : 'Send email'}</button>}
              <button type="button" className="secondary" disabled={busy} onClick={() => {
                setEditing(undefined)
                setConfirmation({ kind: 'invitation', id: invite.id })
              }}>Revoke</button>
            </div>
          </div>
          {confirmation?.kind === 'invitation' && confirmation.id === invite.id && <Confirm label="Revoke invitation" busy={busy}
            cancel={() => setConfirmation(undefined)} confirm={() => revokeInvitation(invite)}>
            Revoke the invitation for <strong>{invite.email}</strong>?
          </Confirm>}
        </li>)}
      </ul> : <EmptyState title="No pending invitations." /> : !error && <p className="mt-3 text-sm text-muted">Loading invitations…</p>}
    </section>
  </>
}

function Confirm({ label, busy, children, confirm, cancel }: {
  label: string; busy: boolean; children: React.ReactNode; confirm: () => void; cancel: () => void
}) {
  return <div className="notice grid gap-2" role="group" aria-label={label}>
    <p>{children}</p>
    <div className="flex flex-wrap gap-2">
      <button type="button" className="secondary" disabled={busy} onClick={cancel} autoFocus>Cancel</button>
      <button type="button" className="primary" disabled={busy} onClick={confirm}>{label}</button>
    </div>
  </div>
}

function MemberEditor({ member, lastOwner, busy, onSave, onCancel }: {
  member: Member; lastOwner: boolean; busy: boolean
  onSave: (role: MembershipRole, canBuild: boolean, canPublish: boolean) => void; onCancel: () => void
}) {
  const [role, setRole] = useState(member.role)
  const [canBuild, setCanBuild] = useState(member.canBuild)
  const [canPublish, setCanPublish] = useState(member.canPublish)

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    onSave(role, canBuild, canPublish)
  }

  return <form className="grid gap-3 rounded-md border border-line bg-canvas p-3" onSubmit={submit}>
    <div className="grid max-w-48 gap-1">
      <label htmlFor={`member-role-${member.id}`}>Role</label>
      <select id={`member-role-${member.id}`} value={role} disabled={busy || lastOwner} onChange={event => setRole(event.target.value as MembershipRole)}>
        <option>Developer</option><option>Owner</option>
      </select>
    </div>
    {role === 'Developer' && <fieldset className="grid gap-2" disabled={busy}>
      <legend className="mb-1 text-sm font-semibold">Permissions</legend>
      <label className="flex items-center gap-2">
        <input type="checkbox" checked={canBuild} onChange={event => setCanBuild(event.target.checked)} /> Build images
      </label>
      <label className="flex items-center gap-2">
        <input type="checkbox" checked={canPublish} onChange={event => setCanPublish(event.target.checked)} /> Publish candidates
      </label>
    </fieldset>}
    {role === 'Owner' && <p className="text-sm text-muted">Owners have all organization permissions.</p>}
    <div className="flex flex-wrap gap-2">
      <button className="primary" disabled={busy || lastOwner || role === member.role && canBuild === member.canBuild && canPublish === member.canPublish}>Save access</button>
      <button type="button" className="secondary" onClick={onCancel} disabled={busy}>Cancel</button>
    </div>
  </form>
}
