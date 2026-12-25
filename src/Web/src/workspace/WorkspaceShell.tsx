import { leaving } from './leaving'
import { useEffect, type MouseEvent, type ReactNode } from 'react'
import { Brand, EntityIcon } from '../design/Primitives'
import type { EntityArtKey } from '../design/art/art'
import { AppearanceControl } from '../AppearanceControl'
import type { Organization, Project, Session } from '../api'
import { areaOf, areas, isConnectedView, isProjectView, isWebServer, projectViews, sections, workspaceHref, type Area, type WorkspaceLocation, type WorkspaceView } from './navigation'

export function AccountControls({ session }: { session?: Session | null }) {
  const name = session?.name || 'Account'
  const initials = name.trim().split(/\s+/).slice(0, 2).map(part => part[0]).join('').toUpperCase()
  return <div className="pb-account">
    <AppearanceControl />
    {session && <form method="post" action="/auth/logout">
      <span className="pb-initials" aria-hidden="true">{initials}</span><span className="pb-account-name">{name}</span>
      <input type="hidden" name="__RequestVerificationToken" value={session.csrfToken} />
      <button title="Sign out" aria-label="Sign out" className="pb-icon-action"><svg aria-hidden="true" viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" strokeWidth="1.7"><path d="M10 4H5v16h5m5-13 5 5-5 5m5-5H9"/></svg></button>
    </form>}
  </div>
}

export function WorkspaceLink({ route, navigate, children, current, className }: {
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; children: ReactNode;
  current?: boolean; className?: string
}) {
  function follow(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    navigate(route)
  }
  return <a href={workspaceHref(route)} onClick={follow} className={className} aria-current={current ? 'page' : undefined}>{children}</a>
}

const settingIcons = { feeds: 'feed', 'base-images': 'baseImage', registries: 'registry', access: 'organization' } as const
const projectNavigation = [projectViews[0], { view: 'packages', label: 'Packages' }, ...projectViews.slice(1),
  { view: 'workshop', label: 'Build and publish' }, { view: 'releases', label: 'Releases' }] as const
const sceneLabels: Partial<Record<WorkspaceView, string>> = { 'deployment-preview': 'Monitoring change', profile: 'Build plan', 'project-images': 'Published images',
  'project-runtime': 'Local runtime', 'system-configuration': 'Environments and services', blueprint: 'Blueprint', 'hosted-deployment': 'Hosted deployment' }

