import {render, renderDiagrams, placeImage, type DocumentData} from './render'
import {ReadingPosition, type ReadingMark} from './position'
import {DocumentSearch} from './search'
import {configureDetail, copyText} from './interactions'
import {icon, type Icon} from './icons'

type State = {
  style: string; theme: string; focus: boolean; showToc: boolean; tocOnRight: boolean
  profile: { font:string; mono:string; size:number; code:number; leading:number; gap:number; width:number; fullWidth:boolean; wrap:boolean; numbers:boolean }
}
type Command =
  | {kind:'open'; id:string; document:DocumentData; state:State; mark?:ReadingMark; fragment?:string; reload?:boolean; automatic?:boolean}
  | {kind:'restore'; id:string; mark:ReadingMark}
  | {kind:'state'; id:string; state:State}
  | {kind:'image'; id:string; index:number; image?:{mime:string;content:string}}
  | {kind:'search'; id:string; query:string; step:number; preservePosition?:boolean}
  | {kind:'toc'; id:string}
declare const chrome: { webview: {
  postMessage: (payload:object)=>void
  postMessageWithAdditionalObjects: (payload:object, files:FileList)=>void
  addEventListener: (name:'message', fn:(event:MessageEvent<Command>)=>void)=>void
} }
const $ = <T extends HTMLElement=HTMLElement>(selector:string)=>document.querySelector<T>(selector)!
const root = document.documentElement
let reader = $('#reader')
const contents = $('#contents')
const toc = $('#toc')
const wide = matchMedia('(min-width: 1120px)')
const dialog = $<HTMLDialogElement>('#detail')
const enlarge = configureDetail(dialog)
for (const node of document.querySelectorAll<HTMLElement>('[data-icon]')) node.outerHTML = icon(node.dataset.icon as Icon)
let headings:HTMLElement[] = []
let images:HTMLElement[] = []
let search = new DocumentSearch(reader)
let position = new ReadingPosition(reader, ()=>0)
let lastMark:ReadingMark = {edge:'start'}
let viewportWidth = innerWidth
let wasWide = wide.matches
let current = -1
let state:State
let id = ''
let floating = false
let toastTimer = 0
const send = (kind:string, payload:object={})=>chrome.webview.postMessage({kind,id,...payload})
const anchors = new Map<string,HTMLElement>()
function notice(message:string) {
  const el = $('#notice')
  ;(dialog.open ? dialog : document.body).append(el)
  el.hidden = false
  el.textContent = message
  clearTimeout(toastTimer)
  toastTimer = window.setTimeout(()=>el.hidden=true,2000)
}

function track() {
  if (!id) return
  const max = root.scrollHeight - innerHeight
  const end = max>0 && scrollY >= max-1
  $('#progress').style.transform = `scaleX(${max>0 ? scrollY/max : 0})`
  $<HTMLButtonElement>('#up').disabled = scrollY<=1
  $<HTMLButtonElement>('#down').disabled = end
  if (!headings.length) return
  let lo=0, hi=headings.length
  while (lo<hi) {
    const mid=(lo+hi)>>1
    if (headings[mid].getBoundingClientRect().top <= 44) lo = mid+1
    else hi = mid
  }
  const next = end ? headings.length-1 : Math.max(0,lo-1)
  if (next === current) return
  current = next
  let chapter = next
  while (chapter>0 && headings[chapter].tagName!=='H1') chapter--
  $('#section').textContent = headings[next].textContent
  contents.querySelector('[aria-current]')?.removeAttribute('aria-current')
  contents.querySelector('.parent')?.classList.remove('parent')
  contents.children[chapter].classList.add('parent')
  const button = contents.children[next] as HTMLButtonElement
  button.setAttribute('aria-current','location')
  if (!toc.hidden) {
    const delta = button.getBoundingClientRect().top - contents.getBoundingClientRect().top
    if (delta < 0 || delta + button.offsetHeight > contents.clientHeight) contents.scrollTop += delta - contents.clientHeight*.35
  }
}

