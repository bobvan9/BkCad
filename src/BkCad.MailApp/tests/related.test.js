import { describe, it, expect, vi } from 'vitest';
import {
  draftRelatedRecord, findRelated, normalizeMessageId, normalizeSubject, readRelatedMeta,
  referenceIds, relatedKey, subjectPrefixes,
} from '../src/lib/related.js';
import { draftToMessage } from '../src/lib/drafts.js';

const person = (name, email) => ({ name, email });

const record = (over = {}) => ({
  key: over.key,
  box: over.box ?? 'inbox',
  name: over.name ?? String(over.key ?? '').split(':')[1] ?? '',
  path: over.path ?? null,
  day: over.day ?? null,
  size: 100,
  modified: over.modified,
  subject: over.subject ?? '',
  from: over.from ?? null,
  to: over.to ?? [],
  cc: over.cc ?? [],
  snippet: over.snippet ?? '',
  date: over.date ?? null,
  timestamp: over.timestamp ?? 0,
  orderKey: over.orderKey ?? '',
  messageId: over.messageId ?? '',
  references: over.references ?? [],
  inReplyTo: over.inReplyTo ?? '',
  draft: null,
  message: over.message ?? null,
});

describe('subject and message-id normalisation', () => {
  it('strips repeated English and Chinese prefixes, keeping the kinds it saw', () => {
    expect(subjectPrefixes('Re: Fwd: RE[2]:   周四  评审 ')).toEqual({
      rest: '周四  评审', reply: true, forward: true,
    });
    expect(subjectPrefixes('答复： Fwd[1]:  Q3 report')).toEqual({
      rest: 'Q3 report', reply: true, forward: true,
    });
    expect(subjectPrefixes('Fw: hello')).toEqual({ rest: 'hello', reply: false, forward: true });
    expect(subjectPrefixes('转发：周报')).toEqual({ rest: '周报', reply: false, forward: true });
    expect(subjectPrefixes('')).toEqual({ rest: '', reply: false, forward: false });
    expect(subjectPrefixes('   ')).toEqual({ rest: '', reply: false, forward: false });
  });

  it('normalises whitespace, case, width and repeated prefixes', () => {
    expect(normalizeSubject('Re:  Fwd: RE[2]:  Thursday   Walkthrough '))
      .toBe('thursday walkthrough');
    expect(normalizeSubject('回复： 关于  报价')).toBe('关于 报价');
    expect(normalizeSubject('  Re:   ')).toBe('');
    expect(normalizeSubject('')).toBe('');
  });

  it('reads one message id or every referenced id, without brackets, lowercased', () => {
    expect(normalizeMessageId('<ABC@Example.COM>')).toBe('abc@example.com');
    expect(normalizeMessageId(['<A@x>', '<B@x>'])).toBe('a@x');
    expect(normalizeMessageId('  C@x  ')).toBe('c@x');
    expect(normalizeMessageId('')).toBe('');

    expect(referenceIds(' <A@x> <B@x> <a@x> ')).toEqual(['a@x', 'b@x']);
    expect(referenceIds(['<A@x>', '<B@x>'])).toEqual(['a@x', 'b@x']);
    expect(referenceIds('a@x, b@x')).toEqual(['a@x', 'b@x']);
    expect(referenceIds('')).toEqual([]);
  });

  it('names a message the same way wherever it lives', () => {
    expect(relatedKey({ box: 'inbox', name: 'm1', path: '/a/m1' })).toBe('inbox:m1');
    expect(relatedKey({ box: 'drafts', name: 'd1' })).toBe('drafts:d1');
    expect(relatedKey({ box: 'inbox', path: '/a/m1' })).toBe('inbox:/a/m1');
  });
});

