/**
 * Conversation matching for the reader's related-messages panel.
 *
 * Two messages belong to the same conversation when their Message-ID,
 * In-Reply-To and References headers connect them -- in either direction and
 * through any number of hops, including siblings that only share a parent id
 * no message in the mailbox carries. When a message has no usable headers,
 * the fallback is a normalised subject plus at least one shared participant,
 * repeated until no more messages join the conversation.
 */

import { cleanSnippet } from './format.js';
import {
  parseMessageId, parseReferences, splitQuotedTail,
} from './message.js';
import {
  splitMessage, parseHeaders, parseAddress, parseAddressList, decodeWords, previewText,
} from './mime.js';
import { messageOrder } from './mailbox.js';

const HEADER_BYTES = 8192;
const HEADER_RETRY_FACTOR = 8;

const SUBJECT_PREFIX = /^((?:re|fw|fwd)\s*(?:\[\d+\])?\s*[:：]|(?:回复|答复|回覆|转发|轉發)\s*(?:\[\d+\])?\s*[:：])\s*/i;
const FORWARD_PREFIX = /^(?:fw|fwd)\b|^(?:转发|轉發)/i;
const REPLY_PREFIX = /^re\b|^(?:回复|答复|回覆)/i;

/** Prefixes stripped and the kind they announce, left to right. */
export const subjectPrefixes = (subject = '') => {
  let text = String(subject ?? '').normalize('NFKC').trimStart();
  let reply = false;
  let forward = false;
  for (;;) {
    const match = SUBJECT_PREFIX.exec(text);
    if (!match) break;
    const prefix = match[1];
    if (FORWARD_PREFIX.test(prefix)) forward = true;
    if (REPLY_PREFIX.test(prefix)) reply = true;
    text = text.slice(match[0].length).trimStart();
  }
  return { rest: text.trim(), reply, forward };
};

/** Subject with every Re/Fwd/回复/转发 prefix gone, whitespace collapsed. */
export const normalizeSubject = (subject = '') => {
  const { rest } = subjectPrefixes(subject);
  return rest.replace(/\s+/g, ' ').trim().toLowerCase();
};

const bareId = (value) => String(value ?? '').trim().replace(/^<|>$/g, '').toLowerCase();

/** One message id, with or without angle brackets, lowercased. */
export const normalizeMessageId = (value) => {
  if (Array.isArray(value)) value = value.join(' ');
  const text = String(value ?? '').trim();
  const match = /<([^<>\s]+)>/.exec(text);
  return (match ? match[1] : text).toLowerCase();
};

/** Every id in a References/In-Reply-To value, without angle brackets. */
export const referenceIds = (value) => {
  if (Array.isArray(value)) value = value.join(' ');
  const text = String(value ?? '');
  const bracketed = text.match(/<[^<>\s]+>/g);
  const tokens = bracketed
    ? bracketed.map((id) => bareId(id))
    : text.split(/[\s,]+/).map((token) => bareId(token)).filter(Boolean);
  return [...new Set(tokens.filter(Boolean))];
};

const recordReferences = (record) => new Set([
  ...referenceIds(record.references),
  ...referenceIds(record.inReplyTo),
]);

const recordAddresses = (record) => {
  const emails = new Set();
  const add = (person) => {
    const email = String(person?.email || '').trim().toLowerCase();
    if (email) emails.add(email);
  };
  add(record.from);
  for (const person of Array.isArray(record.to) ? record.to : []) add(person);
  for (const person of Array.isArray(record.cc) ? record.cc : []) add(person);
  return emails;
};

const splitOwn = (emails, own) => {
  const nonOwn = new Set();
  for (const email of emails) if (!own.has(email)) nonOwn.add(email);
  return { all: emails, nonOwn };
};

const overlaps = (a, b) => {
  if (a.nonOwn.size && b.nonOwn.size) {
    for (const email of a.nonOwn) if (b.nonOwn.has(email)) return true;
    return false;
  }
  if (a.nonOwn.size || b.nonOwn.size) return false;
  if (!a.all.size || !b.all.size) return false;
  for (const email of a.all) if (b.all.has(email)) return true;
  return false;
};

