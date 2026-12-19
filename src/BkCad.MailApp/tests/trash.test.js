import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Trash is a move into the server's Trash folder, not a shredder: BkCad never
 * deletes messages on the mail server, so nothing here may call fs.delete and
 * the folder offers Restore only.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = () => {
  const sample = createSampleMailbox();
  const deletes = [];
  const fs = { ...sample.fs, delete: async (...args) => { deletes.push(args); return sample.fs.delete(...args); } };
  renderApp(root, {
    fs, mailPath: sample.mailPath, objectsPath: sample.objectsPath,
    sample: true, account: { username: 'sample' },
  });
  return { fs: sample.fs, deletes };
};

const openFolder = async (label) => {
  [...root.querySelectorAll('.nav-item')]
    .find((item) => item.textContent.includes(label))
    .click();
  await settle();
};

const subjects = () => [...root.querySelectorAll('.row')]
  .map((row) => row.querySelector('.row-subject').textContent);

const rowFor = (subject) => [...root.querySelectorAll('.row')]
  .find((row) => row.querySelector('.row-subject').textContent === subject);

const rowActions = (row) => [...row.querySelectorAll('.row-action')]
  .map((button) => button.getAttribute('aria-label') || '');

const actOn = async (subject, label) => {
  [...rowFor(subject).querySelectorAll('.row-action')]
    .find((button) => (button.getAttribute('aria-label') || '').startsWith(label))
    .click();
  await settle();
};

const note = () => root.querySelector('.folder-note');

const listing = async (fs, box) => {
  const days = await fs.readdir(`/sample/.mail/${box}`).catch(() => []);
  let count = 0;
  for (const day of days) count += (await fs.readdir(`/sample/.mail/${box}/${day.name}`)).length;
  return count;
};

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
});

describe('Trash never deletes mail on the server', () => {
  const ONE = 'Welcome to your Puter mailbox';
  const TWO = 'Your receipt from Nimbus Coffee';

  it('says so above the rows and offers nothing that deletes for good', async () => {
    mount();
    await settle(400);
    expect(note()).toBe(null);
    await actOn(ONE, 'Delete');
    await openFolder('Trash');

    expect(note()).not.toBe(null);
    expect(note().textContent).toContain('BkCad never deletes messages on the mail server');
    expect(note().textContent).toContain('mail provider');
    expect(note().querySelector('button')).toBe(null);

    // The row offers Restore; there is no permanent delete on it.
    const actions = rowActions(rowFor(ONE));
    expect(actions.some((label) => label.startsWith('Restore'))).toBe(true);
    expect(actions.some((label) => /delete/i.test(label))).toBe(false);

    // Selecting everything offers Restore and nothing that deletes.
    const all = root.querySelector('.select-all');
    all.checked = true;
    all.dispatchEvent(new Event('change', { bubbles: true }));
    const bar = [...root.querySelectorAll('.list-actions .icon-btn')]
      .map((button) => button.getAttribute('aria-label') || '');
    expect(bar).toContain('Restore');
    expect(bar.some((label) => /delete/i.test(label))).toBe(false);
  });

  it('moves the file into the Trash folder and leaves it there', async () => {
    const { fs, deletes } = mount();
    await settle(400);
    await actOn(ONE, 'Delete');
    expect(deletes).toEqual([]);
    expect(await listing(fs, 'trash')).toBe(1);
    await openFolder('Trash');
    expect(subjects()).toEqual([ONE]);
  });

  it('restores a message from Trash to its folder without deleting anything', async () => {
    const { fs, deletes } = mount();
    await settle(400);
    await actOn(ONE, 'Delete');
    await openFolder('Trash');
    await actOn(ONE, 'Restore');

    expect(subjects()).toEqual([]);
    expect(note()).toBe(null);
    expect(await listing(fs, 'trash')).toBe(0);
    await openFolder('Inbox');
    expect(subjects()).toContain(ONE);
    expect(deletes).toEqual([]);
    expect(await listing(fs, 'objects')).toBeGreaterThan(0);
  });

  it('offers no note over an empty Trash', async () => {
    mount();
    await settle(400);
    await openFolder('Trash');
    expect(subjects()).toEqual([]);
    expect(note()).toBe(null);
    expect(root.querySelector('.msglist').textContent).toContain('Trash is empty.');
  });

  it('does not offer a permanent delete on a single row either', async () => {
    mount();
    await settle(400);
    await actOn(ONE, 'Delete');
    await actOn(TWO, 'Delete');
    await openFolder('Trash');
    expect(subjects()).toHaveLength(2);
    for (const row of root.querySelectorAll('.row')) {
      expect(rowActions(row).some((label) => /delete/i.test(label))).toBe(false);
    }
  });
});