describe('finding a conversation by headers', () => {
  const a = record({
    key: 'inbox:a', subject: 'Kickoff', messageId: '<a@x>', timestamp: 100,
    from: person('Alice', 'alice@x'), to: [person('Me', 'me@x')],
  });
  const b = record({
    key: 'sent:b', subject: 'Re: Kickoff', messageId: '<b@x>', references: ['<a@x>'],
    timestamp: 200, from: person('Me', 'me@x'), to: [person('Alice', 'alice@x')],
  });
  const c = record({
    key: 'inbox:c', subject: 'Re: Kickoff', messageId: '<c@x>', references: ['<b@x>'],
    timestamp: 300, from: person('Alice', 'alice@x'), to: [person('Me', 'me@x')],
  });
  const d = record({
    key: 'inbox:d', subject: 'Re: Kickoff', messageId: '<d@x>', inReplyTo: '<c@x>',
    timestamp: 400, from: person('Tom', 'tom@x'), to: [person('Me', 'me@x')],
  });

  it('links forwards, replies and reverse references however the list is ordered', () => {
    const fromMiddle = findRelated(c, [a, b, d]);
    expect(fromMiddle.map((item) => item.key)).toEqual(['inbox:d', 'inbox:c', 'sent:b', 'inbox:a']);
    expect(fromMiddle.map((item) => item.relation)).toEqual(['reply', 'reply', 'reply', null]);
    expect(fromMiddle.map((item) => item.current)).toEqual([false, true, false, false]);
    expect(fromMiddle.every((item) => item.via === 'headers')).toBe(true);

    const fromRoot = findRelated(a, [d, c, b]);
    expect(fromRoot.map((item) => item.key)).toEqual(['inbox:d', 'inbox:c', 'sent:b', 'inbox:a']);
    expect(fromRoot.find((item) => item.key === 'inbox:a').current).toBe(true);
  });

  it('links through a subject change and keeps the current message even when absent', () => {
    const changed = record({
      key: 'inbox:changed', subject: 'Completely different', messageId: '<e@x>',
      references: ['<d@x>'], timestamp: 500,
    });
    const items = findRelated(c, [a, changed, b, d]);
    expect(items.map((item) => item.key))
      .toEqual(['inbox:changed', 'inbox:d', 'inbox:c', 'sent:b', 'inbox:a']);
    expect(items[0].relation).toBe('reply');

    const trashCurrent = { ...d, box: 'trash', key: 'trash:d' };
    const withTrash = findRelated(trashCurrent, [a, b, c]);
    expect(withTrash.map((item) => item.key)).toEqual(['trash:d', 'inbox:c', 'sent:b', 'inbox:a']);
    expect(withTrash[0].current).toBe(true);
  });

  it('joins siblings that only share a parent id no message carries, and duplicate ids', () => {
    const p1 = record({ key: 'inbox:p1', subject: 'Question', references: ['<missing@x>'], timestamp: 1 });
    const p2 = record({ key: 'inbox:p2', subject: 'Another', references: ['<MISSING@X>'], timestamp: 2 });
    expect(findRelated(p1, [p2]).map((item) => item.key)).toEqual(['inbox:p2', 'inbox:p1']);
    expect(findRelated(p1, [p2]).map((item) => item.relation)).toEqual(['reply', 'reply']);

    const dup1 = record({ key: 'inbox:dup1', messageId: '<dup@x>', subject: 'One', timestamp: 1 });
    const dup2 = record({ key: 'inbox:dup2', messageId: 'dup@x', subject: 'Two', timestamp: 2 });
    expect(findRelated(dup1, [dup2]).map((item) => item.key)).toEqual(['inbox:dup2', 'inbox:dup1']);
  });

  it('returns nothing for a missing message and handles a lone message', () => {
    expect(findRelated(null, [a])).toEqual([]);
    expect(findRelated({ ...a, key: null }, [a])).toEqual([]);
    expect(findRelated(a, []).map((item) => item.key)).toEqual(['inbox:a']);
  });
});

