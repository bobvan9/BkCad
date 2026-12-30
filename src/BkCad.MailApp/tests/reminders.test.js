import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import {
  parseReminderList, reminderRuleEnabled, reminderRules, reminderRulesKey,
  hasReminderRules, rulesNeedBody, matchesReminder,
  normalizeReminderEndMode, normalizeReminderReadSeconds,
} from '../src/lib/reminders.js';
import { createSearchIndex } from '../src/lib/search.js';
import { memoryStorage } from '../src/lib/readstate.js';
import { createSettings } from '../src/lib/settings.js';
import { createHostSettings } from '../src/lib/hostprefs.js';
import { renderApp } from '../src/ui/app.js';

/**
 * Priority reminders: a sender, keyword or "I am a recipient" rule puts an
 * unreplied message in the red scrolling banner beside the search box, and it
 * stays there until the message is answered.
 */

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));

const waitFor = async (predicate, timeout = 2000) => {
  const started = Date.now();
  for (;;) {
    const value = predicate();
    if (value) return value;
    if (Date.now() - started >= timeout) return predicate();
    await settle(20);
  }
};

describe('reminder rules', () => {
  it('parses comma, semicolon and line separated lists without duplicates', () => {
    expect(parseReminderList(
      ' Alice@Example.com，bob@example.com; alice@example.com\n\n  Carol  ',
    )).toEqual(['Alice@Example.com', 'bob@example.com', 'Carol']);
    expect(parseReminderList(' , ， ; \r\n ')).toEqual([]);
    expect(parseReminderList(null)).toEqual([]);
  });

  it('reads settings defensively and normalizes values for matching', () => {
    const storage = memoryStorage();
    const settings = createSettings('reminder-rules', storage);
    settings.set('remindRecipient', true);
    settings.set('remindSenders', 'Alice <Alice@Example.com>, BOB@example.com, alice <alice@example.com>');
    settings.set('remindKeywords', 'Invoice，URGENT\ninvoice');
    expect(reminderRules(settings)).toEqual({
      recipient: true,
      senders: ['alice <alice@example.com>', 'bob@example.com'],
      keywords: ['invoice', 'urgent'],
      endMode: 'reply',
      readSeconds: 10,
    });
    expect(reminderRuleEnabled(undefined, 'a@example.com')).toBe(true);
    expect(reminderRuleEnabled(false, 'a@example.com')).toBe(false);
    expect(reminderRuleEnabled(true, '')).toBe(true);
    expect(reminderRuleEnabled('yes', 'a@example.com')).toBe(true);
    expect(reminderRuleEnabled(undefined, ' ')).toBe(false);
    expect(reminderRules({ remindSenders: 'alpha', remindSendersEnabled: false }))
      .toMatchObject({ senders: [] });
    expect(reminderRules({ remindSenders: '', remindSendersEnabled: true }))
      .toMatchObject({ senders: [] });
    expect(reminderRules({ remindKeywords: 'Zephyr', remindKeywordsEnabled: false }))
      .toMatchObject({ keywords: [] });
    expect(reminderRules({ remindKeywords: '', remindKeywordsEnabled: true }))
      .toMatchObject({ keywords: [] });
    settings.set('remindSendersEnabled', false);
    expect(reminderRules(settings)).toMatchObject({
      recipient: true, senders: [], keywords: ['invoice', 'urgent'],
    });
    settings.set('remindSendersEnabled', true);
    settings.set('remindKeywordsEnabled', false);
    expect(reminderRules(settings)).toMatchObject({
      recipient: true, senders: ['alice <alice@example.com>', 'bob@example.com'], keywords: [],
    });
    settings.set('remindKeywordsEnabled', true);
    expect(reminderRules(settings)).toEqual({
      recipient: true,
      senders: ['alice <alice@example.com>', 'bob@example.com'],
      keywords: ['invoice', 'urgent'],
      endMode: 'reply',
      readSeconds: 10,
    });
    expect(reminderRules({
      remindRecipient: 'yes', remindSenders: 42, remindKeywords: null,
    })).toEqual({
      recipient: false, senders: [], keywords: [], endMode: 'reply', readSeconds: 10,
    });
    expect(reminderRules({
      get: (name, fallback) => ({ remindRecipient: true, remindSenders: ' Alpha ', remindKeywords: 'Zephyr' }[name] ?? fallback),
    })).toEqual({
      recipient: true, senders: ['alpha'], keywords: ['zephyr'], endMode: 'reply', readSeconds: 10,
    });

    settings.set('remindEndMode', 'read');
    settings.set('remindReadSeconds', 25);
    expect(reminderRules(settings)).toMatchObject({ endMode: 'read', readSeconds: 25 });
    expect(reminderRulesKey(reminderRules(settings))).toBe(reminderRulesKey({
      ...reminderRules(settings), endMode: 'reply', readSeconds: 99,
    }));
    expect(reminderRules({ remindEndMode: 'read', remindReadSeconds: 600 }))
      .toMatchObject({ endMode: 'read', readSeconds: 600 });
    expect(reminderRules({ remindEndMode: 'bogus', remindReadSeconds: 0 }))
      .toMatchObject({ endMode: 'reply', readSeconds: 10 });
    expect(reminderRules({ remindEndMode: 'reply', remindReadSeconds: 601 }))
      .toMatchObject({ endMode: 'reply', readSeconds: 10 });
    expect(reminderRules({ remindEndMode: 'read', remindReadSeconds: 1.5 }))
      .toMatchObject({ endMode: 'read', readSeconds: 10 });
    expect(normalizeReminderEndMode('read')).toBe('read');
    expect(normalizeReminderEndMode('other')).toBe('reply');
    expect(normalizeReminderReadSeconds('30')).toBe(30);
    expect(normalizeReminderReadSeconds('')).toBe(10);

    const rules = reminderRules(settings);
    expect(hasReminderRules(rules)).toBe(true);
    expect(hasReminderRules(reminderRules({}))).toBe(false);
    expect(rulesNeedBody(rules)).toBe(true);
    expect(rulesNeedBody(reminderRules({ remindRecipient: true, remindSenders: 'alpha' }))).toBe(false);
    expect(reminderRulesKey(rules)).not.toBe(reminderRulesKey(reminderRules({})));
  });

  it('matches each independent rule and combines them with OR', () => {
    const ownAddresses = ['Sample@Puter.Email'];
    const message = {
      subject: 'Quarterly check-in',
      snippet: 'A short preview',
      bodyText: 'the full message',
      from: { name: 'Other Person', email: 'other@example.com' },
      to: [{ name: '', email: 'someone@else.example' }],
      cc: [{ name: '', email: 'SAMPLE@puter.email' }],
    };

    expect(matchesReminder(message, reminderRules({ remindRecipient: true }), { ownAddresses })).toBe(true);
    expect(matchesReminder({
      ...message,
      cc: [],
      to: [{ name: '', email: 'sample@puter.email' }],
    }, reminderRules({ remindRecipient: true }), { ownAddresses })).toBe(true);
    expect(matchesReminder({
      ...message,
      cc: [{ name: '', email: 'other@example.com' }],
      to: [{ name: '', email: 'another@example.com' }],
    }, reminderRules({ remindRecipient: true }), { ownAddresses })).toBe(false);

    expect(matchesReminder(message, reminderRules({
      remindSenders: 'OTHER PERSON, nobody@example.com',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenders: 'OTHER PERSON', remindSendersEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({
      remindRecipient: false,
      remindSenders: 'other@example.com',
      remindSendersEnabled: true,
      remindKeywords: 'absent',
      remindKeywordsEnabled: false,
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenders: 'Other Person <other@example.com>',
    }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindSenders: 'alpha@example.com',
    }))).toBe(false);
    expect(matchesReminder({
      ...message,
      unreadable: true,
      from: { name: 'Other Person', email: 'other@example.com' },
      subject: 'Other Person',
    }, reminderRules({ remindSenders: 'other@example.com' }))).toBe(false);

    expect(matchesReminder(message, reminderRules({ remindKeywords: 'CHECK-IN' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({
      remindKeywords: 'CHECK-IN', remindKeywordsEnabled: false,
    }))).toBe(false);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'short preview' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'full message' }))).toBe(true);
    expect(matchesReminder(message, reminderRules({ remindKeywords: 'someone@else.example' }))).toBe(false);

    expect(matchesReminder(message, reminderRules({
      remindRecipient: false, remindSenders: 'nobody', remindKeywords: 'absent',
    }), { ownAddresses })).toBe(false);
    expect(matchesReminder(message, reminderRules({}), { ownAddresses })).toBe(false);
  });

  it('keeps the Cc list in the search index while reading older cache entries', () => {
    const storage = memoryStorage();
    const index = createSearchIndex('reminder-cc', storage);
    index.add({
      name: 'current',
      from: { name: 'Alice', email: 'alice@example.com' },
      subject: 'Hello',
      snippet: '',
      to: [{ name: '', email: 'other@example.com' }],
      cc: [{ name: 'Me', email: 'me@example.com' }],
      date: new Date('2026-09-14T09:00:00Z'),
    });
    const current = { name: 'current', subject: 'Hello' };
    expect(index.hydrate(current)).toBe(true);
    expect(current.to).toEqual([{ name: '', email: 'other@example.com' }]);
    expect(current.cc).toEqual([{ name: 'Me', email: 'me@example.com' }]);

    storage.setItem('puter-mail:index:reminder-old', JSON.stringify({
      older: ['Alice', 'alice@example.com', '', 0, 0, null, null, null, 0, 'Older'],
    }));
    const olderIndex = createSearchIndex('reminder-old', storage);
    const older = { name: 'older', subject: 'Older' };
    expect(olderIndex.hydrate(older)).toBe(true);
    expect(older.cc).toBeUndefined();
  });
});

