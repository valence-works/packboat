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
        const value = await request<Directory>(root+'/azure-applications',{signal:controller.signal})
        if (controller.signal.aborted) return
        setDirectory(value);setFailed(false)
        if (!value.environments.length && !value.applications.length) return
        if (value.applications.some(row=>row.busy)) wait = 2000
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
    applications:directory?.applications ?? [],
    environments:directory?.canManage ? directory.environments : [],
    loading:active && !directory && !failed, failed:active && failed
  }
}
export type AzurePlaces = ReturnType<typeof useAzure>

export function azureStatus(row:Directory['applications'][number]) {
  return row.busy ? {Deploy:'Deploying',Rollback:'Rolling back',Remove:'Removing'}[row.operation.action]
    : row.operation.status==='Failed' ? 'Last change failed' : 'Deployed'
}
// During a deployment, the status is about the version that is on its way.
export const azureVersion = (row:Directory['applications'][number]) =>
  (row.busy && row.operation.action==='Deploy' ? row.operation.version : row.current?.version ?? row.operation.version)?.version
export const azurePlace = (row:{environment?:string}) => (row.environment ?? 'Removed environment')+' · Azure'
