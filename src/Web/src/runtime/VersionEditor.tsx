import { useEffect, useState, type ComponentProps } from 'react'
import { request } from '../api'
import type { WorkspaceLocation } from '../workspace/navigation'
import { ApplicationComposer } from './ApplicationComposer'
import { message } from './application'
import { azureRoute, deployRoute, versionPath, versionRoute, type SavedDefinition, type VersionSummary } from './definitions'

type Routes = {location:(id?:string)=>WorkspaceLocation; navigate:(next:WorkspaceLocation, replace?:boolean)=>void}
// Keep transient fields in the current editor on save. Reloading a saved URL restores only the definition.
export function VersionEditor({route,location,navigate,added,...props}:Routes & ComponentProps<typeof ApplicationComposer> & {route:string;added:(row:VersionSummary,here:boolean)=>void}) {
  const [state,setState] = useState<{route:string;key:string;saved?:SavedDefinition}>(() =>
    ({route:route.startsWith('version-') ? '' : route,key:route}))
  const [error,setError] = useState('')
  const [retry,refresh] = useState(0)
  const root = props.client.root
  useEffect(() => {
    if (state.route === route) return
    const match = /^version-([a-f0-9-]{36})-([1-9][0-9]*)$/.exec(route)
    if (!match) {setState({route,key:crypto.randomUUID()});return}
    const controller = new AbortController()
    request<SavedDefinition>(root+'/applications'+versionPath({id:match[1],version:Number(match[2])}),{signal:controller.signal})
      .then(saved => {if (!controller.signal.aborted) setState({route,key:route,saved})})
      .catch(reason => {if (!controller.signal.aborted) setError(message(reason))})
    return () => controller.abort()
  },[route,state.route,root,retry])
  if (state.route !== route) return error ? <p role="alert">{error} <button className="pc-text" onClick={()=>{setError('');refresh(retry+1)}}>Retry</button></p>
    : <p role="status">Opening version…</p>
  return <ApplicationComposer key={state.key} {...props} saved={state.saved}
    onSetup={(ref,place)=>navigate(location(!ref ? route+'-deploy' : place ? azureRoute(ref,place) : deployRoute(ref)))} onDesign={ref=>navigate(location(ref ? versionRoute(ref) : route),true)} onSaved={(saved,here) => {
    const next = versionRoute(saved.reference)
    added({...saved.reference,name:saved.definition.name,createdUtc:new Date().toISOString()},here)
    // The version is saved, but don't pull someone back who has left.
    if (!here) return
    setState({route:next,key:state.key,saved})
    navigate(location(next),true)
  }}/>
}
