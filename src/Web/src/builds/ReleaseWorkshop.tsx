import { useEffect, useId, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { useWorkshopSelection } from './workshopSelection'
import type { Operation, Project } from '../api'
import { EntityIcon } from '../design/Primitives'
import { useLocalDocker } from '../workspace/localDocker'
import { stageLabels, type Connection } from './LiveWork'
import { berthLabel, berthReserved, BerthInspector, CargoYard, dragCargoImage, imageDragType, useLocalBerth, type CargoReviewTarget } from './WorkshopCargo'
import './release-workshop.css'

const packageDragType = 'application/x-nuplane-workshop-package'
type DropTarget = 'dock' | 'project'

const releaseStages = {
  Plan: { start: 'Uploading package', running: 'Resolving packages', done: 'Plan ready for review', failed: 'Plan failed' },
  Build: { start: 'Submitting build', running: 'Building image', done: 'Image verified', failed: 'Build failed' },
  Publish: { start: 'Submitting publication', running: 'Publishing to registry', done: 'Candidate published', failed: 'Publication failed' },
}

function operationMessage(operation: Operation) {
  if (operation.result?.automaticReviewReason) return 'Needs explicit build'
  const stage = releaseStages[operation.kind]
  switch (operation.status) {
    case 'Queued': return 'Waiting for worker'
    case 'Submitted': return 'Waiting for runner'
    case 'Running': return operation.stage ? stageLabels[operation.stage] : stage.running
    case 'Succeeded': return stage.done
    case 'Failed': return stage.failed
  }
}

function isPackageDrag(event: DragEvent) {
  return event.dataTransfer.types.includes('Files') || event.dataTransfer.types.includes(packageDragType)
}

export function ReleaseWorkshop({ project, subject, base, token, releaseAction, busy, submitting, observing, operation, operationKind, operationUnavailable,
  connection, packageLabel, requestError, onReview, onBuild, stalePlan, onPublish, publishLabel = 'Publish candidate', onInspect, onReconnect, children }: {
  project: Project
  subject: string | null
  base: string
  token: string
  releaseAction: (id: string) => ReactNode
  busy: boolean
  submitting?: Operation['kind']
  observing: boolean
  operation?: Operation
  operationKind?: Operation['kind']
  operationUnavailable: boolean
  connection: Connection
  packageLabel?: string
  requestError: string
  onReview?: (archive: File) => void
  onBuild?: () => void
  stalePlan: boolean
  onPublish?: () => void
  publishLabel?: string
  onInspect?: () => void
  onReconnect: () => void
  children?: ReactNode
}) {
  const [archive, setArchive] = useState<File>()
  const [delivered, setDelivered] = useState<string>()
  const [target, setTarget] = useState<DropTarget>()
  const [fileError, setFileError] = useState('')
  const projectName = project.name
  const { selection, update } = useWorkshopSelection('packboat.workshop.' + subject + base)
  const localDocker = useLocalDocker()
  const inspector = selection.inspector === 'berth' && !localDocker ? undefined : selection.inspector
  const setInspector = (inspector: 'cargo' | 'berth') => update({ inspector })
  const reviewTarget = useRef<CargoReviewTarget>(null)
  const [dragDigest, setDragDigest] = useState<string>()
  const inspectorPanel = useRef<HTMLDivElement>(null)
  const revealInspector = useRef(false)
  const picker = useRef<HTMLInputElement>(null)
  const imageStation = useRef<HTMLDivElement>(null)
  const registryStation = useRef<HTMLDivElement>(null)
  const titleId = useId()
  const instructionsId = useId()
  const runtime = useLocalBerth(base, token)
  const berth = runtime.state?.run
  const berthOccupied = berthReserved(berth)

  useEffect(() => {
    if (!inspector) return
    inspectorPanel.current?.focus({ preventScroll: true })
    if (revealInspector.current) inspectorPanel.current?.scrollIntoView({ block: 'start' })
    revealInspector.current = false
  }, [inspector])

  function openInspector(next: 'cargo' | 'berth') {
    if (inspector === next) {
      inspectorPanel.current?.focus({ preventScroll: true })
      inspectorPanel.current?.scrollIntoView({ block: 'start' })
      return
    }
    revealInspector.current = true
    setInspector(next)
  }

  const active = observing || operation?.status === 'Queued' || operation?.status === 'Submitted' || operation?.status === 'Running'
  const locked = busy || active
  const dockLocked = locked || !onReview
  const phase = submitting ?? operationKind
  const state = locked ? 'working'
    : operation?.status === 'Failed' || operation?.result?.automaticReviewReason || operationUnavailable ? 'failed'
      : operation?.status === 'Succeeded' ? 'complete' : undefined
  const projectPhase = phase === 'Plan' ? state : phase ? 'complete' : undefined
  const imagePhase = phase === 'Build' ? state : phase === 'Publish' ? 'complete' : undefined
  const registryPhase = phase === 'Publish' ? state : undefined
  const status = submitting ? releaseStages[submitting].start : operationUnavailable ? 'Operation unavailable'
    : operation ? operationMessage(operation) : observing ? 'Loading operation' : undefined
  const parcel = submitting === 'Plan' || observing ? delivered : packageLabel
  const buildVerified = operation?.kind === 'Build' && operation.status === 'Succeeded'
  const verificationStarted = buildVerified || (operation?.kind === 'Build' &&
    (operation.stage === 'VerifyingImage' || operation.stage === 'SavingImage'))
  const buildIsCurrent = imagePhase === 'working' && !verificationStarted
  const verificationIsCurrent = imagePhase === 'working' && verificationStarted
  const buildActionAvailable = onBuild && !locked && !archive
  const publishActionAvailable = onPublish && !locked && !archive
  const registryStatus = registryPhase === 'complete' ? 'Published' : registryPhase ? status
    : imagePhase === 'complete' ? (onPublish ? 'Ready to publish' : 'Publish access required')
      : phase ? 'After verification' : 'Published images'

  function submitArchive(file: File) {
    if (!onReview) return
    setArchive(undefined)
    setDelivered(file.name)
    onReview(file)
  }

  function choose(files: FileList, review: boolean) {
    const file = files[0]
    if (files.length !== 1 || !file.name.toLowerCase().endsWith('.nupkg')) {
      setFileError('Choose a single NuGet package (.nupkg).')
      return
    }

    setFileError('')
    if (review) submitArchive(file)
    else setArchive(file)
  }

  function allowDrop(event: DragEvent<HTMLButtonElement>, destination: DropTarget) {
    if (dockLocked || !isPackageDrag(event)) return
    const isStagedPackage = event.dataTransfer.types.includes(packageDragType)
    if (destination === 'dock' && isStagedPackage) return
    event.preventDefault()
    event.dataTransfer.dropEffect = 'copy'
    setTarget(destination)
  }

  function drop(event: DragEvent<HTMLButtonElement>, destination: DropTarget) {
    event.preventDefault()
    setTarget(undefined)
    if (dockLocked) return
    const { files, types } = event.dataTransfer
    if (files.length) choose(files, destination === 'project')
    else if (destination === 'project' && types.includes(packageDragType) && archive) {
      setFileError('')
      submitArchive(archive)
    }
  }

  return <section className="workshop" aria-labelledby={titleId}>
    <header className="workshop-header">
      <h2 id={titleId}>Build and publish</h2>
    </header>
    <div className="workshop-board"
      onDragOver={event => {
      if (isPackageDrag(event) && !event.defaultPrevented) {
        event.preventDefault()
        event.dataTransfer.dropEffect = 'none'
      }
    }} onDrop={event => {
      if (isPackageDrag(event)) event.preventDefault()
      setTarget(undefined)
    }}>
      <input ref={picker} type="file" accept=".nupkg" hidden aria-label="Workshop package archive" onChange={event => {
        const { files } = event.currentTarget
        if (!dockLocked && files?.length) choose(files, false)
        event.currentTarget.value = ''
      }} />
      <button type="button" className="workshop-station workshop-dock"
        disabled={dockLocked} draggable={Boolean(archive) && !dockLocked} data-staged={Boolean(archive)}
        data-drop-active={target === 'dock'} aria-label={archive ? 'Change NuGet package' : 'Choose NuGet package'}
        aria-describedby={instructionsId} onClick={() => picker.current?.click()}
        onDragStart={event => {
          if (!archive || dockLocked) {
            event.preventDefault()
            return
          }
          event.dataTransfer.setData(packageDragType, archive.name)
          event.dataTransfer.effectAllowed = 'copy'
        }} onDragEnd={() => setTarget(undefined)}
        onDragOver={event => allowDrop(event, 'dock')} onDragLeave={() => setTarget(undefined)}
        onDrop={event => drop(event, 'dock')}>
        <span className="workshop-illustration"><EntityIcon kind="package" size={32} /></span>
        <span className="workshop-sign">
          <strong>Package input</strong>
          <small>{archive ? 'Package ready' : onReview ? 'Choose a .nupkg' : 'Build access required'}</small>
        </span>
      </button>
      <button type="button" className="workshop-station workshop-project"
        data-ready={Boolean(archive) && !locked} data-drop-active={target === 'project'} data-progress={projectPhase}
        aria-label={archive ? `Review build plan for ${projectName}` : onInspect
          ? `Inspect workshop operation for ${projectName}` : `Drop NuGet package on ${projectName}`}
        aria-disabled={busy || (archive ? locked : !onInspect)} aria-describedby={instructionsId}
        onClick={() => {
          if (busy) return
          if (!locked && archive) {
            setFileError('')
            submitArchive(archive)
          } else if (!archive) onInspect?.()
        }}
        onDragOver={event => allowDrop(event, 'project')} onDragLeave={() => setTarget(undefined)}
        onDrop={event => drop(event, 'project')}>
        <span className="workshop-illustration"><EntityIcon kind="project" size={32} /></span>
        <span className="workshop-sign">
          <strong>Build plan</strong>
          <small>{target === 'project' ? 'Release to review' : archive ? 'Review build plan' : projectPhase === 'complete'
            ? 'Plan ready' : projectPhase ? status : onReview ? 'Drop package to review' : 'Image project'}</small>
        </span>
      </button>
      <div ref={imageStation} className="workshop-station workshop-later workshop-image-station"
        data-progress={imagePhase} tabIndex={-1} aria-labelledby={`${titleId}-image`}>
        <span className="workshop-illustration"><EntityIcon kind={imagePhase === 'working' ? 'build' : 'candidate'} size={32} /></span>
        <div className="workshop-sign">
          <strong id={`${titleId}-image`}>Candidate image</strong>
          {buildActionAvailable ? stalePlan ? <small>Plan needs refresh</small> :
            <button type="button" className="workshop-action" onClick={() => {
              imageStation.current?.focus({ preventScroll: true })
              onBuild()
            }}>Build image</button>
            : <small>{buildVerified ? 'Verified' : phase === 'Publish' ? 'Source image' : imagePhase ? status : 'After plan review'}</small>}
          {imagePhase && phase === 'Build' && <ol className="workshop-build-steps" aria-label="Image progress">
            <li data-done={verificationStarted} aria-current={buildIsCurrent ? 'step' : undefined}>Build</li>
            <li data-done={buildVerified} aria-current={verificationIsCurrent ? 'step' : undefined}>Verify</li>
          </ol>}
        </div>
      </div>
      <div ref={registryStation} className="workshop-station workshop-later workshop-registry-station"
        data-progress={registryPhase} tabIndex={-1} aria-labelledby={`${titleId}-registry`}
        draggable={Boolean(dragDigest)} onDragStart={event => dragCargoImage(event, reviewTarget.current?.digest)}>
        <span className="workshop-illustration"><EntityIcon kind="registry" size={32} /></span>
        <div className="workshop-sign">
          <strong id={`${titleId}-registry`}>Container registry</strong>
          {publishActionAvailable ?
            <button type="button" className="workshop-action" onClick={() => {
              registryStation.current?.focus({ preventScroll: true })
              onPublish()
            }}>{publishLabel}</button>
            : <small>{registryStatus}</small>}
          {dragDigest && <small className="workshop-drag-label" title={dragDigest}>Drag selected image · {dragDigest.slice(7, 19)}</small>}
          <button type="button" className="workshop-map-link" onClick={() => openInspector('cargo')}>View images</button>
        </div>
      </div>
      {localDocker && <div className="workshop-station workshop-berth" data-occupied={Boolean(berth?.containerId)} data-status={runtime.error ? 'stale' : berth?.status}
        data-compatible={inspector === 'cargo' && Boolean(dragDigest)}
        onDragOver={event => {
          if (reviewTarget.current && event.dataTransfer.types.includes(imageDragType)) {
            event.preventDefault()
            event.dataTransfer.dropEffect = 'copy'
          }
        }}
        onDrop={event => {
          if (!event.dataTransfer.types.includes(imageDragType)) return
          event.preventDefault()
          if (reviewTarget.current?.digest === event.dataTransfer.getData(imageDragType)) reviewTarget.current.open()
        }}>
        <span className="workshop-illustration workshop-berth-art"><EntityIcon kind="deployment" size={32} /></span>
        <div className="workshop-sign">
          <strong>Local runtime</strong>
          <small role="status">{runtime.error ? 'Runtime unavailable' : !runtime.state ? 'Connecting…' : berth?.status === 'Removed' ? 'Empty' : berthLabel(berth)}</small>
          <button type="button" className="workshop-map-link" onClick={() => openInspector('berth')}>Inspect runtime</button>
        </div>
      </div>}
    </div>
    <footer className="workshop-footer">
      <div className="workshop-feedback">
        <p id={instructionsId} role="status">{archive
          ? <><strong>{archive.name}</strong> · Drag the package or select Build plan to review the inputs.</>
          : status ? <><strong>{status}</strong>{parcel && <> · {parcel}</>}</>
            : onReview ? <>Choose a <code>.nupkg</code> or drop one on Build plan to build from a single package.</>
              : 'Open the container registry to browse published images.'}</p>
        {archive ? <button className="secondary" type="button" onClick={() => {
          setArchive(undefined)
          setFileError('')
        }}>Clear package</button> : onInspect && <button className="secondary" type="button" onClick={onInspect}>
          {operation?.status === 'Succeeded' && operation.kind === 'Plan' ? 'Review manifest'
            : operation?.status === 'Succeeded' && operation.kind === 'Publish' ? 'View candidate' : 'View details'}
        </button>}
      </div>
      {onInspect && connection === 'reconnecting' && <p role="status">Reconnecting to live updates…</p>}
      {onInspect && connection === 'unavailable' && <div className="workshop-feedback">
        <p role="status">Live updates are unavailable.</p>
        <button type="button" className="secondary" onClick={onReconnect}>Retry connection</button>
      </div>}
      {fileError && <p className="notice" role="alert">{fileError}</p>}
      {requestError && <p className="notice" role="alert">{requestError}</p>}
    </footer>
    {inspector && <div ref={inspectorPanel} className="workshop-drawer" tabIndex={-1}>
      {inspector === 'cargo' && !runtime.error && runtime.state?.enabled && runtime.state.canManage && !runtime.state.canLaunchHere &&
        <p className="text-sm text-muted">Local Docker can launch only images published to the local registry.</p>}
      {runtime.actionError && <p role="alert" className="notice workshop-runtime-error">{runtime.actionError}</p>}
      {inspector === 'cargo' ? <CargoYard project={project} selection={selection} update={update}
        targetRef={reviewTarget} onTargetReady={setDragDigest} base={base} releaseAction={releaseAction}
        newestPublication={operation?.kind === 'Publish' && operation.status === 'Succeeded' ? operation.id : undefined}
        canLaunch={Boolean(!runtime.error && runtime.state?.enabled && runtime.state.canManage && runtime.state.canLaunchHere)} berthOccupied={Boolean(berthOccupied)}
        launchBusy={runtime.busy} onLaunch={async draft => {
          const accepted = await runtime.launch(draft)
          if (accepted) setInspector('berth')
          return accepted
        }} /> : <BerthInspector key={berth?.launch.id} base={base} runtime={runtime} onBrowse={() => openInspector('cargo')} />}
    </div>}
    {children}
  </section>
}
