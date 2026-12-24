import { createServer } from 'node:http'
import { readFileSync } from 'node:fs'
const site = process.env.WEBSITE
const release = Number(process.env.RELEASE)
const html = readFileSync('index.html','utf8').replaceAll('{release}',String(release))
  .replace('{special}', release === 1 ? 'Almond croissant' : 'Pistachio brioche')
const css = readFileSync('styles.css')
createServer((req,res)=>{
  res.setHeader('Cache-Control','no-store')
  const path = req.url.split('?')[0]
  if (path === '/ready') return res.end('Ready')
  if (path === '/styles.css') {
    res.setHeader('Content-Type','text/css')
    return res.end(css)
  }
  if (path === '/about') {
    res.setHeader('Content-Type','application/json')
    return res.end(JSON.stringify({site,release,host:req.headers.host,scheme:req.headers['x-forwarded-proto'],
      internalHeaders:Boolean(req.headers['x-packboat-resolve'] || req.headers['x-packboat-port']),path:req.url}))
  }
  if (path !== '/') { res.statusCode=404; return res.end('Page not found') }
  res.setHeader('Content-Type','text/html; charset=UTF-8')
  res.end(html)
}).listen(8080,'0.0.0.0')
