import type { ReactNode } from 'react'
import { isFields, parseSettingsJson, printSettingsJson, type Fields, type Json } from './settingsJson'

export type FeatureMemory = Record<string, Json>
interface Setting {
  name: string; displayName?: string; jsonType?: string; defaultValue?: Json; required?: boolean; secret?: boolean
  nullable?: boolean; requirementUnknown?: boolean; defaultSource?: string; nonEmpty?: boolean
}

export interface Feature {
  id: string; displayName?: string; description?: string
  dependencies?: { featureId: string; optional?: boolean }[]
  settings?: Setting[]
}
export interface PackageFeatures { name: string; features: Feature[]; error?: string }

function fields(value: Json | undefined): Fields {
  return isFields(value) ? value : {}
}

function actualKey(object: Fields, key: string) {
  return Object.keys(object).find(entry => entry.toLowerCase() === key.toLowerCase()) ?? key
}

function jsonObject(source: string): Fields | undefined {
  try {
    const value = parseSettingsJson(source)
    if (isFields(value)) return value
  } catch { /* The raw editor can hold partial JSON. */ }
}

function featureMap(value: Json | undefined): Fields | undefined {
  if (!Array.isArray(value)) return value === undefined || isFields(value) ? fields(value) : undefined
  const entries: [string, Json][] = []
  for (const item of value) {
    if (typeof item === 'string') { entries.push([item.trim(), {}]); continue }
    const props = fields(item)
    const key = actualKey(props, 'Name')
    if (typeof props[key] !== 'string') return undefined
    const config = Object.fromEntries(Object.entries(props).filter(([k]) => k !== key))
    const wrapper = actualKey(config, 'Settings')
    entries.push([props[key].trim(), Object.keys(config).length === 1 && Object.hasOwn(config, wrapper) ? config[wrapper] : config])
  }
  return Object.fromEntries(entries)
}

function updateFeature(source: Json | undefined, id: string, value: Json | undefined): Json {
  if (!Array.isArray(source)) {
    const updated = { ...featureMap(source) }
    if (value === undefined) delete updated[id]
    else updated[id] = value
    return updated
  }
  const matches = (item: Json) => {
    const name = typeof item === 'string' ? item : fields(item)[actualKey(fields(item), 'Name')]
    return typeof name === 'string' && name.trim().toLowerCase() === id.trim().toLowerCase()
  }
  if (value === undefined || value === false) return source.filter(item => !matches(item))
  const index = source.findIndex(matches)
  const entry = fields(source[index])
  const nameKey = actualKey(entry, 'Name')
  const wrapper = actualKey(entry, 'Settings')
  const settings = fields(value)
  const needsWrapper = Object.hasOwn(entry, wrapper) || ['Name', 'Settings'].some(key => Object.hasOwn(settings, actualKey(settings, key)))
  const replacement = Object.keys(settings).length === 0 && !Object.hasOwn(entry, nameKey) ? id
    : needsWrapper ? { [nameKey]: id, [wrapper]: value } : { [nameKey]: id, ...settings }
  return index < 0 ? [...source, replacement] : source.map((item, position) => position === index ? replacement : item)
}

function enabled(value: Json | undefined) {
  return value === true || typeof value === 'string' && value.toLowerCase() === 'true' || isFields(value)
}

function recalled(value: Json | undefined) {
  if (typeof value === 'string') {
    try { return parseSettingsJson(value) } catch { /* Older drafts also stored native string feature entries. */ }
  }
  return value
}

export function reviewedShells(settings: string) {
  const root = jsonObject(settings)
  const cshells = fields(root?.[actualKey(root ?? {}, 'CShells')])
  const shells = fields(cshells[actualKey(cshells, 'Shells')])
  return Object.entries(shells).map(([name, value]) => {
    const shell = fields(value)
    const map = featureMap(shell[actualKey(shell, 'Features')])
    return { name, enabled: map && Object.keys(map).filter(id => enabled(map[id])) }
  })
}