// -- the banner over the mailbox ------------------------------------------------

const DAY = '2026-09-14';
const MAIL_PATH = '/sample/.mail';
const OBJECTS_PATH = `${MAIL_PATH}/objects`;

const textEncoder = new TextEncoder();
const b64 = (text) => Buffer.from(text, 'utf8').toString('base64url');

const rawMessage = ({ from, to, cc, subject, body, id, hour }) => [
  `From: ${from}`,
  `To: ${to}`,
  ...(cc ? [`Cc: ${cc}`] : []),
  `Subject: ${subject}`,
  `Date: Mon, 14 Sep 2026 ${hour}:00:00 +0000`,
  `Message-ID: <${id}@example.com>`,
  'Content-Type: text/plain; charset=utf-8',
  '',
  body,
].join('\r\n');

const FIXTURES = [
  {
    id: '019965b0-0000-7000-8000-000000000001',
    subject: 'Urgent renewal',
    from: 'Alice Alpha <alice@alpha.example>',
    to: 'sample@puter.email',
    cc: 'bob@other.example',
    hour: '09',
    body: 'Please handle this today.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000002',
    subject: 'Cc only notice',
    from: 'Beta Bot <beta@beta.example>',
    to: 'someone@other.example',
    cc: 'sample@puter.email',
    hour: '10',
    // The keyword sits well past the preview snippet, so only the full body
    // read can find it.
    body: `${'preview filler '.repeat(40)}The release codeword is zephyr for the team.`,
  },
  {
    id: '019965b0-0000-7000-8000-000000000003',
    subject: 'Regular update',
    from: 'Carol Gamma <carol@gamma.example>',
    to: 'someone@other.example',
    cc: 'carol@gamma.example',
    hour: '11',
    body: 'Nothing to see here.',
  },
  {
    id: '019965b0-0000-7000-8000-000000000004',
    subject: 'Invoice 42',
    from: 'Delta Billing <delta@delta.example>',
    to: 'someone@other.example',
    hour: '12',
    body: 'Please pay within thirty days.',
  },
];

