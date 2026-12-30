import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { callApi, request, type Organization, type Project } from '../api'
import type { EntityArtKey } from '../design/art/art'
import { EmptyState, EntityIcon } from '../design/Primitives'
import { WorkspaceLink } from './WorkspaceShell'
import { useLocalDocker } from './localDocker'
import { BuildHeading, configureButton, ProjectList } from './ProjectList'
import { RegistryProvisioning } from './RegistryProvisioning'
import type { WorkspaceLocation } from './navigation'

type Kind = 'BaseImage' | 'Feed' | 'Registry'
type Resource = { id?: string; shortName?: string; kind: Kind; name: string; address: string; managed?: boolean }
type Settings = {
  id: string; shortName: string; name: string; baseImageId: string | null; feedId: string | null; registryId: string | null;
  repository: string | null; shellSettings: string; revision: number; usesLegacyBaseImage?: boolean
}
type Workspace = { publicDockerHub?: boolean; resources: Resource[]; projects: Settings[]; managedRepositoryPrefix: string; suggestedBaseImage: string; starterSettings: string; developmentRegistry: string | null }
type Section = 'Projects' | Kind
const labels: Record<Section, string> = { Projects: 'Projects', BaseImage: 'Base images', Feed: 'Package feeds', Registry: 'Container registries' }
const resourceIcons: Record<Kind, EntityArtKey> = { BaseImage: 'baseImage', Feed: 'feed', Registry: 'registry' }

/** What the API calls it. A base image is its address. */
const nameOf = (resource: Resource) => resource.shortName ?? resource.address

function errorText(error: unknown) {
  return error instanceof Error ? error.message : 'The request could not be completed.'
}

