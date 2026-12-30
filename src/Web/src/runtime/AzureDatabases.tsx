import { EmptyState, EntityIcon, Panel } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { badge } from './ApplicationList'
import { azurePlace, azureStatus, type Application, type AzurePlaces } from './azurePlaces'
import { operateRoute } from './definitions'

/** The PostgreSQL server of every environment in Azure, and which application uses which database there. */
export function AzureDatabases({azure,organization,navigate,refresh}:{
  azure:AzurePlaces; organization:string; navigate:(next:WorkspaceLocation)=>void; refresh:()=>void
}) {
  const places = [
    ...azure.places.map(({id,name,databases})=>({id,name:azurePlace({environment:name}),server:databases,known:true})),
    // An environment that lost its cloud connection is no place to deploy to, but its applications can still run.
    ...azure.applications.filter((row,index,all)=>!azure.places.some(p=>p.id===row.environmentId) && all.findIndex(r=>r.environmentId===row.environmentId)===index)
      .map(row=>({id:row.environmentId,name:azurePlace(row),server:undefined,known:false}))
  ]
  const used = (environment:string) => azure.applications.filter(row=>row.environmentId===environment)
    .flatMap(row=>(row.current?.services ?? []).flatMap(({name,database})=>database ? [{row,service:name,database}] : []))
  const shown = places.filter(place=>place.known || used(place.id).length)
  if (azure.loading) return <p role="status">Checking Azure…</p>
  return <>
    {azure.failed && <p className="notice" role="status">Azure could not be checked. Databases there may be missing. <button className="pc-text" onClick={refresh}>Retry</button></p>}
    {!shown.length && !azure.failed && <NoDatabases organization={organization} navigate={navigate}/>}
    {shown.map(({id,name,server,known})=>{
      const databases = used(id)
      return <Panel key={id}><section className="pc-fields" aria-label={'Databases in '+name}>
        <div className="pa-actions"><EntityIcon kind="database" size={48}/>
          <div><h2>{name}</h2><small>{server ? 'PostgreSQL server' : known ? 'No PostgreSQL server' : 'Packboat has no access to this environment now'}</small></div></div>
        {server && <span>Private address · <code>{server}</code></span>}
        {known && !server && <p>Applications that need a database can’t run here yet. An owner can add a server under <WorkspaceLink className="pc-text" navigate={navigate}
          route={{view:'environments',organization}}>Environments</WorkspaceLink>.</p>}
        {(server || databases.length>0) && <div className="pa-review pc-fields pr-bindings"><h3>{databases.length} {databases.length===1 ? 'database' : 'databases'} in use</h3>
          {databases.map(({row,service,database})=><DatabaseRow key={row.definitionId+service} {...{row,service,database,organization,navigate}}/>)}
          <small>{databases.length ? 'Databases that no running version uses stay on the server. They are not listed here.'
            : 'Add a database while you design an application. Packboat creates it when you deploy.'}</small>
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
