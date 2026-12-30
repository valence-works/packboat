import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { operateRoute, valuesRoute, versionRoute, type VersionRef } from './definitions'

// Every page of an application keeps its name and the same views. Deploying is something you do in the design, not a place of its own.
export function ApplicationHeader({name,version,view,canManage,children,location,navigate,leave}:{
  name:string;version?:VersionRef;view:'design'|'operate'|'values';canManage:boolean;children?:React.ReactNode
  location:(id?:string)=>WorkspaceLocation;navigate:(next:WorkspaceLocation)=>void
  leave:(next:WorkspaceLocation)=>void
}) {
  return <header className="pa-row pc-heading">
    <div>
      <WorkspaceLink route={location()} navigate={leave} className="pc-text">← Applications</WorkspaceLink>
      <h1>{name}</h1>
    </div>
    {version && canManage && <nav className="pa-actions" aria-label="Application views"><div className="pa-views">
      <WorkspaceLink route={location(versionRoute(version))} navigate={view==='values' ? leave : navigate} current={view==='design'}>Design</WorkspaceLink>
      <WorkspaceLink route={location(operateRoute(version.id))} navigate={leave} current={view==='operate'}>Operate</WorkspaceLink>
    </div>
      <WorkspaceLink route={location(valuesRoute(version.id))} navigate={view==='values' ? navigate : leave} current={view==='values'} className="pc-text">Environment values</WorkspaceLink>
      {view==='design' && <WorkspaceLink route={{view:'marketplace',organization:location().organization,templates:{task:'save',version:version.id+'-'+version.version}}} navigate={leave} className="pc-text">Save as template</WorkspaceLink>}
    </nav>}
    {children}
  </header>
}