export function OrganizationWorkspace({ organization, section, token, projects, navigate, onProjectsChanged, configureProject, returnBuild, returnToPlan }: {
  organization: Organization; section: Section; token: string; projects: Project[]
  navigate: (next: WorkspaceLocation) => void; onProjectsChanged: () => void; configureProject?: string; returnBuild?: string; returnToPlan: boolean
}) {
  const localDocker = useLocalDocker()
  const [workspace, setWorkspace] = useState<Workspace>()
  const [error, setError] = useState('')
  const [custom, setCustom] = useState(false)
  const [created, setCreated] = useState<Settings>()
  const startingPoint = useRef<HTMLHeadingElement>(null)
  const savedProject = useRef<HTMLDivElement>(null)
  const lastOpen = useRef<string>(undefined)
  const openForm = useRef<object>(undefined)
  const url = `/api/orgs/${organization.id}/workspace`
  const selected = configureProject === 'new' ? 'new' : workspace?.projects.find(row => row.id === configureProject)
  useEffect(() => { if (selected === 'new' && !custom) startingPoint.current?.focus() }, [selected, custom])
  useEffect(() => {
    openForm.current = {}
    return () => { openForm.current = undefined }
  }, [configureProject])
  // The form takes the place of the list. Whoever closes it continues at the button that opens it, or at the notice about a new service.
  // Somebody who left through the menu stays there.
  useEffect(() => {
    if (!configureProject && lastOpen.current && document.activeElement === document.body)
      document.getElementById(configureButton(lastOpen.current))?.focus()
    lastOpen.current = configureProject
  }, [configureProject])
  useEffect(() => { if (created) savedProject.current?.focus() }, [created])

  useEffect(() => {
    const abort = new AbortController()
    request<Workspace>(url, { signal: abort.signal }).then(setWorkspace, reason => {
      if (!abort.signal.aborted) setError(errorText(reason))
    })
    return () => abort.abort()
  }, [url])

  const refreshWorkspace = useCallback(() => request<Workspace>(url).then(value => { setWorkspace(value); return value },
    reason => { setError(errorText(reason)) }), [url])

  /** Call this before saving, and what it returns afterwards. Somebody who went on in the meantime stays where they are. */
  function saveProject() {
    const form = openForm.current
    return async (name: string) => {
      const saved = await refreshWorkspace()
      onProjectsChanged()
      if (openForm.current !== form) return
      if (selected === 'new') setCreated(saved?.projects.find(row => row.shortName === name))
      closeEditor()
    }
  }

  function edit(service: Settings | 'new') {
    setCustom(false)
    setCreated(undefined)
    navigate({ view:'projects', organization:organization.id, configureProject:service === 'new' ? service : service.id })
  }

  function closeEditor() {
    if (configureProject && (returnBuild || returnToPlan)) {
      navigate(returnBuild
        ? { view:'builds', organization:organization.id, project:configureProject, operation:returnBuild, publicationReview:true }
        : { view:'project', organization:organization.id, project:configureProject })
      document.getElementById('workspace-main')?.focus()
      return
    }
    navigate({ view:'projects', organization:organization.id })
  }

  function addResource(resource: Resource) {
    // The API doesn't give the ID, and what was there already has one.
    const same = (row: Resource) => row.kind === resource.kind && nameOf(row) === nameOf(resource)
    setWorkspace(state => state && ({ ...state, resources: [...state.resources.filter(row => !same(row)), { ...state.resources.find(same), ...resource }] }))
  }

  return <div className="grid min-w-0 gap-5">
    <header className="flex flex-wrap items-center justify-between gap-3">
      {section === 'Projects' ? <BuildHeading/> : <h1>{labels[section]}</h1>}
      {workspace && section === 'Projects' && !selected && <button className={created ? 'secondary' : 'primary'} type="button" id={configureButton('new')} onClick={() => edit('new')}>New service</button>}
    </header>
    {error ? <p className="notice" role="alert">{error}</p> : !workspace ? <p role="status">Loading organization…</p> :
      section === 'Projects' ? <>
          {created && !selected && <div ref={savedProject} tabIndex={-1} className="panel flex flex-wrap items-center gap-3">
            <p role="status">{created.name} saved.</p>
            <WorkspaceLink route={{view:'project',organization:organization.id,project:created.id}} navigate={navigate} className="primary">Open build plan</WorkspaceLink>
          </div>}
          {configureProject && !selected && <p role="status">These settings are unavailable.</p>}
          {selected === 'new' && !custom && <section className="panel grid gap-3" aria-label="Service starting point">
            <h2 ref={startingPoint} tabIndex={-1}>What do you want to run?</h2>
            <div className="grid gap-3 sm:grid-cols-3">
              <StartingPoint icon="blueprint" title="Start from a template">
                <p>{localDocker ? 'Review a stock application such as Elsa Essentials, with its pinned image and storage settings.' : 'Begin with a ready-made application and adjust it.'}</p>
                {localDocker && <WorkspaceLink route={{view:'deployments',organization:organization.id,template:'elsa-essentials-development'}} navigate={navigate} className="secondary">Review Elsa Essentials</WorkspaceLink>}
                <WorkspaceLink route={{view:'marketplace',organization:organization.id}} navigate={navigate} className="secondary">Browse application templates</WorkspaceLink>
              </StartingPoint>
              <StartingPoint icon="registry" title="Use an existing image">
                <p>{localDocker ? 'Review the exact image from a registry you can pull from.' : 'Add an image from a registry to a new application.'}</p>
                {localDocker ? <WorkspaceLink route={{view:'deployments',organization:organization.id,registryImage:true}} navigate={navigate} className="secondary">Review a registry image</WorkspaceLink>
                  : <WorkspaceLink route={{view:'applications',organization:organization.id,runtimeApplication:'compose'}} navigate={navigate} className="secondary">New application</WorkspaceLink>}
              </StartingPoint>
              <StartingPoint icon="build" title="Build from packages">
                <p>Choose NuGet packages and let Packboat build the service. Choose a registry when you publish.</p>
                <button className="primary" type="button" onClick={() => setCustom(true)}>Build a custom image</button>
              </StartingPoint>
            </div>
            <button type="button" className="secondary justify-self-start" onClick={closeEditor}>Cancel</button>
          </section>}
          {selected && (selected !== 'new' || custom) &&
            <ProjectForm key={selected === 'new' ? 'new' : `${selected.id}/${selected.revision}`}
              value={selected === 'new' ? undefined : selected} workspace={workspace} token={token}
              organization={organization} onSaving={saveProject} onResource={addResource} onCancel={closeEditor} />}
          {!selected && <ProjectList organization={organization.id} navigate={navigate} onConfigure={edit}
            projects={[...workspace.projects].sort((left, right) => left.name.localeCompare(right.name)).map(project => ({
              ...project, latestBuild: projects.find(item => item.id === project.id)?.latestBuild ?? null,
            }))} />}
        </> : <div className="workspace-columns">
          <div className="grid min-w-0 content-start gap-4">
            {section === 'Registry' && workspace.publicDockerHub && <section className="panel grid justify-items-start gap-2">
              <h2 className="flex items-center gap-2"><EntityIcon kind="registry" size={36}/> Docker Hub</h2>
              <p>Deploy a public image directly. No registry account or setup required.</p>
              <WorkspaceLink route={{view:'applications', organization:organization.id, runtimeApplication:'image'}} navigate={navigate} className="primary">Deploy from Docker Hub</WorkspaceLink>
            </section>}
            {section === 'Registry' && workspace.publicDockerHub && <h2>Publishing destinations</h2>}
            {section === 'Registry' && workspace.publicDockerHub && !workspace.resources.some(r => r.kind === 'Registry')
              ? <p>No publishing destinations connected.</p>
              : <ResourceList resources={workspace.resources} kind={section} />}
          </div>
          <div className="grid min-w-0 gap-4">
            <ResourceForm key={section} kind={section} workspace={workspace} token={token} organization={organization}
              onSave={addResource} />
            {section === 'Registry' && <RegistryProvisioning key={organization.id} organization={organization} token={token} onRegistryCreated={refreshWorkspace} />}
          </div>
        </div>}
  </div>
}

