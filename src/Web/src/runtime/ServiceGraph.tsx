import { useId, useState } from 'react'
import { EntityIcon } from '../design/Primitives'
import { HealthSignal } from '../design/HealthSignals'
import type { Edge } from './application'
import { imageDrag } from './ImageCatalog'

const linkDrag='application/x-packboat-requirement'
type Socket={key:string;label:string;variable:string;connected:boolean}
type Outlet={port:number;protocol:string;reason?:string;connect:(key:string)=>void}
export type Node = { id:string; name:string; image:string; meta:string; state?:string; database?:boolean; warning?:boolean
  sockets?:Socket[]; outlets?:Outlet[] }

export function ServiceGraph({nodes, edges, selection, select, chooseEdge,active,dropImage}: {
  nodes: Node[]; edges: Edge[]; selection?: string; select: (id:string) => void; chooseEdge: (index:number) => void
  active?:string;dropImage?:(key:string)=>void
}) {
  const marker = useId()
  const [drag,setDrag]=useState<{key:string;x:number;y:number}>()
  const [over,setOver]=useState(false)
  const byName = new Map(nodes.map(n => [n.name, n]))
  // Host and port mappings share a wire. Keep every input accessible below.
  const wires = edges.map((edge,i)=>({edge,i})).filter(({edge,i})=>{
    const sockets=byName.get(edge.consumer)?.sockets
    if (sockets?.some(s=>s.variable===edge.variable)) return true
    if (sockets?.some(s=>edges.some(e=>e.variable===s.variable && e.consumer===edge.consumer && e.provider===edge.provider))) return false
    return edges.findIndex(e=>e.consumer===edge.consumer && e.provider===edge.provider)===i
  })
  const level = new Map(nodes.map(n => [n.id,0]))
  for (let pass=0; pass<nodes.length; pass++) {
    let moved = false
    for (const e of edges) {
      const a = byName.get(e.consumer), b = byName.get(e.provider)
      if (a && b && level.get(b.id)! <= level.get(a.id)!) {
        level.set(b.id,level.get(a.id)! + 1)
        moved = true
      }
    }
    if (!moved) break
    if (pass === nodes.length-1) nodes.forEach(n => level.set(n.id,0))
  }
  const guided = nodes.some(n=>n.sockets?.length || n.outlets?.length)
  if (guided && nodes.some(n=>n.sockets?.length))
    nodes.filter(n=>!n.sockets?.length && n.outlets?.length && !level.get(n.id)).forEach(n=>level.set(n.id,1))
  else if (!edges.length && nodes.length>1) nodes.forEach((n,i)=>level.set(n.id,i%2))
  const columns = Array.from({length:Math.max(...level.values(),0)+1},(_,i) => nodes.filter(n => level.get(n.id) === i))
  const size=(n:Node)=>134+32*((n.sockets?.length??0)+(n.outlets?.length??0))
  const heights=columns.map(col=>col.reduce((sum,n)=>sum+size(n),0))
  const height = Math.max(220, ...heights.map(h=>h+18))
  const width = columns.length*296 - 70
  const positions = columns.flatMap((col,x) => {
    let y=(height-heights[x])/2+18
    return col.map(node=>{const pos={node,x:18+x*296,y};y+=size(node);return pos})
  })
  const labels:{x:number;y:number}[]=[]
  const lines=wires.flatMap(({edge,i})=>{
    const a=positions.find(n=>n.node.name===edge.consumer), b=positions.find(n=>n.node.name===edge.provider)
    if (!a || !b) return []
    const input=a.node.sockets?.findIndex(s=>s.variable===edge.variable)??-1
    const output=b.node.outlets?.findIndex(o=>o.port===edge.port || (edge.binding && b.node.database))??-1
    const x=a.x+190,y=a.y+(input<0?49:114+32*input)
    const t=b.y+(output<0?49:114+32*((b.node.sockets?.length??0)+output))
    const focus=selection==='link-'+i || selection===a.node.id || selection===b.node.id
    const d='M'+x+' '+y+' C'+(x+58)+' '+y+' '+(b.x-58)+' '+t+' '+(b.x-2)+' '+t
    // A crossing can put two port buttons on the same spot. Slide along the curve.
    const options=[.5,.3,.7].map(u=>{
      const v=1-u
      return {x:x+3*v*v*u*58+3*v*u*u*(b.x-58-x)+u*u*u*(b.x-2-x),y:y+(t-y)*u*u*(3-2*u)}
    })
    const label=options.find(p=>labels.every(l=>Math.abs(p.x-l.x)>70 || Math.abs(p.y-l.y)>34)) ?? options[0]
    labels.push(label)
    return [{edge,i,d,focus,...label}]
  })
  const links=<div className="pc-links">{edges.map((edge,i) => <button type="button" key={i}
      aria-pressed={selection === 'link-'+i} onClick={() => chooseEdge(i)}>{edge.consumer} → {edge.provider}{edge.variable && ' · '+edge.variable}</button>)}</div>
  const from=drag && positions.find(p=>p.node.sockets?.some(s=>s.key===drag.key))
  return <div className={'pc-graph'+(over?' pc-over':'')} role="group" aria-label="Application diagram"
    onDragOver={e=>{
      if (dropImage && e.dataTransfer.types.includes(imageDrag)) {e.preventDefault();setOver(true)}
    }} onDragLeave={e=>{if (!e.currentTarget.contains(e.relatedTarget as Element)) setOver(false)}}
    onDrop={e=>{
      setOver(false);setDrag(undefined)
      const key=e.dataTransfer.getData(imageDrag)
      if (key && dropImage) {e.preventDefault();dropImage(key)}
    }}>
    <div className="pc-scroll"><div className="pc-layer" style={{width,height}}
      onDragOver={e=>{
        if (!drag) return
        const rect=e.currentTarget.getBoundingClientRect()
        setDrag({...drag,x:e.clientX-rect.left,y:e.clientY-rect.top})
      }}>
      <svg width={width} height={height} aria-hidden="true">
        <defs><marker id={marker} viewBox="0 0 10 10" refX="9" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10Z" fill="currentColor"/></marker></defs>
        {lines.map(({d,i,focus})=><g key={i} className={focus ? 'is-focus' : ''} onClick={() => chooseEdge(i)}>
          <path d={d} fill="none" stroke="currentColor" markerEnd={'url(#'+marker+')'} strokeWidth="2"/>
          <path d={d} fill="none" stroke="transparent" strokeWidth="18"/>
        </g>)}
        {drag && from && <line x1={from.x+190} y1={from.y+114+32*from.node.sockets!.findIndex(s=>s.key===drag.key)}
          x2={drag.x} y2={drag.y} stroke="currentColor" strokeDasharray="5 4" strokeWidth="2" pointerEvents="none"/>}
      </svg>
      {positions.map(({node:n,x,y}) => <div key={n.id} className="pc-vertex" style={{left:x,top:y}}>
        <button type="button" className="pc-node" aria-pressed={selection === n.id} onClick={() => select(n.id)}>
          <span className="pa-art"><EntityIcon kind={n.database ? 'database' : 'deployment'} size={46}/>
            {n.warning && <HealthSignal kind="smoke"/>}
            {n.state && !['Running','Pending','Starting','Creating','Pulling'].includes(n.state) && <HealthSignal kind="fire"/>}</span>
          <span><strong title={n.name}>{n.name || 'New service'}</strong><small>{n.meta}</small></span>
          <code title={n.image}>{n.image.split('/').pop() || 'Choose an image'}</code>
        </button>
        {n.sockets?.map((s,i)=><button type="button" key={s.key} className="pc-socket" aria-pressed={active===s.key}
          aria-label={n.name+' needs '+s.label} onClick={()=>select(s.key)} draggable={!s.connected}
          onDragStart={e=>{
            e.dataTransfer.setData(linkDrag,s.key);e.dataTransfer.effectAllowed='link'
            setDrag({key:s.key,x:x+190,y:y+114+i*32});select(s.key)
          }} onDragEnd={()=>setDrag(undefined)}>
          <span>{s.label}</span><b aria-hidden="true">{s.connected?'✓':'○'}</b>
        </button>)}
        {n.outlets?.map(o=><button type="button" key={o.port} className="pc-socket pc-offer"
          data-fit={active ? o.reason?'no':'yes' : undefined} title={o.reason || o.protocol+' · '+o.port}
          aria-label={n.name+' offers '+o.protocol+' on '+o.port}
          onClick={()=>active?o.connect(active):select(n.id)}
          onDragOver={e=>{if (drag) {e.preventDefault();e.dataTransfer.dropEffect='link'}}}
          onDrop={e=>{
            if (!drag || e.dataTransfer.getData(linkDrag)!==drag.key) return
            e.preventDefault();setDrag(undefined);o.connect(drag.key)
          }}>
          <b aria-hidden="true">{active && o.reason?'×':'●'}</b><span>{o.protocol} · {o.port}</span>
        </button>)}
      </div>)}
      {lines.map(({edge,i,x,y})=><button type="button" key={i} className="pc-wire" aria-pressed={selection==='link-'+i}
        style={{left:x,top:y}} onClick={()=>chooseEdge(i)} aria-label={'Inspect '+edge.consumer+' to '+edge.provider+' '+edge.variable}>
        {edge.port ?? (edge.binding?'DB':'DNS')} →</button>)}
    </div></div>
    {!!edges.length && (guided ?
      <details className="pc-mappings"><summary>Connection variables ({edges.length})</summary>{links}</details>
      : links)}
  </div>
}
