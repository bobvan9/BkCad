import { normalizeSearchText } from './search.js';

/**
 * Priority reminders: rules that keep messages the user still needs to answer
 * in the banner above the mailbox. Independent rules, OR-combined: the user
 * is the first, second or a later recipient, a keyword appears in the subject
 * or body, or the sender or recipient address matches one of the entries.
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

export const DEFAULT_REMINDER_READ_SECONDS = 10;
export const MIN_REMINDER_READ_SECONDS = 1;
export const MAX_REMINDER_READ_SECONDS = 600;
export const DEFAULT_REMINDER_WITHIN_DAYS = 30;
export const REMINDER_WITHIN_DAYS = [30, 7, 3];
export const REMINDER_SCOPE_FOLDER = '规则收件箱';

export function normalizeReminderWithinDays(value) {
  const days = typeof value === 'number' ? value : Number(String(value ?? '').trim());
  return REMINDER_WITHIN_DAYS.includes(days) ? days : DEFAULT_REMINDER_WITHIN_DAYS;
}

/** Priority reminders only apply to Inbox and the 规则收件箱 folder tree. */
export function isReminderScopePath(path) {
  const normalized = String(path ?? '')
    .replace(/\\/g, '/')
    .replace(/^\/+|\/+$/g, '');
  return normalized === REMINDER_SCOPE_FOLDER
    || normalized.startsWith(`${REMINDER_SCOPE_FOLDER}/`);
}

export function isReminderScopeFolder(folder) {
  return isReminderScopePath(folder?.path)
    || isReminderScopePath(folder?.label)
    || isReminderScopePath(folder?.name);
}

