import { useEffect, useState, type MouseEvent, type ReactNode } from 'react'
import { Brand, EntityIcon } from '../design/Primitives'
import { AppearanceControl } from '../AppearanceControl'
import type { Organization, Project, Session } from '../api'
import { isConnectedView, isProjectView, projectViews, sections, workspaceHref, type WorkspaceLocation, type WorkspaceView } from './navigation'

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

const sectionIcons = { projects: 'project', 'base-images': 'baseImage', packages: 'package', feeds: 'feed', registries: 'registry', applications: 'blueprint', resources: 'database', deployments: 'deployment', environments: 'environment', access: 'organization' } as const
const projectNavigation = [...projectViews, { view: 'workshop', label: 'Build and publish' }, { view: 'releases', label: 'Releases' }] as const

export function WorkspaceShell({ session, organization, organizations, project, route, navigate, children }: {
  session: Session; organization?: Organization; organizations: Organization[]; project?: Project;
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; children: ReactNode
}) {
  const [menuOpen,setMenuOpen] = useState(false)
  const inProject = route.view === 'profile' || isProjectView(route.view) || route.view === 'workshop' || route.view === 'releases'
  const activeSection = inProject ? 'projects' : route.view === 'deployment-preview' ? 'deployments' : route.view
  const sceneLabels: Partial<Record<WorkspaceView, string>> = { 'deployment-preview': 'Monitoring change', 'harbor-change-preview': 'Harbor construction preview', profile: 'Build plan', 'project-images':'Published images', 'project-runtime':'Local runtime', 'business-map': 'Business map', 'system-configuration': 'Environments and services', blueprint: 'Blueprint', marketplace: 'Application templates', 'hosted-deployment': 'Hosted deployment', access: 'Organization access' }
  const label = (isConnectedView(route.view) ? 'Connected services' : sceneLabels[route.view])
    ?? projectNavigation.find(item => item.view === route.view)?.label ?? sections.find(item => item.view === route.view)?.label ?? 'Projects'
  const inProjectContext = inProject || route.view === 'project-runtime' || route.view === 'project-images' || route.view === 'hosted-deployment' || route.view === 'blueprint'
  const pageTitle = [label, inProjectContext && project?.name, 'Packboat'].filter(Boolean).join(' · ')
  useEffect(() => {
    document.title = pageTitle
    return () => { document.title = 'Packboat' }
  }, [pageTitle])
  const canManageAccess = session.canProvisionOrganizations || organization?.role === 'Owner'
  const inspectingRun = isConnectedView(route.view)
  const inspectingResource = route.business?.node && ['business-map', 'releases'].includes(route.view)
  const topLinks: {label: string; view: WorkspaceView; current: boolean}[] = [
    {label:'Workbench',view:inspectingRun ? 'connected-services' : project ? inspectingResource ? 'releases' : 'project' : 'applications',current:inProject || route.view==='connected-services' || route.view==='deployment-preview' || route.view==='system-configuration' || sections.some(item => item.view === route.view)},
    {label:'Business map',view:inspectingRun ? 'business-connected-services' : 'business-map',current:route.view==='business-map' || route.view==='business-connected-services'},
    {label:'Marketplace',view:'marketplace',current:route.view==='marketplace'},
  ]
  function navigateTo(view: WorkspaceView): WorkspaceLocation {
    if (isConnectedView(view)) return { ...route, view }
    if ((view === 'environments' || view === 'business-map') && view === route.view) return route
    if (view === 'projects' || view === 'applications' || view === 'resources' || view === 'deployments') return { view, organization: route.organization }
    return { view, organization: route.organization, project: project?.id, business: route.business }
  }

  function followSection(next: WorkspaceLocation) {
    setMenuOpen(false)
    if (next.view !== route.view || next.organization !== route.organization) {
      document.getElementById('workspace-main')?.focus({ preventScroll: true })
    }
    navigate(next)
  }

  return <div className="pb-shell" data-view={route.view}>
    <a className="pb-skip" href="#workspace-main">Skip to content</a>
    <header className="pb-masthead">
      <WorkspaceLink route={navigateTo(organization ? 'applications' : 'access')} navigate={followSection} className="pb-brand-link"><Brand/></WorkspaceLink>
      {organization && <nav aria-label="Packboat" className="pb-primary-nav">
        {topLinks.map(item => <WorkspaceLink key={item.label} route={navigateTo(item.view)} current={item.current} navigate={followSection}>{item.label}</WorkspaceLink>)}
      </nav>}
      <div className="pb-session">
        {organizations.length > 1 ? <select aria-label="Workspace organization" value={organization?.id ?? ''} onChange={event => followSection({ view:'applications', organization:event.target.value })}>
          {organizations.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select> : organization && <span className="pb-org-name">{organization.name}</span>}
        <AccountControls session={session}/>
      </div>
    </header>
    <div className="pb-layout">
      <nav className="pb-rail" aria-label="Workspace">
        <button className="pb-menu-toggle" aria-expanded={menuOpen}
          onClick={()=>setMenuOpen(open=>!open)}><span aria-hidden="true">{menuOpen?'×':'☰'}</span> Workspace menu</button>
        {organization && sections.map(item => <WorkspaceLink key={item.view} className="pb-rail-link" route={navigateTo(item.view)}
          navigate={followSection} current={activeSection === item.view}><EntityIcon kind={sectionIcons[item.view]} size={28}/><span>{item.label}</span></WorkspaceLink>)}
        {canManageAccess && <WorkspaceLink className="pb-rail-link" route={navigateTo('access')} navigate={followSection}
          current={activeSection === 'access'}><EntityIcon kind="organization" size={28}/><span>Organization access</span></WorkspaceLink>}
      </nav>
      <main className="pb-main" id="workspace-main" tabIndex={-1}>
        <div className="pb-crumb" aria-label="Current location">
          <span>Workspaces</span>{organization && <><i>/</i><WorkspaceLink route={navigateTo('projects')} navigate={followSection}>{organization.name}</WorkspaceLink></>}
          {inProjectContext && project && <><i>/</i><span>{project.name}</span></>}
          <i>/</i><strong>{label}</strong>
        </div>
        {inProject && project && <nav aria-label="Project workspace" className="pb-project-tabs">
          {projectNavigation.map(item => <WorkspaceLink key={item.view} navigate={navigate} current={item.view === route.view || (item.view === 'project' && route.view === 'profile')}
            route={item.view === 'project' && route.view === 'profile' ? { ...route, planSection: 'packages', packageQuery: undefined } : { ...navigateTo(item.view), operation: item.view === route.view ? route.operation : undefined }}>{item.label}</WorkspaceLink>)}
        </nav>}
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
