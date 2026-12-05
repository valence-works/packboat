import { useCallback, useEffect, useState } from 'react'
import { request, type Organization } from '../api'
import { EmptyState, EntityIcon, Inspector } from '../design/Primitives'
import { RegistryProvisioning } from '../workspace/RegistryProvisioning'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import '../harbor/district/district.css'
import type { WorkspaceLocation } from '../workspace/navigation'

type Facility = { id: string; name: string; address: string; managed: boolean; consumers: { id: string; name: string; repository: string }[] }

export function useRegistryFacilities(organization: Organization) {
  const workspace = '/api/orgs/' + organization.id + '/workspace'
  const [read, setRead] = useState<{ workspace: string; facilities?: Facility[]; error?: string }>()
  const [revision, setRevision] = useState(0)
  const reload = useCallback(() => setRevision(value => value + 1), [])
  useEffect(() => {
    const controller = new AbortController()
    request<Facility[]>(workspace + '/registry-facilities', { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setRead({ workspace, facilities: value })
    }).catch(reason => {
      if (!controller.signal.aborted) setRead({ workspace, error: reason instanceof Error ? reason.message : 'Registry facilities are unavailable.' })
    })
    return () => controller.abort()
  }, [workspace, revision])
  return { workspace, reload, facilities: read?.workspace === workspace ? read.facilities : undefined,
    error: read?.workspace === workspace ? read.error : undefined }
}

export function RegistryFacilities({ organization, token, selected, route, navigate, inventory }: {
  organization: Organization; token: string; selected: string; route: WorkspaceLocation
  navigate: (next: WorkspaceLocation) => void; inventory: ReturnType<typeof useRegistryFacilities>
}) {
  const { workspace, facilities, error, reload } = inventory
  const owner = organization.role === 'Owner'
  const facility = facilities?.find(item => item.id === selected)
  function destination(registry?: string): WorkspaceLocation {
    return { view:'registries',organization:route.organization,project:route.project,registryResource:registry }
  }
  return <Inspector title={facility?.name ?? (selected === 'new' ? 'Registry creation draft' : 'Registry records')} eyebrow="Container registries" className="harbor-inspector">
    {error ? <div role="alert" className="notice">{error} <button type="button" className="secondary" onClick={reload}>Retry</button></div>
      : !facilities ? <p role="status">Reading registries…</p>
      : selected === 'new' && owner ? <RegistryProvisioning workspaceUrl={workspace} token={token} onRegistryCreated={reload} showUnavailable/>
      : facility ? <>
        <dl className="harbor-facts"><dt>Registry host</dt><dd><code>{facility.address}</code></dd>
          <dt>Origin</dt><dd>{facility.managed ? 'Provider-provisioned registry' : 'Registered connection'}</dd>
          <dt>Configured projects</dt><dd>{facility.consumers.length ? <ul>{facility.consumers.map(project =>
            <li key={project.id}><WorkspaceLink route={{view:'project',organization:organization.id,project:project.id}}
              navigate={navigate} className="project-text-link">{project.name}</WorkspaceLink> <code>{project.repository}</code></li>)}</ul> : 'No project is assigned.'}</dd>
        </dl>
        {owner && facility.managed && <RegistryProvisioning key={facility.id} workspaceUrl={workspace} token={token} onRegistryCreated={reload} facilityId={facility.id}/>}
      </> : selected === 'list' ? <>
        {facilities.length ? <ul className="entity-list">{facilities.map(item =>
          <li key={item.id}><WorkspaceLink className="entity-list-row" route={destination(item.id)} navigate={navigate}>
            <EntityIcon kind="registry" size={40}/><div><strong>{item.name}</strong><code>{item.address}</code></div></WorkspaceLink></li>)}</ul>
          : <EmptyState title="No visible registry records" icon="registry"/>}
        {owner && <div className="harbor-actions"><WorkspaceLink route={destination('new')} navigate={navigate} className="harbor-primary-action">Registry creation draft</WorkspaceLink></div>}
      </> : <EmptyState title="Registry unavailable" icon="registry">Choose a registry you can access in this organization.</EmptyState>}
    <div className="harbor-actions"><WorkspaceLink route={{view:'registries',organization:organization.id}}
      navigate={navigate}>Container registry workspace</WorkspaceLink>
      {selected !== 'list' && <WorkspaceLink route={destination('list')} navigate={navigate}>All registry records</WorkspaceLink>}
      <WorkspaceLink route={{view:route.project ? 'project-images' : 'registries',organization:route.organization,project:route.project}} navigate={navigate}>{route.project ? 'Published images' : 'Container registries'}</WorkspaceLink></div>
  </Inspector>
}

export function RegistryRecord({ organization, token, route, navigate }: {
  organization: Organization; token: string; route: WorkspaceLocation; navigate: (next: WorkspaceLocation) => void
}) {
  const inventory = useRegistryFacilities(organization)
  return <section aria-label="Container registries" className="grid gap-3">
    <h1>Container registries</h1>
    <RegistryFacilities organization={organization} token={token} route={route} navigate={navigate}
      inventory={inventory} selected={route.registryResource ?? 'list'}/>
  </section>
}
