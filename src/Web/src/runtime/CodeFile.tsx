import { useEffect, useRef } from 'react'

export const fileName = (...parts:string[]) => parts.map(p=>p.toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-+|-+$/g,'') || 'application').join('.')+'.yaml'

// A # inside quotes is part of a value.
const hasComment = (text:string) => /(^|\s)#/m.test(text.replace(/([\s[{,])("(?:\\.|[^"\\\n])*"|'(?:''|[^'\n])*')/g,'$1'))

export function downloadFile(name:string,text:string) {
  const url = URL.createObjectURL(new Blob([text],{type:'application/yaml'}))
  const link = document.createElement('a')
  link.href = url; link.download = name; link.click()
  // The browser needs the address until the download has started.
  setTimeout(()=>URL.revokeObjectURL(url),1000)
}

// A plain text field on purpose. The server reads the file and names the line when something is wrong.
export function CodeFile({label,name,text,setText,error,busy,keepsComments}:{
  label:string; name:string; text:string; setText:(text:string)=>void; error:string; busy:boolean; keepsComments?:boolean
}) {
  const area = useRef<HTMLTextAreaElement>(null)
  useEffect(()=>{
    const line = Number(/^Line (\d+):/.exec(error)?.[1])
    const field = area.current
    if (!line || !field) return
    const lines = field.value.split('\n'), start = lines.slice(0,line-1).join('\n').length+(line>1 ? 1 : 0)
    field.focus()
    field.setSelectionRange(start,start+(lines[line-1]?.length ?? 0))
    field.scrollTop = Math.max(0,(line-5)*field.scrollHeight/lines.length)
  },[error])
  return <div className="pa-code">
    <textarea ref={area} className="field" aria-label={label} spellCheck={false} autoCapitalize="off" autoCorrect="off" wrap="off"
      rows={Math.min(32,Math.max(14,text.split('\n').length+1))} value={text} disabled={busy} onChange={e=>setText(e.target.value)}/>
    {error && <p role="alert" className="notice">{error}</p>}
    {!keepsComments && hasComment(text) && <p role="status" className="notice">Packboat doesn’t keep comments (#). They disappear once it reads this file.</p>}
    <div className="pa-actions">
      <button type="button" className="pc-text" onClick={()=>downloadFile(name,text)}>Download {name}</button>
      <label className="pc-text pa-upload">Upload a file<input type="file" accept=".yaml,.yml" disabled={busy} onChange={async e=>{
        const input = e.currentTarget, file = input.files?.[0]
        if (file) setText((await file.text()).replace(/\r\n?/g,'\n'))
        input.value = ''
      }}/></label>
    </div>
  </div>
}

// Shows what saving on top of someone else's version would change. Long files are compared from the first to the last difference.
export function Difference({before,after,label}:{before:string;after:string;label:string}) {
  const rows = compare(before.trimEnd().split('\n'),after.trimEnd().split('\n'))
  return <pre className="pa-difference" role="region" aria-label={label} tabIndex={0}>{rows.map(([sign,line],i)=>
    <span key={i} data-change={sign === ' ' ? undefined : sign}>{sign} {line}{'\n'}</span>)}</pre>
}
type Change = [' '|'+'|'-',string]
export function compare(a:string[],b:string[]):Change[] {
  let from = 0, to = 0
  while (from<a.length && from<b.length && a[from]===b[from]) from++
  while (to<a.length-from && to<b.length-from && a[a.length-1-to]===b[b.length-1-to]) to++
  const x = a.slice(from,a.length-to), y = b.slice(from,b.length-to), middle:Change[] = []
  // The longest common part keeps unchanged lines between two changes readable. Very large changes are shown as a whole.
  if (x.length*y.length>1_000_000) middle.push(...x.map((l):Change=>['-',l]),...y.map((l):Change=>['+',l]))
  else {
    const length = Array.from({length:x.length+1},()=>new Uint32Array(y.length+1))
    for (let i=x.length-1; i>=0; i--) for (let j=y.length-1; j>=0; j--)
      length[i][j] = x[i]===y[j] ? length[i+1][j+1]+1 : Math.max(length[i+1][j],length[i][j+1])
    let i = 0, j = 0
    while (i<x.length || j<y.length)
      if (i<x.length && j<y.length && x[i]===y[j]) {middle.push([' ',x[i]]);i++;j++}
      else if (j>=y.length || i<x.length && length[i+1][j]>=length[i][j+1]) middle.push(['-',x[i++]])
      else middle.push(['+',y[j++]])
  }
  const same = (lines:string[]) => lines.map((l):Change=>[' ',l])
  return [...same(a.slice(0,from)),...middle,...same(a.slice(a.length-to))]
}
