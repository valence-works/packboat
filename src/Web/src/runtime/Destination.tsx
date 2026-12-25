import { EntityIcon } from '../design/Primitives'
import type { Target } from './application'

// One question instead of a target and an environment: each place a version can run is one choice.
export function DestinationPicker({targets,azure,local,fallback,target,environment,owner,storage,choose}:{
  targets:Target[];azure:{id:string;name:string}[];local:boolean;fallback:string;target:string;environment:string;owner?:boolean;storage:boolean
  choose:(target:string,environment:string)=>void
}) {
  const places = [...(!local ? [] : targets.length ? targets : [{id:'local-docker',name:fallback,enabled:true} as Target]).flatMap(t=>[
    {target:t.id,environment:'',name:t.name,note:t.id==='local-docker' ? 'Workspace default' : 'Private access inside the cluster',
      problem:t.id==='kubernetes' && storage ? 'Not available for versions with storage mounts' : ''},
    ...(t.environments ?? []).map(e=>({target:t.id,environment:e.id,name:e.name,note:'Private network on '+t.name,
      problem:!e.compatible ? 'Connected to a different Docker engine' : !owner && !e.assigned ? 'A workspace owner deploys here first' : ''}))
  ]),...azure.map(a=>({target:'azure',environment:a.id,name:a.name,note:'Azure',problem:''}))]
  return <fieldset className="pd-places">
    <legend>Where should it run?</legend>
    {places.map(p=><label key={p.target+p.environment} className="pd-place">
      <input type="radio" name="destination" checked={p.target===target && p.environment===environment} disabled={!!p.problem}
        aria-label={p.name} aria-describedby={'place-'+p.target+p.environment} onChange={()=>choose(p.target,p.environment)}/>
      <EntityIcon kind={p.target==='azure' ? 'environment' : 'target'} size={34}/>
      <span><strong>{p.name}</strong><small id={'place-'+p.target+p.environment}>{p.problem || p.note}</small></span>
    </label>)}
  </fieldset>
}
