import { useEffect, useRef } from 'react'
import { callApi, HttpError, type Organization } from '../api'

/** What the public API says about templates. */
export type Template = {
  name: string; title: string; summary?: string | null; category?: string | null; website?: string | null; source: 'organization' | 'packboat'; savedAt?: string | null; problem?: string | null
}
export type Question = { service: string; name: string; about?: string | null }
export type TemplateContent = Pick<Template, 'name' | 'title' | 'source' | 'problem'> & { version: number; file: string; questions: Question[]; secrets: Question[]; databases: { name: string; kind: string }[] }
export type TemplateImage = { service: string; image: string; problem?: string | null }
export type SavedTemplate = { name: string; title: string; version: number; changed: boolean }

export const text = (reason: unknown) => reason instanceof Error ? reason.message : 'Something went wrong. Try again.'
export const code = (reason: unknown) => reason instanceof HttpError ? reason.code : undefined
/** Whether the page is still open when a request ends. Somebody who left must not be brought back. */
export function useOpen() {
  const open = useRef(true)
  useEffect(() => { open.current = true; return () => { open.current = false } }, [])
  return open
}
export const questionKey = (question: Question) => question.service + '/' + question.name

export function templateCalls(organization: Organization, token: string) {
  const call = <T>(path: string, method: 'GET' | 'POST' | 'DELETE' = 'GET', body?: object, signal?: AbortSignal) =>
    callApi<T>('/templates' + path, { token, organization: organization.slug, method, body, signal })
  return {
    list: (signal?: AbortSignal) => call<Template[]>('', 'GET', undefined, signal),
    read: (name: string, signal?: AbortSignal) => call<TemplateContent>('/' + name, 'GET', undefined, signal),
    images: (name: string, signal?: AbortSignal) => call<TemplateImage[]>(`/${name}/images`, 'GET', undefined, signal),
    /** Without a name, the short name comes from the title in the file. Without basedOn, this replaces what is there. */
    save: (file: string, name?: string, basedOn?: number) => call<SavedTemplate>('', 'POST', { file, name, basedOn }),
    remove: (name: string) => call<void>('/' + name, 'DELETE'),
    use: (name: string, body: { title: string; answers: Record<string, Record<string, string>>; images: Record<string, string> }) =>
      call<{ name: string; title: string; version: number }>(`/${name}/applications`, 'POST', body),
  }
}
export type TemplateCalls = ReturnType<typeof templateCalls>

/** Groups values by service and then by name, as the API wants them. */
export function byService<T>(rows: { service: string; name: string; value: T }[]) {
  // Names such as constructor are allowed, so these can't inherit anything.
  const result: Record<string, Record<string, T>> = Object.create(null)
  for (const { service, name, value } of rows) (result[service] ??= Object.create(null))[name] = value
  return result
}
