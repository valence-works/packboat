import assert from 'node:assert/strict'

// The public API, called by somebody who is signed in, as the pages of the portal do.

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

const kinds = { '/base-images': 'BaseImage', '/feeds': 'Feed', '/registries': 'Registry' }

/** What the API just saved, as the portal lists it. That has its ID too. */
export async function findSaved(portalUrl, owner, organization, path, saved) {
  const { projects, resources } = await (await owner.context.request.get(`${portalUrl}/api/orgs/${organization}/workspace`)).json()
  const found = path === '/projects' ? projects.find(row => row.shortName === saved.name)
    : resources.find(row => row.kind === kinds[path] && (saved.image ? row.address === saved.image : row.shortName === saved.name))
  assert.ok(found, `${path} doesn't have ${JSON.stringify(saved)}`)
  return found
}

/** Saves a project, feed, registry or base image. Without a name it is a new one, which gets its short name from the title. */
export async function save(portalUrl, owner, organization, path, data) {
  const response = await callApi(portalUrl, owner, path, { organization, method: 'post', data: path === '/base-images' ? data : { name: null, ...data } })
  assert.equal(response.status(), data.name ? 200 : 201, await response.text())
  return findSaved(portalUrl, owner, organization, path, await response.json())
}
