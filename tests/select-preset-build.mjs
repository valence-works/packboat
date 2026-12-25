import assert from 'node:assert/strict'

// Require an exact build before driving the visible publication or deployment actions.
export async function selectPresetBuild(page, endpoint, buildId) {
  const catalog = await (await page.request.get(endpoint)).json()
  const profile = buildId === undefined ? catalog :
    [catalog, ...catalog.alternatives].find(p => p.latest?.reviewId === buildId)
  assert.ok(profile, 'Requested build is not the latest build of an installed preset')
  assert.equal(profile.latest.state, 'Succeeded')
  const panel = page.getByRole('region', { name: 'Application preset' })
  await panel.getByRole('combobox', { name: 'Application preset' }).selectOption(profile.preset.id)
  await panel.locator('a[href$="/' + profile.latest.reviewId + '/plan.json"]').waitFor()
  return { profile, panel }
}
