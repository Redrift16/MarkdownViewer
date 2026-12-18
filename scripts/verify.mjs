import assert from 'node:assert/strict'
import { readFile, mkdir, writeFile } from 'node:fs/promises'
import { pathToFileURL, fileURLToPath } from 'node:url'
import { createHash } from 'node:crypto'
import MarkdownIt from 'markdown-it'
import { chromium } from 'playwright'

process.chdir(fileURLToPath(new URL('../', import.meta.url)))
const edge = process.argv.includes('--edge')
const out = edge ? 'output/playwright/edge' : 'output/playwright'
await mkdir(out, { recursive:true })
const hash = input => createHash('sha256').update(input).digest('hex')
const paths = (await readFile('docs/01-design.md','utf8')).match(/^[A-Za-z]:\\.*\.(?:md|svg)\s*$/gm).map(p => p.trim())
const [source, chart] = await Promise.all(paths.map(p => readFile(p)))
const text = source.toString('utf8')
const html = await readFile('design/index.html', 'utf8')
const payload = /<template id="document">([^<]+)<\/template>/
const data = JSON.parse(Buffer.from(html.match(payload)[1],'base64').toString())
assert.equal(hash(data.markdown), hash(source))
assert.equal(hash(data.chart), hash(chart))
const md = new MarkdownIt()
const reference = md.render(text)
const tokens = md.parse(text, {})
const code = tokens.filter(t => t.type === 'fence').map(t => [t.info,t.content])
const counts = {}
for (const [lang] of code) counts[lang] = (counts[lang] || 0) + 1
const results = { markdown:hash(source), svg:hash(chart), code:counts, sizes:[], positions:[], issues:[] }
results.channel = edge ? 'msedge' : 'chrome'
const browser = await chromium.launch({ channel:results.channel })
results.browser = browser.version()
const page = await browser.newPage({ offline:true, viewport:{width:1440,height:900}, reducedMotion:'reduce' })
page.setDefaultTimeout(5000)
page.on('console', m => { if (['error','warning'].includes(m.type())) results.issues.push(m.text().slice(0,200)) })
page.on('pageerror', err => results.issues.push(err.message.slice(0,200)))
page.on('request', r => { if (!/^(file|data):/.test(r.url())) results.issues.push('external request') })
await page.addInitScript(() => {
  // Capture the bytes at the clipboard boundary without replacing the user's clipboard.
  Object.defineProperty(navigator.clipboard,'writeText',{ value:async value => { window.copied = value } })
})
const wait = () => page.evaluate(async () => {
  await document.fonts.ready
  await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r())))
})
const shot = name => page.screenshot({path:`${out}/${name}.png`,animations:'disabled'})
const choose = async id => {
  await page.locator(`#styles [data-id=${id}]`).click()
  await wait()
  assert.equal(await page.getAttribute('html','data-style'),id)
}
const line = n => `#reader > [data-line="${n}"]`
const top = selector => page.locator(selector).evaluate(el => el.getBoundingClientRect().top)
const move = async (selector,offset=16) => {
  await page.locator(selector).evaluate((el,offset) => {
    scrollBy(0, el.getBoundingClientRect().top - document.querySelector('#tools').offsetHeight - offset)
  },offset)
  await wait()
}
const jumpToTop = async () => { await page.evaluate(() => scrollTo(0,0)); await wait() }
const load = async path => {
  await page.goto(pathToFileURL(path).href)
  await page.waitForSelector('html[data-ready=true]')
  await wait()
}
async function overview(width, scene) {
  const capture = await browser.newPage({ offline:true })
  const w = width / 2
  const h = width === 1024 ? 384 : 450
  const columns = width === 1440 ? 2 : 3
  const frames = []
  for (const id of 'ABCDEF') {
    const png = await readFile(out+'/'+width+'-'+id+'-'+scene+'.png')
    frames.push('<img width="'+w+'" height="'+h+'" src="data:image/png;base64,'+png.toString('base64')+'">')
  }
  await capture.setViewportSize({width:columns*w+16*(columns+1),height:6/columns*h+16*(6/columns+1)})
  await capture.setContent('<style>body{margin:16px;display:grid;gap:16px;background:#dde2e6;grid-template-columns:repeat('+columns+',1fr)}</style>'+frames.join(''))
  await capture.screenshot({path:out+'/'+width+'-'+scene+'.png'})
  await capture.close()
}
try {
  await load('design/index.html')
  const baseline = await page.evaluate(reference => {
    const template = document.createElement('template')
    template.innerHTML = reference
    const expected = template.content
    const reader = document.querySelector('#reader')
    const normalize = doc => ({
      headings: [...doc.querySelectorAll('h1,h2,h3')].map(el=>[el.tagName,el.textContent]),
      tables: [...doc.querySelectorAll('table')].map(tbl=>[...tbl.rows].map(row=>[...row.cells].map(cell=>cell.textContent))),
      links: [...doc.querySelectorAll('a')].map(el => [el.textContent,el.dataset.target || el.getAttribute('href')]),
      prose: [...doc.querySelectorAll('p,li')].filter(el=>!el.querySelector('img,.image')).map(el=>el.textContent),
      order: [...doc.children].map(el=>el.matches('figure.tablebox') ? 'TABLE' : el.matches('figure.codebox') ? 'PRE' : el.tagName)
    })
    return {
      reference:normalize(expected), actual:normalize(reader),
      code:[...reader.querySelectorAll('.codebox')].map(el=>[el.dataset.language,el.querySelector('code').textContent]),
      images:[...reader.querySelectorAll('img')].map(img=>img.naturalWidth),
      target:reader.querySelector('.image').dataset.target,
      fonts:[...document.fonts].map(face=>face.status),
    }
  },reference)
  assert.deepEqual(baseline.actual,baseline.reference)
  assert.deepEqual(baseline.code,code)
  assert.equal(baseline.target,data.target)
  assert.equal(baseline.images.length,4)
  assert.ok(baseline.images.every(width=>width > 0))
  assert.ok(baseline.fonts.every(status=>status === 'loaded'))
  const tableRows = baseline.actual.tables.flat()
  Object.assign(results, { headings:baseline.actual.headings.length, tables:baseline.actual.tables.length,
    rows:tableRows.length, cells:tableRows.flat().length, links:baseline.actual.links.length,
    prose:baseline.actual.prose.length, blocks:baseline.actual.order.length })
  console.log('Content matched',JSON.stringify(results))
  const positions = [
    [554,line(554)], [633,line(633)+' .line[data-row="7"]'],[705,line(705)],
    [951,line(951)], [1216,line(1216)+' tbody tr:nth-child(4)'], [1495,line(1495)]
  ]
  for (const [width,height] of [[1440,900],[1024,768],[720,900]]) {
    await page.setViewportSize({width,height})
    await jumpToTop()
    for (const id of 'ABCDEF') {
      await choose(id)
      const metrics = await page.evaluate(() => {
        const $ = sel=>document.querySelector(sel)
        const rect = sel=>$(sel).getBoundingClientRect()
        const bounded = el => {
          const box = el.getBoundingClientRect()
          return box.left >= -1 && box.right <= document.documentElement.clientWidth + 1 && box.height > 0
        }
        return {
          overflow:Math.max(0,document.documentElement.scrollWidth - document.documentElement.clientWidth),
          header:rect('.identity').right <= rect('#styles').left + 1 && rect('#styles').right <= rect('.actions').left + 1,
          title:bounded($('#reader h1')),
          dock:!$('#toc').hidden,
          blocks:[...document.querySelectorAll('#reader > *')].filter(el=>!bounded(el)).map(el=>el.dataset.line),
          code:[...document.querySelectorAll('#reader [data-language=java] pre')].filter(bounded).length,
          tables:[...document.querySelectorAll('#reader table')].filter(t=>bounded(t.parentElement)).length,
          images:[...document.querySelectorAll('#reader img')].filter(bounded).length,
          headingWidth:Math.round(rect('#reader h1').width),
          tableWidth:Math.round(rect('.tablebox').width),
          bodyLines:Math.round(rect('#reader p').height / parseFloat(getComputedStyle($('#reader p')).lineHeight)),
          current:$('#contents [aria-current]').textContent
        }
      })
      results.sizes.push({width,height,id,...metrics})
      if (metrics.overflow || !metrics.header || !metrics.title || metrics.blocks.length || metrics.code!==counts.java ||
        metrics.tables!==25 || metrics.images!==4 || metrics.dock!==(width>=1120 && 'BDF'.includes(id))) {
        results.issues.push({width,id,...metrics})
      }
      await shot(`${width}-${id}-start`)
      await move(line(615))
      await shot(`${width}-${id}-code`)
      if (width===1440 && id==='A') {
        for (const n of [194,290,1304]) {
          await move(line(n))
          await shot('flowchart-'+n)
        }
        await move(line(705))
        await shot('graph')
      }
      await move(line(1495))
      assert.equal(await page.locator('#reader > :last-child').textContent(), text.trimEnd().split(/\r?\n/).at(-1))
      assert.ok(await top(line(1495)) < height)
      assert.equal(await page.locator('#contents [aria-current]').textContent(), '관련 자료')
      await jumpToTop()
    }
    await overview(width,'start')
    await overview(width,'code')
    await choose('A')
    for (const [number,selector] of positions) {
      await move(selector, number===633 || number===1216 ? -6 : 10)
      const y = await top(selector)
      const offsets = []
      for (const id of 'FBA') {
        await choose(id)
        offsets.push(Math.round((await top(selector)-y)*100)/100)
      }
      results.positions.push({width,number,offsets})
      if (offsets.some(x=>Math.abs(x)>2)) results.issues.push({width,number,offsets})
    }
    console.log('Finished',width,JSON.stringify(results.positions.slice(-6)))
  }

  await page.setViewportSize({width:1440,height:900})
  await jumpToTop()
  await page.click('#tocToggle')
  await page.locator('#contents button').filter({hasText:'5.2. Bucket4j'}).click()
  assert.ok(Math.abs((await top(line(615))) - 100) < 2)
  await page.click('#settingsToggle')
  const settingY = await top(line(615))
  await page.selectOption('#font','serif')
  for (const key of ['size','code','leading','gap','width']) {
    await page.locator('#'+key).press('ArrowRight')
  }
  const values = () => page.locator('#ranges output').allTextContents()
  assert.deepEqual(await values(),['18px','16px','1.85','19px','810px'])
  await page.check('#lock')
  await choose('D')
  assert.ok(Math.abs(await top(line(615))-settingY)<3,'Heading after changing font, width and style')
  assert.deepEqual(await values(),['18px','16px','1.85','19px','810px'])
  assert.equal(await page.inputValue('#font'),'serif')
  await choose('A')
  await page.click('[data-mode=dark]')
  await wait()
  await shot('settings-dark')
  assert.equal(await page.getAttribute('html','data-theme'),'dark')
  await page.click('[data-mode=ivory]')
  await page.click('[data-mode=light]')
  await page.uncheck('#lock')
  await page.click('#reset')
  assert.deepEqual(await values(),['17px','15px','1.8','18px','800px'])
  assert.equal(await page.inputValue('#font'),'sans')
  await page.click('#settingsClose')
  await move(line(615))
  await page.click('#focus')
  assert.ok(await page.isHidden('#tools'))
  await page.keyboard.press('Escape')
  assert.ok(await page.isVisible('#tools'))
  await page.click('#down')
  await wait()
  assert.equal(await page.textContent('#contents [aria-current]'),'5.3. 실제 토큰 소비 처리')
  await page.click('#up')
  await wait()
  assert.equal(await page.textContent('#contents [aria-current]'),'5.2. Bucket4j 설정 코드')
  await choose('F')
  const sample = line(619)
  await page.click(sample+' [data-action=copy]')
  assert.equal(await page.evaluate(()=>window.copied), code[tokens.filter(t=>t.type==='fence').findIndex(t=>t.map[0]===618)][1])
  await page.click(sample+' [data-action=numbers]')
  assert.equal(await page.getAttribute(sample+' [data-action=numbers]','aria-pressed'),'false')
  await page.click(sample+' [data-action=wrap]')
  assert.equal(await page.getAttribute(sample+' [data-action=wrap]','aria-pressed'),'true')
  for (const n of [619,1216,705,290]) {
    await move(line(n))
    const prev = await top(line(n))
    await page.locator(line(n)+' [data-action=expand]').click()
    await page.click('#detail [data-step="1"]')
    assert.equal(await page.textContent('#detail [data-step="0"]'),'150%')
    if (n===705) await shot('expanded')
    await page.click('#closeDetail')
    await wait()
    assert.ok(Math.abs(await top(line(n))-prev)<2,'Return '+n)
  }
  await page.click(line(290)+' [data-action=source]')
  assert.ok(await page.isVisible(line(290)+' pre'))
  await page.click(line(290)+' [data-action=source]')
  assert.ok(await page.isVisible(line(290)+' img'))
  await page.setViewportSize({width:720,height:900})
  await choose('B')
  await page.click('#tocToggle')
  assert.ok(await page.isVisible('#toc'))
  await page.locator('#contents button').filter({hasText:'10.1. 요청 처리 결과'}).click()
  assert.ok(await page.isHidden('#toc'))
  const wrappedTable = page.locator(line(1216)+' .pan')
  assert.ok(await wrappedTable.evaluate(el=>el.scrollWidth<=el.clientWidth))
  await page.click('#settingsToggle')
  await page.locator('#notice').waitFor({state:'hidden'})
  await shot('settings-narrow')
  assert.ok(await page.evaluate(()=>document.querySelector('#reader').getBoundingClientRect().right <
    document.querySelector('#settings').getBoundingClientRect().left))
  await page.keyboard.press('Escape')
  assert.ok(await wrappedTable.evaluate(el=>[...el.querySelectorAll('th,td')].every(cell=>
    getComputedStyle(cell).whiteSpace==='normal' && cell.scrollWidth<=cell.clientWidth+1)))
  await move(line(123))
  await page.locator(line(123)+' [data-action=numbers]').click()
  const longCode = page.locator(line(123)+' pre')
  assert.ok(await longCode.evaluate(el=>el.scrollWidth > el.clientWidth))
  await page.locator(line(123)+' [data-action=wrap]').click()
  assert.ok(await longCode.evaluate(el=>el.scrollWidth <= el.clientWidth))
  await page.click('#focus')
  await page.click('#restore')
  for (const width of [360,560,736,901,1120,1280]) {
    await page.setViewportSize({width,height:800})
    for (const id of 'ABCDEF') {
      await choose(id)
      const widthError = await page.evaluate(()=>document.documentElement.scrollWidth - document.documentElement.clientWidth)
      if (widthError > 0) results.issues.push({width,id,widthError})
    }
  }

  const synthetic = {
    filename:'test.md',target:'local.svg',
    markdown:'# 제목\n\n<script>window.bad=1</script>\n\n[x](javascript:alert(1))\n\n![test](local.svg)\n\n![ext](https://invalid.example)\n\n```mermaid\nflowchart TD\n A --> [\n```\n\n## 제목\n\n마지막 문단',
    chart:'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20"><script>window.bad=1</script><rect width="10" height="10" onload="window.bad=2"/></svg>'
  }
  const fixture = html.replace(payload, '<template id="document">'+Buffer.from(JSON.stringify(synthetic)).toString('base64')+'</template>')
  await writeFile(out+'/fixture.html',fixture)
  await load(out+'/fixture.html')
  assert.equal(await page.locator('.diagram-error').count(),1)
  assert.equal(await page.textContent('#reader > :last-child'),'마지막 문단')
  assert.ok(await page.evaluate(()=>!window.bad && !document.querySelector('#reader script,#reader a[href]') &&
    !/onload|script/i.test(decodeURIComponent(document.images[0].src))))
  assert.equal(hash(await readFile(paths[0])),results.markdown)
  assert.equal(hash(await readFile(paths[1])),results.svg)
  assert.deepEqual(results.issues,[])
  results.passed = true
  console.log('All checks passed')
} finally {
  await writeFile(out+'/results.json',JSON.stringify(results,null,2))
  await browser.close()
}
