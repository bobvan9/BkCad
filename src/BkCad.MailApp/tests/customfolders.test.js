import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Custom folders that live on the mail server. The desktop host lists them and
 * the shell draws them under the built-in boxes, reads them from their own
 * directories under `.mail`, and lets messages be moved in and out of them --
 * always by moving files, never by deleting one.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

const enc = new TextEncoder();
const b64url = (text) => btoa(String.fromCharCode(...enc.encode(text)))
  .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const WORK = 'f-V29yaw';
const WORK_2026 = 'f-V29yawLzIwMjY';
const FOLDERS = [
  { box: WORK, name: 'Work', path: 'Work', depth: 0 },
  { box: WORK_2026, name: '2026', path: 'Work/2026', depth: 1 },
];

const rawMessage = (subject, from = 'Ana Petrova <ana@example.com>') => [
  `From: ${from}`,
  'To: sample@puter.com',
  `Subject: ${subject}`,
  `Date: Thu, 18 Dec 2026 09:30:00 +0000`,
  `Message-Id: <${b64url(subject)}@example.com>`,
  'MIME-Version: 1.0',
  'Content-Type: text/plain; charset=utf-8',
  '',
  `Body of ${subject}.`,
].join('\r\n');

const seed = (fs, mailPath, box, day, id, subject, from) =>
  fs.write(`${mailPath}/${box}/${day}/${id}--${b64url(subject)}`, new Blob([rawMessage(subject, from)]));

let root;

const setup = async ({ customFolders = FOLDERS, seedFolder = true } = {}) => {
  const sample = createSampleMailbox();
  const deletes = [];
  const fs = {
    ...sample.fs,
    delete: async (...args) => { deletes.push(args); return sample.fs.delete(...args); },
  };
  if (seedFolder) {
    await seed(fs, sample.mailPath, WORK, '2026-12-18', '01900000-0000-7000-8000-000000000001',
      'Server folder note');
  }
  renderApp(root, {
    fs,
    mailPath: sample.mailPath,
    objectsPath: sample.objectsPath,
    sample: true,
    account: { username: 'sample' },
    customFolders,
  });
  await settle(400);
  return { fs, mailPath: sample.mailPath, objectsPath: sample.objectsPath, deletes };
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const subjects = () => rows().map((row) => row.querySelector('.row-subject').textContent);
const nav = (label) => [...root.querySelectorAll('.nav-item')]
  .find((item) => item.textContent.includes(label));
const customNavs = () => [...root.querySelectorAll('.nav-item.is-custom')];
const navCustom = (label) => customNavs().find((item) => item.querySelector('.nav-label').textContent === label);
const openFolder = async (label) => { nav(label).click(); await settle(); };
const openCustom = async (label) => { navCustom(label).click(); await settle(); };
const lastToast = () => [...document.querySelectorAll('.toast')].pop()?.textContent ?? '';
const rowFor = (subject) => rows()
  .find((row) => row.querySelector('.row-subject').textContent === subject);
const rowAction = (row, prefix) => [...row.querySelectorAll('.row-action')]
  .find((button) => (button.getAttribute('aria-label') || '').startsWith(prefix));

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

const foldersNotice = (folders) =>
  globalThis.dispatchEvent(new CustomEvent('bkcad-host-notice', {
    detail: { type: 'notice', kind: 'mail-folders', folders },
  }));

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
  delete globalThis.__bkcadMail;
});

