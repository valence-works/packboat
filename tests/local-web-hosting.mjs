import {screenText} from './browser.mjs'
import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {randomBytes,createHash,X509Certificate} from 'node:crypto'
import {openSync,closeSync} from 'node:fs'
import {readFile,mkdir} from 'node:fs/promises'
import {get} from 'node:https'
import {resolve} from 'node:path'
import {fileURLToPath} from 'node:url'

export async function startGateway({directory,runnerEnv,runnerPort,services,until,port}) {
  const storage=resolve(directory,'tls')
  await mkdir(storage,{mode:0o700})
  const key=randomBytes(32).toString('hex')
  Object.assign(runnerEnv,{Runner__WebHosting__Port:String(port),Runner__WebHosting__Key:key})
  const output=openSync(resolve(directory,'gateway.log'),'a',0o600)
  const gateway=spawn(process.env.PACKBOAT_CADDY||'caddy',['run','--config',fileURLToPath(new URL('../deploy/local-web/Caddyfile',import.meta.url))],{
    env:{PATH:process.env.PATH,HOME:storage,XDG_DATA_HOME:storage,XDG_CONFIG_HOME:storage,
      PACKBOAT_RUNNER_PORT:String(runnerPort),PACKBOAT_HTTPS_PORT:String(port),PACKBOAT_GATEWAY_KEY:key,PACKBOAT_TLS_STORAGE:storage},
    stdio:['ignore',output,output]})
  closeSync(output)
  await new Promise((ok,fail)=>{gateway.once('spawn',ok);gateway.once('error',fail)})
  services.unshift(gateway)
  const root=resolve(storage,'pki/authorities/local/root.crt')
  const ca=await until(()=>readFile(root),'Caddy did not issue a local CA. Check gateway.log.',15000)
  const website=label=>'https://'+label+'.packboat.localhost:'+port
  const visit=(label,path='/',headers={})=>new Promise((ok,fail)=>{
    const hostname=label+'.packboat.localhost'
    const req=get({hostname:'127.0.0.1',port,servername:hostname,path,headers:{Host:hostname+':'+port,...headers},
      ca,agent:false,timeout:6000},res=>{
      const cert=new X509Certificate(res.socket.getPeerCertificate().raw)
      const pin=createHash('sha256').update(cert.publicKey.export({type:'spki',format:'der'})).digest('base64')
      let body=''
      res.setEncoding('utf8').on('data',s=>{body+=s}).on('end',()=>ok({status:res.statusCode,body,pin}))
    })
    req.on('timeout',()=>req.destroy(Error('Local HTTPS timeout'))).on('error',fail)
  })
  console.log('Local HTTPS gateway',port,'CA',root)
  return {website,visit,port,root}
}

export async function proveHosting({owner,other,signIn,org,portalUrl,directory,gateway,docker,containers,localImages,until,chromium,restart}) {
  const page=await owner.context.newPage()
  const root=portalUrl+'/api/orgs/'+org+'/runtime'
  const read=async path=>(await page.request.get(root+path)).json()
  const post=(path,data)=>page.request.post(root+'/applications'+path,{data,headers:{'X-CSRF':owner.csrfToken}})
  async function send(path,data) {
    const response=await post(path,data)
    assert.ok(response.ok(),path+' '+response.status()+' '+(response.ok()?'':(await response.text()).slice(0,200)))
    return response.json()
  }
  const {website,visit,port}=gateway
  const source=(await read('/sources')).sources.find(s=>s.id==='local')
  assert.match(source.registry,/^127\.0\.0\.1:\d+$/)
  assert.equal(source.namespace,'packboat/external/'+org.replaceAll('-',''))
  const url=portalUrl+'/?view=applications&application=operate&organization='+org
  async function deploy(service,name) {
    const repository=source.namespace+'/'+service,tag=source.registry+'/'+repository+':local'
    localImages.push(tag)
    docker('build','--pull=false','--provenance=false','--target',service,'-t',tag,'samples/web-hosting')
    docker('push',tag)
    const review=await send('/review',{name,services:[{service,readinessPath:'/ready',image:{sourceId:source.id,
      repository,reference:'local',containerPort:8080,appPath:'/',container:{restart:'unless-stopped',variables:[]}}}],connections:[]})
    const app=review.application
    const container='packboat-'+org.replaceAll('-','')+'-svc-'+service+'-'+app.members[0].launch.id.replaceAll('-','')
    containers.push(container)
    await send('',{ticket:review.ticket})
    await until(async()=> (await read('/applications')).find(o=>o.receipt.application.id===app.id)?.status==='Ready','Waiting for '+name)
    console.log('Ready',name)
    return {id:app.id,container,launch:app.members[0].launch.id,digest:app.members[0].launch.source.digest,service}
  }
  const button=(name,where=page)=>where.getByRole('button',{name,exact:true})
  const site=label=>page.getByRole('article',{name:label+' website'})
  const picture=async name=>{
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'Unexpected horizontal scroll')
    await page.screenshot({path:resolve(directory,'web-'+name+'.png'),fullPage:true})
  }
  const confirm=async action=>{
    await button('Review website').click()
    const approve=button('Confirm '+({connect:'connection',retire:'release'}[action]||action))
    await approve.waitFor()
    const [result]=await Promise.all([
      page.waitForResponse(r=>r.request().method()==='POST' && r.url()===root+'/applications/websites'),
      approve.click()
    ])
    assert.ok(result.ok(),(await result.text()).slice(0,140))
    await approve.waitFor({state:'detached'})
  }
  async function connect(label,target) {
    await button('Connect website').press('Enter')
    await page.getByLabel('Subdomain',{exact:true}).fill(label)
    await page.getByRole('combobox',{name:'Web deployment',exact:true}).selectOption(target.launch)
    await confirm('connect')
    await site(label).waitFor()
  }
  async function about(label,release) {
    const response=await visit(label,'/about?check=real',{'X-Packboat-Port':'1','X-Packboat-Resolve':'ignored'})
    assert.equal(response.status,200,response.body.slice(0,120))
    assert.deepEqual(JSON.parse(response.body),{site:label,release,host:label+'.packboat.localhost:'+port,
      scheme:'https',internalHeaders:false,path:'/about?check=real'})
  }
  page.setDefaultTimeout(18000)
  try {
    await page.setViewportSize({width:1410,height:990})
    const cafe=await deploy('cafe','North Pier Café')
    const cycles=await deploy('cycles','Wheelhouse Cycles')
    const empty=await visit('cafe')
    assert.equal(empty.status,404)
    await page.goto(url)
    await connect('cafe',cafe)
    await about('cafe',1)
    await connect('cycles',cycles)
    assert.equal((await other.context.request.get(root+'/applications/websites')).status(),404)
    await about('cycles',1)
    await picture('sites')
    console.log('Distinct verified HTTPS origins served both apps, with the original host, path and query')
    const candidate=await deploy('cafe-next','North Pier Café v2')
    assert.notEqual(candidate.digest,cafe.digest)
    const {exercise}=await import('./web-hosting-journey.mjs')
    await exercise({page,signIn,url,directory,read,post,send,visit,website,port,rootCA:gateway.root,pin:empty.pin,
      cafe,cycles,candidate,button,site,picture,confirm,about,until,chromium,restart,docker})
  } catch(e) {
    await page.screenshot({path:resolve(directory,'web-failure.png'),fullPage:true}).catch(()=>{})
    console.log('Website view', (await screenText(page,'body')).slice(-520))
    throw e
  }
}
