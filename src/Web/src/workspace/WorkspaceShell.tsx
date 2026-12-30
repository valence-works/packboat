import { leaving } from './leaving'
import { useLocalDocker } from './localDocker'
import { useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react'
import { Brand, EntityIcon } from '../design/Primitives'
import { Icon } from '../design/Icon'
import { AppearanceControl } from '../AppearanceControl'
import { canManage, type Organization, type Project, type Session } from '../api'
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

export function WorkspaceLink({ route, navigate, children, current, className, title }: {
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void; children: ReactNode;
  current?: boolean; className?: string; title?: string
}) {
  function follow(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    navigate(route)
  }
  return <a href={workspaceHref(route)} onClick={follow} className={className} title={title} aria-current={current ? 'page' : undefined}>{children}</a>
}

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
  const canManageAccess = canManage(session, organization)
  // Deployments are the containers on this machine. What runs elsewhere is listed with its application.
  const localDocker = useLocalDocker()
  const [open, setOpen] = useState(false)
  const menu = useRef<HTMLButtonElement>(null)
  const [rail, setRail] = useState(() => {
    try { return localStorage.getItem('packboat-menu') === 'rail' }
    catch { return false }
  })
  function toggleRail() {
    setRail(!rail)
    try { localStorage.setItem('packboat-menu', rail ? 'full' : 'rail') } catch { /* The choice still applies until the page reloads. */ }
  }
  // Escape hides the pages beside an icon until the pointer or the focus moves on.
  const [dismissed, setDismissed] = useState(false)
  useEffect(() => {
    if (!rail) return
    function dismiss(event: KeyboardEvent) {
      if (event.key !== 'Escape') return
      focusArea()
      setDismissed(true)
    }
    document.addEventListener('keydown', dismiss)
    return () => document.removeEventListener('keydown', dismiss)
  }, [rail])
  // The first page of an area is the area itself, so only the others are listed below it. Settings has no page of its own.
  function pagesOf(id: Area) {
    const pages: { label: string; route: WorkspaceLocation; current: boolean }[] = sections
      .filter(item => item.area === id && item.view !== 'packages' && (id === 'settings' || item !== sections.find(first => first.area === id))
        && (item.view === 'access' ? canManageAccess : organization) && (item.view !== 'deployments' || localDocker))
      .map(item => ({ label: item.label, route: navigateTo(item.view), current: item.view === route.view && !isWebServer(route) }))
    if (id === 'environments' && organization && session.webServers) pages.splice(1, 0, { label: 'Web server', current: isWebServer(route),
      route: { view: 'applications', organization: organization.id, runtimeApplication: 'server' } })
    return pages
  }
  const listed = sections.some(item => item.view === route.view && item.view !== 'packages')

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
    if (open) {
      // The link that was used disappears with the menu, so focus something that stays.
      menu.current?.focus()
      setOpen(false)
    }
    if (rail) focusArea()
    if (leaving.ask) return leaving.ask(next)
    if (open || rail || next.view !== route.view || areaOf(next) !== area || next.organization !== route.organization) {
      document.getElementById('workspace-main')?.focus({ preventScroll: true })
    }
    navigate(next)
  }

  return <div className="pb-shell" data-rail={rail || undefined}>
    <a className="pb-skip" href="#workspace-main">Skip to content</a>
    <header className="pb-side" data-open={open || undefined} onKeyDown={event => { if (event.key === 'Escape' && open) { menu.current?.focus(); setOpen(false) } }}>
      <div className="pb-side-top">
        <WorkspaceLink route={navigateTo(organization ? 'applications' : 'access')} navigate={followSection} className="pb-brand-link"><Brand/></WorkspaceLink>
        <button type="button" className="pb-tool pb-rail-toggle" aria-label={rail ? 'Show the full menu' : 'Make the menu small'} title={rail ? 'Show the full menu' : 'Make the menu small'}
          onClick={toggleRail}><Icon name="collapse"/></button>
        <button ref={menu} type="button" className="pb-tool pb-menu-toggle" aria-label="Menu" aria-expanded={open} onClick={() => setOpen(!open)}><Icon name={open ? 'close' : 'menu'} size={21}/></button>
      </div>
      <div className="pb-side-body">
        {organizations.length > 1 ? <select aria-label="Workspace organization" value={organization?.id ?? ''} onChange={event => followSection({ view:'applications', organization:event.target.value })}>
          {organizations.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select> : organization && <span className="pb-org-name">{organization.name}</span>}
        {(organization || canManageAccess) && <nav aria-label="Packboat" className="pb-tree" data-dismissed={dismissed || undefined} onFocus={() => setDismissed(false)}>
          {areas.filter(item => organization || item.id === 'settings' && canManageAccess).map(item => {
            const pages = pagesOf(item.id)
            const home = item.id !== 'settings' && route.view === sections.find(section => section.area === item.id)!.view && !isWebServer(route)
            return <div key={item.id} className="pb-tree-area" data-area={item.id} data-active={item.id === area || undefined} onPointerEnter={() => setDismissed(false)}>
              <WorkspaceLink route={openArea(item.id)} current={home} title={rail ? item.label : undefined} navigate={followSection}><Icon name={item.id} size={19}/><span>{item.label}</span></WorkspaceLink>
              {(pages.length > 0 && (item.id !== 'settings' || area === 'settings') || item.id === 'build' && inProject) && <div className="pb-tree-pages">
                {item.id === 'build' && inProject && <nav aria-label="Service pages">
                  <strong>{project.name}</strong>
                  {projectNavigation.map(page => <WorkspaceLink key={page.view} navigate={followSection} current={page.view === route.view || (page.view === 'project' && route.view === 'profile')}
                    route={page.view === 'project' && route.view === 'profile' ? { ...route, planSection: 'packages', packageQuery: undefined } : { ...navigateTo(page.view), operation: page.view === route.view ? route.operation : undefined }}>{page.label}</WorkspaceLink>)}
                </nav>}
                {pages.map(page => <WorkspaceLink key={page.label} route={page.route} navigate={followSection} current={page.current}>{page.label}</WorkspaceLink>)}
              </div>}
            </div>
          })}
        </nav>}
        <AccountControls session={session}/>
      </div>
    </header>
    <div className="pb-layout" data-area={area}>
      <main className="pb-main" id="workspace-main" tabIndex={-1}>
        {!listed && organization && <div className="pb-crumb" aria-label="Current location">
          <WorkspaceLink route={openArea(area)} navigate={followSection}>{areas.find(item => item.id === area)!.label}</WorkspaceLink>
          {inProjectContext && project && <><i>/</i><span>{project.name}</span></>}
          <i>/</i><strong>{label}</strong>
        </div>}
        {area === 'settings' && session.backupWarning && <p className="notice" role="status">{session.backupWarning}</p>}
        {children}
      </main>
    </div>
  </div>
}

/** In the small menu the pages beside an icon can disappear while one of them has the focus. The icon always stays. */
function focusArea() {
  document.activeElement?.closest('.pb-tree-pages')?.closest('.pb-tree-area')?.querySelector('a')?.focus()
}

export function EntryShell({ session, children }: { session?: Session | null; children: ReactNode }) {
  return <div className="pb-entry">
    <header className="pb-masthead"><Brand/><div className="pb-session"><AccountControls session={session}/></div></header>
    <main className="pb-entry-content"><div className="pb-entry-illustration" aria-hidden="true"><EntityIcon kind="deployment" size={210}/></div>{children}</main>
  </div>
}
