import { useId, useRef, useState, type ReactNode } from 'react'
import { EntityIcon } from '../design/Primitives'
import { HealthSignal } from '../design/HealthSignals'
import type { Edge } from './application'
import { paletteDrag } from './Palette'
import { Dot, Elapsed, type Step } from './AzureProgress'
import { groupOf, linkLabel, type ServiceKind } from './serviceKind'

const linkDrag='application/x-packboat-requirement'
type Socket={key:string;label:string;variable:string;connected?:string}
type Outlet={port:number;protocol:string;reason?:string;connect:(key:string)=>void}
export type Node = { id:string; name:string; image:string; meta:string; state?:string; kind:ServiceKind; warning?:boolean; down?:boolean; changes?:boolean; step?:Step
  sockets?:Socket[]; outlets?:Outlet[]; connectable?:boolean }
export type Point = {x:number;y:number}
export type Layout = Record<string,Point>
// The server accepts positions up to this edge.
const nodeWidth=190, grid=16, limit=20000
// Narrow screens list the blocks, so there is nothing to place.
const stacked=(node:HTMLElement)=>getComputedStyle(node.parentElement!).position!=='absolute'
// Move down until nothing overlaps.
function freeSpot(at:Point,height:number,taken:(Point&{height:number})[]):Point {
  let y=at.y
  while (y<limit && taken.some(t=>Math.abs(t.x-at.x)<nodeWidth+24 && y<t.y+t.height && t.y<y+height)) y+=grid
  return {x:at.x,y}
}
// From the middle of a curve outwards.
const slide=Array.from({length:31},(_,n)=>.5+(n%2 ? 1 : -1)*Math.ceil(n/2)*.02)
const snap=(value:number)=>Math.min(limit,Math.max(0,Math.round(value/grid)*grid))

