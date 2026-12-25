import { useState } from 'react'
import { request } from '../api'
import { message, post, type Client } from './application'
import type { RuntimeSources } from './registryImage'
import type { Change } from './ConnectionReview'
import { RequirementsImport } from './RequirementsImport'
import { ServiceInputs, type ServiceMetadata } from './ServiceInputs'

type Placement = NonNullable<RuntimeSources['connections']>[number]
type Inspection = {metadata:ServiceMetadata;placements:string[]}
type Candidate = { placement: Placement; path:string; initial:Change }

export function ApplicationImport({client,sources,owner,status}:{client:Client;sources:RuntimeSources;owner:boolean;status:(id:string)=>void}) {
  const [preview,setPreview]=useState<Inspection & {file:File}>()
  const available=sources.connections?.filter(p=>preview?.placements.includes(p.id)) ?? []
  const [busy,wait]=useState(false)
  const [error,fail]=useState('')
  const [candidate,select]=useState<Candidate>()
  async function inspect(file?:File) {
    fail('');setPreview(undefined);select(undefined)
    if (!file) return
    wait(true)
    try {
      if (!file.size || file.size>16384) throw Error('Choose a requirements file up to 16 KiB.')
      const manifest=new TextDecoder('utf-8',{fatal:true,ignoreBOM:true}).decode(await file.arrayBuffer())
      const inspection=await post<Inspection>(client,'/requirements',{manifest})
      setPreview({...inspection,file})
    } catch (reason) {fail(message(reason))}
    finally {wait(false)}
  }
  async function choose(placement:Placement) {
    if (!preview) return
    const path=client.root+'/placements/'+placement.id+'/connection-change'
    wait(true);fail('')
    try {
      const initial=await request<Change>(path)
      if (initial.imageDigest!==preview.metadata.imageDigest) throw Error('This placement expects a different image. Choose a matching placement.')
      if (initial.state!=='import' || initial.options) throw Error('This placement cannot accept a file. Check its current state in Deployments.')
      select({placement,path,initial})
    } catch (reason) {fail(message(reason))}
    finally {wait(false)}
  }
  if (candidate && preview) return <RequirementsImport path={candidate.path} initial={candidate.initial}
    token={client.token} owner={owner} name={candidate.placement.application+' · '+candidate.placement.environment}
    selection={preview} status={()=>status(candidate.placement.id)} reload={()=>select(undefined)}/>
  return <section className="pb-panel pc-fields pc-import" aria-label="Inspect application requirements">
    <label>Requirements file<input className="field" disabled={busy} type="file" accept=".json,application/json"
      onChange={event=>void inspect(event.target.files?.[0])}/></label>
    <p>Open application-requirements.json from a build. Inspecting the file leaves your catalog and deployments unchanged.</p>
    {busy && <p role="status">Checking requirements…</p>}
    {preview && <>
      <ServiceInputs metadata={preview.metadata}/>
      <h2>Deploy to an existing placement</h2>
      {!owner ? <p>Ask a workspace owner to review deployment.</p>
        : !available.length ? <p>No open placement accepts this image. Ask the operator to authorize the image and database for this environment.</p>
        : <div className="pa-actions">{available.map(p=><button key={p.id} className="secondary"
          disabled={busy} onClick={()=>void choose(p)}>{p.application} · {p.environment}</button>)}</div>}
    </>}
    {error && <p role="alert" className="notice">{error}</p>}
  </section>
}
