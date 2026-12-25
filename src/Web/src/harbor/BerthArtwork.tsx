import './berth-art.css'
import { berthRig, worldArt } from '../design/art/art'

export type BerthPhase = 'empty' | 'pulling' | 'creating' | 'starting' | 'running' | 'stopping' | 'stopped' | 'failed' | 'unknown'
  | 'created' | 'paused' | 'restarting' | 'removing' | 'exited' | 'dead' | 'unavailable'
export type BerthObservation = { phase: BerthPhase; occupied: boolean | null }

export const phaseLabels: Record<BerthPhase, string> = {
  empty: 'Empty', pulling: 'Pulling image', creating: 'Creating', starting: 'Starting',
  running: 'Running', stopping: 'Stopping', stopped: 'Stopped', failed: 'Failed', unknown: 'Unknown',
  created: 'Created', paused: 'Paused', restarting: 'Restarting', removing: 'Removing',
  exited: 'Exited', dead: 'Dead', unavailable: 'Target unavailable',
}

export function BerthArtwork({ phase, occupied }: BerthObservation) {
  const station = worldArt.berth, cargo = worldArt.container
  const moving = ['pulling','creating','starting','stopping','restarting','removing'].includes(phase)
  const running = occupied === true && phase === 'running'
  const failed = phase === 'failed' || phase === 'dead' || phase === 'exited'
  const suspended = phase === 'pulling' && occupied !== true
  const width = suspended ? .31 : berthRig.containerWidth
  const seat = suspended ? [.52, .54] : berthRig.seat
  const plugX = seat[0] * station.width + (berthRig.containerPlug[0] - cargo.anchor[0]) * width * station.width
  const plugY = seat[1] * station.height + (berthRig.containerPlug[1] - cargo.anchor[1]) * width * station.width * cargo.height / cargo.width
  const socketX = berthRig.socket[0] * station.width, socketY = berthRig.socket[1] * station.height
  const beaconX = berthRig.beacon[0] * station.width, beaconY = berthRig.beacon[1] * station.height
  return <span className="harbor-berth-art" data-phase={phase} aria-hidden="true">
    <img src={station.src} width={station.width} height={station.height} alt="" draggable={false}/>
    {(occupied === true || suspended) && <img className="berth-cargo" src={cargo.src} alt="" draggable={false}
      style={{ width: `${width * 100}%`, left: `${seat[0] * 100}%`, top: `${seat[1] * 100}%`,
        transform: `translate(${-100 * cargo.anchor[0]}%, ${-100 * cargo.anchor[1]}%)` }}/>}
    <svg viewBox={`0 0 ${station.width} ${station.height}`} fill="none">
      {suspended && <path d="M185 107 263 82 328 103" stroke="#967140" strokeWidth="4" strokeLinejoin="round"/>}
      {running && <><path d={`M${plugX} ${plugY} Q${socketX-6} ${plugY+36} ${socketX} ${socketY}`} stroke="#36382c" strokeWidth="6"/>
        <circle cx={plugX} cy={plugY} r="4" fill="#ebbb5e"/><circle cx={socketX} cy={socketY} r="4" fill="#ebbb5e"/></>}
      {(running || moving || failed) && <ellipse cx={beaconX} cy={beaconY} rx="7" ry="8" fill={running ? '#66dc76' : moving ? '#ffd066' : '#eb6954'} stroke="#63523b" strokeWidth="2"/>}
      {(running || moving) && <path d={`M${beaconX-2} ${beaconY-3}h4`} stroke="#e9ffe2" strokeWidth="3"/>}
    </svg>
  </span>
}

export const stateStudies: { observation: BerthObservation; caption: string }[] = [
  { observation: { phase: 'empty', occupied: false }, caption: 'Vacancy observed. The hook is parked.' },
  { observation: { phase: 'pulling', occupied: false }, caption: 'The runner is pulling the digest. The slot is vacant.' },
  { observation: { phase: 'creating', occupied: false }, caption: 'Creation requested. No container observed yet.' },
  { observation: { phase: 'starting', occupied: true }, caption: 'Container identified. Start is in progress.' },
  { observation: { phase: 'running', occupied: true }, caption: 'Power connected. App readiness requires its own check.' },
  { observation: { phase: 'stopping', occupied: true }, caption: 'Stop in progress. The container stays on the pad.' },
  { observation: { phase: 'stopped', occupied: true }, caption: 'Container retained. Cabinet and fan are idle.' },
  { observation: { phase: 'failed', occupied: false }, caption: 'Pull failed before creation. The alert stays on the Berth.' },
  { observation: { phase: 'unknown', occupied: true }, caption: 'Connection lost. The last observed container stays visible.' },
]
