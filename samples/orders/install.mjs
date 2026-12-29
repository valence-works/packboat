// Build the images of the template into the workspace registry, and write a template that names them there.
import assert from 'node:assert/strict'
import {execFileSync} from 'node:child_process'
import {readFile, writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'
import {fileURLToPath} from 'node:url'

export async function install({source,org,directory,docker,localImages}) {
  assert.match(source.registry,/^127\.0\.0\.1:\d+$/)
  assert.equal(source.namespace,'packboat/external/'+org.replaceAll('-',''))
  const sample=fileURLToPath(new URL('.',import.meta.url))
  const output=resolve(directory,'orders-publish')
  execFileSync('dotnet',['publish',resolve(sample,'Orders.csproj'),'-c','Release','-o',output],{stdio:'inherit'})
  const text=(await readFile(resolve(sample,'orders.yaml'),'utf8')).replace(/^#.*\n/,'')
    .replaceAll('registry.example',source.registry+'/'+source.namespace)
  for (const [,tag,service] of text.matchAll(/image: (\S+\/(\S+):\S+)/g)) {
    localImages.push(tag)
    docker('build','--pull=false','--provenance=false','--target',service,'-t',tag,'-f',resolve(sample,'Dockerfile'),output)
    docker('push',tag)
  }
  const file=resolve(directory,'orders.yaml')
  await writeFile(file,text)
  return file
}
