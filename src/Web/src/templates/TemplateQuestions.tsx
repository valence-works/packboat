import { useEffect, useState } from 'react'
import { byService, questionKey, text, type TemplateCalls, type TemplateContent, type TemplateImage } from './templateApi'

export type TemplateChoices = { answers: Record<string, Record<string, string>>; images: Record<string, string> }

/** Which images of a template you can't use. This asks every registry, so the questions don't wait for it. */
export function useImages(calls: TemplateCalls, organization: string, name: string) {
  const [images, setImages] = useState<TemplateImage[]>()
  const [unchecked, setUnchecked] = useState('')
  const [round, check] = useState(0)
  useEffect(() => {
    const abort = new AbortController()
    calls.images(name, abort.signal).then(rows => { setImages(rows); setUnchecked('') }).catch(reason => { if (!abort.signal.aborted) setUnchecked(text(reason)) })
    return () => abort.abort()
  }, [organization, name, round])
  return { checking: !images, unchecked, unusable: images?.filter(row => row.problem) ?? [], again: () => { setUnchecked(''); check(value => value + 1) } }
}

/** What somebody filled in. An open question stays open, so each environment can fill it in. */
export function readChoices(form: FormData, template: TemplateContent, unusable: TemplateImage[]): TemplateChoices {
  return {
    answers: byService(template.questions.map(row => ({ ...row, value: String(form.get('answer ' + questionKey(row)) ?? '') })).filter(row => row.value)),
    images: Object.fromEntries(unusable.map(row => [row.service, String(form.get('image ' + row.service) ?? '').trim()]).filter(([, value]) => value))
  }
}

/** The fields of a form for what a template needs. */
export function TemplateQuestions({ template, images: { checking, unchecked, unusable, again }, busy, children }: {
  template: TemplateContent; images: ReturnType<typeof useImages>; busy: boolean; children?: React.ReactNode
}) {
  const several = new Set([...template.questions, ...template.secrets].map(row => row.service)).size > 1
  return <>
    {template.questions.map(row => <label key={questionKey(row)}>{row.about ?? row.name}
      <input className="field" name={'answer ' + questionKey(row)} maxLength={2048} autoComplete="off" disabled={busy}/>
      <small>{several && row.service + ' · '}{row.name}</small></label>)}
    {!!template.questions.length && <p><small>What you leave open is filled in for each environment, under Environment values.</small></p>}
    {children}
    {unchecked ? <p role="status"><small>Packboat couldn’t check whether you can use the images. {unchecked} <button type="button" className="pc-text" onClick={again}>Retry</button></small></p>
      : checking && <p role="status"><small>Checking whether you can use the images…</small></p>}
    {unusable.map(row => <label key={row.service}>Another image for {row.service}
      <input className="field" name={'image ' + row.service} placeholder={row.image.split('@')[0]} autoComplete="off" spellCheck={false} disabled={busy}/>
      <small>{row.problem} Name an image that you can use, or leave this open to try {row.image.split('@')[0]} again.</small></label>)}
    {!!template.secrets.length && <div><h3 className="pt-title">You need this when you deploy</h3>
      <ul className="pt-needs">{template.secrets.map(row => <li key={questionKey(row)}>{row.about ?? row.name}{row.about && <small>{several && row.service + ' · '}{row.name}</small>}</li>)}</ul></div>}
  </>
}
