import { lazy, Suspense, useEffect, useState, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import { ProfileEditor } from './builds/ProfileEditor'
import { BuildProject } from './builds/BuildProject'
import { ProjectReleases } from './builds/ProjectReleases'
import { canManage, HttpError, request, type Session, type Project, type Organization } from './api'
import { AcceptInvitation, clearInvitation, OrganizationSetup, readInvitation } from './onboarding/Onboarding'
import { MemberResources, OrganizationWorkspace } from './workspace/OrganizationWorkspace'
import { BuildHeading, ProjectList } from './workspace/ProjectList'
import { EntryShell, WorkspaceLink, WorkspaceShell } from './workspace/WorkspaceShell'
import { areaOf, conventionalLocation, isRetiredView, isConnectedView, isWebServer, isPreviewView, isProjectView, readWorkspaceLocation, resourceSections, sections, viewForOperation, workspaceHref,
  type WorkspaceLocation, type ResourceView } from './workspace/navigation'
import { EmptyState } from './design/Primitives'
import { RecordConnectedRun } from './connected-services/RecordConnectedRun'
import { isAzure } from './runtime/definitions'
import './styles.css'
import './design/shell.css'

const SystemManagement = lazy(() => import('./system/SystemManagement').then(module => ({ default: module.SystemManagement })))
const DeploymentChangePreview = lazy(() => import('./deployment-preview/DeploymentPreview'))
const ConnectedServices = lazy(() => import('./connected-services/ConnectedServices'))
const BusinessMap = lazy(() => import('./system/BusinessMap'))
const EnvironmentOverview = lazy(() => import('./system/EnvironmentOverview'))
const ProjectOperationsContext = lazy(() => import('./system/OperationsContext').then(module => ({ default: module.ProjectOperationsContext })))
const PublicationBlueprint = lazy(() => import('./blueprint/PublicationBlueprint'))
const HostedDeployment = lazy(() => import('./runtime/HostedDeployment'))
const Applications = lazy(() => import('./runtime/Applications'))
const WebServer = lazy(() => import('./runtime/WebServer'))
const AzureDeployment = lazy(() => import('./runtime/AzureDeployment'))
const OrganizationBerth = lazy(() => import('./runtime/OrganizationBerth'))
const Templates = lazy(() => import('./templates/Templates'))
const ProjectDelivery = lazy(() => import('./runtime/ProjectDelivery'))
const RegistryRecord = lazy(() => import('./harbor/RegistryFacilities').then(module=>({default:module.RegistryRecord})))

function App() {
  const [session, setSession] = useState<Session | null | undefined>()
  const [projects, setProjects] = useState<Project[]>([])
  const [organizations, setOrganizations] = useState<Organization[]>([])
  const [invite, setInvite] = useState(readInvitation)
  const [membershipRevision, setMembershipRevision] = useState(0)
  const [locationState, setLocationState] = useState(readWorkspaceLocation)
  const [error, setError] = useState('')

  useEffect(() => {
    const onHashChange = () => setInvite(readInvitation())
    const onPopState = () => setLocationState(readWorkspaceLocation())
    window.addEventListener('hashchange', onHashChange)
    window.addEventListener('popstate', onPopState)
    return () => {
      window.removeEventListener('hashchange', onHashChange)
      window.removeEventListener('popstate', onPopState)
    }
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    const signal = controller.signal
    request<Session>('/api/session', { signal }).then(async identity => {
      const [visible, memberOrganizations] = await Promise.all([
        request<Project[]>('/api/projects', { signal }), request<Organization[]>('/api/organizations', { signal }),
      ])
      if (signal.aborted) return
      setProjects(visible)
      setOrganizations(memberOrganizations)
      setSession(identity)
    }).catch(reason => {
      if (signal.aborted) return
      if (reason instanceof HttpError && reason.status === 401) setSession(null)
      else setError(reason instanceof Error ? reason.message : 'Could not load the workspace.')
    })
    return () => controller.abort()
  }, [membershipRevision])

  const projectsListOpen = locationState.view === 'projects'
  useEffect(() => {
    if (!session || !projectsListOpen) return
    const controller = new AbortController()
    request<Project[]>('/api/projects', { signal: controller.signal }).then(visible => {
      if (!controller.signal.aborted) setProjects(visible)
    }, () => undefined)
    return () => controller.abort()
  }, [session, projectsListOpen, membershipRevision])

  // An owner who repairs the backups in a terminal comes back to this page. It asks only after the first answer, because each first one brings its own CSRF cookie.
  const showsBackupWarning = !!session && areaOf(locationState) === 'settings'
  useEffect(() => {
    if (!showsBackupWarning) return
    let controller = new AbortController()
    const refresh = () => {
      // An older answer never replaces a newer one.
      controller.abort()
      controller = new AbortController()
      const { signal } = controller
      request<Session>('/api/session', { signal }).then(({ backupWarning }) => {
        if (!signal.aborted) setSession(known => known && { ...known, backupWarning })
      }, () => undefined)
    }
    refresh()
    window.addEventListener('focus', refresh)
    return () => {
      controller.abort()
      window.removeEventListener('focus', refresh)
    }
  }, [showsBackupWarning])

  useEffect(() => {
    if (session && !invite && isRetiredView(new URLSearchParams(window.location.search).get('view')))
      history.replaceState(null, '', workspaceHref(locationState))
  }, [session, invite, locationState])

  function navigate(next: WorkspaceLocation, replace = false) {
    next = conventionalLocation(next)
    const href = workspaceHref(next)
    if (href !== location.pathname + location.search) {
      if (replace) history.replaceState(null, '', href)
      else {
        history.pushState(null, '', href)
        const inspectingSameRun = isConnectedView(next.view) && next.view === locationState.view &&
          next.organization === locationState.organization && next.observation === locationState.observation
        const inSameEnvironmentOverview = next.view === 'environments' && locationState.view === 'environments' &&
          next.organization === locationState.organization
        const inspectingSameLayer = next.view === 'business-map' && locationState.view === 'business-map'
          && next.mapLayer !== undefined && next.mapLayer === locationState.mapLayer && next.organization === locationState.organization
        if (!inspectingSameRun && !inSameEnvironmentOverview && !inspectingSameLayer) window.scrollTo(0, 0)
      }
    }
    setLocationState(next)
  }

  if (error || !session || invite) return <EntryShell session={session}>
    {error ? <p role="alert" className="notice">{error}</p> : session === undefined ? <p role="status">Loading…</p>
      : session === null ? <section className="panel">
        <h1>{invite ? 'Organization invitation' : 'Developer portal'}</h1>
        <p className="my-3 text-muted">{invite ? 'Sign in with the email address that received the invitation.' : 'Sign in with an invited account to open your organization.'}</p>
        <a href={location.search ? `/auth/login?${new URLSearchParams({ returnQuery: location.search })}` : '/auth/login'}
          className="primary inline-block">Sign in</a>
      </section> : invite && <AcceptInvitation key={invite} token={invite} csrfToken={session.csrfToken} onClose={accepted => {
        clearInvitation()
        setInvite(null)
        if (accepted) setMembershipRevision(value => value + 1)
      }} />}
  </EntryShell>

  const requestedProject = projects.find(item => item.id === locationState.project)
  const organization = organizations.find(item => item.id === (locationState.organization ?? requestedProject?.organizationId)) ?? organizations[0]
  const organizationProjects = projects.filter(item => item.organizationId === organization?.id)
    .sort((left, right) => left.name.localeCompare(right.name))
  const projectContext = locationState.view === 'profile' || isProjectView(locationState.view) || locationState.view === 'blueprint' || locationState.view === 'project-runtime' || locationState.view === 'project-images' || locationState.view === 'hosted-deployment' || locationState.view === 'packages' || locationState.view === 'workshop' || locationState.view === 'releases'
  const unavailableOrganization = locationState.organization && !organizations.some(item => item.id === locationState.organization)
  const project = unavailableOrganization && projectContext ? undefined : requestedProject && requestedProject.organizationId === organization?.id ? requestedProject
    : !locationState.project || !projectContext ? organizationProjects[0] : undefined
  const owner = organization?.role === 'Owner'
  const canManageAccess = canManage(session, organization)
  const view = !organization && canManageAccess ? 'access'
    : (locationState.view === 'access' && !canManageAccess) ||
      (projectContext && !project) ? 'projects' : locationState.view
  const route: WorkspaceLocation = {
    view, organization: organization?.id, project: project?.id, planSection: view === 'profile' ? locationState.planSection : undefined, packageQuery: view === 'profile' ? locationState.packageQuery : undefined,
    configureProject: view === 'projects' ? locationState.configureProject : undefined,
    registryResource: view === 'registries' ? locationState.registryResource : undefined,
    publicationReview: (view === 'builds' || view === 'workshop') && locationState.publicationReview,
    operation: project && project.id === requestedProject?.id ? locationState.operation : undefined,
    ...(isConnectedView(view) && { observation: locationState.observation, service: locationState.service, heartbeat: locationState.heartbeat }),
    preview: isPreviewView(view) ? locationState.preview : undefined,
    environmentList: view === 'environments' ? locationState.environmentList : undefined,
    mapLayer: view === 'business-map' || isConnectedView(view) ? locationState.mapLayer : undefined,
    environment: locationState.environment, business: locationState.business, deployment: view === 'blueprint' ? locationState.deployment : undefined, templates: view === 'marketplace' ? locationState.templates : undefined, template: locationState.template,
    runtimePlacement: view === 'deployments' ? locationState.runtimePlacement : undefined,
    resourceProvider: view === 'resources' ? locationState.resourceProvider : undefined,
    runtimeApplication: view === 'applications' && (session.webServers || locationState.runtimeApplication !== 'server') ? locationState.runtimeApplication : undefined,
    runtimeService: view === 'deployments' ? locationState.runtimeService : undefined,
    registryImage: view === 'deployments' && locationState.registryImage,
    harbor: view === 'project-runtime' || view === 'project-images' || view === 'hosted-deployment' || view === 'deployments' ? locationState.harbor : undefined,
  }

  function projectOperations(content: ReactNode) {
    if (!organization || !route.business?.node) return content
    return <Suspense fallback={<p role="status">Opening selected resource…</p>}>
      <ProjectOperationsContext key={organization.id + session?.subject} organization={organization} route={route} navigate={navigate}>
        {content}
      </ProjectOperationsContext>
    </Suspense>
  }

  function publicationLinks(publication: string, digest: string) {
    return <>
      <WorkspaceLink route={{ ...route, view:'blueprint', operation:publication }} navigate={navigate} className="project-text-link">
        Open Blueprint
      </WorkspaceLink>
      {owner && <WorkspaceLink route={{ ...route, view:'hosted-deployment', operation:undefined, harbor:{publication,digest} }}
        navigate={navigate} className="secondary">Review hosted deployment</WorkspaceLink>}
    </>
  }

  const resourceView = view in resourceSections ? view as ResourceView : undefined
  const resourceLabel = resourceView && sections.find(item => item.view === resourceView)!.label
  return <WorkspaceShell session={session} organization={organization} organizations={organizations}
    project={project} route={route} navigate={navigate}>
    {projectContext && !project && (locationState.project || unavailableOrganization) && <p className="notice" role="status">This service is unavailable.</p>}
    {unavailableOrganization && (isConnectedView(view) || isPreviewView(view) || view === 'registries' || view === 'applications' || view === 'resources' || view === 'deployments' || view === 'marketplace' || view === 'environments' || view === 'business-map' || view === 'system-configuration') ? <EmptyState title="Organization unavailable" icon="organization">Select an organization you can access.</EmptyState>
    : organization && isConnectedView(view) ? <Suspense fallback={<p role="status">Opening connected services…</p>}>
      <ConnectedServices key={organization.id + session.subject} route={route} navigate={navigate} organization={organization}
        recordAction={<RecordConnectedRun organizationId={organization.id} organizationName={organization.name} token={session.csrfToken}
          onRecorded={observation => navigate({ ...route, observation, service: 'orchard', heartbeat: undefined })}/>}/>
    </Suspense> : organization && isPreviewView(view) ? <Suspense fallback={<p role="status">Opening change preview…</p>}>
      <DeploymentChangePreview token={session.csrfToken} key={organization.id + session.subject} organization={organization} route={route} navigate={navigate}/>
    </Suspense> : organization && view === 'system-configuration' ? owner ? <Suspense fallback={<p role="status">Opening configuration…</p>}>
      <SystemManagement key={organization.id + session.subject} organization={organization} token={session.csrfToken} route={route} navigate={navigate}/>
    </Suspense> : <EmptyState title="Owner access required" icon="organization">Open the business map to inspect configured dependencies.</EmptyState>
    : organization && view === 'environments' ? <Suspense fallback={<p role="status">Opening environments…</p>}>
      <EnvironmentOverview token={session.csrfToken} key={organization.id + session.subject} organization={organization} route={route} navigate={navigate}/>
    </Suspense>
    : organization && view === 'business-map' ? <Suspense fallback={<p role="status">Opening business map…</p>}>
      <BusinessMap key={organization.id + session.subject} organization={organization} route={route} navigate={navigate}/>
    </Suspense> : organization && isWebServer(route) ? <Suspense fallback={<p role="status">Opening web server…</p>}>
      <WebServer key={organization.id + session.subject} organization={organization} token={session.csrfToken} navigate={navigate}/>
    </Suspense> : organization && view === 'applications' && isAzure(route.runtimeApplication) ? <Suspense fallback={<p role="status">Opening deployment…</p>}>
      <AzureDeployment key={organization.id + session.subject} organization={organization} token={session.csrfToken} route={route.runtimeApplication} navigate={navigate}/>
    </Suspense> : organization && (view === 'applications' || view === 'resources') ? <Suspense fallback={<p role="status">Opening applications…</p>}>
      <Applications webServers={session.webServers} key={organization.id + session.subject + view} organization={organization} token={session.csrfToken} route={route} navigate={navigate}/>
    </Suspense> : organization && view === 'deployments' ? <Suspense fallback={<p role="status">Opening organization deployments…</p>}>
      <OrganizationBerth key={organization.id + session.subject + (route.runtimePlacement ?? '') + '/' + (route.runtimeService ?? '')} organization={organization} subject={session.subject} token={session.csrfToken} route={route} navigate={navigate}/>
    </Suspense> : organization && view === 'marketplace' ? <Suspense fallback={<p role="status">Opening templates…</p>}>
      <Templates key={organization.id + session.subject} organization={organization} token={session.csrfToken} route={route.templates} navigate={navigate}/></Suspense>
    : project && view === 'blueprint' ? <Suspense fallback={<p role="status">Opening Blueprint…</p>}>
      <PublicationBlueprint key={[project.id,route.operation,route.deployment].join('/')} project={project} route={route} navigate={navigate}/>
    </Suspense> : project && (view === 'project-runtime' || view === 'project-images') ? <Suspense fallback={<p role="status">Opening service delivery…</p>}>
      <ProjectDelivery key={project.id + session.subject} project={project} owner={owner} token={session.csrfToken} subject={session.subject ?? ''}
        route={route} navigate={navigate}/>
    </Suspense> : view === 'access' ? <div className="grid max-w-3xl gap-5">
      <h1>People and access</h1>
      <OrganizationSetup key={organization?.id} session={session} organization={organization}
        onMembershipChanged={() => setMembershipRevision(value => value + 1)} />
    </div> : !organization ? <EmptyState title="Your account has no organization memberships." icon="organization"/>
    : project && view === 'hosted-deployment' ? <Suspense fallback={<p role="status">Opening hosted deployment…</p>}>
      <HostedDeployment key={project.id} project={project} owner={owner} token={session.csrfToken} route={route} navigate={navigate}/>
    </Suspense>
    : project && view === 'releases' ? projectOperations(<ProjectReleases key={project.id} project={project} token={session.csrfToken}
      publicationLinks={publicationLinks} owner={owner} selectedId={route.operation} onSelect={operation => navigate({ ...route, view: 'releases', operation })}
      back={<div className="flex flex-wrap gap-2"><WorkspaceLink route={{view:'deployment-preview',organization:organization.id,project:project.id}} navigate={navigate} className="secondary">Preview monitoring</WorkspaceLink>
        <WorkspaceLink route={{view:'connected-services',organization:organization.id,project:project.id,business:route.business}} navigate={navigate} className="secondary">Connected services</WorkspaceLink>
        <WorkspaceLink route={{ ...route, view: 'candidates', operation: route.operation }} navigate={navigate} className="secondary">Back to candidates</WorkspaceLink></div>} />)
    : project && view === 'profile' && organization.canBuild ? <section className="plan-editor">
      <header className="plan-title"><h1>Build plan</h1><span>Draft in this tab</span></header><ProfileEditor key={[project.id, route.operation].join('/')} project={project} subject={session.subject}
        token={session.csrfToken} planId={route.operation} initialQuery={route.packageQuery} section={route.planSection ?? 'packages'}
        baseImageAction={owner && <WorkspaceLink route={{view:'projects',organization:organization.id,project:project.id,configureProject:project.id}}
          navigate={navigate} className="secondary">Choose a base image</WorkspaceLink>}
        navigate={planSection => navigate({ ...route, planSection, packageQuery: undefined })} reviewed={operation => navigate({ ...route, view: 'project', operation })}/>
    </section>
    : project && (isProjectView(view) || view === 'workshop' || view === 'packages') ? <BuildProject key={project.id} subject={session.subject} project={project} token={session.csrfToken}
      canBuild={organization.canBuild} canPublish={organization.canPublish}
      view={view} operationId={route.operation ?? null}
      publicationReview={route.publicationReview}
      onPublicationReview={(open, operation) => navigate({ ...route, operation, publicationReview:open }, true)}
      onSelect={(kind, operation, replace) => navigate({ ...route, view: view === 'workshop' ? view : viewForOperation(kind), operation, publicationReview:false }, view === 'workshop' || replace)}
      editBuildPlan={plan => <WorkspaceLink route={{ ...route, view: 'profile', operation: plan, planSection: 'packages' }} navigate={navigate} className="secondary">Edit build plan</WorkspaceLink>}
      packageAction={primary => <WorkspaceLink route={{ ...route, view: 'profile', operation: undefined, planSection: 'discover' }} navigate={navigate}
        className={primary ? 'primary' : 'secondary'}>Add packages</WorkspaceLink>}
      packageFeeds={<WorkspaceLink route={{ view: 'feeds', organization: organization.id }} navigate={navigate} className="secondary">Package feeds</WorkspaceLink>}
      publicationLinks={publicationLinks}
      releaseAction={operation => <WorkspaceLink route={{ ...route, view: 'releases', operation }} navigate={navigate}
        className="secondary inline-block">Compare with stable</WorkspaceLink>}
      operationLink={(kind, operation, label) => <WorkspaceLink route={{ ...route, view: viewForOperation(kind), operation }}
        navigate={navigate} className="project-text-link">{label}</WorkspaceLink>}
      projectPicker={<ProjectPicker projects={organizationProjects} project={project}
        choose={id => navigate({ ...route, project: id, operation: undefined, publicationReview:false })} />}
      configureProject={owner ? build => <WorkspaceLink route={{view:'projects',organization:organization.id,
        project:project.id,configureProject:project.id,operation:build}} navigate={navigate}
        className={!build && view === 'project' ? 'primary' : 'secondary'}>
        {build ? 'Configure publication destination' : 'Choose a base image'}
      </WorkspaceLink> : undefined} />
    : view === 'registries' && route.registryResource ? <Suspense fallback={<p role="status">Opening registry…</p>}>
      <RegistryRecord key={organization.id} organization={organization} token={session.csrfToken} route={route} navigate={navigate}/>
    </Suspense>
    : owner && (view === 'projects' || resourceView) ? <OrganizationWorkspace key={organization.id} organization={organization}
      section={resourceView ? resourceSections[resourceView] : 'Projects'} token={session.csrfToken}
      projects={organizationProjects} navigate={navigate} configureProject={route.configureProject} returnBuild={route.operation}
      returnToPlan={Boolean(route.configureProject && locationState.project === route.configureProject)}
      onProjectsChanged={() => setMembershipRevision(value => value + 1)} />
    : resourceView && resourceLabel ? <MemberResources key={organization.id} organization={organization}
      kind={resourceSections[resourceView]} label={resourceLabel} />
    : view === 'packages' ? <><h1>Packages</h1><EmptyState title="No service selected" icon="package">Create a service to upload or import packages.</EmptyState></>
    : <div className="grid gap-5">
      <BuildHeading/>
      <ProjectList projects={organizationProjects} organization={organization.id} navigate={navigate} />
    </div>}
  </WorkspaceShell>
}

function ProjectPicker({ projects, project, choose }: { projects: Project[]; project: Project; choose: (id: string) => void }) {
  if (projects.length < 2) return null
  return <label className="grid max-w-sm gap-1">Service<select value={project.id} onChange={event => choose(event.target.value)}>
    {projects.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
  </select></label>
}

createRoot(document.getElementById('root')!).render(<App />)