describe('custom folders from the mail server', () => {
  it('are listed under the built-in boxes, indented by their depth on the server', async () => {
    await setup({
      customFolders: [
        ...FOLDERS,
        { box: 'not-a-custom', name: 'Ignored' },
        { box: 'f-', name: 'Empty id' },
        { box: 'f-abc', name: '' },
        { box: WORK, name: 'Duplicate' },
        null,
      ],
    });

    expect(customNavs().map((item) => item.querySelector('.nav-label').textContent))
      .toEqual(['Work', '2026']);
    expect(customNavs()[0].style.getPropertyValue('--depth')).toBe('0');
    expect(customNavs()[1].style.getPropertyValue('--depth')).toBe('1');
    // Built-in boxes stay above the hairline, custom folders below it.
    expect(root.querySelectorAll('.nav-item:not(.is-custom)')).toHaveLength(4);
    const sep = root.querySelector('.nav-sep');
    expect(sep).not.toBeNull();
    expect(sep.previousElementSibling.classList.contains('is-custom')).toBe(false);
    expect(sep.nextElementSibling).toBe(customNavs()[0]);
  });

  it('shows no hairline when the server has no custom folders', async () => {
    await setup({ customFolders: [] });
    expect(customNavs()).toHaveLength(0);
    expect(root.querySelector('.nav-sep')).toBeNull();
  });

  it('adds and removes custom folders announced by the host while the app is open', async () => {
    const { fs, mailPath } = await setup({ customFolders: [FOLDERS[0]] });
    const LATER = { box: 'f-TGF0ZQ', name: 'Later', path: 'Later', depth: 0 };
    await seed(fs, mailPath, LATER.box, '2026-12-18', '01900000-0000-7000-8000-000000000002',
      'Late folder note');

    foldersNotice([...FOLDERS, LATER]);
    await settle(150);
    expect(customNavs().map((item) => item.querySelector('.nav-label').textContent))
      .toEqual(['Work', '2026', 'Later']);
    await openCustom('Later');
    expect(subjects()).toEqual(['Late folder note']);
    const row = rowFor('Late folder note');
    expect([...row.querySelectorAll('.row-action')]
      .some((button) => (button.getAttribute('aria-label') || '').startsWith('Delete'))).toBe(true);

    // Removing the folder on screen sends the reader back to the inbox.
    foldersNotice([FOLDERS[0]]);
    await settle(300);
    expect(customNavs().map((item) => item.querySelector('.nav-label').textContent))
      .toEqual(['Work']);
    expect(root.querySelector('.nav-item[aria-current="true"]').textContent).toContain('Inbox');
    expect(rows().length).toBeGreaterThan(0);

    foldersNotice([]);
    await settle(150);
    expect(customNavs()).toHaveLength(0);
    expect(root.querySelector('.nav-sep')).toBeNull();
  });

  it('opens a custom folder and lists its messages, and says so when one is empty', async () => {
    await setup();
    await openCustom('Work');
    expect(subjects()).toEqual(['Server folder note']);
    expect(root.querySelector('.list-meta').textContent).toBe('1 message');
    expect(root.querySelector('.folder-note')).toBeNull();

    await openCustom('2026');
    expect(rows()).toHaveLength(0);
    expect(root.querySelector('.center').textContent).toContain('This folder is empty.');
    expect(root.querySelector('.center').textContent)
      .toContain('Messages in this folder on the mail server appear here.');
  });

  it('moves messages into a custom folder and out of it again, without deleting any file', async () => {
    const { deletes } = await setup();
    const before = rows().length;
    const moved = rows()[0];
    const movedSubject = moved.querySelector('.row-subject').textContent;
    expect(await drag(moved, 'Work')).toBe(true);
    expect(lastToast()).toMatch(/Moved (1 message|\d+ messages) to Work\./);
    expect(rows()).toHaveLength(before - 1);
    expect(rows()).not.toContain(moved);

    await openCustom('Work');
    expect(subjects()).toContain(movedSubject);
    const row = rowFor(movedSubject);

    // Out of a custom folder, Starred is not a place a row can land.
    expect(await drag(row, 'Starred')).toBe(false);
    expect(await drag(row, 'Trash')).toBe(true);
    expect(lastToast()).toMatch(/Moved .* to Trash\./);
    expect(subjects()).not.toContain(movedSubject);

    await openCustom('Work');
    expect(subjects()).not.toContain(movedSubject);
    await openFolder('Trash');
    expect(subjects()).toContain(movedSubject);
    expect(deletes).toEqual([]);
  });

  it('offers move-to-Trash on its rows, and Restore brings the mail back there', async () => {
    const { deletes } = await setup();
    await openCustom('Work');
    const row = rowFor('Server folder note');
    const actions = [...row.querySelectorAll('.row-action')]
      .map((button) => button.getAttribute('aria-label') || '');
    expect(actions.some((label) => label.startsWith('Delete'))).toBe(true);
    expect(actions.some((label) => label.startsWith('Archive'))).toBe(false);
    expect(actions.some((label) => /forever|empty/i.test(label))).toBe(false);

    rowAction(row, 'Delete').click();
    await settle();
    expect(subjects()).not.toContain('Server folder note');

    await openFolder('Trash');
    expect(subjects()).toContain('Server folder note');
    const trashed = rowFor('Server folder note');
    const trashActions = [...trashed.querySelectorAll('.row-action')]
      .map((button) => button.getAttribute('aria-label') || '');
    expect(trashActions.some((label) => label.startsWith('Restore'))).toBe(true);
    expect(trashActions.some((label) => /delete/i.test(label))).toBe(false);
    expect(root.querySelector('.folder-note').textContent)
      .toContain('BkCad never deletes messages on the mail server');

    rowAction(trashed, 'Restore').click();
    await settle();
    expect(subjects()).not.toContain('Server folder note');
    expect(root.querySelector('.center').textContent).toContain('Trash is empty.');

    await openCustom('Work');
    expect(subjects()).toContain('Server folder note');
    expect(deletes).toEqual([]);
  });

  it('keeps the server\u2019s folder name as written, even when it matches a UI word in Chinese', async () => {
    globalThis.__bkcadMail = { lang: 'zh' };
    await setup({
      customFolders: [{ box: 'f-VHJhc2g', name: 'Trash', path: 'Trash', depth: 0 }],
      seedFolder: false,
    });
    const custom = customNavs()[0];
    expect(custom.querySelector('.nav-label').textContent).toBe('Trash');
    // The built-in Trash beside it is translated as usual.
    expect(nav('垃圾箱')).toBeTruthy();
    await openCustom('Trash');
    expect(root.querySelector('.center').textContent).toContain('此文件夹为空。');
  });
});
