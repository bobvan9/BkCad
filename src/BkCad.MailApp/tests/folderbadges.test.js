import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * Unread badges belong on every folder that can hold unread mail: the inbox,
 * Starred, Snoozed, Trash and custom server folders. Sent and Drafts keep
 * their own rules, and the window title counts the inbox alone.
 */

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));
const waitFor = async (predicate, timeout = 3500) => {
  const started = Date.now();
  while (Date.now() - started < timeout) {
    if (predicate()) return true;
    await settle(60);
  }
  return predicate();
};

const enc = new TextEncoder();
const b64url = (text) => btoa(String.fromCharCode(...enc.encode(text)))
  .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const WORK = 'f-V29yaw';
const FOLDERS = [{ box: WORK, name: 'Work', path: 'Work', depth: 0 }];
const WORK_DAY = '2026-12-18';
const WORK_NAME = `01900000-0000-7000-8000-000000000011--${b64url('Server folder note')}`;
const RAW = (subject, from = 'Ana Petrova <ana@example.com>') => [
  `From: ${from}`,
  'To: sample@puter.com',
  `Subject: ${subject}`,
  'Date: Fri, 18 Dec 2026 09:30:00 +0000',
  `Message-Id: <${b64url(subject)}@example.com>`,
  'Content-Type: text/plain; charset=utf-8',
  '',
  `Body of ${subject}.`,
].join('\r\n');

let root;

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const rowFor = (subject) => rows()
  .find((row) => row.querySelector('.row-subject').textContent === subject);
const nav = (label) => [...root.querySelectorAll('.nav-item')]
  .find((item) => item.querySelector('.nav-label')?.textContent === label);
const badge = (label) => nav(label)?.querySelector('.nav-count').textContent;
const openFolder = async (label) => { nav(label).click(); await settle(); };

const dragEvent = (type) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  event.dataTransfer = { setData: () => {}, effectAllowed: '', dropEffect: '' };
  return event;
};
const drag = async (row, label) => {
  row.dispatchEvent(dragEvent('dragstart'));
  const target = nav(label);
  const over = dragEvent('dragover');
  target.dispatchEvent(over);
  const accepted = over.defaultPrevented;
  target.dispatchEvent(dragEvent('drop'));
  row.dispatchEvent(dragEvent('dragend'));
  await settle();
  return accepted;
};
const undoLast = async () => {
  [...document.querySelectorAll('.toast-action')].at(-1).click();
  await settle();
};

const mountSample = async ({ seedWork = false, extra = {} } = {}) => {
  const mailbox = createSampleMailbox();
  if (seedWork) {
    await mailbox.fs.write(`${mailbox.mailPath}/${WORK}/${WORK_DAY}/${WORK_NAME}`,
      new Blob([RAW('Server folder note')]));
  }
  renderApp(root, {
    ...mailbox,
    sample: true,
    account: { username: 'sample' },
    ...(seedWork ? { customFolders: FOLDERS } : {}),
    ...extra,
  });
  await settle(400);
  return mailbox;
};

beforeEach(() => {
  window.localStorage.clear();
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
  window.localStorage.clear();
  delete globalThis.__bkcadMail;
  delete globalThis.chrome;
});

