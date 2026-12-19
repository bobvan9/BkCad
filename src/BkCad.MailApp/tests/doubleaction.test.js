import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * A second press of Delete lands while the first move is still in flight. It
 * must not move the same file again: that failed, said "Could not delete"
 * under "Moved", and asked for write permission nobody needed.
 */
const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

let root;
let asked;
let moves;

const mount = () => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  asked = 0;
  moves = 0;
  const slow = {
    ...fs,
    move: async (...args) => {
      moves++;
      await settle(150);
      return fs.move(...args);
    },
  };
  renderApp(root, {
    fs: slow, mailPath, objectsPath, sample: true, account: { username: 'sample' },
    requestWrite: async () => {
      asked++;
      return true;
    },
  });
};

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const toasts = () => [...document.querySelectorAll('.toast')].map((t) => t.textContent);

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
});

describe('pressing Delete twice', () => {
  it('deletes a row once when its button is clicked twice', async () => {
    mount();
    await settle(400);
    const row = rows()[1];
    const button = [...row.querySelectorAll('.row-action')].find((b) => b.title === 'Delete');
    button.click();
    button.click();
    await settle(800);
    expect(toasts().some((text) => text.startsWith('Could not'))).toBe(false);
    expect(toasts().some((text) => text.startsWith('Moved'))).toBe(true);
    expect(asked).toBe(0);
    expect(row.isConnected).toBe(false);
  });

  it('deletes the open message once when its Delete button is clicked twice', async () => {
    mount();
    await settle(400);
    rows()[1].click();
    await settle(400);
    const button = root.querySelector('.msg-actions-bar [title="Delete"]');
    expect(button).not.toBeNull();
    const before = moves;
    button.click();
    button.click();
    await settle(800);
    expect(toasts().some((text) => text.startsWith('Could not'))).toBe(false);
    expect(asked).toBe(0);
    expect(moves - before).toBeGreaterThan(0);
  });
});
