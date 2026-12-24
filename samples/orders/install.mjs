// Populate a local operator catalog from the inspected manifests in the workspace registry.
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
  const descriptions=JSON.parse(await readFile(resolve(sample,'gallery.json'),'utf8'))
  for (const item of descriptions.filter(d=>!d.resource)) {
    const repository=source.namespace+'/'+item.service
    const tag=source.registry+'/'+repository+':'+item.gallery.version
    localImages.push(tag)
    docker('build','--pull=false','--provenance=false','--target',item.service,'-t',tag,'-f',resolve(sample,'Dockerfile'),output)
    docker('push',tag)
    const manifest=await fetch('http://'+source.registry+'/v2/'+repository+'/manifests/'+item.gallery.version,{
      method:'HEAD',headers:{Accept:'application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'}
    })
    assert.equal(manifest.status,200)
    const digest=manifest.headers.get('docker-content-digest')
    assert.match(digest,/^sha256:[a-f0-9]{64}$/)
    Object.assign(item,{registry:source.registry,repository,digest})
    console.log(item.service,digest)
  }
  const file=resolve(directory,org.replaceAll('-','')+'.json')
  await writeFile(file,JSON.stringify(descriptions),{flag:'wx'})
  return {file,descriptions,reference:[]}
}