const mergeParticipants = (participants) => {
  const all = new Set();
  const nonOwn = new Set();
  for (const entry of participants) {
    for (const email of entry.all) all.add(email);
    for (const email of entry.nonOwn) nonOwn.add(email);
  }
  return { all, nonOwn };
};

const validDate = (value) => {
  if (!value) return null;
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.valueOf()) ? null : date;
};

const messageDate = (message) => {
  const date = validDate(message.date)
    ?? (Number.isFinite(message.modified) ? validDate(new Date(message.modified * 1000)) : null);
  if (date) return date;
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(message.day ?? '');
  if (match) return validDate(new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3])));
  return null;
};

const recordTime = (record) => {
  if (Number.isFinite(record.timestamp)) return record.timestamp;
  const date = validDate(record.date);
  if (date) return date.valueOf();
  if (Number.isFinite(record.modified)) return record.modified * 1000;
  const day = validDate(record.day ? `${record.day}T00:00:00` : null);
  return day ? day.valueOf() : 0;
};

/** Stable identity of one message in a list, including drafts and Trash. */
export const relatedKey = (message) =>
  `${message?.box ?? ''}:${message?.name ?? message?.path ?? ''}`;

const relationFor = (record, via) => {
  if (via === 'subject') return 'sameSubject';
  const kinds = subjectPrefixes(record.subject);
  if (kinds.forward) return 'forward';
  if (kinds.reply || recordReferences(record).size) return 'reply';
  return null;
};

/**
 * Find every message in `records` that belongs to the conversation `current`
 * is part of, newest first. `current` is always part of the result, even when
 * the caller had to leave it out of `records` (a message open from Trash, or
 * a folder outside the scan).
 */
export function findRelated(current, records = [], { ownAddresses = [] } = {}) {
  if (!current || current.key == null) return [];
  const own = new Set([...ownAddresses].map((address) => String(address).trim().toLowerCase()));

  const byKey = new Map();
  for (const record of records) {
    if (record?.key == null || byKey.has(record.key)) continue;
    byKey.set(record.key, record);
  }
  byKey.set(current.key, current);

  const parent = [];
  const makeNode = () => {
    const index = parent.length;
    parent.push(index);
    return index;
  };
  const find = (index) => {
    let at = index;
    while (parent[at] !== at) {
      parent[at] = parent[parent[at]];
      at = parent[at];
    }
    return at;
  };
  const union = (a, b) => {
    const rootA = find(a);
    const rootB = find(b);
    if (rootA !== rootB) parent[rootA] = rootB;
  };
  const nodes = new Map();
  const nodeFor = (id) => {
    if (!nodes.has(id)) nodes.set(id, makeNode());
    return nodes.get(id);
  };

  const nodesByKey = new Map();
  for (const record of byKey.values()) {
    const messageId = normalizeMessageId(record.messageId);
    const node = nodeFor(messageId ? `id:${messageId}` : `msg:${record.key}`);
    for (const ref of recordReferences(record)) union(node, nodeFor(`id:${ref}`));
    nodesByKey.set(record.key, node);
  }

  const components = new Map();
  for (const record of byKey.values()) {
    const root = find(nodesByKey.get(record.key));
    let component = components.get(root);
    if (!component) {
      component = { root, records: [], subjects: new Set(), participants: [] };
      components.set(root, component);
    }
    component.records.push(record);
    component.subjects.add(normalizeSubject(record.subject));
    component.participants.push(splitOwn(recordAddresses(record), own));
  }
  for (const component of components.values()) {
    component.aggregate = mergeParticipants(component.participants);
  }

  const currentRoot = find(nodesByKey.get(current.key));
  const selected = new Map([[currentRoot, 'headers']]);
  const currentSubject = normalizeSubject(current.subject);
  if (currentSubject) {
    let changed = true;
    while (changed) {
      changed = false;
      const aggregate = mergeParticipants(
        [...selected.keys()].map((root) => components.get(root).aggregate),
      );
      for (const [root, component] of components) {
        if (selected.has(root)) continue;
        if (!component.subjects.has(currentSubject)) continue;
        if (!overlaps(aggregate, component.aggregate)) continue;
        selected.set(root, 'subject');
        changed = true;
      }
    }
  }

  const items = [];
  for (const [root, via] of selected) {
    for (const record of components.get(root).records) {
      items.push({
        ...record,
        relation: relationFor(record, via),
        via,
        current: record.key === current.key,
      });
    }
  }
  items.sort((a, b) => recordTime(b) - recordTime(a)
    || String(b.orderKey ?? '').localeCompare(String(a.orderKey ?? ''))
    || String(b.key ?? '').localeCompare(String(a.key ?? '')));
  return items;
}

