import { blank, type Draft, type Edge } from './application'
import type { RuntimeSources } from './registryImage'
import type { Template } from '../templates/templateApi'

export type VersionRef = {id:string; version:number}
export type ImagePin = {registry:string; repository:string; digest:string}
type ServiceSpec = {
  name:string; image:ImagePin; settings:{name:string;secret:boolean;value:string|null;password?:string|null;address?:boolean}[]
  port:number|null; path:string|null; readiness:string|null; mount:string|null; user:string|null; restart:string; tag?:string|null; command?:string[]|null
}
export type Definition = {name:string; services:ServiceSpec[]; resources:{name:string;kind:string}[]; connections:Edge[]}
export type SavedDefinition = {reference:VersionRef; definition:Definition; layout?:Record<string,{x:number;y:number}> | null; origin?:TemplateOrigin | null}
// The template that an application was made from, with what it says about settings and secrets by service.
export type TemplateOrigin = {name:string; title:string; source:Template['source']; ask:Record<string,Record<string,string>>; questions?:Record<string,string[]> | null}
/** What the template says about a setting or a secret. A service can be called constructor, so only what the template itself holds counts. */
export function explained(origin:TemplateOrigin | null | undefined,service:string,name:string) {
  const own = <T>(from:Record<string,T> | undefined,key:string) => from && Object.hasOwn(from,key) ? from[key] : undefined
  return own(own(origin?.ask,service),name)
}
export const versionRoute = (v:VersionRef) => 'version-'+v.id+'-'+v.version
export const valuesRoute = (id:string) => 'values-'+id
export const deployRoute = (v:VersionRef) => 'deploy-'+v.id+'-'+v.version
// The place is an environment in Azure. Without one, the page picks the first place where the application runs.
export const operateRoute = (id:string, place?:string) => 'operate-'+id+(place ? '-in-'+place : '')
// What the last read covered. Editor pages skip most places, and a place may not answer.
export type Coverage = 'editor'|'partial'|'complete'
export type VersionSummary = VersionRef & {name:string;createdUtc:string}
// With an environment, the deploy panel opens on that place.
export const azureRoute = (v:VersionRef, environment:string) => 'azure-'+v.id+'-'+v.version+'-in-'+environment
// Which version to deploy, and where.
export const azureTarget = (route?:string) => /^azure-([a-f0-9-]{36}-[1-9][0-9]*)(?:-in-([a-f0-9-]{36}))?$/.exec(route ?? '')
// How much of one service runs in an environment. What is left out uses the default.
export type Size = {cpu:number; memory:number}
export type Scale = {service:string; copies?:number|null; size?:Size|null}
export const copiesText = (copies:number) => copies+(copies === 1 ? ' copy' : ' copies')
export const sizeText = ({cpu,memory}:Size) => cpu+(cpu === 1 ? ' core' : ' cores')+' · '+memory+' GB'
export const versionPath = (v:VersionRef) => '/definitions/'+v.id+'/'+v.version

// Build the request from an allowlist. Secrets, volume names and existing launches stay in this tab.
export function describe(name:string, rows:Draft[], edges:Edge[]):Definition {
  const names = new Map<string,string>()
  const services = rows.filter(r => !r.resourceKind).map(d => {
    if (d.launchId) throw Error('A running service belongs to this deployment. Add its image to save a reusable version.')
    const source = d.info?.source
    const image = source ? {registry:source.registry,repository:source.repository,digest:source.sourceDigest} : d.pin
    if (!image) throw Error('Inspect '+(d.service || 'each image')+' before saving a version.')
    if (d.volume && !d.mount.trim()) throw Error('Enter a mount path for '+d.service+'.')
    if (d.endpoint !== 'none' && !Number(d.port)) throw Error('Enter the container port for '+d.service+'.')
    names.set(d.key,d.service)
    // Inspecting a pinned image again reads its digest. The tag it came from still holds.
    const tag = source && !source.reference.startsWith('sha256:') ? source.reference : !source || source.sourceDigest === d.pin?.digest ? d.tag ?? null : null
    return {name:d.service,image,tag,settings:d.variables.map(v => ({name:v.name,secret:v.secret,value:v.secret || v.perEnvironment ? null : v.value,password:v.password ?? null,address:v.address || undefined})),
      port:d.endpoint === 'none' ? null : Number(d.port),path:d.endpoint === 'http' ? d.path.trim() : null,
      readiness:d.endpoint === 'http' && d.check.trim() || null,mount:d.mount.trim() || null,user:d.user.trim() || null,command:d.command ?? null,
      restart:d.restart === 'no' ? 'never' : d.restart === 'unless-stopped' ? 'always' : d.restart}
  })
  const resources = rows.filter(r => r.resourceKind).map((d,i) => {
    const name = d.requirement ?? 'store-'+(i+1)
    names.set(d.key,name)
    return {name,kind:d.resourceKind!}
  })
  const connections = edges.map(e => ({
    consumer:names.get(e.consumer)!,provider:names.get(e.provider)!,variable:e.variable,format:e.format,
    port:e.binding ? null : e.port,binding:e.binding ? {prefix:e.binding.prefix,scope:e.binding.scope,connectionString:e.binding.connectionString?.trim() || null,into:e.binding.into ?? null} : null
  }))
  return {name:name.trim() || services[0]?.name || '',services,resources,connections}
}

