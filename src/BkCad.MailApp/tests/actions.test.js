import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Delete and restore over the sample mailbox, and over a custom server folder:
 * the moves are real (the in-memory fs implements move and delete), so where a
 * message lands is checked by opening the folder it should be in.
 */

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));

const b64url = (text) => btoa(text).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const WORK = 'f-V29yaw';
const WORK_NAME = '01900000-0000-7000-8000-000000000001--' + b64url('Work note');
const WORK_DAY = '2026-12-18';

let root;

const mount = () => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
  });
};

const mountWithWork = async () => {
  const sample = createSampleMailbox();
  const raw = [
    'From: Ana Petrova <ana@example.com>',
    'To: sample@example.com',
    'Subject: Work note',
    'Date: Thu, 18 Dec 2026 09:30:00 +0000',
    'Content-Type: text/plain; charset=utf-8',
    '',
    'Body of Work note.',
  ].join('\r\n');
  await sample.fs.write(
    `${sample.mailPath}/${WORK}/${WORK_DAY}/${WORK_NAME}`,
    new Blob([raw]),
  );
  renderApp(root, {
    fs: sample.fs,
    mailPath: sample.mailPath,
    objectsPath: sample.objectsPath,
    sample: true,
    account: { username: 'sample' },
    customFolders: [{ box: WORK, name: 'Work', path: 'Work', depth: 0 }],
  });
  return sample;
};

const openFolder = async (label) => {
  [...root.querySelectorAll('.nav-item')]
    .find((item) => item.textContent.includes(label))
    .click();
  await settle(250);
};

const subjects = () => [...root.querySelectorAll('.row')]
  .filter((row) => !row.hidden)
  .map((row) => row.querySelector('.row-subject').textContent);

const rowFor = (subject) => [...root.querySelectorAll('.row')]
  .filter((row) => !row.hidden)
  .find((row) => row.querySelector('.row-subject').textContent === subject);

const actOn = async (subject, label) => {
  [...rowFor(subject).querySelectorAll('.row-action')]
    .find((button) => (button.getAttribute('aria-label') || '').startsWith(label))
    .click();
  await settle(250);
};

const lastToast = () => [...document.querySelectorAll('.toast')].pop()?.textContent ?? '';

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast').forEach((node) => node.remove());
});

describe('where the keyboard goes after an action', () => {
  const SUBJECT = 'Welcome to your Puter mailbox';

  const nth = (n) => [...root.querySelectorAll('.row')][n];

  it('carries on from the row that took the deleted one\'s place', async () => {
    mount();
    await settle(250);
    const after = nth(1).querySelector('.row-subject').textContent;
    const button = [...nth(0).querySelectorAll('.row-action')]
      .find((b) => (b.getAttribute('aria-label') || '').startsWith('Delete'));
    button.focus();
    button.click();
    await settle(250);

    // The button deleted its row off the page; the keyboard has to land
    // somewhere better than the top of the document.
    expect(document.activeElement.classList.contains('row')).toBe(true);
    expect(document.activeElement.querySelector('.row-subject').textContent).toBe(after);
  });

  it('opens the next message after deleting from the open message', async () => {
    mount();
    await settle(250);
    const after = nth(1).querySelector('.row-subject').textContent;
    nth(0).click();
    await settle(250);

    const button = [...root.querySelectorAll('.msg-actions-bar .icon-btn')]
      .find((b) => b.getAttribute('aria-label') === 'Delete');
    button.focus();
    button.click();
    await settle(250);

    expect(root.querySelector('.app-frame').classList.contains('reading')).toBe(true);
    expect(root.querySelector('.msg-subject').firstChild.textContent).toBe(after);
    expect(document.activeElement.classList.contains('msg-subject')).toBe(true);
  });

  it('carries on from the row after marking the open message unread', async () => {
    mount();
    await settle(250);
    const subject = nth(0).querySelector('.row-subject').textContent;
    nth(0).click();
    await settle(250);

    const button = [...root.querySelectorAll('.msg-actions-bar .icon-btn')]
      .find((b) => b.getAttribute('aria-label') === 'Mark as unread');
    button.focus();
    button.click();
    await settle(250);

    // Marking unread put the message back on the list and closed the reader
    // -- taking the toolbar, and the control the keyboard was on, with it.
    expect(document.activeElement.classList.contains('row')).toBe(true);
    expect(document.activeElement.querySelector('.row-subject').textContent).toBe(subject);
  });

  it('falls back to the toolbar after unstarring the last starred row', async () => {
    mount();
    await settle(250);
    rowFor(SUBJECT).querySelector('.star-btn').click();
    await settle(120);
    await openFolder('Starred');

    const star = rowFor(SUBJECT).querySelector('.star-btn');
    star.focus();
    star.click();
    await settle(250);

    // The row hid itself under the star that cleared it; the keyboard has to
    // land somewhere better than the top of the document.
    expect(document.activeElement.getAttribute('aria-label')).toBe('Refresh this folder');
  });

  it('falls back to the folder toolbar when the folder is empty', async () => {
    mount();
    await settle(250);
    await actOn(SUBJECT, 'Delete');
    await openFolder('Trash');

    await actOn(SUBJECT, 'Restore');
    expect(document.activeElement.getAttribute('aria-label')).toBe('Refresh this folder');
  });
});

