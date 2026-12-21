import type { ReactNode } from 'react'
import { entityArt, type EntityArtKey } from './art/art'

export function EntityIcon({ kind, size = 28, className = '' }: { kind: EntityArtKey; size?: number; className?: string }) {
  return <img className={'pb-entity-icon ' + className} src={entityArt[kind].atSize(size)} width={size} height={size}
    style={{ width: size, height: size }} alt="" draggable={false}/>
}

type SurfaceProps = { title?: ReactNode; eyebrow?: string; children: ReactNode; className?: string }
export function Panel({ title, eyebrow, children, className = '' }: SurfaceProps) {
  return <section className={'pb-panel ' + className}>{eyebrow && <p className="pb-kicker">{eyebrow}</p>}
    {title && <h2>{title}</h2>}{children}</section>
}

export function Inspector({ eyebrow, title, children, className = '' }: SurfaceProps) {
  return <aside aria-label={typeof title === 'string' ? title + ' inspector' : 'Inspector'} className={'pb-inspector ' + className}>
    {eyebrow && <p className="pb-kicker">{eyebrow}</p>}{title && <h2>{title}</h2>}{children}
  </aside>
}

export function EmptyState({ title, children, icon, action }: { title: string; children?: ReactNode; icon?: EntityArtKey; action?: ReactNode }) {
  return <div className="pb-empty">{icon && <EntityIcon kind={icon} size={44}/>}<div><h3>{title}</h3>
    {children && <div className="pb-empty-detail">{children}</div>}{action}</div></div>
}

export function StatusBadge({ tone = 'neutral', children }: { tone?: 'neutral' | 'success' | 'warning' | 'error'; children: ReactNode }) {
  return <span className="pb-status" data-tone={tone}>{children}</span>
}

export function Brand() {
  return <span className="pb-brand">
    <svg aria-hidden="true" viewBox="0 0 36 36" width="36" height="36">
      <rect x="1" y="1" width="34" height="34" rx="8" fill="#326561"/>
      <path d="M17 5v18L7 21z" fill="#f3ddb0"/><path d="M19 7v14l11-1z" fill="#e2af62"/>
      <path d="m5 23 25-1-8 9H12z" fill="#f0c67a"/><path d="m12 30 10 1 4-4H9z" fill="#d39851"/>
    </svg><span>Packboat<span aria-hidden="true" className="pb-brand-dot">.</span></span>
  </span>
}
