import { useEffect, useRef, useState, type ReactNode } from 'react'
import { HttpError, request, type Project, type StoredPackage } from '../api'
import { FeedSearch, newSearch, PackageAvailability, type Discovery, type Feed } from './FeedSearch'
import { FeatureSettings, protectFieldEdits, protectRemembered, removeFeatures, runtimeInputs, settingsIssue, type FieldEdit, type FeatureMemory, type Feature, type PackageFeatures } from './FeatureSettings'
import type { PlanSection } from '../workspace/navigation'
import './profile-editor.css'

interface Draft { packageIds: string[]; shellSettings: string; fieldEdits?: Record<string, string>; remembered?: FeatureMemory }
interface Profile extends Draft { planId: string | null; planStatus?: string; profilePlanId: string | null; projectRevision: number; feeds: Feed[] }
interface EditorContext { discovery: Discovery; shell: string; feature: string }
interface Saved { profilePlanId?: string | null; edited?: boolean; submitted?: boolean; planId: string | null; revision: number; draft: Draft; context?: EditorContext }
const sections = { packages: 'Packages', features: 'Features', configuration: 'Configuration', manifest: 'Manifest' } as const

export function ProfileEditor({ project, subject, token, planId, initialQuery, reviewed, section, navigate, baseImageAction }: {
  project: Project; subject?: string | null; token: string; planId?: string; initialQuery?: string; reviewed: (id: string) => void
  section: PlanSection; navigate: (section: PlanSection) => void; baseImageAction?: ReactNode
}) {
  const base = `/api/orgs/${project.organizationId}/projects/${project.id}`
  const key = JSON.stringify(['packboat.profile', subject, base])
  const [profile, setProfile] = useState<Profile>()
  const [library, setLibrary] = useState<StoredPackage[]>([])
  const [draft, setDraft] = useState<Draft>()
  const [featureLookup, setFeatureLookup] = useState<{ ids: string[]; groups: PackageFeatures[] }>()
  const [context, setContext] = useState<EditorContext>({ discovery: newSearch, shell: '', feature: '' })
  const [recovery, setRecovery] = useState<Saved>()
  const [conflict, setConflict] = useState(false)
  const [originChoice, setOriginChoice] = useState<StoredPackage>()
  const [removing, setRemoving] = useState<StoredPackage>()
  const [file, setFile] = useState<File>()
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  const [useCurrent, setUseCurrent] = useState(false)
  const [revision, retry] = useState(0)
  const libraryOptions = useRef<HTMLDetailsElement>(null)
  const libraryPicker = useRef<HTMLSelectElement>(null)
  const archiveInput = useRef<HTMLInputElement>(null)
  const findButton = useRef<HTMLButtonElement>(null)
  const reviewHeading = useRef<HTMLHeadingElement>(null)
  const configurationNav = useRef<HTMLButtonElement>(null)
  const enteringQuery = useRef(initialQuery)
  const draftRevision = useRef(0)
  const deferredSave = useRef<Saved | undefined>(undefined)
  const mounted = useRef(false)
  useEffect(() => {
    mounted.current = true
    return () => { mounted.current = false }
  }, [])
  useEffect(() => {
    draftRevision.current++
    deferredSave.current = undefined
    const abort = new AbortController()
    setError(''); setRecovery(undefined); setConflict(false); setProfile(undefined); setDraft(undefined)
    Promise.all([request<Profile>(base + '/profile' + (planId && !useCurrent ? '?planId=' + encodeURIComponent(planId) : ''), { signal: abort.signal }),
      request<StoredPackage[]>(base + '/packages', { signal: abort.signal })]).then(([source, packages]) => {
      if (abort.signal.aborted) return
      let initial: Draft = { packageIds: source.packageIds, shellSettings: source.shellSettings }
      let ui: EditorContext = { discovery: newSearch, shell: '', feature: '' }
      try {
        const saved: Saved | null = JSON.parse(sessionStorage.getItem(key) ?? 'null')
        if (saved?.submitted && saved.planId === source.planId && source.planStatus === 'Succeeded') sessionStorage.removeItem(key)
        else if (saved && typeof saved.draft?.shellSettings === 'string' && Array.isArray(saved.draft.packageIds)) {
          saved.draft = { ...saved.draft, fieldEdits: restoredEntries(saved.draft.fieldEdits, 3),
            remembered: restoredEntries(saved.draft.remembered, 2) }
          if (saved.planId === source.planId && (saved.profilePlanId === undefined || saved.profilePlanId === source.profilePlanId) && saved.revision === source.projectRevision && saved.draft.packageIds.every(id => packages.some(p => p.id === id))) {
            initial = saved.draft
            if (saved.context) ui = saved.context
          } else if (saved.edited !== false) setRecovery(saved)
        }
      } catch { /* Tab storage can be unavailable. */ }
      if (enteringQuery.current) ui = { ...ui, discovery: { ...ui.discovery, q: enteringQuery.current, picked: undefined } }
      setContext(ui); setLibrary(packages); setProfile(source); setDraft(initial)
    }, reason => { if (!abort.signal.aborted) setError(reason.message) })
    return () => abort.abort()
  }, [base, key, planId, project.revision, revision, useCurrent])

  const selectedIds = draft?.packageIds
  const groups = featureLookup?.ids === selectedIds ? featureLookup?.groups : undefined
  useEffect(() => {
    if (!selectedIds) return
    const abort = new AbortController()
    Promise.all(selectedIds.map(async id => {
      const pkg = library.find(p => p.id === id)!
      try {
        const features = await request<Feature[]>(base + '/packages/' + id + '/features', { signal: abort.signal })
        return { name: pkg.packageId, features: features.filter(f => typeof f.id === 'string' && f.id) }
      } catch (reason) { return { name: pkg.packageId, features: [], error: (reason as Error).message } }
    })).then(value => {
      if (abort.signal.aborted) return
      setFeatureLookup({ ids: selectedIds, groups: value })
      const saved = deferredSave.current
      if (saved?.draft.packageIds === selectedIds) {
        deferredSave.current = undefined
        saveSnapshot(key, saved, value)
      }
    })
    return () => abort.abort()
  }, [base, selectedIds, library])
  function persist(next: Draft, ui: EditorContext, sourceId = profile?.planId, submitted = false) {
    draftRevision.current++
    if (settingsIssue(next.shellSettings)) { deferredSave.current = undefined; return }
    const edited = next.shellSettings !== profile?.shellSettings || !!Object.keys(next.fieldEdits ?? {}).length ||
      JSON.stringify(next.packageIds) !== JSON.stringify(profile?.packageIds)
    const saved: Saved = { planId: sourceId ?? null, profilePlanId: submitted ? sourceId : profile?.profilePlanId, submitted,
      edited, revision: profile?.projectRevision ?? project.revision, draft: next, context: ui }
    if (featureLookup?.ids !== next.packageIds) { deferredSave.current = saved; return }
    deferredSave.current = undefined
    saveSnapshot(key, saved, featureLookup.groups)
  }
  function update(next: Draft) { setError(''); setDraft(next); persist(next, context) }
  function changeContext(next: EditorContext) { setContext(next); if (draft) persist(draft, next) }
  function changeSettings(shellSettings: string, edit?: FieldEdit, remembered = draft?.remembered) {
    if (!draft) return
    const runtime = runtimeInputs(shellSettings, groups ?? [])
    if (runtime) { setError(runtime.issue); return }
    const fieldEdits = { ...draft.fieldEdits }
    if (edit?.text !== undefined) fieldEdits[edit.key] = edit.text
    else if (edit) delete fieldEdits[edit.key]
    update({ ...draft, shellSettings, fieldEdits, remembered })
  }
  function select(pkg: StoredPackage) {
    if (!draft) return
    setError('')
    const same = draft.packageIds.find(id => library.find(p => p.id === id)?.packageId.toLowerCase() === pkg.packageId.toLowerCase())
    update({ ...draft, packageIds: same ? draft.packageIds.map(id => id === same ? pkg.id : id) : [...draft.packageIds, pkg.id] })
    setOriginChoice(undefined); setMessage((pkg.title || pkg.packageId) + ' ' + pkg.version + ' selected.')
  }
  async function imported(receipt: { id: string }, requestedFeed?: string) {
    const rows = await request<StoredPackage[]>(base + '/packages')
    const pkg = rows.find(p => p.id === receipt.id)
    if (!pkg) throw Error('This package is unavailable in the package library.')
    setLibrary(rows)
    if (requestedFeed && requestedFeed !== pkg.feedId) setOriginChoice(pkg)
    else select(pkg)
  }
  function removedSettings(pkg: StoredPackage) {
    if (!groups || !draft || groups.some(g => g.error)) return { settings: draft?.shellSettings ?? '', affected: [], retired: [] as string[] }
    const others = new Set(groups.filter(g => g.name !== pkg.packageId).flatMap(g => g.features.map(f => f.id.toLowerCase())))
    const retired = groups.find(g => g.name === pkg.packageId)?.features.map(f => f.id).filter(id => !others.has(id.toLowerCase())) ?? []
    return { ...removeFeatures(draft.shellSettings, retired), retired: retired.map(id => id.toLowerCase()) }
  }
  function remove(pkg: StoredPackage) {
    if (!draft) return
    const { settings, retired } = removedSettings(pkg)
    const keep = ([key]: [string, unknown]) => !retired.includes(String(JSON.parse(key)[1]).toLowerCase())
    update({ ...draft, packageIds: draft.packageIds.filter(id => id !== pkg.id), shellSettings: settings,
      remembered: Object.fromEntries(Object.entries(draft.remembered ?? {}).filter(keep)),
      fieldEdits: Object.fromEntries(Object.entries(draft.fieldEdits ?? {}).filter(keep)) })
    setRemoving(undefined)
    setMessage((pkg.title || pkg.packageId) + ' removed from the draft.')
  }
  async function upload() {
    if (!file) return
    setBusy(true); setError('')
    try {
      await imported(await request<{ id: string }>(base + '/packages', { method: 'POST', headers: { 'X-CSRF': token, 'Content-Type': 'application/octet-stream' }, body: file }))
      setFile(undefined); if (archiveInput.current) archiveInput.current.value = ''
    } catch (reason) { setError((reason as Error).message) }
    finally { setBusy(false) }
  }
  async function review() {
    if (!profile || !draft || !canResolve) return
    const from = location.href
    const submittedRevision = draftRevision.current
    setBusy(true); setError('')
    try {
      const envelope = JSON.stringify({ packageIds: draft.packageIds, projectRevision: profile.projectRevision, profilePlanId: profile.profilePlanId })
      // The settings document was checked above. Keep its exact JSON number text for review.
      const plan = await request<{ id: string }>(base + '/profile/plans', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF': token },
        body: envelope.slice(0, -1) + ',"shellSettings":' + draft.shellSettings + '}' })
      if (!mounted.current) return
      if (draftRevision.current !== submittedRevision) {
        setError('An earlier draft was submitted. Reopen the current settings to review your newer changes.')
        setConflict(true)
        return
      }
      persist(draft, context, plan.id, true)
      if (location.href === from) reviewed(plan.id)
    } catch (reason) {
      if (!mounted.current || draftRevision.current !== submittedRevision) return
      setError(reason instanceof SyntaxError ? 'Check the shell settings JSON in Configuration before reviewing.' : (reason as Error).message)
      setConflict(reason instanceof HttpError && reason.status === 409)
    } finally { if (mounted.current) setBusy(false) }
  }
  if (!draft || !profile) return error ? <div role="alert">{error} <button type="button" className="secondary" onClick={() => retry(v => v + 1)}>Retry</button></div>
    : <p role="status">Loading build plan…</p>
  const runtime = runtimeInputs(draft.shellSettings, groups ?? [])
  const selected = draft.packageIds.map(id => library.find(p => p.id === id)!)
  const settingsProblem = Object.keys(draft.fieldEdits ?? {}).length
    ? 'Finish or discard incomplete configuration fields in Configuration before reviewing.'
    : settingsIssue(draft.shellSettings) ?? runtime?.issue
  const canResolve = Boolean(selected.length && groups && !project.needsBaseImage && !settingsProblem && !busy)
  const reviewAction = selected.length > 0 && <button className="primary" type="button" disabled={busy} onClick={() => {
    navigate('manifest')
    requestAnimationFrame(() => reviewHeading.current?.focus())
  }}>Review build plan</button>
  const sourceName = (pkg: StoredPackage) => profile.feeds.find(f => f.id === pkg.feedId)?.name ?? (pkg.sourceFeed ? 'Previously imported feed' : 'Uploaded archive')
  function openVersions(pkg: StoredPackage) {
    if (!pkg.feedId) {
      if (libraryOptions.current) libraryOptions.current.open = true
      libraryPicker.current?.focus()
      return
    }
    changeContext({ ...context, discovery: { ...context.discovery, q: pkg.packageId, source: pkg.feedId, picked: { feedId: pkg.feedId!, id: pkg.packageId, version: pkg.version } } })
    navigate('discover')
  }
  if (recovery) return <div className="panel grid gap-3"><h2>This draft has a different starting plan</h2>
    <p>Review your saved choices before applying them to the current service settings.</p>
    <ul>{recovery.draft.packageIds.map(id => { const p = library.find(row => row.id === id); return <li key={id}>{p ? p.packageId + ' ' + p.version : 'Unavailable package · ' + id}</li> })}</ul>
    {groups?.every(group => !group.error) && recovery.draft.packageIds.every(id => draft.packageIds.includes(id)) &&
      <details><summary>Saved shell settings</summary><pre className="whitespace-pre-wrap">{runtimeInputs(recovery.draft.shellSettings, groups)?.cleaned ?? recovery.draft.shellSettings}</pre></details>}
    <div className="plan-actions"><button className="primary" disabled={!recovery.draft.packageIds.every(id => library.some(p => p.id === id))}
      onClick={() => { update(recovery.draft); setRecovery(undefined) }}>Apply saved draft</button>
      <button className="secondary" onClick={() => { update(draft); setRecovery(undefined) }}>Discard saved draft and use current plan</button></div></div>
  const errorNotice = error && <div className="notice" role="alert">{error} {conflict && <button className="secondary" onClick={() => { setUseCurrent(true); retry(v => v + 1) }}>Reopen current settings</button>}</div>
  return <div className="grid min-w-0 gap-4">
    <nav aria-label="Build plan sections" className="plan-nav">{Object.entries(sections).map(([id, label]) =>
      <button key={id} ref={id === 'configuration' ? configurationNav : undefined} disabled={busy} aria-current={(section === 'discover' ? 'packages' : section) === id ? 'page' : undefined}
        onClick={() => navigate(id as PlanSection)}>{label}</button>)}</nav>
    <div className="panel grid min-w-0 gap-4">
      {section === 'discover' && <FeedSearch base={base} feeds={profile.feeds} token={token} disabled={busy} selected={selected}
        action={!originChoice && reviewAction}
        discovery={context.discovery} change={discovery => { setOriginChoice(undefined); changeContext({ ...context, discovery }) }}
        importPackage={imported} onImporting={setBusy} done={() => { navigate('packages'); requestAnimationFrame(() => findButton.current?.focus()) }}/>}
      {originChoice && section === 'discover' && <div role="alert" className="notice grid gap-2"><p>This exact archive is already stored from {sourceName(originChoice)}. Use that stored copy in this plan?</p>
        <div className="plan-actions"><button className="secondary" onClick={() => select(originChoice)}>Use stored copy</button><button className="secondary" onClick={() => setOriginChoice(undefined)}>Cancel</button></div></div>}
      {section === 'packages' && <section aria-label="Selected packages"><div className="plan-heading"><h2>Selected packages</h2>
        <div className="plan-actions">{reviewAction}
          <button ref={findButton} className={selected.length ? 'secondary' : 'primary'} onClick={() => navigate('discover')}>Add packages</button>
        </div></div>
        {!selected.length && <p>Choose your first package to start this plan.</p>}
        {selected.map(pkg => <article className="plan-package" key={pkg.id}><div><h3>{pkg.title || pkg.packageId}</h3>
          {pkg.description && <p>{pkg.description}</p>}<small>{pkg.packageId} · {sourceName(pkg)}</small></div>
          <div><small>Selected</small><strong>{pkg.version}</strong></div><div className="plan-availability"><small>Latest eligible</small>
            <PackageAvailability key={pkg.id + context.discovery.prerelease} base={base} pkg={pkg} prerelease={context.discovery.prerelease}/></div>
          <div className="plan-actions">{(pkg.feedId || library.some(p => p.packageId === pkg.packageId && p.id !== pkg.id)) &&
              <button className="secondary" onClick={() => openVersions(pkg)}>Change version</button>}
            <button className="plan-text" disabled={busy || !groups} aria-label={'Remove ' + pkg.packageId} onClick={() => {
              if (removedSettings(pkg).affected.length) setRemoving(pkg); else remove(pkg)
            }}>Remove</button></div></article>)}
        {removing && <div className="notice" role="alert"><p>Remove {removing.title} and its package-specific feature settings from the draft?</p><ul>{removedSettings(removing).affected.map(name => <li key={name}>{name}</li>)}</ul><div className="plan-actions">
          <button className="secondary" onClick={() => remove(removing)}>Remove package and settings</button><button className="secondary" onClick={() => setRemoving(undefined)}>Keep package</button></div></div>}
        <p className="plan-policy">{context.discovery.prerelease ? 'Includes prerelease versions.' : 'Showing stable releases.'}</p>
        <details className="plan-extra" ref={libraryOptions}><summary>Package library and archives</summary><div className="grid gap-3">
          <label>Add from package library<select ref={libraryPicker} value="" aria-label="Add from package library" disabled={busy} onChange={e => select(library.find(p => p.id === e.target.value)!)}>
            <option value="" disabled>Select a stored package</option>{library.filter(p => !draft.packageIds.includes(p.id)).map(p => <option key={p.id} value={p.id}>{p.title} · {p.packageId} {p.version} · {sourceName(p)}</option>)}</select></label>
          <label>Package archive<input ref={archiveInput} type="file" accept=".nupkg" onChange={e => setFile(e.target.files?.[0])}/></label>
          <button className="secondary justify-self-start" disabled={busy || !file} onClick={() => void upload()}>Import archive into package library{file && ' · ' + file.name}</button></div></details>
      </section>}
      {(section === 'features' || section === 'configuration') && (runtime ? <form className="notice grid gap-2" onSubmit={event => {
        event.preventDefault()
        let cleaned: string
        try { cleaned = runtime.replaceShared(new FormData(event.currentTarget)) }
        catch { setError('Use a JSON string in double quotes, a number, true or false for each replacement.'); return }
        changeSettings(cleaned, undefined, protectRemembered(draft.remembered, groups ?? []))
      }}>
        <p role="alert">{runtime.issue}</p>
        {runtime.shared.length > 0 && <p>Other settings use these values too. Enter non-sensitive replacements as JSON.
          Reloading before you finish will discard your changes.</p>}
        {runtime.shared.map((label, index) => <label className="grid min-w-0 max-w-md gap-1 wrap-anywhere" key={label}>Replacement for {label}
          <input className="field min-w-0" type="text" required autoComplete="off" name={String(index)} placeholder='"Public label"' /></label>)}
        <button className="secondary justify-self-start" type="submit">Remove runtime inputs from draft</button></form>
        : groups ? <FeatureSettings groups={groups} settings={draft.shellSettings} action={reviewAction}
        configuration={section === 'configuration'} pickedShell={context.shell} pickShell={shell => changeContext({ ...context, shell })}
        pickedFeature={context.feature} pickFeature={feature => changeContext({ ...context, feature })}
        configure={feature => { changeContext({ ...context, feature }); navigate('configuration') }}
        onChange={changeSettings} remembered={draft.remembered ?? {}} edits={draft.fieldEdits ?? {}} pending={edit => changeSettings(draft.shellSettings, edit)}/> : <p role="status">Reading package features…</p>)}
      {section === 'manifest' && <section className="plan-review grid gap-3"><div className="plan-heading"><h2 ref={reviewHeading} tabIndex={-1}>Review build plan</h2>
        <button className="primary" disabled={!canResolve} onClick={() => void review()}>Resolve build manifest</button></div>
        <p>Resolve the selected packages and freeze the draft settings. You can inspect the resolved manifest before building the image.</p>
        {!selected.length && <div className="notice plan-actions"><span>Choose at least one package before resolving the manifest.</span>
          <button className="secondary" type="button" onClick={() => navigate('packages')}>Open selected packages</button></div>}
        {project.needsBaseImage && <div className="notice plan-actions"><span>Choose a base image before reviewing a build plan.</span>
          {baseImageAction ?? <span>Ask an organization owner to configure this service.</span>}</div>}
        {settingsProblem && <div className="notice" role="alert">{settingsProblem}</div>}
        {errorNotice}
        {selected.length > 0 && !groups && <p role="status">Reading package features…</p>}
        {groups?.some(group => group.error) && <p className="text-sm text-muted">Some feature metadata could not be read. You can use documented settings and resolve the manifest.</p>}
        {(selected.length > 0 || settingsProblem) && <button className="plan-text justify-self-start" type="button" disabled={busy} onClick={() => {
          navigate('configuration')
          configurationNav.current?.focus()
        }}>Edit configuration</button>}
        {selected.map(p => <div key={p.id} className="plan-result"><div><strong>{p.title}</strong><small>{p.packageId} · {sourceName(p)}</small></div><div><small>Selected</small><strong>{p.version}</strong></div></div>)}
        {profile.planId && <button className="plan-text" onClick={() => reviewed(profile.planId!)}>Open previous plan record</button>}</section>}
      {section !== 'manifest' && errorNotice}
      {message && <p role="status" className="text-sm">{message}</p>}
    </div>
  </div>
}

