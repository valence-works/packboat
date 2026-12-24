import { useEffect, useRef, useState } from 'react'
import { EntityIcon } from '../design/Primitives'
import { blank, imageInput, message, post, suggestedName, type Client, type ImageInfo } from './application'
import type { Description, Descriptor, Need, Offer } from './Guidance'
import type { RuntimeSources } from './registryImage'
import type { Setting } from './ServiceInputs'
import './catalog.css'

export const imageDrag = 'application/x-packboat-catalog-image'
export type Catalog = {composer:Description[]; composerRevision:string}

const includes = (entry:Description,q:string) => {
  const d=entry.image
  return [d.name,d.service,d.repository,...d.needs.map(n=>n.name+' '+n.protocol),...d.offers.map(o=>o.protocol),...(d.settings??[]).map(s=>s.title+' '+s.name)]
    .join(' ').toLowerCase().includes(q.trim().toLowerCase())
}
const filtered = (entries:Description[],query:string) => entries.filter(d=>includes(d,query))
  .sort((a,b)=>Number(b.workspace)-Number(a.workspace))
const detail = (d:Descriptor) => [
  d.needs.length ? 'Needs '+d.needs.map(n=>n.protocol).join(', ') : '',
  d.settings?.length ? d.settings.length+' settings' : '',
  d.offers.length ? 'Offers '+[...new Set(d.offers.map(o=>o.protocol))].join(', ') : ''
].filter(Boolean).join(' · ')
const same = (a:Descriptor,b:Descriptor)=>a.registry===b.registry && a.repository===b.repository && a.digest===b.digest

export function Shelf({catalog,open,add,checking}:{catalog:Description[];open:()=>void;add:(d:Description)=>void;checking:boolean}) {
  const [query,filter]=useState('')
  const entries=filtered(catalog,query)
  return <section className="pc-shelf" aria-label="Image shelf">
    <div className="pa-row">
      <button type="button" className="pc-text" onClick={open}>Image catalog</button>
      {catalog.length>4 && <input className="field" type="search" aria-label="Filter images" placeholder="Find an image or protocol" value={query} onChange={e=>filter(e.target.value)}/>}
      <small role="status">{checking?'Checking image…':'Click or drag onto the diagram'}</small>
    </div>
    {!!entries.length && <div className="pc-tiles">{entries.map(({image},i)=>
      <button key={image.service} type="button" draggable={!checking} title={detail(image)} aria-label={image.name}
        onDragStart={e=>{e.dataTransfer.effectAllowed='copy';e.dataTransfer.setData(imageDrag,image.service)}}
        onClick={()=>add(entries[i])}>
        <EntityIcon kind={image.resource?'database':image.needs.length?'deployment':'registry'} size={28}/>
        <span><strong>{image.name}</strong><small>{detail(image)}</small></span>
      </button>)}</div>}
    {!entries.length && <small>{query?'No matching images.':'Open the catalog to describe your first image.'}</small>}
  </section>
}

const text = (value:unknown)=>typeof value==='string'
const strings = (value:unknown)=>Array.isArray(value) && value.every(text)
const fields = (value:unknown,names:string[])=>!!value && typeof value==='object' && Object.keys(value).every(k=>names.includes(k))
function parseDescriptor(raw:string):Descriptor {
  const d=JSON.parse(raw)
  if (!fields(d,['name','service','registry','repository','digest','httpPort','needs','offers','settings']) ||
    ![d.name,d.service,d.registry,d.repository,d.digest].every(text) || !/^sha256:[0-9a-f]{64}$/.test(d.digest) ||
    d.httpPort!=null && !Number.isInteger(d.httpPort) ||
    !Array.isArray(d.needs) || !Array.isArray(d.offers) || d.needs.length>12 || d.offers.length>12 ||
    d.settings!=null && (!Array.isArray(d.settings) || d.settings.length>24 || d.settings.some((s:Setting)=>
      !fields(s,['name','title','type','description','default','required','secret']) || ![s.name,s.title].every(text) ||
      !['integer','string','boolean'].includes(s.type) || s.description!=null&&!text(s.description) ||
      [s.secret,s.required].some(flag=>flag!=null&&typeof flag!=='boolean') ||
      s.default!=null&&(!text(s.default)||s.secret||s.required) || s.secret&&s.type!=='string')) ||
    d.needs.some((n:Need)=>!fields(n,['name','protocol','role','features','host','prefix','shared','port']) ||
      ![n.name,n.protocol,n.role,n.host].every(text) || !strings(n.features) || [n.port,n.prefix,n.shared].some(v=>v!=null&&!text(v))) ||
    d.offers.some((o:Offer)=>!fields(o,['protocol','roles','features','port']) || !text(o.protocol) ||
      !strings(o.roles) || !strings(o.features) || !Number.isInteger(o.port)))
    throw Error('Choose an exported image descriptor without credentials, commands or managed resource settings.')
  return d
}

