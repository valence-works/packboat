import assert from 'node:assert/strict'
import {execFileSync} from 'node:child_process'
import {randomBytes} from 'node:crypto'
import {mkdir,rm,writeFile} from 'node:fs/promises'
import {resolve} from 'node:path'

// A second, read-only TLS endpoint shares the test registry's blobs. Only the kind node pulls from it.
export async function managedNamespace({kube,run,input,name,node,registry,ns,org,docker,directory,env,cleanup}) {
  const nodeIP=docker('inspect','--format','{{(index .NetworkSettings.Networks "'+name+'").IPAddress}}',node)
  assert.match(nodeIP,/^10\.\d+\.\d+\.\d+$/)
  const server='https://'+nodeIP+':6443'
  kube('--server='+server,'--request-timeout=5s','get','--raw=/version')
  const address=nodeIP.replace(/\.\d+$/,'.29'),mirror=address+':5000'
  const certs=resolve(directory,'private-registry')
  await mkdir(certs,{mode:0o700})
  cleanup.push(()=>rm(certs,{recursive:true,force:true}))
  const cert=resolve(certs,'tls.crt'),key=resolve(certs,'tls.key')
  execFileSync('openssl',['req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=local-test',
    '-addext','subjectAltName=IP:'+address,'-keyout',key,'-out',cert],{stdio:'ignore'})
  const password=randomBytes(32).toString('hex')
  const htpasswd=execFileSync('htpasswd',['-niB','pilot'],{input:password+'\n'})
  await writeFile(resolve(certs,'htpasswd'),htpasswd,{mode:0o600})
  const container=docker('run','-d','--network',name,'--ip',address,'--volumes-from',registry+':ro','-v',certs+':/tls:ro',
    '-e','REGISTRY_HTTP_TLS_CERTIFICATE=/tls/tls.crt','-e','REGISTRY_HTTP_TLS_KEY=/tls/tls.key',
    '-e','REGISTRY_AUTH=htpasswd','-e','REGISTRY_AUTH_HTPASSWD_REALM=pilot','-e','REGISTRY_AUTH_HTPASSWD_PATH=/tls/htpasswd',
    'registry:2')
  cleanup.push(()=>docker('rm','-f',container))
  const trust='/etc/containerd/certs.d/'+mirror
  docker('exec',node,'mkdir','-p',trust)
  docker('cp',cert,node+':'+trust+'/ca.crt')
  const response=docker('exec',node,'curl','--retry','8','--retry-connrefused','-sS','--cacert',trust+'/ca.crt',
    '-o','/dev/null','-w','%{http_code}','https://'+mirror+'/v2/')
  assert.equal(response,'401','The private mirror must challenge anonymous pulls over trusted TLS')
  const auth=Buffer.from('pilot:'+password).toString('base64')
  const credentials=Buffer.from(JSON.stringify({auths:{[mirror]:{auth}}})).toString('base64')
  const apply=obj=>input(JSON.stringify(obj),'apply','-f','-')
  apply({apiVersion:'v1',kind:'Secret',metadata:{name:'registry-reader'},type:'kubernetes.io/dockerconfigjson',
    data:{'.dockerconfigjson':credentials}})
  const policy=(name,selector,ingress)=>apply({apiVersion:'networking.k8s.io/v1',kind:'NetworkPolicy',metadata:{name},
    spec:{podSelector:selector,policyTypes:['Ingress'],ingress}})
  const isolate=()=>policy('packboat-isolation',{},[])
  isolate()
  policy('operator-store',{matchLabels:{app:'existing-database'}},[{from:[{podSelector:{
    matchLabels:{'app.kubernetes.io/managed-by':'packboat'}}}],ports:[{port:27017,protocol:'TCP'}]}])
  Object.assign(env,{Runner__Kubernetes__Managed:'true',Runner__Kubernetes__Server:server,
    Runner__Kubernetes__PullSource:'local',Runner__Kubernetes__Mirror:mirror,Runner__Kubernetes__PullSecret:'registry-reader'})
  console.log('Isolated HTTPS API reachable on the kind network. Private registry and namespace provisioned by test operator.')
  return {mirror,isolate,redacted:text=>assert.ok(![auth,password,credentials].some(s=>text.includes(s)),'Pull credentials leaked'),
    restoreRole:()=>run('create','rolebinding','controllers','--role=controllers','--serviceaccount='+ns+':packboat'),
    verifyRecovery}
}

export async function verifyRecovery({k,first,second,until,rows,placeOrder,page,directory,apps}) {
  const {deployed}=first
  const desk=deployed.members.find(m=>m.service==='order-desk')
  const board=deployed.members.find(m=>m.service==='dispatch-board')
  const pods=()=>JSON.parse(k.run('get','pods','-l','packboat.dev/member='+desk.launch.id.replaceAll('-',''),'-o','json')).items
  const old=pods()[0]
  // Ensure an undeclared call from the desk to the board is blocked, even though its Service exists.
  const check=k.run('exec',old.metadata.name,'--','node','-e',
    "const s=require('net').connect(8080,'"+board.networkName+"'); s.on('connect',()=>process.exit(2));"+
    "s.setTimeout(3000,()=>{console.log('blocked');s.destroy()});s.on('error',e=>{console.log(e.code);process.exit(3)})")
  assert.equal(check,'blocked')
  k.run('delete','pod',old.metadata.name,'--wait=true','--timeout=45s')
  const replacement=await until(async()=>{
    const [pod]=pods()
    if(!pod || pod.metadata.uid===old.metadata.uid || !pod.status?.conditions?.some(c=>c.type==='Ready' && c.status==='True'))return false
    return (await apps()).some(a=>a.receipt.application.id===deployed.id && a.status==='Ready') && pod
  },'Waiting for automatic Order Desk replacement')
  assert.equal(replacement.spec.containers[0].image,old.spec.containers[0].image)
  first.desk=await k.forward(desk.networkName)
  assert.ok((await rows(first.desk)).some(r=>r.id===second.id))
  const recovered=await placeOrder(page,directory,first.desk,first.board,'Harbor coffee','managed-recovery')
  assert.notEqual(recovered.id,second.id)
  console.log('Undeclared traffic blocked. Lost Pod replaced at the same digest, retained database read and new MQTT delivery passed.')
  return recovered.id
}
