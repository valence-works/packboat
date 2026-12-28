import { once } from 'node:events'
import { createServer } from 'node:net'

const given = new Set()

/** A port for a program that starts later. The system, and so Docker, only hands out ports from 32768 by itself, so a container can't take this one in the meantime. */
export async function freePort() {
  for (;;) {
    const port = 20_000 + Math.floor(Math.random() * 12_000)
    if (given.has(port)) continue
    given.add(port)
    const socket = createServer().listen(port, '127.0.0.1')
    try { await once(socket, 'listening') } catch (error) {
      if (error.code === 'EADDRINUSE') continue
      throw error
    }
    await new Promise(done => socket.close(done))
    return port
  }
}
