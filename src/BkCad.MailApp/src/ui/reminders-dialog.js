import { el } from './dom.js';
import { openModal } from './modal.js';
import {
  parseReminderList,
  reminderRuleEnabled,
  normalizeReminderEndHandling,
  normalizeReminderReadSeconds,
  normalizeReminderWithinDays,
  MIN_REMINDER_READ_SECONDS,
  MAX_REMINDER_READ_SECONDS,
} from '../lib/reminders.js';

const normalizeList = (value) => parseReminderList(value).join(', ');

/**
 * Priority reminder settings for the standalone mail app. The BkCad desktop
 * host edits the same fields in Options > Email and hides the gear menu.
 */
export function openReminderDialog({ value = {}, onSave }) {
  let modal;
  const legacyMode = value.endMode === 'reply' || value.endMode === 'read'
    ? value.endMode
    : null;
  const end = normalizeReminderEndHandling({
    reply: typeof value.endReply === 'boolean'
      ? value.endReply
      : legacyMode ? legacyMode !== 'read' : true,
    read: typeof value.endRead === 'boolean'
      ? value.endRead
      : legacyMode ? legacyMode === 'read' : false,
    deleted: typeof value.endDeleted === 'boolean' ? value.endDeleted : true,
  });
  const initial = {
    recipientFirst: value.recipientFirst === true,
    recipientSecond: value.recipientSecond === true,
    recipientLater: value.recipientLater === true,
    subjectEnabled: reminderRuleEnabled(value.subjectKeywordsEnabled, value.subjectKeywords ?? ''),
    subjectKeywords: normalizeList(value.subjectKeywords ?? ''),
    bodyEnabled: reminderRuleEnabled(value.bodyKeywordsEnabled, value.bodyKeywords ?? ''),
    bodyKeywords: normalizeList(value.bodyKeywords ?? ''),
    senderEnabled: reminderRuleEnabled(
      value.senderAddressKeywordsEnabled, value.senderAddressKeywords ?? ''),
    senderKeywords: normalizeList(value.senderAddressKeywords ?? ''),
    recipientAddressEnabled: reminderRuleEnabled(
      value.recipientAddressKeywordsEnabled, value.recipientAddressKeywords ?? ''),
    recipientKeywords: normalizeList(value.recipientAddressKeywords ?? ''),
    endReply: end.reply,
    endRead: end.read,
    endDeleted: end.deleted,
    readSeconds: normalizeReminderReadSeconds(value.readSeconds),
    withinDays: normalizeReminderWithinDays(value.withinDays),
  };

  const makeRule = (prefix, enabled, text, placeholder) => {
    const toggle = el('input', { type: 'checkbox', id: `reminder-${prefix}-enabled` });
    toggle.checked = enabled;
    const input = el('input.reminder-input', {
      type: 'text',
      id: `reminder-${prefix}`,
      placeholder,
      autocomplete: 'off',
    });
    input.value = text;
    const sync = () => { input.disabled = !toggle.checked; };
    toggle.addEventListener('change', sync);
    return { toggle, input, sync };
  };
  const subject = makeRule('subject-keywords', initial.subjectEnabled,
    initial.subjectKeywords, 'invoice, urgent');
  const body = makeRule('body-keywords', initial.bodyEnabled,
    initial.bodyKeywords, 'invoice, urgent');
  const senderAddress = makeRule('sender-address-keywords', initial.senderEnabled,
    initial.senderKeywords, 'name@example.com, other@example.com');
  const recipientAddress = makeRule('recipient-address-keywords', initial.recipientAddressEnabled,
    initial.recipientKeywords, 'name@example.com, other@example.com');

  const recipientFirst = el('input', { type: 'checkbox', id: 'reminder-recipient-first' });
  recipientFirst.checked = initial.recipientFirst;
  const recipientSecond = el('input', { type: 'checkbox', id: 'reminder-recipient-second' });
  recipientSecond.checked = initial.recipientSecond;
  const recipientLater = el('input', { type: 'checkbox', id: 'reminder-recipient-later' });
  recipientLater.checked = initial.recipientLater;

  const endReply = el('input', {
    type: 'checkbox',
    id: 'reminder-end-reply',
  });
  endReply.checked = initial.endReply;
  const endRead = el('input', {
    type: 'checkbox',
    id: 'reminder-end-read',
  });
  endRead.checked = initial.endRead;
  const endDeleted = el('input', {
    type: 'checkbox',
    id: 'reminder-end-deleted',
  });
  endDeleted.checked = initial.endDeleted;
  const endError = el('p.reminder-hint.reminder-error', { id: 'reminder-end-error', hidden: true },
    'Select at least one way to handle a reminder: reply, delayed reading or deleted.');
  const readSeconds = el('input.reminder-input.reminder-delay-input', {
    type: 'number',
    id: 'reminder-read-seconds',
    min: String(MIN_REMINDER_READ_SECONDS),
    max: String(MAX_REMINDER_READ_SECONDS),
    step: '1',
    inputmode: 'numeric',
    autocomplete: 'off',
  });
  readSeconds.value = String(initial.readSeconds);
  const readSecondsError = el('p.reminder-hint.reminder-error', { id: 'reminder-read-seconds-error', hidden: true },
    `The reading time must be a whole number of seconds between ${MIN_REMINDER_READ_SECONDS} and ${MAX_REMINDER_READ_SECONDS}.`);
  const syncEndMode = () => {
    readSeconds.disabled = !endRead.checked;
    if (!readSeconds.disabled) readSecondsError.hidden = true;
    endError.hidden = true;
  };
  for (const option of [endReply, endRead, endDeleted]) {
    option.addEventListener('change', syncEndMode);
  }
  readSeconds.addEventListener('input', () => { readSecondsError.hidden = true; });

  const makeWithin = (id, days) => {
    const input = el('input', {
      type: 'radio',
      name: 'reminder-within',
      id,
      value: String(days),
    });
    input.checked = initial.withinDays === days;
    return input;
  };
  const withinMonth = makeWithin('reminder-within-month', 30);
  const withinWeek = makeWithin('reminder-within-week', 7);
  const withinThreeDays = makeWithin('reminder-within-days', 3);

  const readDelay = () => {
    const text = String(readSeconds.value).trim();
    const seconds = Number(text);
    return /^\d+$/.test(text)
      && Number.isInteger(seconds)
      && seconds >= MIN_REMINDER_READ_SECONDS
      && seconds <= MAX_REMINDER_READ_SECONDS
      ? seconds
      : null;
  };

  const save = () => {
    if (!endReply.checked && !endRead.checked && !endDeleted.checked) {
      endError.hidden = false;
      endReply.focus();
      return;
    }
    const endHandling = normalizeReminderEndHandling({
      reply: endReply.checked,
      read: endRead.checked,
      deleted: endDeleted.checked,
    });
    let seconds = readDelay();
    if (seconds === null) {
      if (endHandling.read) {
        readSecondsError.hidden = false;
        readSeconds.focus();
        return;
      }
      seconds = normalizeReminderReadSeconds(readSeconds.value);
    }
    const next = {
      recipientFirst: recipientFirst.checked,
      recipientSecond: recipientSecond.checked,
      recipientLater: recipientLater.checked,
      subjectKeywordsEnabled: subject.toggle.checked,
      subjectKeywords: normalizeList(subject.input.value),
      bodyKeywordsEnabled: body.toggle.checked,
      bodyKeywords: normalizeList(body.input.value),
      senderAddressKeywordsEnabled: senderAddress.toggle.checked,
      senderAddressKeywords: normalizeList(senderAddress.input.value),
      recipientAddressKeywordsEnabled: recipientAddress.toggle.checked,
      recipientAddressKeywords: normalizeList(recipientAddress.input.value),
      endReply: endHandling.reply,
      endRead: endHandling.read,
      endDeleted: endHandling.deleted,
      readSeconds: seconds,
      withinDays: normalizeReminderWithinDays(
        withinMonth.checked ? 30 : withinWeek.checked ? 7 : withinThreeDays.checked ? 3 : initial.withinDays),
    };
    if (next.recipientFirst !== initial.recipientFirst
      || next.recipientSecond !== initial.recipientSecond
      || next.recipientLater !== initial.recipientLater
      || next.subjectKeywordsEnabled !== initial.subjectEnabled
      || next.subjectKeywords !== initial.subjectKeywords
      || next.bodyKeywordsEnabled !== initial.bodyEnabled
      || next.bodyKeywords !== initial.bodyKeywords
      || next.senderAddressKeywordsEnabled !== initial.senderEnabled
      || next.senderAddressKeywords !== initial.senderKeywords
      || next.recipientAddressKeywordsEnabled !== initial.recipientAddressEnabled
      || next.recipientAddressKeywords !== initial.recipientKeywords
      || next.endReply !== initial.endReply
      || next.endRead !== initial.endRead
      || next.endDeleted !== initial.endDeleted
      || next.readSeconds !== initial.readSeconds
      || next.withinDays !== initial.withinDays) {
      onSave?.(next);
    }
    modal.close(true);
  };

  const ruleRow = (rule, label, hint) => [
    el('label.reminder-check.reminder-rule-check', { htmlFor: rule.toggle.id },
      rule.toggle,
      el('span', {}, label)),
    rule.input,
    el('p.reminder-hint', {}, hint),
  ];

  const form = el('form.reminder-form', {
    onsubmit: (event) => {
      event.preventDefault();
      save();
    },
  },
    el('p.reminder-description', {},
      'Messages that match any rule appear in the reminder banner above the mailbox until they are handled. Click a title to open the message.'),
    el('p.reminder-hint.reminder-scope-note', {},
      'These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders).'),
    el('label.reminder-check', { htmlFor: 'reminder-recipient-first' },
      recipientFirst,
      el('span', {}, 'I am the first recipient')),
    el('label.reminder-check', { htmlFor: 'reminder-recipient-second' },
      recipientSecond,
      el('span', {}, 'I am the second recipient')),
    el('div.reminder-recipient-row', {},
      el('label.reminder-check', { htmlFor: 'reminder-recipient-later' },
        recipientLater,
        el('span', {}, 'I am the third or later recipient')),
      el('span.reminder-inline-hint', {},
        'Checks your address position in the To order; Cc addresses are not counted.')),
    ...ruleRow(subject, 'Subject keywords',
      'Separate multiple keywords with commas. Matches the message subject.'),
    ...ruleRow(body, 'Body keywords',
      'Separate multiple keywords with commas. Matches the message body.'),
    ...ruleRow(senderAddress, 'Sender address keywords',
      'Separate multiple addresses or keywords with commas. Matches the sender address.'),
    ...ruleRow(recipientAddress, 'Recipient address keywords',
      'Separate multiple addresses or keywords with commas. Matches the To and Cc addresses.'),
    el('div.reminder-end-mode', {},
      el('span.reminder-label', {}, 'End reminder'),
      el('label.reminder-option', { htmlFor: 'reminder-end-reply' },
        endReply,
        el('span', {}, 'Must reply to end the reminder')),
      el('label.reminder-option', { htmlFor: 'reminder-end-read' },
        endRead,
        el('span', {}, 'Delayed reading')),
      el('label.reminder-option', { htmlFor: 'reminder-end-deleted' },
        endDeleted,
        el('span', {}, 'Deleted')),
      endError,
      el('div.reminder-delay', {},
        el('label.reminder-label', { htmlFor: 'reminder-read-seconds' }, 'Reading time (seconds)'),
        readSeconds),
      readSecondsError,
      el('p.reminder-hint', {},
        'Check one or more handling methods. The reminder ends as soon as any checked method is met; unselected methods do not count.'),
      el('p.reminder-hint', {},
        'When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds.'),
    ),
    el('div.reminder-period', {},
      el('span.reminder-label', {}, 'Reminder period'),
      el('label.reminder-option', { htmlFor: 'reminder-within-month' },
        withinMonth,
        el('span', {}, 'Only remind messages from the last month')),
      el('label.reminder-option', { htmlFor: 'reminder-within-week' },
        withinWeek,
        el('span', {}, 'Only remind messages from the last week')),
      el('label.reminder-option', { htmlFor: 'reminder-within-days' },
        withinThreeDays,
        el('span', {}, 'Only remind messages from the last 3 days')),
    ),
    el('div.confirm-actions', {},
      el('button.btn', { type: 'button', onclick: () => modal.close(true) }, 'Cancel'),
      el('button.btn.btn-primary', { type: 'submit' }, 'Save'),
    ),
  );
  for (const rule of [subject, body, senderAddress, recipientAddress]) rule.sync();
  syncEndMode();

  modal = openModal({ title: 'Priority reminders', content: form });
  modal.panel.classList.add('reminder-panel');
  recipientFirst.focus();
  return modal;
}
