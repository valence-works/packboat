import { useEffect, useState, type ChangeEvent } from 'react'
import { HttpError, request } from '../api'
import { EmptyState, Panel, StatusBadge } from '../design/Primitives'
import { WorkspaceLink } from '../workspace/WorkspaceShell'
import type { WorkspaceLocation } from '../workspace/navigation'
import { CodeFile, fileName } from './CodeFile'
import { message, post, type Client } from './application'
import { copiesText, explained, sizeText, type Definition, type SavedDefinition, type Scale } from './definitions'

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
function size(value:string) {
  const [cpu,memory] = value.split('/').map(Number)
  return {cpu,memory}
}
function split(all:Value[]) {
  const scales = [...new Set(all.filter(v=>v.name===COPIES || v.name===SIZE).map(v=>v.service))].map((service):Scale=>{
    const find = (name:string) => all.find(v=>v.service===service && v.name===name)?.value
    return {service,copies:find(COPIES) ? Number(find(COPIES)) : null,size:find(SIZE) ? size(find(SIZE)!) : null}
  })
  return {values:all.filter(v=>v.name!==COPIES && v.name!==SIZE),scales}
}
const settingsOf = (d:Definition) => d.services.flatMap(s=>s.settings.map(setting=>({...setting,service:s.name})))
const fillable = (d:Definition) => [...settingsOf(d).filter(r=>!r.secret),...d.services.flatMap(s=>[COPIES,SIZE].map(name=>({service:s.name,name})))]

