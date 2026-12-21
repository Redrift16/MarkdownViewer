import type MarkdownIt from 'markdown-it'
import {placeImage} from './render'
import {copyText} from './interactions'

// Recognize only image tokens. Never parse document HTML into the live page.
export function imageRules(md: MarkdownIt) {
  md.inline.ruler.before('image', 'local-image', (state, silent) => {
    const start = state.pos
    if (!['<','!'].includes(state.src[start])) return false
    const input = state.src.slice(start, state.posMax)
    const tag = /^<img\s+((?:"[^"]*"|'[^']*'|[^'">])*)>/i.exec(input)
    const file = tag ? null : /^!\[([^\]\n]*)\]\(\s*<?((?:file:\/{3}|[a-z]:[\\/]|[^()\n]*[\\ ])(?:[^()\n>]|\([^()\n]*\))*)>?\s*\)/i.exec(input)
    if (!tag && !file) return false
    const attrs = new Map<string,string>()
    if (tag) {
      for (const match of tag[1].matchAll(/(?:^|\s)([\w:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))/g)) {
        attrs.set(match[1].toLowerCase(),(match[2] ?? match[3] ?? match[4]).replace(/&(?:#\d+|#x[\da-f]+|\w+);/gi, md.utils.unescapeAll))
      }
    } else if (file) {
      attrs.set('alt',file[1])
      const parts = /^(.*?)\s+["'](.*)["']$/.exec(file[2])
      attrs.set('src',parts?.[1] ?? file[2].trim())
      if (parts) attrs.set('title',parts[2])
    }
    if (!attrs.has('src')) return false
    if (!silent) {
      const token = state.push('image','img',0)
      token.content = attrs.get('alt') ?? ''
      for (const key of ['src','width','height','title']) token.attrSet(key,attrs.get(key) ?? '')
    }
    state.pos += (tag ?? file)![0].length
    return true
  })
  md.renderer.rules.image = (tokens,i) => {
    const t = tokens[i]
    const esc = md.utils.escapeHtml
    const attr = (name:string)=>esc(t.attrGet(name) ?? '')
    return '<span class="image" data-target="'+attr('src')+'" data-width="'+attr('width')+
      '" data-height="'+attr('height')+'" title="'+attr('title')+'">'+esc(t.content)+'</span>'
  }
}

export type ImageOptions = {localImages?:boolean;webImages?:boolean;autoLoadWeb?:boolean}
export type ImageResult = {kind:'image';id:string;index:number;serial?:number;error?:string;image?:{mime:string;content:string}}

export function loadImages(reader:HTMLElement, options:ImageOptions,
  send:(kind:string,data:Record<string,unknown>)=>void, change:(fn:()=>void)=>void) {
  const spans = [...reader.querySelectorAll<HTMLElement>('.image')]
  const waiting = new Map<number,()=>void>()
  const handlers:((cmd:ImageResult)=>void)[] = []
  spans.forEach((span,index)=>{
    const target = span.dataset.target!
    const web = /^https?:/i.test(target)
    const enabled = (web ? options.webImages : options.localImages) !== false
    const serial = Number(span.dataset.serial ?? 0)+1
    span.dataset.serial = String(serial)
    span.hidden = !enabled
    span.replaceChildren()
    span.classList.remove('failed')
    if (!enabled) return
    let domain = ''
    if (web) {
      try { domain = new URL(target).hostname } catch { domain = '잘못된 주소' }
    }
    const button = (label:string, action:()=>void) => {
      const b = document.createElement('button')
      b.textContent = label
      b.onclick = event=>{ event.stopPropagation(); action() }
      return b
    }
    const controls = ()=>{
      const bar = document.createElement('span')
      bar.className = 'image-tools'
      if (web) bar.append(domain)
      bar.append(button('다시 불러오기',()=>request(true,true)),button('경로 복사',()=>{
        void copyText(target).then(()=>bar.append(' 복사됨'),()=>bar.append(' 복사 실패'))
      }))
      if (!web) bar.append(button('로컬 이미지 선택',()=>send('chooseImage',{index,target,serial})))
      return bar
    }
    function request(manual:boolean,retry=false) {
      waiting.delete(index)
      span.classList.remove('failed')
      span.replaceChildren((web ? domain+' · ' : '')+'이미지 불러오는 중…')
      send('asset',{index,target,manual,serial,retry})
    }
    const valid = ()=>span.isConnected && Number(span.dataset.serial)===serial
    const fail = (message:string)=>{
      if (valid()) change(()=>{
        span.classList.add('failed')
        span.replaceChildren((span.dataset.alt || '이미지')+' · '+message,controls())
      })
    }
    handlers[index] = async cmd=>{
      if (cmd.serial != null && cmd.serial!==serial) return
      if (!cmd.image) return fail(cmd.error ?? '이미지 데이터 손상')
      try {
        const temporary = document.createElement('span')
        temporary.dataset.alt = span.dataset.alt
        const img = placeImage(temporary,cmd.image.mime,cmd.image.content)
        await img.decode()
        if (!valid()) return
        img.width = img.naturalWidth
        img.height = img.naturalHeight
        const size = (value:string|undefined,base:number)=>{
          const m = /^(\d+(?:\.\d+)?)(px|%)?$/.exec(value?.trim() ?? '')
          return m ? Number(m[1])*(m[2]==='%' ? base/100 : 1) : Infinity
        }
        const w = size(span.dataset.width,span.clientWidth)
        const h = size(span.dataset.height,img.naturalHeight)
        const width = Math.min(w,h*img.naturalWidth/img.naturalHeight)
        if (Number.isFinite(width)) img.style.width = width+'px'
        if (span.dataset.width?.endsWith('%') && w<=width) img.style.width = span.dataset.width
        change(()=>{
          span.classList.remove('failed')
          span.replaceChildren(...temporary.childNodes,controls())
          span.parentElement!.classList.add('chart')
        })
      } catch { fail('이미지 데이터 손상') }
    }
    if (web && !options.autoLoadWeb) {
      waiting.set(index,()=>request(true))
      span.replaceChildren((span.dataset.alt || '웹 이미지')+' · '+domain+' · 자동 로딩 차단 ',
        button('이미지 불러오기',()=>request(true)),
        button('모두 불러오기',()=>change(()=>waiting.forEach(load=>load()))),
        button('경로 복사',()=>void copyText(target).catch(()=>span.append(' 복사 실패'))))
    } else request(false)
  })
  return (cmd:ImageResult)=>handlers[cmd.index]?.(cmd)
}
