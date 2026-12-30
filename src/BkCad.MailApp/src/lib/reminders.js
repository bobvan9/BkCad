import { normalizeSearchText } from './search.js';

/**
 * Priority reminders: rules that keep messages the user still needs to answer
 * in the banner above the mailbox. Three independent rules, OR-combined:
 * the user is a recipient, the sender matches one of the entries, or a
 * keyword appears in the subject or message text.
 */

export function parseReminderList(value) {
  const seen = new Set();
  const items = [];
  for (const part of String(value ?? '').split(/[,，;；\r\n]+/)) {
    const item = part.trim();
    if (!item) continue;
    const key = item.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    items.push(item);
  }
  return items;
}

export const REMINDER_END_MODES = ['reply', 'read'];
export const DEFAULT_REMINDER_END_MODE = 'reply';
export const DEFAULT_REMINDER_READ_SECONDS = 10;
export const MIN_REMINDER_READ_SECONDS = 1;
export const MAX_REMINDER_READ_SECONDS = 600;

export function normalizeReminderEndMode(value) {
  return REMINDER_END_MODES.includes(value) ? value : DEFAULT_REMINDER_END_MODE;
}

export function normalizeReminderReadSeconds(value) {
  const seconds = typeof value === 'number' ? value : Number(String(value ?? '').trim());
  return Number.isInteger(seconds)
    && seconds >= MIN_REMINDER_READ_SECONDS
    && seconds <= MAX_REMINDER_READ_SECONDS
    ? seconds
    : DEFAULT_REMINDER_READ_SECONDS;
}

export function reminderRuleEnabled(flag, value) {
  return typeof flag === 'boolean' ? flag : parseReminderList(value).length > 0;
}

export function reminderRules(settings) {
  const read = (name, fallback) => {
    if (typeof settings?.get === 'function') return settings.get(name, fallback);
    const value = settings?.[name];
    if (value === undefined || value === null) return fallback;
    if (fallback !== undefined && typeof value !== typeof fallback) return fallback;
    return value;
  };
  const recipient = read('remindRecipient', false) === true;
  const rawSenders = read('remindSenders', '');
  const senders = reminderRuleEnabled(read('remindSendersEnabled', undefined), rawSenders)
    ? parseReminderList(rawSenders).map((item) => normalizeSearchText(item)).filter(Boolean)
    : [];
  const rawKeywords = read('remindKeywords', '');
  const keywords = reminderRuleEnabled(read('remindKeywordsEnabled', undefined), rawKeywords)
    ? parseReminderList(rawKeywords).map((item) => normalizeSearchText(item)).filter(Boolean)
    : [];
  const endMode = normalizeReminderEndMode(read('remindEndMode', DEFAULT_REMINDER_END_MODE));
  const readSeconds = normalizeReminderReadSeconds(
    read('remindReadSeconds', DEFAULT_REMINDER_READ_SECONDS));
  return { recipient, senders, keywords, endMode, readSeconds };
}

export const reminderRulesKey = (rules = {}) =>
  JSON.stringify([Boolean(rules.recipient), rules.senders ?? [], rules.keywords ?? []]);

export const hasReminderRules = (rules) =>
  Boolean(rules) && (Boolean(rules.recipient)
    || (rules.senders?.length ?? 0) > 0
    || (rules.keywords?.length ?? 0) > 0);

export const rulesNeedBody = (rules) => Boolean(rules?.keywords?.length);

const addressEmail = (address) => {
  if (typeof address === 'string') return address.trim().toLowerCase();
  return String(address?.email ?? '').trim().toLowerCase();
};

const ownSet = (ownAddresses) => {
  const set = new Set();
  if (!ownAddresses) return set;
  for (const address of ownAddresses) {
    const email = addressEmail(address);
    if (email) set.add(email);
  }
  return set;
};

/**
 * Whether a message matches any reminder rule. Missing metadata cannot match
 * the rules that need it; keywords still look at whatever subject, snippet or
 * body text is already available.
 */
export function matchesReminder(message, rules, { ownAddresses } = {}) {
  if (!message || !hasReminderRules(rules)) return false;

  if (rules.recipient) {
    const own = ownSet(ownAddresses);
    if (own.size) {
      const addresses = [...(message.to ?? []), ...(message.cc ?? [])];
      if (addresses.some((address) => own.has(addressEmail(address)))) return true;
    }
  }

  if (rules.senders?.length && !message.unreadable && message.from) {
    const from = message.from;
    const fields = [
      normalizeSearchText(from.name ?? ''),
      normalizeSearchText(from.email ?? ''),
      normalizeSearchText(`${from.name ?? ''} ${from.email ?? ''}`),
      normalizeSearchText(from.name && from.email ? `${from.name} <${from.email}>` : ''),
    ].filter(Boolean);
    if (rules.senders.some((sender) => fields.some((field) => field.includes(sender)))) return true;
  }

  if (rules.keywords?.length) {
    const fields = [
      message.subject,
      message.snippet,
      message.bodyText,
    ].filter((value) => typeof value === 'string' && value)
      .map((value) => normalizeSearchText(value));
    if (rules.keywords.some((keyword) => fields.some((field) => field.includes(keyword)))) return true;
  }

  return false;
}
