import { useEffect, useState } from 'react'
import fire from './art/signals/fire.svg'
import smoke from './art/signals/smoke.svg'
import './health-signals.css'

export function useSignalMotion() {
  const [enabled, setEnabled] = useState(() => {
    try { return localStorage.getItem('packboat-health-motion') !== 'off' }
    catch { return true }
  })
  const [reduced, setReduced] = useState(() => matchMedia('(prefers-reduced-motion: reduce)').matches)
  useEffect(() => {
    const media = matchMedia('(prefers-reduced-motion: reduce)')
    const update = () => setReduced(media.matches)
    update()
    media.addEventListener('change', update)
    return () => media.removeEventListener('change', update)
  }, [])

  function toggle() {
    if (reduced) return
    const next = !enabled
    setEnabled(next)
    try { localStorage.setItem('packboat-health-motion', next ? 'on' : 'off') } catch { /* The preference still applies in this view. */ }
  }

  return { animate: enabled && !reduced, reduced, toggle }
}

type Motion = ReturnType<typeof useSignalMotion>

export function SignalMotionControl({ motion, label }: { motion: Motion; label: string }) {
  return <div className="pb-signal-controls">
    <button type="button" className="secondary" aria-pressed={motion.animate} aria-disabled={motion.reduced} onClick={motion.toggle}>{label}</button>
    {motion.reduced && <small>Static signals follow your reduced-motion setting.</small>}
  </div>
}

export function HealthSignal({ kind }: { kind: 'smoke' | 'fire' }) {
  return <img className="pb-health-signal" data-signal={kind} src={kind === 'fire' ? fire : smoke}
    alt="" aria-hidden="true" draggable={false}/>
}