function saveSnapshot(key: string, saved: Saved, groups: PackageFeatures[]) {
  if (groups.some(group => group.error)) return
  const runtime = runtimeInputs(saved.draft.shellSettings, groups)
  if (runtime?.shared.length) {
    // The previous package selection may already have saved the sensitive value.
    // Never persist it or a broken reference while waiting for the replacement.
    try { sessionStorage.removeItem(key) } catch { /* Tab storage can be disabled. */ }
    return
  }
  const draft = { ...saved.draft, shellSettings: runtime?.cleaned ?? saved.draft.shellSettings,
    fieldEdits: protectFieldEdits(saved.draft.fieldEdits, groups),
    remembered: protectRemembered(saved.draft.remembered, groups) }
  try { sessionStorage.setItem(key, JSON.stringify({ ...saved, draft })) }
  catch { /* Keep editing in memory. */ }
}

function restoredEntries<T>(stored: Record<string, T> | undefined, maxParts: 2 | 3) {
  if (!stored || typeof stored !== 'object' || Array.isArray(stored)) return
  return Object.fromEntries(Object.entries(stored).filter(([key, value]) => {
    try {
      const parts: unknown = JSON.parse(key)
      return Array.isArray(parts) && parts.length >= 2 && parts.length <= maxParts &&
        parts.every(part => typeof part === 'string') && (maxParts === 2 || typeof value === 'string')
    } catch { return false }
  }))
}
