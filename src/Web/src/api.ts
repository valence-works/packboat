export class HttpError extends Error {
  constructor(readonly status: number, message: string) { super(message) }
}

export async function request<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(path, options)
  if (!response.ok) {
    const body = await response.json().catch(() => null)
    throw new HttpError(response.status, body?.error ?? body?.detail ?? `Request failed (${response.status}).`)
  }
  return response.status === 204 ? undefined as T : response.json() as Promise<T>
}

/** Calls the public API, the same one that programs use, as the person who is signed in. The organization is its slug. */
export function callApi<T>(path: string, { token, organization, method = 'GET', body, signal }: {
  token: string; organization?: string; method?: 'GET' | 'POST' | 'PUT' | 'DELETE'; body?: object; signal?: AbortSignal
}): Promise<T> {
  const headers: Record<string, string> = { 'X-CSRF': token }
  if (organization) headers['X-Organization'] = organization
  if (body) headers['Content-Type'] = 'application/json'
  return request<T>('/api/v1' + path, { method, headers, signal, body: body && JSON.stringify(body) })
}

export interface Session { subject: string | null; name: string; csrfToken: string; canProvisionOrganizations: boolean; sendsInvitations: boolean; webServers?: boolean; backupWarning?: string | null }
export type MembershipRole = 'Owner' | 'Developer'
export interface Organization { id: string; name: string; slug: string; memberId: string; permissions: string[]; role: MembershipRole; canBuild: boolean; canPublish: boolean }
/** Whether somebody can open the page with organizations, members and invitations. */
export function canManage(session: Session, organization?: Organization) {
  return session.canProvisionOrganizations || !!organization?.permissions.includes('access:manage')
}
export interface Project {
  id: string; organizationId: string; organization: string; name: string; revision: number
  needsBaseImage?: boolean
  latestBuild: (Pick<Operation, 'id' | 'status' | 'stage'> & { createdUtc: string }) | null
}
export interface StoredPackage {
  id: string; packageId: string; version: string; sha512: string; sourceFeed: string | null; feedId?: string | null
  title: string; description: string | null
}
export type OperationKind = 'Plan' | 'Build' | 'Publish'
export type OperationStage = 'ResolvingPackages' | 'BuildingImage' | 'VerifyingImage' | 'SavingImage' | 'PublishingImage'
export interface Operation {
  id: string
  packageId: string
  automaticBaselineId: string | null
  parentId: string | null
  kind: OperationKind
  isProfile?: boolean
  publicationDeferred?: boolean
  directPackageIds?: string[] | null
  shellSettings?: string | null
  rootPackageId?: string | null
  status: 'Queued' | 'Submitted' | 'Running' | 'Succeeded' | 'Failed'
  stage?: OperationStage | null
  error?: string
  result?: {
    plan?: {
      baseImage?: string
      baseImageDigest?: string
      platform: string
      packages: { id: string; version: string; sha512: string }[]
    }
    image?: string
    digest?: string
    destination?: string
    projectRevision?: number
    automaticReviewReason?: string
    dependencyChanges?: { packageId: string; previousVersion: string | null; proposedVersion: string | null; archiveChanged: boolean }[]
  }
}
