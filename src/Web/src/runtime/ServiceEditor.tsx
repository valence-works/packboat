import { useRef, useState } from 'react'
import { Icon } from '../design/Icon'
import { ServiceInputs, type ServiceMetadata, type Setting } from './ServiceInputs'
import { imageInput, message, post, suggestedName, type Client, type Draft, type ImageInfo, type SecretOption, type Variable } from './application'
import type { RegistrySource } from './registryImage'

const sensitive = (name:string) => /password|secret|token|key|credential/i.test(name)

export function ServiceEditor({metadata, client, sources, draft, change, remove, locked, connect, cluster, deploymentOnly, designOnly, savable, about, grants=[]}: {
  /** What the template of the application says about a secret. */
  about?:(name:string)=>string | undefined
  savable?:boolean
  designOnly?:boolean
  deploymentOnly?:boolean; metadata?:ServiceMetadata; grants?:SecretOption[]
  cluster?: boolean
  client: Client; sources: RegistrySource[]; draft: Draft; change: (patch:Partial<Draft>) => void
  remove?: () => void; locked?: boolean; connect?: () => void
}) {
  const [loading,setLoading] = useState(false)
  const [error,setError] = useState('')
  const [nameError,setNameError] = useState('')
  const [cleared,setCleared] = useState(false)
  const before = useRef('')
  // Ask for an image only when there is none yet. Afterwards it is a detail.
  const [manual] = useState(!draft.info && !draft.pin)
  const source = sources.find(s => s.id === draft.sourceId)
  const info = draft.info
  const scope = designOnly ? '' : cluster ? 'Internal ' : 'Local '
  const declared = metadata?.settings ?? []
  const addressed = draft.variables.findIndex(v => v.address)
  const receivers = draft.variables.map((v,i) => ({v,i})).filter(({v}) => v.name && !v.secret)
  const suggestions = info?.variables.filter(name => !declared.some(s=>s.name===name) && !draft.variables.some(v => v.name === name)) ?? []
  function imageChanged(image:string, sourceId = draft.sourceId) {
    setError('')
    if (draft.variables.some(v => v.secret && v.value)) setCleared(true)
    const automatic = !draft.service || draft.service === suggestedName(draft.image)
    change({image, sourceId, info:undefined,pin:undefined, service:automatic ? suggestedName(image) : draft.service,
      variables:draft.variables.map(v => v.secret ? {...v,value:'',grant:undefined,pin:undefined} : v)})
  }
  async function inspect() {
    setLoading(true)
    setError('')
    try {
      const result = await post<ImageInfo>(client, '/inspect', imageInput(draft, sources))
      change({ info:result, service:draft.service || suggestedName(draft.image), port:draft.port || String(result.ports[0] ?? '') })
    } catch (reason) { setError(message(reason)) }
    finally { setLoading(false) }
  }
  function edit(index:number, patch:Partial<Variable>) {
    change({ variables:draft.variables.map((v,i) => i === index ? {...v,...(v.grant && ('name' in patch || 'secret' in patch) ? {grant:undefined,pin:undefined,value:''} : {}),...patch} : v) })
  }
  function variable(name = '') {
    change({variables:[...draft.variables,{name,value:'',secret:sensitive(name)}]})
  }
  function secretSource(v:Variable,i:number) {
    return v.secret && (v.grant || grants.some(g=>g.service===draft.service && g.variable===v.name)) &&
            <label>Secret source for {v.name}<select className="field" value={v.grant ? v.grant+':'+(v.pin ?? 'follow'):''}
              onChange={e=>{
                const [grant,version]=e.target.value.split(':')
                edit(i,{grant:grant || undefined,pin:version && version!=='follow'?Number(version):undefined,value:''})
              }}>
              <option value="">Enter once</option>
              {grants.filter(g=>g.service===draft.service && g.variable===v.name).flatMap(g=>[
                g.following && <option key={g.id} value={g.id+':follow'}>Follow {g.name} · v{g.current}</option>,
                ...g.versions.map(n=><option key={g.id+n} value={g.id+':'+n}>Pin {g.name} · v{n}</option>)])}
              {v.grant && !grants.some(g=>g.id===v.grant && g.service===draft.service && g.variable===v.name) &&
                <option disabled value={v.grant+':'+(v.pin ?? 'follow')}>Unavailable · choose again</option>}
            </select></label>
  }
  function made(v:Variable,i:number) {
    return <div className="pc-inline"><small>Packboat makes it · {v.password}</small>
      <button type="button" className="pc-text" aria-label={'Enter '+v.name+' yourself'} onClick={()=>edit(i,{password:undefined,value:''})}>Enter it yourself</button></div>
  }
  function settingInput(s:Setting) {
    const index=draft.variables.findIndex(v=>v.name===s.name)
    const v=draft.variables[index]
    const conflict=v && v.secret!==!!s.secret
    const reset=()=>change({variables:draft.variables.filter((_,i)=>i!==index)})
    const set=(value:string)=>v ? edit(index,{value}) :
      change({variables:[...draft.variables,{name:s.name,secret:!!s.secret,value}]})
    const fallback=s.default==null?'Use image default':'Image default · '+JSON.stringify(s.default)
    return <div key={s.name} className="pc-setting">
      <div className="pa-row"><strong>{s.title}</strong>
        {v && <button type="button" className="pc-text" aria-label={'Reset '+s.title} onClick={reset}>Reset</button>}</div>
      {s.description && <span>{s.description}</span>}
      <small>{[s.name,s.secret?'Secret':s.type,s.required?'Required':'Optional',v && 'Override'].filter(Boolean).join(' · ')}</small>
      {conflict ? <p role="alert">This input’s protection changed. Reset it and enter a new value.</p>
        : v?.password ? made(v,index) : <>
          {v && secretSource(v,index)}
          {!s.secret && (savable || v?.perEnvironment) && <label className="pa-check"><input type="checkbox" aria-label={'Set '+s.title+' per environment'} checked={!!v?.perEnvironment} onChange={e=>
            !e.target.checked ? reset() : v ? edit(index,{value:'',perEnvironment:true,address:undefined}) :
              change({variables:[...draft.variables,{name:s.name,secret:false,value:'',perEnvironment:true}]})}/>Set per environment</label>}
          {v?.perEnvironment ? null : designOnly && s.secret ? v && <small>Supply this value when you deploy.</small> : !v?.grant && (s.type==='boolean' ? <select className="field" aria-label={s.title} value={v?.value??''}
            onChange={e=>e.target.value?set(e.target.value):reset()}>
            <option value="">{s.required?'Choose a value':fallback}</option>
            <option value="true">True</option><option value="false">False</option>
          </select> : <input className="field" type={s.secret?'password':s.type==='integer'?'number':'text'}
            autoComplete="new-password" aria-label={s.title} placeholder={v?.address ? 'Public address in Azure' : s.required ? 'Required' : fallback}
            value={v?.value??''} onChange={e=>set(e.target.value)}/>)}
          {s.secret && !v && <button type="button" className="pc-text" onClick={()=>set('')}>Supply {s.title} at deployment</button>}
          {v && !s.secret && !v.perEnvironment && !v.address && v.value==='' && <small>Empty override. Reset to omit this variable.</small>}
        </>}
    </div>
  }
  const image = <>
        <label>Registry<select className="field" value={draft.sourceId} onChange={e => imageChanged('',e.target.value)}>
          {!source && <option value="">Choose an authorized registry</option>}
          {sources.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <div className="pc-inline"><label>Image<input className="field" placeholder="team/image:tag" value={draft.image}
          onChange={e => imageChanged(e.target.value)}
          onKeyDown={e => {if (e.key === 'Enter' && draft.image) {e.preventDefault(); void inspect()}}}/></label>
          <button type="button" className="secondary" disabled={!draft.image.trim()} onClick={inspect}>{loading ? 'Checking…' : 'Inspect'}</button></div>
        {!draft.pin && !info && <small>{source?.registry}{source?.namespace && '/'+source.namespace} · Defaults to latest. Inspect to discover settings.</small>}
        {error && <div role="alert" className="notice">{error}</div>}
        {cleared && <small role="status">Changing the image cleared secret values. Re-enter them for this image.</small>}
        {draft.pin && !info && <details><summary>Pinned image · {draft.pin.digest.slice(7,19)}</summary>
          <code>{draft.pin.registry}/{draft.pin.repository}@{draft.pin.digest}</code></details>}
        {info && <div className="pc-info" role="status"><strong>{info.source.platform}</strong> · {info.variables.length} variable{info.variables.length !== 1 && 's'} · {info.ports.length} TCP port{info.ports.length !== 1 && 's'} · {info.volumes.length} mount{info.volumes.length !== 1 && 's'}
          <code>{info.source.digest.slice(0,19)}…</code></div>}
  </>
  if (deploymentOnly) return <section className="pc-fields pa-input-group">
    <h3>{draft.service}</h3>
    {draft.variables.map((v,i)=>{
      if (!v.secret || v.password) return null
      const setting=declared.find(s=>s.name===v.name && s.secret)
      return <div key={v.name} className="pc-fields">
        {secretSource(v,i)}
        {!v.grant && <label>{setting?.title ?? v.name}
          <input className="field" placeholder="Enter secret" aria-label={setting?.title ?? v.name} type="password" autoComplete="new-password"
            value={v.value} onChange={e=>edit(i,{value:e.target.value})}/>
          {setting ? <small>{v.name}{setting.description && ' · '+setting.description}</small> : about?.(v.name) && <small>{about(v.name)}</small>}
        </label>}
      </div>
    })}
    {draft.mount && <label>Volume name<input className="field" aria-label="Volume name" value={draft.volume} onChange={e=>change({volume:e.target.value})}/>
      <small>Mounted at {draft.mount}. The volume remains after removal.</small></label>}
  </section>
  return <section className="pc-fields">
    <div className="pa-row"><h3>{draft.launchId ? 'Existing service' : manual ? 'Container image' : draft.service || 'Service'}</h3>
      {remove && <button type="button" className="pb-tool" aria-label="Remove service" title="Remove service" onClick={remove}><Icon name="remove"/></button>}</div>
    {draft.launchId ? <><strong>{draft.service}</strong><code>{draft.image}</code>
      <p>{locked ? 'This service keeps its current settings and ownership.' : 'This service stays running and shared. Removing the application will leave it in place.'}</p></> : <>
      {metadata && <details className="pc-description">
        <summary>{metadata.name} · {metadata.origin}</summary>
        <ServiceInputs metadata={metadata}/>
      </details>}
      {declared.length>0 && <section className="pc-fields pc-divider" aria-label="Application settings">
        <h3>Settings</h3>{declared.map(settingInput)}
      </section>}
      <fieldset disabled={loading} className="pc-fields">
        {declared.length>0 && <h3>Name and access</h3>}
        {manual && image}
        <label>Service name<input className="field" value={draft.service} maxLength={48} placeholder="web" onChange={e => change({service:e.target.value})}/></label>
        <div className="pc-two"><label>Access<select value={draft.endpoint} className="field" onChange={e => change({endpoint:e.target.value as Draft['endpoint']})}>
          <option value="none">Private</option><option value="http">{scope}HTTP</option><option value="tcp">{scope}TCP</option>
        </select></label>
        {draft.endpoint !== 'none' && <label>Container port<input className="field" type="number" min="1" max="65535" value={draft.port} onChange={e => change({port:e.target.value})}/></label>}</div>
        {!!info?.ports.length && <div className="pc-tags"><small>Exposed TCP</small>{info.ports.map(port =>
          <button key={port} type="button" onClick={() => change({port:String(port),endpoint:draft.endpoint === 'none' ? 'tcp' : draft.endpoint})}>{port}</button>)}</div>}
        {draft.endpoint === 'http' && <div className="pc-two">
          <label>Open path<input className="field" value={draft.path} onChange={e => change({path:e.target.value})}/></label>
          <label>Readiness path<input className="field" placeholder="Optional" value={draft.check} onChange={e => change({check:e.target.value})}/></label>
        </div>}
        {(addressed >= 0 || draft.endpoint === 'http' && savable && receivers.length > 0) && <label>Setting that gets the public address
          <select className="field" value={addressed < 0 ? '' : addressed} onChange={e => change({variables:draft.variables.map((v,i) =>
            String(i) === e.target.value ? {...v,address:true,perEnvironment:undefined} : {...v,address:undefined})})}>
            <option value="">None</option>{receivers.map(({v,i}) => <option key={i} value={i}>{v.name}</option>)}</select></label>}
        {addressed >= 0 && <small>Packboat fills it in when you deploy to Azure, as long as its value is empty.</small>}
        <small>{cluster ? 'Kubernetes uses internal addresses. This does not open a public port.' :
          designOnly ? draft.endpoint === 'none' ? 'Only other services in this application can reach this container.' :
            'The deployment target assigns the public address.' :
          draft.endpoint === 'none' ? 'Only services on the workspace network can reach this container.' :
          'Docker chooses a free loopback port.' + (draft.check && draft.endpoint === 'http' ? ' Packboat checks this path with HTTP GET.' : '')}</small>
      </fieldset>
      <section className="pc-fields pc-divider">
        <div className="pa-row"><h3>Variables{draft.variables.length>0 && <small> {draft.variables.length}</small>}</h3>
          <button type="button" className="pc-text" onClick={() => variable()}>+ Add variable</button></div>
        {!draft.variables.length && <small>The image uses its own defaults. Add a variable to change one.</small>}
        {!!suggestions.length && <details><summary>Image variables ({suggestions.length})</summary>
          <div className="pc-tags">{suggestions.map(key => <button key={key} type="button" onClick={() => variable(key)}>+ {key}</button>)}</div>
        </details>}
        {draft.variables.map((v,i) => !declared.some(s=>s.name===v.name) && <div className="pc-variable" key={i}>
          <textarea className="field" rows={1} aria-label={'Variable name '+(i+1)} placeholder="NAME" spellCheck={false} value={v.name} onChange={e => {
            const name=e.target.value.replace(/\s/g,'')
            if (declared.some(s=>s.name===name)) {setNameError('Use the declared setting for '+name+'.');return}
            setNameError(''); edit(i,{name,...(!v.secret && sensitive(name) ? {secret:true,perEnvironment:undefined,address:undefined} : {})})
          }}/>
          <div className="pc-variable-value">
            {v.password ? made(v,i) : v.perEnvironment ? <small>Each environment supplies a value</small> : designOnly && v.secret ? <small>Supply at deployment</small> : v.grant ? <small>Uses a shared secret</small> :
              <input className="field" aria-label={'Variable value '+(i+1)} placeholder={v.secret ? 'Secret' : v.address ? 'Public address in Azure' : 'Value'} autoComplete="new-password" type={v.secret ? 'password' : 'text'}
                title={v.secret ? undefined : v.value} value={v.value} onChange={e => edit(i,{value:e.target.value})}/>}
          </div>
          <div className="pc-variable-kind">
            {!v.secret && (savable || v.perEnvironment) && <label className="pb-tool" title="Set per environment"><input type="checkbox" checked={!!v.perEnvironment}
              onChange={e => edit(i,{value:'',perEnvironment:e.target.checked || undefined,address:undefined})}/><Icon name="environments"/><span className="sr-only">Set per environment</span></label>}
            <label className="pb-tool" title="Secret"><input type="checkbox" checked={v.secret} onChange={e => edit(i,{secret:e.target.checked,perEnvironment:undefined,password:undefined,address:undefined})}/><Icon name="secret"/><span className="sr-only">Secret</span></label>
            <button type="button" className="pb-tool" aria-label={'Remove variable '+(i+1)} title="Remove variable" onClick={() => {setNameError('');change({variables:draft.variables.filter((_,idx) => i !== idx)})}}><Icon name="close" size={15}/></button>
          </div>
          {secretSource(v,i)}
        </div>)}
        {nameError && <div role="alert" className="notice">{nameError}</div>}
        {connect && <button type="button" className="secondary" onClick={connect}>Connect to a service</button>}
      </section>
      <h3 className="pc-divider">Advanced</h3>
      {!manual && <details><summary>Container image</summary><fieldset disabled={loading} className="pc-fields">{image}</fieldset></details>}
      {draft.mount && !draft.volume && !designOnly && <small role="status">Choose a volume for {draft.mount} before deployment.</small>}
      <details><summary>Persistent storage{draft.volume && ' · '+draft.volume}</summary>
        <div className="pc-fields"><small>{designOnly ? 'Keep files in this path. Choose the volume when you deploy.' : 'Mount a named volume. It survives removal of the application.'}</small>
          {!designOnly && <label>Volume name<input className="field" aria-label="Volume name" value={draft.volume} placeholder="app-data" onChange={e => change({volume:e.target.value})}/></label>}
          <label>Mount path<input className="field" value={draft.mount} placeholder="/data" onChange={e => change({mount:e.target.value})}/></label>
          {!!info?.volumes.length && <div className="pc-tags">{info.volumes.map(path => <button type="button" key={path} onClick={() => change({mount:path,volume:designOnly ? '' : draft.volume || draft.service+'-data'})}>{path}</button>)}</div>}
        </div>
      </details>
      <details><summary>Start command, restart policy and user</summary>
        <label>Start command<textarea className="field" rows={3} spellCheck={false} placeholder="Image default" onFocus={e => { before.current = e.target.value }} value={draft.command?.join('\n') ?? ''}
          onChange={e => change({command:e.target.value ? e.target.value.split('\n') : null})}
          onBlur={e => {
            // Take away the empty lines somebody left at the end. Empty parts of the same command stay.
            const text = e.target.value, parts = text.replace(/\n+$/,'').split('\n'), old = before.current.replace(/\n+$/,'').split('\n')
            const kept = parts.at(-1) === old.at(-1) || parts.length === old.length && parts[0] === old[0] ? before.current.match(/\n*$/)![0].length : 0
            if (text.endsWith('\n') && text !== before.current) change({command:text.trim() ? [...parts,...text.split('\n').slice(parts.length,parts.length+kept)] : null})
          }}/>
          <small>One part per line, such as “sh”, “-c” and the script. It replaces what the image starts with, but not its entrypoint. Everybody here can read it, so only name secrets.</small></label>
        <div className="pc-two"><label>Restart<select className="field" value={draft.restart} onChange={e => change({restart:e.target.value})}>
          <option value="no">Never</option><option value="on-failure">On failure</option><option value="unless-stopped">Unless stopped</option></select></label>
          <label>Container user<input className="field" placeholder="Image default" value={draft.user} onChange={e => change({user:e.target.value})}/></label></div>
      </details>
    </>}
  </section>
}
