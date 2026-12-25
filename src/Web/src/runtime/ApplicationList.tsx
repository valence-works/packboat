import { useState } from 'react'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { compositionSize, type Observation } from './application'
import { deployRoute, versionRoute, type VersionSummary } from './definitions'
import type { RuntimeSources } from './registryImage'

export function badge(status: string) {
  const tone = ['Ready', 'Running'].includes(status) ? 'success' : status === 'Failed' ? 'error'
    : ['Degraded', 'Stopped', 'Missing', 'Replaced', 'Exited', 'Access changed', 'Recovery', 'Needs review'].includes(status) ? 'warning' : 'neutral'
  return <StatusBadge tone={tone}>{status}</StatusBadge>
}

type Props = {
  websites?:React.ReactNode; webServers?:boolean; sources:RuntimeSources; items:Observation[]; complete:boolean; versions?:VersionSummary[]; destination?:string
  location:(id?:string)=>WorkspaceLocation; navigate:(next:WorkspaceLocation)=>void
}

// Designs and what runs from them share one list. Deployments that no saved application describes follow below.
export function ApplicationList({websites,webServers,sources,items,complete,versions=[],destination,location,navigate}:Props) {
  const organization=location().organization
  const {canManage,enabled}=sources
  const [query,search]=useState('')
  const places=items.map(({receipt:{application:app},target,status})=>({app,status,place:target?.name ?? sources.target}))
  const groups=new Map<string,VersionSummary[]>()
  for (const row of versions) groups.set(row.id,[...groups.get(row.id) ?? [],row].sort((a,b)=>b.version-a.version))
  const rows=[
    ...Array.from(groups.values(),history=>({key:history[0].id,name:history[0].name,history,running:places.filter(p=>p.app.definition?.id===history[0].id)})),
    ...places.filter(p=>!p.app.definition || !groups.has(p.app.definition.id)).map(p=>({key:p.app.id,name:p.app.name,history:[] as VersionSummary[],running:[p]}))
  ]
  const text=query.trim().toLowerCase()
  const found=rows.filter(r=>[r.name,...r.running.flatMap(p=>[p.place,p.status])].join(' ').toLowerCase().includes(text))
  const link=(route:string,label:string,className='pc-text')=><WorkspaceLink className={className} route={location(route)} navigate={navigate}>{label}</WorkspaceLink>
  return <>
    {(rows.length>4 || query) && <input className="field pa-filter" type="search" aria-label="Find an application"
      placeholder="Search by name, place or status" value={query} onChange={e=>search(e.target.value)}/>}
    {!rows.length ? <EmptyState title="No applications yet" icon="blueprint">
      {canManage ? 'Put services you built, databases and other images together, then deploy them as one application.' : 'Running applications and their health will appear here.'}
    </EmptyState> : !found.length ? <p role="status">No applications match your search. <button className="pc-text" onClick={()=>search('')}>Clear search</button></p>
    : <Panel className="pa-saved"><ul className="pa-apps" aria-label="Your applications">
      {found.map(({key,name,history:[latest,...older],running})=><li key={key} className="pa-version">
        <div className="pa-row">
          <div className="pa-version-title"><EntityIcon kind={latest ? 'blueprint' : 'deployment'} size={34}/><div>
            <WorkspaceLink className="pa-app" route={location(latest ? versionRoute(latest) : running[0].app.id)} navigate={navigate}>{name}</WorkspaceLink>
            <small>{latest ? <>Version {latest.version} · Saved {new Date(latest.createdUtc).toLocaleDateString()}</> : compositionSize(running[0].app.members)}</small>
          </div></div>
          <div className="pa-running">
            {running.map(({app,place,status})=><WorkspaceLink key={app.id} route={location(app.id)} navigate={navigate} className="pa-place">
              <span><span className="sr-only">{name} on </span>{place}{app.definition && ' · v'+app.definition.version}</span>{badge(status)}</WorkspaceLink>)}
            {latest && enabled && !running.length && <small>{complete ? 'Not running' : 'Status unknown'}</small>}
          </div>
        </div>
        {!!older.length && <details><summary>Earlier versions</summary>
          {older.map(row=><div key={row.version} className="pa-row">
            {link(versionRoute(row),row.name+' · v'+row.version)}
            {enabled && <WorkspaceLink className="pc-text" route={location(deployRoute(row))} navigate={navigate}>Deploy v{row.version}<span className="sr-only"> of {row.name}</span></WorkspaceLink>}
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
      {canManage && link('gallery','Start from a template')}
      {canManage && enabled && <>{link('image','Deploy an image')}{link('requirements','Import requirements')}{link('new','Group services or use an example')}</>}
      {webServers && link('server','Web server')}
      {destination && <>{link('settings-'+destination,'Shared settings')}{link('secrets-'+destination,'Shared secrets')}</>}
      {enabled && <WorkspaceLink className="pc-text" route={{view:'deployments',organization}} navigate={navigate}>View deployments</WorkspaceLink>}
    </nav>
  </>
}

// A saved application without a deployment, or a workspace that has nowhere to run one.
export function NotRunning({version,enabled,known,webServers,location,navigate}:{
  version?:VersionSummary;enabled:boolean;known:boolean;webServers?:boolean;location:Props['location'];navigate:Props['navigate']
}) {
  if (!enabled && webServers) return <EmptyState title="Runs on your web server" icon="target"
    action={<WorkspaceLink className="primary" route={location('server')} navigate={navigate}>Open web server</WorkspaceLink>}>
    Choose this version there and give it an HTTPS address.</EmptyState>
  if (!enabled) return <EmptyState title="No deployment target connected" icon="target">
    Saved versions stay in Design until this workspace has somewhere to run them.</EmptyState>
  if (!known) return <EmptyState title="Status unknown" icon="target">
    Not every place could be checked. This application may still be running there.</EmptyState>
  return <EmptyState title="Not running yet" icon="target"
    action={version && <WorkspaceLink className="primary" route={location(deployRoute(version))} navigate={navigate}>Deploy</WorkspaceLink>}>
    Deploy it to see its health, open it or inspect its services.</EmptyState>
}
