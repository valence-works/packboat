import assert from 'node:assert/strict'

// Members and invitations, through the same API that programs use.

const slugs = new Map()

async function slugOf(portalUrl, actor, organization) {
  if (!slugs.has(organization))
    for (const { id, slug } of await (await actor.context.request.get(portalUrl + '/api/organizations')).json()) slugs.set(id, slug)
  assert.ok(slugs.has(organization), 'Nobody who works in this organization asked for its name yet')
  return slugs.get(organization)
}

/** @param organization Its ID, or nothing for what belongs to the whole installation. */
export async function callApi(portalUrl, actor, path, { organization, method = 'get', data } = {}) {
  const headers = { 'X-CSRF': actor.csrfToken }
  if (organization) headers['X-Organization'] = await slugOf(portalUrl, actor, organization)
  return actor.context.request[method](portalUrl + '/api/v1' + path, { headers, data })
}

export const secretOf = link => new URLSearchParams(new URL(link).hash.slice(1)).get('invite')

export async function invite(portalUrl, owner, organization, email, role = 'developer') {
  const response = await callApi(portalUrl, owner, '/invitations', { organization, method: 'post', data: { email, roles: [role] } })
  assert.equal(response.status(), 201, await response.text())
  const { invitation, link } = await response.json()
  return { ...invitation, token: secretOf(link) }
}

export async function readMembers(portalUrl, owner, organization) {
  const response = await callApi(portalUrl, owner, '/members', { organization })
  assert.equal(response.status(), 200, await response.text())
  return response.json()
}

export const setRole = (portalUrl, owner, organization, member, role) =>
  callApi(portalUrl, owner, '/members/' + member.id, { organization, method: 'put', data: { roles: [role], basedOn: member.revision } })

/** Lets somebody in who can only look. */
export async function makeReader(portalUrl, owner, organization, email) {
  const member = (await readMembers(portalUrl, owner, organization)).find(row => row.email === email)
  assert.equal((await setRole(portalUrl, owner, organization, member, 'reader')).status(), 200)
}
