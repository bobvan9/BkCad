import { el } from './dom.js';
import { openModal } from './modal.js';
import {
  parseReminderList,
  reminderRuleEnabled,
  normalizeReminderEndMode,
  normalizeReminderReadSeconds,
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
  const initial = {
    recipient: value.recipient === true,
    sendersEnabled: reminderRuleEnabled(value.sendersEnabled, value.senders ?? ''),
    senders: normalizeList(value.senders ?? ''),
    keywordsEnabled: reminderRuleEnabled(value.keywordsEnabled, value.keywords ?? ''),
    keywords: normalizeList(value.keywords ?? ''),
    endMode: normalizeReminderEndMode(value.endMode),
    readSeconds: normalizeReminderReadSeconds(value.readSeconds),
  };

  const recipient = el('input', { type: 'checkbox', id: 'reminder-recipient' });
  recipient.checked = initial.recipient;
  const sendersEnabled = el('input', { type: 'checkbox', id: 'reminder-senders-enabled' });
  sendersEnabled.checked = initial.sendersEnabled;
  const senders = el('input.reminder-input', {
    type: 'text',
    id: 'reminder-senders',
    placeholder: 'name@example.com, other@example.com',
    autocomplete: 'off',
  });
  senders.value = initial.senders;
  const keywordsEnabled = el('input', { type: 'checkbox', id: 'reminder-keywords-enabled' });
  keywordsEnabled.checked = initial.keywordsEnabled;
  const keywords = el('input.reminder-input', {
    type: 'text',
    id: 'reminder-keywords',
    placeholder: 'invoice, urgent',
    autocomplete: 'off',
  });
  keywords.value = initial.keywords;
  const syncRuleInputs = () => {
    senders.disabled = !sendersEnabled.checked;
    keywords.disabled = !keywordsEnabled.checked;
  };
  sendersEnabled.addEventListener('change', syncRuleInputs);
  keywordsEnabled.addEventListener('change', syncRuleInputs);

  const endReply = el('input', {
    type: 'radio',
    name: 'reminder-end-mode',
    id: 'reminder-end-reply',
    value: 'reply',
  });
  endReply.checked = initial.endMode === 'reply';
  const endRead = el('input', {
    type: 'radio',
    name: 'reminder-end-mode',
    id: 'reminder-end-read',
    value: 'read',
  });
  endRead.checked = initial.endMode === 'read';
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
  const readSecondsError = el('p.reminder-hint.reminder-error', { hidden: true },
    `The reading time must be a whole number of seconds between ${MIN_REMINDER_READ_SECONDS} and ${MAX_REMINDER_READ_SECONDS}.`);
  const syncEndMode = () => {
    readSeconds.disabled = !endRead.checked;
    if (!readSeconds.disabled) readSecondsError.hidden = true;
  };
  endReply.addEventListener('change', syncEndMode);
  endRead.addEventListener('change', syncEndMode);
  readSeconds.addEventListener('input', () => { readSecondsError.hidden = true; });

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
    const endMode = endRead.checked ? 'read' : 'reply';
    let seconds = readDelay();
    if (seconds === null) {
      if (endMode === 'read') {
        readSecondsError.hidden = false;
        readSeconds.focus();
        return;
      }
      seconds = normalizeReminderReadSeconds(readSeconds.value);
    }
    const next = {
      recipient: recipient.checked,
      sendersEnabled: sendersEnabled.checked,
      senders: normalizeList(senders.value),
      keywordsEnabled: keywordsEnabled.checked,
      keywords: normalizeList(keywords.value),
      endMode,
      readSeconds: seconds,
    };
    if (next.recipient !== initial.recipient
      || next.sendersEnabled !== initial.sendersEnabled
      || next.senders !== initial.senders
      || next.keywordsEnabled !== initial.keywordsEnabled
      || next.keywords !== initial.keywords
      || next.endMode !== initial.endMode
      || next.readSeconds !== initial.readSeconds) {
      onSave?.(next);
    }
    modal.close(true);
  };

  const form = el('form.reminder-form', {
    onsubmit: (event) => {
      event.preventDefault();
      save();
    },
  },
    el('p.reminder-description', {},
      'Messages that match any rule appear in the red reminder banner above the mailbox until they are handled. Click a title to open the message.'),
    el('label.reminder-check', { htmlFor: 'reminder-recipient' },
      recipient,
      el('span', {}, 'When I am a recipient')),
    el('label.reminder-check.reminder-rule-check', { htmlFor: 'reminder-senders-enabled' },
      sendersEnabled,
      el('span', {}, 'Senders')),
    senders,
    el('p.reminder-hint', {}, 'Separate multiple senders with commas.'),
    el('label.reminder-check.reminder-rule-check', { htmlFor: 'reminder-keywords-enabled' },
      keywordsEnabled,
      el('span', {}, 'Keywords')),
    keywords,
    el('p.reminder-hint', {}, 'Separate multiple keywords with commas. Matches the subject and message text.'),
    el('div.reminder-end-mode', {},
      el('span.reminder-label', {}, 'End reminder'),
      el('label.reminder-radio', { htmlFor: 'reminder-end-reply' },
        endReply,
        el('span', {}, 'Must reply to end the reminder')),
      el('label.reminder-radio', { htmlFor: 'reminder-end-read' },
        endRead,
        el('span', {}, 'Delayed reading')),
      el('div.reminder-delay', {},
        el('label.reminder-label', { htmlFor: 'reminder-read-seconds' }, 'Reading time (seconds)'),
        readSeconds),
      readSecondsError,
      el('p.reminder-hint', {},
        'When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds.'),
    ),
    el('div.confirm-actions', {},
      el('button.btn', { type: 'button', onclick: () => modal.close(true) }, 'Cancel'),
      el('button.btn.btn-primary', { type: 'submit' }, 'Save'),
    ),
  );
  syncRuleInputs();
  syncEndMode();

  modal = openModal({ title: 'Priority reminders', content: form });
  modal.panel.classList.add('reminder-panel');
  recipient.focus();
  return modal;
}
