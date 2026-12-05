import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createHash, generateKeyPairSync, randomBytes, randomUUID } from 'node:crypto'
import { mkdir, readFile, writeFile, rename, rm } from 'node:fs/promises'
import { resolve } from 'node:path'

import { prepareWorkbenchSqlite } from './workbench-sqlite-preparation.mjs'

const template = 'elsa-workbench-postgresql'
const primaryDb = 'packboat_primary'
const diagnosticsDb = 'packboat_diagnostics'
const timestamp = () => new Date().toISOString()
const hash = data => createHash('sha256').update(data).digest('hex')
const sha256 = data => 'sha256:' + hash(data)

export async function proveWorkbenchPostgres({ owner, other, portalUrl, docker, run, until, containers, volumes, directory, authorityDirectory }) {
  // The tool directory must be the previously qualified exact Elsa CLI closure.
  const cli = process.env.PACKBOAT_WORKBENCH_EF_TOOL
  assert.ok(cli, 'Set PACKBOAT_WORKBENCH_EF_TOOL to the pinned 4.0.0-preview.907 Elsa CLI directory.')
  const cliSha256 = hash(await readFile(resolve(cli, 'Elsa.Cli.dll')))
  assert.equal(cliSha256,'ff81e7e23592061ceef307fd59eeb21591248bea84f3450bb1701eb4c02a773e')
  assert.equal(docker('version', '--format', '{{.Server.Os}}/{{.Server.Arch}}'), 'linux/arm64')

  const org = owner.project.organizationId
  const runtime = portalUrl + '/api/orgs/' + org + '/runtime'
  const system = portalUrl + '/api/orgs/' + org + '/system'
  const service = randomUUID(), environment = randomUUID(), placement = randomUUID()
  const scope = { organization:org, environment }
  const base = runtime + '/placements/' + placement
  const descriptor = base + '/templates/' + template
  const launch = base + '/berth'
  const ownerRequest = owner.context.request
  const headers = { 'X-CSRF': owner.csrfToken }
  const page = await owner.context.newPage()
  await page.setViewportSize({width:1440,height:1040})
  const receipt = { startedAt:timestamp(), organization:org, environment, placement, refusals:{}, launches:[], cli:{version:"4.0.0-preview.907",assemblySha256:cliSha256} }
  const secretValues = []

  const json = async (response, status = 200) => {
    assert.equal(response.status(), status, new URL(response.url()).pathname + ' returned HTTP ' + response.status())
    const body = await response.text()
    assert.ok(secretValues.every(secret => !body.includes(secret)), 'A fixture value appeared in a product response')
    return JSON.parse(body)
  }
  const snapshot = name => page.screenshot({path:resolve(directory,name + '.png'),animations:'disabled'})
  const name = 'packboat-78-' + randomUUID()
  const dbName = name + '-db'
  let network, unlabelledNetwork, db, extraMember
  const launched = []

  async function accessFile(value, revision = '1', id = randomUUID()) {
    const bytes = JSON.stringify(value)
    const folder = resolve(authorityDirectory, 'access', id.replaceAll('-', ''))
    await mkdir(folder, {recursive:true,mode:0o700})
    await writeFile(resolve(folder, hash(revision) + '.json'), bytes, {mode:0o600,flag:'wx'})
    return {reference:{id,revision},sha256:sha256(bytes)}
  }
  async function authorityFile(value) {
    const file = resolve(authorityDirectory, 'authority.json')
    await writeFile(file + '.new', JSON.stringify(value), {mode:0o600})
    await rename(file + '.new', file)
  }
  const post = (url, data) => ownerRequest.post(url, {headers,data})
  const get = async url => json(await ownerRequest.get(url))
  const assign = (slot, store, boundPlacement) => ({
    scope, placement:boundPlacement, slot, id:randomUUID(), revision:1, connectionId:store.identity.id,
  })

  try {
    await json(await ownerRequest.put(system + '/services/' + service, {headers,data:{name:'Elsa Workbench',expectedRevision:0}}), 201)
    await json(await ownerRequest.put(system + '/environments/' + environment, {headers,data:{name:'Development',expectedRevision:0}}), 201)
    await json(await ownerRequest.put(system + '/placements/' + placement, {headers,data:{
      serviceId:service, environmentId:environment, projectId:null, hostedDeploymentId:null, expectedRevision:0,
    }}), 201)
    const info = await get(descriptor)
    assert.equal(info.compatible, true)
    assert.equal(info.contractAvailable, true)
    receipt.artifact = { index:info.sourceDigest, manifest:info.digest, platform:info.platform, contract:info.contractDigest }
    receipt.target = { engine:info.engineId, id:info.targetId, slot:info.slotId }
    const settings = layout => ({id:randomUUID(),name:'Workbench ' + layout,version:info.version,contractDigest:info.contractDigest,layout})
    const review = layout => post(descriptor + '/review', settings(layout))
    assert.equal((await other.context.request.get(descriptor)).status(), 404)
    assert.equal((await post(runtime + '/templates/' + template + '/review', settings('shared-primary'))).status(), 400)
    receipt.refusals.unconfigured = (await review('shared-primary')).status()
    assert.equal(receipt.refusals.unconfigured, 409)

    const fixtureLabel = 'io.packboat.workbench-qualification=' + org + '/' + placement
    network = docker('network', 'create', '--label', 'packboat.issue=78', '--label', fixtureLabel, name)
    const pgPassword = randomBytes(24).toString('hex')
    const pgUser = 'workbench_test'
    secretValues.push(pgPassword)
    const pgEnv = resolve(authorityDirectory, 'pg.env')
    await writeFile(pgEnv, 'POSTGRES_USER=' + pgUser + '\nPOSTGRES_PASSWORD=' + pgPassword + '\nPOSTGRES_DB=' + primaryDb + '\n', {mode:0o600})
    db = docker('run','-d','--pull','never','--name',dbName,'--label','packboat.issue=78','--label',fixtureLabel,'--network',network,
      '--env-file',pgEnv,'postgres:17.12')
    await rm(pgEnv)
    await until(() => run(['docker','exec',db,'pg_isready','-h','127.0.0.1','-U',pgUser,'-d',primaryDb], false)
      .includes('accepting connections'), 'Disposable PostgreSQL did not become ready')
    docker('exec', db, 'createdb', '-U', pgUser, diagnosticsDb)
    const sql = (database, query) => docker('exec',db,'psql','-XAt','-v','ON_ERROR_STOP=1','-U',pgUser,'-d',database,'-c',query)
    assert.equal(sql(primaryDb, "SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname = 'public'"), '0')
    assert.equal(sql(diagnosticsDb, "SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname = 'public'"), '0')
    const access = await accessFile({username:pgUser,password:pgPassword})
    const seedPassword = 'FixtureA9!' + randomBytes(24).toString('hex')
    const rsa = generateKeyPairSync('rsa',{modulusLength:2048}).privateKey.export({format:'der',type:'pkcs8'}).toString('base64')
    const feature = 'CShells__Shells__default__Features__'
    const hostSettings = {
      [feature + 'WorkflowsRuntimeEntityFrameworkCore__RecoveryContinuationSigningKey']: randomBytes(48).toString('hex'),
      [feature + 'WorkflowsRuntimeEntityFrameworkCore__HierarchyCursorSigningKey']: randomBytes(48).toString('hex'),
      [feature + 'FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword']: seedPassword,
      [feature + 'FoundationIdentityOpenIddict__SigningKey']: rsa,
    }
    secretValues.push(...Object.values(hostSettings))
    const hostAccess = await accessFile(hostSettings)
    const resourceId = randomUUID()
    const store = database => ({scope, identity:{id:randomUUID(),revision:1,resourceId,resourceRevision:1,secretReference:access.reference},
      host:dbName,containerId:db,port:5432,database,accessSha256:access.sha256})
    const primary = store(primaryDb), diagnostics = store(diagnosticsDb)
    const primaryDefault = assign('primary-persistence',primary,null)
    const diagnosticException = assign('diagnostics-persistence',diagnostics,placement)
    const authority = {schemaVersion:1,targets:[{scope,placement,engine:info.engineId,revision:1,networkId:network,bootstrapEmptyStores:true,
      hostSettings:hostAccess}],stores:[primary, diagnostics],assignments:[primaryDefault]}
    await authorityFile(authority)
    receipt.refusals.missingDiagnostics = (await review('paired-diagnostics')).status()
    assert.equal(receipt.refusals.missingDiagnostics, 409)
    const wrong = assign('primary-persistence',{identity:{id:randomUUID()}},placement)
    await authorityFile({...authority,assignments:[primaryDefault, wrong]})
    receipt.refusals.invalidExplicitDoesNotFallback = (await review('shared-primary')).status()
    assert.equal(receipt.refusals.invalidExplicitDoesNotFallback, 409)
    await authorityFile({...authority,assignments:[primaryDefault, assign('diagnostics-persistence',primary,placement)]})
    receipt.refusals.sameDatabase = (await review('paired-diagnostics')).status()
    assert.equal(receipt.refusals.sameDatabase, 409)
    await authorityFile(authority)

    const old = settings('shared-primary')
    const oldReview = await json(await post(descriptor + '/review', old))
    const oldConfirmation = {id:old.id,name:old.name,containerPort:info.containerPort,appPath:info.appPath,review:oldReview}
    const attackerChanged = structuredClone(oldConfirmation)
    attackerChanged.review.template.environmentProjection.assignments[0].connection.revision++
    receipt.refusals.tamperedTicket = (await post(launch,attackerChanged)).status()
    assert.equal(receipt.refusals.tamperedTicket,400)
    const revised = await accessFile({username:pgUser,password:pgPassword},'2',access.reference.id)
    primary.identity.secretReference = revised.reference
    primary.identity.revision = 2
    primary.accessSha256 = revised.sha256
    await authorityFile(authority)
    const revisedPath = resolve(authorityDirectory, 'access', revised.reference.id.replaceAll('-', ''), hash('2') + '.json')
    const reviewedAccessBytes = await readFile(revisedPath)
    await writeFile(revisedPath,Buffer.concat([reviewedAccessBytes,Buffer.from(' ')]))
    const changedAccess = await review('shared-primary')
    const accessError = await json(changedAccess,409)
    assert.match(accessError.error,/target or access reference is unavailable/)
    receipt.refusals.changedAccessFile = changedAccess.status()
    await writeFile(revisedPath,reviewedAccessBytes)
    receipt.refusals.staleAccessRevision = (await post(launch,oldConfirmation)).status()
    assert.equal(receipt.refusals.staleAccessRevision,409)
    assert.deepEqual((await get(launch + '/launches')), [])
    assert.equal(sql(primaryDb, "SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname = 'public'"), '0')

    unlabelledNetwork = docker('network','create','--label','packboat.issue=78',name + '-unlabelled')
    docker('network','connect',unlabelledNetwork,db)
    await authorityFile({...authority,targets:[{...authority.targets[0],networkId:unlabelledNetwork}]})
    receipt.refusals.unlabelledBootstrap = (await review('shared-primary')).status()
    assert.equal(receipt.refusals.unlabelledBootstrap,409)
    docker('network','disconnect',unlabelledNetwork,db)
    docker('network','rm',unlabelledNetwork)
    unlabelledNetwork = undefined

    authority.assignments = [primaryDefault,diagnosticException]
    await authorityFile(authority)
    const emptyDraft = settings('paired-diagnostics')
    const emptyReview = await json(await post(descriptor + '/review',emptyDraft))
    sql(diagnosticsDb,'CREATE SCHEMA qualification_nonempty')
    const populated = await review('paired-diagnostics')
    const reason = await json(populated,409)
    assert.match(reason.error,/independently verified empty/)
    receipt.refusals.populatedBootstrap = populated.status()
    receipt.refusals.storeChangedAfterBootstrapReview = (await post(launch,{ id:emptyDraft.id,name:emptyDraft.name,
      containerPort:info.containerPort,appPath:info.appPath,review:emptyReview })).status()
    assert.equal(receipt.refusals.storeChangedAfterBootstrapReview,409)
    sql(diagnosticsDb,'DROP SCHEMA qualification_nonempty')
    assert.deepEqual((await get(launch + '/launches')), [])

    function pristineStdout(container) {
      const output = spawnSync('docker',['logs',container],{encoding:'utf8',maxBuffer:12*1024*1024})
      assert.equal(output.status,0,'Could not read Workbench logs')
      assert.ok(secretValues.every(value => !output.stdout.includes(value) && !output.stderr.includes(value)),
        'A fixture value appeared in Workbench logs')
      return output.stdout
    }
    async function waitRun(id, status, readiness) {
      return until(async () => {
        const { run } = await get(launch)
        const record = receipt.launches.find(item => item.id === id)
        if (record && run) record.lastObservation = { status:run.status, readiness:run.readiness, health:run.health, port:run.hostPort, at:timestamp() }
        if (run?.status === 'Failed' || run?.status === 'Exited')
          throw new Error('Workbench operation ' + id + ' reached ' + run.status + ' (' + (run.error ?? run.exitCode) + ')')
        return run?.launch.id === id && run.status === status && (!readiness || run.readiness === readiness) ? run : null
      }, 'Workbench ' + id + ' did not reach ' + status, 65_000)
    }
    async function deploy(layout, storageState, readiness = 'Healthy') {
      const route = {view:'deployments',organization:org,placement}
      await page.goto(portalUrl + '/?' + new URLSearchParams(route))
      await page.getByRole('link',{name:'Review Workbench PostgreSQL',exact:true}).click()
      await page.getByLabel('PostgreSQL layout').selectOption(layout)
      const pendingReview = page.waitForResponse(response => response.url() === descriptor + '/review' && response.request().method() === 'POST')
      await page.getByRole('button',{name:'Review deployment to Development',exact:true}).click()
      const reviewed = await json(await pendingReview)
      assert.equal(reviewed.template.storageState, storageState)
      const projection = reviewed.template.environmentProjection
      assert.equal(projection.layout, layout)
      assert.equal(projection.assignments[0].connection.secretReference.revision, '2')
      assert.equal(reviewed.digest, info.digest)
      await page.getByText('Shared connection', {exact:true}).waitFor()
      if (layout === 'paired-diagnostics') await page.getByText('Diagnostics connection', {exact:true}).waitFor()
      const approved = reviewed.template.projectionTarget
      const policy = approved.disposableBootstrap ? 'AutoMigrate' : 'Validate'
      await page.getByText(policy,{exact:true}).waitFor()
      if (approved.auxiliarySqlite) {
        await page.getByText('Auxiliary SQLite preparation',{exact:true}).waitFor()
        await page.getByText('Preparation identity',{exact:true}).click()
        await page.getByText(approved.auxiliarySqlite.sha256,{exact:true}).waitFor()
      }
      await snapshot(policy.toLowerCase() + '-review')
      if (layout === 'paired-diagnostics') {
        await page.setViewportSize({width:320,height:900})
        await page.getByText('Diagnostics connection',{exact:true}).evaluate(element => element.scrollIntoView())
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
        await snapshot('paired-diagnostics-review-mobile')
        await page.setViewportSize({width:1440,height:1040})
      }
      const pendingLaunch = page.waitForResponse(response => response.url() === launch && response.request().method() === 'POST')
      const confirm = page.getByRole('button',{name:'Confirm deployment to Development',exact:true})
      await confirm.focus()
      await confirm.press('Enter')
      const response = await pendingLaunch
      const accepted = await json(response,202)
      const localContainer = accepted.containerName
      launched.push(localContainer)
      containers.unshift(localContainer)
      if (storageState === 'New') volumes.push({name:reviewed.template.volumeName,id:reviewed.template.volumeId,org,template,slot:info.slotId})
      const record = {layout, id:accepted.launch.id, dockerName:localContainer, projection, target:reviewed.template.projectionTarget,
        volumeId:reviewed.template.volumeId, acceptedAt:timestamp()}
      receipt.launches.push(record)
      const running = await waitRun(accepted.launch.id,'Running',readiness)
      record.containerId = running.containerId
      if (readiness === 'Healthy') record.readyAt = timestamp()
      record.readiness = running.readiness
      if (running.auxiliarySqlite) record.auxiliarySqlite = running.auxiliarySqlite
      record.endpoint = 'http://127.0.0.1:' + running.hostPort
      record.actualManifest = docker('inspect','--format','{{.ImageManifestDescriptor.Digest}}',localContainer)
      assert.equal(record.actualManifest, info.digest)
      assert.equal(docker('exec',localContainer,'sha256sum','/app/shells.json').split(/\s+/)[0], projection.overlaySha256.slice(7))
      const readOnlyMount = docker('inspect','--format','{{range .Mounts}}{{if eq .Destination "/app/shells.json"}}{{.RW}}{{end}}{{end}}',localContainer)
      assert.equal(readOnlyMount, 'false')
      return record
    }

    async function workbench(record, action) {
      const context = await owner.context.browser().newContext()
      try {
        const request = context.request
        const baseUrl = record.endpoint
        const postElsa = async (path,data,status=200) => json(await request.post(baseUrl + path,{data}),status)
        const login = await postElsa('/_elsa/identity/login',{username:'admin',password:seedPassword})
        assert.equal(login.status,'authenticated')
        const ready = await json(await request.get(baseUrl + '/health/ready'))
        assert.equal(ready.status,'ready')
        assert.equal(ready.shell,'default')
        assert.ok(ready.generation > 0)
        const instance = async id => {
          const response = await request.get(baseUrl + '/runtime/workflows/instances/' + id)
          return response.status() === 404 ? null : (await json(response)).instance
        }
        await action({request,baseUrl,postElsa,instance})
      } finally { await context.close() }
    }

    async function execute(record, markerSuffix = record.layout) {
      await workbench(record, async ({request,baseUrl,postElsa,instance}) => {
        const type = 'Elsa.Activities.Primitives.Activities.WriteLine'
        const catalog = await json(await request.get(baseUrl + '/design/activities/definitions?search=' + encodeURIComponent(type)))
        const activity = catalog.items.find(item => item.definition.activityTypeKey === type).definition
        const marker = name + '-' + markerSuffix
        const added = await postElsa('/design/workflows/definitions/submit',{ name:marker, state:{
          variables:[],inputs:[],outputs:[],rootActivity:{nodeId:'write-line',activityVersionId:activity.headVersionId,outputs:[],
            inputs:[{referenceKey:'text',value:{expressionType:'Literal',value:marker}}]},
        }})
        const version = added.version.id
        const published = await postElsa('/publishing/workflows/' + version + '/publish',{},201)
        const dispatched = await postElsa('/runtime/workflows/executables/' + published.artifactId + '/execute',{sourceReferenceId:published.sourceReferenceId})
        assert.equal(dispatched.commandDispatchStatus,'Accepted')
        record.workflow = {version,executionId:dispatched.workflowExecutionId,expected:marker,dispatchedAt:timestamp()}
        const finished = await until(async () => {
          const observation = await instance(dispatched.workflowExecutionId)
          return ['Completed','Finished'].includes(observation?.status) ? observation : null
        },'Workbench execution did not complete',25_000)
        assert.equal(finished.incidentCount,0)
        record.workflow.terminalState = finished.status
        record.workflow.completedAt = timestamp()
        const actual = await until(() => pristineStdout(record.containerId).split(/\r?\n/).includes(marker) && marker, 'Write Line marker was absent')
        record.workflow.actual = actual
      })
    }

    function scopedEf(record, resource, reference, expectedModules) {
      const id = record.containerId
      const args = ['--host','/tmp/packboat-78-ef','--environment','Production','--shell','default',
        '--configuration-context','workbench-json-environment-v1','--resource',resource,'--from-host']
      const ef = (command, extra = []) => {
        const output = spawnSync('docker',['exec',id,'dotnet','/tmp/packboat-78-cli/Elsa.Cli.dll','persistence',command,...args,...extra],
          {encoding:'utf8',timeout:30_000})
        assert.equal(output.status,0,'Scoped EF ' + command + ' failed for ' + resource)
        assert.ok(secretValues.every(secret => !(output.stdout + output.stderr).includes(secret)), 'An EF diagnostic contained a fixture value')
        return output.stdout
      }
      const listed = ef('list')
      for (const module of expectedModules) assert.ok(listed.includes(module),'Missing EF module ' + module)
      const validated = ef('validate',['--provider','PostgreSql','--connection-env','ConnectionStrings__' + reference])
      assert.ok(validated.includes('Target verification: matched'))
      assert.ok(validated.includes('No pending migrations.'))
      return {resource,reference,modules:expectedModules,target:'matched',pendingMigrations:0,at:timestamp()}
    }

    function setupEf(record) {
      docker('exec',record.containerId,'mkdir','-p','/tmp/packboat-78-cli')
      docker('cp',resolve(cli) + '/.',record.containerId + ':/tmp/packboat-78-cli')
      docker('exec',record.containerId,'sh','-ec',`
        stage=/tmp/packboat-78-ef
        mkdir -p "$stage"
        for entry in /app/*; do
          case "$entry" in
            /app/appsettings*|/app/shells*|/app/packages|/app/App_Data|*.db|*.db-*) continue ;;
          esac
          cp -a -l "$entry" "$stage/"
        done
        for name in appsettings.json appsettings.Production.json shells.json shells.Production.json; do
          cp "/app/$name" "$stage/$name"
          cmp "/app/$name" "$stage/$name"
        done
        for name in Elsa.Workbench.deps.json Elsa.Workbench.runtimeconfig.json Elsa.Workbench.dll Elsa.Persistence.EntityFramework.dll; do
          cmp "/app/$name" "$stage/$name"
        done
        test ! -e "$stage/.nuplane"
        test ! -e "$stage/packages"
      `)
    }

    async function control(record, action, status) {
      await json(await post(launch + '/' + record.id + '/' + action,{}),202)
      return waitRun(record.id,status,status === 'Running' ? 'Healthy' : null)
    }
    async function link(record, capture) {
      await page.goto(portalUrl + '/?' + new URLSearchParams({view:'deployments',organization:org,placement}))
      await page.getByText('Application HTTP readiness · Healthy',{exact:true}).waitFor()
      const linked = page.waitForResponse(response => response.url() === system + '/placements/' + placement && response.request().method() === 'PUT')
      await page.getByRole('button',{name:'Link deployment to placement',exact:true}).click()
      const attached = await json(await linked)
      assert.equal(attached.localLaunchId,record.id)
      const linkedSource = await get(system + '/direct-source?placement=' + placement)
      assert.equal(linkedSource.launch,record.id)
      assert.equal(linkedSource.target,info.targetId)
      await page.getByText('Deployment linked',{exact:true}).waitFor()
      await snapshot(capture)
      return {id:attached.id,revision:attached.revision,launch:attached.localLaunchId,target:info.targetId,at:timestamp()}
    }

    const primaryModules = ['Activities.Design','Workflows.Design','Workflows.Publishing','Workflows.Runtime']
    const bootstrap = await deploy('paired-diagnostics','New')
    assert.equal(bootstrap.target.disposableBootstrap,true)
    await execute(bootstrap)
    await workbench(bootstrap, async ({instance}) => {
      assert.equal((await instance(bootstrap.workflow.executionId)).status,bootstrap.workflow.terminalState)
      bootstrap.workflow.readBackAt = timestamp()
    })
    setupEf(bootstrap)
    bootstrap.ef = [scopedEf(bootstrap,'primary','Shared',primaryModules),
      scopedEf(bootstrap,'diagnostics','Diagnostics',['Diagnostics.OpenTelemetry','Diagnostics.StructuredLogs'])]
    const historyNames = database => sql(database, "SELECT tablename FROM pg_catalog.pg_tables WHERE tablename LIKE '__EFMigrationsHistory_Elsa%' ORDER BY tablename").split('\n')
    receipt.database = {primary:historyNames(primaryDb),diagnostics:historyNames(diagnosticsDb)}
    for (const suffix of ['ActivitiesDesign','WorkflowsDesign','PublishingSnapshotReview','Runtime']) {
      assert.ok(receipt.database.primary.includes('__EFMigrationsHistory_Elsa' + suffix))
      assert.ok(!receipt.database.diagnostics.includes('__EFMigrationsHistory_Elsa' + suffix))
    }
    for (const suffix of ['OpenTelemetry','StructuredLogs']) {
      assert.ok(receipt.database.diagnostics.includes('__EFMigrationsHistory_Elsa' + suffix))
      assert.ok(!receipt.database.primary.includes('__EFMigrationsHistory_Elsa' + suffix))
    }
    // The pinned Workbench persists ordinal identities as base64 UTF-16LE and an uppercase SHA-256.
    const identity = Buffer.from(bootstrap.workflow.executionId,'utf16le')
    const rowCount = Number(sql(primaryDb,`SELECT count(*) FROM elsa_runtime_workflow_execution_state
      WHERE "WorkflowExecutionId" = '${identity.toString('base64')}' AND "WorkflowExecutionIdHash" = '${hash(identity).toUpperCase()}'`))
    assert.equal(rowCount,1)
    receipt.database.exactExecutions = { [bootstrap.workflow.executionId]:rowCount }

    receipt.linked = await link(bootstrap,'workbench-postgresql-running')

    await control(bootstrap,'stop','Stopped')
    await page.getByText('Remove the bootstrap container and review a new deployment to continue.',{exact:true}).waitFor()
    assert.equal(await page.getByRole('button',{name:'Restart container',exact:true}).count(),0)
    receipt.refusals.bootstrapRestartOnPopulatedStores = (await post(launch + '/' + bootstrap.id + '/restart',{})).status()
    assert.equal(receipt.refusals.bootstrapRestartOnPopulatedStores,409)
    await control(bootstrap,'remove','Removed')
    authority.targets[0] = {...authority.targets[0],revision:2,bootstrapEmptyStores:false}
    authority.assignments = [primaryDefault]
    await authorityFile(authority)
    const unprepared = await review('shared-primary')
    const preparationError = await json(unprepared,409)
    assert.match(preparationError.error,/Validate requires a reviewed auxiliary SQLite preparation/)
    receipt.refusals.unpreparedValidate = unprepared.status()
    assert.deepEqual((await get(launch + '/launches')).map(item => item.run.launch.id),[bootstrap.id])

    const prepared = await prepareWorkbenchSqlite({docker,run,authorityDirectory,manifest:info.digest,cli,cliSha256,name})
    receipt.preparation = prepared.evidence
    authority.targets[0] = {...authority.targets[0],revision:3,auxiliarySqlite:prepared.grant}
    authority.assignments = [primaryDefault,diagnosticException]
    await authorityFile(authority)

    const candidateDraft = settings('paired-diagnostics')
    const candidateReview = await json(await post(descriptor + '/review',candidateDraft))
    assert.deepEqual(candidateReview.template.projectionTarget.auxiliarySqlite,prepared.grant.file)
    const candidateConfirmation = {id:candidateDraft.id,name:candidateDraft.name,containerPort:info.containerPort,
      appPath:info.appPath,review:candidateReview}
    extraMember = docker('run','-d','--pull','never','--network',network,'--label','packboat.issue=78',
      '--entrypoint','sleep','postgres:17.12','60')
    const occupied = await review('paired-diagnostics')
    const networkError = await json(occupied,409)
    assert.match(networkError.error,/bridge must contain only the assigned PostgreSQL server/)
    receipt.refusals.occupiedBridge = occupied.status()
    receipt.refusals.bridgeChangedAfterReview = (await post(launch,candidateConfirmation)).status()
    assert.equal(receipt.refusals.bridgeChangedAfterReview,409)
    docker('rm','-f',extraMember)
    extraMember = undefined
    const tampered = Buffer.from(prepared.seed)
    tampered[tampered.length - 1] ^= 1
    await writeFile(prepared.path,tampered)
    const stalePreparation = await post(launch,candidateConfirmation)
    assert.equal(stalePreparation.status(),409)
    receipt.refusals.changedPreparedSqlite = stalePreparation.status()
    await writeFile(prepared.path,prepared.seed)

    const fresh = await deploy('paired-diagnostics','Retained')
    assert.deepEqual(fresh.target.auxiliarySqlite,prepared.grant.file)
    assert.deepEqual(fresh.auxiliarySqlite.preparation,prepared.grant.file)
    assert.equal(fresh.auxiliarySqlite.path,'/app/elsa.db')
    assert.equal(fresh.auxiliarySqlite.uid,1654)
    assert.equal(fresh.auxiliarySqlite.gid,1654)
    const [restarts, startedAt] = docker('inspect','--format','{{.RestartCount}} {{.State.StartedAt}}',fresh.containerId).split(/\s+/)
    assert.equal(restarts,'0')
    assert.ok(Date.parse(fresh.auxiliarySqlite.verifiedAt) <= Date.parse(startedAt))
    const policy = docker('inspect','--format','{{range .Config.Env}}{{if eq (index (split . "=") 0) "Elsa__Persistence__EntityFramework__Migrate__Policy"}}{{index (split . "=") 1}}{{end}}{{end}}',fresh.containerId)
    assert.equal(policy,'Validate')
    fresh.firstStart = {startedAt,restarts:Number(restarts),policy,readiness:'Healthy'}
    docker('exec',fresh.containerId,'test','-f','/app/elsa-identity.db')
    fresh.openIddict = {path:'/app/elsa-identity.db',nativeInitializer:true}
    await execute(fresh,'fresh-validate')
    await workbench(fresh,async ({instance}) => {
      for (const record of [bootstrap,fresh])
        assert.equal((await instance(record.workflow.executionId)).status,record.workflow.terminalState)
      fresh.workflow.readBackAt = timestamp()
    })
    const freshIdentity = Buffer.from(fresh.workflow.executionId,'utf16le')
    const freshRows = Number(sql(primaryDb,`SELECT count(*) FROM elsa_runtime_workflow_execution_state
      WHERE "WorkflowExecutionId" = '${freshIdentity.toString('base64')}' AND "WorkflowExecutionIdHash" = '${hash(freshIdentity).toUpperCase()}'`))
    assert.equal(freshRows,1)
    receipt.database.exactExecutions[fresh.workflow.executionId] = freshRows
    setupEf(fresh)
    fresh.ef = [scopedEf(fresh,'primary','Shared',primaryModules),
      scopedEf(fresh,'diagnostics','Diagnostics',['Diagnostics.OpenTelemetry','Diagnostics.StructuredLogs'])]
    fresh.linked = await link(fresh,'workbench-postgresql-validate-running')
    receipt.status = 'passed'
  } finally {
    if (receipt.status !== 'passed') {
      for (const record of receipt.launches) {
        const container = record.containerId ?? record.dockerName
        const log = spawnSync('docker',['logs',container],{encoding:'utf8',maxBuffer:12*1024*1024})
        const combined = log.stdout + '\n' + log.stderr
        record.startup = {
          characters:combined.length,
          classes:[...new Set(combined.match(/(?:System|Microsoft|Npgsql|Elsa)\.[A-Za-z0-9.]+Exception\b/g) ?? [])],
          listener:/Now listening on/.test(combined),
          denied:/permission denied|access.*denied|insufficient privilege/i.test(combined),
          postgres:/postgres|Npgsql/i.test(combined),
          migration:/migrat/i.test(combined),
          missingAssembly:/could not load file or assembly/i.test(combined)
        }
        const port = record.lastObservation?.port
        if (!port) continue
        for (const path of ['/health/live','/health/ready']) {
          try {
            const response = await fetch('http://127.0.0.1:' + port + path,{signal:AbortSignal.timeout(2000)})
            const body = await response.json().catch(() => null)
            record.startup[path] = {http:response.status, status:typeof body?.status === 'string' && /^[a-z-]+$/.test(body.status) ? body.status : null,
              defaultActive:body?.shells?.find(row => row.name === 'default')?.active ?? null}
          } catch { record.startup[path] = {http:null} }
        }
      }
    }
    for (const container of [...launched, db, extraMember].filter(Boolean))
      run(['docker','rm','-fv',container],false)
    if (unlabelledNetwork) run(['docker','network','rm',unlabelledNetwork],false)
    if (network) run(['docker','network','rm',network],false)
    await page.close()
    receipt.finishedAt = timestamp()
    receipt.status ??= 'failed'
    receipt.cleanup = { containersRemoved:[...launched, db, extraMember].filter(Boolean).every(container => !run(['docker','inspect','--format','{{.Id}}',container],false)),
      networkRemoved:!network || !run(['docker','network','inspect','--format','{{.Id}}',network],false) }
    await writeFile(resolve(directory,'workbench-postgresql-receipt.json'),JSON.stringify(receipt,null,2) + '\n')
  }
  assert.deepEqual(receipt.cleanup,{containersRemoved:true,networkRemoved:true})
  console.log('Workbench disposable bootstrap refusals and fresh Validate first-start readiness, workflow readback, scoped EF and placement link passed.')
}