// The application decides which settings exist. Each column fills them in for one environment.
export function EnvironmentValues({client,id,organization,navigate,onDraft}:{
  onDraft:(draft:boolean)=>void
  client:Client; id:string; organization:string; navigate:(next:WorkspaceLocation)=>void
}) {
  const path = '/definitions/'+id+'/settings'
  const [snapshot,setSnapshot] = useState<Snapshot>()
  const [edits,setEdits] = useState<Edits>({})
  const [error,setError] = useState('')
  const [failure,setFailure] = useState<{environment:string;text:string;conflict?:boolean}>()
  const [overlap,setOverlap] = useState<{environment:string;version:number;theirs:{k:string;value?:string}[]}>()
  const [busy,setBusy] = useState('')
  const [saved,setSaved] = useState('')
  const [retry,refresh] = useState(0)
  const [file,setFile] = useState<{environment:string;text:string;opened:string;error:string}>()
  useEffect(()=>{
    const controller = new AbortController()
    request<Snapshot>(client.root+'/applications'+path,{signal:controller.signal}).then(setSnapshot)
      .catch(reason=>{if (!controller.signal.aborted) setError(message(reason))})
    return ()=>controller.abort()
  },[client.root,path,retry])
  const draft = !!snapshot?.environments.some(e=>Object.entries(edits[e.id] ?? {}).some(([k,v])=>v!==entries(e).find(x=>key(x)===k)?.value)) || !!file && file.text!==file.opened
  useEffect(()=>{onDraft(draft);return ()=>onDraft(false)},[draft])
  if (error) return <p role="alert">Could not load the values. {error} <button className="pc-text" onClick={()=>{setError('');refresh(retry+1)}}>Retry</button></p>
  if (!snapshot) return <p role="status">Loading values…</p>
  const {definition,environments} = snapshot
  const rows = settingsOf(definition)
  const ordinary = rows.filter(r=>!r.secret)
  const editable = fillable(definition)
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
      setFile({environment:e.id,text,opened:text,error:''})
    } catch (reason) { setFailure({environment:e.id,text:message(reason)}) }
    finally { setBusy('') }
  }
  // An earlier version may have had a secret as an ordinary value. A file never shows it, so applying one leaves it alone.
  const hidden = (e:Environment,now=definition) => entries(e).filter(v=>settingsOf(now).some(r=>r.secret && key(r)===key(v)))
  // The file fills in the column. Saving stays the same step as for typed values.
  async function applyFile(e:Environment) {
    setBusy(e.id)
    try {
      const {reference,definition,...read} = await post<SavedDefinition & Pick<Environment,'values'|'scales'>>(client,filePath(e,'read'),{text:file!.text})
      const next = entries(read)
      // The file is read against the newest version, which can have other settings than this screen.
      setSnapshot(old=>old && {...old,reference,definition})
      const names = new Set([...fillable(definition),...entries(e),...next].map(key)), secret = new Set(hidden(e,definition).map(key))
      // Only what differs is an edit, so newer values from someone else survive next to it.
      setEdits(all=>({...all,[e.id]:Object.fromEntries([...names].map((k):[string,string|undefined]=>[k,next.find(v=>key(v)===k)?.value])
        .filter(([k,v])=>!secret.has(k) && v!==stored(e,k)))}))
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
      discard(e.id); setOverlap(undefined)
      setSaved(e.name+' values v'+result.version+' saved. Deploy to apply them.')
    } catch (reason) { setFailure({environment:e.id,text:message(reason),conflict:reason instanceof HttpError && reason.status===409}) }
    finally { setBusy('') }
  }
  async function reload(e:Environment,keep=false) {
    setBusy(e.id)
    try {
      const next = await request<Snapshot>(client.root+'/applications'+path)
      // Keep what other columns show. They may hold unsaved edits, or have been saved since this request started.
      setSnapshot(old=>({...next,environments:next.environments.map(n=>n.id===e.id ? n : old?.environments.find(o=>o.id===n.id) ?? n)}))
      setFailure(undefined); setOverlap(undefined)
      if (!keep) return discard(e.id)
      const newest = next.environments.find(n=>n.id===e.id)
      if (!newest) return
      // Their other changes simply join mine. Where both changed the same value, show what mine would replace.
      const theirs = Object.entries(edits[e.id] ?? {}).filter(([k,mine])=>stored(newest,k)!==stored(e,k) && stored(newest,k)!==mine)
        .map(([k])=>({k,value:stored(newest,k)}))
      if (theirs.length) setOverlap({environment:e.id,version:newest.version,theirs})
    } catch (reason) { setFailure({environment:e.id,text:message(reason)}) }
    finally { setBusy('') }
  }
  const opened = environments.find(e=>e.id===file?.environment)
  // An open file replaces its whole column, so typing there at the same time would be lost.
  const locked = (e:Environment) => busy===e.id || opened?.id===e.id
  const overlapping = overlap?.theirs.filter(v=>v.k in (edits[overlap.environment] ?? {})) ?? []
  const failed = environments.find(e=>e.id===failure?.environment)
  return <Panel className="pc-fields pa-values-panel">
    <div>
      <h2>Environment values</h2>
      <p>Settings from version {snapshot.reference.version}. An empty field uses the default. Saving never changes a running deployment.</p>
    </div>
    {failed && <div role="alert" className="notice">{failed.name}: {failure!.text}{' '}
      {failure!.conflict && <button type="button" className="pc-text" disabled={!!busy} onClick={()=>reload(failed,true)}>Reload and keep my changes</button>}{' '}
      <button type="button" className="pc-text" disabled={!!busy} onClick={()=>reload(failed)}>Discard and reload {failed.name}</button></div>}
    {saved && <p role="status">{saved}</p>}
    {overlapping.length>0 && <div role="status" className="notice">Saving {environments.find(e=>e.id===overlap!.environment)?.name} replaces these values of its version {overlap!.version}:
      <ul>{overlapping.map(v=><li key={v.k}>{label(v.k)}: {v.value===undefined ? 'no value' : v.k.endsWith(SIZE) ? sizeText(size(v.value)) : v.value || 'empty text'}</li>)}</ul></div>}
    {environments.filter(e=>lost(e).length>0).map(e=><p role="status" className="notice" key={e.id}>
      The newest version no longer has {lost(e).map(label).join(', ')}, so what you entered for {e.name} can’t be saved.</p>)}
    {opened && <section className="pc-fields" aria-label={'File for '+opened.name}>
      <h3>{opened.name} as a file</h3>
      <CodeFile label={'File for '+opened.name} name={fileName(definition.name,opened.name)} text={file!.text} error={file!.error} busy={!!busy}
        setText={text=>setFile({...file!,text,error:''})}/>
      <div className="pa-actions"><button type="button" className="primary" disabled={!!busy} onClick={()=>applyFile(opened)}>Apply to {opened.name}</button>
        <button type="button" className="secondary" disabled={!!busy} onClick={()=>setFile(undefined)}>{file!.text===file!.opened ? 'Close file' : 'Close without applying'}</button></div>
      {hidden(opened).length>0 && <small>{hidden(opened).map(v=>label(key(v))).join(', ')} became a secret, so its earlier value isn’t in the file.</small>}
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
            <th scope="row"><code>{r.name}</code><small>{r.service}</small>{explained(snapshot.origin,r.service,r.name) && <small>{explained(snapshot.origin,r.service,r.name)}</small>}</th>
            {r.secret ? <td colSpan={environments.length+1}><small>Secret · {r.password ? 'Packboat makes it' : 'Supply it when you deploy'}</small></td> : <>
              <td>{r.value===null ? <small>None</small> : r.value==='' ? <small>{r.address ? 'Public address in Azure' : 'Empty text'}</small> : r.value}</td>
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
