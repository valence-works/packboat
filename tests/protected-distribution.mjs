import assert from 'node:assert/strict'
import { spawn, execFileSync } from 'node:child_process'
import { createHash, randomBytes, randomUUID, sign, X509Certificate } from 'node:crypto'
import { createServer, request } from 'node:https'
import { copyFile, mkdtemp, mkdir, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { gunzipSync } from 'node:zlib'
import { buildRegistryFixture } from './registry-image.mjs'

const source = 'registry:2@sha256:a3d8aaa63ed8681a604f1dea0aa03f100d5895b6a58ace528858a7b332415373'
const repository = 'packboat/known-image',
  other = 'packboat/other-image'
const issuer = 'packboat-loopback-proof',
  audience = 'packboat-distribution'
const digest = (bytes) => 'sha256:' + createHash('sha256').update(bytes).digest('hex')
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim()
const directory = await mkdtemp(join(tmpdir(), 'packboat-protected-'))
const tls = join(directory, 'registry-tls'),
  trusted = join(directory, 'trust'),
  signer = join(directory, 'issuer')
const name = 'packboat-distribution-' + randomUUID(),
  localImage = 'packboat/proof:' + randomUUID()
const candidate = 'candidate-' + randomUUID().replaceAll('-', '')
const accounts = Object.fromEntries(['publisher', 'reader'].map((name) => [name, randomBytes(32).toString('hex')]))
const auth = (name) => 'Basic ' + Buffer.from(name + ':' + accounts[name]).toString('base64')
const tokenFor = (key, cert, subject, actions) => {
  const part = (value) => Buffer.from(JSON.stringify(value)).toString('base64url')
  const now = Math.floor(Date.now() / 1000)
  const input =
    part({ typ: 'JWT', alg: 'RS256', x5c: [cert.raw.toString('base64')] }) +
    '.' +
    part({
      iss: issuer,
      aud: audience,
      sub: subject,
      iat: now,
      nbf: now - 5,
      exp: now + 300,
      jti: randomUUID(),
      access: actions.length ? [{ type: 'repository', name: repository, actions }] : []
    })
  return input + '.' + sign('sha256', Buffer.from(input), key).toString('base64url')
}
const certFile = (folder) => join(folder, 'ca.crt')
function generateCertificate(folder, cn) {
  execFileSync(
    'openssl',
    [
      'req',
      '-x509',
      '-newkey',
      'rsa:2048',
      '-sha256',
      '-nodes',
      '-days',
      '1',
      '-subj',
      '/CN=' + cn,
      '-addext',
      'subjectAltName=IP:127.0.0.1',
      '-addext',
      'basicConstraints=critical,CA:TRUE',
      '-keyout',
      join(folder, 'key.pem'),
      '-out',
      certFile(folder)
    ],
    { stdio: 'ignore' }
  )
}
// The client and token issuer run concurrently. Secrets travel through stdin, TLS or a private auth file.
function run(tool, args, input) {
  return new Promise((ok, fail) => {
    const child = spawn(tool, args, { stdio: ['pipe', 'pipe', 'pipe'] })
    const output = [],
      diagnostics = []
    child.stdout.on('data', (data) => output.push(data))
    child.stderr.on('data', (data) => diagnostics.push(data))
    child.once('error', fail)
    child.once('close', (code) => {
      if (code === 0) ok(Buffer.concat(output).toString().trim())
      else {
        const result = Buffer.concat(diagnostics).toString()
        const category = /certificate|x509/i.test(result)
          ? 'TLS validation'
          : /unauthorized|denied/i.test(result)
            ? 'registry authorization'
            : 'command failure'
        fail(new Error(tool + ' ' + args[0] + ' failed (' + code + ', ' + category + ')'))
      }
    })
    child.stdin.end(input)
  })
}
function send(url, ca, headers = {}, method = 'GET', body) {
  return new Promise((ok, fail) => {
    const req = request(url, { ca, headers, method, timeout: 10000 }, (res) => {
      const bytes = []
      res.on('data', (chunk) => bytes.push(chunk))
      res.on('end', () => ok({ status: res.statusCode, headers: res.headers, bytes: Buffer.concat(bytes) }))
      res.on('error', fail)
    })
    req.on('timeout', () => req.destroy(new Error('Loopback registry timed out')))
    req.on('error', fail)
    req.end(body)
  })
}
let realm
try {
  for (const path of [tls, trusted, signer]) await mkdir(path, { mode: 0o700 })
  generateCertificate(tls, 'packboat-loopback')
  generateCertificate(signer, 'packboat-test-token-issuer')
  const ca = await readFile(certFile(tls)),
    tlsKey = await readFile(join(tls, 'key.pem'))
  const signingKey = await readFile(join(signer, 'key.pem')),
    signingCert = new X509Certificate(await readFile(certFile(signer)))
  await copyFile(certFile(tls), certFile(trusted))
  // Only the two public certificates and the registry's own TLS key are mounted in the registry.
  await copyFile(certFile(signer), join(tls, 'issuer.crt'))
  realm = createServer({ key: tlsKey, cert: ca }, (req, res) => {
    const url = new URL(req.url, 'https://127.0.0.1')
    const who = Object.keys(accounts).find((name) => req.headers.authorization === auth(name))
    if (url.pathname !== '/token' || url.searchParams.get('service') !== audience || !who)
      return res.writeHead(401).end()
    const allowed = who === 'publisher' ? ['pull', 'push'] : ['pull']
    const requested = url.searchParams
      .getAll('scope')
      .flatMap((s) => s.split(' '))
      .flatMap((scope) => {
        const [type, target, actions] = scope.split(':')
        return type === 'repository' && target === repository ? (actions ?? '').split(',') : []
      })
    const bearer = tokenFor(
      signingKey,
      signingCert,
      who,
      allowed.filter((a) => requested.includes(a))
    )
    res
      .writeHead(200, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' })
      .end(JSON.stringify({ token: bearer, expires_in: 300 }))
  })
  await new Promise((ok, fail) => realm.once('error', fail).listen(0, '127.0.0.1', ok))
  const tokenUrl = 'https://127.0.0.1:' + realm.address().port + '/token'
  docker(
    'run',
    '-d',
    '--name',
    name,
    '-p',
    '127.0.0.1::5000',
    '-v',
    tls + ':/proof:ro',
    '-e',
    'REGISTRY_HTTP_TLS_CERTIFICATE=/proof/ca.crt',
    '-e',
    'REGISTRY_HTTP_TLS_KEY=/proof/key.pem',
    '-e',
    'REGISTRY_AUTH=token',
    '-e',
    'REGISTRY_AUTH_TOKEN_REALM=' + tokenUrl,
    '-e',
    'REGISTRY_AUTH_TOKEN_SERVICE=' + audience,
    '-e',
    'REGISTRY_AUTH_TOKEN_ISSUER=' + issuer,
    '-e',
    'REGISTRY_AUTH_TOKEN_ROOTCERTBUNDLE=/proof/issuer.crt',
    source
  )
  const host = docker('port', name, '5000/tcp'),
    origin = 'https://' + host
  assert.match(host, /^127\.0\.0\.1:[0-9]+$/)
  let started
  for (let attempt = 0; attempt < 60; attempt++) {
    try {
      started = await send(origin + '/v2/', ca)
      break
    } catch {
      await new Promise((ok) => setTimeout(ok, 250))
    }
  }
  assert.equal(started?.status, 401, 'Distribution must require bearer authentication')
  await buildRegistryFixture(docker, name, localImage, directory)
  const original = JSON.parse(docker('image', 'inspect', localImage))[0]
  const archive = join(directory, 'verified-image.tar')
  docker('save', '-o', archive, localImage)
  // Containerd-backed engines may expose an index digest in docker inspect .Id.
  // Read the exact selected config from the same saved archive the publisher will use.
  const [entry] = JSON.parse(execFileSync('tar', ['-xOf', archive, 'manifest.json']))
  const sourceConfig = execFileSync('tar', ['-xOf', archive, entry.Config])
  const configDigest = digest(sourceConfig)
  const authfile = (who) => join(directory, who + '.json')
  for (const who of Object.keys(accounts))
    await run(
      'skopeo',
      ['login', '--cert-dir', trusted, '--authfile', authfile(who), '--username', who, '--password-stdin', host],
      accounts[who] + '\n'
    )
  // Match RegistryPublisher's archive source, candidate tag and digestfile contract.
  const digestFile = join(directory, 'digest.txt')
  await run('skopeo', [
    'copy',
    '--dest-cert-dir',
    trusted,
    '--dest-authfile',
    authfile('publisher'),
    '--digestfile',
    digestFile,
    'docker-archive:' + archive,
    'docker://' + host + '/' + repository + ':' + candidate
  ])
  const published = (await readFile(digestFile, 'utf8')).trim()
  assert.match(published, /^sha256:[0-9a-f]{64}$/)
  const pull = await send(
    tokenUrl + '?' + new URLSearchParams({ service: audience, scope: 'repository:' + repository + ':pull,push' }),
    ca,
    { Authorization: auth('reader') }
  )
  assert.equal(pull.status, 200)
  const reader = JSON.parse(pull.bytes).token,
    headers = { Authorization: 'Bearer ' + reader }
  const output = join(directory, 'retrieved')
  await run('skopeo', [
    'copy',
    '--preserve-digests',
    '--src-cert-dir',
    trusted,
    '--src-authfile',
    authfile('reader'),
    'docker://' + host + '/' + repository + '@' + published,
    'dir:' + output
  ])
  const raw = await readFile(join(output, 'manifest.json')),
    manifest = JSON.parse(raw)
  assert.equal(digest(raw), published)
  const bytes = async (descriptor) => {
    const value = await readFile(join(output, descriptor.digest.split(':')[1]))
    assert.equal(digest(value), descriptor.digest)
    assert.equal(value.length, descriptor.size)
    return value
  }
  assert.equal(manifest.config.digest, configDigest)
  const retrievedConfig = await bytes(manifest.config)
  assert.deepEqual(retrievedConfig, sourceConfig)
  const config = JSON.parse(retrievedConfig)
  assert.deepEqual(config.rootfs.diff_ids, original.RootFS.Layers)
  for (const [index, layer] of manifest.layers.entries()) {
    const stored = await bytes(layer)
    assert.equal(
      digest(stored[0] === 0x1f && stored[1] === 0x8b ? gunzipSync(stored) : stored),
      original.RootFS.Layers[index]
    )
  }
  const endpoint = origin + '/v2/' + repository + '/manifests/'
  await run(
    'dotnet',
    ['run', '--project', 'tests/ProtectedReaderCheck'],
    JSON.stringify({
      endpoint,
      ca: ca.toString(),
      reader,
      candidate,
      published,
      config: configDigest,
      platform: original.Os + '/' + original.Architecture
    })
  )
  const accept = { Accept: manifest.mediaType }
  const anonymous = await send(endpoint + published, ca, accept)
  const wrong = await send(origin + '/v2/' + other + '/manifests/' + published, ca, { ...headers, ...accept })
  const denied = await send(
    endpoint + 'reader-must-not-write',
    ca,
    { ...headers, 'Content-Type': manifest.mediaType },
    'PUT',
    raw
  )
  const outsideGrant = await send(
    tokenUrl + '?' + new URLSearchParams({ service: audience, scope: 'repository:' + other + ':pull,push' }),
    ca,
    { Authorization: auth('publisher') }
  )
  assert.equal(outsideGrant.status, 200)
  const outsidePush = await send(
    origin + '/v2/' + other + '/blobs/uploads/',
    ca,
    { Authorization: 'Bearer ' + JSON.parse(outsideGrant.bytes).token },
    'POST'
  )
  for (const result of [anonymous, wrong, denied, outsidePush]) assert.equal(result.status, 401)
  const noTag = await send(endpoint + 'reader-must-not-write', ca, { ...headers, ...accept })
  assert.equal(noTag.status, 404)
  console.log(
    JSON.stringify(
      {
        source,
        repository,
        candidate,
        manifest: published,
        config: configDigest,
        platform: original.Os + '/' + original.Architecture,
        verifiedLayers: manifest.layers.length,
        anonymousPull: anonymous.status,
        wrongRepositoryPull: wrong.status,
        readerPush: denied.status,
        wrongRepositoryPush: outsidePush.status,
        deniedTag: noTag.status
      },
      null,
      2
    )
  )
} finally {
  try {
    docker('rm', '-fv', name)
  } catch {
    /* Startup may have failed before creation. */
  }
  try {
    docker('image', 'rm', localImage)
  } catch {
    /* The image is built after registry startup. */
  }
  realm?.closeAllConnections()
  if (realm?.listening) await new Promise((ok) => realm.close(ok))
  await rm(directory, { recursive: true, force: true })
}
