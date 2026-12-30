import { el } from './dom.js';
import { openModal } from './modal.js';
import { parseReminderList } from '../lib/reminders.js';

const normalizeList = (value) => parseReminderList(value).join(', ');

/**
 * Priority reminder settings for the standalone mail app. The BkCad desktop
 * host edits the same fields in Options > Email and hides the gear menu.
 */
export function openReminderDialog({ value = {}, onSave }) {
  let modal;
  const initial = {
    recipient: value.recipient === true,
    senders: normalizeList(value.senders ?? ''),
    keywords: normalizeList(value.keywords ?? ''),
  };

  const recipient = el('input', { type: 'checkbox', id: 'reminder-recipient' });
  recipient.checked = initial.recipient;
  const senders = el('input.reminder-input', {
    type: 'text',
    id: 'reminder-senders',
    placeholder: 'name@example.com, other@example.com',
    autocomplete: 'off',
  });
  senders.value = initial.senders;
  const keywords = el('input.reminder-input', {
    type: 'text',
    id: 'reminder-keywords',
    placeholder: 'invoice, urgent',
    autocomplete: 'off',
  });
  keywords.value = initial.keywords;

  const save = () => {
    const next = {
      recipient: recipient.checked,
      senders: normalizeList(senders.value),
      keywords: normalizeList(keywords.value),
    };
    if (next.recipient !== initial.recipient
      || next.senders !== initial.senders
      || next.keywords !== initial.keywords) {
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
      'Messages that match any rule stay in the red reminder banner above the mailbox until you reply to them. Click a title to open the message.'),
    el('label.reminder-check', { htmlFor: 'reminder-recipient' },
      recipient,
      el('span', {}, 'When I am a recipient')),
    el('label.reminder-label', { htmlFor: 'reminder-senders' }, 'Senders'),
    senders,
    el('p.reminder-hint', {}, 'Separate multiple senders with commas.'),
    el('label.reminder-label', { htmlFor: 'reminder-keywords' }, 'Keywords'),
    keywords,
    el('p.reminder-hint', {}, 'Separate multiple keywords with commas. Matches the subject and message text.'),
    el('div.confirm-actions', {},
      el('button.btn', { type: 'button', onclick: () => modal.close(true) }, 'Cancel'),
      el('button.btn.btn-primary', { type: 'submit' }, 'Save'),
    ),
  );

  modal = openModal({ title: 'Priority reminders', content: form });
  modal.panel.classList.add('reminder-panel');
  recipient.focus();
  return modal;
}
