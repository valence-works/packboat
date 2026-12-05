import type { Project } from '../api'
import { useHostedDeployments } from '../builds/hostedDeployments'
import { HostedBerthInspector } from '../harbor/HostedBerthInspector'
import type { WorkspaceLocation } from '../workspace/navigation'
import '../harbor/district/district.css'
import './runtime.css'

export default function HostedDeployment({ project, owner, token, route, navigate }: {
  project: Project; owner: boolean; token: string; route: WorkspaceLocation
  navigate: (next: WorkspaceLocation) => void
}) {
  const root = `/api/orgs/${project.organizationId}/projects/${project.id}`
  const hosted = useHostedDeployments(root, owner, true, route.operation)
  return <HostedBerthInspector root={root} token={token} owner={owner} hosted={hosted} route={route} navigate={navigate}/>
}
