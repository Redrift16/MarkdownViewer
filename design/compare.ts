import { render, renderDiagrams, type DocumentData } from '../src/MarkdownViewer.Renderer/render'
import { ReadingPosition } from '../src/MarkdownViewer.Renderer/position'
import { icon, type Icon } from '../src/MarkdownViewer.Renderer/icons'
import { configureDetail, copyText } from '../src/MarkdownViewer.Renderer/interactions'

const $ = <T extends HTMLElement = HTMLElement>(selector: string) => document.querySelector<T>(selector)!
const all = <T extends HTMLElement = HTMLElement>(selector: string) => [...document.querySelectorAll<T>(selector)]
const root = document.documentElement
const reader = $('#reader')
const toc = $('#toc')
const settings = $('#settings')
const dialog = $<HTMLDialogElement>('#detail')
const enlarge = configureDetail(dialog)
const bar = $('#tools')
const barHeight = () => bar.offsetHeight
const focusMode = () => root.classList.contains('focus')
const wide = window.matchMedia('(min-width: 1120px)')
const bothPanels = window.matchMedia('(min-width: 1500px)')
const docBytes = atob($<HTMLTemplateElement>('#document').content.textContent!)
const data: DocumentData = JSON.parse(new TextDecoder().decode(Uint8Array.from(docBytes, c => c.charCodeAt(0))))
document.title = data.filename + ' · MarkdownViewer'
for (const el of all('.filename')) el.textContent = data.filename
for (const el of all('[data-icon]')) el.outerHTML = icon(el.dataset.icon as Icon)
const headings = render(reader, data)
const position = new ReadingPosition(reader, barHeight)

const styles = {
  A: ['대화창',    'sans', 17, 15, 1.8, 18, 800, 'light'],
  B: ['개발 블로그','sans', 18, 15, 1.8, 22, 760, 'light'],
  C: ['전자책',    'serif', 19, 15, 2, 20, 660, 'ivory'],
  D: ['GitHub 문서','system', 16, 14, 1.6, 16, 920, 'light'],
  E: ['Notion 문서','sans', 17, 15, 1.65, 12, 940, 'light'],
  F: ['개발자 학습','sans', 17, 15, 1.8, 18, 730, 'light'],
} as const
type Style = keyof typeof styles
type Options = { font: string; size:number; code:number; leading:number; gap:number; width:number; theme:string; wrap:boolean; numbers:boolean }
const defaults = (id: Style): Options => {
  const [,font,size,code,leading,gap,width,theme] = styles[id]
  return { font, size, code, leading, gap, width, theme, wrap:false, numbers:id === 'F' }
}
let style: Style = 'A'
let prefs = defaults(style)
let fixed = false
let current = -1
let dockClosed = false
let floating = false
let active = 0
const nav: HTMLButtonElement[] = []
const marks = new Map<number,HTMLButtonElement>()
const docked = () => wide.matches && 'BDF'.includes(style) && !dockClosed && !focusMode() && (settings.hidden === true || bothPanels.matches)
const note = $('#notice')
let timer: number
function notify(message: string) {
  const host = dialog.open ? dialog : document.body
  host.append(note)
  note.textContent = message
  note.hidden = false
  clearTimeout(timer)
  timer = window.setTimeout(() => note.hidden = true, 2000)
}
function panels() {
  const dock = docked()
  root.classList.toggle('docked', dock)
  root.classList.toggle('outline-open', floating)
  root.classList.toggle('customizing', !settings.hidden)
  toc.hidden = !(dock || floating)
  $('#shade').hidden = !floating && settings.hidden
  $('#tocToggle').setAttribute('aria-expanded', String(!toc.hidden))
  $('#settingsToggle').setAttribute('aria-expanded', String(!settings.hidden))
  current = -1
}

