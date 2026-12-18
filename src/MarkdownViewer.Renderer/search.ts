// Search visible document text in reading order. Ranges span inline markup but never join table cells or code lines.
export class DocumentSearch {
  private ranges: Range[] = []
  private index = -1
  private query = ''

  constructor(private reader: HTMLElement) {}

  find(query: string, step: number, preservePosition=false) {
    if (this.query !== query || step === 0) {
      this.query = query
      this.ranges = []
      this.index = -1
      if (query) this.collect(query)
      const matches = new Highlight()
      this.ranges.forEach(range => matches.add(range))
      CSS.highlights.set('matches', matches)
    }
    CSS.highlights.delete('selected-match')
    if (this.ranges.length) {
      this.index = this.index < 0 ? 0 : (this.index + step + this.ranges.length) % this.ranges.length
      if (preservePosition) {
        let lo=0, hi=this.ranges.length
        while (lo<hi) {
          const mid = (lo+hi)>>1
          if (this.ranges[mid].getBoundingClientRect().bottom < 0) lo=mid+1
          else hi=mid
        }
        this.index = Math.min(lo,this.ranges.length-1)
      }
      const range = this.ranges[this.index]
      CSS.highlights.set('selected-match', new Highlight(range))
      if (preservePosition) return { count:this.ranges.length, current:this.index + 1 }
      const parent = range.startContainer.parentElement!
      const pan = parent.closest('pre,.pan')
      if (pan) {
        const x = range.getBoundingClientRect().left - pan.getBoundingClientRect().left
        if (x < 0 || x + range.getBoundingClientRect().width > pan.clientWidth) pan.scrollLeft += x - 30
      }
      window.scrollBy(0, range.getBoundingClientRect().top - innerHeight * 0.34)
    }
    return { count:this.ranges.length, current:this.index + 1 }
  }

  private collect(query: string) {
    const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g,'\\$&'), 'giu')
    const walker = document.createTreeWalker(this.reader, NodeFilter.SHOW_TEXT)
    const groups = new Map<Element, Text[]>()
    while (walker.nextNode()) {
      const node = walker.currentNode as Text
      const parent = node.parentElement!
      if (parent.closest('button,figcaption,.image,.diagram-error')) continue
      const block = parent.closest('h1,h2,h3,h4,h5,h6,p,li,td,th,.line')
      if (!block) continue
      if (!groups.has(block)) groups.set(block, [])
      groups.get(block)!.push(node)
    }
    for (const [block, nodes] of groups) {
      const text = nodes.map(n=>n.data).join('')
      pattern.lastIndex = 0
      if (!pattern.test(text) || !block.getClientRects().length) continue
      pattern.lastIndex = 0
      let start = 0, cursor = 0
      for (const match of text.matchAll(pattern)) {
        while (start + nodes[cursor].length <= match.index) start += nodes[cursor++].length
        const range = new Range()
        range.setStart(nodes[cursor], match.index - start)
        const end = match.index + match[0].length
        while (start + nodes[cursor].length < end) start += nodes[cursor++].length
        range.setEnd(nodes[cursor], end - start)
        this.ranges.push(range)
      }
    }
  }
}
