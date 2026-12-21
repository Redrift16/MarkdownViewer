import {imageRules} from './images'
import MarkdownIt from 'markdown-it'
import DOMPurify from 'dompurify'
import hljs from 'highlight.js/lib/core'
import java from 'highlight.js/lib/languages/java'
import kotlin from 'highlight.js/lib/languages/kotlin'
import json from 'highlight.js/lib/languages/json'
import http from 'highlight.js/lib/languages/http'
import csharp from 'highlight.js/lib/languages/csharp'
import javascript from 'highlight.js/lib/languages/javascript'
import typescript from 'highlight.js/lib/languages/typescript'
import xml from 'highlight.js/lib/languages/xml'
import css from 'highlight.js/lib/languages/css'
import sql from 'highlight.js/lib/languages/sql'
import python from 'highlight.js/lib/languages/python'
import bash from 'highlight.js/lib/languages/bash'
import powershell from 'highlight.js/lib/languages/powershell'
import { icon, button } from './icons'

for (const [name, language] of Object.entries({ java, kotlin, json, http, csharp, javascript, typescript, xml, css, sql, python, bash, powershell })) {
  hljs.registerLanguage(name, language)
}

export interface DocumentData {
  filename: string
  markdown: string
  target?: string
  chart?: string
}
const languages: Record<string,string> = { java:'Java', kotlin:'Kotlin', json:'JSON', http:'HTTP', text:'Text', mermaid:'Mermaid' }

function codeLines(source: string, lang: string) {
  const code = document.createElement('code')
  const lines = source.split('\n')
  if (lines.at(-1) === '') lines.pop()
  // Each source line stays addressable, including blank lines and wrapped lines.
  const highlight = hljs.getLanguage(lang) && source.length < 100000
  lines.forEach((text, index) => {
    const line = document.createElement('span')
    line.className = 'line'
    line.dataset.row = String(index + 1)
    if (highlight && text.length < 4000) {
      line.innerHTML = DOMPurify.sanitize(hljs.highlight(text, { language: lang, ignoreIllegals: true }).value,
        { ALLOWED_TAGS: ['span'], ALLOWED_ATTR: ['class'] })
    } else line.textContent = text
    code.append(line)
    if (index < lines.length - 1 || source.endsWith('\n')) code.append('\n')
  })
  return code
}

function makeCode(source: string, lang: string) {
  const figure = document.createElement('figure')
  const graph = lang === 'mermaid'
  figure.className = 'codebox' + (graph ? ' diagram' : '')
  figure.dataset.language = lang
  figure.innerHTML = `<figcaption>${icon(graph ? 'graph' : 'code')}<b></b>
    ${graph ? '<select aria-label="Mermaid 표현 방식"><option value="Auto">자동</option><option value="Curved">곡선형</option><option value="Orthogonal">직교형</option></select><button data-action="source" aria-pressed="false">원문</button>' : button('numbers','줄 번호 전환') + button('wrap','줄바꿈 전환')}
    ${button('copy','코드 복사','복사')}${button('expand', graph ? '도식 확대' : '코드 확대')}
    </figcaption><pre tabindex="0"></pre>`
  figure.querySelector('b')!.textContent = Object.hasOwn(languages, lang) ? languages[lang] : lang
  figure.querySelector('pre')!.append(codeLines(source, lang))
  return figure
}

function addZoom(container: HTMLElement, label: string) {
  const control = document.createElement('div')
  control.className = 'zoom'
  control.innerHTML = button('expand', label)
  container.append(control)
}

