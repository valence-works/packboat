import { useState } from 'react'
import { EntityIcon } from '../design/Primitives'
import type { Description } from './Guidance'
import type { DatabaseProvider } from './registryImage'
import { descriptorKind, groupOf, resourceKind, type ServiceGroup, type ServiceKind } from './serviceKind'

export const paletteDrag = 'application/x-packboat-service'
export type Build = {id:string;name:string;sourceId:string;repository:string;digest:string}
export type PaletteItem = {key:string;name:string;note:string;kind:ServiceKind;group:ServiceGroup|'built'} &
  ({entry:Description} | {provider:DatabaseProvider} | {build:Build})

const titles:[PaletteItem['group'],string][] = [['built','Built here'],['apps','Apps'],['data','Data'],['messages','Messages']]

export function paletteItems(catalog:Description[], providers:DatabaseProvider[], builds:Build[]):PaletteItem[] {
  return [
    ...builds.map(build=>({key:'build-'+build.id,name:build.name,note:'Your packages',kind:'web' as const,group:'built' as const,build})),
    ...catalog.map(entry=>{
      const kind=descriptorKind(entry.image), {needs,offers}=entry.image
      return {key:'catalog-'+entry.image.service,name:entry.image.name,kind,group:groupOf(kind),entry,
        note:needs.length ? 'Needs '+[...new Set(needs.map(n=>n.protocol))].join(', ') : [...new Set(offers.map(o=>o.protocol))].join(', ')}
    }),
    // A described database already has an entry of its own.
    ...providers.filter(p=>!catalog.some(d=>d.image.resource===p.id)).map(provider=>{
      // The version doesn't fit next to the name.
      const kind=resourceKind(provider.id), [name,...version]=provider.name.split(' ')
      return {key:'provider-'+provider.id,name,note:['Database',...version].join(' '),kind,group:groupOf(kind),provider}
    })
  ]
}

export function Palette({items,add,checking,actions}:{
  items:PaletteItem[];add:(item:PaletteItem)=>void;checking:boolean;actions:{label:string;run:()=>void}[]
}) {
  const [query,filter]=useState('')
  const found=items.filter(i=>(i.name+' '+i.note).toLowerCase().includes(query.trim().toLowerCase()))
  return <section className="pc-palette" aria-label="Services to add">
    {items.length>8 && <input className="field" type="search" aria-label="Find a service" placeholder="Find a service"
      value={query} onChange={e=>filter(e.target.value)}/>}
    <small role="status">{checking ? 'Checking image…' : !items.length ? 'Add an image to start.' : !found.length ? 'No matching services.' : 'Select or drag a service to add it.'}</small>
    {titles.map(([group,title])=>{
      const rows=found.filter(i=>i.group===group)
      return !!rows.length && <div className="pc-palette-group" key={group} role="group" aria-label={title}>
        <h3>{title}</h3>
        {rows.map(item=><button key={item.key} type="button" draggable={!checking} aria-label={item.name} title={item.note}
          onDragStart={e=>{e.dataTransfer.effectAllowed='copy';e.dataTransfer.setData(paletteDrag,item.key)}} onClick={()=>add(item)}>
          <EntityIcon kind={item.kind} size={32}/>
          <span><strong>{item.name}</strong><small>{item.note}</small></span>
        </button>)}
      </div>
    })}
    <div className="pc-palette-group">
      {actions.map(a=><button type="button" key={a.label} className="pc-palette-action" onClick={a.run}>{a.label}</button>)}
    </div>
  </section>
}
