export async function copyText(text: string) {
  try {
    await navigator.clipboard.writeText(text)
  } catch {
    // Local files may lack clipboard permission. Use the active document or modal selection.
    const field = document.createElement('textarea')
    field.value = text
    field.style.cssText = 'position:fixed;left:0;top:0;opacity:0'
    const focused = document.activeElement
    ;(document.querySelector('dialog[open]') ?? document.body).append(field)
    field.select()
    const ok = document.execCommand('copy')
    field.remove()
    if (focused instanceof HTMLElement) focused.focus({ preventScroll: true })
    if (!ok) throw Error('복사 실패')
  }
}

export function configureDetail(dialog: HTMLDialogElement) {
  const sheet = dialog.querySelector<HTMLElement>('#sheet')!
  const content = dialog.querySelector<HTMLElement>('#enlarged')!
  const label = dialog.querySelector<HTMLElement>('#detailTitle')!
  const scale = dialog.querySelector<HTMLButtonElement>('[data-step="0"]')!
  let level = 100
  let before = 0
  function zoom(next: number) {
    level = Math.max(50, Math.min(300, next))
    content.style.zoom = String(level / 100)
    scale.textContent = level + '%'
    for (const button of dialog.querySelectorAll<HTMLButtonElement>('[data-step]')) {
      button.disabled = (button.dataset.step === '-1' && level === 50) || (button.dataset.step === '1' && level === 300)
    }
  }
  dialog.addEventListener('click', e => {
    const target = e.target as HTMLElement
    const step = target.closest<HTMLElement>('[data-step]')?.dataset.step
    if (step != null) zoom(+step ? level + Number(step) * 25 : 100)
    if (target === dialog || target.closest('#closeDetail')) dialog.close()
  })
  dialog.addEventListener('close', () => {
    content.replaceChildren()
    document.documentElement.classList.remove('enlarging')
    window.scrollTo(0, before)
  })
  return (box: HTMLElement) => {
    before = window.scrollY
    const copy = box.cloneNode(true) as HTMLElement
    copy.querySelectorAll('[data-action=expand],.zoom').forEach(el => el.remove())
    const select = copy.querySelector("select")
    if (select) select.value = box.querySelector("select")!.value
    copy.querySelector(".image-tools")?.remove()
    content.replaceChildren(copy)
    label.textContent = copy.querySelector('b')?.textContent ?? (copy.querySelector('table') ? '표' : '그래프')
    document.documentElement.classList.add('enlarging')
    dialog.showModal()
    zoom(125)
    sheet.scrollTo(0, 0)
  }
}