/** At least one handling method must stay selected; an empty set falls back to the defaults. */
export function normalizeReminderEndHandling({ reply, read, deleted } = {}) {
  const next = {
    reply: reply === true,
    read: read === true,
    deleted: deleted === true,
  };
  return next.reply || next.read || next.deleted
    ? next
    : { reply: true, read: false, deleted: true };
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

/**
 * Reads the split rule fields, falling back to the pre-split sender and
 * keyword settings for older local data and host payloads. A pre-split keyword
 * list applies to both the subject and the body rules.
 */
export function reminderSettings(settings) {
  const raw = (name) => {
    if (typeof settings?.get === 'function') return settings.get(name, undefined);
    const value = settings?.[name];
    return value === null ? undefined : value;
  };
  const stringValue = (name) => {
    const value = raw(name);
    return typeof value === 'string' ? value : undefined;
  };
  const boolValue = (name) => {
    const value = raw(name);
    return typeof value === 'boolean' ? value : undefined;
  };
  const rule = (valueKey, enabledKey, legacyValue, legacyEnabled) => {
    const direct = stringValue(valueKey);
    if (direct !== undefined) {
      return { value: direct, enabled: reminderRuleEnabled(boolValue(enabledKey), direct) };
    }
    if (legacyValue !== undefined) {
      return { value: legacyValue, enabled: reminderRuleEnabled(legacyEnabled, legacyValue) };
    }
    return {
      value: '',
      enabled: reminderRuleEnabled(boolValue(enabledKey) ?? legacyEnabled, ''),
    };
  };

  const legacyKeywords = stringValue('remindKeywords');
  const legacyKeywordsEnabled = boolValue('remindKeywordsEnabled');
  const legacySenders = stringValue('remindSenders');
  const legacySendersEnabled = boolValue('remindSendersEnabled');
  const subject = rule(
    'remindSubjectKeywords', 'remindSubjectKeywordsEnabled', legacyKeywords, legacyKeywordsEnabled);
  const body = rule(
    'remindBodyKeywords', 'remindBodyKeywordsEnabled', legacyKeywords, legacyKeywordsEnabled);
  const senderAddress = rule(
    'remindSenderAddressKeywords', 'remindSenderAddressKeywordsEnabled', legacySenders, legacySendersEnabled);
  const recipientAddress = rule(
    'remindRecipientAddressKeywords', 'remindRecipientAddressKeywordsEnabled', undefined, undefined);
  const recipientFirst = boolValue('remindRecipientFirst');
  const recipientSecond = boolValue('remindRecipientSecond');
  const recipientLater = boolValue('remindRecipientLater');
  const hasSplitRecipient = recipientFirst !== undefined
    || recipientSecond !== undefined || recipientLater !== undefined;
  const legacyRecipient = !hasSplitRecipient && raw('remindRecipient') === true;
  const explicitReply = boolValue('remindEndReply');
  const explicitRead = boolValue('remindEndRead');
  const explicitDeleted = boolValue('remindEndDeleted');
  const legacyEndMode = stringValue('remindEndMode');
  const hasExplicitEnd = explicitReply !== undefined
    || explicitRead !== undefined || explicitDeleted !== undefined;
  const end = normalizeReminderEndHandling({
    reply: explicitReply ?? (!hasExplicitEnd && legacyEndMode !== undefined
      ? legacyEndMode !== 'read'
      : true),
    read: explicitRead ?? (!hasExplicitEnd && legacyEndMode !== undefined
      ? legacyEndMode === 'read'
      : false),
    deleted: explicitDeleted ?? true,
  });
  return {
    recipientFirst: recipientFirst ?? legacyRecipient,
    recipientSecond: recipientSecond ?? legacyRecipient,
    recipientLater: recipientLater ?? legacyRecipient,
    subjectKeywords: subject.value,
    subjectKeywordsEnabled: subject.enabled,
    bodyKeywords: body.value,
    bodyKeywordsEnabled: body.enabled,
    senderAddressKeywords: senderAddress.value,
    senderAddressKeywordsEnabled: senderAddress.enabled,
    recipientAddressKeywords: recipientAddress.value,
    recipientAddressKeywordsEnabled: recipientAddress.enabled,
    endReply: end.reply,
    endRead: end.read,
    endDeleted: end.deleted,
    readSeconds: normalizeReminderReadSeconds(
      raw('remindReadSeconds') ?? DEFAULT_REMINDER_READ_SECONDS),
    withinDays: normalizeReminderWithinDays(raw('remindWithinDays')),
  };
}

export function reminderRules(settings) {
  const values = reminderSettings(settings);
  const active = (enabled, value) =>
    enabled
      ? parseReminderList(value).map((item) => normalizeSearchText(item)).filter(Boolean)
      : [];
  return {
    recipientFirst: values.recipientFirst,
    recipientSecond: values.recipientSecond,
    recipientLater: values.recipientLater,
    subjectKeywords: active(values.subjectKeywordsEnabled, values.subjectKeywords),
    bodyKeywords: active(values.bodyKeywordsEnabled, values.bodyKeywords),
    senderAddressKeywords: active(values.senderAddressKeywordsEnabled, values.senderAddressKeywords),
    recipientAddressKeywords: active(
      values.recipientAddressKeywordsEnabled, values.recipientAddressKeywords),
    endReply: values.endReply,
    endRead: values.endRead,
    endDeleted: values.endDeleted,
    readSeconds: values.readSeconds,
    withinDays: values.withinDays,
  };
}

/**
 * Whether a reminded message counts as handled. Each checked method is an
 * independent way to handle the message: meeting any one of them is enough.
 * Unchecked methods do not count.
 */
export function reminderHandled(rules, { replied = false, read = false, deleted = false } = {}) {
  return (rules?.endReply === true && replied === true)
    || (rules?.endRead === true && read === true)
    || (rules?.endDeleted === true && deleted === true);
}

export const reminderRulesKey = (rules = {}) =>
  JSON.stringify([
    Boolean(rules.recipientFirst),
    Boolean(rules.recipientSecond),
    Boolean(rules.recipientLater),
    rules.subjectKeywords ?? [],
    rules.bodyKeywords ?? [],
    rules.senderAddressKeywords ?? [],
    rules.recipientAddressKeywords ?? [],
    normalizeReminderWithinDays(rules.withinDays),
  ]);

export const hasReminderRules = (rules) =>
  Boolean(rules) && (Boolean(rules.recipientFirst)
    || Boolean(rules.recipientSecond)
    || Boolean(rules.recipientLater)
    || (rules.subjectKeywords?.length ?? 0) > 0
    || (rules.bodyKeywords?.length ?? 0) > 0
    || (rules.senderAddressKeywords?.length ?? 0) > 0
    || (rules.recipientAddressKeywords?.length ?? 0) > 0);

export const rulesNeedBody = (rules) => Boolean(rules?.bodyKeywords?.length);

export const rulesNeedRecipientAddresses = (rules) =>
  Boolean(rules?.recipientFirst)
  || Boolean(rules?.recipientSecond)
  || Boolean(rules?.recipientLater)
  || (rules?.recipientAddressKeywords?.length ?? 0) > 0;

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

const textFields = (values) => values
  .filter((value) => typeof value === 'string' && value)
  .map((value) => normalizeSearchText(value));

const matchesAny = (patterns, fields) =>
  patterns.some((pattern) => fields.some((field) => field.includes(pattern)));

const DAY_MS = 86_400_000;

const messageTime = (message) => {
  if (!message) return null;
  if (message.date != null) {
    const value = message.date instanceof Date ? message.date.valueOf() : new Date(message.date).valueOf();
    if (Number.isFinite(value)) return value;
  }
  const day = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(message.day ?? ''));
  if (day) {
    const value = Date.UTC(Number(day[1]), Number(day[2]) - 1, Number(day[3]), 23, 59, 59, 999);
    if (Number.isFinite(value)) return value;
  }
  if (typeof message.modified === 'number' && Number.isFinite(message.modified) && message.modified > 0) {
    return message.modified * 1000;
  }
  return null;
};

