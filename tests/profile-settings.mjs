import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, readdir, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function checkProfileSettings(actor, run, directory) {
  const { api, context, csrfToken } = actor
  const headers = { 'X-CSRF': csrfToken }
  const archive = resolve(directory, 'configuration-check.nupkg')
  const shadowArchive = resolve(directory, 'configuration-shadow.nupkg')
  run(['python3', '-c', `
from json import dumps
from sys import argv
from zipfile import ZIP_DEFLATED, ZipFile
with ZipFile(argv[1], 'w', compression=ZIP_DEFLATED) as package:
    package.writestr('Acme.ConfigurationCheck.nuspec', '<package><metadata><id>Acme.ConfigurationCheck</id><version>1.0.0</version><authors>Test</authors><description>Profile settings check</description></metadata></package>')
    package.writestr('lib/net10.0/_._', '')
    package.writestr('elsa-package.json', '''{"schemaVersion":"1.0","features":[
      {"id":"Acme.Required","typeName":"Acme.RequiredFeature","extensions":{"cshellsFeatureName":"Required"},"settings":[
        {"name":"Count","jsonType":"integer","clrType":"System.Int32","required":true,"validation":{"required":true}},
        {"name":"Enabled","jsonType":"boolean","required":false,"defaultValue":false,"extensions":{"nullable":false}},
        {"name":"Maybe","jsonType":"string","extensions":{"nullable":true}},
        {"name":"Label","jsonType":"string"},
        {"name":"Items","jsonType":"array"},
        {"name":"Token","jsonType":"string","secret":true,"required":true,"defaultValue":"fixture-sensitive-default"},
        {"name":"Unresolved","jsonType":"integer","required":true,"extensions":{"nullable":false}}
      ]},
      {"id":"Parent","dependencies":[{"featureId":"Acme.Required"}]},
      {"id":"Optional","dependencies":[{"featureId":"Acme.Required","optional":true}]},
      {"id":"Cycle","dependencies":[{"featureId":"Cycle"}]}
    ]}''')
    package.writestr('lib/net10.0/oversized-evidence.dll', bytes(32 * 1024 * 1024 + 1))
with ZipFile(argv[2], 'w') as package:
    package.writestr('Acme.ConfigurationShadow.nuspec', '<package><metadata><id>Acme.ConfigurationShadow</id><version>1.0.0</version><authors>Test</authors><description>Alternate feature declaration</description></metadata></package>')
    package.writestr('elsa-package.json', dumps({"features":[{"id":"Required","settings":[{"name":"Token","jsonType":"string"}]}]}))
`, archive, shadowArchive])
  async function upload(file) {
    const response = await context.request.post(api + '/packages', {
      headers: { ...headers, 'Content-Type': 'application/octet-stream' }, data: await readFile(file),
    })
    assert.equal(response.status(), 200, await response.text())
    return (await response.json()).id
  }
  const id = await upload(archive)
  const shadow = await upload(shadowArchive)
  const getProfile = () => context.request.get(api + '/profile').then(response => response.json())
  const previous = await getProfile()
  const metadata = await context.request.get(api + '/packages/' + id + '/features')
  const [feature] = await metadata.json()
  assert.equal(feature.settings.find(s => s.name === 'Count').required, true)
  assert.equal(feature.settings.find(s => s.name === 'Unresolved').requirementUnknown, true)
  assert.equal(feature.settings.find(s => s.name === 'Enabled').defaultSource, null)
  assert.ok(!(await metadata.text()).includes('fixture-sensitive-default'))

  const review = (shellSettings, packageIds = [id], current = previous) => context.request.post(api + '/profile/plans', {
    headers, data: { packageIds, shellSettings, projectRevision: current.projectRevision, profilePlanId: current.profilePlanId },
  })
  const profile = features => ({ CShells: { Shells: { north: { Features: features } } } })
  const named = (settings, values = {}) => ({ CShells: { Shells: { north: { Values: values, Features: { Required: settings } } } } })
  for (const [source, error] of [
    [named({ Count: '$value:Absent' }), /Required:Count refers to a missing named value/],
    [named({ Count: '$value:Limit' }, { Limit: 2147483648 }), /Count requires an integer/],
    [named({ Count: 1, Label: '$value:Limit' }, { Limit: 42 }), /Label requires valid text/],
    [named({ Count: 1, Enabled: '$value:Flag' }, { Flag: 'fixture-secret' }), /Enabled requires a boolean/],
    [named({ Count: 1, Token: '$value:Runtime' }, { Runtime: 'fixture-secret' }), /Token is supplied at runtime/],
    [named({ Count: '$value:Limit' }, { Limit: { invalid: true } }), /invalid Values/],
    [profile({ Parent: true }), /Count requires an authored value/],
    [profile({ Cycle: true }), /circular feature dependency/],
    [{ Required: { Count: 2 }, ...profile({ Required: { Enabled: false } }) }, /Count requires an authored value/],
    [profile({ Required: true }), /Count requires an authored value/],
    [profile({ Required: { Count: null } }), /Count requires a non-empty value/],
    [profile([{ name: 'Required', Settings: { cOuNt: 'overflow' } }]), /Count requires an integer/],
    [profile({ Required: { Count: 2147483648 } }), /Count requires an integer/],
    [profile({ Required: { Count: 0, Enabled: null } }), /Enabled requires a boolean/],
    [profile({ Required: { Count: '0', Token: 'fixture-secret' } }), /Token is supplied at runtime/],
    [profile([{ Name: 'Required', Count: 0, Token: 'fixture-secret' }]), /Token is supplied at runtime/],
    [profile([{ Name: 'Required', Settings: { Count: 0, Token: 'fixture-secret' } }]), /Token is supplied at runtime/],
    [profile([{ Name: 'Required', Token: 'fixture-secret', Settings: { Count: 0 } }]), /invalid Features syntax/],
    [{ 'CShells:Shells:north:Configuration:Required:Token': 'fixture-secret' }, /Token is supplied at runtime/],
    [{ Required: { Token: 'fixture-secret' } }, /Token is supplied at runtime/],
  ]) {
    const response = await review(source)
    assert.equal(response.status(), 400, await response.text())
    assert.match((await response.json()).error, error)
    assert.ok(!(await response.text()).includes('fixture-secret'))
  }
  const duplicated = await review(profile({ Required: { Token: 'fixture-secret' } }), [shadow, id])
  assert.equal(duplicated.status(), 400, await duplicated.text())
  assert.match((await duplicated.json()).error, /Token is supplied at runtime/)
  assert.deepEqual(await getProfile(), previous)
  if (process.argv.includes('--profile-settings')) {
    await checkDraftProtection(actor, id, shadow, profile, false, directory)
    await checkDraftProtection(actor, id, shadow, profile, true, directory)
  }
  const sparse = {
    CShells: { Shells: {
      north: { Values: { Limit: 0, Flag: false }, Configuration: { Required: { Count: '$value:Overridden' } }, Features: [
        { nAmE: 'Required', Settings: { cOuNt: '$value:limit', Enabled: '$value:Flag', Maybe: null, Label: '', Items: [], Unknown: { x: 1 } } },
      ] },
      south: { Values: {}, Features: { Required: false, Optional: true, Unknown: { Keep: ['$value:Conditional'] } } },
      west: { Features: { Required: { Count: 0, Enabled: false, Label: '$value:Literal' } } },
      east: { Values: { Limit: 3 }, Configuration: { Required: { Count: '$value:Limit' } }, Features: { Parent: true } },
    } },
  }
  const historical = previous.planId ? await context.request.get(api + '/operations/' + previous.planId + '/inputs') : null
  const original = historical?.ok() ? await historical.body() : null
  const accepted = await review(sparse)
  assert.equal(accepted.status(), 202, await accepted.text())
  const saved = await getProfile()
  assert.deepEqual(JSON.parse(saved.shellSettings), sparse)
  const reset = structuredClone(sparse)
  delete reset.CShells.Shells.north.Features[0].Settings.Maybe
  const acceptedReset = await review(reset, [id], saved)
  assert.equal(acceptedReset.status(), 202, await acceptedReset.text())
  const savedReset = await getProfile()
  assert.notEqual(savedReset.profilePlanId, saved.profilePlanId)
  assert.deepEqual(JSON.parse(savedReset.shellSettings), reset)
  if (original) assert.deepEqual(await (await context.request.get(api + '/operations/' + previous.planId + '/inputs')).body(), original)
}

