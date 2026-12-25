import { createServer } from 'node:http'
import { readFileSync } from 'node:fs'
import { MongoClient } from 'mongodb'

const html = readFileSync(new URL('./index.html', import.meta.url))
const { MONGO_HOST, MONGO_USER, MONGO_PASSWORD } = process.env
if (!MONGO_HOST || !MONGO_USER || !MONGO_PASSWORD) throw new Error('Set the database host and credentials.')
const client = new MongoClient('mongodb://' + MONGO_HOST + ':27017', {
  auth: { username: MONGO_USER, password: MONGO_PASSWORD }, authSource: 'admin',
  directConnection: true, serverSelectionTimeoutMS: 3000, connectTimeoutMS: 3000,
})
const notes = client.db(process.env.MONGO_DATABASE || 'harbor_notes').collection('notes')

createServer(async (req, res) => {
  res.setHeader('Cache-Control', 'no-store')
  res.setHeader('X-Content-Type-Options', 'nosniff')
  if (req.method === 'GET' && req.url === '/') {
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }).end(html)
    return
  }
  if (req.url !== '/notes') return res.writeHead(404).end()
  res.setHeader('Content-Type', 'application/json')
  try {
    if (req.method === 'POST') {
      if (req.headers['content-type'] !== 'application/json' || req.headers.origin !== 'http://' + req.headers.host)
        return res.writeHead(403).end()
      let body = ''
      req.setEncoding('utf8')
      for await (const chunk of req) {
        body += chunk
        if (body.length > 4096) return res.writeHead(413).end()
      }
      const text = JSON.parse(body)?.text
      if (typeof text !== 'string' || !text.trim() || text.length > 240) return res.writeHead(400).end()
      await notes.insertOne({ text: text.trim(), created: new Date() })
    } else if (req.method !== 'GET') return res.writeHead(405).end()
    const rows = await notes.find({}, { projection: { text: 1, created: 1, _id: 0 } }).sort({ created: -1 }).limit(30).toArray()
    res.end(JSON.stringify({ host: MONGO_HOST, rows }))
  } catch (error) {
    res.writeHead(error instanceof SyntaxError ? 400 : 503).end('{}')
  }
}).listen(8080, '0.0.0.0')
