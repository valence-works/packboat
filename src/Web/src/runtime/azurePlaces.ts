import { useEffect, useState } from 'react'
import { request } from '../api'
import type { Directory } from './AzureApplications'

// Azure answers separately from the local runner, so neither waits for the other.
export function useAzure(root:string, active:boolean, refresh:number) {
  const [directory,setDirectory] = useState<Directory>()
  const [failed,setFailed] = useState(false)
  useEffect(() => {
    if (!active) return
    const controller = new AbortController()
    let timer:ReturnType<typeof setTimeout>
    async function read() {
      let wait = 15000
      try {
        // An answer that never comes would leave an old status on the page.
        const value = await request<Directory>(root+'/azure-applications',{signal:AbortSignal.any([controller.signal,AbortSignal.timeout(10000)])})
        if (controller.signal.aborted) return
        setDirectory(value);setFailed(false)
        if (!value.environments.length && !value.applications.length) return
        if (value.applications.some(row=>row.busy)) wait = 2000
        else if (value.applications.some(row=>row.health?.state==='Checking')) wait = 5000
      } catch {
        if (controller.signal.aborted) return
        setFailed(true)
      }
      timer = setTimeout(()=>void read(),wait)
    }
    void read()
    return () => {controller.abort();clearTimeout(timer)}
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
