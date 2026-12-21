const concepts = [
  ['리본 M', '접은 리본으로 M을 만들고 같은 파란 띠에 MD를 새겼습니다. 작업 표시줄에서 찾기 쉽고 확장자를 숨겨도 파일 형식이 잘 보입니다.'],
  ['한 줄 강조', '긴 글에서 읽던 줄을 형광펜으로 짚었습니다. 파일의 기울어진 띠는 비슷한 흰 문서가 모인 폴더에서 눈에 띕니다.'],
  ['읽는 눈', '눈 아래 선을 펼친 책장으로 그렸습니다. 파일에는 책장과 Markdown 기호를 남겨 읽기 도구와 문서를 구분했습니다.'],
  ['달빛 서재', '책 위로 달이 뜬 장면을 담았습니다. 파일에도 짙은 보라색을 써서 흰 종이 아이콘이 많은 폴더에서 쉽게 찾을 수 있습니다.'],
  ['붉은 책갈피', '다시 열면 읽던 곳으로 돌아가는 기능에서 따왔습니다. 미색 종이와 명조체의 Md가 종이책 표지처럼 보입니다.'],
  ['겹친 창', '여러 문서를 펼쳐 놓고 오가는 모습을 반투명 창으로 그렸습니다. 파일에는 같은 보라색 창 위에 Markdown 기호를 넣었습니다.'],
  ['독서 안경', '안경을 읽기의 상징으로 삼고 파일에는 확장자 그대로 .md를 적었습니다. 작은 크기에서는 주황색 안경다리와 점이 단서가 됩니다.'],
  ['책등과 색인', '나란히 꽂은 책 세 권의 색을 문서 옆 색인에 옮겼습니다. 목차를 따라 기술 자료를 찾아 읽는 용도와 잘 어울립니다.'],
  ['인용 한마디', '대화창처럼 글을 읽는 기본 스타일에서 따왔습니다. 앱은 말풍선으로, 파일은 인용문이 실린 종이로 표현했습니다.'],
  ['책 읽는 여우', '귀가 뾰족한 여우 얼굴을 앱의 상징으로 삼았습니다. 파일에서는 같은 여우가 MD 문서를 들고 있어 두 용도를 구분할 수 있습니다.'],
  ['플루언트 블루', '청록색과 파란색이 곡선을 따라 이어집니다. 06번의 푸른 계열을 유지하면서 창이 겹치는 경계는 부드러운 그림자로 정리했습니다.'],
  ['리퀴드 글라스', '투명한 창 가장자리에 반사광을 넣었습니다. 뒤쪽 색이 비치는 앞면 위에 짙은 남색으로 글줄과 기호를 그렸습니다.'],
  ['모노 잉크', '검은 면과 흰 여백으로 창을 구분했습니다. 파일에서는 바탕을 흰색으로 뒤집어 앱과 문서의 차이를 강조했습니다.'],
  ['오로라', '창의 한쪽에는 따뜻한 빛이, 반대쪽에는 푸른 빛이 번집니다. 짙은 자주색 문서 위에서 배지의 색이 두드러집니다.'],
  ['백자', '흰 도자기처럼 빛을 받는 곡면에 청색 글줄을 올렸습니다. 파일의 흰 배지에도 같은 색으로 Markdown 기호를 넣었습니다.'],
  ['종이 공예', '색지를 오려 포갠 느낌으로 종이 결과 짧은 그림자를 넣었습니다. 32px 이하에서는 종이 결을 숨겨 글줄을 살렸습니다.'],
  ['프리즘', '빛의 각도에 따라 무지갯빛을 띠는 필름을 표현했습니다. 반사광 위에서도 글줄이 보이도록 짙은 잉크색을 썼습니다.'],
  ['팝 라인', '보라색과 연두색 면에 굵고 짙은 윤곽선을 둘렀습니다. 배지 아래에도 선명한 그림자를 더해 작은 크기에서 형태가 또렷합니다.'],
  ['소프트 클레이', '말랑한 점토를 쌓은 듯 가장자리를 둥글게 음영 처리했습니다. 글줄과 기호에도 작은 그림자를 넣어 표면 위로 솟아 보입니다.'],
  ['야간 조명', '짙은 남색 판 위에서 청록색 글줄이 빛납니다. 32px 이하에서는 빛 번짐을 줄이고 창의 외곽과 글줄을 선명하게 남겼습니다.'],
].map(([name, idea], index) => {
  const id = String(index + 1).padStart(2, '0')
  const group = index < 10 ? 'all' : 'layers'
  return { id, name, idea, group, src: group === 'layers' ? 'layers/' + id : id }
})

const el = id => document.getElementById(id)
const dialog = document.querySelector('dialog')
const heart = '<svg aria-hidden="true"><use href="#heart"/></svg>'
const saved = location.hash.slice(1).split(',')
const selected = new Set(concepts.filter(item => saved.includes(item.id)))
const original = concepts.find(item => item.id === '06')
let active = saved.includes('first') ? 'all' : 'layers'
let previous = active
let current

function picture(item, kind, pixels) {
  const size = pixels ? `width="${pixels}" height="${pixels}"` : ''
  return `<img src="${item.src}-${kind}.svg" alt="" ${size}>`
}

function pair(item, links = false) {
  return ['app', 'file'].map(kind => {
    const label = kind === 'app' ? '앱' : '.md 파일'
    const preview = `${picture(item, kind)}<span>${label}</span>`
    return links
      ? `<a href="${item.src}-${kind}.svg" target="_blank" rel="noopener" title="새 탭에서 SVG 열기">${preview}</a>`
      : `<span>${preview}</span>`
  }).join('')
}

