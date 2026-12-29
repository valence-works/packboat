import type { OperationKind } from '../api'

export const sections = [
  { view: 'projects', label: 'Build', area: 'build' },
  { view: 'packages', label: 'Packages', area: 'build' },
  { view: 'applications', label: 'Applications', area: 'applications' },
  { view: 'deployments', label: 'Deployments', area: 'applications' },
  { view: 'marketplace', label: 'Templates', area: 'applications' },
  { view: 'environments', label: 'Environments', area: 'environments' },
  { view: 'resources', label: 'Databases', area: 'environments' },
  { view: 'business-map', label: 'Business map', area: 'environments' },
  { view: 'feeds', label: 'Package feeds', area: 'settings' },
  { view: 'base-images', label: 'Base images', area: 'settings' },
  { view: 'registries', label: 'Container registries', area: 'settings' },
  { view: 'access', label: 'People and access', area: 'settings' },
] as const

// The first page listed for an area is where its menu link goes.
export const areas = [
  { id: 'applications', label: 'Applications' },
  { id: 'build', label: 'Build' },
  { id: 'environments', label: 'Environments' },
  { id: 'settings', label: 'Settings' },
] as const
export type Area = typeof areas[number]['id']

const applicationViews: WorkspaceView[] = ['connected-services', 'deployment-preview']
const environmentViews: WorkspaceView[] = ['business-connected-services', 'system-configuration']
export function areaOf(route: WorkspaceLocation): Area {
  if (isWebServer(route)) return 'environments'
  const section = sections.find(item => item.view === route.view)
  if (section) return section.area
  return applicationViews.includes(route.view) ? 'applications' : environmentViews.includes(route.view) ? 'environments' : 'build'
}

export const isWebServer = (route: WorkspaceLocation) => route.view === 'applications' && route.runtimeApplication === 'server'

export const projectViews = [
  { view: 'project', label: 'Build plan', kind: 'Plan' },
  { view: 'builds', label: 'Builds', kind: 'Build' },
  { view: 'candidates', label: 'Candidates', kind: 'Publish' },
] as const

export type ProjectView = typeof projectViews[number]['view']
export const resourceSections = { 'base-images': 'BaseImage', feeds: 'Feed', registries: 'Registry' } as const
export type ResourceView = keyof typeof resourceSections
export const connectedViews = { 'connected-services': 'Services', 'harbor-connected-services': 'Harbor', 'business-connected-services': 'Business map' } as const
export type ConnectedView = keyof typeof connectedViews
export function isConnectedView(view: string | null): view is ConnectedView {
  return view !== null && Object.hasOwn(connectedViews, view)
}
export type WorkspaceView = ConnectedView | typeof sections[number]['view'] | ProjectView | 'profile' | 'releases' | 'workshop' | 'harbor-review' | 'hosted-deployment' | 'project-runtime' | 'project-images' | 'deployment-preview' | 'harbor-change-preview' | 'system-configuration' | 'blueprint' | 'world'
export type HarborLocation = {
  facility?: string; resource?: string; registry?: string; digest?: string; publication?: string
  zoom?: number; study?: 'studies' | 'construction'; launch?: string; berthTab?: 'history'
}
export const planSections = ['packages', 'discover', 'features', 'configuration', 'manifest'] as const
export type PlanSection = typeof planSections[number]

export type PreviewLocation = { environment?: string; application?: string; monitor?: string; fingerprint?: string; execution?: string }
export function isPreviewView(view: string | null) {
  return view === 'deployment-preview' || view === 'harbor-change-preview'
}
export type EnvironmentListLocation = {
  layout?: 'table'
  query?: string
  placements?: 'with' | 'without'
}