describe('restore', () => {
  const SUBJECT = 'Welcome to your Puter mailbox';

  it('sends a deleted message back to the inbox', async () => {
    mount();
    await settle(250);
    await actOn(SUBJECT, 'Delete');

    await openFolder('Trash');
    expect(subjects()).toEqual([SUBJECT]);
    await actOn(SUBJECT, 'Restore');
    expect(lastToast()).toContain('Restored to Inbox');

    await openFolder('Inbox');
    expect(subjects()).toContain(SUBJECT);
  });

  it('sends a deleted message back to the folder it was deleted from', async () => {
    await mountWithWork();
    await settle(250);
    await openFolder('Work');
    await actOn('Work note', 'Delete');

    await openFolder('Trash');
    expect(subjects()).toEqual(['Work note']);
    await actOn('Work note', 'Restore');
    expect(lastToast()).toContain('Restored to Work.');

    await openFolder('Work');
    expect(subjects()).toEqual(['Work note']);
  });

  it('still knows where a message came from after a restore is undone', async () => {
    await mountWithWork();
    await settle(250);
    await openFolder('Work');
    await actOn('Work note', 'Delete');
    await openFolder('Trash');
    await actOn('Work note', 'Restore');
    expect(lastToast()).toContain('Restored to Work.');

    // Undo puts it back in Trash. It came from Work, and it still does.
    [...document.querySelectorAll('.toast-action')].pop().click();
    await settle(250);
    expect(subjects()).toEqual(['Work note']);
    await actOn('Work note', 'Restore');
    expect(lastToast()).toContain('Restored to Work.');
    await openFolder('Work');
    expect(subjects()).toEqual(['Work note']);
  });

  it('does not treat the restore itself as where the message came from', async () => {
    const sample = await mountWithWork();
    await settle(250);
    await openFolder('Work');
    await actOn('Work note', 'Delete');
    await openFolder('Trash');
    await actOn('Work note', 'Restore');

    // Restored into Work, and that cleared the remembered origin.
    await openFolder('Work');
    expect(subjects()).toEqual(['Work note']);

    // Another device moves it to Trash without this shell recording an origin.
    await sample.fs.move(
      `${sample.mailPath}/${WORK}/${WORK_DAY}/${WORK_NAME}`,
      `${sample.mailPath}/trash/${WORK_DAY}`,
    );
    await openFolder('Trash');
    root.querySelector('.list-toolbar .icon-btn[aria-label="Refresh this folder"]').click();
    await settle(250);
    expect(subjects()).toEqual(['Work note']);

    // Restoring goes to the inbox rather than back to the Work it came out of.
    await actOn('Work note', 'Restore');
    expect(lastToast()).toContain('Restored to Inbox.');

    await expect(sample.fs.stat(`${sample.mailPath}/${WORK}/${WORK_DAY}/${WORK_NAME}`)).rejects.toThrow();
    await openFolder('Inbox');
    expect(subjects()).toContain('Work note');
  });
});