export function removeFeatures(settings: string, ids: string[]) {
  const root = jsonObject(settings)
  const affected: string[] = []
  if (!root || !ids.length) return { settings, affected }
  const cshells = fields(root[actualKey(root, 'CShells')])
  const shells = fields(cshells[actualKey(cshells, 'Shells')])
  for (const [name, entry] of Object.entries(shells)) {
    const shell = fields(entry)
    const key = actualKey(shell, 'Features')
    const features = featureMap(shell[key])
    if (!features) continue
    const keys = ids.map(id => actualKey(features, id)).filter(id => Object.hasOwn(features, id))
    if (!keys.length) continue
    affected.push(name + ' · ' + keys.join(', '))
    for (const id of keys) shell[key] = updateFeature(shell[key], id, undefined)
  }
  return { settings: affected.length ? printSettingsJson(root) : settings, affected }
}

export function settingsIssue(source: string) {
  if (!jsonObject(source)) return 'Check the shell settings JSON in Configuration before reviewing.'
}

function configurationFields(object: Fields, id: string): Fields {
  const prefix = id.toLowerCase() + ':'
  return { ...Object.fromEntries(Object.entries(object).filter(([key]) => key.toLowerCase().startsWith(prefix))
    .map(([key, value]) => [key.slice(prefix.length), value])), ...fields(object[actualKey(object, id)]) }
}

export function runtimeInputs(source: string, groups: PackageFeatures[]) {
  const root = jsonObject(source)
  if (!root) return
  const protectedFields = groups.flatMap(group => group.features).flatMap(feature =>
    (feature.settings ?? []).filter(field => field.secret).map(field => ({ feature, field })))
  if (!protectedFields.length) return
  const paths = new Map<string, { object: Fields; key: string }[]>()
  function collect(value: Json, path = '') {
    for (const [key, child] of Object.entries(Array.isArray(value) || isFields(value) ? value : {})) {
      const current = path ? path + ':' + key.toLowerCase() : key.toLowerCase()
      const entries = paths.get(current) ?? []
      entries.push({ object: value as Fields, key })
      paths.set(current, entries)
      collect(child, current)
    }
  }
  collect(root)
  let issue: string | undefined
  const protectedAliases = new Set<string>()
  for (const { feature, field } of protectedFields) {
    const id = feature.id.toLowerCase()
    const property = field.name.toLowerCase()
    const prefix = id + ':' + property
    for (const [path, entries] of paths) {
      const shell = /^cshells:shells:[^:]+:(configuration|features):(.*)$/.exec(path)
      // CShells trims the feature name in maps, just as it does for named array entries.
      const map = shell?.[1] === 'features' ? /^([^:]+):(.*)$/.exec(shell[2]) : null
      const sameFeature = map?.[1].trim() === id && map[2] === property
      const array = /^(cshells:shells:[^:]+:features:\d+):(?:settings:)?(.*)$/.exec(path)
      const names = array ? paths.get(array[1] + ':name') : undefined
      const sameEntry = array?.[2] === property && names?.some(name => String(name.object[name.key]).trim().toLowerCase() === id)
      if (path === prefix || shell?.[2] === prefix || sameFeature || sameEntry) {
        for (const { object, key } of entries) {
          // A runtime-only setting can point at a shell-local value. Do not retain its payload in a saved draft.
          const value = object[key]
          const scope = /^(cshells:shells:[^:]+):/.exec(path)?.[1]
          if (scope && typeof value === 'string' && value.startsWith('$value:')) {
            const alias = value.slice('$value:'.length).toLowerCase()
            protectedAliases.add(scope + ':values:' + alias)
          }
          delete object[key]
        }
        issue ??= [feature.displayName || feature.id, field.displayName || field.name].join(' · ') +
          ' is supplied at runtime. Remove it from the build settings.'
      }
    }
  }
  if (!issue) return
  // Decide which aliases still have consumers only after removing all runtime fields.
  const shared = new Map<string, string>()
  for (const [path, entries] of paths) {
    const scope = /^(cshells:shells:([^:]+)):(?:configuration|features):/.exec(path)
    if (!scope) continue
    for (const { object, key } of entries) {
      const value = object[key]
      if (typeof value !== 'string' || !value.startsWith('$value:')) continue
      const alias = value.slice('$value:'.length)
      const target = scope[1] + ':values:' + alias.toLowerCase()
      if (protectedAliases.has(target) && paths.has(target)) shared.set(target, scope[2] + ' · ' + alias)
    }
  }
  for (const path of protectedAliases) {
    for (const { object, key } of paths.get(path) ?? []) {
      if (shared.has(path)) object[key] = null
      else delete object[key]
    }
  }
  const replaceShared = (inputs: FormData) => {
    let index = 0
    for (const path of shared.keys()) {
      const replacement = parseSettingsJson(String(inputs.get(String(index++))))
      if (replacement === null || isFields(replacement) || Array.isArray(replacement)) throw Error()
      for (const { object, key } of paths.get(path) ?? []) object[key] = replacement
    }
    return printSettingsJson(root)
  }
  return { issue, cleaned: printSettingsJson(root), shared: [...shared.values()], replaceShared }
}

