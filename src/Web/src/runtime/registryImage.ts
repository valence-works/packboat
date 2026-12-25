export type RegistrySource = { id: string; name: string; registry: string; namespace: string }
export type DatabaseProvider = { id:string; name:string; port:number; prefix:string; repository:string }
export type RuntimeSources = {
  composerRevision?: string
  composer?: import('./Guidance').Description[]
  databaseProviders: DatabaseProvider[]
  enabled: boolean; azure?: boolean; canManage: boolean; localExample?: string; connections?: { id: string; application: string; environment: string }[]; target: string; berth: string; sources: RegistrySource[]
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
  restart: string; user: string | null; variables: string; secrets: string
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
