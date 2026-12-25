// Render the shipped components at UI scale without creating resources or simulating an outage.
import assert from 'node:assert/strict'
import { mkdir, readFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const web = fileURLToPath(new URL('../src/Web/', import.meta.url))
const output = fileURLToPath(new URL('../.artifacts/tests/harbor-art/', import.meta.url))
const require = createRequire(join(web, 'package.json'))
const { chromium } = require('playwright')
const { createElement } = require('react')
const { renderToStaticMarkup } = require('react-dom/server')
const { createServer } = await import(require.resolve('vite'))
const vite = await createServer({ root: web, appType: 'custom', server: { middlewareMode: true, hmr: false },
  optimizeDeps: { noDiscovery: true } })
let browser
try {
  const { entityArt, worldArt, materials } = await vite.ssrLoadModule('/src/design/art/art.ts')
  const { EntityIcon } = await vite.ssrLoadModule('/src/design/Primitives.tsx')
  const { BerthArtwork, stateStudies } = await vite.ssrLoadModule('/src/harbor/BerthArtwork.tsx')
  const { HealthSignal } = await vite.ssrLoadModule('/src/design/HealthSignals.tsx')
  for (const kind of ['package', 'baseImage']) {
    assert.equal(entityArt[kind].atSize(16), entityArt[kind].atSize(28))
    assert.notEqual(entityArt[kind].atSize(28), entityArt[kind].atSize(36))
  }
  for (const kind of ['deployment', 'database']) assert.notEqual(entityArt[kind].atSize(28), entityArt[kind].atSize(48))
  const render = (component, props) => renderToStaticMarkup(createElement(component, props))
  const strip = Object.keys(entityArt).map(kind => '<div>' + [16, 22, 28, 48].map(size =>
    render(EntityIcon, { kind, size })).join('') + '<small>' + kind + '</small></div>').join('')
  const scenery = Object.entries({ ...worldArt, ...materials }).map(([name, asset]) =>
    '<div><img src="' + asset.src + '" alt=""><small>' + name + '</small></div>').join('')
  const berths = stateStudies.map(({ observation }) => '<div>' + render(BerthArtwork, observation) +
    '<small>' + observation.phase + '</small></div>').join('')
  const signals = ['smoke', 'fire'].map(kind => '<div style="position:relative">' +
    render(HealthSignal, { kind }) + '</div>').join('')

  await mkdir(output, { recursive: true })
  browser = await chromium.launch({ executablePath: process.env.PORTAL_BROWSER_EXECUTABLE })
  const page = await browser.newPage({ viewport: { width: 1200, height: 900 } })
  const errors = []
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
  const styles = await Promise.all(['design/health-signals.css', 'harbor/berth-art.css']
    .map(file => readFile(join(web, 'src', file), 'utf8')))
  // Vite can return either an inline SVG or a development URL. Resolve the latter locally.
  await page.route('http://art.test/**', route => {
    const path = new URL(route.request().url()).pathname
    return /^\/src\/design\/art\/\w+\/\w+\.svg$/.test(path)
      ? route.fulfill({ path:join(web, path), contentType:'image/svg+xml' }) : route.abort()
  })
  await page.setContent('<base href="http://art.test/"><style>' + styles.join('\n') + `
    body{margin:0;font:15px system-ui;color:#193643;background:#faf6ec}
    section{display:grid;grid-template-columns:repeat(4,1fr);padding:16px;gap:12px}
    section:nth-child(even){color:#def0ed;background:#172b3a}
    section>div{display:flex;align-items:center;gap:10px;justify-content:center}
    .sheet>div{flex-direction:column}.sheet>div>img{width:176px;height:110px;object-fit:contain}
    .rig{grid-template-columns:repeat(3,1fr)}.rig>div{flex-direction:column}
    .marks{display:flex;gap:24px;padding-right:24px}
    </style>` + '<section>' + strip + '<div class="marks">' + signals + '</div></section>' +
    '<section>' + strip + '<div class="marks">' + signals + '</div></section>' +
    '<section class="sheet">' + scenery + '</section><section class="rig">' + berths + '</section>')
  await page.evaluate(async () => {
    for (const image of document.images) {
      await image.decode()
      if ((!image.src.startsWith('data:image/svg+xml') && !image.src.endsWith('.svg')) || !image.naturalWidth || !image.naturalHeight)
        throw new Error('Expected vector artwork at ' + image.parentElement.textContent)
    }
  })
  assert.deepEqual(errors, [])
  assert.equal(await page.locator('[data-phase=empty] .berth-cargo').count(), 0)
  assert.equal(await page.locator('[data-phase=running] .berth-cargo').count(), 1)
  assert.equal(await page.locator('[data-phase=unknown] .berth-cargo').count(), 1)
  assert.equal(await page.locator('[data-phase=unknown] svg path').count(), 0)
  await page.screenshot({path:join(output, 'artwork.png'), fullPage:true})
  console.log('Checked icon sizes, signals, scenery and Berth states. Review ' + join(output, 'artwork.png'))
} finally {
  await browser?.close()
  await vite.close()
}
