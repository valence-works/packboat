import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { readdirSync } from 'node:fs'
import { defineConfig, type Plugin } from 'vite'

const backend = process.env.PORTAL_API_URL ?? 'http://localhost:5316'

/** On a Mac or Windows disk './templates' can also open Templates.tsx. Linux sees two names, so without this check only other people notice. */
const distinctNames: Plugin = {
  name: 'distinct-names',
  buildStart() {
    const names = new Map<string, string>()
    for (const file of readdirSync(new URL('src', import.meta.url), { recursive: true, encoding: 'utf8' }).filter(file => /\.tsx?$/.test(file))) {
      const name = file.replace(/\.tsx?$/, '').toLowerCase()
      if (names.has(name)) this.error(`Rename ${names.get(name)} or ${file}. An import can’t tell them apart on every computer.`)
      names.set(name, file)
    }
  },
}

export default defineConfig({
  plugins: [distinctNames, react(), tailwindcss()],
  server: {
    port: Number(process.env.PORT ?? 5315),
    strictPort: true,
    proxy: Object.fromEntries(
      ['/api', '/auth', '/signin-oidc', '/signout-callback-oidc'].map(path => [path, { target: backend, changeOrigin: false }]),
    ),
  },
})
