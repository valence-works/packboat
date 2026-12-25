import { useEffect, useRef, useState, type ReactNode } from 'react'
import { request } from '../api'
import { berthReserved, useLocalBerth } from '../builds/WorkshopCargo'
import { EntityIcon, Inspector, StatusBadge } from '../design/Primitives'
import { OrchardFacts } from '../runtime/OrchardTemplate'
import { PlacementDeploymentHeader } from '../runtime/PlacementDeploymentHeader'
import { BerthHistory, JournalLink } from './BerthHistory'
import { phaseLabels, type BerthObservation } from './BerthArtwork'

export type HarborRuntime = ReturnType<typeof useLocalBerth>
type Tab = 'Overview' | 'Logs' | 'Config' | 'History'

export function HarborRuntimeInspector({ base, projectName, runtime, observed, onWorkshop, organizationRuntime = false, projectRuntime = false,
  launchId, historyOpen, onHistory, historyHref, historyScope, onBrowseCargo, placement, managedResource, affectedServices }: {
  managedResource?: boolean; affectedServices?: string[]
  base: string; projectName: string; runtime: HarborRuntime; observed?: BerthObservation; onWorkshop?: () => void; organizationRuntime?: boolean; projectRuntime?: boolean
  launchId?: string; historyOpen?: boolean; onHistory?: (launchId?: string, open?: boolean) => void
  historyHref?: (launchId?: string) => string; historyScope?: string; onBrowseCargo?: () => void
  placement?: { environment?: string; application?: string; actions?: ReactNode }
}) {
  const run = runtime.state?.run
  const [tab, setTab] = useState<Tab>('Overview')
  const logsTab = useRef<HTMLButtonElement>(null)
  const [localLaunch, setLocalLaunch] = useState<string>()
  const [stopReview, reviewStop] = useState<string>()
  const stopImpact = affectedServices?.length ? JSON.stringify([run?.launch.id,...affectedServices]) : undefined
  const [removingId, setRemovingId] = useState<string>()
  const removing = Boolean(run && removingId === run.launch.id)
  const [log, setLog] = useState<{ url: string; text: string; failed?: boolean }>()
  const live = Boolean(runtime.state?.enabled && !runtime.error)
  const vacant = live && observed?.occupied === false && !berthReserved(run)
  const phase = observed?.phase
  const standard = Boolean(placement || organizationRuntime || projectRuntime)
  const status = standard && phase === 'empty' ? 'No active deployment' : phase ? phaseLabels[phase] : 'Connecting'
  const running = live && run?.status === 'Running'
  const readiness = running && run.health ? run.health : undefined
  const logsAvailable = Boolean(live && run?.containerId && !run.launch.source?.container?.secrets)
  const container = run?.launch.source?.container
  const tcp = running && run.hostPort && !run.launch.appPath ? `127.0.0.1:${run.hostPort}` : undefined
  const endpoint = running && run.hostPort && run.launch.appPath ? `http://127.0.0.1:${run.hostPort}${run.launch.appPath}` : undefined
  const separator = run?.image.lastIndexOf('@') ?? -1
  const image = separator >= 0 ? run?.image.slice(0, separator) : run?.image
  const digest = separator >= 0 ? run?.image.slice(separator + 1) : undefined
  const canAct = live && !runtime.busy && runtime.state?.canManage
  const bootstrap = run?.launch.source?.template?.projectionTarget?.disposableBootstrap === true
  const restartable = run?.containerId && ['Created','Exited','Stopped'].includes(run.status)
  const removable = !managedResource && run?.containerId && ['Created','Exited','Stopped','Dead'].includes(run.status)
  const showHistory = onHistory ? Boolean(historyOpen || launchId) : tab === 'History'
  const showTab = showHistory ? 'History' : tab === 'Logs' && !logsAvailable ? 'Overview' : tab
  function openHistory(id?: string) {
    if (onHistory) onHistory(id, true)
    else { setTab('History'); setLocalLaunch(id) }
  }
  function selectTab(next: Tab) {
    if (next === 'History') openHistory()
    else {
      if (showHistory) onHistory?.(undefined, false)
      setTab(next)
    }
  }
  const logUrl = run && `${base}/berth/${run.launch.id}/logs`

  const displayedLog = log?.url === logUrl ? log : undefined

  useEffect(() => {
    if (showTab !== 'Logs' || !logUrl) return
    const abort = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    setLog(undefined)
    async function read() {
      try {
        const value = await request<{ text: string }>(logUrl!, { signal: abort.signal })
        if (!abort.signal.aborted) setLog({ url: logUrl!, text: value.text || 'No container output yet.' })
      } catch (reason) {
        if (!abort.signal.aborted) setLog({ url: logUrl!, text: reason instanceof Error ? reason.message : 'Container logs could not be read.', failed: true })
      }
      if (!abort.signal.aborted && running) timer = setTimeout(read, 2000)
    }
    void read()
    return () => { abort.abort(); clearTimeout(timer) }
  }, [showTab, logUrl, running])

  const template = run?.launch.source?.template
  const reviewedDestination = template?.placement
  const environment = placement?.environment ?? reviewedDestination?.environmentName
  const content = <>
    {!standard && <p className="harbor-project-name"><EntityIcon kind="project" size={22}/>{projectName}</p>}
    {run?.launch.name && !vacant && !showHistory && <h3>{run.launch.name}</h3>}
    <div className="harbor-badges">
      {showHistory && <span>{standard ? 'Current deployment' : 'Current Berth'}</span>}
      <StatusBadge tone={phase === 'running' ? 'success' : phase === 'failed' || phase === 'dead' ? 'error' : phase === 'unavailable' || phase === 'unknown' ? 'warning' : 'neutral'}>{status}</StatusBadge>
      {running && template && <StatusBadge tone={run.readiness === 'Healthy' ? 'success' : run.readiness === 'Unhealthy' ? 'warning' : 'neutral'}>{placement ? 'Application HTTP readiness' : 'HTTP probe'} · {run.readiness ?? 'Unknown'}</StatusBadge>}
      {running && (placement || readiness || !template) && <StatusBadge tone={readiness === 'healthy' ? 'success' : readiness === 'unhealthy' ? 'error' : 'neutral'}>
        {placement ? 'Container health: ' + (readiness ?? 'Unknown') : readiness ? 'Health: ' + readiness : 'Readiness unknown'}
      </StatusBadge>}
    </div>
    {placement?.actions}
    <nav className="harbor-tabs" aria-label={standard ? 'Deployment details' : 'Berth details'}>
      {(['Overview','Logs','Config','History'] as const).map(item => <button key={item} type="button" aria-current={showTab === item ? 'page' : undefined}
        ref={placement && item === 'Logs' ? logsTab : undefined}
        disabled={item === 'Logs' && !logsAvailable} onClick={() => selectTab(item)}>{item}</button>)}
    </nav>
    {runtime.error && <p className="harbor-feedback" role="alert">{runtime.error}{run && ' Showing the last known observation.'}</p>}
    {runtime.actionError && <p className="harbor-feedback" role="alert">Request failed. {runtime.actionError} Check launch history for the recorded outcome.</p>}
    {!showHistory && run?.error && <p className="harbor-feedback" role="alert">{run.error}</p>}
    {showHistory ? <BerthHistory base={base} scope={historyScope} launchId={onHistory ? launchId : localLaunch}
      href={historyHref} onOpen={openHistory}
      observation={JSON.stringify([run?.launch.id, run?.status, run?.containerId, runtime.error])}/> :
      showTab === 'Logs' ? <div className="harbor-log"><h3>Container output</h3>
      <pre aria-label="Container logs" role={displayedLog?.failed ? 'alert' : undefined}>{displayedLog?.text ?? 'Loading logs…'}</pre></div> :
      showTab === 'Config' ? <dl className="harbor-facts">
        {run?.launch.source?.template && <OrchardFacts binding={run.launch.source.template} recorded/>}
        <dt>Execution target</dt><dd>Local Docker</dd>
        {run && <><dt>{vacant ? 'Last launch ID' : 'Launch ID'}</dt><dd><JournalLink href={historyHref?.(run.launch.id)} onOpen={() => openHistory(run.launch.id)}><code>{run.launch.id}</code></JournalLink></dd>
          {run.launch.publicationId && <><dt>Publication ID</dt><dd><code>{run.launch.publicationId}</code></dd></>}
          {run.launch.source && <><dt>Source registry</dt><dd><code>{run.launch.source.registry}</code></dd>
            <dt>Selected reference</dt><dd><code>{run.launch.source.reference}</code></dd>
            <dt>Source digest</dt><dd><code>{run.launch.source.sourceDigest}</code></dd>
            <dt>Platform</dt><dd>{run.launch.source.platform}</dd></>}
          {run.launch.containerPort != null && <><dt>Container port</dt><dd>{run.launch.containerPort}/tcp</dd>
            {run.launch.appPath && <><dt>App path</dt><dd><code>{run.launch.appPath}</code></dd></>}</>}
          {container?.serviceName && <><dt>Service name</dt><dd><code>{container.serviceName}</code></dd></>}
          {container?.dependency && <><dt>Connects to</dt><dd><code>{container.dependency.name}</code></dd></>}
          {container && <><dt>Restart policy</dt><dd>{container.restart}</dd></>}
          {container?.user && <><dt>Container user</dt><dd>{container.user}</dd></>}
          {container?.variables && <><dt>Environment variables</dt><dd>{container.variables}</dd></>}
          {container?.secrets && <><dt>Secrets</dt><dd>{container.secrets} · hidden</dd></>}
          {container?.volume && <><dt>Volume</dt><dd>{container.volume.name} → {container.volume.mountPath}</dd></>}
          {run.containerName && <><dt>Container name</dt><dd><code>{run.containerName}</code></dd></>}
          {run.containerId && <><dt>Container ID</dt><dd><code>{run.containerId}</code></dd></>}
          {run.exitCode != null && <><dt>Exit code</dt><dd>{run.exitCode}</dd></>}
        </>}
      </dl> : <dl className="harbor-facts">
        {image && !vacant && <><dt>Image</dt><dd><code>{image}</code></dd></>}
        {digest && !vacant && <><dt>Digest</dt><dd><details><summary>{digest.slice(0, 20)}…</summary><code>{digest}</code></details></dd></>}
        {run?.launch.source && !vacant && <><dt>Provenance</dt><dd>External registry image</dd><dt>Verification</dt><dd>{run.launch.source.verification}</dd></>}
        <dt>Target</dt><dd>Local Docker</dd>
        {placement && run && !vacant && <>
          {reviewedDestination && <>
            <dt>Physical engine</dt><dd><code>{reviewedDestination.engine}</code></dd>
            <dt>Placement target</dt><dd><code>{reviewedDestination.targetId}</code></dd>
          </>}
          {run.launch.source && <><dt>Image platform</dt><dd>{run.launch.source.platform}</dd></>}
          {template && <><dt>Docker volume</dt><dd><code>{template.volumeName}</code> · {template.storageState} at review</dd></>}
          <dt>Launch ID</dt><dd><JournalLink href={historyHref?.(run.launch.id)} onOpen={() => openHistory(run.launch.id)}><code>{run.launch.id}</code></JournalLink></dd>
        </>}
        {runtime.error && runtime.state?.enabled && <><dt>Last known occupancy</dt><dd>{run?.containerId ? 'Container retained' : 'No container recorded'}</dd>
          {run && <><dt>Last observed state</dt><dd>{run.status}</dd></>}</>}
        {!vacant && container?.volume && <><dt>Persistent storage</dt><dd><code>{container.volume.name}</code> → <code>{container.volume.mountPath}</code></dd></>}
        {!vacant && container?.secrets && <><dt>Logs</dt><dd>Hidden for deployments with secrets</dd></>}
        <dt>{tcp ? 'TCP endpoint' : 'Endpoint'}</dt><dd>{tcp ? <code>{tcp}</code> : endpoint ? <code>{endpoint.slice('http://'.length)}</code> : 'No observed endpoint'}</dd>
        {vacant && (!standard || phase !== 'empty') && <><dt>Occupancy</dt>
          <dd>{standard ? 'No container occupies this runtime.' : 'The pad is vacant.'}</dd></>}
      </dl>}
    <div className="harbor-actions">
      {!showHistory && run?.error && <JournalLink href={historyHref?.(run.launch.id)} onOpen={() => openHistory(run.launch.id)}>View launch record</JournalLink>}
      {!showHistory && vacant && onBrowseCargo && <button className="harbor-primary-action" type="button" onClick={onBrowseCargo}>Browse Cargo Yard</button>}
      {!showHistory && endpoint && <a className="harbor-primary-action" href={endpoint} target="_blank" rel="noreferrer">Open app <span aria-hidden="true">↗</span></a>}
      {!showHistory && logsAvailable && showTab !== 'Logs' && <button type="button" onClick={() => {
        setTab('Logs')
        logsTab.current?.focus()
      }}>View logs</button>}
      {!showHistory && live && run && runtime.state?.canManage && <>
        {(running || run.status === 'Restarting') && (stopImpact && stopReview === stopImpact ?
          <div className="harbor-confirm">
            <p>Stop this resource? {affectedServices?.join(', ')} will lose access until it restarts.</p>
            <button type="button" disabled={!canAct} onClick={() => {reviewStop(undefined);void runtime.stop(run.launch.id)}}>Confirm stop</button>
            <button type="button" onClick={() => reviewStop(undefined)}>Cancel</button>
          </div> : <button type="button" disabled={!canAct} onClick={() => stopImpact ? reviewStop(stopImpact) : void runtime.stop(run.launch.id)}>Stop container</button>)}
        {restartable && (bootstrap ? <p>Remove the bootstrap container and review a new deployment to continue.</p>
          : <button type="button" disabled={!canAct} onClick={() => void runtime.restart(run.launch.id)}>{run.status === 'Created' ? 'Start container' : 'Restart container'}</button>)}
        {removable && !removing && <button type="button" disabled={!canAct} onClick={() => setRemovingId(run.launch.id)}>Remove container</button>}
        {removable && removing && <div className="harbor-confirm"><p>Remove this container and its writable data? {container?.volume && <>The named volume <code>{container.volume.name}</code> will be retained. </>}{run.launch.source?.template && <>The named volume <code>{run.launch.source.template.volumeName}</code> and its site data will be retained. </>}{organizationRuntime ? 'The source image stays in its registry.' : 'The published image stays in the Cargo Yard.'}</p>
          <button type="button" disabled={!canAct} onClick={async () => { if (await runtime.remove(run.launch.id)) setRemovingId(undefined) }}>Confirm removal</button>
          <button type="button" onClick={() => setRemovingId(undefined)}>Cancel</button></div>}
      </>}
      {onWorkshop && <button className="harbor-workbench-link" type="button" onClick={onWorkshop}>Open build and publish <span aria-hidden="true">↗</span></button>}
    </div>
  </>
  if (placement) return <section className="pb-panel placement-deployment-panel" aria-label="Placement deployment receipt">
    <PlacementDeploymentHeader title={environment ? environment + ' placement' : 'Placement deployment'}
      name={placement.application ?? reviewedDestination?.serviceName} step={showHistory ? 'history' : 'receipt'} recordId={launchId}/>
    {content}
  </section>
  if (organizationRuntime || projectRuntime) return <section className="pb-panel placement-deployment-panel"
    aria-label={projectRuntime ? 'Project runtime receipt' : 'Organization deployment receipt'}>
    <PlacementDeploymentHeader title={projectRuntime ? 'Local runtime' : 'Organization deployment'} name={projectName} step={showHistory ? 'history' : 'receipt'} recordId={launchId}/>
    {content}
  </section>
  return <Inspector title="Service Berth" eyebrow="Container runtime"
    className={showHistory ? 'harbor-inspector harbor-history-inspector' : 'harbor-inspector'}>{content}</Inspector>
}