function apply() {
  const p = state.profile
  root.dataset.style = state.style
  root.dataset.theme = state.theme
  root.dataset.font = p.font
  root.dataset.tocSide = state.tocOnRight ? 'right' : 'left'
  root.style.setProperty('--mono', `"${p.mono}", JetBrains, Consolas, "Malgun Gothic", monospace`)
  for (const key of ['size','code','gap'] as const) root.style.setProperty('--'+key,p[key]+'px')
  root.style.setProperty('--width', p.fullWidth ? '100%' : p.width+'px')
  root.style.setProperty('--leading',String(p.leading))
  for (const key of ['numbers','wrap'] as const) {
    root.classList.toggle(key,p[key])
    for (const btn of document.querySelectorAll(`[data-action="${key}"]`)) btn.setAttribute('aria-pressed', String(p[key]))
  }
  const docked = wide.matches && state.showToc && !state.focus && headings.length > 0
  root.classList.toggle('focus',state.focus)
  root.classList.toggle('docked',docked)
  root.classList.toggle('outline-open',floating && !state.focus)
  toc.hidden = state.focus || !(docked || floating)
  send('tocVisibility',{visible:!toc.hidden})
  $('#jump').hidden = !headings.length
  current = -1
}
function change(update:()=>void) {
  position.change(update)
  track()
}
function toggleContents() {
  if (wide.matches) send('toggle',{option:'toc'})
  else change(()=>{ floating = !floating; apply() })
}
function go(index:number, remember=true) {
  const mark = position.bookmark()
  const before = scrollY
  if (floating) {floating = false; apply()}
  if (index<0) scrollTo(0,0)
  else if (index>=headings.length) scrollTo(0,root.scrollHeight)
  else headings[index].scrollIntoView({block:'start'})
  lastMark = position.bookmark()
  track()
  if (remember && before!==scrollY) send('visit',{mark})
}
function outline() {
  contents.replaceChildren()
  anchors.clear()
  $('#section').textContent = ''
  headings.forEach((heading,index)=>{
    const title = heading.textContent!
    const btn = document.createElement('button')
    btn.textContent = btn.title = title
    btn.className = 'level'+Math.min(3,Number(heading.tagName[1]))
    btn.onclick = ()=>go(index)
    contents.append(btn)
    const base = title.toLowerCase().replace(/[^\p{L}\p{N}\s_-]/gu,'').trim().replace(/\s/g,'-')
    let slug = base
    for (let n=1; anchors.has(slug); n++) slug=base+'-'+n
    anchors.set(slug,heading)
    anchors.set(heading.id,heading)
  })
}

async function open(cmd:Extract<Command,{kind:'open'}>) {
  const next = reader.cloneNode(false) as HTMLElement
  const titles = render(next, cmd.document, cmd.automatic)
  const previous = id ? position.bookmark() : undefined
  if (dialog.open) dialog.close()
  reader.replaceWith(next)
  reader = next
  headings = titles
  position = new ReadingPosition(reader,()=>0)
  search = new DocumentSearch(reader)
  CSS.highlights.clear()
  id = cmd.id
  state = cmd.state
  viewportWidth = innerWidth
  wasWide = wide.matches
  floating = false
  $('.filename').textContent = cmd.document.filename
  images = [...reader.querySelectorAll<HTMLElement>('.image')]
  outline()
  apply()
  scrollTo(0,0)
  const saved = cmd.reload ? previous : cmd.mark
  if (cmd.fragment) {
    const heading = anchors.get(cmd.fragment.toLowerCase())
    if (heading) go(headings.indexOf(heading),false)
    else notice('이동할 제목을 찾을 수 없습니다.')
  } else if (saved) position.restore(saved)
  if (cmd.automatic) notice('문서 변경 사항을 반영했습니다.')
  track()
  lastMark = position.bookmark()
  send('displayed',{headings:headings.length,previous,mark:lastMark})
  images.forEach((span,index)=>send('asset',{index,target:span.dataset.target}))
  const y = scrollY
  await document.fonts.ready
  if (cmd.id !== id) return
  if (Math.abs(y-scrollY)<2) {
    if (cmd.fragment) anchors.get(cmd.fragment.toLowerCase())?.scrollIntoView({block:'start'})
    else if (saved) position.restore(saved)
  }
  await renderDiagrams(reader, mutate=>{if (cmd.id===id) change(mutate)})
  if (cmd.id===id) send('complete',{headings:titles.length, diagrams:reader.querySelectorAll('.rendered').length})
}

function imageResult(cmd:Extract<Command,{kind:'image'}>) {
  const span = images[cmd.index]
  if (!span) return
  const fallback = ()=>{
    if (cmd.id!==id) return
    change(()=>{
      span.classList.add('failed')
      const choose = document.createElement('button')
      choose.textContent = '로컬 이미지 선택'
      choose.onclick = ()=>send('chooseImage',{index:cmd.index,target:span.dataset.target})
      span.replaceChildren((span.dataset.alt || '이미지')+' · 표시할 수 없습니다. ', choose)
    })
  }
  if (!cmd.image) return fallback()
  try {
    const {mime,content} = cmd.image
    const temporary = document.createElement('span')
    temporary.dataset.alt = span.dataset.alt
    const image = placeImage(temporary,mime,content)
    void image.decode().then(()=>{
      if (cmd.id !== id) return
      image.width = image.naturalWidth
      image.height = image.naturalHeight
      change(()=>{
        span.classList.remove('failed')
        span.replaceChildren(...temporary.childNodes)
        span.parentElement!.classList.add('chart')
      })
    },fallback)
  } catch {fallback()}
}

