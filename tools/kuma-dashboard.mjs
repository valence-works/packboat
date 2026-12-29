import { execFileSync, spawn } from 'node:child_process'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import http from 'node:http'
import net from 'node:net'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { pipeline } from 'node:stream'
import { pathToFileURL } from 'node:url'

const manifest = JSON.parse(await readFile(new URL('../src/Persistence/Templates/monitoring/uptime-kuma-v1.json',import.meta.url)))

function listen(server, options) {
  return new Promise((resolve,reject) => server.once('error',reject).listen(options,resolve))
}

export async function openKumaDashboard(container) {
  if (!/^[a-f0-9]{64}$/.test(container)) throw Error('Use the full Kuma container ID from the action receipt.')
  const [id, image, mode, action, running] = execFileSync('docker',['inspect','--type','container','--format',
    '{{.Id}} {{.Config.Image}} {{.HostConfig.NetworkMode}} {{index .Config.Labels "io.packboat.action"}} {{.State.Running}}',container],
    {encoding:'utf8'}).trim().split(' ')
  if (id !== container || mode !== 'none' || action !== 'monitor' || running !== 'true' ||
      !Object.values(manifest.images).some(digest => image === manifest.artifact + '@' + digest))
    throw Error('The receipt must identify a running Packboat Kuma container on this Docker host.')

  // Keep the unparsed transport inside a private directory. The loopback HTTP listener validates
  // every request and WebSocket upgrade, including requests on reused browser connections.
  const directory = await mkdtemp(join(tmpdir(),'pb-kuma-'))
  const socketPath = join(directory,'kuma.sock')
  const sockets = new Set()
  const backhaul = net.createServer(socket => {
    // It must not exit by itself: what still waits in its output would be lost, and a page would stay empty.
    const child = spawn('docker',['exec','-i',container,'node','-e',
      "const s=require('node:net').connect(3001,'127.0.0.1');process.stdin.pipe(s);s.pipe(process.stdout);s.on('error',()=>process.exitCode=1);s.on('close',()=>process.stdin.destroy())"],
      {stdio:['pipe','pipe','ignore']})
    child.stdin.on('error', () => socket.destroy())
    child.on('error', () => socket.destroy())
    socket.once('close', () => { child.stdout.destroy(); child.kill() })
    socket.pipe(child.stdin)
    child.stdout.pipe(socket)
  })
  let address
  // Kuma closes a connection that is quiet for five seconds. A request on it at that moment gets no answer, so let go of it earlier.
  const agent = new http.Agent({keepAlive:true,maxSockets:8,maxFreeSockets:4,timeout:3000})
  const allowed = request => {
    const { host = [], origin = [] } = request.headersDistinct
    return host.length === 1 && host[0] === address && origin.length <= 1 &&
      (origin.length === 0 || origin[0] === 'http://' + address)
  }
  const server = http.createServer((request,response) => {
    if (!allowed(request)) {
      response.writeHead(403,{Connection:'close'}).end()
      return
    }
    const headers = {...request.headers}
    delete headers.connection
    delete headers['keep-alive']
    const upstream = http.request({agent,socketPath,path:request.url,method:request.method,headers}, reply => {
      const headers = {...reply.headers}
      delete headers.connection
      delete headers['keep-alive']
      response.writeHead(reply.statusCode,headers)
      // An answer that stops halfway has to fail in the browser too, instead of loading forever.
      pipeline(reply,response,() => {})
    })
    upstream.setTimeout(45000, () => upstream.destroy(new Error('Kuma dashboard response timed out.')))
    upstream.on('error', () => {
      if (response.headersSent) response.destroy()
      else response.writeHead(502).end()
    })
    response.on('close', () => { if (!response.writableFinished) upstream.destroy() })
    request.pipe(upstream)
  })
  server.on('upgrade',(request,socket,head) => {
    if (!allowed(request) || request.headers.upgrade?.toLowerCase() !== 'websocket') {
      socket.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n')
      return
    }
    const upstream = net.createConnection(socketPath)
    upstream.on('error', () => socket.destroy())
    upstream.on('close', () => socket.destroy())
    socket.on('close', () => upstream.destroy())
    let headers = request.method + ' ' + request.url + ' HTTP/1.1\r\n'
    for (let i=0; i<request.rawHeaders.length; i+=2) headers += request.rawHeaders[i] + ': ' + request.rawHeaders[i+1] + '\r\n'
    upstream.write(headers + '\r\n')
    upstream.write(head)
    socket.pipe(upstream).pipe(socket)
  })
  for (const listener of [server,backhaul]) listener.on('connection',socket => {
    sockets.add(socket)
    socket.on('error', () => socket.destroy())
    socket.once('close', () => sockets.delete(socket))
  })
  async function close() {
    agent.destroy()
    for (const socket of sockets) socket.destroy()
    await Promise.all([server,backhaul].filter(listener => listener.listening)
      .map(listener => new Promise(resolve => listener.close(resolve))))
    await rm(directory,{force:true,recursive:true})
  }
  try {
    await listen(backhaul,{path:socketPath})
    await listen(server,{host:'127.0.0.1',port:0})
    address = '127.0.0.1:' + server.address().port
    return {url:'http://' + address,close}
  } catch (error) {
    await close()
    throw error
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const dashboard = await openKumaDashboard(process.argv[2] ?? '')
    console.log(dashboard.url)
    process.once('SIGINT', () => void dashboard.close())
    process.once('SIGTERM', () => void dashboard.close())
  } catch (error) {
    console.error(error.message)
    process.exitCode = 1
  }
}
