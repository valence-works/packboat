import type { ReactNode, Ref } from 'react'
import { Icon } from '../design/Icon'
import { EntityIcon } from '../design/Primitives'

/** Deploying happens beside the design, so what changes stays in view. Closing it goes back to the same draft. */
export function DeployPanel({title,heading,busy,close,children}:{title:string;heading:Ref<HTMLHeadingElement>;busy:boolean;close:()=>void;children:ReactNode}) {
  return <aside className="pc-deploy" aria-label="Deploy">
    <div className="pc-deploy-title"><h2 ref={heading} tabIndex={-1}>{title}</h2>
      <button type="button" className="pb-tool" aria-label="Back to the design" title="Back to the design" disabled={busy} onClick={close}><Icon name="close"/></button></div>
    {children}
  </aside>
}

/** The place somebody most likely means. Other places are one press away. */
export function ChosenPlace({name,note,change}:{name:string;note:string;change?:()=>void}) {
  return <section className="pd-place" aria-label="Environment">
    <EntityIcon kind="environment" size={34}/><span><strong>{name}</strong><small>{note}</small></span>
    {change && <button type="button" className="pc-text" onClick={change}>Change<span className="sr-only"> the environment</span></button>}
  </section>
}