function StartingPoint({ icon, title, children }: { icon: EntityArtKey; title: string; children: React.ReactNode }) {
  return <section className="grid min-w-0 content-start justify-items-start gap-2 rounded-lg border border-line p-3">
    <h3 className="flex items-center gap-2 font-semibold"><EntityIcon kind={icon} size={30}/>{title}</h3>
    {children}
  </section>
}

export function MemberResources({ organization, kind, label }: { organization: Organization; kind: Kind; label: string }) {
  const [resources, setResources] = useState<Resource[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    const abort = new AbortController()
    request<Resource[]>(`/api/orgs/${organization.id}/workspace/resources`, { signal: abort.signal }).then(setResources, reason => {
      if (!abort.signal.aborted) setError(errorText(reason))
    })
    return () => abort.abort()
  }, [organization.id])

  return <div className="grid gap-5">
    <h1>{label}</h1>
    {error ? <p className="notice" role="alert">{error}</p> : resources ? <ResourceList resources={resources} kind={kind} assigned />
      : <p role="status">Loading resources…</p>}
  </div>
}

function ResourceList({ resources, kind, assigned }: { resources: Resource[]; kind: Kind; assigned?: boolean }) {
  const visible = resources.filter(resource => resource.kind === kind).sort((left, right) => left.name.localeCompare(right.name))
  return <section className="min-w-0" aria-label={labels[kind]}>
    {visible.length ? <ul className="entity-list">
      {visible.map(resource => <li key={nameOf(resource)} className="entity-list-row">
        <span className="entity-list-art"><EntityIcon kind={resourceIcons[kind]} size={44} /></span>
        <div><strong>{resource.name}</strong><code className="text-sm text-muted">{resource.address}</code></div>
      </li>)}
    </ul> : <EmptyState icon={resourceIcons[kind]} title={`No ${labels[kind].toLowerCase()}`}>
      {assigned ? 'Your services have none of these assigned.' : 'No resources of this type registered yet.'}
    </EmptyState>}
  </section>
}

