import assert from 'node:assert/strict'

export async function proveWorkshopBuild(actor, archive, waitNewOperation, waitStatus, localImages) {
  const { page, api } = actor
  const viewport = page.viewportSize()
  // Keep actual vertical scroll available on the compact workbench before and during review.
  await page.setViewportSize({width:viewport.width,height:Math.min(viewport.height,480)})
  await page.getByRole('link', { name: 'Build and publish', exact: true }).click()
  const workshop = page.getByRole('region', { name: 'Build and publish' })
  const historyLength = await page.evaluate(() => history.length)
  const writes = []
  function recordWrite(request) {
    if (request.method() === 'POST' && request.url().startsWith(api + '/')) writes.push(request.url().slice(api.length))
  }
  page.on('request', recordWrite)
  const board = await workshop.locator('.workshop-board').elementHandle()
  await workshop.getByLabel('Workshop package archive').setInputFiles(archive)
  const uploading = Promise.withResolvers()
  await page.route(api + '/packages', async route => {
    await uploading.promise
    await route.continue()
  }, { times: 1 })
  let scroll
  try {
    await workshop.getByRole('button', { name: 'Change NuGet package' })
      .dragTo(workshop.getByRole('button', { name: 'Review build plan for hello-host' }))
    await workshop.locator('footer').getByText('Uploading package', { exact: true }).waitFor()
    scroll = await page.evaluate(() => { window.scrollTo(0, 40); return window.scrollY })
    assert.ok(scroll > 0)
  } finally { uploading.resolve() }

  const planId = await waitNewOperation(actor, null)
  const plan = await waitStatus(actor, planId)
  assert.ok(plan.result.plan.packages.some(pkg => pkg.id.toLowerCase() === 'acme.hello' && pkg.version === '0.1.0'))
  const details = page.getByRole('region', { name: 'Operation details' })
  await details.getByRole('heading', { name: 'Build Manifest' }).waitFor()
  assert.equal(await board.evaluate(node => node.isConnected), true)
  assert.equal(await page.evaluate(() => window.scrollY), scroll)
  assert.equal(await page.evaluate(() => history.length), historyLength)
  assert.equal(writes.length, 2)
  assert.equal(writes[0], '/packages')
  assert.match(writes[1], /^\/plans\/[a-f0-9-]+$/)

  await page.reload()
  await details.getByRole('heading', { name: 'Build Manifest' }).waitFor()
  const restored = await workshop.locator('.workshop-board').elementHandle()
  await workshop.getByRole('button', { name: 'Build image', exact: true }).click()
  const buildId = await waitNewOperation(actor, planId)
  await waitStatus(actor, buildId)
  await workshop.getByRole('button', { name: 'Publish candidate', exact: true }).click()
  const publishId = await waitNewOperation(actor, buildId)
  const publication = await waitStatus(actor, publishId)
  const image = publication.result.image
  const tag = buildId.replaceAll('-', '')
  localImages.push(image, image.split('@')[0] + ':candidate-' + tag, 'nuplane-local/candidate:' + tag)
  assert.match(image, /@sha256:[0-9a-f]{64}$/)
  await workshop.getByText('Published', { exact: true }).waitFor()
  await page.getByRole('heading', { name: 'Recent results' }).waitFor()
  assert.equal(await restored.evaluate(node => node.isConnected), true)
  assert.equal(await page.evaluate(() => history.length), historyLength)
  assert.deepEqual(writes.slice(2), [`/builds/${planId}`, `/publications/${buildId}`])
  page.off('request', recordWrite)
  await page.setViewportSize(viewport)
}
