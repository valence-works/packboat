import { useRef, useState, type FormEvent } from 'react'
import { callProject, request, type Project } from '../api'

type Watch = { enabled: boolean; packageId: string; versionRange: string; includePrerelease: boolean; revision: number }
type Settings = {
  watch: Watch | null; hasAssignedFeed: boolean; canConfigure: boolean
  baseline: { buildId: string; packageId: string; version: string; matchesProject: boolean } | null
}

export function AutomaticBuildWatch({ project, base, token }: { project: Project; base: string; token: string }) {
  const [settings, setSettings] = useState<Settings>()
  const [draft, setDraft] = useState<Watch>()
  const [notice, setNotice] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [loading, setLoading] = useState(false)
  const loadSequence = useRef(0)
  const url = base + '/automatic-builds'

  async function load() {
    const sequence = ++loadSequence.current
    setLoading(true)
    setError('')
    try {
      const current = await request<Settings>(url)
      if (sequence !== loadSequence.current) return false
      setSettings(current)
      setDraft(current.watch ?? {
        enabled: false, packageId: current.baseline?.packageId ?? '', versionRange: '', includePrerelease: false, revision: 0,
      })
      return true
    } catch (reason) {
      if (sequence === loadSequence.current)
        setError(reason instanceof Error ? reason.message : 'Could not load automatic build settings.')
      return false
    } finally { if (sequence === loadSequence.current) setLoading(false) }
  }

  async function save(event: FormEvent) {
    event.preventDefault()
    if (!draft || loading) return
    setBusy(true)
    setNotice('')
    setError('')
    try {
      if (draft.enabled) await callProject(project, token, '/automatic-builds', { method: 'PUT', body: {
        package: draft.packageId, versions: draft.versionRange, prereleases: draft.includePrerelease, basedOn: draft.revision } })
      else await callProject(project, token, '/automatic-builds?basedOn=' + draft.revision, { method: 'DELETE' })
      if (await load()) setNotice(draft.enabled ? 'Package watch saved.' : 'Automatic builds are off.')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Could not save this watch.') }
    finally { setBusy(false) }
  }

  return <details className="panel" onToggle={event => {
    if (event.currentTarget.open) { setNotice(''); void load() }
  }}>
    <summary className="cursor-pointer font-semibold">Automatic builds</summary>
    {error && <p className="notice mt-3" role="alert">{error}</p>}
    {notice && <p className="mt-3 text-success" role="status">{notice}</p>}
    {settings && <div className="mt-3 grid gap-3">
      <p className="text-sm text-muted">{settings.baseline
        ? `Explicit baseline · ${settings.baseline.packageId} ${settings.baseline.version}`
        : 'A verified explicit build is required before this watch can run.'}</p>
      {settings.baseline && !settings.baseline.matchesProject &&
        <p className="text-sm text-muted">Verify a new explicit build to use the current service settings.</p>}
      {!settings.hasAssignedFeed && <p className="text-sm text-muted">Assign a package feed to enable the watch.</p>}
      {settings.canConfigure && draft ? <form className="max-w-xl" onSubmit={event => void save(event)}>
      <fieldset className="grid gap-3" disabled={busy || loading}>
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={draft.enabled} disabled={!settings.hasAssignedFeed && !draft.enabled}
            onChange={event => setDraft({ ...draft, enabled: event.target.checked })} /> Enable automatic builds
        </label>
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="grid min-w-0 gap-1">Watched package
            <input className="field" required disabled={!draft.enabled} maxLength={100} value={draft.packageId}
              onChange={event => setDraft({ ...draft, packageId: event.target.value })} />
          </label>
          <label className="grid min-w-0 gap-1">Allowed version range
            <input className="field" required disabled={!draft.enabled} maxLength={240} placeholder="[1.0,2.0)" value={draft.versionRange}
              onChange={event => setDraft({ ...draft, versionRange: event.target.value })} />
          </label>
        </div>
        <p className="text-sm text-muted">Watch the root package of the explicit baseline.</p>
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={draft.includePrerelease} disabled={!draft.enabled}
            onChange={event => setDraft({ ...draft, includePrerelease: event.target.checked })} /> Include prereleases
        </label>
        <button className="primary justify-self-start">Save package watch</button>
      </fieldset>
      </form> : <p>{settings.watch?.enabled
        ? `Watching ${settings.watch.packageId} ${settings.watch.versionRange}` : 'Automatic builds are off.'}</p>}
    </div>}
  </details>
}