function imageFrom(svg: string, alt: string, isGraph: boolean, orthogonal = false) {
  // The display surface is an isolated image, never a live SVG document or an object.
  const safe = DOMPurify.sanitize(svg, {
    USE_PROFILES: { svg: true, svgFilters: true },
    FORBID_TAGS: ['foreignObject', 'image', 'use', 'a', 'animate', 'set', 'animateTransform', ...(isGraph ? [] : ['style'])],
    FORBID_ATTR: ['href', 'xlink:href', ...(isGraph ? [] : ['style'])],
    RETURN_DOM_FRAGMENT: true
  })?.querySelector('svg')
  if (safe && !safe.hasAttribute('viewBox') && safe.width.baseVal.value && safe.height.baseVal.value) {
    safe.setAttribute('viewBox', [0, 0, safe.width.baseVal.value, safe.height.baseVal.value].join(' '))
  }
  if (!safe || !safe.viewBox.baseVal.width || !safe.viewBox.baseVal.height) throw Error('SVG 크기 확인 필요')
  if (orthogonal) {
    // ELK 0.2 rounds each bend with a quadratic arc. The control point is the
    // original right-angle corner. Keep node outlines and arrowheads untouched.
    for (const edge of safe.querySelectorAll('path[id]:not(marker path)')) {
      const path = edge.getAttribute('d')
      if (!path || !/^M[-\d., LQ]+$/.test(path)) continue
      edge.setAttribute('d',path.replace(/Q([-\d.]+,[-\d.]+) ([-\d.]+,[-\d.]+)/g,'L$1L$2'))
    }
  }
  const { width, height } = safe.viewBox.baseVal
  safe.setAttribute('width', String(width))
  safe.setAttribute('height', String(height))
  const img = new Image()
  img.alt = alt
  img.width = Math.ceil(width)
  img.height = Math.ceil(height)
  img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(new XMLSerializer().serializeToString(safe))
  return img
}

export function placeImage(span: HTMLElement, mime: string, content: string) {
  const alt = span.dataset.alt ?? span.textContent!
  const img = mime === 'image/svg+xml' ? imageFrom(content, alt, false) : new Image()
  img.alt = alt
  if (mime !== 'image/svg+xml') img.src = 'data:' + mime + ';base64,' + content
  span.replaceChildren(img)
  addZoom(span, '이미지 확대')
  span.parentElement?.classList.add('chart')
  return img
}

export function render(reader: HTMLElement, input: DocumentData, updating=false) {
  const md = new MarkdownIt({ html: false, linkify: false, typographer: false })
  imageRules(md)
  const tokens = md.parse(input.markdown, {})
  const blocks = new Map<number, HTMLElement>()
  const esc = md.utils.escapeHtml
  for (const token of tokens) {
    if (updating && token.type==='fence' && token.map) {
      const rows = token.content.split('\n').length - Number(!token.content || token.content.endsWith('\n'))
      if (token.map[1]-token.map[0] < rows+2) throw Error('저장 중인 코드 블록')
    }
    if (token.map && (token.level === 0 || ['list_item_open','tr_open'].includes(token.type))) {
      token.attrSet('data-line', String(token.map[0] + 1))
    }
  }
  md.renderer.rules.link_open = (tokens, i) => {
    const target = esc(tokens[i].attrGet('href') ?? '')
    return `<a tabindex="0" role="button" data-target="${target}" title="${target}">`
  }
  md.renderer.rules.fence = md.renderer.rules.code_block = (tokens, i) => {
    const t = tokens[i]
    const lang = t.info.trim().split(/\s+/)[0].toLowerCase() || 'text'
    const box = makeCode(t.content, lang)
    box.dataset.line = String(t.map![0] + 1)
    blocks.set(i, box)
    return `<div data-slot="${i}"></div>`
  }
  reader.innerHTML = DOMPurify.sanitize(md.renderer.render(tokens, md.options, {}), {
    USE_PROFILES: { html: true }, FORBID_TAGS: ['form', 'input', 'button', 'style', 'img'],
    FORBID_ATTR: ['href', 'src']
  })
  for (const slot of reader.querySelectorAll<HTMLElement>('[data-slot]')) {
    slot.replaceWith(blocks.get(Number(slot.dataset.slot))!)
  }
  for (const table of reader.querySelectorAll('table')) {
    const frame = document.createElement('figure')
    frame.className = 'tablebox'
    frame.dataset.line = table.dataset.line
    table.removeAttribute('data-line')
    table.replaceWith(frame)
    frame.innerHTML = '<div class="pan" tabindex="0" role="region" aria-label="표"></div>'
    frame.firstElementChild!.append(table)
    addZoom(frame, '표 확대')
  }
  for (const span of reader.querySelectorAll<HTMLElement>('.image')) {
    if (!input.chart) {
      span.dataset.alt = span.textContent!
      continue
    }
    const alt = span.textContent!
    try {
      if (span.dataset.target !== input.target) throw Error()
      placeImage(span, 'image/svg+xml', input.chart)
    } catch {
      span.textContent = alt + ' · 이미지를 표시할 수 없습니다.'
    }
  }
  for (const li of reader.querySelectorAll('li')) {
    const start = li.firstElementChild?.matches('p') ? li.firstElementChild : li
    const text = start.firstChild
    if (text instanceof Text && /^\[[ xX]\]\s/.test(text.data)) {
      const check = document.createElement('input')
      check.type = 'checkbox'
      check.disabled = true
      check.checked = text.data[1] !== ' '
      text.deleteData(0, 3)
      start.prepend(check)
      li.style.listStyle = 'none'
    }
  }
  const headings = [...reader.querySelectorAll<HTMLElement>('h1,h2,h3,h4,h5,h6')]
  for (const heading of headings) {
    heading.id = 'heading-' + (heading.dataset.line ?? headings.indexOf(heading) + '-nested')
    const text = heading.firstChild
    const prefix = text?.textContent?.match(/^[0-9]+(?:\.[0-9]+)*\.\s+/)
    if (text instanceof Text && prefix) {
      const number = document.createElement('span')
      number.className = 'prefix'
      text.splitText(prefix[0].length)
      number.append(text)
      heading.prepend(number)
    }
  }
  return headings
}