describe('unread badges across folders', () => {
  it('starts with the inbox count on the inbox and the tab title only', async () => {
    await mountSample();
    expect(badge('Inbox')).toBe('14');
    expect(badge('Starred')).toBe('');
    expect(badge('Snoozed')).toBe('');
    expect(badge('Trash')).toBe('');
    expect(document.title).toBe('Mail (14)');
  });

  it('shows moved unread mail on Trash, takes the count off the inbox, and undo reverses both', async () => {
    await mountSample();
    const subject = rows()[0].querySelector('.row-subject').textContent;
    await drag(rows()[0], 'Trash');
    expect(badge('Inbox')).toBe('13');
    expect(badge('Trash')).toBe('1');
    expect(document.title).toBe('Mail (13)');

    await undoLast();
    expect(badge('Inbox')).toBe('14');
    expect(badge('Trash')).toBe('');
    expect(document.title).toBe('Mail (14)');
    expect(rowFor(subject)).toBeTruthy();
  });

  it('counts unread starred inbox mail on Starred and updates on star, read and unstar', async () => {
    await mountSample();
    const row = rows()[0];
    row.querySelector('.star-btn').click();
    await settle(80);
    expect(badge('Starred')).toBe('1');
    expect(badge('Inbox')).toBe('14');

    row.querySelector('.read-toggle').click();
    await settle();
    expect(badge('Starred')).toBe('');
    expect(badge('Inbox')).toBe('13');
    expect(document.title).toBe('Mail (13)');

    row.querySelector('.read-toggle').click();
    await settle();
    expect(badge('Starred')).toBe('1');
    expect(badge('Inbox')).toBe('14');

    row.querySelector('.star-btn').click();
    await settle(80);
    expect(badge('Starred')).toBe('');
    expect(badge('Inbox')).toBe('14');
  });

  it('takes a starred message off Starred when trashed and puts it back on undo', async () => {
    await mountSample();
    const row = rows()[0];
    row.querySelector('.star-btn').click();
    await settle(80);
    expect(badge('Starred')).toBe('1');

    await drag(rowFor(row.querySelector('.row-subject').textContent), 'Trash');
    expect(badge('Inbox')).toBe('13');
    expect(badge('Starred')).toBe('');
    expect(badge('Trash')).toBe('1');

    await undoLast();
    expect(badge('Inbox')).toBe('14');
    expect(badge('Starred')).toBe('1');
    expect(badge('Trash')).toBe('');
  });

  it('moves the unread count to Snoozed while a message is snoozed', async () => {
    await mountSample();
    const row = rows()[0];
    [...row.querySelectorAll('.row-action')].find((button) => button.title === 'Snooze').click();
    await settle(120);
    const preset = [...document.querySelectorAll('.snooze-preset')]
      .find((node) => node.textContent.includes('Tomorrow 08:00'))
      ?? document.querySelector('.snooze-preset');
    preset.click();
    await settle(400);
    expect(badge('Inbox')).toBe('13');
    expect(badge('Snoozed')).toBe('1');
    // The tab title carries the whole-mailbox total, so snoozed mail still
    // counts there even though it left the inbox.
    expect(document.title).toBe('Mail (14)');

    await undoLast();
    expect(badge('Inbox')).toBe('14');
    expect(badge('Snoozed')).toBe('');
  });

  it('lets reading a message in Trash clear the Trash badge without changing the tab title', async () => {
    await mountSample();
    await drag(rows()[0], 'Trash');
    expect(badge('Inbox')).toBe('13');
    expect(badge('Trash')).toBe('1');

    await openFolder('Trash');
    root.querySelector('.row .read-toggle').click();
    await settle();
    expect(badge('Trash')).toBe('');
    expect(badge('Inbox')).toBe('13');
    expect(document.title).toBe('Mail (13)');
  });

  it('counts custom folder unread mail there, and moving mail in and out keeps both counts right', async () => {
    await mountSample({ seedWork: true });
    await openFolder('Work');
    expect(rows()).toHaveLength(1);
    expect(root.querySelectorAll('.date-section')).toHaveLength(1);
    expect(badge('Work')).toBe('1');
    expect(badge('Inbox')).toBe('14');

    await drag(rows()[0], 'Trash');
    expect(badge('Work')).toBe('');
    expect(badge('Trash')).toBe('1');
    await undoLast();
    expect(badge('Work')).toBe('1');
    expect(badge('Trash')).toBe('');

    await openFolder('Inbox');
    await drag(rows()[0], 'Work');
    expect(badge('Inbox')).toBe('13');
    expect(badge('Work')).toBe('2');
    await undoLast();
    expect(badge('Inbox')).toBe('14');
    expect(badge('Work')).toBe('1');
  });

  // The account badge, the tab title and the tray badge all answer how much of
  // the mailbox is still unread, so each is the sum of every folder holding
  // mail that still waits -- the inbox, Snoozed and custom server folders --
  // with each message counted once. Trash is mail already thrown away.
  const accountTotal = () => ['Inbox', 'Snoozed', 'Work']
    .reduce((sum, label) => sum + Number(badge(label) || 0), 0);

  it('adds up unread mail across every folder beside the account name', async () => {
    await mountSample({ seedWork: true });
    const brandBadge = () => root.querySelector('.brand-count');
    expect(brandBadge()).not.toBeNull();
    expect(brandBadge().hidden).toBe(false);
    // A custom folder only reports what it holds once it has been listed; the
    // desktop host hands the same ids over for every folder at start-up.
    await openFolder('Work');
    expect(brandBadge().textContent).toBe('15');
    expect(brandBadge().textContent).toBe(String(accountTotal()));

    // Trashed mail is already thrown away: it keeps its own Trash badge but
    // leaves both the account total and the tab title.
    await openFolder('Inbox');
    await drag(rows()[0], 'Trash');
    expect(badge('Trash')).toBe('1');
    expect(brandBadge().textContent).toBe(String(accountTotal()));
    expect(brandBadge().textContent).toBe('14');
    expect(document.title).toBe('Mail (14)');

    await openFolder('Trash');
    root.querySelector('.row .read-toggle').click();
    await settle();
    expect(brandBadge().textContent).toBe('14');
  });

  it('hides the account-name badge when the whole mailbox is read', async () => {
    await mountSample();
    const brandBadge = () => root.querySelector('.brand-count');
    expect(brandBadge().hidden).toBe(false);

    root.querySelector('[aria-label="Mark all as read"]').click();
    expect(await waitFor(() => brandBadge().hidden)).toBe(true);
    expect(brandBadge().textContent).toBe('');
  });

  it('leaves Sent out of unread counts and keeps the draft count on Drafts', async () => {
    const mailbox = createSampleMailbox();
    const drafts = createDraftStore('sample', memoryStorage());
    drafts.save({
      id: 'd1', updated: Date.now(), attachments: 0, domain: 'puter.email',
      to: '', cc: '', subject: 'Half done', body: 'soon',
      html: '', inReplyTo: '', references: '',
    });
    const sentDay = '2026-12-22';
    const sentName = `01900000-0000-7000-8000-000000000021--${b64url('Sent note')}`;
    await mailbox.fs.write(`${mailbox.mailPath}/sent/${sentDay}/${sentName}`,
      new Blob([RAW('Sent note', 'Me <sample@puter.com>')]));
    renderApp(root, {
      ...mailbox,
      sample: true,
      account: { username: 'sample' },
      drafts,
      onCompose: () => {},
    });
    await settle(400);
    expect(badge('Sent')).toBe('');
    expect(badge('Drafts')).toBe('1');
    expect(badge('Inbox')).toBe('14');
    expect(document.title).toBe('Mail (14)');

    await openFolder('Sent');
    expect(rows()).toHaveLength(1);
    expect(badge('Sent')).toBe('');
  });
});

