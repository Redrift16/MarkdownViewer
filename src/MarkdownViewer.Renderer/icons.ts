const paths = {
  list: 'M9 6h12M9 12h12M9 18h12M3 6h1M3 12h1M3 18h1',
  sliders: 'M3 7h3m5 0h10M3 17h10m5 0h3M11 7a2.5 2.5 0 1 1-5 0 2.5 2.5 0 1 1 5 0ZM18 17a2.5 2.5 0 1 1-5 0 2.5 2.5 0 1 1 5 0Z',
  focus: 'M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5',
  exit: 'M4 9h5V4m11 5h-5V4M9 20v-5H4m11 5v-5h5',
  expand: 'M14 4h6v6m0-6-6.5 6.5M4 14v6h6m-6 0 6.5-6.5',
  x: 'M6 6l12 12M6 18 18 6',
  down: 'M6 9l6 6 6-6', up: 'M6 15l6-6 6 6', right:'M9 6l6 6-6 6',
  file: 'M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9zM14 3v6h6M8 13h8M8 17h5',
  plus: 'M5 12h14M12 5v14', minus: 'M5 12h14',
  sun: 'M16 12a4 4 0 1 1-8 0 4 4 0 1 1 8 0ZM12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5',
  moon: 'M21 14a9 9 0 0 1-11-11A9.1 9.1 0 1 0 21 14Z',
  book: 'M12 6Q7 3 2 5v14q5-2 10 1 5-3 10-1V5q-5-2-10 1v14',
  reset: 'M4 4v6h6M4 10a8.5 8.5 0 1 1 1 7',
  copy: 'M10 8h9a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-9a2 2 0 0 1-2-2v-9a2 2 0 0 1 2-2ZM15 5a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2',
  wrap:'M3 6h18M3 12h14a3 3 0 1 1 0 6h-5m2-2-2 2 2 2M3 18h4',
  numbers:'M10 6h11M10 12h11M10 18h11M3 5l1-1v4m-1 3q2-2 2 0l-2 2h2m-2 3h2l-1 2q2 1-1 2',
  code:'M7 7l-5 5 5 5M17 7l5 5-5 5M14 4l-4 16',
  graph:'M3 18V8m6 10V4m6 14v-7m6 7V6',
}
export type Icon = keyof typeof paths
export function icon(name: Icon) {
  return `<svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linejoin="round" stroke-linecap="round"><path d="${paths[name]}"/></svg>`
}
export function button(name: Icon, title: string, text = '') {
  return `<button type="button" data-action="${name}" aria-label="${title}" title="${title}">${icon(name)}${text}</button>`
}