/** One template, or a task: writing a file, or making a template from a saved version of an application. */
export type TemplatesLocation = { name?: string; task?: 'file' | 'save'; version?: string }
function readTemplates(query: URLSearchParams): TemplatesLocation | undefined {
  const name = /^[a-z0-9-]{1,60}$/.exec(query.get('template') ?? '')?.[0], version = /^[a-f0-9-]{36}-[1-9][0-9]*$/.exec(query.get('version') ?? '')?.[0]
  if (query.get('task') === 'save' && version) return { task: 'save', version }
  return query.get('task') === 'file' ? { task: 'file', name } : name ? { name } : undefined
}

export const mapLayers = ['environments', 'resources', 'evidence'] as const
export type MapLayer = typeof mapLayers[number]

export type WorkspaceLocation = {
  configureProject?: string
  registryResource?: string
  publicationReview?: boolean
  runtimePlacement?: string
  runtimeApplication?: string
  resourceProvider?: string
  runtimeService?: string
  registryImage?: boolean
  mapLayer?: MapLayer
  environmentList?: EnvironmentListLocation
  view: WorkspaceView; planSection?: PlanSection; packageQuery?: string; observation?: string; service?: string; heartbeat?: string; templates?: TemplatesLocation; template?: 'orchard-core' | 'elsa-essentials-development' | 'elsa-workbench-postgresql'; organization?: string; project?: string; operation?: string; deployment?: string; environment?: string; harbor?: HarborLocation; business?: { environment?: string; node?: string }; preview?: PreviewLocation
}

export function isProjectView(view: WorkspaceView): view is ProjectView {
  return projectViews.some(item => item.view === view)
}

export function viewForOperation(kind: OperationKind): ProjectView {
  return projectViews.find(item => item.kind === kind)!.view
}

export function readWorkspaceLocation(): WorkspaceLocation {
  const query = new URLSearchParams(location.search)
  const view = query.get('view')
  const defaultView = !view && !query.has('project') && !query.has('operation') ? 'applications' : 'project'
  const template = query.get('template')
  return conventionalLocation({
    view: isConnectedView(view) || isPreviewView(view) || view === 'profile' || view === 'system-configuration' || view === 'blueprint' || view === 'world' || view === 'harbor-review' || view === 'hosted-deployment' || view === 'project-runtime' || view === 'project-images' || view === 'workshop' || view === 'releases' ? view
      : projectViews.find(item => item.view === view)?.view ?? sections.find(section => section.view === view)?.view ?? defaultView,
    ...((view === 'business-map' || isConnectedView(view)) && { mapLayer: mapLayers.find(layer => layer === query.get('mapLayer')) }),
    ...(view === 'environments' && { environmentList: readEnvironmentList(query) }),
    planSection: view === 'profile' ? planSections.find(section => section === query.get('section')) : undefined,
    packageQuery: view === 'profile' ? query.get('q')?.slice(0, 100) : undefined,
    templates: view === 'marketplace' ? readTemplates(query) : undefined,
    template: view === 'deployments' && (template === 'orchard-core' || template === 'elsa-essentials-development' || template === 'elsa-workbench-postgresql') ? template : undefined,
    configureProject: view === 'projects' ? query.get('configure') ?? undefined : undefined,
    registryResource: view === 'registries' ? query.get('registry') ?? undefined : undefined,
    publicationReview: (view === 'builds' || view === 'workshop') && query.get('review') === 'publication',
    runtimePlacement: view === 'deployments' ? query.get('placement') ?? undefined : undefined,
    resourceProvider: view === 'resources' ? query.get('provider') ?? undefined : undefined,
    runtimeApplication: view === 'applications' ? query.get('application') ?? undefined : undefined,
    runtimeService: view === 'deployments' && !query.has('placement') && !template && !query.has('source') &&
      /^[a-z](?:[a-z0-9-]{0,46}[a-z0-9])?$/.test(query.get('container') ?? '') ? query.get('container')! : undefined,
    registryImage: view === 'deployments' && query.get('source') === 'registry' && !query.has('placement'),
    organization: query.get('organization') ?? undefined,
    project: query.get('project') ?? undefined,
    environment: query.get('environment') ?? undefined,
    operation: query.get('operation')?.toLowerCase(),
    ...((query.has('mapEnvironment') || query.has('mapNode')) && { business: { environment: query.get('mapEnvironment') ?? undefined, node: query.get('mapNode') ?? undefined } }),
    ...(isPreviewView(view) && { preview: {
      environment: query.get('previewEnv') ?? undefined, application: query.get('previewApplication') ?? undefined,
      execution: query.get('execution') ?? undefined, monitor: query.get('previewMonitor') ?? undefined, fingerprint: query.get('reviewedPlan') ?? undefined,
    } }),
    ...(isConnectedView(view) && { observation: query.get('observation') ?? undefined, service: query.get('service') ?? undefined, heartbeat: query.get('heartbeat') ?? undefined }),
    deployment: view === 'blueprint' ? query.get('deployment') ?? undefined : undefined,
    ...(view === 'harbor-review' && { harbor: readHarborLocation(query) }),
    ...((view === 'hosted-deployment' || view === 'project-images') && { harbor: { publication: query.get('publication') ?? undefined, digest: query.get('digest')?.toLowerCase() } }),
    ...((view === 'deployments' || view === 'project-runtime') && { harbor: { launch: query.get('launch') ?? undefined, berthTab: query.get('berthTab') === 'history' ? 'history' : undefined } }),
  })
}

