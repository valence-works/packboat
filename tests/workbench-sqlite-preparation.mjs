import assert from 'node:assert/strict'
import { createHash, randomUUID } from 'node:crypto'
import { DatabaseSync } from 'node:sqlite'
import { mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

const auxiliaryModules = [
  'Identity.Iam',
  'Identity.ProviderConfiguration',
  'Secrets',
  'Studio.Preferences',
  'Workflows.Runtime.Distributed.CommandTransport',
  'Workflows.Runtime.Distributed.Placement',
]
const primaryModules = ['Activities.Design','Workflows.Design','Workflows.Publishing','Workflows.Runtime']
const histories = [
  '__EFMigrationsHistory_ElsaIdentityIam',
  '__EFMigrationsHistory_ElsaIdentityProviderConfiguration',
  '__EFMigrationsHistory_ElsaSecrets',
  '__EFMigrationsHistory_ElsaStudioPreferences',
  '__EFMigrationsHistory_ElsaDistributedCommandTransport',
  '__EFMigrationsHistory_ElsaDistributedExecutionPlacement',
]

// The operator runs the exact published tooling against a schema-only file in an isolated
// container. The approved destination is the native /app/elsa.db, outside the vendor store.
export async function prepareWorkbenchSqlite({docker, run, authorityDirectory, manifest, cli, cliSha256, name}) {
  const started = new Date().toISOString()
  const overlay = resolve('src/Persistence/Templates/elsa-workbench-shared-primary.shells.json')
  const scratch = await mkdtemp(resolve(authorityDirectory,'prepared-'))
  let preparer

  try {
    preparer = docker('create','--pull','never','--platform','linux/arm64','--network','none','--cap-drop','ALL',
      '--security-opt','no-new-privileges','--name',name + '-sqlite-preparation','--label','packboat.issue=78',
      '--mount','type=bind,source=' + overlay + ',target=/app/shells.json,readonly',
      '--mount','type=bind,source=' + resolve(cli) + ',target=/qualification-cli,readonly',
      '--workdir','/app','--entrypoint','/bin/sh','docker.io/elsaworkflows/elsa-workbench@' + manifest,
      '-ec',`
        test "$PWD" = /app
        test ! -e /app/elsa.db
        stage=/tmp/packboat-auxiliary-ef
        mkdir "$stage"
        for entry in /app/*; do
          case "$entry" in
            /app/appsettings*|/app/shells*|/app/packages|/app/App_Data|*.db|*.db-*) continue ;;
          esac
          cp -a -l "$entry" "$stage/"
        done
        for file in appsettings.json appsettings.Production.json shells.json shells.Production.json; do
          cp "/app/$file" "$stage/$file"
          cmp "/app/$file" "$stage/$file"
        done
        for file in Elsa.Workbench.deps.json Elsa.Workbench.runtimeconfig.json Elsa.Workbench.dll Elsa.Persistence.EntityFramework.dll; do
          cmp "/app/$file" "$stage/$file"
        done
        test ! -e "$stage/.nuplane"
        test ! -e "$stage/packages"
        ef() {
          command=$1
          shift
          dotnet /qualification-cli/Elsa.Cli.dll persistence "$command" --host "$stage" --environment Production --shell default \
            --configuration-context workbench-json-environment-v1 "$@"
        }
        inventory=$(ef list --from-host)
        printf '%s\\n' "$inventory"
        modules="$1"; shift
        for module in "$@"; do
          printf '%s\\n' "$inventory" | awk -v expected="$module" '$1 == expected { count++ } END { exit count != 1 }'
        done
        for command in apply post-migrate validate; do
          printf '%s\\n' 'Data Source=elsa.db' | ef "$command" --modules "$modules" --provider Sqlite --connection-stdin
        done
        test -f /app/elsa.db
        test ! -e /app/elsa-identity.db
      `,'prepare-auxiliary',auxiliaryModules.join(','),...auxiliaryModules)
    assert.equal(docker('inspect','--format','{{.ImageManifestDescriptor.Digest}}',preparer),manifest)
    const result = docker('start','--attach',preparer)
    assert.equal(docker('inspect','--format','{{.State.ExitCode}}',preparer),'0')
    const inventory = result.split(/\r?\n/).filter(line => /DbContext\s+__EFMigrationsHistory/.test(line) && !/^\d+\s/.test(line))
      .map(line => line.split(/\s+/)[0]).sort()
    assert.deepEqual(inventory,[...auxiliaryModules,...primaryModules].sort())
    assert.ok(result.includes('Nothing required: no post-migration action had work to do.'))
    assert.ok(result.includes('No pending migrations.'))
    const workingFile = resolve(scratch,'elsa.db')
    docker('cp',preparer + ':/app/elsa.db',workingFile)

    const snapshot = new DatabaseSync(workingFile)
    try {
      assert.equal(snapshot.prepare('PRAGMA journal_mode=DELETE').get().journal_mode,'delete')
      assert.equal(snapshot.prepare('PRAGMA integrity_check').get().integrity_check,'ok')
      const tables = snapshot.prepare("SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name").all().map(row => row.name)
      assert.deepEqual(tables.filter(table => table.startsWith('__EFMigrationsHistory')).sort(),histories.slice().sort())
      for (const table of tables.filter(table => !table.startsWith('__EF') && !table.startsWith('__Elsa'))) {
        const name = '"' + table.replaceAll('"','""') + '"'
        assert.equal(snapshot.prepare('SELECT count(*) AS rows FROM ' + name).get().rows,0,'Unexpected data in ' + table)
      }
    } finally { snapshot.close() }

    const seed = await readFile(workingFile)
    const id = randomUUID()
    const revision = 1
    const sha256 = 'sha256:' + createHash('sha256').update(seed).digest('hex')
    const folder = resolve(authorityDirectory,'sqlite',id.replaceAll('-',''))
    await mkdir(folder,{recursive:true,mode:0o700})
    const path = resolve(folder,revision + '.db')
    await writeFile(path,seed,{mode:0o600,flag:'wx'})
    return {path,seed, grant:{file:{id,revision,sha256},imageManifest:manifest,toolSha256:'sha256:' + cliSha256},
      evidence:{started,preparedAt:new Date().toISOString(),manifest,cliSha256,preparer,network:'none',inventory,
        auxiliaryModules,sqlitePath:'/app/elsa.db',journalMode:'delete',integrity:'ok',histories,
        pendingMigrations:0,postMigration:'none-required',prepId:id,revision,sha256}}
  } finally {
    if (preparer) {
      run(['docker','rm','-fv',preparer],false)
      assert.equal(run(['docker','inspect','--format','{{.Id}}',preparer],false),'')
    }
    await rm(scratch,{recursive:true,force:true})
  }
}
