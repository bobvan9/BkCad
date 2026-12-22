import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';
import { dayFolder, mailFilename } from '../src/lib/mailbox.js';

/**
 * The desktop host syncs with the server in the background and lists its
 * local store quietly; `mail-sync` reloads the folder on screen and
 * `storage-trimmed` lists it again after old local copies were removed.
 */

const settle = (ms = 60) => new Promise((resolve) => setTimeout(resolve, ms));

let root;
let mailbox;

const WORK = 'f-V29yaw';

const mount = async ({ customFolders } = {}) => {
  mailbox = createSampleMailbox();
  renderApp(root, {
    fs: mailbox.fs,
    mailPath: mailbox.mailPath,
    objectsPath: mailbox.objectsPath,
    sample: true,
    account: { username: 'sample' },
    drafts: createDraftStore('sample', memoryStorage()),
    onCompose: () => {},
    ...(customFolders ? { customFolders } : {}),
  });
  await settle(250);
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const subjects = () => rows().map((row) => row.querySelector('.row-subject').textContent);
const nav = (label) => [...root.querySelectorAll('.nav-item')].find((item) => item.textContent.includes(label));

const deliver = async (folder, subject, id) => {
  const at = new Date();
  const name = mailFilename(subject, at);
  const raw = [
    'From: Server Sender <sender@example.com>',
    'To: sample@example.com',
    `Subject: ${subject}`,
    `Message-ID: <${id}@example.com>`,
    `Date: ${at.toUTCString()}`,
    '',
    'Body',
  ].join('\r\n');
  const base = folder === 'inbox' ? mailbox.objectsPath : `${mailbox.mailPath}/${folder}`;
  await mailbox.fs.write(`${base}/${dayFolder(at)}/${name}`, new Blob([raw], { type: 'message/rfc822' }));
  return { name, at };
};

const syncNotice = (box, more = true, added = 10) =>
  globalThis.dispatchEvent(new CustomEvent('bkcad-host-notice', {
    detail: { type: 'notice', kind: 'mail-sync', box, added, more },
  }));

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast').forEach((node) => node.remove());
});

describe('a paced sync batch from the desktop host', () => {
  it('lists the folder on screen again and keeps its rows and ticks', async () => {
    await mount();
    const initial = rows().length;
    const ticked = rows()[1];
    const chosen = ticked.querySelector('.row-subject').textContent;
    const check = ticked.querySelector('.row-check');
    check.checked = true;
    check.dispatchEvent(new Event('change', { bubbles: true }));

    await deliver('inbox', 'Fresh from the server', 'fresh-1');
    syncNotice('inbox', true);
    await settle(450);

    expect(rows().length).toBe(initial + 1);
    expect(subjects()[0]).toBe('Fresh from the server');
    expect(root.querySelector('.list-meta').textContent).toBe('1 selected');
    const kept = rows().find((row) => row.querySelector('.row-subject').textContent === chosen);
    expect(kept.querySelector('.row-check').checked).toBe(true);
  });

  it('leaves another folder alone until it is opened', async () => {
    await mount();
    nav('Trash').click();
    await settle(250);
    nav('Inbox').click();
    await settle(250);
    const before = rows().length;

    await deliver('trash', 'Deleted on the server', 'fresh-2');
    syncNotice('trash', false);
    await settle(400);
    expect(rows().length).toBe(before);
    expect(subjects()).not.toContain('Deleted on the server');

    nav('Trash').click();
    await settle(400);
    expect(subjects()).toContain('Deleted on the server');
  });

  it('waits until a search is cleared before listing again', async () => {
    await mount();
    const input = root.querySelector('.search-input');
    input.value = 'quarter';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(350);

    await deliver('inbox', 'Fresh while searching', 'fresh-3');
    syncNotice('inbox', false);
    await settle(400);
    expect(subjects()).not.toContain('Fresh while searching');

    input.value = '';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(450);
    expect(subjects()).toContain('Fresh while searching');
  });

  it('announces mail that lands in a custom folder and opens it from the pill', async () => {
    await mount({ customFolders: [{ box: WORK, name: 'Work', path: 'Work', depth: 0 }] });
    const before = rows().length;
    await deliver(WORK, 'Filed by a server rule', 'work-1');
    syncNotice(WORK, false, 1);
    await settle(400);
    expect(rows().length).toBe(before);
    expect(subjects()).not.toContain('Filed by a server rule');
    const pill = root.querySelector('.new-mail');
    expect(pill.hidden).toBe(false);
    expect(pill.textContent).toBe('1 new message in Work');

    pill.click();
    await settle(500);
    expect(root.querySelector('.nav-item[aria-current="true"]').textContent).toContain('Work');
    expect(subjects()).toContain('Filed by a server rule');
    expect(pill.hidden).toBe(true);
  });

  it('lists the folder again from local storage after the host trims old copies', async () => {
    await mount();
    const before = rows().length;
    const { name, at } = await deliver('inbox', 'Trimmed away', 'trim-1');
    syncNotice('inbox', false);
    await settle(450);
    expect(subjects()).toContain('Trimmed away');
    expect(rows().length).toBe(before + 1);

    await mailbox.fs.delete(`${mailbox.objectsPath}/${dayFolder(at)}/${name}`);
    globalThis.dispatchEvent(new CustomEvent('bkcad-host-notice', {
      detail: { type: 'notice', kind: 'storage-trimmed', count: 1 },
    }));
    await settle(450);
    expect(subjects()).not.toContain('Trimmed away');
    expect(rows().length).toBe(before);
  });
});
