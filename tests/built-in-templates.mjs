import assert from 'node:assert/strict'
import {randomBytes} from 'node:crypto'
import {setTimeout as delay} from 'node:timers/promises'
import {callApi} from './api.mjs'

const get = (run,path,init) => fetch('http://127.0.0.1:'+run.hostPort+path,{redirect:'manual',...init})
const json = async (run,path,init) => {
  const response = await get(run,path,init)
  assert.ok(response.ok,path+' '+response.status+' '+(await response.clone().text()).slice(0,200))
  return response.json()
}
const basic = (user,password) => 'Basic '+Buffer.from(user+':'+password).toString('base64')

/** What each program gets as answers, and what shows that it really works. */
const programs = {
  redis: {
    check: async ({inside}) => {
      // Packboat only knows that the container runs, and it doesn't listen yet at that moment.
      const ping = () => { try { return inside('redis','sh','-c','REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli ping') } catch (reason) { return String(reason) } }
      for (let left = 30; ping().includes('refused') && left; left--) await delay(1000)
      assert.equal(ping(),'PONG')
      assert.match(inside('redis','redis-cli','ping'),/NOAUTH/)
      assert.match(inside('redis','sh','-c','REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli JSON.SET tide . 3'),/OK/)
    }
  },
  rabbitmq: {
    check: async ({inside}) => {
      for (let n=0;;n++) {
        try { inside('rabbitmq','sh','-c','rabbitmqctl authenticate_user "$RABBITMQ_DEFAULT_USER" "$RABBITMQ_DEFAULT_PASS"'); break }
        catch (error) { if (n === 30) throw error }
        await delay(2000)
      }
      assert.doesNotMatch(inside('rabbitmq','rabbitmqctl','list_users'),/guest/)
    }
  },
  grafana: {
    answers: {GF_SECURITY_ADMIN_USER:'harbor'}, secrets: {GF_SECURITY_ADMIN_PASSWORD:'Harbor-lights-1'},
    check: async ({run}) => {
      const headers = {Authorization:basic('harbor','Harbor-lights-1'),'Content-Type':'application/json'}
      assert.equal((await json(run,'/api/org',{headers})).name,'Main Org.')
      await json(run,'/api/datasources',{method:'POST',headers,body:JSON.stringify({name:'Tides',type:'prometheus',access:'proxy',url:'http://tides:9090',secureJsonData:{httpHeaderValue1:'secret'}})})
      assert.equal((await get(run,'/api/org',{headers:{Authorization:basic('admin','admin')}})).status,401)
    }
  },
  n8n: {
    answers: {DB_POSTGRESDB_SSL_ENABLED:'false'},
    check: async ({run}) => {
      const post = (path,body,cookie='') => get(run,path,{method:'POST',headers:{'Content-Type':'application/json','browser-id':'harbor',Cookie:cookie},body:JSON.stringify(body)})
      const [email,password] = ['harbor@example.com','Harbor-lights-1']
      assert.equal((await post('/rest/owner/setup',{email,password,firstName:'Harbor',lastName:'Master'})).status,200)
      const login = await post('/rest/login',{emailOrLdapLoginId:email,password})
      assert.equal(login.status,200,await login.text())
      const saved = await post('/rest/credentials',{name:'Tides',type:'httpHeaderAuth',data:{name:'X-Key',value:'secret'}},login.headers.getSetCookie()[0].split(';')[0])
      assert.equal(saved.status,200,await saved.text())
    }
  },
  elsa: {
    answers: {DefaultAdminUser__AdminUserName:'harbor'}, secrets: {DefaultAdminUser__AdminPassword:'Harbor-lights-1'},
    check: async ({run}) => {
      const {accessToken} = await json(run,'/elsa/api/identity/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({username:'harbor',password:'Harbor-lights-1'})})
      await json(run,'/elsa/api/workflow-definitions',{headers:{Authorization:'Bearer '+accessToken}})
      assert.equal((await get(run,'/elsa/api/workflow-definitions')).status,401)
    }
  },
  keycloak: {
    answers: {KC_BOOTSTRAP_ADMIN_USERNAME:'harbor'}, secrets: {KC_BOOTSTRAP_ADMIN_PASSWORD:'Harbor-lights-1'},
    check: async ({run}) => {
      const token = await json(run,'/realms/master/protocol/openid-connect/token',{method:'POST',body:new URLSearchParams({client_id:'admin-cli',grant_type:'password',username:'harbor',password:'Harbor-lights-1'})})
      assert.ok(token.access_token)
    }
  }
}

/** Deploys templates that come with Packboat to local Docker, with their real images. PACKBOAT_TEMPLATES picks some of them, such as "redis,n8n". */
export async function proveBuiltInTemplates({owner,org,portalUrl,docker,containers,volumes}) {
  const {request} = owner.context
  const root = portalUrl+'/api/orgs/'+org+'/runtime/applications'
  const headers = {'X-CSRF':owner.csrfToken}
  const read = async (what,response) => {
    assert.ok(response.ok(),what+' '+response.status()+' '+await response.text())
    return response.json()
  }
  const ask = async (address,data) => read(address,await (data ? request.post(address,{headers,data}) : request.get(address)))
  const chosen = process.env.PACKBOAT_TEMPLATES?.split(',') ?? Object.keys(programs)
  for (const name of chosen) {
    assert.ok(programs[name],'Choose from '+Object.keys(programs).join(', '))
    const {answers={},secrets={},check} = programs[name]
    const made = await read(name,await callApi(portalUrl,owner,'/templates/'+name+'/applications',{organization:org,method:'post',data:{answers:{[name]:answers}}}))
    const {id,version} = (await ask(root+'/definitions')).find(row=>row.name === made.title)
    const {definition} = await ask(root+'/definitions/'+id+'/'+version)
    const plan = await ask(root+'/definitions/'+id+'/'+version+'/review',{
      secrets:Object.entries(secrets).map(([key,value])=>({service:name,name:key,value})), storage:definition.services.filter(service=>service.mount).map(service=>({service:service.name,name:service.name+'-files'})),
      resources:definition.resources.map(need=>({requirement:need.name,service:name+'-db',password:randomBytes(16).toString('hex')}))})
    for (const member of plan.application.members.filter(member=>member.create)) {
      containers.push('packboat-'+org.replaceAll('-','')+'-svc-'+member.service+'-'+member.launch.id.replaceAll('-',''))
      const volume = member.launch.source.container.volume
      if (volume) volumes.push({name:'packboat-'+org.replaceAll('-','')+'-data-'+volume.name,org,id:volume.id,template:'registry-image'})
    }
    const started = Date.now()
    const {application} = await ask(root,{ticket:plan.ticket})
    for (;;) {
      const row = (await ask(root)).find(row=>row.receipt.application.id === application.id)
      // Without a path to check, Packboat only knows that the container runs.
      if (row?.status === (definition.services[0].readiness ? 'Ready' : 'Running')) break
      assert.ok(row && !['Failed','Recovery'].includes(row.status),name+' '+row?.receipt.error)
      assert.ok(Date.now()-started < 300_000,name+' is still '+row.status+' '+row.states)
      await delay(1000)
    }
    const {run} = await ask(portalUrl+'/api/orgs/'+org+'/runtime/services/'+name+'/berth')
    await check({run,inside:(_,...command)=>docker('exec',run.containerId,...command)})
    console.log('The template for '+definition.name+' runs, '+Math.round((Date.now()-started)/1000)+' s after the start')
    await ask(root+'/'+application.id+'/remove',{})
    // One operation at a time.
    while ((await ask(root)).some(row=>row.receipt.application.id === application.id)) await delay(500)
  }
}
