import { useEffect, useState } from 'react'
import { request } from '../api'
import { EmptyState, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { message, post, type Client } from './application'
import type { SavedDefinition } from './definitions'

type Value = {service:string; name:string; value:string}
type Environment = {id:string; name:string; version:number; values:Value[]}
type Snapshot = SavedDefinition & {environments:Environment[]}
type Edits = Record<string,Record<string,string|undefined>>
const key = (v:{service:string;name:string}) => v.service+'/'+v.name

// The application decides which settings exist. Each column fills them in for one environment.
export function EnvironmentValues({client,id,organization,navigate,onDraft}:{
  onDraft:(draft:boolean)=>void
  client:Client; id:string; organization:string; navigate:(next:WorkspaceLocation)=>void
}) {
  const path = '/definitions/'+id+'/settings'
  const [snapshot,setSnapshot] = useState<Snapshot>()
  const [edits,setEdits] = useState<Edits>({})
  const [error,setError] = useState('')
  const [failure,setFailure] = useState<{environment:string;text:string}>()
  const [busy,setBusy] = useState('')
  const [saved,setSaved] = useState('')
  const [retry,refresh] = useState(0)
  useEffect(()=>{
    const controller = new AbortController()
    request<Snapshot>(client.root+'/applications'+path,{signal:controller.signal}).then(setSnapshot)
      .catch(reason=>{if (!controller.signal.aborted) setError(message(reason))})
    return ()=>controller.abort()
  },[client.root,path,retry])
  const draft = !!snapshot?.environments.some(e=>Object.entries(edits[e.id] ?? {}).some(([k,v])=>v!==e.values.find(x=>key(x)===k)?.value))
  useEffect(()=>{onDraft(draft);return ()=>onDraft(false)},[draft])
  if (error) return <p role="alert">Could not load the values. {error} <button className="pc-text" onClick={()=>{setError('');refresh(retry+1)}}>Retry</button></p>
  if (!snapshot) return <p role="status">Loading values…</p>
  const {definition,environments} = snapshot
  const rows = definition.services.flatMap(s=>s.settings.map(setting=>({...setting,service:s.name})))
  const ordinary = rows.filter(r=>!r.secret)
  const stored = (e:Environment,k:string) => e.values.find(v=>key(v)===k)?.value
  const value = (e:Environment,k:string) => {
    const changes = edits[e.id]
    return changes && k in changes ? changes[k] : stored(e,k)
  }
  const missing = (e:Environment) => ordinary.filter(r=>r.value===null && value(e,key(r))===undefined)
  // A reload or a save can bring a version that no longer has a setting someone was filling in. That work can't be saved.
  const lost = (e:Environment) => Object.entries(edits[e.id] ?? {}).filter(([k,v])=>v!==undefined && v!==stored(e,k) && !ordinary.some(r=>key(r)===k)).map(([k])=>k)
  const dirty = (e:Environment) => Object.entries(edits[e.id] ?? {}).some(([k,v])=>v!==stored(e,k) && !lost(e).includes(k))
  if (!rows.length && !environments.some(e=>e.values.length || lost(e).length)) return <EmptyState title="No settings yet">Add a setting to a service in {definition.name}. You can then give it a value per environment.</EmptyState>
  if (!environments.length) return <EmptyState title="No environments yet" icon="target"
    action={<WorkspaceLink className="secondary" route={{view:'environments',organization}} navigate={navigate}>Go to Environments</WorkspaceLink>}>
    Create an environment such as Staging or Production first.</EmptyState>
  const retained = (e:Environment) => e.values.filter(v=>!ordinary.some(r=>key(r)===key(v)))
  const discard = (id:string) => setEdits(({[id]:_,...rest})=>rest)
  function edit(environment:string,k:string,next?:string) {
    setFailure(undefined); setSaved('')
    setEdits(all=>({...all,[environment]:{...all[environment],[k]:next}}))
  }
  async function save(e:Environment) {
    setBusy(e.id); setFailure(undefined); setSaved('')
    try {
      const values = [...retained(e).filter(v=>value(e,key(v))!==undefined),...ordinary.flatMap(r=>{
        const text = value(e,key(r))
        return text===undefined ? [] : [{service:r.service,name:r.name,value:text}]
      })]
      const result = await post<SavedDefinition & {version:number;values:Value[]}>(client,path+'/'+e.id,{previous:e.version,values})
      const {reference,definition,version,values:kept} = result
      setSnapshot(old=>old && {...old,reference,definition,environments:old.environments.map(o=>o.id===e.id ? {...e,version,values:kept} : o)})
      discard(e.id)
      setSaved(e.name+' values v'+result.version+' saved. Deploy to apply them.')
    } catch (reason) { setFailure({environment:e.id,text:message(reason)}) }
    finally { setBusy('') }
  }
  async function reload(e:Environment) {
    setBusy(e.id)
    try {
      const next = await request<Snapshot>(client.root+'/applications'+path)
      // Keep what other columns show. They may hold unsaved edits, or have been saved since this request started.
      setSnapshot(old=>({...next,environments:next.environments.map(n=>n.id===e.id ? n : old?.environments.find(o=>o.id===n.id) ?? n)}))
      discard(e.id); setFailure(undefined)
    } catch (reason) { setFailure({environment:e.id,text:message(reason)}) }
    finally { setBusy('') }
  }
  const failed = environments.find(e=>e.id===failure?.environment)
  return <Panel className="pc-fields pa-values-panel">
    <div>
      <h2>Environment values</h2>
      <p>Settings from version {snapshot.reference.version}. An empty field uses the default. Saving never changes a running deployment.</p>
    </div>
    {failed && <div role="alert" className="notice">{failed.name}: {failure!.text}{' '}
      <button type="button" className="pc-text" disabled={!!busy} onClick={()=>reload(failed)}>Discard and reload {failed.name}</button></div>}
    {saved && <p role="status">{saved}</p>}
    {environments.filter(e=>lost(e).length>0).map(e=><p role="status" className="notice" key={e.id}>
      The newest version no longer takes a value for {lost(e).map(k=>k.replace('/',' · ')).join(', ')}, so your unsaved value for {e.name} can’t be saved.</p>)}
    <div className="pa-values" role="region" aria-label="Values by environment" tabIndex={0}>
      <table>
        <thead><tr><th scope="col">Setting</th><th scope="col">Default</th>{environments.map(e=>{
          const count = missing(e).length
          return <th scope="col" key={e.id}>{e.name}{e.version>0 && <small> · v{e.version}</small>}<br/>
            <StatusBadge tone={count ? 'warning' : 'success'}>{count ? count+(count===1?' value':' values')+' needed' : 'Complete'}</StatusBadge></th>
        })}</tr></thead>
        <tbody>{rows.map(r=>{
          const k = key(r)
          return <tr key={k}>
            <th scope="row"><code>{r.name}</code><small>{r.service}</small></th>
            {r.secret ? <td colSpan={environments.length+1}><small>Secret · Supply it when you deploy</small></td> : <>
              <td>{r.value===null ? <small>None</small> : r.value==='' ? <small>Empty text</small> : r.value}</td>
              {environments.map(e=>{
                const current = value(e,k)
                return <td key={e.id}><input className="field" aria-label={e.name+' · '+r.service+' · '+r.name} maxLength={2048}
                  disabled={busy===e.id} value={current ?? ''} aria-invalid={r.value===null && current===undefined}
                  placeholder={current==='' ? 'Empty text' : r.value===null ? 'Needs a value' : 'Default'}
                  onChange={x=>edit(e.id,k,x.target.value || undefined)}/>
                  {current==='' && <button type="button" className="pc-text" disabled={busy===e.id} onClick={()=>edit(e.id,k)}>{r.value===null ? 'Clear' : 'Use default'}</button>}</td>
              })}
            </>}
          </tr>
        })}</tbody>
        <tfoot><tr><td colSpan={2}/>{environments.map(e=><td key={e.id}>
          <button type="button" className="primary" disabled={!!busy || !dirty(e)} onClick={()=>save(e)}>{busy===e.id && !failed ? 'Saving…' : 'Save '+e.name}</button>
          {(dirty(e) || lost(e).length>0) && <button type="button" className="pc-text" disabled={!!busy} aria-label={'Discard changes to '+e.name} onClick={()=>discard(e.id)}>Discard changes</button>}
          {retained(e).filter(v=>value(e,key(v))!==undefined).map(v=><small key={key(v)}>Kept for earlier versions: {v.service} · {v.name}{' '}
            <button type="button" className="pc-text" disabled={busy===e.id} aria-label={'Remove '+v.name+' from '+e.name} onClick={()=>edit(e.id,key(v))}>Remove</button></small>)}
        </td>)}</tr></tfoot>
      </table>
    </div>
  </Panel>
}
