import assert from 'node:assert/strict'
import {spawnSync} from 'node:child_process'
import {createHash,randomBytes} from 'node:crypto'
import {readFile,writeFile} from 'node:fs/promises'
import {connect} from 'node:tls'
import {resolve} from 'node:path'

function guest(args,input,fail=true) {
  const result=spawnSync('limactl',['shell','--workdir=/tmp','pbweb','sudo',...args],{encoding:'utf8',input,timeout:120_000})
  if(fail && result.status!==0) throw Error(args[0]+' in isolated guest failed. '+result.stderr.slice(-500))
  return result.stdout.trim()
}

export async function proveServer({owner,other,org,portalUrl,directory,docker,repositoryHost,localImages,until,offline,recover,chromium,signIn}) {
  assert.equal(process.env.PACKBOAT_LAB_MACHINE,'pbweb')
  guest(['test','-f','/root/pbweb-disposable'])
  guest(['test','!','-e','/var/lib/packboat-server'])
  assert.match(repositoryHost,/^127\.0\.0\.1:\d+$/)
  assert.match(portalUrl,/^http:\/\/127\.0\.0\.1:\d+$/)
  console.log('Isolated Linux host',guest(['docker','version','--format','{{.Server.Os}}/{{.Server.Arch}} {{.Server.Version}}']),directory)
  for(const port of [new URL(portalUrl).port,repositoryHost.split(':')[1]])
    guest(['systemd-run','--unit=packboat-lab-'+port,'/usr/bin/socat','TCP4-LISTEN:'+port+',bind=127.0.0.1,reuseaddr,fork','TCP4:host.lima.internal:'+port])
  const page=await owner.context.newPage()
  const root=portalUrl+'/api/orgs/'+org+'/runtime'
  const server=root+'/server'
  const state=async()=> (await (await page.request.get(server)).json()).server
  const post=(path,data)=>page.request.post(root+path,{data,headers:{'X-CSRF':owner.csrfToken}})
  async function send(path,data) {
    const response=await post(path,data)
    if(!response.ok()) throw Error(path+' '+response.status()+' '+(await response.text()).slice(0,200))
    return response.json()
  }
  const screen=name=>page.screenshot({path:resolve(directory,'server-'+name+'.png'),fullPage:true})
  const button=(name,where=page)=>where.getByRole('button',{name,exact:true})
  const click=(name,where)=>button(name,where).click({timeout:10000})
  const zone='apps.packboat.test'
  const namespace='packboat/external/'+org.replaceAll('-','')+'/web'
  const prefix=repositoryHost+'/'+namespace
  assert.equal((await other.context.request.get(server)).status(),404)
  assert.equal((await page.request.post(server+'/register',{data:{name:'test',domain:zone}})).status(),400)
  assert.equal((await post('/server/register',{name:'test',domain:'apps.example.org'})).status(),409)
  await page.setViewportSize({width:1366,height:850})
  await page.goto(portalUrl+'/?view=environments&organization='+org)
  await page.getByRole('navigation',{name:'Workspace',exact:true}).getByRole('link',{name:'Web server',exact:true}).click({timeout:14000})
  await page.getByLabel('Server name').fill('Harbor demo')
  await page.getByLabel('DNS zone').fill(zone)
  await screen('add')
  await button('Get pairing code').press('Enter')
  await click('Show pairing code')
  const code=await page.getByLabel('Pairing code',{exact:true}).innerText()
  assert.ok(/^[0-9a-f]{64}$/.test(code))
  await click('Hide code')
  const installer=await (await page.request.get(server+'/installer')).body()
  assert.deepEqual(installer,await readFile(new URL('../deploy/server/packboat-server.py',import.meta.url)))
  guest(['install','-m','600','/dev/stdin','/root/packboat-server.py'],installer)
  const auth=(method,key,data)=>fetch(portalUrl+'/server-agent/'+org+'/'+method,{method:'POST',
    headers:{'Content-Type':'application/json',Authorization:'Bearer '+key},body:JSON.stringify(data)})
  const pair={domain:zone,credential:randomBytes(32).toString('hex'),platform:'linux/arm64',prefix,port:8443}
  assert.equal((await auth('pair',pair.credential,pair)).status,401)
  guest(['python3','-I','/root/packboat-server.py','install','--portal',portalUrl,'--workspace',org,'--zone',zone,'--allow',prefix,'--local'],code+'\n')
  assert.equal((await auth('pair',code,pair)).status,401)
  const established=await until(async()=>{const s=await state();return s?.gateway && s.online && s},'Agent did not enroll',25000)
  assert.equal((await auth('sync',code,{revision:established.revision,healthy:[],gateway:true})).status,401)
  assert.ok(!JSON.stringify(established).includes(code))
  await page.getByText('Online',{exact:true}).first().waitFor({timeout:12000})
  console.log('Owner pairing, CSRF, workspace isolation, code replay and unauthenticated heartbeat checks passed')
  const buildImage=target=>{
    const repository=namespace+'/'+target,tag=repositoryHost+'/'+repository+':local'
    localImages.push(tag)
    docker('build','--pull=false','--provenance=false','--target',target,'-t',tag,'samples/web-hosting')
    const digest=docker('push',tag).match(/digest: (sha256:[0-9a-f]{64})/)[1]
    return {registry:repositoryHost,repository,digest}
  }
  const cafe=buildImage('cafe'),cycles=buildImage('cycles'),next=buildImage('cafe-next')
  const save=async(name,image,parent,extra={})=>(await send('/applications/definitions',{parent,definition:{name,
    services:[{name:'web',image,settings:[],port:8080,path:'/',readiness:'/ready',restart:'always',...extra}],resources:[],connections:[]}})).reference
  const first=await save('North Pier Café',cafe)
  const second=await save('Wheelhouse Cycles',cycles)
  const v2=await save('North Pier Café',next,first,{settings:[{name:'DEMO_KEY',secret:true}]})
  const keep=process.argv.includes('--keep-preview')
  const secretDir='/var/lib/packboat-server/secrets/'+v2.id
  function installDemoSecret() {
    const secret=randomBytes(24).toString('hex')
    guest(['mkdir','-m','700',secretDir])
    guest(['install','-m','600','/dev/stdin',secretDir+'/2.json'],JSON.stringify({DEMO_KEY:secret}))
    return secret
  }
  if(keep) installDemoSecret()
  const v3=keep?undefined:await save('North Pier Café',cafe,v2,{readiness:'/not-ready'})
  const edit=(label,version,revision=established.revision,action='deploy')=>({label,version,revision,action})
  if(!keep) {
    const unsuitable=await save('Needs storage',cafe,undefined,{mount:'/data'})
    assert.equal((await post('/server/review',edit('disk',unsuitable))).status(),409)
    const unset=await save('Needs a value',cafe,undefined,{settings:[{name:'CURRENCY',value:null,secret:false}]})
    const missing=await post('/server/review',edit('unset',unset))
    assert.equal(missing.status(),409)
    assert.match(await missing.text(),/CURRENCY/)
    const outside=await save('Outside allowed scope',{...cafe,repository:namespace+'-other/cafe'})
    assert.equal((await post('/server/review',edit('outside',outside))).status(),409)
  }
  assert.equal((await post('/server/review',edit('two.labels',first))).status(),409)
  const stale=await send('/server/review',edit('cycles',second))
  const card=name=>page.locator('.ws-page .pa-detail').filter({has:page.getByRole('heading',{name})})
  async function confirm(action,previous,expectError) {
    const response=page.waitForResponse(r=>r.url()===server+'/apply',{timeout:14000})
    await click(action==='Deploy website'?'Confirm deployment':action==='Remove website'?'Confirm removal':'Confirm '+action.toLowerCase())
    assert.equal((await response).status(),200)
    const result=await until(async()=>{
      const s=await state()
      return s && s.revision!==previous && !s.pending && s
    },'Missing acknowledgement for '+action,65000)
    if(expectError) assert.match(result.error,expectError)
    else assert.ok(!result.error,result.error)
    await until(()=>button('Deploy website').isEnabled(),'Waiting for server page',11000)
    return result
  }
  async function deploy(label,version,expectError) {
    const before=await state()
    const action=version.version===1?'Deploy website':'Update'
    await click(action,action==='Update'?card(/North Pier Café/):page)
    await page.getByRole('combobox',{name:'Saved version'}).selectOption(version.id+'-'+version.version)
    if(action==='Deploy website') await page.getByLabel('Subdomain',{exact:true}).fill(label)
    await click('Review deployment')
    await page.getByRole('heading',{name:'Review · '+action}).waitFor({timeout:9000})
    assert.ok((await page.locator('.ws-page').innerText()).includes(label+'.'+zone))
    if(version===first) {
      await screen('review')
      await click('Back')
      assert.equal(await page.getByLabel('Subdomain').inputValue(),label)
      assert.equal(await page.getByRole('combobox',{name:'Saved version'}).inputValue(),version.id+'-'+version.version)
      await click('Review deployment')
    }
    return confirm(action,before.revision,expectError)
  }
  const visit=(label,extra=[],fail=true)=>guest(['curl','-fsS','--max-time','5','--noproxy','*','--cacert',
    '/var/lib/packboat-server/tls/caddy/pki/authorities/local/root.crt','--resolve',label+'.'+zone+':8443:127.0.0.1',
    ...extra,'https://'+label+'.'+zone+':8443/about?check=1'],undefined,fail)
  async function verify(label,release) {
    const answer=await until(()=>JSON.parse(visit(label)),'No trusted HTTPS response for '+label,15000)
    assert.deepEqual(answer,{site:label,release,host:label+'.'+zone+':8443',scheme:'https',internalHeaders:false,path:'/about?check=1'})
  }
  const deployed=await deploy('cafe',first)
  await verify('cafe',1)
  assert.equal((await post('/server/apply',{ticket:stale.ticket})).status(),409)
  assert.equal((await post('/server/review',edit('cafe',second,deployed.revision))).status(),409)
  await deploy('cycles',second)
  await verify('cafe',1)
  await verify('cycles',1)
  assert.equal(visit('cafe',['-H','Host: cycles.'+zone,'-w','%{http_code}'],false),'421')
  assert.equal(visit('unknown',[],false),'')
  console.log('Two independently pinned apps served through trusted local HTTPS, stale and duplicate host reviews denied')
  await page.getByText('HTTP ready',{exact:true}).nth(1).waitFor()
  await screen('sites')
  await page.setViewportSize({width:390,height:844})
  await screen('mobile')
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  await page.setViewportSize({width:1366,height:850})
  const url=page.url()
  await page.getByRole('link',{name:/← Applications/}).click()
  await page.getByRole('link',{name:'Web server',exact:true}).click()
  await page.getByText('HTTP ready',{exact:true}).nth(1).waitFor()
  if(await browse({chromium,signIn,zone,url,until,directory})) return
  await deploy('cafe',v2,/secret file/)
  await verify('cafe',1)
  const secret=installDemoSecret()
  await deploy('cafe',v2)
  await verify('cafe',2)
  await verify('cycles',1)
  assert.ok(!JSON.stringify(await state()).includes(secret))
  assert.ok(!guest(['cat','/var/lib/packboat-server/state.json']).includes(secret))
  assert.ok(!(await readFile(resolve(directory,'server-journal',org.replaceAll('-','')+'.json'),'utf8')).includes(secret))
  console.log('Failed secret preflight retained the original app. Version 2 succeeded with the server-local secret')
  await deploy('cafe',v3,/HTTP check/)
  await verify('cafe',2)
  await verify('cycles',1)
  console.log('Unhealthy replacement rejected. Existing versions stayed live')
  async function change(action) {
    const before=await state()
    await click(action,card(/North Pier Café/))
    return confirm(action,before.revision)
  }
  await change('Roll back')
  await verify('cafe',1)
  await verify('cycles',1)
  const revision=(await state()).revision
  guest(['systemctl','stop','packboat-server'])
  await offline()
  await verify('cafe',1)
  await verify('cycles',1)
  guest(['systemctl','restart','docker'])
  await verify('cafe',1)
  await verify('cycles',1)
  await recover()
  await page.reload()
  await page.getByText('Offline',{exact:true}).first().waitFor({timeout:45000})
  assert.equal((await post('/server/review',edit('other',second,revision))).status(),409)
  guest(['systemctl','start','packboat-server'])
  await until(async()=> (await state()).online,'No fresh heartbeat')
  await page.getByText('Online',{exact:true}).first().waitFor()
  console.log('Rollback, portal, runner and agent outage, Docker restart, offline block and durable recovery passed')
  assert.equal((await post('/server/review',edit('cafe',null,revision,'remove'))).status(),409)
  assert.equal((await post('/server/'+revision+'/forget',{})).status(),409)
  await change('Disconnect')
  assert.equal(visit('cafe',[],false),'')
  await verify('cycles',1)
  await change('Reconnect')
  await verify('cafe',1)
  await change('Disconnect')
  await change('Remove website')
  assert.equal(visit('cafe',[],false),'')
  await verify('cycles',1)
  assert.equal(guest(['docker','ps','-a','--format','{{.Names}}']).split('\n').length,2)
  assert.equal(guest(['docker','network','ls','--filter','label=io.packboat.server','--format','{{.Name}}']).split('\n').filter(Boolean).length,1)
  console.log('Disconnect, reconnect and selective removal left only Cycles and Caddy running')
  await writeFile(resolve(directory,'server-result.json'),JSON.stringify({
    zone,platform:established.platform,engine:guest(['docker','version','--format','{{.Server.Version}}']),
    gateway:guest(['docker','inspect','--format','{{.Config.Image}}','packboat-web-gateway']),
    pins:{cafe:cafe.digest,cycles:cycles.digest,update:next.digest},
    checks:['pairing','cross-workspace denial','source restriction','stale review','TLS and host isolation',
      'secret file','unhealthy update','rollback','offline serving','Docker restart','agent recovery','disconnect','reconnect','selective removal'],
    publicDns:false,publicCertificates:false
  },null,2)+'\n')
}

