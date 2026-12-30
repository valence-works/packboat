import { useState } from 'react'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { azurePlace, azureStatus, azureVersion, leftBehind, type AzurePlaces, type Removed } from './azurePlaces'
import { compositionSize, type Observation } from './application'
import { deployRoute, operateRoute, versionRoute, type VersionSummary } from './definitions'
import type { RuntimeSources } from './registryImage'

export function badge(status: string) {
  const tone = ['Ready', 'Running'].includes(status) ? 'success' : ['Down', 'Failed', 'Last change failed'].includes(status) ? 'error'
    : ['Degraded', 'Stopped', 'Missing', 'Replaced', 'Exited', 'Access changed', 'Recovery', 'Needs review'].includes(status) ? 'warning' : 'neutral'
  return <StatusBadge tone={tone}>{status}</StatusBadge>
}

type Props = {
  azure:AzurePlaces
  websites?:React.ReactNode; webServers?:boolean; sources:RuntimeSources; items:Observation[]; complete:boolean; versions?:VersionSummary[]; destination?:string
  location:(id?:string)=>WorkspaceLocation; navigate:(next:WorkspaceLocation)=>void
}

// Designs and what runs from them share one list. Deployments that no saved application describes follow below.
export function ApplicationList({azure,websites,webServers,sources,items,complete,versions=[],destination,location,navigate}:Props) {
  const organization=location().organization
  const {canManage,enabled}=sources
  const [query,search]=useState('')
  const deployable=enabled || azure.environments.length>0
  const places=[
    ...items.map(({receipt:{application:app},target,status})=>({key:app.id,route:app.id,name:app.name,size:compositionSize(app.members),
      definition:app.definition?.id,version:app.definition?.version,status,place:target?.name ?? sources.target})),
    ...azure.applications.map(row=>({key:row.environmentId+row.definitionId,route:operateRoute(row.definitionId,row.environmentId),name:row.name,size:'',
      definition:row.definitionId,version:azureVersion(row),status:azureStatus(row),place:azurePlace(row)}))
  ]
  const groups=new Map<string,VersionSummary[]>()
  for (const row of versions) groups.set(row.id,[...groups.get(row.id) ?? [],row].sort((a,b)=>b.version-a.version))
  const rows=[
    ...Array.from(groups.values(),history=>({key:history[0].id,name:history[0].name,history,running:places.filter(p=>p.definition===history[0].id)})),
    ...places.filter(p=>!p.definition || !groups.has(p.definition)).map(p=>({key:p.key,name:p.name,history:[] as VersionSummary[],running:[p]}))
  ]
  const text=query.trim().toLowerCase()
  const found=rows.filter(r=>[r.name,...r.running.flatMap(p=>[p.place,p.status])].join(' ').toLowerCase().includes(text))
  const link=(route:string,label:string,className='pc-text')=><WorkspaceLink className={className} route={location(route)} navigate={navigate}>{label}</WorkspaceLink>
  return <>
    {(rows.length>4 || query) && <input className="field pa-filter" type="search" aria-label="Find an application"
      placeholder="Search by name, place or status" value={query} onChange={e=>search(e.target.value)}/>}
    {!rows.length && !complete && !canManage ? azure.loading ? <p role="status">Checking Azure…</p>
      : <EmptyState title="Status unknown" icon="target">Not every place could be checked. Applications may still be running there.</EmptyState>
    : !rows.length ? <EmptyState title="No applications yet" icon="blueprint">
      {canManage ? 'Put services you built, databases and other images together, then deploy them as one application.' : 'Running applications and their health will appear here.'}
    </EmptyState> : !found.length ? <p role="status">No applications match your search. <button className="pc-text" onClick={()=>search('')}>Clear search</button></p>
    : <Panel className="pa-saved"><ul className="pa-apps" aria-label="Your applications">
      {found.map(({key,name,history:[latest,...older],running})=><li key={key} className="pa-version pb-open">
        <div className="pa-row">
          <div className="pa-version-title"><EntityIcon kind={latest ? 'blueprint' : 'deployment'} size={34}/><div>
            <WorkspaceLink className="pa-app pb-open-link" route={location(latest ? versionRoute(latest) : running[0].route)} navigate={navigate}>{name}</WorkspaceLink>
            <small>{latest ? <>Version {latest.version} · Saved {new Date(latest.createdUtc).toLocaleDateString()}</> : running[0].size}</small>
          </div></div>
          <div className="pa-running">
            {running.map(({key,route,version,place,status})=><WorkspaceLink key={key} route={location(route)} navigate={navigate} className="pa-place">
              <span><span className="sr-only">{name} on </span>{place}{version && ' · v'+version}</span>{badge(status)}</WorkspaceLink>)}
            {latest && (enabled || sources.azure) && !running.length && <small>{complete ? 'Not running' : 'Status unknown'}</small>}
          </div>
        </div>
        {!!older.length && <details><summary>Earlier versions</summary>
          {older.map(row=><div key={row.version} className="pa-row">
            {link(versionRoute(row),row.name+' · v'+row.version)}
            {deployable && <WorkspaceLink className="pc-text" route={location(deployRoute(row))} navigate={navigate}>Deploy v{row.version}<span className="sr-only"> of {row.name}</span></WorkspaceLink>}
          </div>)}</details>}
      </li>)}
    </ul></Panel>}
    {websites}
    {!!sources.connections?.length && <Panel className="pa-placements" title="Application placements">
      <p>Open a configured environment to check its connections and deployment status.</p>
      <div className="pa-actions">{sources.connections.map(p=><WorkspaceLink key={p.id} className="secondary"
        route={{view:'deployments',organization,runtimePlacement:p.id}} navigate={navigate}>
        {p.application} · {p.environment}
      </WorkspaceLink>)}</div>
    </Panel>}
    <nav className="pa-more" aria-label="More for applications">
      {canManage && <WorkspaceLink className="pc-text" route={{view:'marketplace',organization}} navigate={navigate}>Start from a template</WorkspaceLink>}
      {canManage && enabled && <>{link('image','Deploy an image')}{link('requirements','Import requirements')}{link('new','Group services or use an example')}</>}
      {webServers && link('server','Web server')}
      {destination && <>{link('settings-'+destination,'Shared settings')}{link('secrets-'+destination,'Shared secrets')}</>}
      {enabled && <WorkspaceLink className="pc-text" route={{view:'deployments',organization}} navigate={navigate}>View deployments</WorkspaceLink>}
    </nav>
  </>
}