export function protectRemembered(remembered: FeatureMemory | undefined, groups: PackageFeatures[]) {
  if (!remembered || !groups.some(group => group.features.some(feature => feature.settings?.some(setting => setting.secret)))) return remembered
  return Object.fromEntries(Object.entries(remembered).map(([key, saved]) => {
    const [, id] = JSON.parse(key) as [string, string]
    const value = recalled(saved)
    if (value === undefined) return [key, saved]
    const runtime = runtimeInputs(printSettingsJson({ [id]: value }), groups)
    return [key, runtime ? printSettingsJson(fields(parseSettingsJson(runtime.cleaned))[id]) : saved]
  }))
}

export function protectFieldEdits(edits: Record<string, string> | undefined, groups: PackageFeatures[]) {
  if (!edits) return
  return Object.fromEntries(Object.entries(edits).filter(([key]) => {
    const [, id, setting] = JSON.parse(key) as [string, string, string?]
    return !groups.some(group => group.features.some(feature => feature.id.toLowerCase() === id.toLowerCase() &&
      feature.settings?.some(field => field.secret && (!setting || field.name.toLowerCase() === setting.toLowerCase()))))
  }))
}

export interface FieldEdit { key: string; text?: string }
function JsonSetting({ label, value, array, nullable, editKey, edits, change, pending }: {
  label: string; value?: Json; array?: boolean; nullable?: boolean; editKey: string; edits: Record<string, string>
  change: (value: Json | undefined, edit: FieldEdit) => void; pending: (edit: FieldEdit) => void
}) {
  const invalid = Object.hasOwn(edits, editKey)
  return <label className="grid gap-1">{label}<textarea className="field font-mono"
    aria-invalid={invalid} value={edits[editKey] ?? (value === undefined ? '' : printSettingsJson(value))}
    onChange={e => {
      const text = e.target.value
      if (!text) { change(undefined, { key: editKey }); return }
      try {
        const parsed = parseSettingsJson(text)
        if (parsed === null ? nullable : array ? Array.isArray(parsed) : isFields(parsed)) {
          change(parsed, { key: editKey }); return
        }
      } catch { /* Retain incomplete input for correction. */ }
      pending({ key: editKey, text })
    }}/>
    {invalid && <span role="alert">Enter a JSON {array ? 'array' : 'object'}{nullable ? ' or null' : ''}.</span>}</label>
}