export function WorkspaceShell({ session, organization, organizations, project, route, navigate, children }: {
  session: Session; organization?: Organization; organizations: Organization[]; project?: Project;
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; children: ReactNode
}) {
  const area = areaOf(route)
  const inProject = !!project && (route.view === 'profile' || route.view === 'packages' || isProjectView(route.view) || route.view === 'workshop' || route.view === 'releases')
  const inProjectContext = inProject || route.view === 'project-runtime' || route.view === 'project-images' || route.view === 'hosted-deployment' || route.view === 'blueprint'
  const label = isWebServer(route) ? 'Web server' : (isConnectedView(route.view) ? 'Connected services' : sceneLabels[route.view])
    ?? projectNavigation.find(item => item.view === route.view)?.label ?? sections.find(item => item.view === route.view)?.label ?? 'Build'
  const pageTitle = [label, inProjectContext && project?.name, 'Packboat'].filter(Boolean).join(' · ')
  useEffect(() => {
    document.title = pageTitle
    return () => { document.title = 'Packboat' }
  }, [pageTitle])
  const canManageAccess = session.canProvisionOrganizations || organization?.role === 'Owner'
  const pages: { label: string; route: WorkspaceLocation; current: boolean; icon?: EntityArtKey }[] = sections
    .filter(item => item.area === area && item.view !== 'packages' && (item.view === 'access' ? canManageAccess : organization))
    .map(item => ({ label: item.label, route: navigateTo(item.view), current: item.view === route.view && !isWebServer(route),
      icon: item.area === 'settings' ? settingIcons[item.view] : undefined }))
  if (area === 'environments' && organization && session.webServers) pages.splice(2, 0, { label: 'Web server', current: isWebServer(route),
    route: { view: 'applications', organization: organization.id, runtimeApplication: 'server' } })
  const listed = pages.some(item => item.current)

  function openArea(next: Area): WorkspaceLocation {
    // Keep the recorded run when moving to its map.
    if (next === 'environments' && isConnectedView(route.view) && area !== 'environments') return navigateTo('business-connected-services')
    return navigateTo(next === 'settings' && !organization ? 'access' : sections.find(item => item.area === next)!.view)
  }
  function navigateTo(view: WorkspaceView): WorkspaceLocation {
    if (isConnectedView(view)) return { ...route, view }
    if ((view === 'environments' || view === 'business-map') && view === route.view) return route
    if (view === 'projects' || view === 'applications' || view === 'resources' || view === 'deployments') return { view, organization: route.organization }
    return { view, organization: route.organization, project: project?.id, business: route.business }
  }

  function followSection(next: WorkspaceLocation) {
    if (leaving.ask) return leaving.ask(next)
    if (next.view !== route.view || areaOf(next) !== area || next.organization !== route.organization) {
      document.getElementById('workspace-main')?.focus({ preventScroll: true })
    }
    navigate(next)
  }

  return <div className="pb-shell" data-view={route.view}>
    <a className="pb-skip" href="#workspace-main">Skip to content</a>
    <header className="pb-masthead">
      <WorkspaceLink route={navigateTo(organization ? 'applications' : 'access')} navigate={followSection} className="pb-brand-link"><Brand/></WorkspaceLink>
      {organization && <nav aria-label="Packboat" className="pb-primary-nav">
        {areas.map(item => <WorkspaceLink key={item.id} route={openArea(item.id)} current={item.id === area} navigate={followSection}>{item.label}</WorkspaceLink>)}
      </nav>}
      <div className="pb-session">
        {organizations.length > 1 ? <select aria-label="Workspace organization" value={organization?.id ?? ''} onChange={event => followSection({ view:'applications', organization:event.target.value })}>
          {organizations.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select> : organization && <span className="pb-org-name">{organization.name}</span>}
        <AccountControls session={session}/>
      </div>
    </header>
    <div className="pb-layout" data-area={area}>
      {pages.length > 1 && <nav className="pb-pages" aria-label="Workspace">
        {pages.map(item => <WorkspaceLink key={item.label} route={item.route} navigate={followSection} current={item.current}>
          {item.icon && <EntityIcon kind={item.icon} size={28}/>}{item.label}</WorkspaceLink>)}
      </nav>}
      <main className="pb-main" id="workspace-main" tabIndex={-1}>
        {!listed && organization && <div className="pb-crumb" aria-label="Current location">
          <WorkspaceLink route={openArea(area)} navigate={followSection}>{areas.find(item => item.id === area)!.label}</WorkspaceLink>
          {inProjectContext && project && <><i>/</i><span>{project.name}</span></>}
          <i>/</i><strong>{label}</strong>
        </div>}
        {inProject && <nav aria-label="Service pages" className="pb-project-tabs">
          {projectNavigation.map(item => <WorkspaceLink key={item.view} navigate={navigate} current={item.view === route.view || (item.view === 'project' && route.view === 'profile')}
            route={item.view === 'project' && route.view === 'profile' ? { ...route, planSection: 'packages', packageQuery: undefined } : { ...navigateTo(item.view), operation: item.view === route.view ? route.operation : undefined }}>{item.label}</WorkspaceLink>)}
        </nav>}
        {area === 'settings' && session.backupWarning && <p className="notice" role="status">{session.backupWarning}</p>}
        {children}
      </main>
    </div>
  </div>
}

export function EntryShell({ session, children }: { session?: Session | null; children: ReactNode }) {
  return <div className="pb-entry">
    <header className="pb-masthead"><Brand/><div className="pb-session"><AccountControls session={session}/></div></header>
    <main className="pb-entry-content"><div className="pb-entry-illustration" aria-hidden="true"><EntityIcon kind="deployment" size={210}/></div>{children}</main>
  </div>
}
