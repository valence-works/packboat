import { useEffect, useState, type FormEvent } from 'react'
import { callApi, type Organization } from '../api'
import { EmptyState, EntityIcon, StatusBadge } from '../design/Primitives'

export type Role = { name: string; builtIn: boolean; permissions: string[]; projects: string[] | null; environments: string[] | null }
type Member = { id: string; name: string | null; email: string | null; roles: string[]; groups: string[]; permissions: string[]; revision: number }
type Invitation = { id: string; email: string; roles: string[]; expiresAt: string; sentAt: string | null; evenIfMember: boolean }
export type CreatedInvitation = { invitation: Invitation; link: string }
type Confirmation = { kind: 'member' | 'invitation'; id: string }

const allows: Record<string, string> = {
  reader: 'Sees applications, projects and infrastructure',
  builder: 'Edits and deploys applications, changes settings and builds images',
  publisher: 'Publishes images',
  developer: 'Edits and deploys applications, changes settings, and builds and publishes images',
  pipeline: 'What an automatic build needs: applications, projects and images',
  owner: 'Everything in this organization',
  administrator: 'Everything in this organization, and all organizations of this Packboat',
}

function memberName(member: Member) {
  return member.name ?? member.email ?? `Member ${member.id.slice(0, 8)}`
}

function isOwner(member: Member) {
  // The provider can end what a group gives, so that doesn't count.
  return member.roles.some(role => role === 'owner' || role === 'administrator')
}

/** The roles that this person can give to others. Nobody gives more than they have, and people can't have a role that only reaches a part of the organization. */
export function rolesToGive(roles: Role[], organization: Organization) {
  return roles.filter(role => !role.projects && !role.environments && role.permissions.every(permission => organization.permissions.includes(permission)))
}