export function FeatureSettings({ groups, settings, onChange, configuration, pickedShell, pickShell, pickedFeature, pickFeature, configure, edits, pending, remembered, action }: {
  configuration: boolean; pickedShell: string; pickShell: (shell: string) => void; pickedFeature: string; pickFeature: (id: string) => void; configure: (id: string) => void
  groups: PackageFeatures[]; settings: string; onChange: (value: string, edit?: FieldEdit, remember?: FeatureMemory) => void; remembered: FeatureMemory; edits: Record<string, string>; pending: (edit: FieldEdit) => void
  action?: ReactNode
}) {
  const root = jsonObject(settings)
  const cshellsKey = actualKey(root ?? {}, 'CShells')
  const cshells = fields(root?.[cshellsKey])
  const shellsKey = actualKey(cshells, 'Shells')
  const shells = fields(cshells[shellsKey])
  const names = Object.keys(shells)
  const name = names.includes(pickedShell) ? pickedShell : names[0] ?? 'default'
  const shell = fields(shells[name])
  const featureKey = actualKey(shell, 'Features')
  const map = featureMap(shell[featureKey])
  const features = map ?? {}
  const validObject = (value: Json | undefined) => value === undefined || isFields(value)
  const guided = root && map && validObject(root[cshellsKey]) && validObject(cshells[shellsKey]) && validObject(shells[name])
  const declared = new Set(groups.flatMap(g => g.features.map(f => f.id.toLowerCase())))
  function dependencyState(id: string) {
    if (enabled(features[actualKey(features, id)])) return 'enabled in this shell'
    return declared.has(id.toLowerCase()) ? 'off in this shell' : 'may be supplied by the host'
  }
  const enabledFeatures = groups.flatMap(group => group.features).filter(f => {
    const value = features[actualKey(features, f.id)]
    return enabled(value)
  })
  const chosen = enabledFeatures.find(f => f.id === pickedFeature) ?? enabledFeatures[0]
  function changeFeature(id: string, value: Json, edit?: FieldEdit, remember?: FeatureMemory) {
    onChange(printSettingsJson({ ...root, [cshellsKey]: { ...cshells, [shellsKey]: { ...shells, [name]: {
      ...shell, [featureKey]: updateFeature(shell[featureKey], id, value),
    } } } }), edit, remember)
  }
  return <section className="grid min-w-0 gap-3" aria-label="Shell features">
    <div className="flex flex-wrap items-center justify-between gap-2"><h2>{configuration ? 'Configuration' : 'Features'}</h2>{action}</div>
    {root && names.length <= 1 && <p className="text-sm text-muted">Shell · {name}</p>}
    {root && names.length > 1 && <label className="grid gap-1">Shell<select aria-label="Shell" value={name} onChange={event => pickShell(event.target.value)}>
      {(names.length ? names : [name]).map(n => <option key={n}>{n}</option>)}</select></label>}
    {configuration && enabledFeatures.length > 1 && <label>Capability<select aria-label="Capability" value={chosen?.id ?? ''} onChange={e => pickFeature(e.target.value)}>
      {enabledFeatures.map(f => <option key={f.id} value={f.id}>{f.displayName || f.id}</option>)}</select></label>}
    {configuration && !chosen && <p>Enable a feature to see its settings, or edit the shell JSON.</p>}
    {!guided && <p className="notice">Edit this shell’s settings in Configuration using shell settings JSON.</p>}
    {!configuration && !groups.length && <p>Select a package to discover its features.</p>}
    {!configuration && !!groups.length && groups.every(group => !group.error && !group.features.length) &&
      <p className="text-sm text-muted">No features declared. You can enter documented feature IDs in shell settings JSON.</p>}
    {groups.filter(group => configuration ? group.features.some(f => f.id === chosen?.id) : group.error || group.features.length)
      .map(group => <div key={group.name} className="grid gap-2">
      <small className="text-muted wrap-anywhere">Provided by {group.name}</small>
      {group.error && <p role="alert">{group.error}</p>}
      {group.features.filter(f => !configuration || f.id === chosen?.id).map(f => {
        const id = actualKey(features, f.id)
        const entryKey = Object.keys(remembered).find(key => {
          const [shell, feature] = JSON.parse(key) as [string, string]
          return shell === name && feature.toLowerCase() === id.toLowerCase()
        }) ?? JSON.stringify([name, id])
        const current = Object.hasOwn(features, id) ? features[id] : undefined
        const active = enabled(current)
        const config = fields(current)
        const shellConfig = fields(shell[actualKey(shell, 'Configuration')])
        const shadowed = configurationFields(shellConfig, id)
        const resets = current === true || typeof current === 'string' && current.toLowerCase() === 'true'
        const inherited = resets ? {} : shadowed
        const useRaw = resets && Object.keys(shadowed).length > 0
        const inheritedValues = Object.keys(config).length || Object.keys(inherited).length ? inherited : configurationFields(root ?? {}, id)
        const overrideCount = Object.keys(config).length
        const required = f.settings?.filter(s => {
          if (!s.required || s.secret) return false
          const value = Object.hasOwn(config, actualKey(config, s.name)) ? config[actualKey(config, s.name)] : inheritedValues[actualKey(inheritedValues, s.name)]
          return value === undefined || value === null && s.nullable === false ||
            s.nonEmpty && (value === null || typeof value === 'string' && !value.trim())
        }) ?? []
        return <div key={id} className="grid gap-2 rounded border border-line p-3">
          <h3>{f.displayName || id}</h3>
          {!configuration && <label className="flex items-center gap-2"><input aria-label={f.displayName || id} type="checkbox" checked={active} disabled={!guided}
            onChange={e => {
              const memory = { ...remembered }
              if (active && current !== undefined) memory[entryKey] = printSettingsJson(current)
              const defaults = Object.keys(shadowed).length ? {} : true
              const rememberedId = (JSON.parse(entryKey) as [string, string])[1]
              changeFeature(current === undefined ? rememberedId : id, e.target.checked ? recalled(memory[entryKey]) ?? defaults : false, undefined, memory)
            }} />Enabled</label>}
          {f.description && <p className="text-sm text-muted">{f.description}</p>}
          {!!f.dependencies?.length && <ul aria-label="Feature dependencies">{f.dependencies.map(d =>
            <li className="text-sm" key={d.featureId}>{d.optional ? 'Optional' : 'Requires'} · {d.featureId} · {dependencyState(d.featureId)}</li>)}</ul>}
          {active && <p className="text-sm">{overrideCount ? overrideCount + (overrideCount === 1 ? ' override' : ' overrides')
            : Object.keys(inheritedValues).length ? 'Using shell configuration' : 'Using defaults'}</p>}
          {active && required.length > 0 && <p className="notice">Required for build · {required.map(s => s.displayName || s.name).join(', ')}</p>}
          {active && f.settings?.some(s => s.requirementUnknown) && <p className="text-sm text-muted">Some requirements are unconfirmed in this package’s metadata.</p>}
          {!configuration && active && <button className="secondary justify-self-start" onClick={() => configure(f.id)}>Configure {f.displayName || id}</button>}
          {configuration && active && useRaw && <p className="notice">This feature resets its shell configuration. Use shell settings JSON to change how it inherits settings.</p>}
          {configuration && guided && active && !useRaw && f.settings?.map(s => {
            if (s.secret) return <p key={s.name} className="text-sm">{s.displayName || s.name} is supplied at runtime.</p>
            const label = s.displayName || s.name
            const settingKey = actualKey(config, s.name)
            const editKey = JSON.stringify([name, id, settingKey])
            const invalid = Object.hasOwn(edits, editKey)
            const hasOverride = Object.hasOwn(config, settingKey)
            const value = hasOverride ? config[settingKey] : undefined
            const inheritedKey = actualKey(inheritedValues, s.name)
            const hint = Object.hasOwn(inheritedValues, inheritedKey) ? 'Inherited · ' + printSettingsJson(inheritedValues[inheritedKey])
              : s.defaultSource === 'manifest' ? 'Package default · ' + JSON.stringify(s.defaultValue) : 'Uses the host value when omitted'
            const clear = { key: editKey }
            const set = (next: Json | undefined, edit?: FieldEdit) => {
              const props = next === undefined ? { ...config } : { ...config, [settingKey]: next }
              if (next === undefined) delete props[settingKey]
              changeFeature(id, props, edit ?? clear)
            }
            const numeric = s.jsonType === 'number' || s.jsonType === 'integer'
            return <div key={s.name} className="grid gap-1">
              {s.jsonType === 'boolean' ? <label className="grid gap-1">{label}<select
                value={value === undefined ? 'inherit' : value === null ? 'null' : String(value).toLowerCase()}
                onChange={e => set(e.target.value === 'inherit' ? undefined : e.target.value === 'null' ? null : e.target.value === 'true')}>
                <option value="inherit">Use inherited value</option><option value="true">True</option><option value="false">False</option>
                {s.nullable && <option value="null">Null</option>}
              </select></label> : s.jsonType === 'object' || s.jsonType === 'array' ? <JsonSetting label={label}
                editKey={editKey} edits={edits} pending={pending} array={s.jsonType === 'array'} nullable={s.nullable} value={value} change={set} />
                : <label className="grid gap-1">{label}<input className="field" type="text" inputMode={numeric ? 'decimal' : undefined}
                  aria-invalid={invalid} value={edits[editKey] ?? (value == null ? '' : String(value))} placeholder={value === null ? 'Null' : undefined}
                  onChange={e => {
                    const text = e.target.value
                    if (!numeric) { set(text); return }
                    if (text === '') { set(undefined); return }
                    const valid = s.jsonType === 'integer' ? /^[+-]?\d+$/.test(text.trim())
                      : /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$/.test(text.trim())
                    const number = Number(text)
                    if (!valid || !Number.isFinite(number)) { pending({ ...clear, text }); return }
                    set(String(number) === text && (!Number.isInteger(number) || Number.isSafeInteger(number)) ? number : text)
                  }} />{invalid && <span role="alert">Enter {s.jsonType === 'integer' ? 'an integer' : 'a number'}.</span>}</label>}
              {!hasOverride && !invalid && <small className="text-muted">{hint}</small>}
              <div className="plan-actions">
                {(hasOverride || invalid) && <button className="plan-text" aria-label={'Reset ' + label} onClick={() => set(undefined)}>Reset to inherited value</button>}
                {s.nullable && value !== null && s.jsonType !== 'boolean' && <button className="plan-text" aria-label={'Set ' + label + ' to null'} onClick={() => set(null)}>Set null</button>}
              </div>
            </div>
          })}
          {configuration && guided && active && !useRaw && !f.settings?.length && <details><summary>Feature configuration JSON</summary>
            <JsonSetting label={id + ' settings'} editKey={JSON.stringify([name,id])} edits={edits} pending={pending} value={config} change={(v, edit) => changeFeature(id, v ?? {}, edit)}/></details>}
        </div>
      })}
    </div>)}
    {configuration && Object.keys(edits).length > 0 && <div role="alert" className="notice">Unfinished configuration fields
      <ul>{Object.keys(edits).map(key => <li key={key}>{(JSON.parse(key) as string[]).join(' · ')} <button className="plan-text" onClick={() => pending({key})}>Discard field edit</button></li>)}</ul></div>}
    {configuration && <details open={!root || undefined}><summary className="cursor-pointer">Shell settings JSON</summary>
      <textarea className="field mt-2 w-full font-mono" aria-label="Profile shell settings JSON" rows={8} maxLength={65536}
        aria-invalid={!root} value={settings} onChange={e => onChange(e.target.value)} />
      {!root && <p role="alert">Enter a valid JSON object.</p>}
    </details>}
  </section>
}
