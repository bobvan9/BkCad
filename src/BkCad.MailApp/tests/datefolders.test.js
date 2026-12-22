import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Every folder is divided into relative-date sections. Search results stay a
 * flat list, and a section that empties disappears.
 */

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));
const FIXED_NOW = new Date(2026, 11, 22, 15, 0, 0); // Tue Dec 22 2026, local

const enc = new TextEncoder();
const b64url = (text) => btoa(String.fromCharCode(...enc.encode(text)))
  .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const pad = (n) => String(n).padStart(2, '0');
const dayKey = (date) => `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
const RAW = (subject, date) => [
  'From: Ana Petrova <ana@example.com>',
  'To: sample@puter.com',
  `Subject: ${subject}`,
  `Date: ${date.toUTCString()}`,
  `Message-Id: <${b64url(subject)}@example.com>`,
  'Content-Type: text/plain; charset=utf-8',
  '',
  `Body of ${subject}.`,
].join('\r\n');

const OLD_DAY = '2026-11-01';
const OLD_SUBJECT = 'Old archive';
const OLD_NAME = `01900000-0000-7000-8000-000000000099--${b64url(OLD_SUBJECT)}`;
const OLD_RAW = [
  'From: Archive <archive@example.com>',
  'To: sample@puter.com',
  `Subject: ${OLD_SUBJECT}`,
  'Date: Sun, 01 Nov 2026 09:00:00 +0000',
  'Content-Type: text/plain; charset=utf-8',
  '',
  'A message from more than a month ago.',
].join('\r\n');

let root;

const seedMailbox = async ({ old = true } = {}) => {
  const mailbox = createSampleMailbox();
  if (!old) return mailbox;
  const oldPath = `${mailbox.objectsPath}/${OLD_DAY}/${OLD_NAME}`;
  const oldModified = Math.floor(new Date(2026, 10, 1, 9, 0, 0).getTime() / 1000);
  await mailbox.fs.write(oldPath, new Blob([OLD_RAW]));
  return {
    ...mailbox,
    fs: {
      ...mailbox.fs,
      readdir: async (path) => (await mailbox.fs.readdir(path)).map((item) =>
        (item.path === oldPath ? { ...item, modified: oldModified } : item)),
    },
  };
};

const mount = async ({ old = true, pageSize, customFolders, lang } = {}) => {
  if (lang) globalThis.__bkcadMail = { lang };
  const mailbox = await seedMailbox({ old });
  renderApp(root, {
    ...mailbox,
    sample: true,
    account: { username: 'sample' },
    ...(pageSize ? { pageSize } : {}),
    ...(customFolders ? { customFolders } : {}),
  });
  await settle(400);
  return mailbox;
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const sections = () => [...root.querySelectorAll('.date-section')].filter((section) => !section.hidden);
const labels = () => sections().map((section) => section.querySelector('.date-sep').textContent);
const subjects = () => rows().map((row) => row.querySelector('.row-subject').textContent);
const nav = (label) => [...root.querySelectorAll('.nav-item')]
  .find((item) => item.querySelector('.nav-label')?.textContent === label);
const openFolder = async (label) => { nav(label).click(); await settle(); };
const search = async (text) => {
  const input = root.querySelector('.search-input');
  input.value = text;
  input.dispatchEvent(new Event('input', { bubbles: true }));
  await settle(700);
};
const rowAction = (row, prefix) => [...row.querySelectorAll('.row-action')]
  .find((button) => (button.getAttribute('aria-label') || '').startsWith(prefix));

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FIXED_NOW);
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  vi.useRealTimers();
  delete globalThis.__bkcadMail;
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('inbox date sections', () => {
  it('groups the inbox into today, yesterday, the day before, 3 days, a week and a month', async () => {
    await mount();
    expect(labels()).toEqual([
      'Today', 'Yesterday', 'Day before yesterday', '3 days ago', 'A week ago', 'A month ago',
    ]);
    for (const section of sections()) {
      expect(section.getAttribute('role')).toBe('group');
      expect(section.getAttribute('aria-label')).toBe(section.querySelector('.date-sep').textContent);
      expect(section.querySelector('.date-sep').getAttribute('aria-hidden')).toBe('true');
      expect(section.querySelectorAll('.row').length).toBeGreaterThan(0);
    }
    const counts = Object.fromEntries(sections().map((section) =>
      [section.dataset.dateGroup, section.querySelectorAll('.row').length]));
    expect(counts).toEqual({
      today: 4,
      yesterday: 3,
      dayBeforeYesterday: 3,
      threeDaysAgo: 3,
      weekAgo: 1,
      monthAgo: 1,
    });
    // Every row lives inside its section, never as a loose child of the listbox.
    expect(rows()).toHaveLength(15);
    expect(root.querySelectorAll('.msglist-options > .row')).toHaveLength(0);
    expect(sections().at(-1).querySelector('.row-subject').textContent).toBe(OLD_SUBJECT);
  });

  it('labels the sections in Chinese when asked for', async () => {
    await mount({ lang: 'zh' });
    expect(labels()).toEqual(['今天', '昨天', '前天', '三天前', '一周前', '一个月前']);
  });

  it('adds older sections as Load older messages brings them in', async () => {
    await mount({ pageSize: 5 });
    expect(labels()).toEqual(['Today', 'Yesterday']);
    while (root.querySelector('.btn-more')) {
      root.querySelector('.btn-more').click();
      await settle();
    }
    expect(labels()).toEqual([
      'Today', 'Yesterday', 'Day before yesterday', '3 days ago', 'A week ago', 'A month ago',
    ]);
    expect(rows()).toHaveLength(15);
  });

  it('groups every folder, including Trash, while search results stay flat', async () => {
    await mount();
    await search('walkthrough');
    expect(root.querySelectorAll('.date-section')).toHaveLength(0);
    expect(rows().length).toBeGreaterThan(0);
    expect(root.querySelectorAll('.msglist-options > .row').length).toBe(rows().length);

    await search('');
    expect(labels()).toEqual([
      'Today', 'Yesterday', 'Day before yesterday', '3 days ago', 'A week ago', 'A month ago',
    ]);

    rowAction(rows()[0], 'Delete').click();
    await settle(400);
    await openFolder('Trash');
    expect(rows()).toHaveLength(1);
    expect(root.querySelectorAll('.date-section')).toHaveLength(1);
    expect(root.querySelectorAll('.msglist-options > .row')).toHaveLength(0);
    expect(rows()[0].closest('.date-section')).not.toBe(null);

    await openFolder('Inbox');
    expect(labels()).toEqual([
      'Today', 'Yesterday', 'Day before yesterday', '3 days ago', 'A week ago', 'A month ago',
    ]);
  });

  it('drops a section once its last message is moved away', async () => {
    await mount();
    const oldSection = root.querySelector('.date-section[data-date-group="monthAgo"]');
    const oldRow = oldSection.querySelector('.row');
    rowAction(oldRow, 'Delete').click();
    await settle(400);
    expect(root.querySelector('.date-section[data-date-group="monthAgo"]')).toBeNull();
    expect(labels()).toEqual([
      'Today', 'Yesterday', 'Day before yesterday', '3 days ago', 'A week ago',
    ]);
    expect(root.querySelectorAll('.row')).toHaveLength(14);
  });

  it('groups custom server folders by date as well', async () => {
    const RULE = 'f-UnVsZQ';
    const mailbox = createSampleMailbox();
    const today = new Date(2026, 11, 22, 9, 30, 0);
    const yesterday = new Date(2026, 11, 21, 9, 30, 0);
    const entries = [
      { subject: 'Rule inbox today', date: today },
      { subject: 'Rule inbox yesterday', date: yesterday },
    ];
    const modified = new Map();
    for (const [index, entry] of entries.entries()) {
      const name = `01900000-0000-7000-8000-0000000000b${index}--${b64url(entry.subject)}`;
      const path = `${mailbox.mailPath}/${RULE}/${dayKey(entry.date)}/${name}`;
      await mailbox.fs.write(path, new Blob([RAW(entry.subject, entry.date)]));
      modified.set(path, Math.floor(entry.date.getTime() / 1000));
    }
    renderApp(root, {
      ...mailbox,
      fs: {
        ...mailbox.fs,
        readdir: async (path) => (await mailbox.fs.readdir(path)).map((item) =>
          (modified.has(item.path) ? { ...item, modified: modified.get(item.path) } : item)),
      },
      sample: true,
      account: { username: 'sample' },
      customFolders: [{ box: RULE, name: 'Rule Inbox', path: 'Rule Inbox', depth: 0 }],
    });
    await settle(400);
    await openFolder('Rule Inbox');
    expect(labels()).toEqual(['Today', 'Yesterday']);
    expect(rows().map((row) => row.querySelector('.row-subject').textContent))
      .toEqual(['Rule inbox today', 'Rule inbox yesterday']);
    expect(root.querySelectorAll('.msglist-options > .row')).toHaveLength(0);
  });

  it('keeps the same row nodes and keyboard place across the reader', async () => {
    await mount();
    const row = root.querySelector('.date-section[data-date-group="yesterday"] .row');
    row.click();
    await settle(450);
    root.querySelector('[aria-label="Back to list"]').click();
    expect(root.contains(row)).toBe(true);
    expect(document.activeElement).toBe(row);
    expect(labels()[1]).toBe('Yesterday');
  });
});
