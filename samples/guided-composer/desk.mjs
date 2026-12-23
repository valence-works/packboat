import { createServer } from 'node:http'
import { execFile } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { randomUUID } from 'node:crypto'
import { promisify } from 'node:util'
import { MongoClient } from 'mongodb'

const { MONGO_HOST, MONGO_USER, MONGO_PASSWORD, MONGO_DATABASE, BROKER_HOST, BROKER_PORT }=process.env
if (![MONGO_HOST,MONGO_USER,MONGO_PASSWORD,MONGO_DATABASE,BROKER_HOST,BROKER_PORT].every(Boolean)) throw Error('Connect a database and an MQTT broker.')
const client=new MongoClient('mongodb://'+MONGO_HOST+':27017',{
  auth:{username:MONGO_USER,password:MONGO_PASSWORD},authSource:'admin',directConnection:true,serverSelectionTimeoutMS:3000
})
const orders=client.db(MONGO_DATABASE).collection('orders')
const html=readFileSync(new URL('./board.html',import.meta.url),'utf8').replaceAll('__TITLE__','Order Desk')
const publish=promisify(execFile)
const items=['Harbor coffee','Sailcloth tote','Brass compass']

createServer(async (req,res)=>{
  res.setHeader('Cache-Control','no-store')
  if (req.method==='GET' && req.url==='/') return res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'}).end(html)
  if (req.url!=='/orders') return res.writeHead(404).end()
  res.setHeader('Content-Type','application/json')
  try {
    if (req.method==='GET') return res.end(JSON.stringify(await orders.find({},{projection:{_id:0}}).sort({time:-1}).limit(30).toArray()))
    if (req.method!=='POST' || req.headers.origin!=='http://'+req.headers.host || req.headers['content-type']!=='application/json')
      return res.writeHead(403).end()
    let body=''
    for await (const chunk of req) {
      body+=chunk
      if (body.length>512) return res.writeHead(413).end()
    }
    const {item}=JSON.parse(body)
    if (!items.includes(item)) return res.writeHead(400).end()
    const order={id:randomUUID(),item,time:Date.now()}
    await orders.insertOne({...order,sent:false})
    try {
      await publish('mosquitto_pub',['-h',BROKER_HOST,'-p',BROKER_PORT,'-V','mqttv5','-q','1','-r',
        '-t','orders/placed/v1','-m',JSON.stringify(order)],{timeout:5000})
    } catch {return res.writeHead(502).end(JSON.stringify({message:'Saved locally. The broker did not confirm delivery.'}))}
    await orders.updateOne({id:order.id},{$set:{sent:true}})
    res.writeHead(201).end(JSON.stringify(order))
  } catch (e) {res.writeHead(e instanceof SyntaxError?400:503).end('{}')}
}).listen(8080,'0.0.0.0')

// A second, independent offer on the internal network.
createServer(async (req,res)=>{
  if (req.url!=='/metrics' || req.method!=='GET') return res.writeHead(404).end()
  try {
    const count=await orders.countDocuments()
    res.writeHead(200,{'Content-Type':'text/plain'}).end('orders_total '+count+'\n')
  } catch {res.writeHead(503).end()}
}).listen(9090,'0.0.0.0')
