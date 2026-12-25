import { useState } from 'react'
import { EmptyState, EntityIcon, Panel, StatusBadge } from '../design/Primitives'
import { worldArt } from '../design/art/art'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { SavedApplications } from './SavedApplications'
import { compositionSize, type Observation } from './application'
import { azureRoute } from './definitions'
import type { RuntimeSources } from './registryImage'

const tasks = [
  {id:'design', title:'Design', icon:'blueprint'},
  {id:'deploy', title:'Deploy', icon:'deployment'},
  {id:'operate', title:'Operate', icon:'target'}
] as const
export type Task = typeof tasks[number]['id']
export function isTask(id?:string): id is Task {
  return tasks.some(t=>t.id===id)
}

export function badge(status: string) {
  const tone = ['Ready', 'Running'].includes(status) ? 'success' : status === 'Failed' ? 'error'
    : ['Degraded', 'Stopped', 'Missing', 'Replaced', 'Exited', 'Access changed', 'Recovery', 'Needs review'].includes(status) ? 'warning' : 'neutral'
  return <StatusBadge tone={tone}>{status}</StatusBadge>
}

type Props = {
  websites?:React.ReactNode; webServers?:boolean
  task:Task; root:string; sources:RuntimeSources; items:Observation[]; destination?:string
  location:(id?:string)=>WorkspaceLocation; navigate:(next:WorkspaceLocation)=>void
}

