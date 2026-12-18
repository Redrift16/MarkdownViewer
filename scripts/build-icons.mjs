// Run manually after editing the two SVG sources. Normal builds use the checked-in icon files.
import { readFile, writeFile } from 'node:fs/promises'
import { chromium } from 'playwright'

const assets = new URL('../src/MarkdownViewer.Desktop/Assets/', import.meta.url)
const iconSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
const targetSizes = [16, 24, 32, 44, 48, 256]
const save = (name, data) => writeFile(new URL(name, assets), data)

function ico(images) {
  // ICONDIR + one ICONDIRENTRY per PNG. A zero width/height byte represents 256 pixels.
  const directory = Buffer.alloc(6 + 16 * iconSizes.length)
  directory.writeUInt16LE(1, 2)
  directory.writeUInt16LE(iconSizes.length, 4)
  let offset = directory.length
  const frames = iconSizes.map((size, index) => {
    const png = images.get(size)
    const entry = 6 + 16 * index
    directory[entry] = directory[entry + 1] = size === 256 ? 0 : size
    directory.writeUInt16LE(1, entry + 4)
    directory.writeUInt16LE(32, entry + 6)
    directory.writeUInt32LE(png.length, entry + 8)
    directory.writeUInt32LE(offset, entry + 12)
    offset += png.length
    return png
  })
  return Buffer.concat([directory, ...frames])
}

async function render(page, kind, sizes) {
  const svg = await readFile(new URL(`../design/icons/layers/16-${kind}.svg`, import.meta.url))
  const images = new Map()
  // Render each viewport separately so the SVG's small-icon rules take effect.
  for (const size of sizes) {
    await page.setContent(`<body style="margin:0"><img width="${size}" height="${size}"
      src="data:image/svg+xml;base64,${svg.toString('base64')}">`)
    await page.evaluate(() => document.images[0].decode())
    images.set(size, await page.screenshot({
      clip: { x: 0, y: 0, width: size, height: size }, omitBackground: true
    }))
  }
  return images
}

const browser = await chromium.launch({ channel: process.argv.includes('--edge') ? 'msedge' : 'chrome' })
try {
  const page = await browser.newPage({ offline: true, deviceScaleFactor: 1 })
  const app = await render(page, 'app', [...iconSizes, 44, 50, 150])
  const file = await render(page, 'file', [...iconSizes, 44])
  await save('MarkdownViewer.ico', ico(app))
  await save('MarkdownDocument.ico', ico(file))
  await save('MarkdownDocument.png', file.get(44))
  await save('StoreLogo.png', app.get(50))
  await save('Square150x150Logo.png', app.get(150))
  await save('Square44x44Logo.png', app.get(44))
  for (const size of targetSizes) {
    for (const suffix of ['', '_altform-unplated', '_altform-lightunplated']) {
      await save(`Square44x44Logo.targetsize-${size}${suffix}.png`, app.get(size))
    }
  }
} finally {
  await browser.close()
}