function ResourceForm({ kind, workspace, token, organization, onSave, onCancel }: {
  kind: Kind; workspace: Workspace; token: string; organization: Organization; onSave: (resource: Resource) => void
  onCancel?: () => void
}) {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const baseImage = kind === 'BaseImage'
  const registry = kind === 'Registry'
  const localRegistry = registry && workspace.developmentRegistry
  const addressLabel = baseImage ? 'Base image reference' : registry ? 'Registry hostname' : 'NuGet v3 service index'
  const label = { BaseImage: 'Add base image', Feed: 'Test and add feed', Registry: 'Test and add registry' }[kind]

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const field = new FormData(form)
    setBusy(true)
    setError('')
    try {
      const post = <T,>(path: string, body: object) =>
        callApi<T>(path, { token, organization: organization.slug, method: 'POST', body: { title: field.get('name'), ...body } })
      if (baseImage) {
        const saved = await post<{ image: string; title: string }>('/base-images', { image: field.get('address') })
        onSave({ kind, name: saved.title, address: saved.image })
      } else {
        const saved = await post<{ name: string; title: string; address: string }>(registry ? '/registries' : '/feeds',
          { name: null, address: field.get('address'), username: field.get('username'), password: field.get('password') })
        onSave({ kind, shortName: saved.name, name: saved.title, address: saved.address })
      }
      form.reset()
    } catch (reason) { setError(errorText(reason)) }
    finally { setBusy(false) }
  }

  return <form className="panel grid min-w-0 gap-3" onSubmit={event => void submit(event)}>
    <h2>{{ BaseImage: 'Register a base image', Feed: 'Connect a package feed', Registry: 'Connect a container registry' }[kind]}</h2>
    {registry && workspace.publicDockerHub && <p className="text-sm">This form connects a publishing destination for custom builds.</p>}
    <label className="grid gap-1">Resource name<input name="name" className="field" required maxLength={100} /></label>
    <label className="grid gap-1">{addressLabel}<input name="address" className="field" required maxLength={512}
      defaultValue={baseImage ? workspace.suggestedBaseImage : localRegistry || undefined}
      placeholder={registry ? 'team.azurecr.io' : baseImage ? undefined : 'https://packages.example.com/v3/index.json'} /></label>
    {!baseImage && !localRegistry && <div className="grid gap-3 sm:grid-cols-2">
      <label className="grid gap-1">{registry ? 'Registry token name' : 'Feed username'}<input name="username" className="field" autoComplete="off" required={registry} maxLength={200} /></label>
      <label className="grid gap-1">{registry ? 'Registry token password' : 'Feed password or token'}<input name="password" className="field"
        type="password" autoComplete="new-password" required={registry} maxLength={4096} /></label>
    </div>}
    <div className="flex flex-wrap gap-2">
      <button className="primary" disabled={busy}>{busy ? 'Saving…' : label}</button>
      {onCancel && <button type="button" className="secondary" disabled={busy} onClick={onCancel}>Cancel connection</button>}
    </div>
    {error && <p className="notice" role="alert">{error}</p>}
  </form>
}

/** Adds the settings exactly as somebody typed them. Reading and writing them again would lose their layout, and digits of large numbers. */
function withSettings(project: string, settings: string) {
  let parsed: unknown
  try { parsed = JSON.parse(settings) } catch { /* Refused below. */ }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error('Enter CShells settings as a JSON object.')
  return `${project.slice(0, -1)},"settings":${settings}}`
}

