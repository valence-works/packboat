import { createServer } from 'node:http'
import { readFileSync } from 'node:fs'
import { createInterface } from 'node:readline'
import { spawn } from 'node:child_process'

const {BROKER_HOST,BROKER_PORT}=process.env
if (!BROKER_HOST || !BROKER_PORT) throw Error('Connect the dispatch board to a broker.')
const html=readFileSync(new URL('./board.html',import.meta.url),'utf8').replaceAll('__TITLE__','Dispatch Board')
const received=[]
function subscribe() {
  const sub=spawn('mosquitto_sub',['-h',BROKER_HOST,'-p',BROKER_PORT,'-V','mqttv5','-q','1','-t','orders/placed/v1'],{stdio:['ignore','pipe','inherit']})
  sub.on('close',()=>setTimeout(subscribe,1500))
  createInterface({input:sub.stdout}).on('line',line=>{
    try {
      const {id,item,time}=JSON.parse(line)
      if (typeof id!=='string' || typeof item!=='string' || !Number.isSafeInteger(time) ||
          id.length>64 || item.length>80 || received.some(r=>r.id===id)) return
      received.unshift({id,item,time})
      if (received.length>30) received.pop()
    } catch { /* Other publishers may use a different payload. */ }
  })
}
subscribe()
createServer((req,res)=>{
  res.setHeader('Cache-Control','no-store')
  if (req.method==='GET' && req.url==='/') return res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'}).end(html)
  if (req.method==='GET' && req.url==='/orders') return res.writeHead(200,{'Content-Type':'application/json'}).end(JSON.stringify(received))
  res.writeHead(404).end()
}).listen(8080,'0.0.0.0')
