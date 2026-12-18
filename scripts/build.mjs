import { build } from 'esbuild'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import { basename } from 'node:path'
import { fileURLToPath } from 'node:url'

process.chdir(fileURLToPath(new URL('../', import.meta.url)))
const digest = (bytes, encoding = 'hex') => createHash('sha256').update(bytes).digest(encoding)
const read = path => readFile(path, 'utf8')
async function comparisonData() {
  const instructions = await read('docs/01-design.md')
  const defaults = instructions.match(/^[A-Za-z]:\\.*\.(?:md|svg)\s*$/gm).map(line => line.trim())
  const [md, svg] = process.argv.length > 2 ? process.argv.slice(2) : defaults
  if (!md || !svg) throw new Error('Markdown과 SVG 경로를 순서대로 지정하세요.')
  const source = await readFile(md)
  const chart = await readFile(svg)
  const markdown = source.toString('utf8')
  const targets = [...markdown.matchAll(/!\[[^\]]*\]\(([^)\r\n]+)\)/g)].map(match => match[1])
  const matches = targets.filter(target => target.split(/[\\/]/).at(-1) === basename(svg))
  if (matches.length !== 1) throw new Error('원문에서 비교할 SVG 링크 한 건을 확인하세요.')
  console.log('Markdown', digest(source), '\nSVG     ', digest(chart))
  return { markdown, filename: basename(md), chart: chart.toString('utf8'), target: matches[0] }
}

const desktop = process.argv[2] === '--desktop'
const entry = desktop ? 'src/MarkdownViewer.Renderer/desktop' : 'design/compare'
const output = desktop ? 'output/renderer/index.html' : 'design/index.html'
const data = desktop ? null : await comparisonData()

const bundle = async entry => (await build({
  entryPoints: [entry], write: false, bundle: true, minify: true,
  format: 'iife', target: 'chrome112', legalComments: 'eof',
  loader: { '.woff2': 'dataurl' }, charset: 'utf8', supported: { 'inline-script': false },
})).outputFiles[0].text

const [js, css, shell, ...licenses] = await Promise.all([
  bundle(entry + '.ts'), bundle(entry + '.css'), read(desktop ? entry + '.html' : 'design/shell.html'),
  read('node_modules/pretendard/dist/LICENSE.txt'),
  read('node_modules/@fontsource-variable/jetbrains-mono/LICENSE'),
  read('node_modules/@fontsource/nanum-myeongjo/LICENSE'),
])
if (/<\/script/i.test(js)) throw new Error('스크립트 번들을 HTML에 삽입할 수 없습니다.')
const parts = {
  css, js, hash: digest(js, 'base64'),
  data: Buffer.from(JSON.stringify(data)).toString('base64'),
  licenses: licenses.join('\n').replaceAll('&','&amp;').replaceAll('<','&lt;'),
}
const page = shell.replace(/\{\{(\w+)\}\}/g, (_, key) => parts[key])
if (desktop) await mkdir('output/renderer', { recursive:true })
await writeFile(output, page)
console.log(output, (Buffer.byteLength(page) / 1024 ** 2).toFixed(2), 'MiB')
