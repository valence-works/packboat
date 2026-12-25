import { useEffect, useState, type ComponentProps } from 'react'
import { request } from '../api'
import { EntityIcon, Panel } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { ApplicationComposer } from './ApplicationComposer'
import { message } from './application'
import { azureRoute, deployRoute, valuesRoute, versionPath, versionRoute, type SavedDefinition, type VersionRef } from './definitions'

type Routes = {location:(id?:string)=>WorkspaceLocation; navigate:(next:WorkspaceLocation, replace?:boolean)=>void}
type Summary = VersionRef & {name:string;createdUtc:string}

export function SavedApplications({root,location,navigate,deploy,azure=false,deployable=true}:Routes & {root:string;deploy:boolean;azure?:boolean;deployable?:boolean}) {
  const [versions,setVersions] = useState<Summary[]>()
  const [error,setError] = useState('')
  const [retry,refresh] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    request<Summary[]>(root+'/applications/definitions',{signal:controller.signal}).then(setVersions)
      .catch(reason => {if (!controller.signal.aborted) setError(message(reason))})
    return () => controller.abort()
  },[root,retry])
  if (error) return <p role="alert">Could not load saved applications. {error} <button className="pc-text" onClick={()=>{setError('');refresh(retry+1)}}>Retry</button></p>
  if (!versions) return <small role="status">Loading saved applications…</small>
  if (!versions.length) return deploy ? <p className="pa-shortcut">No saved versions yet.{' '}
    <WorkspaceLink className="pc-text" route={location('compose')} navigate={navigate}>Compose application</WorkspaceLink></p> : null
  const groups = new Map<string,Summary[]>()
  for (const row of versions) {
    if (!groups.has(row.id)) groups.set(row.id,[])
    groups.get(row.id)!.push(row)
  }
  return <section className="pa-library">
    <h2>{deploy?'Deploy a saved version':'Saved applications'}</h2>
    <Panel className="pa-saved">
      {Array.from(groups,([id,history]) => {
        const [latest,...older] = history.sort((a,b)=>b.version-a.version)
        return <article key={id} className="pa-version">
          <div className="pa-row">
            <div className="pa-version-title"><EntityIcon kind="blueprint" size={32}/><div>
              <strong>{latest.name} · v{latest.version}</strong>
              <small className="pc-saved-date">Saved {new Date(latest.createdUtc).toLocaleString()}</small>
            </div></div>
            <div className="pa-actions">
              {!deploy && <WorkspaceLink route={location(versionRoute(latest))} navigate={navigate} className="secondary">Open version</WorkspaceLink>}
              {!deploy && <WorkspaceLink route={location(valuesRoute(latest.id))} navigate={navigate} className="secondary">Environment values</WorkspaceLink>}
              {azure && <WorkspaceLink route={location(azureRoute(latest))} navigate={navigate} className="secondary">Deploy to Azure</WorkspaceLink>}
              {deployable && <WorkspaceLink route={location(deployRoute(latest))} navigate={navigate} className={deploy?'primary':'pc-text'}>Deploy version</WorkspaceLink>}
            </div>
          </div>
          {!!older.length && <details><summary>Earlier versions</summary>
            {older.map(row=><div key={row.version} className="pa-row">
              <WorkspaceLink route={location(versionRoute(row))} navigate={navigate} className="pc-text">{row.name} · v{row.version}</WorkspaceLink>
              {deployable && <WorkspaceLink route={location(deployRoute(row))} navigate={navigate} className="pc-text">Deploy v{row.version}</WorkspaceLink>}
            </div>)}</details>}
        </article>
      })}
    </Panel>
  </section>
}

// Keep transient fields in the current editor on save. Reloading a saved URL restores only the definition.
export function VersionEditor({route,location,navigate,...props}:Routes & ComponentProps<typeof ApplicationComposer> & {route:string}) {
  const [state,setState] = useState<{route:string;key:string;saved?:SavedDefinition}>(() =>
    ({route:route.startsWith('version-') ? '' : route,key:route}))
  const [error,setError] = useState('')
  const [retry,refresh] = useState(0)
  const root = props.client.root
  useEffect(() => {
    if (state.route === route) return
    const match = /^version-([a-f0-9-]{36})-([1-9][0-9]*)$/.exec(route)
    if (!match && route.startsWith('version-')) {setError('This version link is invalid.');return}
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
    onSetup={ref=>navigate(location(deployRoute(ref)))} onSaved={saved => {
    const next = versionRoute(saved.reference)
    setState({route:next,key:state.key,saved})
    navigate(location(next),true)
  }}/>
}