describe('finding a conversation by subject and participants', () => {
  const own = 'me@own.example';
  const current = record({
    key: 'inbox:cur', subject: 'Re: Project Plan',
    from: person('Alice', 'alice@x'), to: [person('Me', own)], timestamp: 500,
  });
  const original = record({
    key: 'inbox:orig', subject: 'Project Plan',
    from: person('Bob', 'bob@x'), to: [person('Alice', 'alice@x')], timestamp: 100,
  });
  const sent = record({
    key: 'sent:s', subject: 'RE: project   plan',
    from: person('Me', own), to: [person('Alice', 'alice@x')], timestamp: 400,
  });
  const forward = record({
    key: 'inbox:fwd', subject: 'Fwd: Project Plan',
    from: person('Alice', 'alice@x'), to: [person('Me', own)], timestamp: 300,
  });
  const ccOverlap = record({
    key: 'inbox:cc', subject: 'Project Plan',
    from: person('Carol', 'carol@x'), to: [person('Me', own)],
    cc: [person('Alice', 'alice@x')], timestamp: 250,
  });
  const stranger = record({
    key: 'inbox:stranger', subject: 'Re: Project Plan',
    from: person('Mallory', 'mallory@x'), to: [person('Me', own)], timestamp: 600,
  });
  const emptySubject = record({
    key: 'inbox:empty', subject: '',
    from: person('Alice', 'alice@x'), to: [person('Me', own)], timestamp: 700,
  });

  it('needs the same normalised subject and at least one shared participant', () => {
    const items = findRelated(
      current,
      [original, sent, forward, ccOverlap, stranger, emptySubject],
      { ownAddresses: [own] },
    );
    expect(items.map((item) => item.key)).toEqual([
      'inbox:cur', 'sent:s', 'inbox:fwd', 'inbox:cc', 'inbox:orig',
    ]);
    const byKey = new Map(items.map((item) => [item.key, item]));
    expect(byKey.get('inbox:cur').relation).toBe('reply');
    expect(byKey.get('inbox:cur').via).toBe('headers');
    for (const key of ['inbox:fwd', 'inbox:cc', 'inbox:orig', 'sent:s']) {
      expect(byKey.get(key).relation).toBe('sameSubject');
      expect(byKey.get(key).via).toBe('subject');
    }
  });

  it('keeps expanding through bridging participants until nothing else joins', () => {
    const bridge = record({
      key: 'inbox:bridge', subject: 'Re: Plan',
      from: person('Alice', 'alice@x'), to: [person('Me', own), person('Bob', 'bob@x')],
      timestamp: 200,
    });
    const throughBridge = record({
      key: 'inbox:third', subject: 'Plan',
      from: person('Bob', 'bob@x'), to: [person('Me', own)], timestamp: 150,
    });
    const base = record({
      key: 'inbox:base', subject: 'Plan',
      from: person('Alice', 'alice@x'), to: [person('Me', own)], timestamp: 100,
    });
    const items = findRelated(base, [throughBridge, bridge], { ownAddresses: [own] });
    expect(items.map((item) => item.key)).toEqual(['inbox:bridge', 'inbox:third', 'inbox:base']);
    expect(items.find((item) => item.key === 'inbox:base').via).toBe('headers');
    expect(items.filter((item) => item.key !== 'inbox:base').every((item) => item.via === 'subject'))
      .toBe(true);
  });

  it('still links a message to itself when only own addresses are involved', () => {
    const selfSent = record({
      key: 'sent:self', subject: 'Reminder',
      from: person('Me', own), to: [person('Me', own)], timestamp: 200,
    });
    const selfReceived = record({
      key: 'inbox:self', subject: 'Re: Reminder',
      from: person('Me', own), to: [person('Me', own)], timestamp: 100,
    });
    const outsider = record({
      key: 'inbox:out', subject: 'Reminder',
      from: person('Bob', 'bob@x'), to: [person('Me', own)], timestamp: 150,
    });
    expect(findRelated(selfReceived, [selfSent, outsider], { ownAddresses: [own] })
      .map((item) => item.key)).toEqual(['sent:self', 'inbox:self']);

    const mixedCandidate = record({
      key: 'inbox:mixed', subject: 'Re: Project Plan',
      from: person('Me', own), to: [person('Me', own)], timestamp: 50,
    });
    expect(findRelated(current, [mixedCandidate], { ownAddresses: [own] })
      .map((item) => item.key)).toEqual(['inbox:cur']);
  });

  it('does not fall back on an empty subject', () => {
    const first = record({
      key: 'inbox:e1', subject: '', from: person('Alice', 'alice@x'),
      to: [person('Me', own)], timestamp: 2,
    });
    const second = record({
      key: 'inbox:e2', subject: 'Re:', from: person('Alice', 'alice@x'),
      to: [person('Me', own)], timestamp: 1,
    });
    expect(findRelated(first, [second], { ownAddresses: [own] })
      .map((item) => item.key)).toEqual(['inbox:e1']);
  });

  it('orders newest first with a deterministic tie-break', () => {
    const base = record({
      key: 'inbox:c', subject: 'Tie', messageId: '<c@x>', timestamp: 3000,
      orderKey: '2026-12-19/9',
    });
    const olderA = record({
      key: 'inbox:a', subject: 'Tie', messageId: '<a@x>', references: ['<c@x>'],
      timestamp: 1000, orderKey: '2026-12-20/1',
    });
    const olderB = record({
      key: 'inbox:b', subject: 'Tie', messageId: '<b@x>', references: ['<c@x>'],
      timestamp: 1000, orderKey: '2026-12-20/2',
    });
    const sameA = record({
      key: 'inbox:aa', subject: 'Tie', messageId: '<aa@x>', references: ['<c@x>'],
      timestamp: 1000, orderKey: '2026-12-20/2',
    });
    expect(findRelated(base, [olderA, olderB, sameA]).map((item) => item.key))
      .toEqual(['inbox:c', 'inbox:b', 'inbox:aa', 'inbox:a']);
  });
});