export function ServiceGraph({nodes, edges, selection, select, chooseEdge,active,add,layout={},move,link,connectFrom,empty}: {
  nodes: Node[]; edges: Edge[]; selection?: string; select: (id:string) => void; chooseEdge: (index:number) => void
  active?:string;add?:(key:string,at:Point)=>void
  layout?:Layout;move?:(next:Layout)=>void;link?:(consumer:string,provider:string)=>void;connectFrom?:(id:string)=>void;empty?:ReactNode
}) {
  const marker = useId()
  const [drag,setDrag]=useState<{key?:string;node?:string;from:Point;x:number;y:number}>()
  const [moving,setMoving]=useState<Point&{id:string}>()
  const grab=useRef<{id:string;start:Point;origin:Point;moved:boolean}>(undefined)
  const layer=useRef<HTMLDivElement>(null)
  const [over,setOver]=useState(false)
  const [placeable,setPlaceable]=useState(false)
  const [moved,setMoved]=useState('')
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
  const tallest = Math.max(220, ...heights.map(h=>h+18))
  const automatic = columns.flatMap((col,x) => {
    let y=(tallest-heights[x])/2+18
    return col.map(node=>{const pos={node,x:18+x*296,y};y+=size(node);return pos})
  })
  // Keep what someone placed. Let the rest find a free spot around it.
  const taken = automatic.filter(p=>layout[p.node.id]).map(p=>({height:size(p.node),...layout[p.node.id]}))
  const placed = automatic.map(p=>{
    if (layout[p.node.id]) return {...p,...layout[p.node.id]}
    if (!taken.length) return p
    const spot=freeSpot(p,size(p.node),taken)
    taken.push({height:size(p.node),...spot})
    return {...p,...spot}
  })
  const positions = placed.map(p=>moving?.id===p.node.id ? {...p,x:moving.x,y:moving.y} : p)
  const width = Math.max(0,...positions.map(p=>p.x+nodeWidth+36))
  const height = Math.max(220,...positions.map(p=>p.y+size(p.node)))
  // Pin every block, so moving or dropping one never makes the others jump.
  const pinned = () => Object.fromEntries(placed.map(p=>[p.node.id,{x:snap(p.x),y:snap(p.y)}]))
  function place(node:Node,at:Point) {
    const spot={x:snap(at.x),y:snap(at.y)}
    move?.({...pinned(),[node.id]:spot})
    setMoved(node.name+' moved to '+spot.x+', '+spot.y)
  }
  const pointAt=(e:{clientX:number;clientY:number})=>{
    const rect=layer.current!.getBoundingClientRect()
    return {x:e.clientX-rect.left,y:e.clientY-rect.top}
  }
  const curves=wires.flatMap(({edge,i})=>{
    const a=positions.find(n=>n.node.name===edge.consumer), b=positions.find(n=>n.node.name===edge.provider)
    if (!a || !b) return []
    const input=a.node.sockets?.findIndex(s=>s.variable===edge.variable)??-1
    const output=b.node.outlets?.findIndex(o=>o.port===edge.port || (edge.binding && groupOf(b.node.kind)==='data'))??-1
    const x=a.x+nodeWidth,y=a.y+(input<0?49:114+32*input)
    const t=b.y+(output<0?49:114+32*((b.node.sockets?.length??0)+output))
    const focus=selection==='link-'+i || selection===a.node.id || selection===b.node.id
    const bend=Math.max(58,Math.min(220,(x-b.x)/2+80))
    const d='M'+x+' '+y+' C'+(x+bend)+' '+y+' '+(b.x-bend)+' '+t+' '+(b.x-2)+' '+t
    return [{edge,i,d,focus,broken:!!b.node.down,text:linkLabel(b.node.kind),length:Math.abs(t-y),at:(u:number)=>{
      const v=1-u
      return {x:x+3*v*v*u*bend+3*v*u*u*(b.x-bend-x)+u*u*u*(b.x-2-x),y:y+(t-y)*u*u*(3-2*u)}
    }}]
  })
  // A crossing can put two port buttons on the same spot. Slide along the curve, and let the short ones, with the least room, choose first.
  const labels=new Map<number,Point>()
  // The middle of everything that a label must stay clear of, and how far. A label may touch the edge of a block, because there is little room between two columns.
  const avoid=positions.map(p=>{const half=(size(p.node)-36)/2;return {x:p.x+nodeWidth/2,y:p.y+half,across:nodeWidth/2+40,down:half+12}})
  for (const {i,at} of [...curves].sort((a,b)=>a.length-b.length)) {
    // How much of a label, about 80 by 24, lies on something else.
    const part=(length:number,most:number)=>Math.min(most,Math.max(0,length))
    const cover=(p:Point)=>avoid.reduce((sum,t)=>sum+part(t.across-Math.abs(p.x-t.x),80)*part(t.down-Math.abs(p.y-t.y),24),0)
    // With too many wires for the space, take the spot that covers the least.
    const spots=slide.map(at), spot=spots.find(p=>!cover(p)) ?? spots.reduce((best,p)=>cover(p)<cover(best) ? p : best)
    labels.set(i,spot);avoid.push({...spot,across:94,down:31})
  }
  const lines=curves.map(curve=>({...curve,...labels.get(curve.i)!}))
  const links=<div className="pc-links">{edges.map((edge,i) => <button type="button" key={i}
      aria-pressed={selection === 'link-'+i} onClick={() => chooseEdge(i)}>{edge.consumer} → {edge.provider}{edge.variable && ' · '+edge.variable}</button>)}</div>
  return <div className={'pc-graph'+(over?' pc-over':'')} role="group" aria-label="Application diagram" tabIndex={-1}
    onDragOver={e=>{
      if (add && e.dataTransfer.types.includes(paletteDrag)) {e.preventDefault();setOver(true)}
    }} onDragLeave={e=>{if (!e.currentTarget.contains(e.relatedTarget as Element)) setOver(false)}}
    onDrop={e=>{
      setOver(false);setDrag(undefined)
      const key=e.dataTransfer.getData(paletteDrag), at=pointAt(e)
      if (key && add) {e.preventDefault();
        move?.(pinned())
        // The size is only known once the block exists. Leave room for a few needs.
        add(key,freeSpot({x:snap(at.x-nodeWidth/2),y:snap(at.y-49)},230,positions.map(p=>({x:p.x,y:p.y,height:size(p.node)}))))
      }
    }}>
    <div className="pc-scroll">{!nodes.length && empty}<div className="pc-layer" ref={layer} style={{minWidth:width,minHeight:height}}
      onDragOver={e=>{
        if (!drag) return
        setDrag({...drag,...pointAt(e)})
      }}>
      <svg width="100%" height="100%" aria-hidden="true">
        <defs>{['','-broken'].map(kind=><marker key={kind} id={marker+kind} className={kind && 'is-broken'} viewBox="0 0 10 10" refX="9" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10Z" fill="currentColor"/></marker>)}</defs>
        {lines.map(({d,i,focus,broken})=><g key={i} className={(focus ? 'is-focus' : '')+(broken ? ' is-broken' : '')} onClick={() => chooseEdge(i)}>
          <path d={d} fill="none" stroke="currentColor" markerEnd={'url(#'+marker+(broken ? '-broken' : '')+')'} strokeWidth="2"/>
          <path d={d} fill="none" stroke="transparent" strokeWidth="18"/>
        </g>)}
        {drag && <line x1={drag.from.x} y1={drag.from.y} x2={drag.x} y2={drag.y} stroke="currentColor" strokeDasharray="5 4" strokeWidth="2" pointerEvents="none"/>}
      </svg>
      {positions.map(({node:n,x,y}) => <div key={n.id} className="pc-vertex" style={{left:x,top:y}} data-moving={moving?.id===n.id || undefined}
        onDragOver={e=>{if (drag && (drag.node ? drag.node!==n.id : n.outlets?.length)) {e.preventDefault();e.dataTransfer.dropEffect='link'}}}
        onDrop={e=>{
          if (!drag) return
          e.preventDefault();setDrag(undefined)
          if (drag.node) {if (drag.node!==n.id) link?.(drag.node,n.id)}
          else n.outlets?.find(o=>!o.reason)?.connect(drag.key!)
        }}>
        <button type="button" className="pc-node" data-block={n.id} data-movable={!!move} data-step={n.step?.tone} aria-pressed={selection === n.id} aria-describedby={move && placeable ? marker+'-help' : undefined}
          onFocus={e=>setPlaceable(!stacked(e.currentTarget))}
          onClick={() => {if (grab.current?.moved) grab.current=undefined; else select(n.id)}}
          onPointerDown={e=>{
            if (!move || e.button || stacked(e.currentTarget)) return
            grab.current={id:n.id,start:{x:e.clientX,y:e.clientY},origin:{x,y},moved:false}
            e.currentTarget.setPointerCapture(e.pointerId)
          }}
          onPointerMove={e=>{
            const g=grab.current
            if (!g || !e.buttons) return
            const dx=e.clientX-g.start.x, dy=e.clientY-g.start.y
            if (!g.moved && Math.hypot(dx,dy)<5) return
            g.moved=true
            setMoving({id:n.id,x:Math.max(0,g.origin.x+dx),y:Math.max(0,g.origin.y+dy)})
          }}
          onPointerUp={()=>{if (moving) place(n,moving);setMoving(undefined)}}
          onPointerCancel={()=>{grab.current=undefined;setMoving(undefined)}}
          onKeyDown={e=>{
            const step={ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]}[e.key]
            if (!move || !step || stacked(e.currentTarget)) return
            e.preventDefault();place(n,{x:x+step[0]*grid,y:y+step[1]*grid})
          }}>
          <span className="pa-art"><EntityIcon kind={n.kind} size={46}/>
            {n.warning && <HealthSignal kind="smoke"/>}
            {(n.down || n.state && !['Running','Pending','Starting','Creating','Pulling'].includes(n.state)) && <HealthSignal kind="fire"/>}</span>
          <span><strong title={n.name}>{n.name || 'New service'}</strong>{n.step ? <small className="pd-step" data-tone={n.step.tone}><Dot tone={n.step.tone}/>{n.step.text}</small>
            : <small data-changes={n.changes || undefined}>{n.meta}</small>}</span>
          {/* Why it failed matters more now than what it runs. */}
          {n.step?.detail && n.step.tone==='bad' ? <span className="pd-why" title={n.step.detail}>{n.step.detail}</span>
            : <code title={n.image}>{n.image.split('/').pop()?.split('@')[0] || 'Choose an image'}</code>}
          {n.step?.since && <Elapsed since={n.step.since}/>}
        </button>
        {n.sockets?.map((s,i)=><button type="button" key={s.key} className="pc-socket" aria-pressed={active===s.key}
          aria-label={n.name+' needs '+s.label} aria-describedby={s.connected && marker+s.key} onClick={()=>select(s.key)} draggable={!s.connected}
          onDragStart={e=>{
            e.dataTransfer.setData(linkDrag,s.key);e.dataTransfer.effectAllowed='link'
            const from={x:x+nodeWidth,y:y+114+i*32}
            setDrag({key:s.key,from,...from});select(s.key)
          }} onDragEnd={()=>setDrag(undefined)}>
          <span>{s.label}</span><b aria-hidden="true">{s.connected?'✓':'○'}</b>
          {s.connected && <i className="sr-only" id={marker+s.key}>Connected to {s.connected}</i>}
        </button>)}
        {n.outlets?.map(o=><button type="button" key={o.port} className="pc-socket pc-offer"
          data-fit={active ? o.reason?'no':'yes' : undefined} title={o.reason || o.protocol+' · '+o.port}
          aria-label={n.name+' offers '+o.protocol+' on '+o.port}
          onClick={()=>active?o.connect(active):select(n.id)}
          onDragOver={e=>{if (drag) {e.preventDefault();e.dataTransfer.dropEffect='link'}}}
          onDrop={e=>{
            if (!drag?.key || e.dataTransfer.getData(linkDrag)!==drag.key) return
            e.preventDefault();e.stopPropagation();setDrag(undefined);o.connect(drag.key)
          }}>
          <b aria-hidden="true">{active && o.reason?'×':'●'}</b><span>{o.protocol} · {o.port}</span>
        </button>)}
        {n.connectable && <button type="button" className="pc-handle" aria-label={'Connect '+(n.name || 'this service')+' to another service'} title="Drag to a service it uses"
          draggable onClick={()=>connectFrom?.(n.id)} onDragEnd={()=>setDrag(undefined)}
          onDragStart={e=>{
            const from={x:x+nodeWidth,y:y+49}
            e.dataTransfer.setData(linkDrag,n.id);e.dataTransfer.effectAllowed='link';setDrag({node:n.id,from,...from})
          }}/>}
      </div>)}
      {lines.map(({edge,i,x,y,text,broken})=><button type="button" key={i} className={'pc-wire'+(broken ? ' is-broken' : '')} aria-pressed={selection==='link-'+i}
        style={{left:x,top:y}} onClick={()=>chooseEdge(i)} aria-label={'Inspect '+edge.consumer+' to '+edge.provider+(edge.variable && ' '+edge.variable)+(broken ? ', which is down' : '')}>
        {text}</button>)}
    </div></div>
    {move && <span hidden id={marker+'-help'}>Use the arrow keys to move this block.</span>}
    {move && <span className="sr-only" aria-live="polite">{moved}</span>}
    {!!edges.length && (guided ?
      <details className="pc-mappings"><summary>Connection variables ({edges.length})</summary>{links}</details>
      : links)}
  </div>
}
