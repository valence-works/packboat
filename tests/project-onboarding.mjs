import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { callApi, findSaved, save } from './api.mjs'
import { invite } from './people.mjs'

export async function proveProjectOnboarding({
  owner, org, outsider, login, signIn, portalUrl, repositoryHost, feedOrigin, workspaceToken, archive, directory, until, docker, localImages,
}) {
  const { page, context } = owner
  const root = portalUrl + '/api/orgs/' + org
  const settings = root + '/workspace'
  const name = 'Workflow gateway'
  const at = (view, query = {}) => portalUrl + '/?' + new URLSearchParams({ view, organization:org, ...query })
  const command = (actor, url, data, method = 'POST') => actor.context.request.fetch(url, {
    method, data, headers:{'X-CSRF':actor.csrfToken},
  })
  async function json(response, status = 200) {
    assert.equal(response.status(), status, new URL(response.url()).pathname)
    return response.json()
  }
  async function submit(label, endpoint, status) {
    const saved = page.waitForResponse(response => response.url() === endpoint && ['POST','PUT'].includes(response.request().method()))
    await page.getByRole('button', {name:label,exact:true}).click()
    return json(await saved, status)
  }
  /** Saves a form through the API. What it saved has its ID in the list of the portal. */
  async function submitted(label, path, status) {
    const answer = await submit(label, portalUrl + '/api/v1' + path, status)
    return { answer, saved: await findSaved(portalUrl, owner, org, path, answer) }
  }
  async function custom() {
    await page.getByRole('button', {name:'New service',exact:true}).click()
    await page.getByRole('button', {name:'Build a custom image',exact:true}).press('Enter')
  }
  async function capture(file, height) {
    if (height) await page.setViewportSize({width:320,height})
    await page.evaluate(() => {
      window.scrollTo(0,0)
      return new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))
    })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
    await page.screenshot({path:resolve(directory,file + '.png'),animations:'disabled'})
  }

  await page.setViewportSize({width:1440,height:980})
  const empty = await json(await context.request.get(settings))
  assert.deepEqual(empty.projects, [])
  assert.deepEqual(empty.resources, [])
  await page.goto(at('projects'))
  await page.getByText('No services yet.', {exact:true}).waitFor()
  await page.getByRole('button',{name:'New service',exact:true}).press('Enter')
  await page.getByRole('heading',{name:'What do you want to run?',exact:true}).waitFor()
  await capture('project-start')
  const arm = docker('version','--format','{{.Server.Arch}}') === 'arm64'
  const template = arm ? 'elsa-essentials-development' : 'orchard-core'
  const application = arm ? 'Elsa Essentials Development' : 'Orchard'
  if (arm) await page.getByRole('link',{name:'Review Elsa Essentials',exact:true}).press('Enter')
  else {
    await page.getByRole('link',{name:'Browse application templates',exact:true}).click()
    await page.getByRole('link',{name:'Orchard Core',exact:true}).waitFor()
    await page.goto(at('deployments',{template}))
  }
  const templateReview = 'Review ' + application + ' deployment'
  const stockRequest = page.waitForResponse(response => response.url() === root + '/runtime/templates/' + template + '/review')
  await page.getByRole('button',{name:templateReview,exact:true}).press('Enter')
  const stock = await json(await stockRequest)
  await page.getByRole('heading',{name:templateReview,exact:true}).waitFor()
  const stockPanel = page.getByRole('region',{name:'Application template deployment'})
  await stockPanel.getByRole('button',{name:'Confirm ' + application + ' deployment',exact:true}).waitFor()
  await stockPanel.evaluate(panel => { panel.scrollTop = 0 })
  await capture('project-stock-review')
  assert.deepEqual(await json(await context.request.get(root + '/runtime/berth/launches')), [])
  assert.equal((await json(await context.request.get(settings))).resources.length, 0)

  await page.goto(at('projects'))
  await custom()
  await page.getByLabel('Service name',{exact:true}).fill('Cancelled draft')
  await page.getByRole('button',{name:'Cancel',exact:true}).click()
  assert.deepEqual((await json(await context.request.get(settings))).projects, [])
  await until(() => page.getByRole('button',{name:'New service',exact:true}).evaluate(button => button === document.activeElement),
    'Closing the form did not return to its button')
  await custom()
  // The form takes the place of the list, so the menu has to lead back to it.
  await page.getByRole('navigation').getByRole('link',{name:'Build',exact:true}).click()
  await page.getByText('No services yet.',{exact:true}).waitFor()
  await custom()
  await page.getByLabel('Service name',{exact:true}).fill(name)
  await page.setViewportSize({width:320,height:780})
  await capture('project-draft-mobile',1120)
  const { saved } = await submitted('Create service', '/projects', 201)
  assert.deepEqual([saved.baseImageId,saved.feedId,saved.registryId,saved.repository],[null,null,null,null])
  const next = page.getByRole('link',{name:'Open build plan',exact:true})
  const savedNotice = next.locator('xpath=..')
  await savedNotice.getByRole('status').filter({hasText:name + ' saved.'}).waitFor()
  await until(() => savedNotice.evaluate(panel => panel === document.activeElement), 'Saved project confirmation did not receive focus')
  await page.keyboard.press('Tab')
  assert.ok(await next.evaluate(link => link === document.activeElement && link.classList.contains('primary')))
  await page.keyboard.press('Enter')
  await page.getByRole('heading',{name,exact:true}).waitFor()
  assert.equal(new URL(page.url()).searchParams.get('project'),saved.id)
  await page.setViewportSize({width:1440,height:980})
  await page.getByRole('button',{name:'Sign out',exact:true}).click()
  await signIn(page,'pilot-owner@example.invalid')
  owner.csrfToken = (await json(await context.request.get(portalUrl + '/api/session'))).csrfToken
  await page.goto(at('projects'))
  await page.getByRole('link',{name,exact:true}).press('Enter')
  assert.equal(new URL(page.url()).searchParams.get('project'),saved.id)
  await page.getByText('Choose a base image before reviewing a build plan.',{exact:true}).waitFor()

  const project = root + '/projects/' + saved.id
  assert.deepEqual(await json(await context.request.get(project + '/feed')), {enabled:false,name:null})
  const uploadResponse = await context.request.post(project + '/packages',{
    headers:{'X-CSRF':owner.csrfToken,'Content-Type':'application/octet-stream'},data:archive,
  })
  const upload = await json(uploadResponse)
  const missingBase = await command(owner,project + '/plans/' + upload.id)
  assert.equal(missingBase.status(),409)
  assert.match((await missingBase.json()).error,/Choose a base image/)
  const chooseBaseImage = page.getByRole('link',{name:'Choose a base image',exact:true})
  assert.ok(await chooseBaseImage.evaluate(link => link.classList.contains('primary')))
  const planUrl = page.url()
  await page.getByRole('link',{name:'Add packages',exact:true}).press('Enter')
  await page.getByRole('navigation',{name:'Build plan sections',exact:true}).getByRole('button',{name:'Manifest',exact:true}).press('Enter')
  await page.getByText('Choose at least one package before resolving the manifest.',{exact:true}).waitFor()
  assert.ok(await page.getByRole('button',{name:'Resolve build manifest',exact:true}).isDisabled())
  await chooseBaseImage.press('Enter')
  await page.getByRole('heading',{name:'Configure ' + name,exact:true}).waitFor()
  await page.getByRole('button',{name:'Cancel',exact:true}).press('Enter')
  await page.getByRole('heading',{name,exact:true}).waitFor()
  assert.equal(page.url(),planUrl)
  // A long name of an image must not push its field over the next one, or the page off a phone.
  await save(portalUrl,owner,org,'/base-images',{image:'ghcr.io/valence-works/unassigned:long',title:'ghcr.io/valence-works/' + 'long-name-'.repeat(7)})
  await chooseBaseImage.press('Enter')
  await page.reload()
  await page.getByRole('heading',{name:'Configure ' + name,exact:true}).waitFor()
  const place = label => page.getByLabel(label,{exact:true}).boundingBox()
  for (const [left,right] of [['Base image','Package feed'],['Destination registry','Destination repository']]) {
    const [a,b] = [await place(left),await place(right)]
    assert.ok(a.x + a.width < b.x,left + ' runs into ' + right)
    assert.ok(a.y === b.y && Math.abs(a.height - b.height) <= 2,left + ' and ' + right + ' are not on one line')
  }
  await capture('project-settings-mobile',1180)
  await page.setViewportSize({width:1440,height:980})
  await page.getByRole('button',{name:'Enter a base image',exact:true}).click()
  await page.getByLabel('Resource name',{exact:true}).fill('Stock CShells')
  const { saved: baseImage } = await submitted('Add base image','/base-images',201)
  await page.getByRole('button',{name:'Enter a feed endpoint',exact:true}).click()
  await page.getByLabel('Resource name',{exact:true}).fill('Workflow package feed')
  await page.getByLabel('NuGet v3 service index',{exact:true}).fill(feedOrigin + '/workspace/v3/index.json')
  await page.getByLabel('Feed username',{exact:true}).fill('workspace-test')
  await page.getByLabel('Feed password or token',{exact:true}).fill(workspaceToken)
  const { saved: feed, answer: feedAnswer } = await submitted('Test and add feed','/feeds',201)
  assert.deepEqual(feedAnswer,{name:'workflow-package-feed',title:'Workflow package feed',address:feedOrigin + '/workspace/v3/index.json',hasLogin:true})
  await page.getByText('Advanced configuration',{exact:true}).click()
  await page.getByRole('button',{name:'Use hello-host sample settings',exact:true}).click()
  const { saved: configured } = await submitted('Save service settings', '/projects', 200)
  assert.deepEqual([configured.baseImageId,configured.feedId,configured.registryId],[baseImage.id,feed.id,null])
  await page.getByRole('heading',{name,exact:true}).waitFor()
  assert.equal(page.url(),planUrl)
  await page.locator('a.primary').filter({hasText:'Add packages'}).waitFor()
  await page.goto(at('packages',{project:saved.id}))

  async function operation(id) {
    const finished = await until(async () => {
      const state = await json(await context.request.get(project + '/operations/' + id))
      return ['Succeeded','Failed'].includes(state.status) ? state : null
    }, 'Operation did not succeed: ' + id, 150000)
    assert.equal(finished.status,'Succeeded',finished.error)
    return finished
  }
  const planned = await submit(/^Plan from package/,project + '/plans/' + upload.id,202)
  const plan = await operation(planned.id)
  assert.equal(plan.publicationDeferred,true)
  assert.equal(plan.result.destination,null)
  const acceptedBuild = await submit('Build image',project + '/builds/' + plan.id,202)
  const built = await operation(acceptedBuild.id)
  localImages.push('nuplane-local/candidate:' + built.id.replaceAll('-',''))
  assert.equal(built.parentId,plan.id)
  assert.equal((await command(owner,project + '/publications/' + built.id)).status(),409)
  assert.equal((await outsider.context.request.get(project + '/publication-review/' + built.id)).status(),404)
  const invitation = await invite(portalUrl,owner,org,'pilot-dev@example.invalid')
  const publisher = await login('pilot-dev')
  await json(await command(publisher,portalUrl + '/api/invitations/redeem',{token:invitation.token}))
  assert.equal((await callApi(portalUrl,publisher,'/projects',{organization:org,method:'post',data:{name:'unauthorized',registry:''}})).status(),403)
  await publisher.page.goto(at('builds',{project:saved.id,operation:built.id}))
  await publisher.page.getByRole('button',{name:'Review publication',exact:true}).click()
  await publisher.page.getByText(/Ask an organization owner to connect a registry/).waitFor()
  await publisher.context.close()

  await page.getByRole('button',{name:'Review publication',exact:true}).press('Enter')
  const review = page.getByRole('region',{name:'Publication review'})
  await review.getByText('No registry and repository selected',{exact:true}).waitFor()
  await review.getByRole('link',{name:'Configure publication destination'}).click()
  await page.getByRole('button',{name:'Enter a registry endpoint',exact:true}).click()
  await page.getByLabel('Resource name',{exact:true}).fill('Shared image registry')
  const { saved: registry } = await submitted('Test and add registry','/registries',201)
  await page.getByLabel('Destination repository',{exact:true}).fill('onboarding/workflow')
  const { saved: destination } = await submitted('Save service settings','/projects',200)
  assert.deepEqual([destination.registryId,destination.repository],[registry.id,'onboarding/workflow'])
  assert.equal(new URL(page.url()).searchParams.get('operation'),built.id)
  await review.getByText(repositoryHost + '/onboarding/workflow',{exact:true}).waitFor()
  assert.equal(await review.count(),1)
  await review.getByRole('button',{name:'Cancel publication',exact:true}).press('Enter')
  await review.waitFor({state:'detached'})
  assert.equal(new URL(page.url()).searchParams.get('review'),null)
  assert.equal((await command(owner,project + '/publications/' + built.id)).status(),409)
  await page.getByRole('button',{name:'Review publication',exact:true}).press('Enter')
  await review.getByText(repositoryHost + '/onboarding/workflow',{exact:true}).waitFor()
  const currentDestination = await save(portalUrl,owner,org,'/projects',{name:destination.shortName,repository:'onboarding/current',basedOn:destination.revision})
  const stale = page.waitForResponse(response => response.url().startsWith(project + '/publications/' + built.id + '?'))
  await review.getByRole('button',{name:'Confirm publication',exact:true}).press('Enter')
  assert.equal((await stale).status(),409)
  await page.getByRole('alert').filter({hasText:'Review the current publication destination'}).waitFor()
  await review.getByRole('button',{name:'Refresh destination',exact:true}).click()
  await review.getByText(repositoryHost + '/onboarding/current',{exact:true}).waitFor()
  assert.equal(await page.getByRole('alert').count(),0)
  await review.getByText(built.result.image,{exact:true}).waitFor()
  await capture('project-publication-review')
  await page.setViewportSize({width:320,height:780})
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
  await capture('project-publication-mobile',1180)
  await page.setViewportSize({width:1440,height:980})
  const publishedResponse = page.waitForResponse(response => response.url().startsWith(project + '/publications/' + built.id + '?'))
  await review.getByRole('button',{name:'Confirm publication',exact:true}).press('Enter')
  const publish = await operation((await json(await publishedResponse,202)).id)
  localImages.push(repositoryHost + '/onboarding/current:candidate-' + built.id.replaceAll('-',''))
  assert.equal(publish.parentId,built.id)
  async function manifest(digest) {
    const response = await fetch('http://' + repositoryHost + '/v2/onboarding/current/manifests/' + digest,{
      headers:{Accept:'application/vnd.docker.distribution.manifest.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json'},
    })
    assert.equal(response.status,200)
    return response.json()
  }
  const index = await manifest(publish.result.digest)
  const platformImage = index.manifests?.find(entry => entry.platform?.os === 'linux' && entry.platform.architecture === (arm ? 'arm64' : 'amd64'))
  const published = platformImage ? await manifest(platformImage.digest) : index
  assert.ok([publish.result.digest,platformImage?.digest,published.config.digest].includes(built.result.image),
    'Published manifest or config digest must identify the verified build image')
  const laterDestination = await save(portalUrl,owner,org,'/projects',{name:destination.shortName,repository:'onboarding/later'})
  const recordedReview = await json(await context.request.get(project + '/publication-review/' + built.id))
  assert.equal(recordedReview.publicationId,publish.id)
  assert.equal(recordedReview.destination.repository,currentDestination.repository)
  const replay = await json(await command(owner,project + '/publications/' + built.id + '?destinationRevision=' + currentDestination.revision),202)
  assert.equal(replay.id,publish.id)
  assert.equal((await command(owner,project + '/publications/' + built.id + '?destinationRevision=' + laterDestination.revision)).status(),409)
  await page.goto(at('builds',{project:saved.id,operation:built.id}))
  await page.getByRole('button',{name:'Review publication',exact:true}).click()
  await review.getByRole('button',{name:'Open recorded publication',exact:true}).press('Enter')
  assert.equal(new URL(page.url()).searchParams.get('operation'),publish.id)

  await page.goto(at('projects'))
  await custom()
  await page.getByLabel('Service name',{exact:true}).fill('Second gateway')
  await page.getByLabel('Base image',{exact:true}).selectOption(baseImage.address)
  await page.getByLabel('Package feed',{exact:true}).selectOption(feed.shortName)
  await page.getByText('Publication destination',{exact:true}).click()
  await page.getByLabel('Destination registry',{exact:true}).selectOption(registry.shortName)
  await page.getByLabel('Destination repository',{exact:true}).fill('onboarding/second')
  const { saved: second } = await submitted('Create service', '/projects', 201)
  assert.deepEqual([second.baseImageId,second.feedId,second.registryId],[baseImage.id,feed.id,registry.id])
  await writeFile(resolve(directory,'project-onboarding.json'), JSON.stringify({
    stock:{template,digest:stock.digest,confirmed:false}, project:saved.id, plan:plan.id, build:built.id,
    verifiedImage:built.result.image, publication:publish.id, publishedDigest:publish.result.digest,
    publishedConfig:published.config.digest, registry:registry.id, feed:feed.id, secondProject:second.id,
  },null,2) + '\n')
  console.log('Project onboarding: empty organization, stock review, resumed destination-free build, reviewed publication and reused connections passed.')
}