const retiredViews = ['world','harbor-review','harbor-connected-services','harbor-change-preview']
export const isRetiredView = (view: string | null) => view !== null && retiredViews.includes(view)

export function conventionalLocation(route: WorkspaceLocation): WorkspaceLocation {
  if (!isRetiredView(route.view)) return route
  const { organization, project, business, harbor, operation } = route
  const context = { organization, project, business }
  const owningPage: WorkspaceLocation = { ...context,
    view: business?.environment || business?.node ? 'business-map' : project ? 'project' : 'projects' }
  if (route.view === 'harbor-connected-services') return { ...route, view:'connected-services', environment:undefined }
  if (route.view === 'harbor-change-preview') return { ...route, view:'deployment-preview', environment:undefined }
  if (route.view === 'world') return business?.environment
    ? { view:'environments', organization, business }
    : owningPage
  if ((harbor?.study || route.environment) && !harbor?.facility && !operation && !harbor?.launch && !harbor?.berthTab)
    return owningPage
  if (harbor?.facility === 'hosted-berth') return { ...context, view:'hosted-deployment', operation, harbor }
  if (harbor?.facility === 'yard' && harbor.registry) return { ...context, view:'registries', registryResource:harbor.registry }
  if (harbor?.facility === 'yard') return { ...context, view:'project-images', harbor }
  if (harbor?.facility === 'supply') return { ...context, view:'packages' }
  if (harbor?.facility === 'workshop' || harbor?.facility === 'secondWorkshop' || operation)
    return { ...context, view:'project', project:operation ? project : harbor?.resource ?? project, operation }
  if (!harbor?.facility || harbor.facility === 'berth' || harbor.facility === 'berth-0')
    return business?.node && !harbor?.launch && !harbor?.berthTab ? { ...context, view:'releases' }
      : { ...context, view:project ? 'project-runtime' : 'deployments', harbor }
  return owningPage
}

function readEnvironmentList(query: URLSearchParams): EnvironmentListLocation {
  const placements = query.get('placements')
  return {
    layout: query.get('layout') === 'table' ? 'table' : undefined,
    query: query.get('environmentSearch')?.slice(0, 120),
    placements: placements === 'with' || placements === 'without' ? placements : undefined,
  }
}

function readHarborLocation(query: URLSearchParams): HarborLocation {
  const facility = query.get('facility') ?? undefined
  const study = query.get('study')
  const zoom = Number(query.get('zoom')) || (query.get('scale') === 'facility' ? 145 : undefined)
  return {
    facility, zoom, resource: query.get('resource') ?? undefined, registry: facility === 'yard' ? query.get('registry') ?? undefined : undefined,
    digest: query.get('digest')?.toLowerCase(), publication: query.get('publication') ?? undefined,
    study: study === 'studies' || study === 'construction' ? study : undefined,
    launch: query.get('launch') ?? undefined, berthTab: query.get('berthTab') === 'history' ? 'history' : undefined,
  }
}