// A saved application without a deployment, or a workspace that has nowhere to run one.
export function NotRunning({version,removed=[],enabled,known,webServers,location,navigate}:{
  version?:VersionSummary;removed?:Removed[];enabled:boolean;known:boolean;webServers?:boolean;location:Props['location'];navigate:Props['navigate']
}) {
  if (!enabled && webServers) return <EmptyState title="Runs on your web server" icon="target"
    action={<WorkspaceLink className="primary" route={location('server')} navigate={navigate}>Open web server</WorkspaceLink>}>
    Choose this version there and give it an HTTPS address.</EmptyState>
  if (!enabled) return <EmptyState title="No deployment target connected" icon="target">
    Saved versions stay in Design until this workspace has somewhere to run them.</EmptyState>
  if (!known) return <EmptyState title="Status unknown" icon="target"
    action={webServers && <WorkspaceLink className="secondary" route={location('server')} navigate={navigate}>Open web server</WorkspaceLink>}>
    Not every place could be checked. This application may still be running there.</EmptyState>
  return <EmptyState title={removed.length ? 'Not running any more' : 'Not running yet'} icon="target"
    action={version && <WorkspaceLink className="primary" route={location(deployRoute(version))} navigate={navigate}>Deploy</WorkspaceLink>}>
    {removed.length ? removed.map(leftBehind).join(' ') : 'Deploy it to see its health, open it or inspect its services.'}</EmptyState>
}
