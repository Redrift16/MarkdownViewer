import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import {pathToFileURL} from 'node:url'
import {chromium} from 'playwright'

const fixture = await readFile('tests/fixtures/읽기 예제.md','utf8')
const svg = await readFile('tests/fixtures/flow.svg','utf8')
const entry = 'output/renderer/index.html'
const html = await readFile(entry,'utf8')
assert.doesNotMatch(html,/설명_원문\.md|recall-learning|id="document"|[A-Z]:[\\/]Users[\\/]/i)
const browser = await chromium.launch({channel:'chrome'})
try {
  const page = await browser.newPage({offline:true,viewport:{width:1320,height:820}})
  const errors = []
  page.setDefaultTimeout(5000)
  page.on('pageerror',e=>errors.push(e.message))
  page.on('request',r=>{ if (/^https?:/.test(r.url())) errors.push(r.url()) })
  await page.addInitScript(()=>{
    window.messages=[]
    const bridge=new EventTarget()
    bridge.postMessage=payload=>window.messages.push(payload)
    bridge.postMessageWithAdditionalObjects=(payload,files)=>
      window.messages.push({...payload,files:[...files].map(file=>file.name)})
    window.chrome.webview=bridge
  })
  await page.goto(pathToFileURL(entry).href)
  const send = data=>page.evaluate(cmd=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data:cmd})),data)
  const last = kind=>page.evaluate(k=>window.messages.findLast(m=>m.kind===k),kind)
  assert.ok(await last('ready'))
  // Without settings the page shows the app's own color, not the light theme (47).
  assert.equal(await page.evaluate(()=>getComputedStyle(document.body).backgroundColor),'rgba(0, 0, 0, 0)')
  assert.equal(await page.locator('#reader').evaluate(el=>getComputedStyle(el,'::before').content),'none')
  const state = {style:'A',theme:'light',focus:false,showToc:false,tocOnRight:false,profile:{
    size:17,code:15,width:800,fullWidth:false,gap:18,leading:1.8,font:'sans',mono:'JetBrains',numbers:false,wrap:false}}
  const open = async (id, markdown,options={})=>{
    await send({kind:'open',id,state,...options,document:{filename:'test.md',markdown}})
    await page.waitForFunction(id=>window.messages.some(m=>m.id===id && m.kind==='complete'),id)
  }
  await open('one',fixture)
  await page.evaluate(()=>{
    const dataTransfer = new DataTransfer()
    dataTransfer.items.add(new File(['# 본문'],'읽기 예제.md'))
    document.dispatchEvent(new DragEvent('drop',{dataTransfer}))
  })
  assert.deepEqual(await last('drop'),{kind:'drop',id:'one',files:['읽기 예제.md']})
  for (const [keys,option] of [['Alt+ArrowLeft','back'],['F5','F5'],['Control+f','KeyF'],['Control+o','KeyO'],['F11','F11'],['Escape','Escape'],['F3','F3'],['Shift+F3','previous']]) {
    await page.keyboard.press(keys)
    assert.equal((await last('key')).option,option)
  }
  await page.evaluate(()=>document.dispatchEvent(new KeyboardEvent('keydown',{key:'f',ctrlKey:true})))
  assert.equal((await last('key')).option,'KeyF')
  for(const [key,option] of [['Tab','nextTab'],['Tab','previousTab'],['t','KeyT'],['w','KeyW'],['F4','KeyW']]) {
    await page.evaluate(({key,option})=>document.dispatchEvent(new KeyboardEvent('keydown',{
      key,ctrlKey:true,shiftKey:option==='previousTab'
    })),{key,option})
    assert.equal((await last('key')).option,option)
  }
  assert.equal((await last('complete')).diagrams,1)
  assert.equal((await last('asset')).target,'flow.svg')
  await send({kind:'image',id:'one',index:0,image:{mime:'image/svg+xml',content:svg}})
  await page.waitForSelector('.image img')
  assert.equal(await page.locator('.image img').evaluate(i=>i.naturalWidth),720)
  assert.equal(await page.locator('li input:checked').count(),1)
  for (const width of [1320,720,420]) {
    await page.setViewportSize({width,height:820})
    // Let the resize handler finish before opening the next outline.
    await page.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))))
    for (const style of 'ABCDEF') {
      const profile={...state.profile,numbers:style==='F'}
      const theme = style==='C'?'ivory':style==='F'?'dark':'light'
      await send({kind:'state',id:'one',state:{...state,style,profile,theme}})
      assert.equal(await page.getAttribute('html','data-style'),style)
      assert.equal(await page.locator('#toc,#margin').filter({visible:true}).count(),0)
      assert.equal((await last('tocVisibility')).visible,false)
      // With the contents on, they stay docked from 800 px and float over the page below it (33).
      await send({kind:'state',id:'one',state:{...state,style,profile,theme,showToc:true}})
      assert.equal(await page.locator('#toc').isVisible(),true)
      assert.equal((await last('tocVisibility')).visible,true)
      assert.equal(await page.evaluate(()=>document.documentElement.classList.contains('docked')),width>=800)
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),style+' '+width)
      for (const focus of [false,true]) for (const tocOnRight of [false,true]) {
        await send({kind:'state',id:'one',state:{...state,style,profile,theme,focus,showToc:true,tocOnRight}})
        assert.equal((await last('tocVisibility')).visible,true)
        const outline=await page.locator('#toc').boundingBox()
        const body=await page.locator('#reader').boundingBox()
        if(width<660) assert.equal(outline.x>0,tocOnRight)
        else assert.ok(tocOnRight ? outline.x>=body.x+body.width : outline.x+outline.width<=body.x,
          JSON.stringify({style,width,tocOnRight,outline,body}))
        assert.ok(outline.x>=0 && outline.x+outline.width<=width)
      }
      if(width<800) {
        // Choosing a heading keeps the floating contents open. Closing them asks the host to turn the setting off.
        await page.click('#contents > :first-child')
        assert.equal(await page.isVisible('#toc'),true)
        const toggles=await page.evaluate(()=>window.messages.filter(m=>m.kind==='toggle').length)
        await page.click('#tocClose')
        assert.equal(await page.evaluate(()=>window.messages.filter(m=>m.kind==='toggle').length),toggles+1)
        assert.equal((await last('toggle')).option,'toc')
      }
    }
  }
  await send({kind:'state',id:'one',state:{...state,showToc:false}})
  assert.equal((await last('tocVisibility')).visible,false)
  // The body backdrop makes the page and diagram colors translucent and leaves the floating panels solid (46).
  await send({kind:'state',id:'one',state:{...state,theme:'ivory',backdrop:50}})
  assert.equal(await page.evaluate(()=>getComputedStyle(document.body).backgroundColor),'color(srgb 0.980392 0.960784 0.913725 / 0.5)')
  assert.equal(await page.evaluate(()=>getComputedStyle(document.documentElement).getPropertyValue('--panel').trim()),'#fffcf4')
  assert.equal(await page.evaluate(()=>getComputedStyle(document.documentElement).getPropertyValue('--diagram').trim()),'color-mix(in srgb, #fffcf4 50%, transparent)')
  await send({kind:'state',id:'one',state:{...state,theme:'dark',backdrop:40}})
  assert.equal(await page.evaluate(()=>getComputedStyle(document.querySelector('.codebox')).backgroundColor),'color(srgb 0.0941176 0.12549 0.180392 / 0.4)')
  await send({kind:'state',id:'one',state})
  assert.equal(await page.evaluate(()=>getComputedStyle(document.body).backgroundColor),'rgb(255, 255, 255)')
  await page.locator('#reader .image [data-action=expand]').click()
  await page.click('#detail [data-step="1"]')
  assert.equal(await page.innerText('#detail [data-step="0"]'),'150%')
  await page.click('#closeDetail')
  await send({kind:'search',id:'one',query:'본문을 만들 때는 문서 내용',step:0})
  assert.equal((await last('results')).count,1)
  await send({kind:'search',id:'one',query:'설정',step:0})
  const count=(await last('results')).count
  assert.ok(count>1)
  await send({kind:'search',id:'one',query:'설정',step:-1})
  assert.equal((await last('results')).current,count)
  await send({kind:'search',id:'one',query:'설정',step:1})
  assert.equal((await last('results')).current,1)
  await open('two','# 제목\n\n![없는 그림](https://example.invalid/a.png)\n\n<script>window.bad=true</script>\n\n```mermaid\nflowchart TD\nA-->\n```\n\n마지막')
  await send({kind:'image',id:'one',index:0,image:{mime:'image/svg+xml',content:svg}})
  assert.equal(await page.locator('.image img').count(),0)
  await send({kind:'image',id:'two',index:0,image:null})
  assert.equal(await page.locator('.image.failed').count(),1)
  assert.equal(await page.locator('.diagram-error').count(),1)
  assert.equal(await page.locator('#reader > :last-child').innerText(),'마지막')
  assert.equal(await page.evaluate(()=>window.bad),undefined)
  const diagrams = [
    ['%% 주석\nerDiagram\n  AUTHOR ||--o{ BOOK : "저술"\n  BOOK {\n    int id PK\n    string title\n  }','BOOK','저술','title'],
    ['sequenceDiagram\n  Viewer->>Reader: 문서 열기\n  Reader-->>Viewer: 완료','문서 열기','완료'],
    ['classDiagram\n  Book <|-- Novel','Book','Novel'],
    ['stateDiagram-v2\n  [*] --> Ready\n  Ready --> Done','Ready','Done'],
    ['flowchart LR\n  A[파일] --> B[열기]','파일','열기']
  ]
  const fence = s=>'```mermaid\n'+s+'\n```'
  await open('diagrams',diagrams.map(([src])=>fence(src)).join('\n\n'))
  assert.equal((await last('complete')).diagrams,diagrams.length)
  assert.deepEqual(await page.locator('#reader .diagram img').evaluateAll(images=>images.map(i=>i.dataset.layout)),
    ['elk','dagre','elk','elk','elk'])
  for (const [index,[, ...labels]] of diagrams.entries()) {
    const svg = await page.locator('#reader .diagram img').nth(index).evaluate(img=>{
      const svg = new DOMParser().parseFromString(decodeURIComponent(img.src.split(',')[1]),'image/svg+xml')
      return {width:img.naturalWidth, height:img.naturalHeight,
        text:[...svg.querySelectorAll('text')].map(node=>node.textContent).join(' '),
        unsafe:!!svg.querySelector('script,foreignObject,image,a,[onload],[onclick]')}
    })
    assert.ok(svg.width>50 && svg.height>50 && !svg.unsafe)
    for (const label of labels) assert.ok(svg.text.includes(label),label+' missing in '+svg.text)
  }
  await page.locator('.diagram [data-action=source]').first().click()
  assert.equal(await page.locator('.diagram pre').first().isVisible(),true)
  await page.locator('.diagram [data-action=source]').first().click()
  await page.locator('.diagram [data-action=expand]').first().click()
  assert.equal(await page.locator('#detail .diagram img').isVisible(),true)
  await page.click('#closeDetail')
  await open('routing',fence('flowchart LR\nA-->B\nA-->C\nC-->D\nB-->D'))
  const diagram = page.locator('#reader .diagram')
  const edges = await diagram.locator('img').evaluate(img=>{
    const doc = new DOMParser().parseFromString(decodeURIComponent(img.src.split(',')[1]),'image/svg+xml')
    return [...doc.querySelectorAll('path.flowchart-link')].map(p=>p.getAttribute('d'))
  })
  assert.equal(edges.length,4)
  for (const edge of edges) {
    assert.match(edge,/^M[-0-9.,L]+$/)
    const points = edge.slice(1).split('L').map(p=>p.split(',').map(Number))
    for (let i=1;i<points.length;i++) {
      assert.ok(points[i][0]===points[i-1][0] || points[i][1]===points[i-1][1],edge)
    }
  }
  await diagram.locator('select').selectOption('Curved')
  await page.waitForSelector('#reader .diagram img[data-layout=dagre]')
  await diagram.locator('[data-action=expand]').click()
  await page.locator('#detail select').selectOption('Orthogonal')
  await page.waitForSelector('#detail img[data-layout=elk]')
  assert.equal(await diagram.locator('select').inputValue(),'Orthogonal')
  await page.click('#closeDetail')
  // A theme change redraws with that theme's colors and keeps the layout chosen for this diagram.
  for (const [theme,fill] of [['dark','#1d3a35'],['ivory','#f5ead3'],['light','#e9f5f1']]) {
    await send({kind:'state',id:'routing',state:{...state,theme}})
    await page.waitForSelector(`#reader .diagram img[data-theme=${theme}]`)
    const drawn = await diagram.locator('img').evaluate(img=>({layout:img.dataset.layout,
      svg:decodeURIComponent(img.src.split(',')[1])}))
    assert.equal(drawn.layout,'elk')
    assert.ok(drawn.svg.toLowerCase().includes(fill),theme)
    assert.equal(await diagram.locator('select').inputValue(),'Orthogonal')
  }
  await open('images',[
    '<img src="https://example.org/item?id=1&amp;v=2" alt="원격" width="50%" title="안내" onerror="window.bad=true">',
    '![로컬](C:\\문서 폴더\\그림(1).png)',
    '![URI](file:///C:/docs/example.png)',
    '![복사](https://example.org/item?id=1&v=2)'
  ].join('\n\n'))
  const assets = ()=>page.evaluate(()=>window.messages.filter(m=>m.id==='images' && m.kind==='asset'))
  assert.deepEqual((await assets()).map(m=>m.target),['C:\\문서 폴더\\그림(1).png','file:///C:/docs/example.png'])
  await page.getByText('모두 불러오기').first().click()
  assert.equal((await assets()).length,4)
  assert.equal((await assets())[2].target,'https://example.org/item?id=1&v=2')
  await send({kind:'image',id:'images',index:0,image:{mime:'image/svg+xml',content:svg}})
  await page.waitForSelector('.image img')
  assert.equal(await page.locator('.image img').evaluate(i=>i.style.width),'50%')
  await send({kind:'state',id:'images',state:{...state,webImages:false,localImages:false}})
  assert.equal(await page.locator('.image:visible').count(),0)
  await open('unsafe',['flowchart TD\nA-->B\nclick A "https://invalid.example"',
    '%%{init: {"securityLevel":"loose"}}%%\nflowchart LR\nA-->B',
    'erDiagram\n  A ||--o{ B : "<script>window.bad=true</script>"'].map(fence).join('\n\n'))
  assert.equal(await page.locator('.diagram-error').count(),3)
  assert.equal(await page.locator('.scratch').count(),0)
  const sample = ['# 표와 페이지 너비','본문','```text\nexample\n```',
    '| 항목 | 설명 | 기간 | 긴 값 |\n|---|---|---|---|\n| 예시 | 줄 바꿈이 필요한 여러 단어를 한 셀에 넣습니다. | 30분 | `'+
    'a'.repeat(130)+'` |'].join('\n\n')
  await open('layout',sample)
  for (const [theme,font,body,mono] of [['ivory','serif','Myeongjo','Consolas'],['dark','system','Malgun Gothic','Cascadia Mono'],['light','sans','Pretendard','JetBrains']]) {
    await send({kind:'state',id:'layout',state:{...state,theme,profile:{...state.profile,font,mono}}})
    assert.equal(await page.getAttribute('html','data-theme'),theme)
    const firstFont=selector=>page.locator(selector).evaluate(el=>getComputedStyle(el).fontFamily.split(',')[0].replaceAll('"',''))
    assert.equal(await firstFont('#reader > p'),body)
    assert.equal(await firstFont('pre code'),mono)
  }
  const layout = (style,width,fullWidth=false,showToc=false,focus=false)=>send({kind:'state',id:'layout',
    state:{...state,style,showToc,focus,profile:{...state.profile,width,fullWidth}}})
  for(const style of 'ABCDEF') {
    await page.setViewportSize({width:1600,height:820})
    for(const width of [480,1160]) {
      await layout(style,width)
      const sizes = await page.evaluate(()=>['#reader','#reader > p','.tablebox','.codebox'].map(s=>document.querySelector(s).offsetWidth))
      assert.equal(sizes[0],width)
      assert.equal(sizes[1],sizes[2])
      assert.equal(sizes[1],sizes[3])
    }
    await layout(style,480,true)
    assert.ok((await page.locator('#reader').boundingBox()).width>1300)
    await layout(style,800,false,true)
    assert.equal(await page.isVisible('#toc'),true)
    await page.click('#tocClose')
    assert.equal((await last('toggle')).option,'toc')
    await layout(style,800)
    assert.equal(await page.isVisible('#toc'),false)
    for(const width of [1600,420]){
      await page.setViewportSize({width,height:820})
      assert.ok(await page.locator('.pan').evaluate(el=>el.scrollWidth<=el.clientWidth+1),style+' '+width+' table overflow')
      assert.ok(await page.locator('td code').evaluate(el=>el.getClientRects().length>1))
    }
  }
  await page.setViewportSize({width:1320,height:820})
  await layout('B',800,false,true,true)
  assert.equal((await last('tocVisibility')).visible,true)
  assert.equal(await page.isVisible('#progress'),false)
  const toggles = () => page.evaluate(()=>window.messages.filter(m=>m.kind==='toggle' && m.option==='toc').length)
  const beforeClose = await toggles()
  await page.click('#tocClose')
  assert.equal(await toggles(),beforeClose+1)
  await layout('B',800,false,false,true)
  assert.equal((await last('tocVisibility')).visible,false)
  await send({kind:'toc',id:'layout'})
  assert.equal(await toggles(),beforeClose+2)
  await layout('B',800,false,true)
  assert.equal((await last('tocVisibility')).visible,true)
  const lines = Array.from({length:90},(_,i)=>'row '+i)
  const table = lines.map(row=>'|'+row+'|셀|').join('\n')
  await open('long',['# 제목','[두 번째 제목](#제목-1)','```text\n'+lines.join('\n')+'\n```',
    '# 제목','|항목|값|\n|---|---|\n'+table].join('\n\n'))
  await page.setViewportSize({width:1320,height:820})
  await page.locator('a[data-target]').click()
  assert.equal(await page.getAttribute('#contents > :nth-child(2)','aria-current'),'location')
  for (const selector of ['.line[data-row="40"]','tbody tr:nth-child(40)']) {
    const anchor = page.locator(selector)
    await anchor.evaluate(node=>window.scrollBy(0,node.getBoundingClientRect().top+5))
    const top = ()=>anchor.evaluate(node=>node.getBoundingClientRect().top)
    const initial = await top()
    for (const [i,style] of Array.from('ABCDEF').entries()) {
      const profile = {...state.profile,code:13+i,size:15+i,width:660+i*40}
      await send({kind:'state',id:'long',state:{...state,style,profile,showToc:'BDF'.includes(style)}})
      await page.evaluate(async ()=>{
        await document.fonts.ready
        await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))
      })
      assert.ok(Math.abs(await top()-initial)<2,style+' '+selector+' moved')
    }
  }
  const paragraphs = lines.map((_,i)=>'읽기 문단 '+i).join('\n\n')
  const repeated = '# 첫 부분\n\n[다음 문서](읽기%20예제.md#설정)\n\n## 같은 제목\n\n'+paragraphs+
    '\n\n## 같은 제목\n\n'+paragraphs
  await open('first',repeated)
  await page.locator('a[data-target]').click()
  assert.equal(decodeURI((await last('link')).target),'읽기 예제.md#설정')
  const anchor = page.getByText('읽기 문단 42',{exact:true}).last()
  const top = ()=>anchor.evaluate(node=>node.getBoundingClientRect().top)
  await anchor.evaluate(node=>scrollBy(0,node.getBoundingClientRect().top+6))
  const at = await top()
  const replacement = ('새로 삽입한 문단\n\n'.repeat(10)+repeated).replaceAll('읽기 문단 24','중간에 추가\n\n읽기 문단 24')
  await open('saved',replacement,{reload:true,automatic:true})
  assert.ok(Math.abs(await top()-at)<2,'duplicate heading and inserted paragraphs')
  const mark = (await last('displayed')).mark
  assert.equal(mark.edge,'block')
  await send({kind:'search',id:'saved',query:'읽기 문단',step:0,preservePosition:true})
  assert.ok(Math.abs(await top()-at)<2,'search must not reset position on refresh')
  await send({kind:'open',id:'incomplete',state,automatic:true,reload:true,document:{filename:'test.md',markdown:'```java\nopen'}})
  assert.equal((await last('error')).id,'incomplete')
  assert.ok(Math.abs(await top()-at)<2,'invalid update discarded')
  await open('linked',repeated,{fragment:'같은-제목-1'})
  assert.equal(await page.getAttribute('#contents > :nth-child(3)','aria-current'),'location')
  await open('return',replacement,{mark})
  assert.ok(Math.abs(await top()-at)<2,'reopen')
  await page.evaluate(()=>scrollTo(0,0))
  await send({kind:'restore',id:'return',mark})
  assert.ok(Math.abs(await top()-at)<2,'back')
  const wrapping = lines.map((_,i)=>'창 너비를 바꿔도 읽던 문장을 유지합니다. '.repeat(5)+i)
  await open('resize','# 문단 위치\n\n'+wrapping.join('\n\n'))
  const paragraph=page.locator('#reader > p').nth(40)
  await paragraph.evaluate(el=>el.scrollIntoView())
  await page.waitForFunction(()=>window.messages.some(m=>m.kind==='position' && m.id==='resize' && m.mark.index===41))
  for (const width of [460,1320]) {
    await page.setViewportSize({width,height:640})
    await page.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))))
    assert.ok(Math.abs(await paragraph.evaluate(el=>el.getBoundingClientRect().top))<2,'reading position at '+width)
  }
  const code = rows=>'# 소스\n\n```js\n'+rows.join('\n')+'\n```'
  await open('code',code(lines))
  const target = page.locator('.line').filter({hasText:'row 48'})
  await target.evaluate(node=>scrollBy(0,node.getBoundingClientRect().top+4))
  await open('code-updated',code(['new line',...lines]),{reload:true,automatic:true})
  assert.ok(Math.abs(await target.evaluate(node=>node.getBoundingClientRect().top)+4)<2,'code line after insertion')
  await open('empty','')
  assert.match(await page.locator('#reader').evaluate(el=>getComputedStyle(el,'::before').content),/빈 문서/)
  await send({kind:'state',id:'empty',state:{...state,focus:true,showToc:true}})
  await send({kind:'toc',id:'empty'})
  assert.equal(await page.isVisible('#toc'),false)
  assert.equal((await last('tocVisibility')).visible,false)
  assert.deepEqual(errors,[])
  console.log('Desktop renderer passed: 18 layouts, normal/focus left/right outline, themes, fonts, images, diagrams and their theme colors, search, keys, links, history, reload, code/table position, stale messages, empty and unsafe inputs')
} finally { await browser.close() }
