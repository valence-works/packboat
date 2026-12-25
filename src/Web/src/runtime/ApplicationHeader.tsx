import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { deployRoute, operateRoute, versionRoute, type VersionRef } from './definitions'

// Every page of an application keeps its name and the same three views. Design and Deploy share one draft.
export function ApplicationHeader({name,version,view,canManage,children,location,navigate,leave,editable}:{
  name:string;version?:VersionRef;view:'design'|'deploy'|'operate';canManage:boolean;children?:React.ReactNode
  location:(id?:string)=>WorkspaceLocation;navigate:(next:WorkspaceLocation)=>void
  leave:(next:WorkspaceLocation)=>void; editable:boolean
}) {
  return <header className="pa-row pc-heading">
    <div>
      <WorkspaceLink route={location()} navigate={leave} className="pc-text">← Applications</WorkspaceLink>
      <h1>{name}</h1>
    </div>
    {version && canManage && <nav className="pa-views" aria-label="Application views">
      <WorkspaceLink route={location(versionRoute(version))} navigate={navigate} current={view==='design'}>Design</WorkspaceLink>
      <WorkspaceLink route={location(deployRoute(version))} navigate={editable ? navigate : leave} current={view==='deploy'}>Deploy</WorkspaceLink>
      <WorkspaceLink route={location(operateRoute(version.id))} navigate={leave} current={view==='operate'}>Operate</WorkspaceLink>
    </nav>}
    {children}
  </header>
}