export function workspaceHref(route: WorkspaceLocation) {
  route = conventionalLocation(route)
  const query = new URLSearchParams()
  if (route.view !== 'project') query.set('view', route.view)
  if (route.view === 'environments') {
    const list = route.environmentList
    if (list?.layout) query.set('layout', list.layout)
    if (list?.query) query.set('environmentSearch', list.query)
    if (list?.placements) query.set('placements', list.placements)
  }
  if (route.view === 'profile' && route.planSection) query.set('section', route.planSection)
  if (route.view === 'profile' && route.packageQuery) query.set('q', route.packageQuery)
  if (route.view === 'projects' && route.configureProject) query.set('configure', route.configureProject)
  if (route.view === 'registries' && route.registryResource) query.set('registry', route.registryResource)
  if ((route.view === 'builds' || route.view === 'workshop') && route.publicationReview) query.set('review', 'publication')
  if (route.view === 'marketplace' && route.templates) {
    if (route.templates.name) query.set('template', route.templates.name)
    if (route.templates.task) query.set('task', route.templates.task)
    if (route.templates.version) query.set('version', route.templates.version)
  }
  if (route.view === 'resources' && route.resourceProvider) query.set('provider', route.resourceProvider)
  if (route.view === 'applications' && route.runtimeApplication) query.set('application', route.runtimeApplication)
  if (route.view === 'deployments' && route.template) query.set('template', route.template)
  if (route.view === 'deployments' && route.runtimeService && !route.runtimePlacement && !route.registryImage && !route.template)
    query.set('container', route.runtimeService)
  if (route.view === 'deployments' && route.runtimePlacement) query.set('placement', route.runtimePlacement)
  if (route.view === 'deployments' && !route.runtimePlacement && route.registryImage) query.set('source', 'registry')
  if (route.organization) query.set('organization', route.organization)
  if (route.project) query.set('project', route.project)
  if (route.environment) query.set('environment', route.environment)
  if (route.business?.environment) query.set('mapEnvironment', route.business.environment)
  if (route.business?.node) query.set('mapNode', route.business.node)
  if ((route.view === 'business-map' || isConnectedView(route.view)) && route.mapLayer) query.set('mapLayer', route.mapLayer)
  if (isPreviewView(route.view) && route.preview) {
    if (route.preview.environment) query.set('previewEnv', route.preview.environment)
    if (route.preview.application) query.set('previewApplication', route.preview.application)
    if (route.preview.execution) query.set('execution', route.preview.execution)
    if (route.preview.monitor) query.set('previewMonitor', route.preview.monitor)
    if (route.preview.fingerprint) query.set('reviewedPlan', route.preview.fingerprint)
  }
  if (isConnectedView(route.view)) {
    if (route.observation) query.set('observation', route.observation)
    if (route.service) query.set('service', route.service)
    if (route.heartbeat !== undefined) query.set('heartbeat', route.heartbeat)
  }
  if (route.operation) query.set('operation', route.operation)
  if (route.view === 'blueprint' && route.deployment) query.set('deployment', route.deployment)
  if ((route.view === 'hosted-deployment' || route.view === 'project-images') && route.harbor) {
    if (route.harbor.publication) query.set('publication', route.harbor.publication)
    if (route.harbor.digest) query.set('digest', route.harbor.digest)
  }
  if ((route.view === 'deployments' || route.view === 'project-runtime') && route.harbor) {
    if (route.harbor.launch) query.set('launch', route.harbor.launch)
    if (route.harbor.berthTab) query.set('berthTab', route.harbor.berthTab)
  }
  const search = query.toString()
  return location.pathname + (search ? `?${search}` : '')
}
