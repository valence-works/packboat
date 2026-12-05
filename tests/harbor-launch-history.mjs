import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { resolve } from 'node:path'

export async function proveHarborLaunchHistory({ developer, outsider, portalUrl, reviewedLaunch, image, docker, containers,
  until, stopRunner, startRunner, evidenceDirectory }) {
  const { project, context } = developer
  const base = developer.api + '/berth'
  const launch = { ...reviewedLaunch, id: randomUUID(), appPath: '/recovery-check' }
  const compact = id => id.replaceAll('-', '')
  const name = 'packboat-' + [project.organizationId, project.id, launch.id].map(compact).join('-')
  // Only this test owns this name. A collision makes the real create fail after the exact image is pulled.
  const collision = docker('create', '--name', name, image)
  containers.unshift(collision)
  let denied
  try {
    const accepted = await context.request.post(base, { headers: { 'X-CSRF': developer.csrfToken }, data: launch })
    assert.equal(accepted.status(), 202, await accepted.text())
    denied = await until(async () => {
      const response = await context.request.get(base + '/launches/' + launch.id)
      if (!response.ok()) return
      const { run } = await response.json()
      // A journal read preserves the phase reached when the command failed. Docker
      // reconciliation on the live Berth route later establishes the actual occupancy.
      return run.error && run
    }, 'Container creation diagnostic did not reach the journal')
  } finally { docker('rm', collision) }
  assert.equal(denied.containerId, null)
  assert.ok(denied.error)
  assert.equal(denied.image, image)
  const snapshot = async () => {
    const response = await context.request.get(base + '/launches')
    assert.equal(response.status(), 200)
    return (await response.json()).map(record => record.run.launch.id)
  }
  const before = await snapshot()
  assert.equal(before[0], launch.id)
  const listUrl = portalUrl + '/?' + new URLSearchParams({ view: 'harbor-review', organization: project.organizationId,
    project: project.id, facility: 'berth', berthTab: 'history' })
  const page = await context.newPage()
  const writes = []
  page.on('request', req => {
    if (new URL(req.url()).pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(req.method())) writes.push(req.method() + ' ' + req.url())
  })
  let interrupted = false
  try {
    await page.goto(listUrl)
    const inspector = page.getByRole('region', { name:'Project runtime receipt' })
    const history = inspector.getByRole('region', { name: 'Launch history' })
    const selected = history.getByRole('link').filter({ hasText: launch.id })
    await selected.waitFor()
    const detailUrl = new URL(await selected.getAttribute('href'), page.url()).href
    assert.equal(new URL(detailUrl).searchParams.get('launch'), launch.id)
    await selected.click()
    await history.getByText(denied.error, { exact: true }).waitFor()
    await history.getByText(image.split('@')[1], { exact: true }).waitFor()
    await history.getByText(launch.publicationId, { exact: true }).waitFor()
    await history.getByText(launch.containerPort + '/tcp', { exact: true }).waitFor()
    await history.getByText(launch.appPath, { exact: true }).waitFor()
    await history.getByText('No container recorded', { exact: true }).waitFor()
    await page.getByRole('navigation', { name: 'Packboat' }).getByRole('link', { name: 'Workbench' }).click()
    await page.goBack()
    await history.getByText(denied.error, { exact: true }).waitFor()
    await inspector.getByRole('button', { name: 'Overview', exact: true }).click()
    await inspector.getByText('No container occupies this runtime.', { exact: true }).waitFor()
    await inspector.getByRole('link', { name: 'View launch record' }).click()
    await page.reload()
    await history.getByText(launch.id, { exact: true }).waitFor()
    assert.equal(new URL(page.url()).searchParams.get('view'),'project-runtime')
    assert.equal(await page.locator('.harbor-map').count(),0)
    await page.screenshot({ path: resolve(evidenceDirectory, 'harbor-failed-launch.png') })

    await stopRunner()
    interrupted = true
    await history.getByText('The runner journal is unavailable.').waitFor()
    await history.getByText(/Showing the last journal read/).waitFor()
    await history.getByText(denied.error, { exact: true }).waitFor()
    await inspector.getByRole('button', { name: 'Overview', exact: true }).click()
    await inspector.getByText('Last known occupancy', { exact: true }).waitFor()
    await inspector.getByText('No container recorded', { exact: true }).waitFor()
    assert.equal(await inspector.getByRole('button', { name: /Stop container|Restart container|Remove container/ }).count(), 0)
    await page.goBack()
    await history.getByText(/Showing the last journal read/).waitFor()
    await page.screenshot({ path: resolve(evidenceDirectory, 'harbor-journal-offline.png') })

    const cold = await context.newPage()
    try {
      await cold.goto(detailUrl)
      await cold.getByText('The runner journal is unavailable.').waitFor()
      assert.equal(await cold.getByText(denied.error, { exact: true }).count(), 0)
    } finally { await cold.close() }
    const retry = page.waitForResponse(response => response.url() === base + '/launches/' + launch.id && response.status() === 503)
    await history.getByRole('button', { name: 'Check journal again' }).click()
    await retry
    await startRunner()
    interrupted = false
    await history.getByText(/Showing the last journal read/).waitFor({ state: 'detached' })
    await history.getByText(denied.error, { exact: true }).waitFor()
    await history.getByRole('link', { name: 'All launches' }).click()
    await history.getByRole('link').filter({ hasText: reviewedLaunch.id }).click()
    await history.getByText('Archived launch · Removed', { exact: true }).waitFor()
    assert.equal(await inspector.getByRole('button', { name: /Stop container|Restart container|Remove container/ }).count(), 0)
    assert.deepEqual(writes, [])
    assert.deepEqual(await snapshot(), before)
    assert.equal(docker('ps', '-aq', '--filter', 'name=^/' + name + '$'), '')
    const expiring = await context.browser().newContext({ storageState: await context.storageState() })
    try {
      const signedOut = await expiring.newPage()
      await signedOut.goto(detailUrl)
      const signedOutHistory = signedOut.getByRole('region', { name: 'Launch history' })
      await signedOutHistory.getByText(denied.error, { exact: true }).waitFor()
      await expiring.clearCookies()
      await signedOutHistory.getByText('Sign in to read this launch journal.').waitFor()
      assert.equal(await signedOutHistory.getByText(denied.error, { exact: true }).count(), 0)
      assert.equal(await signedOutHistory.getByText(launch.id, { exact: true }).count(), 0)
    } finally { await expiring.close() }
    const foreign = await outsider.context.newPage()
    try {
      await foreign.goto(detailUrl)
      await foreign.getByText('This project is unavailable.').waitFor()
      assert.equal(await foreign.getByText(launch.id, { exact: true }).count(), 0)
      assert.equal((await outsider.context.request.get(base + '/launches/' + launch.id)).status(), 404)
      assert.equal((await fetch(base + '/launches/' + launch.id)).status, 401)
    } finally { await foreign.close() }
    console.log('Authenticated Harbor history passed: failed create, exact reviewed inputs, archived deep link, outage, cold read, recovery, isolation, and zero UI writes.')
  } finally {
    if (interrupted) await startRunner()
    await page.close()
  }
}