async function checkDraftProtection({ api, context, project }, protectedId, shadowId, profile, shared, directory) {
  const page = await context.newPage()
  try {
    await page.goto(new URL('/?view=profile&project=' + project.id, api).href)
    const sections = page.getByRole('navigation', { name: 'Build plan sections' })
    const openLibrary = () => page.getByText('Package library and archives', { exact: true }).click()
    const library = page.getByLabel('Add from package library', { exact: true })
    await openLibrary()
    await library.selectOption(shadowId)
    await sections.getByRole('button', { name: 'Configuration' }).click()
    const openRaw = () => page.getByText('Shell settings JSON', { exact: true }).click()
    await openRaw()
    const raw = page.getByLabel('Profile shell settings JSON')
    const unprotected = profile({ Required: { Token: 'private-fixture-a', toKEN: '$value:Runtime', Unrelated: 'keep' } })
    unprotected.CShells.Shells.north.Values = { runtime: 'private-fixture-b', RetryLimit: 3 }
    if (shared) unprotected.CShells.Shells.north.Features.Required.Label = '$value:RUNTIME'
    unprotected.CShells.Shells.south = {
      Features: { ' Required ': { Token: '$value:Runtime' } }, Values: { Runtime: 'private-fixture-c' },
    }
    await raw.fill(JSON.stringify(unprotected))
    await sections.getByRole('button', { name: 'Packages' }).click()
    await openLibrary()
    await library.selectOption(protectedId)
    await sections.getByRole('button', { name: 'Configuration' }).click()
    const clean = page.getByRole('button', { name: 'Remove runtime inputs from draft' })
    await clean.waitFor()
    const snapshot = () => page.evaluate(() => JSON.parse(Object.entries(sessionStorage)
      .find(([key]) => key.includes('packboat.profile'))?.[1] ?? 'null'))
    if (shared) {
      const replacement = page.getByLabel('Replacement for north · RUNTIME')
      await replacement.waitFor()
      assert.equal(await snapshot(), null)
      assert.doesNotMatch(await page.getByRole('main').innerText(), /private-fixture/)
      await page.setViewportSize({ width: 390, height: 900 })
      await clean.scrollIntoViewIfNeeded()
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      await page.screenshot({ path: resolve(directory, 'shared-replacement-mobile.png') })
      await page.setViewportSize({ width: 1440, height: 900 })
      await page.screenshot({ path: resolve(directory, 'shared-replacement.png') })
      await replacement.fill('null')
      await clean.click()
      await page.getByText(/Use a JSON string/).waitFor()
      assert.equal(await snapshot(), null)
      await replacement.fill('"Public label"')
      await replacement.press('Enter')
    }
    const saved = await snapshot()
    assert.ok(saved.draft.packageIds.includes(protectedId))
    assert.doesNotMatch(saved.draft.shellSettings, /private-fixture/)
    if (!shared) await clean.click()
    await openRaw()
    const cleaned = profile({ Required: { Unrelated: 'keep' } })
    cleaned.CShells.Shells.north.Values = { RetryLimit: 3 }
    cleaned.CShells.Shells.south = { Features: { ' Required ': {} }, Values: {} }
    if (shared) {
      cleaned.CShells.Shells.north.Features.Required.Label = '$value:RUNTIME'
      cleaned.CShells.Shells.north.Values.runtime = 'Public label'
      assert.deepEqual(JSON.parse(saved.draft.shellSettings), cleaned)
      await page.reload()
      await openRaw()
    }
    assert.deepEqual(JSON.parse(await raw.inputValue()), cleaned)
    await sections.getByRole('button', { name: 'Packages' }).click()
    await page.getByRole('button', { name: /^Remove acme\.configurationshadow$/i }).click()
    await page.getByRole('button', { name: 'Add packages', exact: true }).click()
    await page.getByRole('button', { name: 'Review build plan', exact: true }).press('Enter')
    const rejected = page.waitForResponse(response => response.url() === api + '/profile/plans' && response.request().method() === 'POST')
    await page.getByRole('button', { name: 'Resolve build manifest', exact: true }).press('Enter')
    assert.equal((await rejected).status(), 400)
    await page.getByRole('alert').filter({hasText:'Count requires an authored value'}).waitFor()
    await page.screenshot({path: resolve(directory, shared ? 'build-review-shared-required.png' : 'build-review-required.png'), fullPage: true})
    await page.getByRole('button', {name:'Edit configuration',exact:true}).press('Enter')
    await openRaw()
    assert.deepEqual(JSON.parse(await raw.inputValue()), cleaned)
    const editKey = JSON.stringify(['north', 'Required', 'Items'])
    const memoryKey = JSON.stringify(['north', 'Required'])
    await page.evaluate(({ editKey, memoryKey }) => {
      const [key, value] = Object.entries(sessionStorage).find(([name]) => name.includes('packboat.profile'))
      const saved = JSON.parse(value)
      saved.draft.fieldEdits = { broken: '1', [editKey]: '[' }
      saved.draft.remembered = { broken: { Other: 'value' }, [memoryKey]: '{"Unrelated":"remembered"}' }
      sessionStorage.setItem(key, JSON.stringify(saved))
    }, { editKey, memoryKey })
    await page.reload()
    await openRaw()
    await raw.fill(JSON.stringify(profile({ Required: { Unrelated: 'kept on reload' } })))
    const restored = await page.evaluate(() => JSON.parse(Object.entries(sessionStorage)
      .find(([key]) => key.includes('packboat.profile'))[1]).draft)
    assert.deepEqual(restored.fieldEdits, { [editKey]: '[' })
    assert.deepEqual(restored.remembered, { [memoryKey]: '{"Unrelated":"remembered"}' })
  } finally { await page.close() }
}

