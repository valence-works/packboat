import { setTimeout as delay } from 'node:timers/promises'

// Chromium cancels a page load when a network interface appears or disappears,
// which happens whenever Docker starts or removes a container on the test machine.
export function retryNetworkChanges(context) {
  context.on('page', page => {
    for (const name of ['goto', 'reload']) {
      const load = page[name].bind(page)
      page[name] = async (...args) => {
        for (let attempt = 1; ; attempt++) {
          try { return await load(...args) }
          catch (reason) {
            if (attempt === 3 || !/ERR_NETWORK_CHANGED/.test(reason.message)) throw reason
            console.log('The network changed during a page load, attempt ' + attempt + '. Loading again.')
            await delay(500)
          }
        }
      }
    }
  })
  return context
}

// For failure output only: never let a missing screen hide the original error.
export const screenText = (page, part = 'main') => page.locator(part).innerText({ timeout: 2000 })
  .catch(() => 'No screen to read at ' + page.url())
