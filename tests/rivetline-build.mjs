import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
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
  const { result: { plan } } = await read(resolve(planDir, 'result.json'))
  const output = resolve(jobDir, 'distribution')
  const lock = await read(resolve(jobDir, 'recipe.lock.json'))
  const receipt = await read(resolve(output, 'build-receipt.json'))
  for (const dir of [planDir, jobDir]) {
    assert.equal(receipt.lockSha256, await digest(resolve(dir, 'recipe.lock.json')))
    assert.equal(receipt.recipeSha256, await digest(resolve(dir, 'recipe.json')))
    assert.equal(await digest(resolve(dir, 'context/shells.json')), 'sha256:' + plan.shellSettingsSha256.toLowerCase())
  }
  assert.equal(lock.recipeSha256, receipt.recipeSha256)
  const ordered = packages => packages.toSorted((a, b) => a.id.localeCompare(b.id))
  for (const { targets } of [lock, receipt]) {
    assert.equal(targets.length, 1)
    assert.equal(targets[0].baseImage, plan.baseImageDigest)
    assert.equal(targets[0].platform, plan.platform)
    assert.deepEqual(ordered(targets[0].packages), ordered(plan.packages))
  }
  const [target] = receipt.targets
  assert.equal(target.basePlatformDigest, plan.basePlatformDigest)
  assert.equal(target.archive, 'application.oci.tar')
  assert.equal(target.archiveSha256, await digest(resolve(output, target.archive)))
  const { result } = await read(resolve(jobDir, 'result.json'))
  const verified = resolve(jobDir, 'verified-image.tar')
  await access(verified)
  // Docker can re-encode the OCI manifest on load. The saved manifest must
  // still identify the exact image configuration recorded by Rivetline.
  if (result.image !== target.imageManifestDigest && result.image !== target.configDigest) {
    assert.match(result.image, /^sha256:[0-9a-f]{64}$/)
    const entry = name => execFileSync('tar', ['-xOf', verified, name])
    const index = JSON.parse(entry('index.json'))
    assert.ok(index.manifests.some(item => item.digest === result.image))
    const manifest = entry('blobs/' + result.image.replace(':', '/'))
    assert.equal('sha256:' + createHash('sha256').update(manifest).digest('hex'), result.image)
    assert.equal(JSON.parse(manifest).config.digest, target.configDigest)
  }
}