export function restore(definition:Definition, sources:RuntimeSources) {
  const rows:Draft[] = definition.services.map(s => {
    const source = sources.sources.find(r => r.registry === s.image.registry &&
      (!r.namespace || s.image.repository === r.namespace || s.image.repository.startsWith(r.namespace+'/')))
    const display = source?.namespace && s.image.repository.startsWith(source.namespace+'/')
      ? s.image.repository.slice(source.namespace.length+1) : s.image.repository
    return {...blank(source?.id ?? ''), service:s.name, pin:s.image, tag:s.tag, image:display+'@'+s.image.digest,
      endpoint:s.path ? 'http' : s.port ? 'tcp' : 'none',port:String(s.port ?? ''),path:s.path ?? '/',check:s.readiness ?? '',
      mount:s.mount ?? '',user:s.user ?? '',command:s.command,restart:s.restart === 'never' ? 'no' : s.restart === 'always' ? 'unless-stopped' : s.restart,
      variables:s.settings.map(v => ({name:v.name,secret:v.secret,value:v.value ?? '',password:v.password ?? undefined,address:v.address,perEnvironment:!v.secret && v.value===null || undefined}))}
  })
  for (const r of definition.resources)
    rows.push({...blank(''), service:r.name,requirement:r.name,resourceKind:r.kind,
      image:sources.databaseProviders.find(p => p.id === r.kind)?.name ?? r.kind})
  const keys = new Map(rows.map(d => [d.service,d.key]))
  return {rows, edges:definition.connections.map(e => ({...e,consumer:keys.get(e.consumer)!,provider:keys.get(e.provider)!}))}
}

// Whether two designs say the same. The file groups connections by service and puts secrets last, which changes nothing.
export function signature(definition:Definition) {
  const sorted = <T>(items:T[],key:(item:T)=>string) => [...items].sort((a,b)=>key(a)<key(b) ? -1 : 1)
  return JSON.stringify({...definition,services:definition.services.map(s=>({...s,settings:sorted(s.settings,v=>v.name)})),
    connections:sorted(definition.connections,e=>e.consumer+' '+e.variable)})
}

// How much someone filled in that belongs to a deployment and not to the design.
const supplied = (d:Draft) => Number(!!d.volume)+Number(!!d.resource || !!d.resourceKind && !!d.launchId)+d.variables.filter(v=>v.secret && (v.value || v.grant)).length

// The file knows no secret values, volumes or servers. Keep what someone already chose for the same service.
// A mirror can hold the same digest, but it is another image to pull.
const imageOf = ({info,pin}:Draft) => [info?.source.registry ?? pin?.registry,info?.source.repository ?? pin?.repository,info?.source.sourceDigest ?? pin?.digest].join()

/** The same service with the secrets, volume or server of another version of it, if it has them. A secret never moves to another image. */
export function withInputs(row:Draft, from:Draft):Draft {
  if (row.resourceKind || from.resourceKind)
    return row.resourceKind === from.resourceKind && (from.resource || from.launchId) ? {...from,key:row.key} : row
  return {...row,volume:row.mount === from.mount && from.volume || row.volume,
    variables:row.variables.map(v => (v.secret && !v.password && imageOf(row) === imageOf(from) &&
      from.variables.find(o => o.secret && !o.password && o.name === v.name && (o.value || o.grant))) || v)}
}

export function replaceDesign(definition:Definition, sources:RuntimeSources, before:Draft[], earlier:string[]=[]) {
  const next = restore(definition,sources)
  const keys = new Map<string,string>()
  // Services whose secrets, volume or server could not be kept.
  const cleared = new Set(before.filter(d => supplied(d)).map(d => d.requirement ?? d.service))
  const rows = next.rows.map(row => {
    const old = before.find(d => (d.requirement ?? d.service) === (row.requirement ?? row.service) && d.resourceKind === row.resourceKind)
    if (!old) return row
    keys.set(row.key,old.key)
    if (row.resourceKind) {cleared.delete(row.requirement!);return old}
    const pin = row.pin!, same = imageOf(old) === imageOf(row)
    const kept = {...row,key:old.key,volume:row.mount === old.mount ? old.volume : '',
      ...same && old.info ? {info:{...old.info,source:{...old.info.source,reference:row.tag ?? pin.digest}}} : {},
      variables:row.variables.map(v => (v.secret && !v.password && same && old.variables.find(o => o.secret && !o.password && o.name === v.name)) || v)}
    if (supplied(kept) === supplied(old)) cleared.delete(row.service)
    return kept
  })
  const key = (id:string) => keys.get(id) ?? id
  const present = (name:string) => next.rows.some(r=>(r.requirement ?? r.service)===name)
  // A failed save applies the file more than once, so what it cleared before still counts.
  const names = [...new Set([...earlier,...cleared])]
  return {rows,cleared:{changed:names.filter(present),gone:names.filter(name=>!present(name))},
    edges:next.edges.map(e => ({...e,consumer:key(e.consumer),provider:key(e.provider)}))}
}

export function assignments(rows:Draft[], definition:Definition) {
  return {
    secrets:rows.flatMap(d => d.variables.filter(v => v.secret && !v.password).map(v => ({service:d.service,name:v.name,value:v.grant?null:v.value,grant:v.grant,pin:v.pin}))),
    storage:rows.filter(d => d.mount.trim()).map(d => ({service:d.service,name:d.volume.trim()})),
    resources:rows.filter(d => d.resourceKind).map((d,i) => {
      if (!d.launchId && !d.resource) throw Error('Choose a server for '+definition.resources[i].name+'.')
      return {requirement:definition.resources[i].name,service:d.service,existingId:d.launchId,password:d.resource?.password,readOnly:d.readOnly}
    })
  }
}
