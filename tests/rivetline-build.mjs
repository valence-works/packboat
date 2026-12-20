import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { createReadStream } from 'node:fs'
import { access, readFile } from 'node:fs/promises'
import { resolve } from 'node:path'

async function digest(path) {
  const hash = createHash('sha256')
  for await (const chunk of createReadStream(path)) hash.update(chunk)
  return 'sha256:' + hash.digest('hex')
}

export async function checkRivetlineBuild(planDir, jobDir) {
  const read = async path => JSON.parse(await readFile(path, 'utf8'))
  const plan = await read(resolve(planDir, 'recipe.lock.json'))
  const output = resolve(jobDir, 'distribution')
  const lock = resolve(output, 'distribution.lock.json')
  const receipt = await read(resolve(output, 'build-receipt.json'))
  assert.equal(receipt.lockSha256, await digest(lock))
  assert.equal(receipt.recipeSha256, await digest(resolve(jobDir, 'distribution.recipe.json')))
  assert.equal(await digest(resolve(jobDir, 'profile/shells.json')), 'sha256:' + plan.shellSettingsSha256.toLowerCase())
  const ordered = packages => packages.toSorted((a, b) => a.id.localeCompare(b.id))
  for (const { targets } of [await read(lock), receipt]) {
    assert.equal(targets.length, 1)
    assert.equal(targets[0].baseImage, plan.baseImageDigest)
    assert.equal(targets[0].platform, plan.platform)
    assert.deepEqual(ordered(targets[0].packages), ordered(plan.packages))
  }
  const [target] = receipt.targets
  assert.equal(target.archive, 'application.oci.tar')
  assert.equal(target.archiveSha256, await digest(resolve(output, target.archive)))
  const { result } = await read(resolve(jobDir, 'result.json'))
  assert.ok([target.imageManifestDigest, target.configDigest].includes(result.image))
  await access(resolve(jobDir, 'verified-image.tar'))
}