export function OrganizationMembers({ organization, token, roles, sendsInvitations, invitationsRevision, onMembershipChanged }: {
  organization: Organization; token: string; roles: Role[]; sendsInvitations: boolean; invitationsRevision: number; onMembershipChanged: () => void
}) {
  const [members, setMembers] = useState<Member[]>()
  const [invitations, setInvitations] = useState<Invitation[]>()
  const [editing, setEditing] = useState<string>()
  const [confirmation, setConfirmation] = useState<Confirmation>()
  const [revision, setRevision] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const caller = { token, organization: organization.slug }

  useEffect(() => {
    const controller = new AbortController()
    const caller = { token, organization: organization.slug, signal: controller.signal }
    Promise.all([callApi<Member[]>('/members', caller), callApi<Invitation[]>('/invitations', caller)]).then(([members, invitations]) => {
      if (controller.signal.aborted) return
      setMembers(members)
      setInvitations(invitations)
    }, reason => {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : 'Could not load organization access.')
    })
    return () => controller.abort()
  }, [organization.slug, token, revision, invitationsRevision])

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

  function updateMember(member: Member, roles: string[]) {
    void run(async () => {
      const updated = await callApi<Member>(`/members/${member.id}`, { ...caller, method: 'PUT', body: { roles, basedOn: member.revision } })
      setMembers(value => value?.map(row => row.id === updated.id ? updated : row))
      if (member.id === organization.memberId) onMembershipChanged()
    }, 'Member access updated.')
  }

  function removeMember(member: Member) {
    void run(async () => {
      await callApi(`/members/${member.id}?basedOn=${member.revision}`, { ...caller, method: 'DELETE' })
      refresh()
      if (member.id === organization.memberId) onMembershipChanged()
    }, 'Member removed.')
  }

  function revokeInvitation(invitation: Invitation) {
    void run(async () => {
      await callApi(`/invitations/${invitation.id}`, { ...caller, method: 'DELETE' })
      setInvitations(value => value?.filter(row => row.id !== invitation.id))
    }, 'Invitation revoked.')
  }

  function resendInvitation({ email, roles, evenIfMember }: Invitation) {
    void run(async () => {
      const { invitation } = await callApi<CreatedInvitation>('/invitations', { ...caller, method: 'POST', body: { email, roles, evenIfMember } })
      refresh()
      if (!invitation.sentAt) throw new Error('Email delivery could not be confirmed. You can resend the new invitation.')
    }, 'Invitation emailed with a new link.')
  }

  function isLastOwner(member: Member) {
    return isOwner(member) && members?.filter(isOwner).length === 1
  }

  /** Nobody changes somebody who may do more than they may themselves. */
  function canChange(member: Member) {
    return member.permissions.every(permission => organization.permissions.includes(permission))
  }

  return <>
    {error && <p className="notice" role="alert">{error}</p>}
    {notice && <p className="text-sm text-success" role="status">{notice}</p>}
    <section className="panel" aria-labelledby="access-members-title">
      <header className="flex flex-wrap items-center justify-between gap-2">
        <div className="pb-entity-heading"><EntityIcon kind="team" size={48} /><h2 id="access-members-title">Members</h2></div>
        <button type="button" className="secondary" disabled={busy} onClick={refresh}>Refresh access</button>
      </header>
      {members ? <ul className="mt-2 divide-y divide-line">
        {members.map(member => <li key={member.id} className="grid gap-3 py-3 last:pb-0" aria-label={memberName(member)}>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0">
              <strong className="wrap-anywhere">{memberName(member)}</strong>
              {member.id === organization.memberId && <span className="ml-2 text-sm text-muted">(you)</span>}
              {member.email && member.email !== memberName(member) && <p className="text-sm text-muted wrap-anywhere">{member.email}</p>}
            </div>
            <div className="flex flex-wrap items-center gap-2">
              {[...member.roles, ...member.groups.map(group => `Group ${group}`)].map(role => <StatusBadge key={role}>{role}</StatusBadge>)}
              {canChange(member) && <button type="button" className="secondary" disabled={busy} onClick={() => {
                setConfirmation(undefined)
                setEditing(editing === member.id ? undefined : member.id)
              }}>Edit access</button>}
              {canChange(member) && !isLastOwner(member) && <button type="button" className="secondary" disabled={busy} onClick={() => {
                setEditing(undefined)
                setConfirmation({ kind: 'member', id: member.id })
              }}>Remove</button>}
            </div>
          </div>
          <p className="text-sm text-muted">
            {isLastOwner(member) ? 'The last owner, so they keep that role' : describe(member, roles)}
          </p>
          {editing === member.id && <MemberEditor key={member.revision} member={member} roles={rolesToGive(roles, organization)} lastOwner={isLastOwner(member)} busy={busy}
            onSave={roles => updateMember(member, roles)} onCancel={() => setEditing(undefined)} />}
          {confirmation?.kind === 'member' && confirmation.id === member.id && <Confirm label="Remove member" busy={busy}
            cancel={() => setConfirmation(undefined)} confirm={() => removeMember(member)}>
            Remove <strong>{memberName(member)}</strong> from {organization.name}?
          </Confirm>}
        </li>)}
      </ul> : !error && <p className="mt-3 text-sm text-muted" role="status">Loading members…</p>}
    </section>
    <section className="panel" aria-labelledby="access-invitations-title">
      <div className="pb-entity-heading"><EntityIcon kind="organization" size={44} /><h2 id="access-invitations-title">Pending invitations</h2></div>
      {invitations ? invitations.length ? <ul className="mt-2 divide-y divide-line">
        {invitations.map(invite => <li key={invite.id} className="grid gap-3 py-3 last:pb-0" aria-label={invite.email}>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0">
              <strong className="wrap-anywhere">{invite.email}</strong>
              <p className="text-sm text-muted">{invite.roles.join(', ')} · Expires <time dateTime={invite.expiresAt}>{new Date(invite.expiresAt).toLocaleDateString()}</time></p>
              {invite.evenIfMember && <p className="text-sm text-muted">Works after Packboat changes to another sign-in provider</p>}
              {invite.sentAt && <p className="text-sm text-muted">Email sent</p>}
            </div>
            <div className="flex flex-wrap gap-2">
              {sendsInvitations && <button type="button" className="secondary" disabled={busy}
                onClick={() => resendInvitation(invite)}>{invite.sentAt ? 'Resend email' : 'Send email'}</button>}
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

function describe(member: Member, roles: Role[]) {
  if (!member.roles.length) return 'What their groups at the provider give them'
  return member.roles.map(name => allows[name] ?? roles.find(role => role.name === name)?.permissions.join(', ')).filter(Boolean).join(' · ')
}

function MemberEditor({ member, roles, lastOwner, busy, onSave, onCancel }: {
  member: Member; roles: Role[]; lastOwner: boolean; busy: boolean; onSave: (roles: string[]) => void; onCancel: () => void
}) {
  const [chosen, setChosen] = useState(member.roles)
  const unchanged = chosen.length === member.roles.length && chosen.every(role => member.roles.includes(role))

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    onSave(chosen)
  }

  return <form className="grid gap-3 rounded-md border border-line bg-canvas p-3" onSubmit={submit}>
    <fieldset className="grid gap-3" disabled={busy}>
      <legend className="mb-1 text-sm font-semibold">Roles</legend>
      {roles.map(({ name, permissions }) => <div key={name} className="grid grid-cols-[auto_1fr] items-baseline gap-x-2">
        <input id={`role-${member.id}-${name}`} aria-describedby={`role-${member.id}-${name}-allows`} type="checkbox" checked={chosen.includes(name)}
          disabled={lastOwner && member.roles.includes(name) && (name === 'owner' || name === 'administrator')}
          onChange={event => setChosen(event.target.checked ? [...chosen, name] : chosen.filter(role => role !== name))} />
        <label htmlFor={`role-${member.id}-${name}`}>{name}</label>
        <span id={`role-${member.id}-${name}-allows`} className="col-start-2 text-sm text-muted wrap-anywhere">{allows[name] ?? permissions.join(', ')}</span>
      </div>)}
    </fieldset>
    <div className="flex flex-wrap gap-2">
      <button className="primary" disabled={busy || unchanged || !chosen.length && !member.groups.length}>Save access</button>
      <button type="button" className="secondary" onClick={onCancel} disabled={busy}>Cancel</button>
    </div>
  </form>
}
