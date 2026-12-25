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

/** The text on the page for a failure report. Empty if it can't be read, so that the failure itself is kept. */
export const screenText = (page, selector = 'main') => page.locator(selector).innerText({ timeout: 1500 }).catch(() => '')
