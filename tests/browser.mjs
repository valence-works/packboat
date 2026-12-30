import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'

const { chromium } = createRequire(new URL('../src/Web/package.json', import.meta.url))('playwright')

/** Launches Chromium. On Linux it can't see Docker change the network, which would fail its requests. */
export async function launchBrowser(options = {}) {
  const launch = { executablePath: process.env.PORTAL_BROWSER_EXECUTABLE || undefined, ...options }
  if (process.platform !== 'linux') return chromium.launch(launch)
  // Playwright only tells which browser it picked for these options once that browser runs.
  const server = await chromium.launchServer(launch)
  const browser = server.process().spawnfile
  await server.close()
  return chromium.launch({ ...launch, executablePath: fileURLToPath(new URL('browser-without-netlink.py', import.meta.url)),
    env: { ...process.env, PACKBOAT_TEST_BROWSER: browser } })
}

/** Clicks a row or card in its padding, where only the link that covers it can answer. */
export const clickBeside = row => row.click({ position: { x: 7, y: 7 } })

// For failure output only: never let a missing screen hide the original error.
export const screenText = (page, part = 'main') => page.locator(part).innerText({ timeout: 2000 })
  .catch(() => 'No screen to read at ' + page.url())
