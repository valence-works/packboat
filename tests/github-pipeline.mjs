import assert from 'node:assert/strict'
import { execFile, spawnSync } from 'node:child_process'
import { copyFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

/**
 * Runs samples/github-pipeline/deploy.cs, with the client from this repository as its package, against the real portal, worker and runner. It uploads
 * a package, builds and publishes an image and saves a version with it. This Packboat has no environment in Azure, so there it ends.
 */
export async function proveGitHubPipeline({ root, portalUrl, environment, organization, project, firstImage, packageVersion, run, docker, localImages }) {
  const made = spawnSync('dotnet', [resolve(root, 'tests/RegistryFixture/bin/Debug/net10.0/Nuplane.Portal.RegistryFixture.dll'), '--create-key', organization],
    { cwd: root, encoding: 'utf8', env: { ...process.env, ...environment } })
  assert.equal(made.status, 0, made.stderr || made.stdout)
  const key = made.stdout.trim()
  const api = async (path, body) => {
    const response = await fetch(portalUrl + '/api/v1' + path, { method: body ? 'POST' : 'GET', body: body && JSON.stringify(body),
      headers: { Authorization: 'Bearer ' + key, 'Content-Type': 'application/json' } })
    const text = await response.text()
    assert.ok(response.ok, `${path}: ${text}`)
    return JSON.parse(text)
  }
  const saved = await api('/applications', { file: JSON.stringify({ packboat: 1, name: 'Greeter', services: { api: { image: firstImage, port: 8080, path: '/' } } }) })
  assert.deepEqual([saved.name, saved.version], ['greeter', 1])
  const { name } = (await api('/projects')).find(row => row.title === project)

  // Outside the repository, because its settings for .NET don't exist where people use this.
  const folder = await mkdtemp(join(tmpdir(), 'packboat-pipeline-'))
  try {
    await copyFile(resolve(root, 'samples/github-pipeline/deploy.cs'), join(folder, 'deploy.cs'))
    await writeFile(join(folder, 'Directory.Build.props'), '<Project><PropertyGroup><TargetFrameworks>net8.0;net9.0</TargetFrameworks></PropertyGroup></Project>')
    // The client from this repository, under the version that the example asks for. NuGet remembers packages, so this run has its own memory.
    await writeFile(join(folder, 'Directory.Packages.props'), '<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>')
    const version = /^#:package ValenceWorks\.Packboat\.Client@(\S+)$/m.exec(await readFile(join(folder, 'deploy.cs'), 'utf8'))[1]
    run(['dotnet', 'pack', 'src/Client', '-o', join(folder, 'packages'), `-p:Version=${version}`, '--nologo'])
    await writeFile(join(folder, 'nuget.config'), `<configuration>
      <packageSources><clear /><add key="here" value="packages" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
      <packageSourceMapping>
        <packageSource key="here"><package pattern="ValenceWorks.Packboat.Client" /></packageSource>
        <packageSource key="nuget.org"><package pattern="*" /></packageSource>
      </packageSourceMapping>
    </configuration>`)
    run(['dotnet', 'pack', 'src/HelloFeature', '-o', folder, `-p:PackageVersion=${packageVersion}`, '--nologo'])
    // The package feed of the project runs in this process, so this may not keep it from answering.
    const { status, stdout, stderr } = await start('dotnet', ['run', '--file', 'deploy.cs', '--', `Acme.Hello.${packageVersion}.nupkg`], { cwd: folder, timeout: 600_000,
      env: { ...process.env, NUGET_PACKAGES: join(folder, 'cache'), PACKBOAT_ADDRESS: portalUrl, PACKBOAT_KEY: key, PACKBOAT_PROJECT: name, PACKBOAT_APPLICATION: 'greeter', PACKBOAT_SERVICE: 'api', PACKBOAT_ENVIRONMENT: 'demo' } })
    assert.match(stderr, /^unknown-environment: /m, stdout + stderr)
    assert.equal(status, 1)
    const image = /^Built (.+@sha256:[0-9a-f]{64})$/m.exec(stdout)?.[1]
    assert.ok(image, stdout)
    assert.match(stdout, /^Deploying version 2 of Greeter to demo$/m)
    assert.match((await api('/applications/greeter/versions/2')).file, new RegExp(image.split('@')[1]))
    localImages.push(image)
    docker('pull', image)
    const [build] = await api(`/projects/${name}/builds`)
    assert.deepEqual([build.status, build.step, build.image, build.packages.find(row => row.id.toLowerCase() === 'acme.hello').version], ['succeeded', 'publish', image, packageVersion])
  } finally {
    const repository = firstImage.slice(0, firstImage.lastIndexOf(':'))
    for (const tag of docker('image', 'ls', '--format', '{{.Tag}}', repository).split('\n').filter(tag => tag.startsWith('candidate-')))
      localImages.push(`${repository}:${tag}`, tag.replace('candidate-', 'nuplane-local/candidate:'))
    await rm(folder, { recursive: true, force: true })
  }
}

function start(program, args, options) {
  return new Promise(resolve => {
    const child = execFile(program, args, { maxBuffer: 8 * 1024 * 1024, ...options }, (error, stdout, stderr) =>
      resolve({ status: child.exitCode, stdout, stderr: error && !(child.exitCode > 0) ? `${stderr}\n${error.message}` : stderr }))
  })
}