const FILES = FIXTURES.map((fixture) => {
  const name = `${fixture.id}--${b64(fixture.subject)}`;
  const raw = textEncoder.encode(rawMessage(fixture));
  return { name, raw, path: `${OBJECTS_PATH}/${DAY}/${name}` };
});

const fs = {
  async readdir(dir) {
    if (dir === OBJECTS_PATH) {
      return [{ name: DAY, path: `${OBJECTS_PATH}/${DAY}`, is_dir: true }];
    }
    if (dir === `${OBJECTS_PATH}/${DAY}`) {
      return FILES.map((file) => ({
        name: file.name, path: file.path, is_dir: false, size: file.raw.length, modified: 1789376400,
      }));
    }
    throw new Error(`No such directory: ${dir}`);
  },
  async read(at, opts = {}) {
    const file = FILES.find((item) => item.path === at);
    if (!file) throw new Error(`No such file: ${at}`);
    return new Blob([opts.byte_count ? file.raw.slice(0, opts.byte_count) : file.raw]);
  },
};

let root;
let calls;

const mount = async ({ prefs = {}, settings } = {}) => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  calls = [];
  const app = renderApp(root, {
    fs,
    mailPath: MAIL_PATH,
    objectsPath: OBJECTS_PATH,
    sample: true,
    account: { username: 'sample@puter.email' },
    settings: settings ?? createHostSettings(prefs),
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
  });
  await settle(300);
  return app;
};