describe('unread badges from the desktop host index', () => {
  const INBOX_ID = '019965b0-0000-7000-8000-000000000001';
  const DAY = '2026-09-14';
  const NAME = `${INBOX_ID}--${b64url('Photo')}`;
  const mailPath = '/tester/.mail';
  const objectsPath = `${mailPath}/objects`;
  const path = `${objectsPath}/${DAY}/${NAME}`;
  const raw = enc.encode([
    'From: Ana Petrova <ana@example.com>',
    'To: tester@example.com',
    'Subject: Photo',
    'Date: Mon, 14 Sep 2026 09:00:00 +0000',
    '',
    'Hi,',
  ].join('\r\n'));
  const fs = {
    async readdir(dir) {
      if (dir === objectsPath) return [{ name: DAY, path: `${objectsPath}/${DAY}`, is_dir: true }];
      if (dir === `${objectsPath}/${DAY}`) {
        return [{ name: NAME, path, is_dir: false, size: raw.length, modified: 1789376400 }];
      }
      throw new Error(`No such directory: ${dir}`);
    },
    async read(at, opts = {}) {
      if (at !== path) throw new Error(`No such file: ${at}`);
      return new Blob([opts.byte_count ? raw.slice(0, opts.byte_count) : raw]);
    },
  };

  let posted;
  let onHostMessage;
  let folderMap;

  const fakeWebview = {
    addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
    postMessage(message) {
      posted.push(message);
      if (message.id == null) return;
      let result;
      if (message.type === 'mail.replied' || message.type === 'mail.sync') result = [];
      else if (message.type === 'mail.folderIds') result = folderMap;
      if (result === undefined) return;
      onHostMessage?.({ data: { id: message.id, ok: true, result } });
    },
  };

  beforeEach(() => {
    posted = [];
    folderMap = {
      inbox: [INBOX_ID],
      snoozed: ['019965b0-0000-7000-8000-000000000002'],
      trash: ['019965b0-0000-7000-8000-000000000003', '019965b0-0000-7000-8000-000000000004'],
      sent: ['019965b0-0000-7000-8000-000000000005'],
      [WORK]: ['019965b0-0000-7000-8000-000000000006'],
    };
    globalThis.chrome = { webview: fakeWebview };
  });

  it('shows unread counts for folders that were never opened and ignores Sent', async () => {
    renderApp(root, {
      fs, mailPath, objectsPath, sample: false, account: { username: 'tester' },
      drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
      customFolders: FOLDERS,
    });
    expect(await waitFor(() => badge('Work') === '1' && badge('Trash') === '2')).toBe(true);
    expect(badge('Inbox')).toBe('1');
    expect(badge('Snoozed')).toBe('1');
    expect(badge('Sent')).toBe('');
    // Inbox + Snoozed + Work, with the two trashed messages left out.
    expect(document.title).toBe('Mail (3)');
    expect(posted.some((message) => message.type === 'mail.folderIds')).toBe(true);

    const row = root.querySelector('.row');
    expect(row).not.toBeNull();
    row.querySelector('.star-btn').click();
    await settle(80);
    expect(badge('Starred')).toBe('1');
  });

  it('caps the account-name badge at 99+ for a very large inbox', async () => {
    folderMap = {
      inbox: Array.from({ length: 120 },
        (_, i) => `019965b0-0000-7000-8000-${String(i).padStart(12, '0')}`),
      snoozed: [], trash: [], sent: [], [WORK]: [],
    };
    renderApp(root, {
      fs, mailPath, objectsPath, sample: false, account: { username: 'tester' },
      drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
      customFolders: FOLDERS,
    });
    const brandBadge = () => root.querySelector('.brand-count');
    expect(await waitFor(() => brandBadge()?.textContent === '99+')).toBe(true);
    expect(brandBadge().hidden).toBe(false);
  });

  it('reports the whole-mailbox unread total to the desktop tray badge', async () => {
    renderApp(root, {
      fs, mailPath, objectsPath, sample: false, account: { username: 'tester' },
      drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
      customFolders: FOLDERS,
    });
    const reports = () => posted.filter((message) => message.type === 'mail.unread');
    // Inbox + Snoozed + Work; the two trashed messages never reach the tray.
    expect(await waitFor(() => reports().at(-1)?.count === 3)).toBe(true);
    expect(reports().every((message) => message.id == null)).toBe(true);
    const count = reports().length;

    // Unrelated count refreshes with the same total stay quiet.
    root.querySelector('.row .star-btn').click();
    await settle(150);
    expect(reports().length).toBe(count);

    root.querySelector('.row .read-toggle').click();
    expect(await waitFor(() => reports().at(-1)?.count === 2)).toBe(true);

    root.querySelector('.row .read-toggle').click();
    expect(await waitFor(() => reports().at(-1)?.count === 3)).toBe(true);
  });

  it('does not report a tray badge count for the sample mailbox', async () => {
    const samplePosted = [];
    globalThis.chrome = {
      webview: {
        addEventListener() {},
        postMessage(message) { samplePosted.push(message); },
      },
    };
    const mailbox = createSampleMailbox();
    renderApp(root, { ...mailbox, sample: true, account: { username: 'sample' } });
    await settle(400);
    expect(samplePosted.some((message) => message.type === 'mail.unread')).toBe(false);
  });
});
