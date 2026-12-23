import { useState } from 'react'
import { imageInput, message, post, suggestedName, type Client, type Draft, type ImageInfo, type SecretOption, type Variable } from './application'
import type { RegistrySource } from './registryImage'

const sensitive = (name:string) => /password|secret|token|key|credential/i.test(name)

export function ServiceEditor({client, sources, draft, change, remove, locked, connect, cluster, grants=[]}: {
  grants?:SecretOption[]
  cluster?: boolean
  client: Client; sources: RegistrySource[]; draft: Draft; change: (patch:Partial<Draft>) => void
  remove?: () => void; locked?: boolean; connect?: () => void
}) {
  const [loading,setLoading] = useState(false)
  const [error,setError] = useState('')
  const [cleared,setCleared] = useState(false)
  const source = sources.find(s => s.id === draft.sourceId)
  const info = draft.info
  const suggestions = info?.variables.filter(name => !draft.variables.some(v => v.name === name)) ?? []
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
  return <section className="pc-fields">
    <div className="pa-row"><h3>{draft.launchId ? 'Existing service' : 'Container image'}</h3>
      {remove && <button type="button" className="pc-text" onClick={remove}>Remove service</button>}</div>
    {draft.launchId ? <><strong>{draft.service}</strong><code>{draft.image}</code>
      <p>{locked ? 'This service keeps its current settings and ownership.' : 'This service stays running and shared. Removing the application will leave it in place.'}</p></> : <>
      <fieldset disabled={loading} className="pc-fields">
        <label>Registry<select className="field" value={draft.sourceId} onChange={e => imageChanged('',e.target.value)}>
          {!source && <option value="">Choose an authorized registry</option>}
          {sources.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <div className="pc-inline"><label>Image<input className="field" placeholder="team/image:tag" value={draft.image}
          onChange={e => imageChanged(e.target.value)}
          onKeyDown={e => {if (e.key === 'Enter' && draft.image) {e.preventDefault(); void inspect()}}}/></label>
          <button type="button" className="secondary" disabled={!draft.image.trim()} onClick={inspect}>{loading ? 'Checking…' : 'Inspect'}</button></div>
        {!draft.pin && <small>{source?.registry}{source?.namespace && '/'+source.namespace} · Defaults to latest. Inspect to discover settings.</small>}
        {error && <div role="alert" className="notice">{error}</div>}
        {cleared && <small role="status">Changing the image cleared secret values. Re-enter them for this image.</small>}
        {draft.pin && !info && <details><summary>Pinned image · {draft.pin.digest.slice(7,19)}</summary>
          <code>{draft.pin.registry}/{draft.pin.repository}@{draft.pin.digest}</code></details>}
        {info && <div className="pc-info" role="status"><strong>{info.source.platform}</strong> · {info.variables.length} variable{info.variables.length !== 1 && 's'} · {info.ports.length} TCP port{info.ports.length !== 1 && 's'} · {info.volumes.length} mount{info.volumes.length !== 1 && 's'}
          <code>{info.source.digest.slice(0,19)}…</code></div>}
        <label>Service name<input className="field" value={draft.service} maxLength={48} placeholder="web" onChange={e => change({service:e.target.value})}/></label>
        <div className="pc-two"><label>Access<select value={draft.endpoint} className="field" onChange={e => change({endpoint:e.target.value as Draft['endpoint']})}>
          <option value="none">Private</option><option value="http">{cluster ? 'Internal' : 'Local'} HTTP</option><option value="tcp">{cluster ? 'Internal' : 'Local'} TCP</option>
        </select></label>
        {draft.endpoint !== 'none' && <label>Container port<input className="field" type="number" min="1" max="65535" value={draft.port} onChange={e => change({port:e.target.value})}/></label>}</div>
        {!!info?.ports.length && <div className="pc-tags"><small>Exposed TCP</small>{info.ports.map(port =>
          <button key={port} type="button" onClick={() => change({port:String(port),endpoint:draft.endpoint === 'none' ? 'tcp' : draft.endpoint})}>{port}</button>)}</div>}
        {draft.endpoint === 'http' && <div className="pc-two">
          <label>Open path<input className="field" value={draft.path} onChange={e => change({path:e.target.value})}/></label>
          <label>Readiness path<input className="field" placeholder="Optional" value={draft.check} onChange={e => change({check:e.target.value})}/></label>
        </div>}
        <small>{cluster ? 'Kubernetes uses internal addresses. This does not open a public port.' :
          draft.endpoint === 'none' ? 'Only services on the workspace network can reach this container.' :
          'Docker chooses a free loopback port.' + (draft.check && draft.endpoint === 'http' ? ' Packboat checks this path with HTTP GET.' : '')}</small>
      </fieldset>
      <section className="pc-fields pc-divider">
        <div className="pa-row"><h3>Environment</h3><button type="button" className="pc-text" onClick={() => variable()}>+ Add variable</button></div>
        <small>Leave image defaults untouched or add overrides. Secrets stay hidden in reviews and receipts.</small>
        {!!suggestions.length && <details><summary>Image variables ({suggestions.length})</summary>
          <div className="pc-tags">{suggestions.map(key => <button key={key} type="button" onClick={() => variable(key)}>+ {key}</button>)}</div>
        </details>}
        {draft.variables.map((v,i) => <div className="pc-variable" key={i}>
          <input className="field" aria-label={'Variable name '+(i+1)} placeholder="NAME" value={v.name} onChange={e => edit(i,{name:e.target.value,secret:v.secret || sensitive(e.target.value)})}/>
          {v.secret && (v.grant || grants.some(g=>g.service===draft.service && g.variable===v.name)) &&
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
            </select></label>}
          {!v.grant && <input className="field" aria-label={'Variable value '+(i+1)} placeholder={v.secret ? 'Secret' : 'Value'} autoComplete="new-password" type={v.secret ? 'password' : 'text'}
            value={v.value} onChange={e => edit(i,{value:e.target.value})}/>}
          <label className="pa-check"><input type="checkbox" checked={v.secret} onChange={e => edit(i,{secret:e.target.checked})}/>Secret</label>
          <button type="button" className="pc-text" onClick={() => change({variables:draft.variables.filter((_,idx) => i !== idx)})}>Remove variable</button>
        </div>)}
        {connect && <button type="button" className="secondary" onClick={connect}>Connect to a service</button>}
      </section>
      {draft.mount && !draft.volume && <small role="status">Choose a volume for {draft.mount} before deployment.</small>}
      <details className="pc-divider"><summary>Persistent storage{draft.volume && ' · '+draft.volume}</summary>
        <div className="pc-fields"><small>Mount a named volume. It survives removal of the application.</small>
          <label>Volume name<input className="field" value={draft.volume} placeholder="app-data" onChange={e => change({volume:e.target.value})}/></label>
          <label>Mount path<input className="field" value={draft.mount} placeholder="/data" onChange={e => change({mount:e.target.value})}/></label>
          {!!info?.volumes.length && <div className="pc-tags">{info.volumes.map(path => <button type="button" key={path} onClick={() => change({mount:path,volume:draft.volume || draft.service+'-data'})}>{path}</button>)}</div>}
        </div>
      </details>
      <details className="pc-divider"><summary>Restart policy and user</summary>
        <div className="pc-two"><label>Restart<select className="field" value={draft.restart} onChange={e => change({restart:e.target.value})}>
          <option value="no">Never</option><option value="on-failure">On failure</option><option value="unless-stopped">Unless stopped</option></select></label>
          <label>Container user<input className="field" placeholder="Image default" value={draft.user} onChange={e => change({user:e.target.value})}/></label></div>
      </details>
    </>}
  </section>
}