export function ApplicationTasks({task,websites,webServers,root,sources,items,destination,location,navigate}:Props) {
  const organization=location().organization
  const canEdit=sources.canManage
  const local=sources.enabled
  const [query,search]=useState('')
  const filtered=items.filter(({receipt:{application:app},target,status})=>
    [app.name,target?.name ?? sources.target,status].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const azure = sources.azure && <WorkspaceLink route={location(azureRoute())} navigate={navigate} className="pa-option">
    <EntityIcon kind="environment" size={40}/><span><strong>Azure</strong>
    <small>{task==='deploy' ? 'Run a saved version in an Azure environment.' : 'Check, update or roll back applications in Azure.'}</small></span><span aria-hidden="true">→</span>
  </WorkspaceLink>
  return <>
    {canEdit && <nav className="pa-tasks" aria-label="Application tasks">
      {tasks.map(({id,title,icon})=><WorkspaceLink key={id} route={location(id)} navigate={navigate} current={task===id}>
        <EntityIcon kind={icon} size={24}/>{title}
      </WorkspaceLink>)}
    </nav>}
    {task==='design' && <Panel className="pa-design">
      <div>
        <h2>Design an application</h2>
        <p>Connect images, databases and services. Save a version to deploy it in different environments.</p>
        <div className="pa-actions">
          <WorkspaceLink className="primary" route={location('gallery')} navigate={navigate}>Service gallery</WorkspaceLink>
          <WorkspaceLink className="secondary" route={location('compose')} navigate={navigate}>Compose application</WorkspaceLink>
          {local && <WorkspaceLink className="secondary" route={location('new')} navigate={navigate}>Group services or use an example</WorkspaceLink>}
        </div>
      </div>
      <img src={worldArt.workshop.src} alt="" draggable={false}/>
    </Panel>}
    {!local && task!=='design' && (webServers || azure ? <section className="pa-start" aria-label="Deployment targets">
      {azure}
      {webServers && <WorkspaceLink route={location('server')} navigate={navigate} className="pa-option">
        <EntityIcon kind="target" size={40}/><span><strong>Web server</strong>
        <small>{task==='deploy' ? 'Choose a saved version and give it an HTTPS address on your Linux server.' : 'Check your Linux server and the websites it runs.'}</small></span><span aria-hidden="true">→</span>
      </WorkspaceLink>}
    </section> : <EmptyState title="No deployment target connected" icon="target"
      action={<WorkspaceLink className="secondary" route={location('design')} navigate={navigate}>Back to Design</WorkspaceLink>}>
      Saved versions stay in Design until this workspace has somewhere to run them.</EmptyState>)}
    {local && task==='deploy' && <section className="pa-start" aria-label="Deployment sources">
      {azure}
      <WorkspaceLink route={location('image')} navigate={navigate} className="pa-option">
        <EntityIcon kind="baseImage" size={40}/><span><strong>Deploy an image</strong>
        <small>Choose a registry image and configure one service.</small></span><span aria-hidden="true">→</span>
      </WorkspaceLink>
      <WorkspaceLink route={location('requirements')} navigate={navigate} className="pa-option">
        <EntityIcon kind="manifest" size={40}/><span><strong>Import requirements</strong>
        <small>Review a build file and match its connections to an environment.</small></span><span aria-hidden="true">→</span>
      </WorkspaceLink>
    </section>}
    {local && task==='operate' && azure && <section className="pa-start" aria-label="Deployment targets">{azure}</section>}
    {task==='operate' && websites}
    {!local ? task==='design' && <SavedApplications root={root} location={location} navigate={navigate} deploy={false} deployable={false} azure={sources.azure}/>
    : task!=='operate' ? <>
      <SavedApplications root={root} location={location} navigate={navigate} deploy={task==='deploy'} azure={sources.azure}/>
      {task==='design' && <div className="pa-shortcut">Already have an image?{' '}
        <WorkspaceLink className="pc-text" route={location('image')} navigate={navigate}>Deploy an image</WorkspaceLink></div>}
    </> : <>
      <div className="pa-row pa-operate">
        <h2>Application deployments</h2>
        <div className="pa-actions">
          {destination && <><WorkspaceLink className="secondary" route={location('settings-'+destination)} navigate={navigate}>Shared settings</WorkspaceLink>
            <WorkspaceLink className="secondary" route={location('secrets-'+destination)} navigate={navigate}>Shared secrets</WorkspaceLink></>}
          <WorkspaceLink className="pc-text" route={{view:'deployments',organization}} navigate={navigate}>View deployments</WorkspaceLink>
        </div>
      </div>
      {(items.length>4 || query) && <input className="field pa-filter" type="search" aria-label="Filter deployments"
        placeholder="Search by application, target or status" value={query} onChange={e=>search(e.target.value)}/>}
      {items.length===0 ? <EmptyState title={sources.connections?.length ? 'No deployments from images or saved versions' : 'No application deployments yet'} icon="deployment"
        action={canEdit && <WorkspaceLink className="primary" route={location('deploy')} navigate={navigate}>Choose what to deploy</WorkspaceLink>}>
        {sources.connections?.length ? 'Check the placements below for applications deployed from requirements.' :
          'Running applications and their health will appear here.'}
      </EmptyState> : !filtered.length ? <p role="status">No deployments match your search. <button className="pc-text" onClick={()=>search('')}>Clear search</button></p>
      : <nav className="pa-list" aria-label="Your applications">
        {filtered.map(({receipt:{application:app},target,status})=><WorkspaceLink key={app.id} route={location(app.id)} navigate={navigate} className="pa-option">
          <EntityIcon kind="deployment" size={34}/>
          <span><strong>{app.name}</strong><small>{target?.name ?? sources.target} · {app.definition && 'Version '+app.definition.version+' · '}
            {compositionSize(app.members)}</small></span>
          {badge(status)}<span aria-hidden="true">→</span>
        </WorkspaceLink>)}
      </nav>}
      {!!sources.connections?.length && <Panel className="pa-placements" title="Application placements">
        <p>Open a configured environment to check its connections and deployment status.</p>
        <div className="pa-actions">{sources.connections.map(p=><WorkspaceLink key={p.id} className="secondary"
          route={{view:'deployments',organization,runtimePlacement:p.id}} navigate={navigate}>
          {p.application} · {p.environment}
        </WorkspaceLink>)}</div>
      </Panel>}
    </>}
  </>
}