const baseMeta = (message) => {
  const date = messageDate(message);
  return {
    key: relatedKey(message),
    box: message.box,
    name: message.name,
    path: message.path ?? null,
    day: message.day ?? null,
    size: message.size,
    modified: message.modified,
    subject: message.subject ?? '',
    from: message.from ?? null,
    to: message.to ?? [],
    cc: [],
    snippet: message.snippet ?? '',
    date,
    timestamp: date ? date.valueOf() : 0,
    orderKey: messageOrder(message),
    messageId: '',
    references: [],
    draft: null,
    message,
  };
};

/**
 * Read only the headers (plus enough body for a preview line) of one delivered
 * message. Failures are returned as unreadable fallbacks instead of thrown,
 * and carry no lasting cache entry on the caller's side.
 */
export async function readRelatedMeta(reads, message, {
  headerBytes = HEADER_BYTES, retryFactor = HEADER_RETRY_FACTOR,
} = {}) {
  const base = baseMeta(message);
  try {
    if (!message?.path) throw new Error('no path');
    const readHead = async (count) => {
      const blob = await reads.read(message.path, { byte_count: count });
      const bytes = new Uint8Array(await blob.slice(0, count).arrayBuffer());
      return { ...splitMessage(bytes), length: bytes.length };
    };
    let split = await readHead(headerBytes);
    if (!split.complete && split.length >= headerBytes) {
      split = await readHead(headerBytes * retryFactor);
      if (!split.complete && split.length >= headerBytes * retryFactor) {
        throw new Error('Message headers exceed the bounded read');
      }
    }
    const headers = parseHeaders(split.head);
    const headerSubject = decodeWords(headers.get('subject') || '').trim();
    const parsedFrom = parseAddress(headers.get('from') || '');
    const parsedTo = parseAddressList(headers.get('to') || '');
    const parsedCc = parseAddressList(headers.get('cc') || '');
    const bodyText = splitQuotedTail(previewText(split.body, headers)).text;
    const snippet = cleanSnippet(bodyText);
    const headerDate = validDate(headers.get('date') || '');
    const date = headerDate ?? base.date;
    return {
      ...base,
      subject: headerSubject || message.subject || '',
      from: parsedFrom.name || parsedFrom.email ? parsedFrom : base.from,
      to: parsedTo.length ? parsedTo : (message.to ?? []),
      cc: parsedCc,
      snippet: snippet || base.snippet,
      date,
      timestamp: date ? date.valueOf() : 0,
      messageId: parseMessageId(headers),
      references: parseReferences(headers),
      unreadable: false,
    };
  } catch {
    return { ...base, unreadable: true };
  }
}

/** A draft in the same shape as a delivered message's related record. */
export function draftRelatedRecord(message) {
  const draft = message.draft ?? {};
  const parsedTo = parseAddressList(draft.to ?? '');
  const to = Array.isArray(message.to) && message.to.length ? message.to : parsedTo;
  const cc = parseAddressList(draft.cc ?? '');
  const updated = Number(draft.updated);
  const date = validDate(message.date)
    ?? (Number.isFinite(updated) && updated > 0 ? validDate(new Date(updated)) : null);
  return {
    key: relatedKey(message),
    box: 'drafts',
    name: message.name,
    path: null,
    day: message.day ?? null,
    size: message.size,
    modified: message.modified,
    subject: message.subject ?? draft.subject ?? '',
    from: null,
    to,
    cc,
    snippet: message.snippet ?? cleanSnippet(draft.body ?? ''),
    date,
    timestamp: Number.isFinite(updated) && updated > 0 ? updated : (date?.valueOf() ?? 0),
    orderKey: `${message.day ?? ''}/${Number.isFinite(updated) ? updated : message.name}`,
    messageId: '',
    references: `${draft.references ?? ''} ${draft.inReplyTo ?? ''}`.trim(),
    draft,
    message,
    unreadable: false,
  };
}
