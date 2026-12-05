import { EntityIcon } from '../design/Primitives'
import { WorkspaceLink } from './WorkspaceShell'
import type { WorkspaceLocation } from './navigation'

const templates = [
  { title: 'Orchard Core CMS', category: 'Content management', icon: 'project', template: 'orchard-core', action: 'Inspect template',
    description: 'Run a site with a local SQLite database and a retained data volume.' },
  { title: 'Elsa Essentials Development', category: 'Workflow engine', icon: 'blueprint', template: 'elsa-essentials-development', action: 'Inspect Essentials template',
    description: 'Run the stock Essentials host with local workflow storage on ARM64 Docker.' },
] as const

export default function ApplicationCatalog({ route, navigate }: {
  route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const { organization, project } = route
  return <section className="grid min-w-0 gap-4" aria-label="Applications">
    <header className="grid gap-1">
      <h1>Applications</h1>
      <p className="text-sm text-muted">Review an application template or choose an existing registry image.</p>
    </header>
    <ul className="grid gap-3 md:grid-cols-2" aria-label="Application templates">
      {templates.map(item => <li key={item.template} className="pb-panel grid min-w-0 content-start justify-items-start gap-2">
        <h2 className="pb-entity-heading"><EntityIcon kind={item.icon} size={36}/>{item.title}</h2>
        <p className="text-sm text-muted">{item.category}</p>
        <p>{item.description}</p>
        <WorkspaceLink route={{view:'deployments', organization, template:item.template}} className="secondary" navigate={navigate}>{item.action}</WorkspaceLink>
      </li>)}
      <li className="pb-panel grid min-w-0 content-start justify-items-start gap-2">
        <h2 className="pb-entity-heading"><EntityIcon kind="registry" size={36}/>Registry image</h2>
        <p>Select a compatible image from an authorized registry and review its exact digest.</p>
        <WorkspaceLink route={{view:'deployments', organization, registryImage:true}} className="secondary" navigate={navigate}>Review a registry image</WorkspaceLink>
      </li>
      <li className="pb-panel grid min-w-0 content-start justify-items-start gap-2">
        <h2 className="pb-entity-heading"><EntityIcon kind="package" size={36}/>Project packages</h2>
        <p>Find or upload packages for an image project.</p>
        <WorkspaceLink route={{view:'packages', organization, project}} className="secondary" navigate={navigate}>Package library</WorkspaceLink>
      </li>
    </ul>
  </section>
}
