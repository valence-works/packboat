import type { Project } from '../api'
import { ProgressBadge } from '../builds/LiveWork'
import { EmptyState, EntityIcon } from '../design/Primitives'
import '../design/catalog.css'
import type { WorkspaceLocation } from './navigation'
import { WorkspaceLink } from './WorkspaceShell'

export const configureButton = (project: string) => `configure-${project}`

export function BuildHeading() {
  return <div className="grid gap-1"><h1>Build</h1>
    <p className="text-sm text-muted">Services you make from NuGet packages. Applications run them.</p></div>
}

export function ProjectList<T extends Pick<Project, 'id' | 'name' | 'latestBuild'>>({
  projects, organization, navigate, onConfigure,
}: {
  projects: T[]; organization: string; navigate: (next: WorkspaceLocation) => void; onConfigure?: (project: T) => void
}) {
  if (!projects.length) return <EmptyState title="No services yet." icon="project" />

  return <ul className="project-list entity-list" aria-label="Services you build">
    {projects.map(project => <li key={project.id} className="pb-open">
      <WorkspaceLink route={{ view: 'project', organization, project: project.id }} navigate={navigate} className="project-list-name pb-open-link">
        <span className="entity-list-art"><EntityIcon kind="project" size={44} /></span>
        <strong className="wrap-anywhere">{project.name}</strong>
      </WorkspaceLink>
      <div className="project-list-actions">
        {project.latestBuild ? <WorkspaceLink route={{ view: 'builds', organization, project: project.id, operation: project.latestBuild.id }}
          navigate={navigate} className="project-build-link">
          Latest build <span className="sr-only">for {project.name}</span><ProgressBadge {...project.latestBuild} />
        </WorkspaceLink> : <span className="text-sm text-muted">No builds yet</span>}
        {onConfigure && <button id={configureButton(project.id)} className="secondary" type="button" onClick={() => onConfigure(project)}
          aria-label={`Configure ${project.name}`}>Configure</button>}
      </div>
    </li>)}
  </ul>
}
