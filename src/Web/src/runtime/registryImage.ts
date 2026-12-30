import type { Draft } from './application'
export type RegistrySource = { id: string; name: string; registry: string; namespace: string }
export type DatabaseProvider = { id:string; name:string; port:number; prefix:string; repository:string }
export type RuntimeSources = {
  composerRevision?: string
  composer?: import('./Guidance').Description[]
  databaseProviders: DatabaseProvider[]
  knownImages?: { name:string; registry:string; repositories:string[]; databases:string[]; setup?:{ kind:string; connection:string } | null }[]
  enabled: boolean; azure?: boolean; canManage: boolean; localExample?: string; connections?: { id: string; application: string; environment: string }[]; target: string; berth: string; sources: RegistrySource[]
}

/** The name of a kind of database without its version. */
export const providerLabel = (kind:string, {databaseProviders}:Pick<RuntimeSources,'databaseProviders'>) => databaseProviders.find(p=>p.id===kind)?.name.split(' ')[0] ?? kind

/** Only public images that Packboat knows. */
function knownImage(service:Draft, {sources,knownImages=[]}:RuntimeSources) {
  const source = sources.find(s=>s.id===service.sourceId)
  const {registry,repository} = service.info?.source ?? service.pin ?? {registry:source?.registry,repository:service.image.split(/[:@]/)[0]}
  return knownImages.find(image=>image.registry===registry && image.repositories.includes(repository))
}

/** The setting in which this service wants the complete connection string of its database, if Packboat knows that. */
export function connectionSetting(service:Draft, sources:RuntimeSources) {
  const setup = knownImage(service,sources)?.setup
  // .NET doesn't care about capitals in these names.
  const has = (name:string) => service.variables.some(v=>v.name.toLowerCase()===name.toLowerCase())
  return setup && has(setup.kind) && !has(setup.connection) ? setup.connection : undefined
}

/** Why this service can't use that kind of database. Only public images that Packboat knows are checked. The server repeats this when saving. */
export function unusable(service:Draft | undefined, kind:string | undefined, sources:RuntimeSources) {
  const known = service && kind && knownImage(service,sources)
  if (!known || known.databases.includes(kind)) return
  const label = (id:string) => providerLabel(id,sources)
  return service.service+' runs '+known.name+', which can\'t use '+label(kind)+'. Connect it to '+known.databases.map(label).join(' or ')+' instead.'
}

export type PostgresLayout = 'shared-primary' | 'paired-diagnostics'
type PostgresProjection = {
  layout: PostgresLayout
  assignments: {
    slot: 'primary-persistence' | 'diagnostics-persistence'
    selection: { kind: 'explicit' | 'environment-default'; id: string; revision: number }
    connection: {
      id: string; revision: number; resourceId: string; resourceRevision: number
      secretReference: { id: string; revision: string }
    }
  }[]
}

export type OrchardBinding = {
  id: string; version: string; schemaVersion?: number; contractDigest?: string; volumeName: string; volumeId: string; mountPath: string
  storageState: 'New' | 'Retained' | 'Missing' | 'Conflict' | 'Unavailable'
  database: string; databasePath: string; recipe: string; readinessPath: string
  environmentProjection?: PostgresProjection
  projectionTarget?: {
    revision: number; authoritySha256: string; disposableBootstrap?: boolean
    auxiliarySqlite?: {id: string; revision: number; sha256: string}
  }
  placement?: { environmentName: string; serviceName: string; targetId: string; engine: string }
}

export type ContainerService = {
  managedResource?: boolean; serviceName: string; name: string; launchId: string; image: string; status: string; occupied: boolean
  volume: string | null; dependency: string | null; dependencies?: string[] | null
}

export type ContainerDependency = { name:string; launchId:string; next?:ContainerDependency | null }

export type ContainerSettings = {
  serviceName?: string | null; dependency?: ContainerDependency | null
  restart: string; user: string | null; variables: string; secrets: string; command?: string | null
  volume: { name: string; mountPath: string; state: 'New' | 'Retained'; id: string } | null
}

export type ExternalImage = {
  container?: ContainerSettings | null
  template?: OrchardBinding | null
  sourceId: string; registry: string; repository: string; image: string; reference: string
  sourceDigest: string; digest: string; platform: string; verification: string
}

export type ImageReview = ExternalImage & { ticket: string }
export type ExternalLaunch = {
  id: string; name: string; containerPort: number | null; appPath: string | null; review: ImageReview
}
