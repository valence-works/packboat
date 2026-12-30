import { useRef } from 'react'
import type { Project } from '../api'
import { berthReserved, CargoYard, useLocalBerth, type CargoReviewTarget } from '../builds/WorkshopCargo'
import { useWorkshopSelection } from '../builds/workshopSelection'
import { HarborRuntimeInspector } from '../harbor/HarborRuntimeInspector'
import { observeBerth } from '../harbor/observeBerth'
import { NeedsLocalDocker } from './NeedsLocalDocker'
import { useLocalDocker } from '../workspace/localDocker'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import { workspaceHref, type WorkspaceLocation } from '../workspace/navigation'
import '../builds/release-workshop.css'
import '../harbor/district/district.css'
import './runtime.css'

export default function ProjectDelivery({ project, owner, token, subject, route, navigate }: {
  project: Project; owner: boolean; token: string; subject: string; route: WorkspaceLocation
  navigate: (next: WorkspaceLocation) => void
}) {
  const base = `/api/orgs/${project.organizationId}/projects/${project.id}`
  const scope = JSON.stringify([subject,project.organizationId,project.id])
  const localDocker = useLocalDocker()
  const runtime = useLocalBerth(base,token)
  const { selection, update } = useWorkshopSelection('packboat.project-delivery.' + scope)
  const targetRef = useRef<CargoReviewTarget>(null)
  const { publication, digest, launch, berthTab } = route.harbor ?? {}
  const projectRoute = { organization:project.organizationId, project:project.id, business:route.business }
  const runtimeRoute = (id?: string, open = false): WorkspaceLocation => ({
    ...projectRoute, view:'project-runtime', harbor:{ launch:id, berthTab:open ? 'history' : undefined },
  })

  return <section className="placement-deployment grid min-w-0 gap-3" aria-label="Service delivery">
    <nav aria-label="Service delivery tasks" className="flex flex-wrap gap-2">
      <WorkspaceLink route={{...projectRoute, view:'workshop'}} navigate={navigate} className="secondary">Build and publish</WorkspaceLink>
      {route.view === 'project-runtime'
        ? <WorkspaceLink route={{...projectRoute, view:'project-images'}} navigate={navigate} className="secondary">Published images</WorkspaceLink>
        : localDocker && <WorkspaceLink route={runtimeRoute()} navigate={navigate} className="secondary">Local runtime</WorkspaceLink>}
    </nav>
    {route.view === 'project-runtime' ? !localDocker ? <NeedsLocalDocker organization={project.organizationId} navigate={navigate}/> : <HarborRuntimeInspector projectRuntime projectName={project.name} base={base} runtime={runtime}
      observed={observeBerth(runtime.state,Boolean(runtime.error))} launchId={launch} historyOpen={berthTab === 'history' || Boolean(launch)}
      historyScope={scope} onHistory={(id,open=true)=>navigate(runtimeRoute(id,open))} historyHref={id=>workspaceHref(runtimeRoute(id,true))}/> :
      <div className="pb-panel">
        {runtime.actionError && <p role="alert" className="notice">{runtime.actionError}</p>}
        <CargoYard base={base} project={project} selection={{...selection,digest}} update={update} exactSelection publication={publication}
          onChooseImage={item=>navigate({...projectRoute,view:'project-images',harbor:{publication:item.id,digest:item.digest}})}
          targetRef={targetRef} onTargetReady={()=>undefined}
          canLaunch={Boolean(runtime.state?.enabled && runtime.state.canManage && runtime.state.canLaunchHere && !runtime.error)}
          berthOccupied={berthReserved(runtime.state?.run)} launchBusy={runtime.busy}
          onLaunch={async draft=>{
            const accepted = await runtime.launch(draft)
            if (accepted) navigate(runtimeRoute())
            return accepted
          }}
          releaseAction={id=><WorkspaceLink route={{...projectRoute,view:'releases',operation:id}} navigate={navigate} className="secondary">Compare with stable</WorkspaceLink>}
          publicationActions={candidate=><>
            <WorkspaceLink route={{...projectRoute,view:'blueprint',operation:candidate.id}} navigate={navigate}>Open Blueprint</WorkspaceLink>
            {owner && <WorkspaceLink route={{...projectRoute,view:'hosted-deployment',harbor:{publication:candidate.id,digest:candidate.digest}}}
              navigate={navigate} className="secondary">Review hosted deployment</WorkspaceLink>}
          </>}/>
      </div>}
  </section>
}
