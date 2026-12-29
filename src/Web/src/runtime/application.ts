import type { ImagePin, VersionRef } from './definitions'
import { request } from '../api'
import type { ExternalImage, RegistrySource } from './registryImage'

export type DatabaseGrant = {
  id:string; consumer:string; requirement:string; host:string; allocation:string; binding:{prefix:string}; access:'read'|'readWrite'
}
export type Member = {
  descriptor?:{name:string;origin:string;digest:string}
  databaseGrant?:DatabaseGrant
  networkName?: string
  resourceKind?: string | null; service: string; owned: boolean; create: boolean; readinessPath?: string | null
  launch: { id: string; name: string; source: ExternalImage; containerPort: number | null; appPath: string | null }
}
// The settings that a program reads to find its database, when their names don't share a prefix.
export type DatabaseNames = Partial<Record<'host'|'name'|'user'|'password'|'url',string | null>>
export type Binding = { id?:string; grantId?:string|null; requirement?:string; scope:string; prefix:string; into?:DatabaseNames | null; connectionString?:string | null; database?:string; username?:string; previousScope?:string | null; allocation?:{id:string} }
export type Edge = { binding?:Binding | null; consumer: string; provider: string; variable: string; format: 'host'|'host-port'|'port'|'http'|'https'|'tcp'; port: number | null }
export type SecretOption = { id:string; name:string; service:string; variable:string; current:number; following:boolean; versions:number[] }
export type SecretLink = { service:string; variable:string; grant:string; source:string; sourceName:string; version:number; pinned:boolean }
export type Application = { secretLinks?:SecretLink[]; environment?:{id:string;name:string;revision:number;firstUse:boolean}; definition?:VersionRef; settingsVersion?:number; resourceOnly?:boolean; id: string; revision: string; name: string; members: Member[]; connections?: Edge[] | null }
export type Receipt = { application: Application; phase: string; error?: string }
export type DockerEnvironment = {id:string;name:string;assigned:boolean;compatible:boolean}
export type Target = {managed?:boolean; id:string; name:string; enabled:boolean; environments?:DockerEnvironment[]}
export type Observation = { connectionHosts?:Record<string,string>; target?:Target; receipt: Receipt; status: string; states: string[]; ports: (number|null)[]; checks: (string|null)[] }
export type Readiness = {
  platform:string; cpuRequest:string; cpuLimit:string; memoryRequest:string; memoryLimit:string
  images:{service:string;image:string;access:string}[]
}
export type ResolvedSetting = {service:string;name:string;value:string;fromEnvironment:boolean}
export type Review = { settings?:ResolvedSetting[] | null; application: Application; ticket: string; target?:string; readiness?:Readiness }
export type Client = { root: string; token: string; target?:string; environmentId?:string }
export type ImageInfo = { source: ExternalImage; ports: number[]; volumes: string[]; variables: string[] }
export type Variable = { name: string; value: string; secret: boolean; perEnvironment?:boolean; password?:string; address?:boolean; grant?:string; pin?:number }
export type Draft = {
  readOnly?: {consumer:string;grantId:string}[]
  pin?: ImagePin; tag?:string|null; requirement?:string
  resource?: { kind:string; password:string }; resourceKind?:string
  key: string; service: string; image: string; sourceId: string; info?: ImageInfo; launchId?: string
  endpoint: 'none'|'http'|'tcp'; port: string; path: string; check: string; user: string; command?: string[] | null
  volume: string; mount: string; restart: string; variables: Variable[]
}
export function compositionSize(rows: {resourceKind?:string | null}[]) {
  const resources = rows.filter(row => row.resourceKind).length
  const services = rows.length - resources
  return services + (services === 1 ? ' service' : ' services') +
    (resources ? ' · ' + resources + (resources === 1 ? ' resource' : ' resources') : '')
}

export function blank(sourceId: string): Draft {
  return {key:crypto.randomUUID(), service:'', image:'', sourceId, endpoint:'none', port:'', path:'/', check:'',
    user:'', volume:'', mount:'', restart:'no', variables:[]}
}
export function post<T>({root, token, target, environmentId}: Client, path: string, data: unknown) {
  const params = new URLSearchParams()
  if (target) params.set('target',target)
  if (environmentId) params.set('environmentId',environmentId)
  return request<T>(root + '/applications' + path + (params.size ? '?'+params : ''), { method: 'POST',
    headers: { 'X-CSRF': token, 'Content-Type': 'application/json' }, body: JSON.stringify(data) })
}
export function message(error: unknown) {
  return error instanceof Error ? error.message : 'Unable to reach Packboat.'
}
export function address(edge: Edge, app?: Application) {
  const provider = app?.members.find(m=>m.service === edge.provider)?.networkName ?? edge.provider
  if (edge.format === 'host') return provider
  if (edge.format === 'port') return String(edge.port ?? '')
  return (edge.format === 'host-port' ? '' : edge.format + '://') + provider + ':' + (edge.port ?? '')
}
/** What the service gets for this connection. Without a setting for the host of its database, only the name of the setting is known. */
export const received = (edge:Edge, value:string) => edge.binding?.into && !edge.binding.into.host ? edge.variable : edge.variable+'='+value
export function connections(app: Application): Edge[] {
  const edges = [...(app.connections ?? [])]
  for (const member of app.members) {
    for (let target = member.launch.source.container?.dependency; target; target = target.next) {
      const {name, launchId} = target
      if (app.members.some(m => m.launch.id === launchId) && !edges.some(e => e.consumer === member.service && e.provider === name))
        edges.push({consumer:member.service,provider:name,format:'host',port:null,variable:''})
    }
  }
  return edges
}
export function imageInput(draft: Draft, sources: RegistrySource[]) {
  const source = sources.find(s => s.id === draft.sourceId)
  if (!source) throw new Error('Choose an authorized registry.')
  let text = draft.image.trim()
  if (text.startsWith(source.registry + '/')) text = text.slice(source.registry.length + 1)
  if (!text || text.includes('://') || /\s/.test(text)) throw new Error('Enter a repository with an optional tag or digest.')
  const sep = text.includes('@') ? text.indexOf('@') : text.lastIndexOf(':')
  let repository = sep < 0 ? text : text.slice(0, sep)
  if (source.namespace && !repository.startsWith(source.namespace + '/') && repository !== source.namespace)
    repository = source.namespace + '/' + repository
  return { sourceId: source.id, repository, reference: sep < 0 ? 'latest' : text.slice(sep + 1), id: draft.key, name: draft.service || 'Image' }
}
export function suggestedName(image: string) {
  return (image.split('/').pop() ?? '').split(/[:@]/)[0].toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^[^a-z]+/, '').slice(0, 48).replace(/-+$/, '')
}