function track() {
  const limit = root.scrollHeight - innerHeight
  const end = limit > 0 && scrollY >= limit - 1
  let lo = 0, hi = headings.length
  while (lo < hi) {
    const mid = (lo + hi) >> 1
    if (headings[mid].getBoundingClientRect().top <= barHeight() + 52) lo = mid + 1
    else hi = mid
  }
  active = end ? headings.length - 1 : Math.max(0, lo - 1)
  $('#progress').style.transform = `scaleX(${limit > 0 ? scrollY / limit : 0})`
  $<HTMLButtonElement>('#up').disabled = scrollY < 2
  $<HTMLButtonElement>('#down').disabled = end
  if (active === current) return
  current = active
  let chapter = current
  while (chapter > 0 && headings[chapter].tagName !== 'H1') chapter--
  $('#section').textContent = headings[current].textContent
  nav.forEach((btn, i) => {
    btn.classList.toggle('parent', i === chapter)
    if (i === current) btn.setAttribute('aria-current','location')
    else btn.removeAttribute('aria-current')
  })
  marks.forEach((btn, i) => btn.classList.toggle('selected', i === chapter))
  if (!toc.hidden) {
    const contents = $('#contents')
    const btn = nav[current]
    const delta = btn.getBoundingClientRect().top - contents.getBoundingClientRect().top
    if (delta < 0 || delta + btn.offsetHeight > contents.clientHeight) {
      contents.scrollTop += delta - contents.clientHeight * 0.35
    }
  }
}
function change(mutate: () => void) {
  position.change(mutate)
  track()
}
function closePanels() {
  floating = false
  settings.hidden = true
  panels()
}
function jump(index: number) {
  if (floating || !settings.hidden) closePanels()
  if (index <= 0) window.scrollTo(0, 0)
  else if (index >= headings.length) window.scrollTo(0, root.scrollHeight)
  else window.scrollBy(0, headings[index].getBoundingClientRect().top - barHeight() - 32)
  track()
}
for (const [index, heading] of headings.entries()) {
  const btn = document.createElement('button')
  btn.textContent = heading.textContent
  btn.title = heading.textContent!
  btn.className = 'level' + heading.tagName[1]
  btn.addEventListener('click', () => jump(index))
  nav.push(btn)
  $('#contents').append(btn)
  if (heading.tagName === 'H1') {
    const mark = document.createElement('button')
    mark.title = heading.textContent!
    mark.setAttribute('aria-label', mark.title)
    mark.onclick = () => jump(index)
    marks.set(index, mark)
    $('#margin').append(mark)
  }
}
$('#up').onclick = () => jump(headings[active].getBoundingClientRect().top < barHeight() - 2 ? active : active - 1)
$('#down').onclick = () => jump(active + 1)
$('#tocToggle').onclick = () => change(() => {
  settings.hidden = true
  if (wide.matches && 'BDF'.includes(style)) dockClosed = !toc.hidden
  else floating = !floating
  panels()
})
$('#tocClose').onclick = () => change(() => { dockClosed = true; closePanels() })
$('#settingsToggle').onclick = () => change(() => {
  floating = false
  settings.hidden = !settings.hidden
  panels()
})
$('#shade').onclick = $('#settingsClose').onclick = () => change(closePanels)
$('#focus').onclick = $('#restore').onclick = () => change(() => {
  root.classList.toggle('focus')
  $('#restore').hidden = !focusMode()
  closePanels()
})
wide.addEventListener('change', () => change(closePanels))
bothPanels.addEventListener('change', () => change(panels))

const ranges = [
  ['size', '본문 크기', 14, 26, 1, 'px'],
  ['code', '코드 크기', 12, 23, 1, 'px'],
  ['leading', '줄 높이', 1.4, 2.4, 0.05, ''],
  ['gap', '문단 간격', 6, 36, 1, 'px'],
  ['width', '본문 너비', 540, 1120, 10, 'px']
] as const
function apply() {
  root.dataset.style = style
  root.dataset.font = prefs.font
  root.dataset.theme = prefs.theme
  root.classList.toggle('wrap', prefs.wrap)
  root.classList.toggle('numbers', prefs.numbers)
  for (const key of ['wrap','numbers'] as const) {
    $<HTMLInputElement>('#' + key).checked = prefs[key]
    for (const btn of all(`[data-action="${key}"]`)) btn.setAttribute('aria-pressed', String(prefs[key]))
  }
  $<HTMLSelectElement>('#font').value = prefs.font
  for (const [key, , , , , unit] of ranges) {
    const value = String(prefs[key])
    root.style.setProperty('--' + key, value + unit)
    const slider = $<HTMLInputElement>('#' + key)
    slider.value = value
    slider.style.setProperty('--fill', (prefs[key] - Number(slider.min)) * 100 / (Number(slider.max) - Number(slider.min)) + '%')
    $('#out-' + key).textContent = value + unit
  }
  for (const btn of all('#styles button')) btn.setAttribute('aria-pressed',String(btn.dataset.id === style))
  for (const btn of all('#themes button')) btn.setAttribute('aria-pressed',String(btn.dataset.mode === prefs.theme))
  panels()
}

