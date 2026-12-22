import { useId } from 'react'
import { EntityIcon } from '../design/Primitives'
import { HealthSignal } from '../design/HealthSignals'
import type { Edge } from './application'

export type Node = { id:string; name:string; image:string; meta:string; state?:string; database?:boolean; warning?:boolean }
export function ServiceGraph({nodes, edges, selection, select, chooseEdge}: {
  nodes: Node[]; edges: Edge[]; selection?: string; select: (id:string) => void; chooseEdge: (index:number) => void
}) {
  const marker = useId()
  // Show one wire per service pair. All mapped inputs remain individually editable below.
  const wires = edges.map((edge,i)=>({edge,i})).filter(({edge,i})=>
    edges.findIndex(e=>e.consumer===edge.consumer && e.provider===edge.provider)===i)
  const byName = new Map(nodes.map(n => [n.name, n]))
  // Place consumers to the left of their providers. Cycles are allowed while editing.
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
  if (nodes.length > 1 && !edges.length) nodes.forEach((n,i) => level.set(n.id,i%2))
  const columns = Array.from({length:Math.max(...level.values(),0)+1},(_,i) => nodes.filter(n => level.get(n.id) === i))
  const height = Math.max(220, ...columns.map(col => col.length*134+18))
  const width = columns.length*296 - 70
  const positions = columns.flatMap((col,x) => col.map((node,y) => ({node,x:18+x*296,y:(height-col.length*134)/2+18+y*134})))
  return <div className="pc-graph" role="group" aria-label="Application diagram">
    <div className="pc-scroll"><div className="pc-layer" style={{width,height}}>
      <svg width={width} height={height} aria-hidden="true">
        <defs><marker id={marker} viewBox="0 0 10 10" refX="9" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10Z" fill="currentColor"/></marker></defs>
        {wires.map(({edge,i}) => {
          const a = positions.find(n => n.node.name === edge.consumer), b = positions.find(n => n.node.name === edge.provider)
          if (!a || !b) return null
          const x = a.x+190, y = a.y+49, t = b.y+49, focus = selection === 'link-'+i || selection === a.node.id || selection === b.node.id
          const d = 'M'+x+' '+y+' C'+(x+58)+' '+y+' '+(b.x-58)+' '+t+' '+(b.x-2)+' '+t
          return <g key={i} className={focus ? 'is-focus' : ''} onClick={() => chooseEdge(i)}>
            <path d={d} fill="none" stroke="currentColor" markerEnd={'url(#'+marker+')'} strokeWidth="2"/>
            <path d={d} fill="none" stroke="transparent" strokeWidth="18"/>
          </g>
        })}
      </svg>
      {positions.map(({node:n,x,y}) => <button key={n.id} type="button" className="pc-node" style={{left:x,top:y}}
        aria-pressed={selection === n.id} onClick={() => select(n.id)}>
        <span className="pa-art"><EntityIcon kind={n.database ? 'database' : 'deployment'} size={46}/>
          {n.warning && <HealthSignal kind="smoke"/>}
          {n.state && !['Running','Pending','Starting','Creating','Pulling'].includes(n.state) && <HealthSignal kind="fire"/>}</span>
        <span><strong>{n.name || 'New service'}</strong><small>{n.meta}</small></span>
        <code title={n.image}>{n.image.split('/').pop() || 'Choose an image'}</code>
      </button>)}
      {wires.map(({edge,i}) => {
        const a = positions.find(n => n.node.name === edge.consumer), b = positions.find(n => n.node.name === edge.provider)
        if (!a || !b) return null
        return <button type="button" key={i} className="pc-wire" aria-pressed={selection === 'link-'+i}
          style={{left:a.x+243,top:(a.y+b.y)/2+49}} onClick={() => chooseEdge(i)}
          aria-label={'Inspect '+edge.consumer+' to '+edge.provider+' '+edge.variable}>{edge.port ?? 'DNS'} →</button>
      })}
    </div></div>
    {!!edges.length && <div className="pc-links">{edges.map((edge,i) => <button type="button" key={i}
      aria-pressed={selection === 'link-'+i} onClick={() => chooseEdge(i)}>{edge.consumer} → {edge.provider}{edge.variable && ' · '+edge.variable}</button>)}</div>}
  </div>
}