/** Whether a message is recent enough for the selected reminder period. */
export function isWithinReminderPeriod(message, rules, now = Date.now()) {
  const time = messageTime(message);
  if (time === null) return true;
  const reference = now instanceof Date ? now.valueOf() : Number(now);
  const base = Number.isFinite(reference) ? reference : Date.now();
  return time >= base - normalizeReminderWithinDays(rules?.withinDays) * DAY_MS;
}

/**
 * Whether a message matches any reminder rule. Missing metadata cannot match
 * the rules that need it; keywords still look at whatever subject, preview or
 * body text is already available. Messages older than the selected reminder
 * period never match.
 */
export function matchesReminder(message, rules, { ownAddresses, now } = {}) {
  if (!message || !hasReminderRules(rules)) return false;
  if (!isWithinReminderPeriod(message, rules, now)) return false;

  if (rules.recipientFirst || rules.recipientSecond || rules.recipientLater) {
    const own = ownSet(ownAddresses);
    if (own.size) {
      const to = message.to ?? [];
      if (rules.recipientFirst && to.length > 0 && own.has(addressEmail(to[0]))) return true;
      if (rules.recipientSecond && to.length > 1 && own.has(addressEmail(to[1]))) return true;
      if (rules.recipientLater && to.slice(2).some((address) => own.has(addressEmail(address)))) return true;
    }
  }

  if (rules.senderAddressKeywords?.length && !message.unreadable && message.from) {
    const from = message.from;
    const fields = textFields([
      from.name ?? '',
      from.email ?? '',
      `${from.name ?? ''} ${from.email ?? ''}`,
      from.name && from.email ? `${from.name} <${from.email}>` : '',
    ]);
    if (matchesAny(rules.senderAddressKeywords, fields)) return true;
  }

  if (rules.recipientAddressKeywords?.length) {
    const addresses = [...(message.to ?? []), ...(message.cc ?? [])];
    const fields = textFields(addresses.map((address) => addressEmail(address)));
    if (matchesAny(rules.recipientAddressKeywords, fields)) return true;
  }

  if (rules.subjectKeywords?.length) {
    const fields = textFields([message.subject]);
    if (matchesAny(rules.subjectKeywords, fields)) return true;
  }

  if (rules.bodyKeywords?.length) {
    const fields = textFields([message.snippet, message.bodyText]);
    if (matchesAny(rules.bodyKeywords, fields)) return true;
  }

  return false;
}
