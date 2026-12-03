type Segment =
  | { kind: 'text'; value: string }
  | { kind: 'formula'; value: string; display: boolean }
  | { kind: 'image'; index: number }

export function questionSegments(text: string): Segment[] {
  const result: Segment[] = []
  const tokens = /\[\[image:([0-9]+)\]\]|\\\$|\$\$((?:\\[\s\S]|[^\\$]|\$(?!\$))+?)\$\$|\$((?:\\[^\n]|[^\\$\n])+?)\$/g
  let end = 0
  for (const match of text.matchAll(tokens)) {
    if (match.index > end) result.push({ kind: 'text', value: text.slice(end, match.index) })
    if (match[1] !== undefined) result.push({ kind: 'image', index: Number(match[1]) - 1 })
    else if (match[0] === '\\$') result.push({ kind: 'text', value: '$' })
    else result.push({ kind: 'formula', value: match[2] ?? match[3]!, display: match[2] !== undefined })
    end = match.index + match[0].length
  }
  if (end < text.length) result.push({ kind: 'text', value: text.slice(end) })
  return result
}
