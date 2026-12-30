import { EmptyState, EntityIcon, Panel } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import { azurePlace, azureStatus, type Application, type AzurePlaces } from './azurePlaces'
import { operateRoute } from './definitions'

/** The PostgreSQL server of every environment in Azure, and which application uses which database there. */
// `alone` says that no databases on this machine are listed above.
export function AzureDatabases({azure,alone,organization,navigate,refresh}:{
  azure:AzurePlaces; alone:boolean; organization:string; navigate:(next:WorkspaceLocation)=>void; refresh:()=>void
}) {
  const places = [
    ...azure.places.map(place=>({...place,reachable:true})),
    ...azure.unreachable.map(place=>({...place,reachable:false,databases:undefined,canAddDatabases:false}))
  ]
  const environments = <WorkspaceLink className="pc-text" navigate={navigate} route={{view:'environments',organization}}>Environments</WorkspaceLink>
  if (azure.loading) return <p role="status">Checking Azure…</p>
  return <>
    {azure.failed && <p className="notice" role="status">Azure could not be checked. Databases there may be missing. <button className="pc-text" onClick={refresh}>Retry</button></p>}
    {alone && !places.length && !azure.failed && <NoDatabases organization={organization} navigate={navigate}/>}
    {places.map(({id,name,databases:server,canAddDatabases,reachable})=>{
      const place = azurePlace({environment:name})
      const used = azure.applications.filter(row=>row.environmentId===id)
        .flatMap(row=>(row.current?.services ?? []).flatMap(({name,database})=>database ? [{row,service:name,database}] : []))
      return <Panel key={id}><section className="pc-fields" aria-label={'Databases in '+place}>
        <div className="pa-actions"><EntityIcon kind="database" size={48}/>
          <div><h2>{place}</h2><small>{!reachable ? 'Packboat has no access now' : server ? 'PostgreSQL server' : 'No PostgreSQL server'}</small></div></div>
        {!reachable && <p>The connection to Azure was changed or removed. What Packboat created in this environment is still there.</p>}
        {server && <span>Private address · <code>{server}</code></span>}
        {reachable && !server && <p>Applications that need a database can’t run here{canAddDatabases ? <> yet. An owner can add a server under {environments}.</>
          : <>, because this environment was created before Packboat had databases. An owner can create a new one under {environments}.</>}</p>}
        {(server || used.length>0) && <div className="pa-review pc-fields pr-bindings"><h3>{used.length} {used.length===1 ? 'database' : 'databases'} in use</h3>
          {used.map(({row,service,database})=><DatabaseRow key={row.definitionId+service} {...{row,service,database,organization,navigate}}/>)}
          {!used.length && <small>Add a database while you design an application. Packboat creates it when you deploy.</small>}
          <small>Only databases of a version that is live are listed. Packboat never deletes a database, so the server can hold more.</small>
        </div>}
      </section></Panel>
    })}
  </>
}

function DatabaseRow({row,service,database,organization,navigate}:{
  row:Application; service:string; database:string; organization:string; navigate:(next:WorkspaceLocation)=>void
}) {
  return <div className="pa-row pb-open">
    <span><WorkspaceLink className="pc-text pb-open-link" navigate={navigate}
      route={{view:'applications',organization,runtimeApplication:operateRoute(row.definitionId,row.environmentId)}}>{row.name}</WorkspaceLink>{row.name!==service && ' · '+service}</span>
    <code>{database}</code>
    {badge(azureStatus(row))}
  </div>
}

export const NoDatabases = ({organization,navigate}:{organization:string;navigate:(next:WorkspaceLocation)=>void}) =>
  <EmptyState title="No databases yet" icon="database" action={<WorkspaceLink className="secondary" route={{view:'environments',organization}} navigate={navigate}>View environments</WorkspaceLink>}>
    Applications get their databases from the environment they run in. An environment in Azure can have a PostgreSQL server.</EmptyState>