const banner = () => root.querySelector('.priority-reminder');
const reminderTexts = () => [...root.querySelectorAll(
  '.priority-reminder-group:not(.priority-reminder-clone) .priority-reminder-item',
)].map((node) => node.textContent);
const reminderButton = (subject) => [...root.querySelectorAll(
  '.priority-reminder-group:not(.priority-reminder-clone) .priority-reminder-item',
)].find((node) => node.textContent === subject);
const replyButton = (label = 'Reply') => [...root.querySelectorAll('.msg-reply .btn')]
  .find((btn) => btn.textContent.trim() === label);

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  root?.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('priority reminder banner', () => {
  it('stays hidden with no rules and sits beside the search box', async () => {
    await mount();
    expect(banner()).not.toBeNull();
    expect(banner().hidden).toBe(true);
    expect(banner().previousElementSibling.classList.contains('search')).toBe(true);
    expect(banner().nextElementSibling.classList.contains('topbar-actions')).toBe(true);
    expect(reminderTexts()).toEqual([]);
  });

  it('shows recipient matches including Cc and opens the clicked message', async () => {
    await mount({ prefs: { remindRecipient: true } });
    await waitFor(() => reminderTexts().length === 2);

    expect(banner().hidden).toBe(false);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
    expect(banner().querySelector('.priority-reminder-label').textContent)
      .toContain('Priority reminders');
    expect(banner().querySelectorAll('.priority-reminder-group')).toHaveLength(2);
    const clone = banner().querySelector('.priority-reminder-clone');
    expect(clone.getAttribute('aria-hidden')).toBe('true');
    expect(clone.querySelectorAll('.priority-reminder-item')).toHaveLength(2);
    expect(reminderButton('Cc only notice').getAttribute('aria-label'))
      .toBe('Open reminder: Cc only notice');
    expect(reminderButton('Cc only notice').title).toBe('Cc only notice');

    reminderButton('Cc only notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Cc only notice');
    expect(root.querySelector('.msg-subject').textContent).toBe('Cc only notice');
    expect(banner().hidden).toBe(false);
  });

  it('applies host preference changes live, including keyword-only body matches', async () => {
    const app = await mount();
    expect(banner().hidden).toBe(true);

    await app.applyPreferences({ remindRecipient: false, remindSenders: 'beta bot, alice@alpha.example', remindKeywords: '' });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({ remindRecipient: false, remindSenders: '', remindKeywords: 'zephyr, invoice' });
    await waitFor(() => reminderTexts().includes('Cc only notice') && reminderTexts().includes('Invoice 42'));
    expect(reminderTexts()).toEqual(['Invoice 42', 'Cc only notice']);
    expect(banner().hidden).toBe(false);

    await app.applyPreferences({ remindRecipient: true, remindSenders: '', remindKeywords: '' });
    await waitFor(() => reminderTexts().length === 2 && reminderTexts().includes('Urgent renewal'));
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({ remindRecipient: false, remindSenders: '', remindKeywords: '' });
    expect(banner().hidden).toBe(true);
    expect(reminderTexts()).toEqual([]);

    await app.applyPreferences({
      remindRecipient: false,
      remindSenders: 'beta bot, alice@alpha.example',
      remindSendersEnabled: true,
      remindKeywords: 'zephyr',
      remindKeywordsEnabled: false,
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({
      remindRecipient: false,
      remindSenders: 'beta bot, alice@alpha.example',
      remindSendersEnabled: false,
      remindKeywords: 'zephyr',
      remindKeywordsEnabled: true,
    });
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    await app.applyPreferences({
      remindRecipient: false,
      remindSenders: 'beta bot, alice@alpha.example',
      remindSendersEnabled: false,
      remindKeywords: 'zephyr',
      remindKeywordsEnabled: false,
    });
    await waitFor(() => banner().hidden);
    expect(reminderTexts()).toEqual([]);
  });

  it('keeps each reminder until that message is replied to', async () => {
    await mount({ prefs: { remindRecipient: true } });
    await waitFor(() => reminderTexts().length === 2);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(1);
    expect(calls[0].prefill.kind).toBe('reply');
    expect(calls[0].prefill.repliedId).toBe(FIXTURES[0].id + '--' + b64('Urgent renewal'));
    calls[0].hooks.onReplied(calls[0].prefill.repliedId);

    expect(banner().hidden).toBe(false);
    expect(reminderTexts()).toEqual(['Cc only notice']);

    reminderButton('Cc only notice').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Cc only notice' && replyButton());
    replyButton().click();
    expect(calls).toHaveLength(2);
    expect(calls[1].prefill.repliedId).toBe(FIXTURES[1].id + '--' + b64('Cc only notice'));
    calls[1].hooks.onReplied(calls[1].prefill.repliedId);

    expect(banner().hidden).toBe(true);
    expect(reminderTexts()).toEqual([]);
    expect(root.querySelector('.priority-reminder-track').children).toHaveLength(0);
  });

  it('ends a reminder after the message body is read for the delayed-reading time', async () => {
    await mount({
      prefs: { remindRecipient: true, remindEndMode: 'read', remindReadSeconds: 1 },
    });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
    await settle(400);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await waitFor(() => reminderTexts().length === 1, 2500);
    expect(reminderTexts()).toEqual(['Cc only notice']);
    await settle(300);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('pauses and resets delayed reading when the message is closed', async () => {
    await mount({
      prefs: { remindRecipient: true, remindEndMode: 'read', remindReadSeconds: 1 },
    });
    await waitFor(() => reminderTexts().length === 2);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    await settle(500);
    root.querySelector('.msg-toolbar [aria-label="Back to list"]').click();
    await waitFor(() => !root.querySelector('.msg-subject'));
    await settle(800);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());
    await settle(350);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);
    await waitFor(() => reminderTexts().length === 1, 2000);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('applies end mode and reading time changes while a message is open', async () => {
    const app = await mount({
      prefs: { remindRecipient: true, remindEndMode: 'read', remindReadSeconds: 60 },
    });
    await waitFor(() => reminderTexts().length === 2);
    reminderButton('Urgent renewal').click();
    await waitFor(() => root.querySelector('.msg-subject')?.textContent === 'Urgent renewal' && replyButton());

    await app.applyPreferences({
      remindRecipient: true, remindEndMode: 'reply', remindReadSeconds: 1,
    });
    await settle(1200);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    await app.applyPreferences({
      remindRecipient: true, remindEndMode: 'read', remindReadSeconds: 1,
    });
    await waitFor(() => reminderTexts().length === 1, 2000);
    expect(reminderTexts()).toEqual(['Cc only notice']);
  });

  it('validates delayed reading in the standalone reminder dialog and saves it', async () => {
    const settings = createSettings('reminder-delay-dialog', memoryStorage());
    await mount({ settings });

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();

    const panel = document.querySelector('.reminder-panel');
    const endReply = panel.querySelector('#reminder-end-reply');
    const endRead = panel.querySelector('#reminder-end-read');
    const seconds = panel.querySelector('#reminder-read-seconds');
    expect(endReply.checked).toBe(true);
    expect(endRead.checked).toBe(false);
    expect(seconds.value).toBe('10');
    expect(seconds.disabled).toBe(true);

    endRead.click();
    expect(endRead.checked).toBe(true);
    expect(seconds.disabled).toBe(false);
    seconds.value = '0';
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBe(panel);
    expect(panel.querySelector('.reminder-error').hidden).toBe(false);
    expect(settings.get('remindEndMode', 'reply')).toBe('reply');

    seconds.value = '25';
    seconds.dispatchEvent(new Event('input', { bubbles: true }));
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindEndMode', 'reply')).toBe('read');
    expect(settings.get('remindReadSeconds', 10)).toBe(25);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const reopened = document.querySelector('.reminder-panel');
    expect(reopened.querySelector('#reminder-end-reply').checked).toBe(false);
    expect(reopened.querySelector('#reminder-end-read').checked).toBe(true);
    expect(reopened.querySelector('#reminder-read-seconds').value).toBe('25');
    expect(reopened.querySelector('#reminder-read-seconds').disabled).toBe(false);
    [...reopened.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
  });

  it('edits and saves reminder settings from the standalone gear menu', async () => {
    const settings = createSettings('reminder-dialog', memoryStorage());
    await mount({ settings });
    expect(banner().hidden).toBe(true);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    const menuItem = [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders'));
    expect(menuItem).toBeTruthy();
    menuItem.click();

    const panel = document.querySelector('.reminder-panel');
    expect(panel).not.toBeNull();
    const recipient = panel.querySelector('#reminder-recipient');
    const sendersEnabled = panel.querySelector('#reminder-senders-enabled');
    const senders = panel.querySelector('#reminder-senders');
    const keywordsEnabled = panel.querySelector('#reminder-keywords-enabled');
    const keywords = panel.querySelector('#reminder-keywords');
    expect(recipient.checked).toBe(false);
    expect(sendersEnabled.checked).toBe(false);
    expect(senders.disabled).toBe(true);
    expect(keywordsEnabled.checked).toBe(false);
    expect(keywords.disabled).toBe(true);
    recipient.checked = true;
    sendersEnabled.checked = true;
    sendersEnabled.dispatchEvent(new Event('change', { bubbles: true }));
    expect(senders.disabled).toBe(false);
    keywordsEnabled.checked = true;
    keywordsEnabled.dispatchEvent(new Event('change', { bubbles: true }));
    expect(keywords.disabled).toBe(false);
    senders.value = ' Alpha@Example.com， beta@example.com ; alpha@example.com\n';
    keywords.value = 'zephyr；invoice';

    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);

    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindRecipient', false)).toBe(true);
    expect(settings.get('remindSendersEnabled', false)).toBe(true);
    expect(settings.get('remindSenders', '')).toBe('Alpha@Example.com, beta@example.com');
    expect(settings.get('remindKeywordsEnabled', false)).toBe(true);
    expect(settings.get('remindKeywords', '')).toBe('zephyr, invoice');
    expect([...document.querySelectorAll('.toast')].map((node) => node.textContent).join(' '))
      .toContain('Priority reminder settings saved.');
    await waitFor(() => reminderTexts().length === 3);
    expect(reminderTexts()).toEqual(['Invoice 42', 'Cc only notice', 'Urgent renewal']);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const reopened = document.querySelector('.reminder-panel');
    expect(reopened.querySelector('#reminder-recipient').checked).toBe(true);
    expect(reopened.querySelector('#reminder-senders-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-senders').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-senders').value).toBe('Alpha@Example.com, beta@example.com');
    expect(reopened.querySelector('#reminder-keywords-enabled').checked).toBe(true);
    expect(reopened.querySelector('#reminder-keywords').disabled).toBe(false);
    expect(reopened.querySelector('#reminder-keywords').value).toBe('zephyr, invoice');
    expect(reopened.querySelector('#reminder-end-reply').checked).toBe(true);
    expect(reopened.querySelector('#reminder-end-read').checked).toBe(false);
    expect(reopened.querySelector('#reminder-read-seconds').value).toBe('10');
    [...reopened.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(reminderTexts()).toEqual(['Invoice 42', 'Cc only notice', 'Urgent renewal']);
  });

  it('keeps disabled rule text and infers legacy lists in the standalone dialog', async () => {
    const legacySettings = createSettings('reminder-dialog-legacy', memoryStorage());
    legacySettings.set('remindSenders', 'alice@alpha.example');
    legacySettings.set('remindKeywords', 'zephyr');
    await mount({ settings: legacySettings });
    await waitFor(() => reminderTexts().length === 2);
    expect(reminderTexts()).toEqual(['Cc only notice', 'Urgent renewal']);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const legacyPanel = document.querySelector('.reminder-panel');
    expect(legacyPanel.querySelector('#reminder-senders-enabled').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-senders').disabled).toBe(false);
    expect(legacyPanel.querySelector('#reminder-keywords-enabled').checked).toBe(true);
    expect(legacyPanel.querySelector('#reminder-keywords').disabled).toBe(false);
    [...legacyPanel.querySelectorAll('button')].find((node) => node.textContent.trim() === 'Cancel').click();
    await settle(30);
    root.remove();

    const settings = createSettings('reminder-dialog-disabled', memoryStorage());
    settings.set('remindSendersEnabled', false);
    settings.set('remindSenders', 'alice@alpha.example');
    settings.set('remindKeywordsEnabled', false);
    settings.set('remindKeywords', 'zephyr');
    await mount({ settings });
    await settle();
    expect(banner().hidden).toBe(true);

    root.querySelector('[aria-label="Settings"]').click();
    await settle(30);
    [...document.querySelectorAll('.menu .menu-item')]
      .find((node) => node.textContent.trim().startsWith('Priority reminders')).click();
    const panel = document.querySelector('.reminder-panel');
    const sendersEnabled = panel.querySelector('#reminder-senders-enabled');
    const senders = panel.querySelector('#reminder-senders');
    const keywordsEnabled = panel.querySelector('#reminder-keywords-enabled');
    const keywords = panel.querySelector('#reminder-keywords');
    expect(sendersEnabled.checked).toBe(false);
    expect(senders.disabled).toBe(true);
    expect(senders.value).toBe('alice@alpha.example');
    expect(keywordsEnabled.checked).toBe(false);
    expect(keywords.disabled).toBe(true);
    expect(keywords.value).toBe('zephyr');

    sendersEnabled.checked = true;
    sendersEnabled.dispatchEvent(new Event('change', { bubbles: true }));
    expect(senders.disabled).toBe(false);
    panel.querySelector('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(50);
    expect(document.querySelector('.reminder-panel')).toBeNull();
    expect(settings.get('remindSendersEnabled', false)).toBe(true);
    expect(settings.get('remindKeywordsEnabled', false)).toBe(false);
    expect(settings.get('remindSenders', '')).toBe('alice@alpha.example');
    expect(settings.get('remindKeywords', '')).toBe('zephyr');
    await waitFor(() => reminderTexts().length === 1);
    expect(reminderTexts()).toEqual(['Urgent renewal']);
  });
});
