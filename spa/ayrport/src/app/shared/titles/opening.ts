/** The most letters that the first screen of a phone has room for. */
const ROOM = 130;

/** The first sentences of a description, as many as the first screen of a phone has room for. */
export function opening(description: string): string {
  const text = description.trim();
  if (text.length <= ROOM) return text;
  const sentences = text.match(/[^.!?…]+[.!?…]+["”’)]*\s*|[^.!?…]+$/g) ?? [text];
  let said = '';
  for (const sentence of sentences) {
    if (said && said.length + sentence.trimEnd().length > ROOM) break;
    said += sentence;
  }
  said = said.trim();
  return said.length <= ROOM * 1.5 ? said : said.slice(0, ROOM).replace(/\s+\S*$/, '') + '…';
}
