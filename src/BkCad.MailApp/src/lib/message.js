/**
 * Message helpers shared by the mailbox listing and the reader: message-id
 * parsing for reply headers, and spotting the quoted copy at the end of a
 * reply for the list's preview line.
 */

// RFC 5322 writes every id in angle brackets, so matching them is also what
// rejects a malformed header rather than letting half of one into the map.
const MSG_ID = /<[^<>\s]+>/g;

export const parseMessageId = (headers) =>
  (headers?.get('message-id') || '').match(MSG_ID)?.[0] ?? '';

/**
 * Every id this message answers: the `References` chain plus `In-Reply-To`,
 * which is usually the last of them and occasionally the only one there is.
 */
export const parseReferences = (headers) => {
  const chain = `${headers?.get('references') || ''} ${headers?.get('in-reply-to') || ''}`;
  return [...new Set(chain.match(MSG_ID) ?? [])];
};

// -- the quoted copy at the end of a reply --------------------------------------

/**
 * The line that introduces a quoted copy -- "On Tuesday, Jane wrote:" -- in
 * English and in the languages the common clients localise it to: German,
 * Dutch, the Nordic languages, French, Spanish, Portuguese and Italian. It
 * opens with the word those clients open it with and ends with the verb and
 * the colon the quote hangs off. `INTRODUCES` is the loose form, the verb and
 * the colon alone, for a line read on its own.
 */
const VERB = '(?:wrote|schrieb|schreef|skrev|a écrit|escribió|escreveu|ha scritto)';
const INTRODUCTION = new RegExp(`^\\s*(?:On|Am|Op|Den|Le|El|Em|Il)\\b[\\s\\S]*\\b${VERB}[^:]*:\\s*$`, 'i');
const INTRODUCES = new RegExp(`\\b${VERB}[^:]*:\\s*$`, 'i');

// The blank line between a message and the quote below it is separation
// rather than part of either, so neither half keeps it.
const cut = (lines, at) => ({
  text: lines.slice(0, at).join('\n').replace(/\s+$/, ''),
  quoted: lines.slice(at).join('\n').replace(/^\n+/, '').replace(/\s+$/, ''),
});

/**
 * Split off the copy of the previous message that a reply carries at the end
 * of itself, so the list's preview line shows what was written rather than
 * running straight into "On Wednesday, Tom wrote: > ...".
 *
 * Only a trailing block is taken, and only when there is a message left in
 * front of it -- a message that is nothing but a quote is shown whole, because
 * hiding it would leave nothing at all.
 */
export function splitQuotedTail(text = '') {
  const whole = String(text);
  const lines = whole.split('\n');

  // Outlook and Exchange fence the quoted copy off with a rule rather than
  // quoting its lines, so nothing below is marked as quoted at all.
  const fence = lines.findIndex((line) =>
    /^\s*(-{2,}\s*original message\s*-{2,}|_{10,})\s*$/i.test(line));
  if (fence > 0) {
    const split = cut(lines, fence);
    if (split.text.trim()) return split;
  }

  let end = lines.length;
  while (end > 0 && !lines[end - 1].trim()) end--;
  let start = end;
  let quoted = 0;
  while (start > 0) {
    const line = lines[start - 1];
    if (/^\s*>/.test(line)) {
      quoted++;
      start--;
      continue;
    }
    // A blank line inside the quote is part of it; one below the message is
    // not, which is why the count has to have started.
    if (!line.trim() && quoted) {
      start--;
      continue;
    }
    break;
  }
  // One quoted line is as likely to be a quotation the writer meant as it is
  // to be a copy of the message above.
  if (quoted < 2) return { text: whole, quoted: '' };
  // "On Tuesday, Jane wrote:" introduces the quote rather than being part of
  // what was written, and goes with it. Gmail wraps that line at 76 columns
  // -- the date and the name on one line, "wrote:" on the next -- and read
  // one line at a time, the date and the name were left dangling as the last
  // line of the message. So up to three lines above the quote, with no blank
  // line among them, are read together, and the longest run that reads as an
  // introduction is taken.
  let intro = 0;
  for (let take = 1; take <= 3 && start - take >= 0; take++) {
    const block = lines.slice(start - take, start);
    if (!block[0].trim()) break;
    const joined = block.join(' ');
    if (INTRODUCTION.test(joined)) intro = take;
    else if (take === 1 && INTRODUCES.test(joined)) intro = 1;
  }
  start -= intro;

  const split = cut(lines, start);
  return split.text.trim() ? split : { text: whole, quoted: '' };
}
