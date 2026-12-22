import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * Dragging rows onto a folder in the sidebar. The drag events are dispatched
 * by hand -- happy-dom has no drag and drop of its own -- so what is checked
 * is the wiring: what a drop moves, where it may land, and the way back.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const WORK = 'f-V29yaw';
const LATER = 'f-TGF0ZQ';
const FOLDERS = [
  { box: WORK, name: 'Work', path: 'Work', depth: 0 },
  { box: LATER, name: 'Later', path: 'Later', depth: 0 },
];

const mount = ({ customFolders = [] } = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
    ...(customFolders.length ? { customFolders } : {}),
  });
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const subjects = () => rows().map((row) => row.querySelector('.row-subject').textContent);
const labels = () => rows().map((row) => row.getAttribute('aria-label'));
const nav = (label) => [...root.querySelectorAll('.nav-item')]
  .find((item) => item.textContent.includes(label));
const openFolder = async (label) => {
  nav(label).click();
  await settle();
};
const lastToast = () => [...document.querySelectorAll('.toast')].pop()?.textContent ?? '';

const dragEvent = (type) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  event.dataTransfer = { setData: () => {}, effectAllowed: '', dropEffect: '' };
  return event;
};

const drag = async (row, label) => {
  row.dispatchEvent(dragEvent('dragstart'));
  const over = dragEvent('dragover');
  nav(label).dispatchEvent(over);
  const accepted = over.defaultPrevented;
  nav(label).dispatchEvent(dragEvent('drop'));
  row.dispatchEvent(dragEvent('dragend'));
  await settle();
  return accepted;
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

describe('dragging a row onto a folder', () => {
  it('deletes it, with an Undo', async () => {
    mount();
    await settle(400);
    const before = rows().length;
    const row = rows()[0];
    const label = row.getAttribute('aria-label');
    expect(await drag(row, 'Trash')).toBe(true);
    expect(rows()).toHaveLength(before - 1);
    expect(labels()).not.toContain(label);
    expect(lastToast()).toMatch(/Moved 1 message to Trash/);

    [...document.querySelectorAll('.toast-action')].pop().click();
    await settle();
    expect(rows()).toHaveLength(before);
    expect(labels()).toContain(label);
  });

  it('puts a row back unfaded when the drop is undone', async () => {
    mount();
    await settle(400);
    const row = rows()[1];
    const label = row.getAttribute('aria-label');
    await drag(row, 'Trash');
    expect(labels()).not.toContain(label);

    // Undo brings the row back, so the drag's fade has to have gone with the
    // drop rather than waiting for a `dragend` that had nothing left to clear.
    [...document.querySelectorAll('.toast-action')].pop().click();
    await settle();
    const back = rows().find((r) => r.getAttribute('aria-label') === label);
    expect(back).toBeTruthy();
    expect(back.classList.contains('is-dragging')).toBe(false);
  });

  it('moves the ticked rows together when one of them is dragged', async () => {
    mount();
    await settle(400);
    const [a, b] = rows().slice(0, 2).map((row) => row.getAttribute('aria-label'));
    const before = rows().length;
    for (const row of rows().slice(0, 2)) {
      const check = row.querySelector('.row-check');
      check.checked = true;
      check.dispatchEvent(new Event('change'));
    }
    await drag(rows()[0], 'Trash');
    expect(rows()).toHaveLength(before - 2);
    expect(labels()).not.toContain(a);
    expect(labels()).not.toContain(b);
    expect(lastToast()).toMatch(/Moved 2 messages to Trash/);
  });

  it('refuses a folder the rows cannot go to from here', async () => {
    mount();
    await settle(400);
    const before = subjects();
    // Inbox rows cannot be dropped on Inbox or Starred.
    expect(await drag(rows()[0], 'Inbox')).toBe(false);
    expect(await drag(rows()[0], 'Starred')).toBe(false);
    expect(subjects()).toEqual(before);
  });

  it('brings a message back to the inbox from Trash, and forgets where it was', async () => {
    mount();
    await settle(400);
    const row = rows()[0];
    const subject = row.querySelector('.row-subject').textContent;
    const label = row.getAttribute('aria-label');
    await drag(row, 'Trash');
    await openFolder('Trash');
    expect(labels()).toEqual([label]);
    await drag(rows()[0], 'Inbox');
    expect(lastToast()).toMatch(/Moved 1 message to Inbox/);

    await openFolder('Inbox');
    expect(labels()).toContain(label);
    // Answering from the inbox again goes to Trash, not back to where the
    // message was before Trash.
    await drag(rows().find((r) => r.getAttribute('aria-label') === label), 'Trash');
    await openFolder('Trash');
    const trashed = rows().find((r) => r.getAttribute('aria-label') === label);
    [...trashed.querySelectorAll('.row-action')]
      .find((b) => (b.getAttribute('aria-label') || '').startsWith('Restore')).click();
    await settle();
    expect(lastToast()).toMatch(/^Restored( \d+ messages)? to Inbox\./);
  });

  it('marks the folders a drag can land on while it is in the air', async () => {
    mount();
    await settle(400);
    rows()[0].dispatchEvent(dragEvent('dragstart'));
    nav('Trash').dispatchEvent(dragEvent('dragenter'));
    expect(nav('Trash').classList.contains('is-drop-target')).toBe(true);
    nav('Inbox').dispatchEvent(dragEvent('dragenter'));
    expect(nav('Inbox').classList.contains('is-drop-target')).toBe(false);
    rows()[0].dispatchEvent(dragEvent('dragend'));
    expect(nav('Trash').classList.contains('is-drop-target')).toBe(false);
  });

  it('moves mail between the inbox, trash and custom folders', async () => {
    mount({ customFolders: FOLDERS });
    await settle(400);
    const subject = rows()[0].querySelector('.row-subject').textContent;
    expect(await drag(rows()[0], 'Work')).toBe(true);
    expect(lastToast()).toMatch(/Moved 1 message to Work\./);

    await openFolder('Work');
    const row = () => rows().find((entry) => entry.querySelector('.row-subject').textContent === subject);
    expect(row()).toBeTruthy();
    // The folder already on screen is not a destination.
    expect(await drag(row(), 'Work')).toBe(false);
    expect(await drag(row(), 'Later')).toBe(true);
    expect(lastToast()).toMatch(/Moved 1 message to Later\./);

    await openFolder('Later');
    expect(row()).toBeTruthy();
    expect(await drag(row(), 'Inbox')).toBe(true);
    await openFolder('Inbox');
    expect(row()).toBeTruthy();
  });

  it('takes a message from Snoozed to a custom folder', async () => {
    mount({ customFolders: FOLDERS });
    await settle(400);
    const subject = rows()[0].querySelector('.row-subject').textContent;
    [...rows()[0].querySelectorAll('.row-action')]
      .find((button) => button.title === 'Snooze').click();
    await settle(120);
    document.querySelector('.snooze-preset').click();
    await settle(400);

    await openFolder('Snoozed');
    const snoozed = rows().find((entry) => entry.querySelector('.row-subject').textContent === subject);
    expect(snoozed).toBeTruthy();
    expect(await drag(snoozed, 'Work')).toBe(true);
    await openFolder('Work');
    expect(rows().find((entry) => entry.querySelector('.row-subject').textContent === subject)).toBeTruthy();
  });

  it('does not make drafts draggable', async () => {
    const { fs, mailPath, objectsPath } = createSampleMailbox();
    const drafts = createDraftStore('sample', memoryStorage());
    drafts.save({
      id: 'd1', updated: Date.now(), attachments: 0, domain: 'puter.email',
      to: '', cc: '', subject: 'Half done', body: 'soon',
      html: '', inReplyTo: '', references: '',
    });
    renderApp(root, {
      fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
      drafts, onCompose: () => {},
    });
    await settle(400);
    await openFolder('Drafts');
    const draft = rows()[0];
    expect(draft.draggable).not.toBe(true);
    draft.dispatchEvent(dragEvent('dragstart'));
    expect(draft.classList.contains('is-dragging')).toBe(false);
    const over = dragEvent('dragover');
    nav('Trash').dispatchEvent(over);
    expect(over.defaultPrevented).toBe(false);
    draft.dispatchEvent(dragEvent('dragend'));
  });
});
