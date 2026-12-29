import { useEffect, useState } from 'react'
import { request } from '../api'
import type { VersionRef } from './definitions'

type Release = { id: string; version: VersionRef; settings?: number; services: { name: string; app: string; public: boolean; copies: number; folder?: string; database?: string }[] }
type State = 'Waiting' | 'Starting' | 'Healthy' | 'Serving' | 'Stopped' | 'Failed'
type Operation = {
  id: string; action: 'Deploy' | 'Rollback' | 'Remove'; version?: VersionRef; actor: string; requestedUtc: string; completedUtc?: string
  status: 'Running' | 'Succeeded' | 'Failed'; error?: string; services: { service: string; state: State; detail?: string }[]; changed?: string[]
}
type Health = {
  state: 'Ready' | 'Degraded' | 'Down' | 'Checking' | 'Unknown'; checkedUtc?: string
  services: { service: string; state: 'Ready' | 'Degraded' | 'Down'; reason?: string; uncounted: boolean; countedUtc?: string }[]
}
export type Application = {
  definitionId: string; environmentId: string; name: string; environment?: string; address?: string; busy: boolean
  shortName: string; environmentShortName?: string; broughtBy: string // what the public API calls it, and the change that brought it
  release: string; current?: Release; previous?: Release; operation: Operation; health?: Health
}
export type Removed = { definitionId: string; environment: string; files: boolean; databases: boolean; secrets: boolean }
export type Directory = { canManage: boolean; environments: { id: string; name: string; shortName: string; domain: string }[]; applications: Application[]; removed: Removed[] }

// A browser slows the timers of a hidden page down to about one a minute.
const Fresh = 90000
/** Keeps reading the applications in Azure until the returned function is called. */
function followAzure(url:string, seen:(value:Directory)=>void, lost:()=>void) {
  let stopped = false, current:AbortController|undefined, timer:ReturnType<typeof setTimeout>|undefined, answered = 0, last:Directory|undefined
  // After a sleep, the page still shows what it read before. After a failure it no longer does.
  function expire() {
    if (!last || Date.now()-answered<Fresh) return false
    seen({...last,applications:last.applications.map(unread)})
    last = undefined
    return true
  }
  async function read() {
    clearTimeout(timer)
    expire()
    const controller = current = new AbortController()
    // An answer that never comes would leave an old status on the page.
    const limit = setTimeout(()=>controller.abort(),10000)
    // A rollout continues on the server, so keep following it through a short interruption.
    let wait = 5000
    try {
      const value = await request<Directory>(url,{signal:controller.signal})
      if (current!==controller) return
      answered = Date.now()
      seen(last = value)
      if (!value.environments.length && !value.applications.length) return stop()
      wait = value.applications.some(row=>row.busy) ? 2000 : value.applications.some(row=>row.health?.state==='Checking') ? 5000 : 15000
    } catch {
      if (current!==controller) return
      last = undefined
      lost()
    } finally { clearTimeout(limit) }
    timer = setTimeout(()=>void read(),wait)
  }
  function wake() {
    if (stopped || document.hidden || !expire()) return
    current?.abort()
    void read()
  }
  function stop() {
    stopped = true
    document.removeEventListener('visibilitychange',wake)
    clearTimeout(timer)
    current?.abort()
    current = undefined
  }
  document.addEventListener('visibilitychange',wake)
  void read()
  return stop
}

// Azure answers separately from the local runner, so neither waits for the other.
export function useAzure(root:string, active:boolean, refresh:number) {
  const [directory,setDirectory] = useState<Directory>()
  const [failed,setFailed] = useState(false)
  useEffect(() => {
    if (!active) return
    return followAzure(root+'/azure-applications',value=>{setDirectory(value);setFailed(false)},()=>setFailed(true))
  },[root,active,refresh])
  return {
    applications:(directory?.applications ?? []).map(row=>failed ? unread(row) : row),
    removed:directory?.removed ?? [],
    environments:directory?.canManage ? directory.environments : [],
    canManage:directory?.canManage, loading:active && !directory && !failed, failed:active && failed
  }
}
export type AzurePlaces = ReturnType<typeof useAzure>

// What was read earlier says nothing about now, so it never stays green.
const unread = (row:Application):Application => row.health ? {...row,health:{...row.health,state:'Unknown',services:[]}} : row

/** What somebody has to know first: a change that runs, then trouble, then a change that failed. */
export function azureStatus(row:Application) {
  if (row.busy) return {Deploy:'Deploying',Rollback:'Rolling back',Remove:'Removing'}[row.operation.action]
  const health = row.health?.state ?? 'Unknown'
  return health==='Down' || health==='Degraded' || row.operation.status!=='Failed' ? health : 'Last change failed'
}
// During a deployment, the status is about the version that is on its way.
export const azureVersion = (row:Application) =>
  (row.busy && row.operation.action==='Deploy' ? row.operation.version : row.current?.version ?? row.operation.version)?.version
export const azurePlace = (row:{environment?:string}) => (row.environment ?? 'Removed environment')+' · Azure'
export const names = (list: string[]) => list.join(', ').replace(/, ([^,]*)$/, ' and $1')

/** What a removal left in Azure. */
export const leftBehind = ({ environment, files, databases, secrets }: Removed) => {
  const kept = [files && 'files', databases && 'databases', secrets && 'secrets'].filter(kind => typeof kind === 'string')
  return `Removed from ${environment}.` + (kept.length ? ` Its ${names(kept)} are still there, so you can deploy it again.` : '')
}
