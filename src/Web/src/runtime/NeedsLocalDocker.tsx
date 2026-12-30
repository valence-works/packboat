import { EmptyState } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'

/** Takes the place of a page about containers on this machine. No menu leads here without them, but an old link can. */
export function NeedsLocalDocker({organization,navigate}:{organization:string;navigate:(next:WorkspaceLocation)=>void}) {
  return <EmptyState icon="target" title="This page isn’t available here"
    action={<WorkspaceLink className="primary" route={{view:'applications',organization}} navigate={navigate}>View applications</WorkspaceLink>}>
    It is about containers on Packboat’s own machine, and this server doesn’t run any. Applications show where each one runs and how it is doing.</EmptyState>
}