// Trust each local leaf only in this isolated browser, after validating its chain and DNS identity.
async function browse({chromium,signIn,zone,url,until,directory}) {
  const keep=process.argv.includes('--keep-preview')
  const ca=guest(['cat','/var/lib/packboat-server/tls/caddy/pki/authorities/local/root.crt'])
  const names=['cafe.'+zone,'cycles.'+zone]
  const pins=await Promise.all(names.map(servername=>until(()=>new Promise((done,fail)=>{
    const socket=connect({host:'127.0.0.1',port:8443,servername,ca},()=>{
      const key=socket.getPeerX509Certificate().publicKey.export({type:'spki',format:'der'})
      socket.end()
      done(createHash('sha256').update(key).digest('base64'))
    })
    socket.setTimeout(3000,()=>socket.destroy(Error('TLS timeout'))).once('error',fail)
  }),'Loopback TLS forwarding failed',15000)))
  const browser=await chromium.launch({executablePath:process.env.PORTAL_BROWSER_EXECUTABLE || undefined,
    headless:!keep || !process.argv.includes('--show-preview'),handleSIGINT:!keep,handleSIGTERM:!keep,
    args:['--ignore-certificate-errors-spki-list='+pins.join(','),'--host-resolver-rules=MAP *.'+zone+' 127.0.0.1']})
  try {
    const context=await browser.newContext()
    const cafe=await context.newPage()
    const cycles=await context.newPage()
    await cafe.goto('https://'+names[0]+':8443/')
    await cafe.getByText('Almond croissant').waitFor()
    await cycles.goto('https://'+names[1]+':8443/')
    await cycles.getByLabel(/Adjust brakes/).check()
    await cycles.getByText('€ 55',{exact:true}).waitFor()
    console.log('Both HTTPS applications passed browser interactions')
    if(!keep) return false
    const portal=await context.newPage()
    await portal.goto(new URL(url).origin)
    await signIn(portal,'pilot-owner@example.invalid')
    await portal.goto(url)
    await portal.getByText('HTTP ready',{exact:true}).nth(1).waitFor()
    await portal.bringToFront()
    console.log('Packboat preview',url,'Logs',directory)
    await new Promise(done=>{process.once('SIGINT',done);process.once('SIGTERM',done);browser.once('disconnected',done)})
    return true
  } finally {await browser.close()}
}
