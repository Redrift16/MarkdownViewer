export type ReadingMark = {
  edge:'start'|'end'|'block'; section?:number; block?:number; index?:number
  row?:number; item?:number; offset?:number; ratio?:number
}
type Entry = {node:HTMLElement; section:number; block:number; index:number}
const children = '.line, tr, li'

// A short, stable identifier for matching content across saves, independent of source line numbers.
function fingerprint(text:string) {
  let value = 2166136261
  for (const ch of text.trim().replace(/\s+/g,' ').slice(0,128))
    value = Math.imul(value ^ ch.codePointAt(0)!, 16777619)
  return value >>> 0
}

export class ReadingPosition {
  private blocks: HTMLElement[]
  private generation = 0
  private entries?: Entry[]
  constructor(reader: HTMLElement, private top: () => number) {
    this.blocks = [...reader.querySelectorAll<HTMLElement>(':scope > [data-line]')]
  }

  private capture() {
    if (!this.blocks.length || window.scrollY < 2) return { edge: 'start' } as const
    const limit = document.documentElement.scrollHeight - window.innerHeight
    if (window.scrollY >= limit - 2) return { edge: 'end' } as const
    const top = this.top()
    // Blocks have monotonically increasing bottoms. Avoid scanning the whole document on slider input.
    let lo = 0, hi = this.blocks.length
    while (lo < hi) {
      const mid = (lo + hi) >> 1
      if (this.blocks[mid].getBoundingClientRect().bottom > top + 1) hi = mid
      else lo = mid + 1
    }
    const block = this.blocks[lo] ?? this.blocks.at(-1)!
    let anchor = block
    if (anchor.getBoundingClientRect().top < top) {
      for (const item of anchor.querySelectorAll<HTMLElement>(children)) {
        const bounds = item.getBoundingClientRect()
        if (bounds.height && bounds.bottom > top + 1) {
          anchor = item
          break
        }
      }
    }
    return { anchor, block, offset: anchor.getBoundingClientRect().top - top } as const
  }

  private catalog() {
    if (this.entries) return this.entries
    const path:string[] = []
    const seen = new Map<string,number>()
    let section=0, index=0
    this.entries = this.blocks.map(node=>{
      const title = node.textContent ?? ''
      if (/^H[1-6]$/.test(node.tagName)) {
        path.length = Number(node.tagName[1])-1
        path.push(String(fingerprint(title)))
        const key = path.join('/')
        const nth = seen.get(key) ?? 0
        seen.set(key,nth+1)
        section = fingerprint(key+':'+nth)
        index = 0
      }
      const content = node.querySelector('code') && node.tagName==='FIGURE'
        ? node.querySelector('code')!.textContent! : title
      return {node,section,index:index++,block:fingerprint(node.tagName+content)}
    })
    return this.entries
  }

  bookmark():ReadingMark {
    const saved = this.capture()
    if (saved.edge) return {edge:saved.edge}
    const {section,block,index} = this.catalog()[this.blocks.indexOf(saved.block)]
    const row = saved.anchor===saved.block ? -1 : [...saved.block.querySelectorAll(children)].indexOf(saved.anchor)
    return {edge:'block',section,block,index,row,offset:saved.offset,
      item:row<0 ? 0 : fingerprint(saved.anchor.textContent!),
      ratio:Math.min(1,Math.max(0,scrollY/Math.max(1,document.documentElement.scrollHeight-innerHeight)))}
  }

  restore(mark:ReadingMark) {
    this.generation++
    const height = document.documentElement.scrollHeight
    if (mark.edge==='start') return window.scrollTo(0,0)
    if (mark.edge==='end') return window.scrollTo(0,height)
    let best:Entry|undefined, score=-Infinity
    for (const entry of this.catalog()) {
      const sameSection = entry.section===mark.section
      const sameText = entry.block===mark.block
      if (!sameSection && !sameText) continue
      const distance = Math.abs(entry.index-(mark.index??0))
      const rank = (sameText ? 4 : 0)+(sameSection ? 2 : 0)+1/(1+distance)
      if (rank>score) {best=entry; score=rank}
    }
    if (!best) return window.scrollTo(0,(height-innerHeight)*(mark.ratio??0))
    let node = best.node
    const row = mark.row ?? -1
    if (row>=0) {
      const items = [...node.querySelectorAll<HTMLElement>(children)]
      let closest = Infinity
      node = items[row] ?? node
      items.forEach((item,i)=>{
        if (Math.abs(i-row)<closest && fingerprint(item.textContent!)===mark.item) {
          closest=Math.abs(i-row)
          node=item
        }
      })
    }
    if (!node.getClientRects().length) node=best.node
    window.scrollBy(0,node.getBoundingClientRect().top-this.top()-(mark.offset??0))
  }

  change(mutate: () => void) {
    const saved = this.capture()
    const revision = ++this.generation
    mutate()
    const restore = () => {
      if (saved.edge === 'start') window.scrollTo(0, 0)
      else if (saved.edge === 'end') window.scrollTo(0, document.documentElement.scrollHeight)
      else if (saved.anchor.getClientRects().length) {
        window.scrollBy(0, saved.anchor.getBoundingClientRect().top - this.top() - saved.offset)
      }
    }
    restore()
    const y = window.scrollY
    // Late fonts can reflow the page. Never undo scrolling or a newer setting.
    void document.fonts.ready.then(() => requestAnimationFrame(() => {
      if (revision === this.generation && Math.abs(window.scrollY - y) < 2) restore()
    }))
  }
}