function example(item) {
  return `<span class="usage">
    <span><span class="stage"><span class="task">${picture(item, 'app', 24)}</span></span>작업 표시줄</span>
    <span><span class="stage">${picture(item, 'file', 96)}</span>README.md</span>
  </span>`
}

function setHeart(button, item) {
  const picked = selected.has(item)
  button.setAttribute('aria-pressed', picked)
  button.setAttribute('aria-label', `${item.id} ${item.name} 후보`)
  button.title = picked ? '후보에서 빼기' : '후보에 담기'
}

const cards = concepts.map(item => {
  const card = document.createElement('article')
  card.innerHTML = `
    <button class="open" aria-haspopup="dialog" aria-label="${item.id} ${item.name} 확대">
      <span class="heading"><b>${item.id}</b>${item.name}</span>
      <span class="pair">${pair(item)}</span>
      ${example(item)}
    </button>
    <button class="icon heart">${heart}</button>`
  card.querySelector('.open').onclick = () => {
    show(item)
    dialog.showModal()
  }
  card.querySelector('.heart').onclick = () => toggle(item)
  el('grid').append(card)
  return { card, item }
})

function filter(group) {
  active = group
  if (group !== 'shortlist') previous = group
  for (const id of ['layers', 'all', 'shortlist']) {
    el(id).setAttribute('aria-pressed', id === active)
  }
  el('title').textContent = {layers: '겹친 창의 열 가지 스타일', all: '첫 아이콘 시안', shortlist: '고른 후보'}[group]
  el('intro').textContent = '왼쪽은 앱, 오른쪽은 탐색기의 Markdown 파일입니다. ' +
    (group === 'layers' ? '세트를 누르면 원본 06번과 비교할 수 있습니다.' : '세트를 누르면 크기별로 볼 수 있습니다.')
  el('count').textContent = selected.size
  el('empty').hidden = active !== 'shortlist' || selected.size > 0
  const items = visible()
  for (const {card, item} of cards) {
    card.hidden = !items.includes(item)
    setHeart(card.querySelector('.heart'), item)
  }
  const ids = concepts.filter(c => selected.has(c)).map(c => c.id)
  if (previous === 'all') ids.unshift('first')
  if (ids.join(',') !== location.hash.slice(1)) history.replaceState(null, '', '#' + ids.join(','))
}

function toggle(item) {
  if (!selected.delete(item)) selected.add(item)
  filter(active)
  if (!dialog.open) return
  if (active === 'shortlist' && !selected.has(item)) {
    if (selected.size) move(1)
    else dialog.close()
  } else show(item)
}

function visible() {
  return concepts.filter(c => active === 'shortlist' ? selected.has(c) : c.group === active)
}

function compare(enabled) {
  const comparing = enabled && current.group === 'layers'
  el('preview').classList.toggle('comparing', comparing)
  el('compare').hidden = current.group !== 'layers'
  el('compare').setAttribute('aria-pressed', comparing)
  el('compare').textContent = comparing ? '선택한 시안만 보기' : '원본 06번과 비교'
  el('large').dataset.caption = '시안 ' + current.id
}

function show(item) {
  current = item
  el('name').innerHTML = `<b>${item.id}</b>${item.name}`
  el('idea').textContent = item.idea
  el('large').innerHTML = pair(item, true)
  compare(el('compare').getAttribute('aria-pressed') === 'true')
  el('sizes').innerHTML = [16, 24, 32, 48, 96].map(px =>
    `<div><div>${picture(item, 'app', px)}${picture(item, 'file', px)}</div>${px}px</div>`
  ).join('')
  setHeart(el('pick'), item)
  const items = visible()
  el('position').textContent = `${items.indexOf(item) + 1} / ${items.length}`
  el('prev').disabled = el('next').disabled = items.length <= 1
}

function move(step) {
  const items = visible()
  const start = concepts.indexOf(current)
  for (let n = 1; n <= concepts.length; n++) {
    const target = concepts[(start + step * n + concepts.length) % concepts.length]
    if (items.includes(target)) return show(target)
  }
}

function theme(dark) {
  document.documentElement.classList.toggle('dark', dark)
  el('dark').setAttribute('aria-pressed', dark)
  el('light').setAttribute('aria-pressed', !dark)
  el('swap').innerHTML = `<svg><use href="#${dark ? 'sun' : 'moon'}"/></svg>`
  el('swap').setAttribute('aria-label', dark ? '밝은 배경' : '어두운 배경')
}

function view(examples) {
  el('grid').classList.toggle('examples', examples)
  el('examples').setAttribute('aria-pressed', examples)
  el('pairs').setAttribute('aria-pressed', !examples)
}

el('dark').onclick = () => theme(true)
el('light').onclick = () => theme(false)
el('swap').onclick = () => theme(!document.documentElement.classList.contains('dark'))
el('pairs').onclick = () => view(false)
el('examples').onclick = () => view(true)
el('layers').onclick = () => filter('layers')
el('all').onclick = () => filter('all')
el('showAll').onclick = () => filter(previous)
el('shortlist').onclick = () => filter('shortlist')
el('original').innerHTML = pair(original, true)
el('original').dataset.caption = '원본 06'
el('compare').onclick = () => compare(el('compare').getAttribute('aria-pressed') !== 'true')
el('pick').onclick = () => toggle(current)
el('prev').onclick = () => move(-1)
el('next').onclick = () => move(1)
el('dismiss').onclick = () => dialog.close()
dialog.onclick = event => { if (event.target === dialog) dialog.close() }
dialog.onkeydown = event => {
  if (event.key === 'ArrowLeft') move(-1)
  if (event.key === 'ArrowRight') move(1)
}
filter(active)
theme(false)