function choose(id: Style) {
  if (style === id) return
  change(() => {
    style = id
    const next = defaults(id)
    if (fixed) {
      const {font, size, code, leading, gap, width} = prefs
      Object.assign(next, {font, size, code, leading, gap, width})
    }
    prefs = next
    floating = dockClosed = false
    apply()
  })
}
for (const id of Object.keys(styles) as Style[]) {
  const btn = document.createElement('button')
  const title = id + ' ' + styles[id][0]
  btn.dataset.id = id
  btn.title = title + ' (Alt+' + (id.charCodeAt(0) - 64) + ')'
  btn.setAttribute('aria-label',title)
  btn.innerHTML = `<b>${id}</b><span>${styles[id][0]}</span>`
  btn.onclick = () => choose(id)
  $('#styles').append(btn)
}
for (const [key, label, min, max, step] of ranges) {
  const field = document.createElement('label')
  field.className = 'range'
  field.innerHTML = `<span>${label}</span><output for="${key}" id="out-${key}"></output>
    <input id="${key}" aria-label="${label}" type="range" min="${min}" max="${max}" step="${step}">`
  const control = field.querySelector('input')!
  control.oninput = () => change(() => { prefs[key] = Number(control.value); apply() })
  $('#ranges').append(field)
}
for (const btn of all('#themes button')) btn.onclick = () => change(() => { prefs.theme = btn.dataset.mode!; apply() })
const font = $<HTMLSelectElement>('#font')
font.onchange = () => change(() => { prefs.font = font.value; apply() })
for (const key of ['numbers','wrap'] as const) {
  const el = $<HTMLInputElement>('#' + key)
  el.onchange = () => change(() => { prefs[key] = el.checked; apply() })
}
$('#lock').onchange = () => fixed = $<HTMLInputElement>('#lock').checked
$('#reset').onclick = () => change(() => { prefs = defaults(style); apply() })

async function copy(text: string, message: string) {
  try {
    await copyText(text)
    notify(message)
  } catch {
    notify('복사 권한을 확인해 주세요.')
  }
}

document.addEventListener('click', e => {
  const target = e.target as Element
  const link = target.closest<HTMLAnchorElement>('a[data-target]')
  if (link) {
    void copy(link.dataset.target!, '원문 링크 주소를 복사했습니다.')
    return
  }
  const btn = target.closest<HTMLButtonElement>('[data-action]')
  const box = btn?.closest<HTMLElement>('figure,.image')
  if (!btn || !box) return
  const action = btn.dataset.action
  if (action === 'expand') enlarge(box)
  if (action === 'copy') void copy(box.querySelector('code')!.textContent!, '코드를 복사했습니다.')
  if (action === 'source') {
    change(() => {
      const show = box.classList.toggle('show-source')
      btn.setAttribute('aria-pressed',String(show))
      btn.textContent = show ? '도식' : '원문'
    })
  }
  if (action === 'numbers' || action === 'wrap') {
    change(() => { prefs[action] = !prefs[action]; apply() })
  }
})
document.addEventListener('keydown', e => {
  const target = e.target as HTMLElement
  if (target.matches('a[data-target]') && ['Enter',' '].includes(e.key)) { e.preventDefault(); target.click() }
  if (dialog.open) return
  if (e.key === 'Escape') {
    if (!settings.hidden || floating) change(closePanels)
    else if (focusMode()) $('#restore').click()
    return
  }
  if (!e.altKey || e.ctrlKey || e.metaKey) return
  const shortcuts: Record<string,string> = {KeyF: 'focus', KeyT: 'tocToggle', KeyS: 'settingsToggle', ArrowUp: 'up', ArrowDown: 'down'}
  if (shortcuts[e.code]) {
    e.preventDefault()
    if (focusMode() && ['KeyS','KeyT'].includes(e.code)) $('#restore').click()
    $('#' + shortcuts[e.code]).click()
  } else if (/^Digit[1-6]$/.test(e.code)) {
    e.preventDefault()
    choose(Object.keys(styles)[Number(e.key) - 1] as Style)
  }
})
window.addEventListener('scroll', track, {passive:true})
window.addEventListener('resize', track)
apply()
track()
void Promise.all([
  document.fonts.load('17px Pretendard'), document.fonts.load('15px JetBrains'),
  document.fonts.load('19px Myeongjo'), document.fonts.load('700 19px Myeongjo')
]).then(() => renderDiagrams(reader, change)).then(() => {
  track()
  root.dataset.ready = 'true'
})