function diagramSource(raw: string) {
  // Leave configuration, links, event handlers and markup out of the rendering surface.
  if (raw.length > 50000 || /%%\s*\{|(?:^|;)\s*(click|links?|classDef|callback|href)\b|url\s*\(|javascript:|<\/?[a-z!]/im.test(raw.replace(/<br\s*\/?>/gi, ''))) {
    throw Error('안전하게 표시할 수 없는 도식입니다.')
  }
  const source = raw.replace(/^\s*%%[^\n]*/gm,'').trim()
  if (!/^(?:(?:flowchart|graph)\s+(?:TD|TB|BT|LR|RL)|erDiagram|sequenceDiagram|classDiagram(?:-v2)?|stateDiagram(?:-v2)?|pie|gantt|journey|timeline|gitGraph|mindmap)\b/.test(source)) {
    throw Error('지원하지 않는 도식 형식입니다.')
  }
  return source
}

// Mermaid configuration is global. Serialize initialization and rendering, including retries.
let queue = Promise.resolve()
let registered = false
let counter = 0

// Colors are baked into the SVG, so each theme gets its own palette and a theme change redraws the diagrams.
const palettes:Record<string,Record<string,string|boolean>> = {
  light:{
    primaryColor:'#e9f5f1',primaryBorderColor:'#53a48e',primaryTextColor:'#143c36',
    lineColor:'#637680',secondaryColor:'#f1f4fa',tertiaryColor:'#f8fafa',edgeLabelBackground:'#ffffff'
  },
  ivory:{
    background:'#fffcf4',primaryColor:'#f5ead3',primaryBorderColor:'#a8794a',primaryTextColor:'#3d2f22',
    lineColor:'#7a6a58',secondaryColor:'#f1ebdd',tertiaryColor:'#fbf6ea',edgeLabelBackground:'#fffcf4',
    textColor:'#3d352c',noteBkgColor:'#f6e7c1',noteTextColor:'#3d2f22'
  },
  dark:{
    darkMode:true,background:'#20242b',primaryColor:'#1d3a35',primaryBorderColor:'#5fbfab',primaryTextColor:'#e3f3ef',
    lineColor:'#9aa7b4',secondaryColor:'#2a3140',tertiaryColor:'#262b34',edgeLabelBackground:'#20242b',
    textColor:'#e3e6ec',mainBkg:'#1d3a35',nodeBorder:'#5fbfab',clusterBkg:'#262b34',clusterBorder:'#3b4250',
    titleColor:'#fafbff',actorBkg:'#1d3a35',actorBorder:'#5fbfab',actorTextColor:'#e3f3ef',actorLineColor:'#9aa7b4',
    signalColor:'#c9d1dc',signalTextColor:'#e3e6ec',labelBoxBkgColor:'#262b34',labelTextColor:'#e3e6ec',
    loopTextColor:'#e3e6ec',noteBkgColor:'#3a3524',noteTextColor:'#f1e7c9',noteBorderColor:'#8d7c4a',
    activationBkgColor:'#2a3140',sequenceNumberColor:'#20242b',pie1:'#3e8f80',pie2:'#5b6fb0',pie3:'#a0703f',
    pieTitleTextColor:'#fafbff',pieSectionTextColor:'#f4f7fb',pieLegendTextColor:'#e3e6ec',pieStrokeColor:'#20242b'
  }
}
let diagramTheme = 'light'
export function setDiagramTheme(theme:string) {
  const next = theme in palettes ? theme : 'light'
  const changed = next !== diagramTheme
  diagramTheme = next
  return changed
}

async function draw(source:string, orthogonal:boolean) {
  const {default:mermaid} = await import('mermaid')
  if (orthogonal && !registered) {
    mermaid.registerLayoutLoaders((await import('@mermaid-js/layout-elk')).default)
    registered = true
  }
  mermaid.initialize({
    startOnLoad:false, securityLevel:'strict', theme:'base', suppressErrorRendering:true,
    layout:orthogonal ? 'elk' : 'dagre', htmlLabels:false,
    flowchart:{nodeSpacing:34,rankSpacing:36,padding:12,curve:orthogonal ? 'linear' : 'basis'},
    themeVariables:{fontFamily:'Malgun Gothic, sans-serif',fontSize:'15px',...palettes[diagramTheme]}
  })
  const scratch = document.createElement('div')
  scratch.className = 'scratch'
  document.body.append(scratch)
  try {
    const {svg} = await mermaid.render('diagram'+ ++counter,source,scratch)
    const img = imageFrom(svg,'Mermaid 도식 · '+source.split(/\s/,1)[0],true,orthogonal)
    await img.decode()
    img.dataset.layout = orthogonal ? 'elk' : 'dagre'
    img.dataset.theme = diagramTheme
    return img
  } finally { scratch.remove() }
}

type Change = (change:()=>void)=>void
export function updateDiagram(figure:HTMLElement, mode:string, update:Change) {
  figure.dataset.mode = mode
  const copies = ()=>[figure,...document.querySelectorAll<HTMLElement>(
    '#enlarged .diagram[data-line="'+figure.dataset.line+'"]')]
  for (const box of copies()) box.querySelector('select')!.value=mode
  const valid = ()=>figure.isConnected && figure.dataset.mode===mode
  queue = queue.then(async ()=>{
    if (!valid()) return
    let img:HTMLImageElement|undefined
    try {
      const source = diagramSource(figure.querySelector('code')!.textContent!)
      const supported = /^(?:flowchart|graph|erDiagram|classDiagram|stateDiagram)\b/.test(source)
      if (mode!=='Curved' && supported) {
        try { img = await draw(source,true) } catch { /* Retry with the bundled Dagre renderer. */ }
      }
      if (!img) img = await draw(source,false)
    } catch { /* Keep the original code visible. */ }
    if (!valid()) return
    update(()=>{
      for (const box of copies()) {
        box.querySelector('img,.diagram-error')?.remove()
        box.classList.toggle('rendered',!!img)
        if (img) box.append(box===figure ? img : img.cloneNode())
        else {
          const error = document.createElement('div')
          error.className = 'diagram-error'
          error.textContent = '도식을 표시할 수 없어 원문을 보여 드립니다.'
          box.querySelector('pre')!.before(error)
        }
      }
    })
  }).catch(error=>console.error(error))
  return queue
}

export async function renderDiagrams(reader:HTMLElement,update:Change,mode='Auto') {
  await Promise.all([...reader.querySelectorAll<HTMLElement>('.diagram')].map(box=>updateDiagram(box,mode,update)))
}

// Keep the layout each diagram was switched to on its own.
export async function redrawDiagrams(reader:HTMLElement,update:Change,fallback:string) {
  await Promise.all([...reader.querySelectorAll<HTMLElement>('.diagram')]
    .map(box=>updateDiagram(box,box.dataset.mode ?? fallback,update)))
}
