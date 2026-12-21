import { readFile } from 'node:fs/promises'

// The comparison document is personal. Its location stays in a file Git ignores.
export const sourcesFile = 'design/local/sources.txt'

export async function comparisonPaths() {
  let text
  try { text = await readFile(sourcesFile, 'utf8') }
  catch (error) {
    if (error.code !== 'ENOENT') throw error
    throw new Error(`${sourcesFile}에 비교할 Markdown과 SVG의 경로를 한 줄씩 적거나 두 경로를 인수로 지정하세요.`)
  }
  const paths = text.replace(/^\uFEFF/, '').split(/\r?\n/).map(line => line.trim()).filter(Boolean)
  if (paths.length !== 2 || !/\.md$/i.test(paths[0]) || !/\.svg$/i.test(paths[1])) {
    throw new Error(`${sourcesFile}에는 Markdown 경로와 SVG 경로를 순서대로 한 줄씩 적습니다.`)
  }
  return paths
}
