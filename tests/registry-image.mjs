import { mkdir, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

export async function buildRegistryFixture(docker, registry, tag, directory) {
  // Serve a known local fixture using the same registry binary/configuration as the test service.
  // A fresh scratch image also works on engines with lazy or partial upstream image indexes.
  const fixture = resolve(directory, 'registry-image')
  await mkdir(fixture)
  docker('cp', registry + ':/bin/registry', resolve(fixture, 'registry'))
  docker('cp', registry + ':/etc/docker/registry/config.yml', resolve(fixture, 'config.yml'))
  await writeFile(resolve(fixture, 'Dockerfile'), 'FROM scratch\nCOPY registry /registry\nCOPY config.yml /config.yml\nENTRYPOINT ["/registry","serve","/config.yml"]\n')
  docker('build', '--load', '--network=none', '-q', '-t', tag, fixture)
}

export async function publishRegistryFixture(docker, registry, tag, directory) {
  await buildRegistryFixture(docker, registry, tag, directory)
  docker('push', tag)
}