export async function proveJint({ actor, portalUrl, directory, source, until, run, localImages }) {
  const { page, context, api, project } = actor
  const archives = (await readdir(source)).filter(file => file.endsWith('.nupkg')).sort()
  const selected = 'Elsa.Expressions.JavaScript.Jint.4.0.24-preview.nupkg'
  assert.ok(archives.includes(selected))
  const digest = 'f8a754d4cd533872cbc8b6b282fbe4908dceb4a0e47488005c03d47225877d5c17c2063b5897a5925b0d4976e714528297e0209cfa3ea3a9e8e182e35f26827d'
  assert.equal(createHash('sha512').update(await readFile(resolve(source, selected))).digest('hex'), digest)
  const profile = portalUrl + '?view=profile&project=' + project.id
  await page.goto(profile)
  await page.getByText('Package library and archives', { exact: true }).click()
  const supporting = archives.filter(file => file !== selected).map(file => resolve(source, file))
  for (const file of [resolve(source, selected), ...supporting, resolve(directory, 'Acme.Hello.0.1.0.nupkg')]) {
    const uploaded = page.waitForResponse(response => response.url() === api + '/packages' && response.request().method() === 'POST')
    await page.getByLabel('Package archive', { exact: true }).setInputFiles(file)
    await page.getByRole('button', { name: /Import archive into package library/ }).click()
    const response = await uploaded
    assert.equal(response.status(), 200)
    const packageId = file.split('/').at(-1).match(/^(.+?)\.\d+\.\d+\.\d+/)[1].toLowerCase()
    await page.getByRole('button', { name: 'Remove ' + packageId, exact: true }).waitFor()
    await page.waitForFunction(() => document.querySelector('input[type=file]').value === '')
  }
  const sections = page.getByRole('navigation', { name: 'Build plan sections' })
  await sections.getByRole('button', { name: 'Features' }).click()
  const jitter = page.getByRole('checkbox', { name: 'JavaScript Jint engine' })
  await jitter.focus()
  await jitter.press('Space')
  const jintCard = page.getByRole('heading', { name: 'JavaScript Jint engine', exact: true }).locator('..')
  await jintCard.getByText('Using defaults', { exact: true }).waitFor()
  await page.reload()
  await jitter.waitFor()
  assert.ok(await jitter.isChecked())
  await page.setViewportSize({ width: 390, height: 900 })
  await page.evaluate(() => window.scrollTo(0, 0))
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
  await page.screenshot({ path: resolve(directory, 'jint-after-mobile.png') })
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.screenshot({ path: resolve(directory, 'jint-after.png'), fullPage: true })
  async function resolvePlan(previousPlan) {
    await page.getByRole('button', { name: 'Review build plan', exact: true }).click()
    await page.getByRole('heading', { name: 'Review build plan', exact: true }).waitFor()
    if (!previousPlan) {
      await page.screenshot({ path: resolve(directory, 'jint-build-review.png'), fullPage: true })
      await page.setViewportSize({ width: 320, height: 900 })
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
      await page.screenshot({ path: resolve(directory, 'jint-build-review-mobile.png'), fullPage: true })
      await page.setViewportSize({ width: 1440, height: 900 })
    }
    const posted = page.waitForResponse(response => response.url() === api + '/profile/plans' && response.request().method() === 'POST')
    await page.getByRole('button', { name: 'Resolve build manifest' }).click()
    const submitted = await posted
    assert.equal(submitted.status(), 202, await submitted.text())
    await page.waitForURL(url => url.searchParams.has('operation') && url.searchParams.get('operation') !== previousPlan)
    return new URL(page.url()).searchParams.get('operation')
  }
  async function exportPlan(id, filename) {
    const response = await context.request.get(api + '/operations/' + id + '/inputs')
    assert.equal(response.status(), 200)
    const path = resolve(directory, filename)
    await writeFile(path, await response.body())
    return path
  }
  const plan = await resolvePlan()
  const operation = async id => (await context.request.get(api + '/operations/' + id)).json()
  const finished = async id => {
    const record = await until(async () => {
      const current = await operation(id)
      return ['Failed', 'Succeeded'].includes(current.status) && current
    }, 'Operation did not finish: ' + id, 180_000)
    assert.equal(record.status, 'Succeeded', record.error)
    return record
  }
  await finished(plan)
  const bundle = await exportPlan(plan, 'jint-inputs.zip')
  const settings = JSON.parse(run(['unzip', '-p', bundle, 'context/shells.json']))
  assert.equal(settings.CShells.Shells.demo.Features.JavaScriptJintEngine, true)
  const sources = JSON.parse(run(['unzip', '-p', bundle, 'package-sources.json']))
  const jint = sources.find(item => item.id === 'elsa.expressions.javascript.jint')
  assert.equal(Buffer.from(jint.sha512, 'base64').toString('hex'), digest)
  const buildResponse = page.waitForResponse(response => response.url() === api + '/builds/' + plan && response.request().method() === 'POST')
  await page.getByRole('button', { name: 'Build image', exact: true }).click()
  assert.equal((await buildResponse).status(), 202)
  await page.waitForURL(url => url.searchParams.has('operation') && url.searchParams.get('operation') !== plan)
  const build = new URL(page.url()).searchParams.get('operation')
  localImages.push('nuplane-local/candidate:' + build.replaceAll('-', ''))
  await finished(build)
  await page.goto(portalUrl + '?project=' + project.id + '&operation=' + build)
  await page.getByRole('button', { name: 'Publish candidate' }).waitFor()
  await page.screenshot({ path: resolve(directory, 'jint-verified-build.png'), fullPage: true })
  await page.goto(profile + '&operation=' + plan + '&section=features')
  await page.getByRole('button', { name: 'Configure JavaScript Jint engine' }).click()
  const statements = page.getByLabel('Max statements', { exact: true })
  assert.equal(await statements.inputValue(), '')
  await statements.fill('0')
  await sections.getByRole('button', { name: 'Features' }).click()
  await jintCard.getByText('1 override', { exact: true }).waitFor()
  await jitter.uncheck()
  await page.reload()
  await jitter.check()
  await page.getByRole('button', { name: 'Configure JavaScript Jint engine' }).click()
  assert.equal(await statements.inputValue(), '0')
  await page.screenshot({ path: resolve(directory, 'jint-override.png'), fullPage: true })
  await page.getByRole('button', { name: 'Reset Max statements' }).click()
  assert.equal(await statements.inputValue(), '')
  await statements.fill('100')
  await statements.clear()
  await page.getByRole('button', { name: 'Set Execution timeout to null' }).click()
  const raw = page.getByLabel('Profile shell settings JSON')
  const openRaw = async () => {
    if (!await raw.isVisible()) await page.getByText('Shell settings JSON', { exact: true }).click()
  }
  await openRaw()
  const jintInput = async () => JSON.parse(await raw.inputValue()).CShells.Shells.demo.Features.JavaScriptJintEngine
  assert.deepEqual(await jintInput(), { ExecutionTimeout: null })
  await page.reload()
  await page.getByRole('button', { name: 'Reset Execution timeout' }).waitFor()
  await openRaw()
  assert.deepEqual(await jintInput(), { ExecutionTimeout: null })
  const nullPlan = await resolvePlan(plan)
  await finished(nullPlan)
  const nullBundle = await exportPlan(nullPlan, 'jint-null-inputs.zip')
  const nullSettings = JSON.parse(run(['unzip', '-p', nullBundle, 'context/shells.json']))
  assert.deepEqual(nullSettings.CShells.Shells.demo.Features.JavaScriptJintEngine, { ExecutionTimeout: null })
  const reviewedNullBytes = await readFile(nullBundle)

  await page.goto(profile + '&operation=' + nullPlan + '&section=configuration')
  await page.getByRole('button', { name: 'Reset Execution timeout' }).click()
  await openRaw()
  assert.deepEqual(await jintInput(), {})
  const corrected = await raw.inputValue()
  await raw.fill('{')
  await page.getByRole('button', { name: 'Review build plan', exact: true }).click()
  await page.getByRole('alert').getByText('Check the shell settings JSON in Configuration before reviewing.').waitFor()
  assert.ok(await page.getByRole('button', { name: 'Resolve build manifest', exact: true }).isDisabled())
  await page.getByRole('button', { name: 'Edit configuration', exact: true }).click()
  assert.equal(await raw.inputValue(), '{')
  await raw.fill(corrected.replace(/"Configuration": \{/, '"Configuration":{"UnknownLargeInteger":9007199254740993,'))
  await page.reload()
  await statements.fill('12')
  await page.getByRole('button', { name: 'Reset Max statements' }).click()
  await openRaw()
  assert.match(await raw.inputValue(), /"UnknownLargeInteger":\s*9007199254740993/)
  const resetPlan = await resolvePlan(nullPlan)
  await finished(resetPlan)
  const resetBundle = await exportPlan(resetPlan, 'jint-reset-inputs.zip')
  const resetSettings = run(['unzip', '-p', resetBundle, 'context/shells.json'])
  assert.match(resetSettings, /"UnknownLargeInteger":\s*9007199254740993/)
  assert.deepEqual(JSON.parse(resetSettings).CShells.Shells.demo.Features.JavaScriptJintEngine, {})
  const historicalNull = await context.request.get(api + '/operations/' + nullPlan + '/inputs')
  assert.equal(historicalNull.status(), 200)
  assert.deepEqual(await historicalNull.body(), reviewedNullBytes)
  await writeFile(resolve(directory, 'jint-receipt.json'), JSON.stringify({ plan, build, nullPlan, resetPlan, digest, settings,
    executionTimeout: { authored: nullSettings.CShells.Shells.demo.Features.JavaScriptJintEngine,
      afterReset: JSON.parse(resetSettings).CShells.Shells.demo.Features.JavaScriptJintEngine,
      previousPlanPreserved: true },
  }, null, 2))
}