describe('reading the headers of a related message', () => {
  const baseMessage = {
    box: 'inbox',
    name: 'name-1',
    path: '/mail/objects/2026-12-22/name-1',
    day: '2026-12-22',
    size: 500,
    modified: 1700000000,
    subject: 'fallback subject',
    from: person('Old', 'old@x'),
    to: [person('Me', 'me@x')],
    snippet: 'fallback snippet',
  };

  const readsWith = (files, calls = []) => ({
    read: vi.fn(async (path, options = {}) => {
      calls.push({ path, options });
      const content = files[path];
      if (content === undefined) throw new Error('missing file');
      const bytes = typeof content === 'string' ? new TextEncoder().encode(content) : content;
      return new Blob([options.byte_count ? bytes.slice(0, options.byte_count) : bytes]);
    }),
  });

  const raw = [
    'From: =?utf-8?Q?Alice_Caf=C3=A9?= <alice@example.com>',
    'To: Me <me@example.com>, Bob <bob@example.com>',
    'Cc: Carol <carol@example.com>',
    'Subject: =?utf-8?Q?Re:_Caf=C3=A9_plan?=',
    'Date: Tue, 22 Dec 2026 08:51:00 +0800',
    'Message-ID: <msg-1@example.com>',
    'References: <root@example.com> <prev@example.com>',
    'In-Reply-To: <prev@example.com>',
    'Content-Type: text/plain; charset=utf-8',
    '',
    'Thanks for the update.',
    '',
    'On Monday, Bob wrote:',
    '> old line one',
    '> old line two',
  ].join('\r\n');

  it('reads subject, people, ids, date and a quote-free preview', async () => {
    const reads = readsWith({ [baseMessage.path]: raw });
    const meta = await readRelatedMeta(reads, baseMessage);
    expect(meta).toMatchObject({
      key: 'inbox:name-1',
      box: 'inbox',
      name: 'name-1',
      path: baseMessage.path,
      subject: 'Re: Café plan',
      snippet: 'Thanks for the update.',
      messageId: '<msg-1@example.com>',
      references: ['<root@example.com>', '<prev@example.com>'],
      unreadable: false,
    });
    expect(meta.from).toMatchObject({ name: 'Alice Café', email: 'alice@example.com' });
    expect(meta.to.map((entry) => entry.email)).toEqual(['me@example.com', 'bob@example.com']);
    expect(meta.cc.map((entry) => entry.email)).toEqual(['carol@example.com']);
    const expected = new Date('Tue, 22 Dec 2026 08:51:00 +0800').valueOf();
    expect(meta.date.valueOf()).toBe(expected);
    expect(meta.timestamp).toBe(expected);
    expect(reads.read).toHaveBeenCalledTimes(1);
    expect(reads.read.mock.calls[0][1]).toEqual({ byte_count: 8192 });
  });

  it('retries once with a wider read when the header block runs past the first range', async () => {
    const path = '/mail/long';
    const message = { ...baseMessage, path, subject: 'base', date: new Date('2026-12-20T00:00:00Z') };
    const content = `Subject: Retry topic\r\nFrom: A <a@x>\r\nTo: B <b@x>\r\n\r\nBody text`;
    const reads = readsWith({ [path]: content });
    const meta = await readRelatedMeta(reads, message, { headerBytes: 32, retryFactor: 4 });
    expect(meta.unreadable).toBe(false);
    expect(meta.subject).toBe('Retry topic');
    expect(meta.date.valueOf()).toBe(Date.parse('2026-12-20T00:00:00Z'));
    expect(reads.read.mock.calls.map(([, options]) => options.byte_count)).toEqual([32, 128]);
  });

  it('widens the default range for messages carrying a very long header block', async () => {
    const path = '/mail/forwarded';
    const content = `X-Pad: ${'a'.repeat(9000)}\r\nSubject: At the end\r\n\r\nBody`;
    const reads = readsWith({ [path]: content });
    const meta = await readRelatedMeta(reads, { ...baseMessage, path });
    expect(meta.subject).toBe('At the end');
    expect(meta.unreadable).toBe(false);
    expect(reads.read.mock.calls.map(([, options]) => options.byte_count)).toEqual([8192, 65536]);
  });

  it('falls back to the message when a bounded read never finds the header end', async () => {
    const path = '/mail/endless';
    const content = `Subject: ${'x'.repeat(200)}`;
    const reads = readsWith({ [path]: content });
    const meta = await readRelatedMeta(reads, { ...baseMessage, path }, { headerBytes: 16, retryFactor: 2 });
    expect(meta.unreadable).toBe(true);
    expect(meta.subject).toBe('fallback subject');
    expect(meta.key).toBe('inbox:name-1');
    expect(meta.snippet).toBe('fallback snippet');
    expect(reads.read.mock.calls.map(([, options]) => options.byte_count)).toEqual([16, 32]);
  });

  it('returns an unreadable fallback instead of throwing for missing paths and failed reads', async () => {
    const reads = readsWith({});
    const missing = await readRelatedMeta(reads, { ...baseMessage, path: '/mail/nope' });
    expect(missing.unreadable).toBe(true);
    expect(missing.subject).toBe('fallback subject');
    expect(missing.from).toEqual(baseMessage.from);
    expect(missing.to).toEqual(baseMessage.to);
    expect(missing.message).toBeTruthy();

    const noPath = await readRelatedMeta(reads, { ...baseMessage, path: null });
    expect(noPath.unreadable).toBe(true);
    expect(reads.read).toHaveBeenCalledTimes(1);
  });
});