function download(d:Descriptor) {
  const url=URL.createObjectURL(new Blob([JSON.stringify(d,(_key,value)=>value===null?undefined:value,2)+'\n'],{type:'application/json'}))
  const link=document.createElement('a')
  link.download=d.service+'.json';link.href=url;link.click()
  setTimeout(()=>URL.revokeObjectURL(url),1000)
}

function Tags({label,values,update}:{label:string;values:string[];update:(v:string[])=>void}) {
  return <label>{label}<input className="field" placeholder="Separate with commas" defaultValue={values.join(', ')}
    onChange={e=>update(e.target.value.split(',').map(s=>s.trim()).filter(Boolean))}/></label>
}

function Interfaces({draft,update,info}:{draft:Descriptor;update:(value:Descriptor)=>void;info:ImageInfo}) {
  const {needs,offers,settings=[]}=draft
  const setting=(index:number,patch:Partial<Setting>)=>update({...draft,settings:settings.map((s,i)=>i===index?{...s,...patch}:s)})
  const [generation,reset]=useState(0)
  const changeNeed=(i:number,patch:Partial<Need>)=>update({...draft,needs:needs.map((n,j)=>j===i?{...n,...patch}:n)})
  const changeOffer=(i:number,patch:Partial<Offer>)=>update({...draft,offers:offers.map((o,j)=>j===i?{...o,...patch}:o)})
  return <>
    <div className="pc-two">
      <label>Display name<input className="field" value={draft.name} onChange={e=>update({...draft,name:e.target.value})}/></label>
      <label>Service identifier<input className="field" value={draft.service} onChange={e=>update({...draft,service:e.target.value})}/></label>
    </div>
    <label>Local HTTP port (optional)<input className="field" type="number" min="1" max="65535" list="catalog-ports"
      placeholder="Private by default" value={draft.httpPort??''} onChange={e=>update({...draft,httpPort:e.target.value?Number(e.target.value):undefined})}/></label>
    <datalist id="catalog-ports">{info.ports.map(port=><option key={port} value={port}/>)}</datalist>
    <datalist id="catalog-variables">{info.variables.map(name=><option key={name}>{name}</option>)}</datalist>
    <small>Describe the interfaces supported by the image. Enter variable names only. Supply credentials at deployment.</small>
    {needs.map((n,i)=><fieldset className="pc-fields pc-interface" key={generation+'-n'+i}>
      <legend>Requirement {i+1}</legend>
      <div className="pc-two">
        <label>Requirement name<input className="field" value={n.name} onChange={e=>changeNeed(i,{name:e.target.value})}/></label>
        <label>Connection type<select className="field" value={n.prefix==null?'endpoint':'database'} onChange={e=>changeNeed(i,
          e.target.value==='database'?{prefix:'DB_',host:'DB_HOST',port:undefined,shared:undefined,role:'read-write'}:
          {prefix:undefined,host:'',port:'',role:''})}>
          <option value="endpoint">Host and port</option><option value="database">Managed database</option></select></label>
        <label>Protocol<input className="field" value={n.protocol} onChange={e=>changeNeed(i,{protocol:e.target.value})}/></label>
        <label>Role<input className="field" value={n.role} onChange={e=>changeNeed(i,{role:e.target.value})}/></label>
        {n.prefix!=null?<label>Variable prefix<input className="field" value={n.prefix}
          onChange={e=>changeNeed(i,{prefix:e.target.value,host:e.target.value+'HOST'})}/></label>:<>
          <label>Host variable<input className="field" list="catalog-variables" value={n.host} onChange={e=>changeNeed(i,{host:e.target.value})}/></label>
          <label>Port variable<input className="field" list="catalog-variables" value={n.port??''} onChange={e=>changeNeed(i,{port:e.target.value})}/></label>
          <label>Shared connection (optional)<input className="field" value={n.shared??''} onChange={e=>changeNeed(i,{shared:e.target.value||undefined})}/></label>
        </>}
        <Tags label="Required features" values={n.features} update={features=>changeNeed(i,{features})}/>
      </div>
      {n.prefix!=null && <code>{['HOST','USER','PASSWORD','DATABASE'].map(k=>n.prefix+k).join(' · ')}</code>}
      <button type="button" className="pc-text" onClick={()=>{reset(generation+1);update({...draft,needs:needs.filter((_,j)=>i!==j)})}}>Remove requirement</button>
    </fieldset>)}
    {offers.map((o,i)=><fieldset className="pc-fields pc-interface" key={generation+'-o'+i}>
      <legend>Offer {i+1}</legend>
      <div className="pc-two">
        <label>Protocol<input className="field" value={o.protocol} onChange={e=>changeOffer(i,{protocol:e.target.value})}/></label>
        <label>Internal port<input className="field" type="number" list="catalog-ports" min="1" max="65535" value={o.port||''} onChange={e=>changeOffer(i,{port:Number(e.target.value)})}/></label>
        <Tags label="Supported roles" values={o.roles} update={roles=>changeOffer(i,{roles})}/>
        <Tags label="Offered features" values={o.features} update={features=>changeOffer(i,{features})}/>
      </div>
      <button type="button" className="pc-text" onClick={()=>{reset(generation+1);update({...draft,offers:offers.filter((_,j)=>i!==j)})}}>Remove offer</button>
    </fieldset>)}
    {settings.map((s,i)=><fieldset key={i} className="pc-fields pc-interface">
      <legend>Setting {i+1}</legend>
      <div className="pc-two">
        <label>Label<input className="field" value={s.title} maxLength={100} onChange={e=>setting(i,{title:e.target.value})}/></label>
        <label>Environment variable<input className="field" list="catalog-variables" value={s.name} onChange={e=>setting(i,{name:e.target.value})}/></label>
        <label>Type<select className="field" value={s.secret?'secret':s.type} onChange={e=>{
          const secret=e.target.value==='secret'
          setting(i,{type:secret?'string':e.target.value as Setting['type'],secret,default:undefined})
        }}>
          <option value="string">Text</option><option value="integer">Integer</option>
          <option value="boolean">Boolean</option><option value="secret">Secret</option>
        </select></label>
        <label className="pa-check"><input type="checkbox" checked={!!s.required}
          onChange={e=>setting(i,{required:e.target.checked,default:undefined})}/>Required</label>
      </div>
      <label>Description<input className="field" maxLength={320} value={s.description??''} onChange={e=>setting(i,{description:e.target.value})}/></label>
      {!s.secret && !s.required && <label>Image default<input className="field" placeholder={s.type==='boolean'?'true or false':'Optional'}
        value={s.default??''} onChange={e=>setting(i,{default:e.target.value||undefined})}/>
        <small>Document the image’s own default. Packboat sends a value only when overridden.</small></label>}
      <button type="button" className="pc-text" onClick={()=>update({...draft,settings:settings.filter((_,idx)=>idx!==i)})}>Remove setting</button>
    </fieldset>)}
    <div className="pa-actions">
      <button type="button" className="secondary" disabled={settings.length>=24}
        onClick={()=>update({...draft,settings:[...settings,{name:'',title:'',type:'string'}]})}>Add setting</button>
      <button type="button" className="secondary" disabled={needs.length>=12}
        onClick={()=>update({...draft,needs:[...needs,{name:'',protocol:'',role:'',host:'',port:'',features:[]}]})}>Add requirement</button>
      <button type="button" className="secondary" disabled={offers.length>=12}
        onClick={()=>update({...draft,offers:[...offers,{protocol:'',roles:[],features:[],port:info.ports.find(p=>!offers.some(o=>o.port===p))??0}]})}>Add offer</button>
    </div>
  </>
}