function ProjectForm({ value, workspace, token, organization, onSaving, onResource, onCancel }: {
  value?: Settings; workspace: Workspace; token: string; organization: Organization; onSaving: () => (name: string) => Promise<void>
  onResource: (resource: Resource) => void; onCancel: () => void
}) {
  const [settings, setSettings] = useState(value?.shellSettings ?? '{}')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const resources = (kind: Kind) => workspace.resources.filter(resource => resource.kind === kind)
  const current = (id?: string | null) => {
    const found = workspace.resources.find(resource => id && resource.id === id)
    return found ? nameOf(found) : ''
  }
  const [baseImage, setBaseImage] = useState(() => current(value?.baseImageId))
  const [feed, setFeed] = useState(() => current(value?.feedId))
  const [registry, setRegistry] = useState(() => current(value?.registryId))
  const [connecting, setConnecting] = useState<Kind>()
  const title = useRef<HTMLHeadingElement>(null)
  const connector = useRef<HTMLDivElement>(null)
  useEffect(() => { title.current?.focus() }, [])
  useEffect(() => { if (connecting) connector.current?.focus() }, [connecting])
  const managed = resources('Registry').some(resource => nameOf(resource) === registry && resource.managed)
  const canKeepDefaults = value?.usesLegacyBaseImage && !baseImage
  const registryRequired = Boolean(value?.registryId || (value?.usesLegacyBaseImage && baseImage))

  function connected(resource: Resource) {
    onResource(resource)
    if (resource.kind === 'BaseImage') setBaseImage(nameOf(resource))
    if (resource.kind === 'Feed') setFeed(nameOf(resource))
    if (resource.kind === 'Registry') setRegistry(nameOf(resource))
    setConnecting(undefined)
    title.current?.focus()
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const finish = onSaving()
    setBusy(true)
    setError('')
    try {
      // Nothing leaves an existing project as it is. An empty text says that a new one has none yet.
      const none = value ? null : ''
      const project = JSON.stringify({
        name: value?.shortName ?? null, title: fields.get('name'), baseImage: baseImage || none, feed, registry: registry || none,
        repository: registry ? fields.get('repository') : null, basedOn: value?.revision ?? null,
      })
      const saved = await callApi<{ name: string }>('/projects', { token, organization: organization.slug, method: 'POST',
        body: settings === value?.shellSettings ? project : withSettings(project, settings) })
      await finish(saved.name)
    } catch (reason) { setError(errorText(reason)) }
    finally { setBusy(false) }
  }

  return <div className="grid min-w-0 gap-3"><form className="panel grid min-w-0 gap-3" onSubmit={event => void submit(event)}>
    <h2 ref={title} tabIndex={-1}>{value ? `Configure ${value.name}` : 'New service'}</h2>
    {!value && <p className="text-sm text-muted">Only a name is required to save. Choose a base image before reviewing a build plan.</p>}
    <label className="grid gap-1">Service name<input name="name" className="field" required maxLength={120} defaultValue={value?.name} /></label>
    <div className="grid gap-3 sm:grid-cols-2">
      <div className="grid gap-1"><label htmlFor="workspace-base-image">Base image</label><select id="workspace-base-image" className="field" required={Boolean(value?.baseImageId)} value={baseImage} onChange={event => setBaseImage(event.target.value)}>
        <option value="">{value?.usesLegacyBaseImage ? 'Keep current base image' : 'Choose later'}</option>{resources('BaseImage').map(row => <option key={row.address} value={row.address}>{row.name}</option>)}
      </select><button type="button" className="secondary justify-self-start" onClick={() => setConnecting('BaseImage')}>Enter a base image</button></div>
      <div className="grid gap-1"><label htmlFor="workspace-package-feed">Package feed</label><select id="workspace-package-feed" className="field" value={feed} onChange={event => setFeed(event.target.value)}>
        <option value="">{canKeepDefaults ? 'Use portal default feed' : 'Use uploaded packages'}</option>{resources('Feed').map(row => <option key={row.shortName} value={row.shortName}>{row.name}</option>)}
      </select><button type="button" className="secondary justify-self-start" onClick={() => setConnecting('Feed')}>Enter a feed endpoint</button></div>
    </div>
    <details open={value ? true : undefined} className="grid gap-2">
      <summary className="cursor-pointer font-semibold">Publication destination</summary>
      <div className="mt-2 grid gap-3 sm:grid-cols-2">
        <div className="grid content-start gap-1"><label htmlFor="workspace-registry">Destination registry</label><select id="workspace-registry" className="field" required={registryRequired} value={registry} onChange={event => setRegistry(event.target.value)}>
          <option value="">{canKeepDefaults ? 'Keep current registry' : 'Choose at publication'}</option>{resources('Registry').map(row => <option key={row.shortName} value={row.shortName}>{row.name}</option>)}
        </select><button type="button" className="secondary justify-self-start" onClick={() => setConnecting('Registry')}>Enter a registry endpoint</button></div>
        <div className="grid content-start gap-1"><label htmlFor="workspace-repository">Destination repository</label><input id="workspace-repository" name="repository" className="field"
          aria-describedby={managed ? 'workspace-repository-hint' : undefined} required={Boolean(registry)} disabled={!registry} maxLength={200}
          defaultValue={value?.repository ?? undefined} placeholder={`${managed ? workspace.managedRepositoryPrefix : 'team/'}hello-host`} />
          {managed && <span id="workspace-repository-hint" className="text-sm text-muted">Use a repository under <code>{workspace.managedRepositoryPrefix}</code>.</span>}</div>
      </div>
    </details>
    <details>
      <summary className="cursor-pointer font-semibold">Advanced configuration</summary>
      <label className="mt-2 grid gap-1">CShells settings JSON<textarea className="field font-mono" rows={6} maxLength={65536}
        value={settings} onChange={event => setSettings(event.currentTarget.value)} spellCheck={false} /></label>
      <button className="secondary mt-2" type="button" onClick={() => setSettings(JSON.stringify(JSON.parse(workspace.starterSettings), null, 2))}>Use hello-host sample settings</button>
    </details>
    <div className="flex flex-wrap gap-2">
      <button className="primary" disabled={busy}>{value ? 'Save service settings' : 'Create service'}</button>
      <button className="secondary" type="button" onClick={onCancel} disabled={busy}>Cancel</button>
    </div>
    {error && <p className="notice" role="alert">{error}</p>}
  </form>
  {connecting && <div ref={connector} tabIndex={-1} aria-label="Connect existing resource" role="region">
    <ResourceForm key={connecting} kind={connecting} workspace={workspace} token={token} organization={organization} onSave={connected}
      onCancel={() => { setConnecting(undefined); title.current?.focus() }} />
  </div>}
  </div>
}