$('#up').onclick = ()=>go(headings[current]?.getBoundingClientRect().top < -1 ? current : current-1)
$('#down').onclick = ()=>go(current+1)
$('#tocClose').onclick = toggleContents
let markTimer = 0
window.addEventListener('scroll',()=>{
  track()
  if (id && !markTimer) markTimer = window.setTimeout(()=>{
    markTimer = 0
    if (!innerWidth || innerWidth !== viewportWidth) return
    lastMark = position.bookmark()
    send('position',{mark:lastMark})
  },80)
},{passive:true})
window.addEventListener('resize',()=>{
  if (!id || !innerWidth || !innerHeight) return
  // A resize event arrives after text has reflowed. Use the last mark from the old width.
  if (innerWidth !== viewportWidth) {
    viewportWidth = innerWidth
    if (wide.matches !== wasWide) {
      wasWide = wide.matches
      floating = false
      apply()
    }
    position.restore(lastMark)
  }
  track()
})
// Some drags are delivered to the embedded browser. Only pass files supplied by the drop.
document.addEventListener('dragover', e=>{
  if (!e.dataTransfer?.types.includes('Files')) return
  e.preventDefault()
  e.dataTransfer.dropEffect = 'copy'
})
document.addEventListener('drop', e=>{
  e.preventDefault()
  if (id && e.dataTransfer?.files.length)
    chrome.webview.postMessageWithAdditionalObjects({kind:'drop',id}, e.dataTransfer.files)
})
document.addEventListener('click', async e=>{
  const target = e.target as HTMLElement
  const link = target.closest<HTMLElement>('a[data-target]')
  if (link) {
    const href = link.dataset.target!
    if (href.startsWith('#')) {
      let name = href.slice(1)
      try { name = decodeURIComponent(name) } catch {}
      const heading = anchors.get(name.toLowerCase())
      if (heading) go(headings.indexOf(heading))
      else notice('이동할 제목을 찾을 수 없습니다.')
    } else if (/^https?:\/\//i.test(href)) {
      window.open(href, '_blank', 'noopener,noreferrer')
    } else if (/\.(?:md|markdown|mdown|mkd)(?:[?#]|$)/i.test(href)) {
      send('link',{target:href})
    } else {
      try { await copyText(href); notice('원문 링크 주소를 복사했습니다.') }
      catch { notice('주소를 복사할 수 없습니다.') }
    }
    return
  }
  const button = target.closest<HTMLButtonElement>('[data-action]')
  const box = button?.closest<HTMLElement>('figure,.image')
  if (!button || !box) return
  const action = button.dataset.action
  if (action==='expand') enlarge(box)
  if (action==='wrap' || action==='numbers') send('toggle',{option:action})
  if (action==='copy') {
    try { await copyText(box.querySelector('code')!.textContent!); notice('코드를 복사했습니다.') }
    catch { notice('복사 권한을 확인해 주세요.') }
  }
  if (action==='source') {
    change(()=>{
      const show = box.classList.toggle('show-source')
      button.textContent = show ? '도식' : '원문'
      button.setAttribute('aria-pressed',String(show))
    })
  }
})
document.addEventListener('keydown', e=>{
  const el = e.target
  if (el instanceof HTMLElement && el.matches('a[data-target]') && ['Enter',' '].includes(e.key)) {e.preventDefault(); el.click()}
  if (dialog.open || !id) return
  if (e.key==='Escape' && floating) {toggleContents(); return}
  if (e.ctrlKey && !e.altKey && e.key==='Tab') {
    e.preventDefault()
    if (!e.repeat) send('key',{option:e.shiftKey ? 'previousTab' : 'nextTab'})
    return
  }
  // WebView2 can receive a virtual key without a physical scan code.
  const key = e.ctrlKey && !e.altKey && !e.shiftKey
    ? (['KeyF','KeyO','KeyT','KeyW'].includes(e.code) ? e.code : 'Key'+e.key.toUpperCase())
    : e.key
  if (e.altKey && key==='ArrowLeft') {
    e.preventDefault()
    if (!e.repeat) send('key',{option:'back'})
  }
  if (['Escape','F11','F3','F5','KeyF','KeyO','KeyT','KeyW'].includes(key)) {
    e.preventDefault()
    if (!e.repeat || key==='F3') send('key',{option:e.shiftKey && key==='F3' ? 'previous' : key})
  }
  if (e.altKey && e.key==='ArrowUp') $('#up').click()
  if (e.altKey && e.key==='ArrowDown') $('#down').click()
})
chrome.webview.addEventListener('message',({data:cmd})=>{
  if (cmd.kind==='open') {
    void open(cmd).catch(()=>chrome.webview.postMessage({kind:'error',id:cmd.id}))
    return
  }
  if (!id || cmd.id!==id) return
  switch (cmd.kind) {
    case 'restore':
      if (floating) {floating=false; apply()}
      lastMark = cmd.mark
      position.restore(cmd.mark)
      track()
      break
    case 'state':
      change(()=>{
        if (cmd.state.focus) floating=false
        state=cmd.state
        apply()
      })
      break
    case 'image': imageResult(cmd); break
    case 'toc': toggleContents(); break
    case 'search': send('results', search.find(cmd.query,cmd.step,cmd.preservePosition)); break
  }
})
send('ready')
