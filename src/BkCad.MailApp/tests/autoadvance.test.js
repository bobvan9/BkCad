import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Deleting from the reader always opens the next message, or the newer one
 * when the deleted message was the last, and closes the reader when nothing
 * is left.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = () => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
  });
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const subjectOf = (row) => row?.querySelector('.row-subject')?.textContent;
const openSubject = () => root.querySelector('.msg-subject')?.firstChild?.textContent;
const reading = () => root.querySelector('.app-frame').classList.contains('reading');
const readerAction = (label) => [...root.querySelectorAll('.msg-actions-bar .icon-btn')]
  .find((btn) => btn.getAttribute('aria-label') === label);

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast').forEach((node) => node.remove());
});

describe('after deleting from the reader', () => {
  it('opens the next message', async () => {
    mount();
    await settle(400);
    const all = rows();
    const after = subjectOf(all[2]);
    all[1].click();
    await settle();
    readerAction('Delete').click();
    await settle(400);
    expect(reading()).toBe(true);
    expect(openSubject()).toBe(after);
  });

  it('opens the newer one at the end of the list', async () => {
    mount();
    await settle(400);
    const all = rows();
    const before = subjectOf(all[all.length - 2]);
    all[all.length - 1].click();
    await settle();
    readerAction('Delete').click();
    await settle(400);
    expect(reading()).toBe(true);
    expect(openSubject()).toBe(before);
  });

  it('goes back to the list when nothing is left', async () => {
    mount();
    await settle(400);
    const all = rows();
    // Everything but one is deleted from the list; the last is deleted from
    // the reader.
    for (const row of all.slice(1)) {
      [...row.querySelectorAll('.row-action')]
        .find((b) => (b.getAttribute('aria-label') || '').startsWith('Delete')).click();
      await settle(60);
    }
    await settle();
    expect(rows()).toHaveLength(1);
    rows()[0].click();
    await settle();
    readerAction('Delete').click();
    await settle(400);
    expect(reading()).toBe(false);
  });
});
