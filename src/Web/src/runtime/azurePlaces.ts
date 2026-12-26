import { useEffect, useState } from 'react'
import { request } from '../api'
import type { Directory } from './AzureApplications'

const Fresh = 30000
/** Keeps reading the applications in Azure until the returned function is called. It stops by itself after an answer for which `once` holds. */
export function followAzure(url:string, seen:(value:Directory)=>void, lost:(reason:unknown)=>void, once = (_:Directory)=>false) {
  let stopped = false, current:AbortController|undefined, timer:ReturnType<typeof setTimeout>|undefined, answered = 0, last:Directory|undefined
  async function read() {
    clearTimeout(timer)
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
      if (once(value)) return stop()
      wait = value.applications.some(row=>row.busy) ? 2000 : value.applications.some(row=>row.health?.state==='Checking') ? 5000 : 15000
    } catch (reason) {
      if (current!==controller) return
      lost(reason)
    } finally { clearTimeout(limit) }
    timer = setTimeout(()=>void read(),wait)
  }
  // A laptop that wakes up still shows what it read before it went to sleep.
  function wake() {
    if (stopped || document.hidden || !last || Date.now()-answered<Fresh) return
    seen({...last,applications:last.applications.map(unread)})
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
    return followAzure(root+'/azure-applications',value=>{setDirectory(value);setFailed(false)},()=>setFailed(true),
      value=>!value.environments.length && !value.applications.length)
  },[root,active,refresh])
  return {
    applications:(directory?.applications ?? []).map(row=>failed ? unread(row) : row),
    environments:directory?.canManage ? directory.environments : [],
    loading:active && !directory && !failed, failed:active && failed
  }
}
export type AzurePlaces = ReturnType<typeof useAzure>

type Row = Directory['applications'][number]
// What was read earlier says nothing about now, so it never stays green.
export const unread = (row:Row):Row => row.health ? {...row,health:{...row.health,state:'Unknown',services:[]}} : row

/** What somebody has to know first: a change that runs, then trouble, then a change that failed. */
export function azureStatus(row:Row) {
  if (row.busy) return {Deploy:'Deploying',Rollback:'Rolling back',Remove:'Removing'}[row.operation.action]
  const health = row.health?.state ?? 'Unknown'
  return health==='Down' || health==='Degraded' || row.operation.status!=='Failed' ? health : 'Last change failed'
}
// During a deployment, the status is about the version that is on its way.
export const azureVersion = (row:Row) =>
  (row.busy && row.operation.action==='Deploy' ? row.operation.version : row.current?.version ?? row.operation.version)?.version
export const azurePlace = (row:{environment?:string}) => (row.environment ?? 'Removed environment')+' · Azure'