export function ImageCatalog({sources,client,owner,close,changed,add}:{
  sources:RuntimeSources;client:Client;owner:boolean;close:()=>void;changed:(v:Catalog)=>void;add:(d:Description)=>void
}) {
  const dialog=useRef<HTMLDialogElement>(null)
  const upload=useRef<HTMLInputElement>(null)
  const [query,filter]=useState('')
  const [editing,edit]=useState(false)
  const [sourceId,source]=useState(sources.sources[0].id)
  const [reference,ref]=useState('')
  const [initial,load]=useState<Descriptor>()
  const [draft,update]=useState<Descriptor>()
  const [info,inspected]=useState<ImageInfo>()
  const [busy,wait]=useState(false)
  const [error,fail]=useState('')
  const [notice,notify]=useState('')
  const entries=sources.composer??[]
  const found=filtered(entries,query)
  const current=draft && entries.find(d=>same(d.image,draft))
  useEffect(()=>{const el=dialog.current!;el.showModal();return ()=>el.close()},[])
  useEffect(()=>{dialog.current?.scrollTo(0,0)},[editing,info])
  useEffect(()=>{if(error) dialog.current?.querySelector('[role=alert]')?.scrollIntoView({block:'nearest'})},[error])
  function open(image?:Descriptor) {
    const s=image && sources.sources.find(s=>s.registry===image.registry &&
      (!s.namespace || image.repository===s.namespace || image.repository.startsWith(s.namespace+'/')))
    source(s?.id??sources.sources[0].id);ref(image?(s?image.repository+'@'+image.digest:''):'')
    edit(true);fail('');notify('');load(image);update(undefined);inspected(undefined)
  }
  async function importFile(file:File) {
    try {
      if (file.size>65536) throw Error('Select a descriptor up to 64 KB.')
      open(parseDescriptor(await file.text()))
    } catch (reason) {fail(reason instanceof SyntaxError?'Choose a valid JSON descriptor.':message(reason))}
  }
  async function inspect() {
    wait(true);fail('')
    try {
      const row={...blank(sourceId),image:reference}
      const result=await post<ImageInfo>(client,'/inspect',imageInput(row,sources.sources))
      const {registry,repository,sourceDigest:digest}=result.source
      if (initial && initial.digest!==digest) throw Error('This digest differs from the imported image. Inspect an identical copy or start a new descriptor.')
      const id=suggestedName(repository)
      const existing=entries.find(d=>same(d.image,{...d.image,registry,repository,digest}))
      if (existing && !existing.workspace) throw Error('This image is already described by the operator.')
      update({...(initial??existing?.image??{name:id,service:id,needs:[],offers:[]}),registry,repository,digest})
      inspected(result)
    } catch (reason) {fail(message(reason))}
    finally {wait(false)}
  }
  async function save() {
    wait(true);fail('')
    try {
      const next=await post<Catalog>(client,'/descriptors',{sourceId,revision:sources.composerRevision,image:draft,replace:!!current})
      changed(next);edit(false);filter('');notify('Saved '+draft!.name+' to this workspace.')
    } catch (reason) {fail(message(reason))}
    finally {wait(false)}
  }
  return <dialog ref={dialog} className="pc-library" aria-label="Image catalog" onCancel={e=>{e.preventDefault();if(!busy) close()}}>
    <fieldset className="pc-fields" disabled={busy}>
      <div className="pa-row"><h2>{editing?'Describe image':'Image catalog'}</h2>
        <button type="button" className="secondary" onClick={close}>Close</button></div>
      {!editing ? <>
        <small>Descriptions are pinned to an exact image. They can come from the operator or a workspace owner.</small>
        <div className="pa-actions">
          <input type="search" className="field" aria-label="Search catalog" placeholder="Find an image or protocol" value={query} onChange={e=>filter(e.target.value)}/>
          {owner && <><button type="button" className="primary" onClick={()=>open()}>Describe image</button>
            <input ref={upload} type="file" accept=".json,application/json" hidden aria-label="Descriptor file" onChange={e=>{
              const file=e.target.files?.[0];e.target.value='';if (file) void importFile(file)
            }}/>
            <button type="button" className="secondary" onClick={()=>upload.current?.click()}>Import descriptor</button></>}
        </div>
        {notice && <small role="status">{notice}</small>}
        {!found.length && <p>{query?'No matching descriptions.':'No descriptions yet. You can still add an image manually.'}</p>}
        {found.map(d=><section className="pc-library-row" key={d.image.service} aria-label={d.image.name}>
          <div className="pa-row"><strong>{d.image.name}</strong><small>{d.workspace?'Workspace':'Operator'} · {d.image.digest.slice(7,19)}</small></div>
          <small>{detail(d.image)}</small>
          <details><summary>Image and interfaces</summary>
            <code>{d.image.registry}/{d.image.repository}@{d.image.digest}</code>
            {d.metadata.settings.map(s=><p key={s.name}>{s.title} · {s.name} · {s.secret?'Secret':s.type}{s.required && ' · Required'}</p>)}
            {d.image.needs.map(n=><p key={n.host}>Needs {n.name} · {[n.protocol,n.role,...n.features].join(' · ')} · {n.prefix!=null?n.prefix+'*':n.host+' + '+n.port}</p>)}
            {d.image.offers.map(o=><p key={o.port}>Offers {[o.protocol,o.port,...o.roles,...o.features].join(' · ')}</p>)}
          </details>
          <div className="pa-actions">
            <button type="button" className="secondary" onClick={()=>{close();add(d)}}>Add to canvas</button>
            {owner && d.workspace && <button type="button" className="pc-text" onClick={()=>open(d.image)}>Edit descriptor</button>}
            {!d.image.resource && <button type="button" className="pc-text" onClick={()=>download(d.image)}>Export descriptor</button>}
          </div>
        </section>)}
      </> : <>
        {!info || !draft ? <>
          {initial && <div className="pc-info">Review {initial.name} · {detail(initial)}<code>{initial.digest}</code>
            Select the same image in an authorized registry.</div>}
          <label>Registry<select className="field" value={sourceId} onChange={e=>{source(e.target.value);ref('')}}>
            {sources.sources.map(s=><option value={s.id} key={s.id}>{s.name}</option>)}</select></label>
          <label>Image reference<input className="field" placeholder="repository:tag or repository@sha256:…" value={reference} onChange={e=>ref(e.target.value)}/></label>
          <button type="button" className="primary" disabled={!reference.trim()} onClick={inspect}>{busy?'Inspecting…':'Inspect image'}</button>
        </> : <>
          <div className="pc-info"><strong>{draft.registry}/{draft.repository}</strong><code>{draft.digest}</code>
            <small>{info.source.platform} · Ports {info.ports.join(', ')||'none declared'} · Variables {info.variables.join(', ')||'none declared'}</small></div>
          <Interfaces draft={draft} update={update} info={info}/>
          {current && <small>This replaces {current.image.name} in this workspace. Review open deployment plans again.</small>}
          <button type="button" className="primary" disabled={!draft.needs.length&&!draft.offers.length&&!draft.settings?.length} onClick={save}>
            {busy?'Saving…':current?'Replace descriptor':'Save descriptor'}</button>
        </>}
        <button type="button" className="pc-text" onClick={()=>{edit(false);fail('')}}>Cancel</button>
      </>}
      {error && <div className="notice" role="alert">{error}</div>}
    </fieldset>
  </dialog>
}