describe('a draft as a related record', () => {
  const updated = Date.parse('2026-12-22T10:30:00Z');
  const draft = {
    id: 'd1',
    updated,
    to: 'Bob <bob@x>, carol@x',
    cc: 'Dave <dave@x>',
    subject: 'Re: Plan',
    body: 'First line\nSecond line',
    html: '',
    inReplyTo: '<parent@x>',
    references: '<root@x>',
    domain: 'puter.email',
  };

  it('takes its people, preview, time and threading headers from the draft', () => {
    const message = draftToMessage(draft);
    const entry = draftRelatedRecord(message);
    expect(entry).toMatchObject({
      key: 'drafts:d1',
      box: 'drafts',
      name: 'd1',
      path: null,
      subject: 'Re: Plan',
      from: null,
      messageId: '',
      references: '<root@x> <parent@x>',
      timestamp: updated,
      unreadable: false,
      draft,
      message,
    });
    expect(entry.to.map((person) => person.email)).toEqual(['bob@x', 'carol@x']);
    expect(entry.cc.map((person) => person.email)).toEqual(['dave@x']);
    expect(entry.snippet).toContain('First line');
    expect(entry.orderKey).toBe(`2026-12-22/${updated}`);
  });

  it('joins the conversation its references point at', () => {
    const parent = record({
      key: 'inbox:root',
      subject: 'Plan',
      messageId: '<root@x>',
      timestamp: 100,
    });
    const draftEntry = draftRelatedRecord(draftToMessage(draft));
    const items = findRelated(parent, [draftEntry]);
    expect(items.map((item) => item.key)).toEqual(['drafts:d1', 'inbox:root']);
    expect(items[0].relation).toBe('reply');
  });
});
