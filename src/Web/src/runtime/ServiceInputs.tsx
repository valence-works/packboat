import type { Offer } from './Guidance'
import './runtime.css'

export type Setting = {
  name:string; title:string; type:'boolean'|'integer'|'string'; description?:string
  secret?:boolean; required?:boolean; default?:string|null
}
export type ServiceMetadata = {
  origin:string; name:string; imageDigest:string; target?:string; platform?:string
  descriptorDigest?:string; manifestDigest?:string; planDigest?:string; mapping?:{id:string;revision:string;sha256:string}
  settings:Setting[]; offers:Offer[]
  requirements:{connection:string;protocol:string;role:string;features:string[];consumer:string;slot:string;source:string}[]
}

export function ServiceInputs({metadata:m}:{metadata:ServiceMetadata}) {
  const groups = [...new Set(m.requirements.map(r=>r.connection))]
  return <section className="pc-inputs" aria-label="Declared inputs">
    <strong>{m.name} · {m.origin}</strong>
    {groups.map(name=>{
      const rows=m.requirements.filter(r=>r.connection===name)
      return <div key={name}>
        <strong>{name}</strong> · {rows.length>1 && 'Shared · '}{[...new Set(rows.map(r=>r.protocol))].join(', ')}
        {rows.map((r,i)=><div key={i}>{[r.consumer,r.slot!==name && r.slot,r.role,...r.features,r.source].filter(Boolean).join(' · ')}</div>)}
      </div>
    })}
    {m.offers.map(o=><div key={o.port}>Offers {[o.protocol,o.port,...o.roles,...o.features].join(' · ')}</div>)}
    <details><summary>Source and settings</summary>
      {m.settings.map(s=><p key={s.name}>{[s.title,s.name,s.type,s.secret && 'Secret',s.required && 'Required',
        s.default!=null && !s.secret && 'Image default '+JSON.stringify(s.default)].filter(Boolean).join(' · ')}</p>)}
      {m.target && <p>Target · {m.target} · {m.platform}</p>}
      <p>Image · <code>{m.imageDigest}</code></p>
      {m.descriptorDigest && <p>Descriptor · <code>{m.descriptorDigest}</code></p>}
      {m.manifestDigest && <p>Requirements file · <code>{m.manifestDigest}</code></p>}
      {m.planDigest && <p>Plan · <code>{m.planDigest}</code></p>}
      {m.mapping && <p>Mapping · {m.mapping.id} · revision {m.mapping.revision} · <code>{m.mapping.sha256}</code></p>}
    </details>
  </section>
}
