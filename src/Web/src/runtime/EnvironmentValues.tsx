import { useEffect, useState, type ChangeEvent } from 'react'
import { request } from '../api'
import { EmptyState, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { CodeFile, fileName } from './CodeFile'
import { message, post, type Client } from './application'
import { copiesText, sizeText, type SavedDefinition, type Scale } from './definitions'

type Value = {service:string; name:string; value:string}
type Environment = {id:string; name:string; version:number; values:Value[]; scales:Scale[]}
type Snapshot = SavedDefinition & {environments:Environment[]}
type Edits = Record<string,Record<string,string|undefined>>
const key = (v:{service:string;name:string}) => v.service+'/'+v.name
const label = (k:string) => k.replace('/#','/').replace('/',' · ')
// Copies and size are edited, compared and kept like any value. No setting can have these names.
const COPIES = '#copies', SIZE = '#size'
const sizes = Array.from({length:16},(_,i)=>({cpu:(i+1)/4,memory:(i+1)/2}))
const counts = Array.from({length:30},(_,i)=>i+1)
const entries = (e:Pick<Environment,'values'|'scales'>):Value[] => [...e.values,...e.scales.flatMap(s=>[
  ...s.copies ? [{service:s.service,name:COPIES,value:String(s.copies)}] : [],
  ...s.size ? [{service:s.service,name:SIZE,value:s.size.cpu+'/'+s.size.memory}] : []])]
function split(all:Value[]) {
  const scales = [...new Set(all.filter(v=>v.name===COPIES || v.name===SIZE).map(v=>v.service))].map((service):Scale=>{
    const find = (name:string) => all.find(v=>v.service===service && v.name===name)?.value
    const [cpu,memory] = find(SIZE)?.split('/').map(Number) ?? []
    return {service,copies:find(COPIES) ? Number(find(COPIES)) : null,size:cpu ? {cpu,memory} : null}
  })
  return {values:all.filter(v=>v.name!==COPIES && v.name!==SIZE),scales}
}

// The application decides which settings exist. Each column fills them in for one environment.
export function EnvironmentValues({client,id,organization,navigate}:{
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
  const [file,setFile] = useState<{environment:string;text:string;error:string}>()
  useEffect(()=>{
    const controller = new AbortController()
    request<Snapshot>(client.root+'/applications'+path,{signal:controller.signal}).then(setSnapshot)
      .catch(reason=>{if (!controller.signal.aborted) setError(message(reason))})
    return ()=>controller.abort()
  },[client.root,path,retry])
  if (error) return <p role="alert">Could not load the values. {error} <button className="pc-text" onClick={()=>{setError('');refresh(retry+1)}}>Retry</button></p>
  if (!snapshot) return <p role="status">Loading values…</p>
  const {definition,environments} = snapshot
  const rows = definition.services.flatMap(s=>s.settings.map(setting=>({...setting,service:s.name})))
  const ordinary = rows.filter(r=>!r.secret)
  const editable = [...ordinary,...definition.services.flatMap(s=>[COPIES,SIZE].map(name=>({service:s.name,name})))]
  const stored = (e:Environment,k:string) => entries(e).find(v=>key(v)===k)?.value
  const value = (e:Environment,k:string) => {
    const changes = edits[e.id]
    return changes && k in changes ? changes[k] : stored(e,k)
  }
  const missing = (e:Environment) => ordinary.filter(r=>r.value===null && value(e,key(r))===undefined)
  const crowded = (e:Environment) => definition.services.some(s=>s.mount && Number(value(e,s.name+'/'+COPIES))>1)
  // A reload or a save can bring a version that no longer has a setting someone was filling in. That work can't be saved.
  const lost = (e:Environment) => Object.entries(edits[e.id] ?? {}).filter(([k,v])=>v!==undefined && v!==stored(e,k) && !editable.some(r=>key(r)===k)).map(([k])=>k)
  const dirty = (e:Environment) => Object.entries(edits[e.id] ?? {}).some(([k,v])=>v!==stored(e,k) && !lost(e).includes(k))
  if (!environments.length) return <EmptyState title="No environments yet" icon="target"
    action={<WorkspaceLink className="secondary" route={{view:'environments',organization}} navigate={navigate}>Go to Environments</WorkspaceLink>}>
    Create an environment such as Staging or Production first.</EmptyState>
  const retained = (e:Environment) => entries(e).filter(v=>!editable.some(r=>key(r)===key(v)))
  const discard = (id:string) => setEdits(({[id]:_,...rest})=>rest)
  function edit(environment:string,k:string,next?:string) {
    setFailure(undefined); setSaved('')
    setEdits(all=>({...all,[environment]:{...all[environment],[k]:next}}))
  }
  // What this column shows, saved or not.
  const shown = (e:Environment) => [...retained(e).filter(v=>value(e,key(v))!==undefined),...editable.flatMap(r=>{
    const text = value(e,key(r))
    return text===undefined ? [] : [{service:r.service,name:r.name,value:text}]
  })]
  const filePath = (e:Environment,action:string) => path+'/'+e.id+'/file/'+action
  async function openFile(e:Environment) {
    setBusy(e.id); setFailure(undefined); setSaved('')
    try {
      const {text} = await post<{text:string}>(client,filePath(e,'write'),{previous:e.version,...split(shown(e))})
      setFile({environment:e.id,text,error:''})
    } catch (reason) { setFailure({environment:e.id,text:message(reason)}) }
    finally { setBusy('') }
  }
  // The file fills in the column. Saving stays the same step as for typed values.
  async function applyFile(e:Environment) {
    setBusy(e.id)
    try {
      const next = entries(await post<Pick<Environment,'values'|'scales'>>(client,filePath(e,'read'),{text:file!.text}))
      const names = new Set([...editable,...entries(e),...next].map(key))
      setEdits(all=>({...all,[e.id]:Object.fromEntries([...names].map(k=>[k,next.find(v=>key(v)===k)?.value]))}))
      setFile(undefined)
    } catch (reason) { setFile({...file!,error:message(reason)}) }
    finally { setBusy('') }
  }
  async function save(e:Environment) {
    setBusy(e.id); setFailure(undefined); setSaved('')
    try {
      const result = await post<SavedDefinition & {version:number;values:Value[];scales:Scale[]}>(client,path+'/'+e.id,{previous:e.version,...split(shown(e))})
      const {reference,definition,version,values,scales} = result
      setSnapshot(old=>old && {...old,reference,definition,environments:old.environments.map(o=>o.id===e.id ? {...e,version,values,scales} : o)})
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
  const opened = environments.find(e=>e.id===file?.environment)
  // An open file replaces its whole column, so typing there at the same time would be lost.
  const locked = (e:Environment) => busy===e.id || opened?.id===e.id
  const failed = environments.find(e=>e.id===failure?.environment)
  return <Panel className="pc-fields pa-values-panel">
    <div>
      <h2>{definition.name}</h2>
      <p>Settings from version {snapshot.reference.version}. A field you leave empty uses the default. Saving never changes a running deployment.</p>
    </div>
    {failed && <div role="alert" className="notice">{failed.name}: {failure!.text}{' '}
      <button type="button" className="pc-text" disabled={!!busy} onClick={()=>reload(failed)}>Discard and reload {failed.name}</button></div>}
    {saved && <p role="status">{saved}</p>}
    {environments.filter(e=>lost(e).length>0).map(e=><p role="status" className="notice" key={e.id}>
      The newest version no longer has {lost(e).map(label).join(', ')}, so what you entered for {e.name} can’t be saved.</p>)}
    {opened && <section className="pc-fields" aria-label={'File for '+opened.name}>
      <h3>{opened.name} as a file</h3>
      <CodeFile label={'File for '+opened.name} name={fileName(definition.name,opened.name)} text={file!.text} error={file!.error} busy={!!busy}
        setText={text=>setFile({...file!,text,error:''})}/>
      <div className="pa-actions"><button type="button" className="primary" disabled={!!busy} onClick={()=>applyFile(opened)}>Apply to {opened.name}</button>
        <button type="button" className="secondary" disabled={!!busy} onClick={()=>setFile(undefined)}>Close file</button></div>
      <small>Applying fills in the column below. Nothing is saved until you choose Save {opened.name}.</small>
    </section>}
    <div className="pa-values" role="region" aria-label="Values by environment" tabIndex={0}>
      <table>
        <thead><tr><th scope="col">Setting</th><th scope="col">Default</th>{environments.map(e=>{
          const count = missing(e).length
          return <th scope="col" key={e.id}>{e.name}{e.version>0 && <small> · v{e.version}</small>}<br/>
            <StatusBadge tone={count || crowded(e) ? 'warning' : 'success'}>{count ? count+(count===1?' value':' values')+' needed' : crowded(e) ? 'Too many copies' : 'Complete'}</StatusBadge></th>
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
                  disabled={locked(e)} value={current ?? ''} aria-invalid={r.value===null && current===undefined}
                  placeholder={current==='' ? 'Empty text' : r.value===null ? 'Needs a value' : 'Default'}
                  onChange={x=>edit(e.id,k,x.target.value || undefined)}/>
                  {current==='' && <button type="button" className="pc-text" disabled={locked(e)} onClick={()=>edit(e.id,k)}>{r.value===null ? 'Clear' : 'Use default'}</button>}</td>
              })}
            </>}
          </tr>
        })}
        {!rows.length && <tr><td colSpan={environments.length+2}><small>No settings yet. Add one to a service to give it a value per environment.</small></td></tr>}</tbody>
        <tbody>
          <tr><th scope="rowgroup" colSpan={environments.length+2}>Copies and size in Azure
            <small>Elsewhere every service runs one copy without a fixed size. Azure charges for each copy.</small></th></tr>
          {definition.services.map(s=><tr key={s.name}>
            <th scope="row">{s.name}{s.mount && <small>Keeps files, so it runs one copy</small>}</th>
            <td>1 copy<br/>{sizeText(sizes[1])}</td>
            {environments.map(e=>{
              const copies = value(e,s.name+'/'+COPIES), size = value(e,s.name+'/'+SIZE)
              const pick = (name:string,x:ChangeEvent<HTMLSelectElement>) => edit(e.id,s.name+'/'+name,x.target.value || undefined)
              return <td key={e.id}><div className="pa-scale">
                {(!s.mount || [copies,stored(e,s.name+'/'+COPIES)].some(n=>Number(n)>1)) && <select className="field" aria-label={e.name+' · '+s.name+' · copies'} disabled={locked(e)} aria-invalid={!!s.mount && Number(copies)>1}
                  value={copies ?? ''} onChange={x=>pick(COPIES,x)}>
                  <option value="">Default copies</option>{counts.map(n=><option key={n} value={n}>{copiesText(n)}</option>)}</select>}
                <select className="field" aria-label={e.name+' · '+s.name+' · size'} disabled={locked(e)} value={size ?? ''} onChange={x=>pick(SIZE,x)}>
                  <option value="">Default size</option>{sizes.map(z=><option key={z.cpu} value={z.cpu+'/'+z.memory}>{sizeText(z)}</option>)}</select>
              </div></td>
            })}
          </tr>)}</tbody>
        <tfoot><tr><td colSpan={2}/>{environments.map(e=><td key={e.id}>
          <button type="button" className="primary" disabled={!!busy || locked(e) || !dirty(e)} onClick={()=>save(e)}>{busy===e.id && !failed ? 'Saving…' : 'Save '+e.name}</button>
          {(dirty(e) || lost(e).length>0) && <button type="button" className="pc-text" disabled={!!busy || locked(e)} aria-label={'Discard changes to '+e.name} onClick={()=>discard(e.id)}>Discard changes</button>}
          {!opened && <button type="button" className="pc-text" disabled={!!busy} aria-label={'Edit '+e.name+' as a file'} onClick={()=>openFile(e)}>Edit as file</button>}
          {retained(e).filter(v=>value(e,key(v))!==undefined).map(v=><small key={key(v)}>Kept for earlier versions: {label(key(v))}{' '}
            <button type="button" className="pc-text" disabled={locked(e)} aria-label={'Remove '+(v.name.startsWith('#') ? label(key(v)) : v.name)+' from '+e.name} onClick={()=>edit(e.id,key(v))}>Remove</button></small>)}
        </td>)}</tr></tfoot>
      </table>
    </div>
  </Panel>
}
