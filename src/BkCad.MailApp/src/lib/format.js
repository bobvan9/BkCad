/** Display formatting helpers. Pure functions; `now` is injectable for tests. */

import { locale } from './i18n.js';

// List timestamp: time for today, "Aug 12" this year, "Aug 12, 2025" before.
export const formatWhen = (message, now = new Date()) => {
  const when = message.date ?? (message.modified ? new Date(message.modified * 1000) : null);
  if (!when || Number.isNaN(when.valueOf())) return message.day ?? '';
  if (now.toDateString() === when.toDateString()) {
    return when.toLocaleTimeString(locale(), { hour: 'numeric', minute: '2-digit' });
  }
  const opts = { month: 'short', day: 'numeric' };
  if (now.getFullYear() !== when.getFullYear()) opts.year = 'numeric';
  return when.toLocaleDateString(locale(), opts);
};

// Reader timestamp: the full moment, e.g. "Tue, Aug 19, 2026, 9:24 AM".
export const DATE_GROUPS = [
  'today', 'yesterday', 'dayBeforeYesterday', 'threeDaysAgo', 'weekAgo', 'monthAgo',
];

export const DATE_GROUP_LABELS = {
  today: 'Today',
  yesterday: 'Yesterday',
  dayBeforeYesterday: 'Day before yesterday',
  threeDaysAgo: '3 days ago',
  weekAgo: 'A week ago',
  monthAgo: 'A month ago',
};

const localDayNumber = (date) =>
  Math.round(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()) / 86_400_000);

const groupDate = (message) => {
  // Delivery time first: a message's Date header can be old or skewed while
  // the inbox is about when it arrived.
  const sources = [
    message?.modified ? new Date(message.modified * 1000) : null,
    message?.date ?? null,
  ];
  for (const source of sources) {
    if (source == null) continue;
    const value = source instanceof Date ? source : new Date(source);
    if (!Number.isNaN(value.valueOf())) return value;
  }
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(message?.day ?? '');
  if (match) {
    const value = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]));
    if (!Number.isNaN(value.valueOf())) return value;
  }
  return null;
};

// Inbox date sections: today, yesterday, the day before, 3–6 days, 1–4 weeks,
// then a month or more. Calendar days are counted locally so DST never makes a
// day 23 or 25 hours long.
export const dateGroupFor = (message, now = new Date()) => {
  const when = groupDate(message);
  if (!when) return 'today';
  const reference = now instanceof Date ? now : new Date(now);
  const base = Number.isNaN(reference.valueOf()) ? new Date() : reference;
  const days = localDayNumber(base) - localDayNumber(when);
  if (days <= 0) return 'today';
  if (days === 1) return 'yesterday';
  if (days === 2) return 'dayBeforeYesterday';
  if (days < 7) return 'threeDaysAgo';
  if (days < 30) return 'weekAgo';
  return 'monthAgo';
};

export const formatFullDate = (date) => {
  if (!date || Number.isNaN(date.valueOf())) return '';
  return date.toLocaleString(locale(), {
    weekday: 'short', month: 'short', day: 'numeric', year: 'numeric',
    hour: 'numeric', minute: '2-digit',
  });
};

/**
 * The first character of a string as a reader sees it: one grapheme, which
 * for an emoji or an accented letter written as base + combining mark is more
 * than one UTF-16 code unit. Indexing the string took the first code unit
 * alone, and for a name beginning with an emoji -- which is what half the
 * newsletters call themselves -- that is an unpaired surrogate, drawn as a
 * broken-glyph box in the avatar.
 */
const firstGrapheme = (text) => {
  if (!text) return '';
  if (typeof Intl !== 'undefined' && Intl.Segmenter) {
    const [first] = new Intl.Segmenter().segment(text);
    return first?.segment ?? '';
  }
  return String.fromCodePoint(text.codePointAt(0));
};

// First letter of the display name (or address) for the avatar.
export const initialFor = (name = '') => {
  const ch = firstGrapheme(name.trim().replace(/^["'<(]+/, ''));
  return ch ? ch.toUpperCase() : '?';
};

// Deterministic hue per sender so avatars are stable across sessions.
export const hueFor = (str = '') => {
  let hash = 0;
  for (let i = 0; i < str.length; i++) hash = (hash * 31 + str.charCodeAt(i)) | 0;
  return ((hash % 360) + 360) % 360;
};

/**
 * Cut a string to `end` UTF-16 units without splitting a character in half.
 * An emoji is two units, and a cut that falls between them leaves an
 * unpaired surrogate -- drawn as the same broken-glyph box `initialFor`
 * used to put in the avatar, and in the same mail: the newsletters whose
 * preview line is a run of emoji.
 */
const cutAt = (text, end) => {
  const last = text.charCodeAt(end - 1);
  return text.slice(0, last >= 0xd800 && last <= 0xdbff ? end - 1 : end);
};

// Collapse a body extract into a single list-row preview line.
export const cleanSnippet = (text = '', max = 140) => {
  const flat = text.replace(/\s+/g, ' ').trim();
  return flat.length > max ? `${cutAt(flat, max - 1).trimEnd()}…` : flat;
};

export const formatSize = (bytes) => {
  if (!Number.isFinite(bytes) || bytes < 0) return '';
  if (bytes < 1024) return `${bytes} B`;
  // Branch on the rounded figure: picking the unit from the raw one let
  // rounding overflow it, so a file just under a megabyte read "1024 KB".
  const kb = (bytes / 1024).toFixed(bytes < 10240 ? 1 : 0);
  if (Number(kb) < 1024) return `${kb} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
};
