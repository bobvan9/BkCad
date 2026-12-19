import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * The desktop three-column shell: the list stays put while a message is
 * previewed beside it, and clicking another row swaps the preview instead of
 * taking the list away. The empty preview stands in the right column until a
 * row is chosen.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = async () => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
  });
  await settle();
};

const rows = () => [...root.querySelectorAll('.row')];
const rowFor = (subject) => rows()
  .find((row) => row.querySelector('.row-subject').textContent === subject);
const frame = () => root.querySelector('.app-frame');
const previewEmpty = () => root.querySelector('.message-view .preview-empty');
const previewSubject = () => root.querySelector('.message-view .msg-subject');
const splitter = () => root.querySelector('.pane-splitter');
const card = () => root.querySelector('.card');

const widthRect = (width) => ({
  x: 0, y: 0, top: 0, left: 0, right: width, bottom: 800, width, height: 800,
  toJSON() { return this; },
});

const stubPaneWidths = ({ cardWidth = 1200, listWidth = 400 } = {}) => {
  const cardEl = card();
  const listEl = root.querySelector('.list-view');
  const splitEl = splitter();
  const rect = (width) => widthRect(width);
  Object.defineProperty(cardEl, 'getBoundingClientRect', {
    configurable: true,
    value: () => rect(cardWidth),
  });
  Object.defineProperty(splitEl, 'getBoundingClientRect', {
    configurable: true,
    value: () => rect(6),
  });
  Object.defineProperty(listEl, 'getBoundingClientRect', {
    configurable: true,
    value: () => {
      const custom = Number.parseFloat(cardEl.style.getPropertyValue('--list-pane-width'));
      return rect(Number.isFinite(custom) ? custom : listWidth);
    },
  });
};

const pointerEvent = (type, props) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.assign(event, { button: 0, pointerId: 1, clientX: 0, ...props });
  return event;
};

const keyEvent = (key, props = {}) => new KeyboardEvent('keydown', {
  key, bubbles: true, cancelable: true, ...props,
});

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  window.localStorage.clear();
  document.querySelectorAll('.toast').forEach((node) => node.remove());
  document.querySelectorAll('.menu').forEach((node) => node.remove());
});

describe('the three-column mail layout', () => {
  it('starts with an empty preview beside the list', async () => {
    await mount();
    expect(frame().classList.contains('reading')).toBe(false);
    expect(previewEmpty()).not.toBeNull();
    expect(previewEmpty().hidden).toBe(false);
    expect(previewEmpty().textContent).toContain('Select a message to preview');
    expect(previewSubject()).toBeNull();
    expect(rows().length).toBeGreaterThan(0);
  });

  it('previews a clicked message in the right column without removing the list', async () => {
    await mount();
    const row = rowFor('Welcome to your Puter mailbox');
    row.click();
    await settle();

    expect(frame().classList.contains('reading')).toBe(true);
    expect(previewEmpty().hidden).toBe(true);
    expect(previewSubject().textContent).toBe('Welcome to your Puter mailbox');
    expect(row.getAttribute('aria-selected')).toBe('true');
    expect(root.querySelector('.list-view')).not.toBeNull();
    expect(rows().length).toBeGreaterThan(0);
  });

  it('swaps the preview when another row is clicked', async () => {
    await mount();
    const first = rowFor('Welcome to your Puter mailbox');
    const second = rowFor('Thursday walkthrough');
    first.click();
    await settle();
    expect(previewSubject().textContent).toBe('Welcome to your Puter mailbox');

    second.click();
    await settle();

    expect(frame().classList.contains('reading')).toBe(true);
    expect(previewEmpty().hidden).toBe(true);
    expect(previewSubject().textContent).toContain('Thursday walkthrough');
    expect(first.getAttribute('aria-selected')).toBe('false');
    expect(second.getAttribute('aria-selected')).toBe('true');
  });

  it('returns to the empty preview when the reader closes', async () => {
    await mount();
    const row = rowFor('Welcome to your Puter mailbox');
    row.click();
    await settle();
    root.querySelector('.msg-toolbar [aria-label="Back to list"]').click();

    expect(frame().classList.contains('reading')).toBe(false);
    expect(previewEmpty().hidden).toBe(false);
    expect(previewSubject()).toBeNull();
    expect(row.getAttribute('aria-selected')).toBe('false');
    expect(document.activeElement).toBe(row);
  });
});

describe('resizing the list and preview', () => {
  it('exposes an accessible vertical separator between the panes', async () => {
    await mount();
    const el = splitter();
    expect(el).not.toBeNull();
    expect(el.getAttribute('role')).toBe('separator');
    expect(el.getAttribute('aria-orientation')).toBe('vertical');
    expect(el.tabIndex).toBe(0);
    expect(el.getAttribute('aria-label')).toBe('Resize message list');
    expect(el.getAttribute('title')).toBe('Resize message list');
    expect(el.getAttribute('aria-valuemin')).toBe('280');
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('');
  });

  it('resizes with the keyboard and clamps to the pane minimums', async () => {
    await mount();
    stubPaneWidths({ cardWidth: 1200, listWidth: 400 });
    const el = splitter();
    el.focus();

    el.dispatchEvent(keyEvent('ArrowRight'));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('416px');
    expect(el.getAttribute('aria-valuenow')).toBe('416');
    expect(el.getAttribute('aria-valuemax')).toBe('774');

    el.dispatchEvent(keyEvent('ArrowRight', { shiftKey: true }));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('480px');

    el.dispatchEvent(keyEvent('Home'));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('280px');
    expect(el.getAttribute('aria-valuenow')).toBe('280');

    el.dispatchEvent(keyEvent('End'));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('774px');
    expect(el.getAttribute('aria-valuenow')).toBe('774');
    expect(document.activeElement).toBe(el);
  });

  it('drags the separator with the pointer and clamps both sides', async () => {
    await mount();
    stubPaneWidths({ cardWidth: 1200, listWidth: 400 });
    const el = splitter();

    el.dispatchEvent(pointerEvent('pointerdown', { clientX: 500 }));
    expect(frame().classList.contains('resizing-list')).toBe(true);
    expect(el.classList.contains('is-dragging')).toBe(true);

    document.dispatchEvent(pointerEvent('pointermove', { clientX: 560 }));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('460px');
    expect(el.getAttribute('aria-valuenow')).toBe('460');

    document.dispatchEvent(pointerEvent('pointermove', { clientX: 2000 }));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('774px');

    document.dispatchEvent(pointerEvent('pointermove', { clientX: -500 }));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('280px');

    document.dispatchEvent(pointerEvent('pointerup', { clientX: -500 }));
    expect(frame().classList.contains('resizing-list')).toBe(false);
    expect(el.classList.contains('is-dragging')).toBe(false);
    expect(el.getAttribute('aria-valuenow')).toBe('280');
  });

  it('restores a stored width and persists changes', async () => {
    window.localStorage.setItem('puter-mail:list-width', '505');
    const mailbox = createSampleMailbox();
    renderApp(root, {
      ...mailbox, sample: false, account: { username: 'tester' },
      drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
    });
    await settle();
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('505px');

    stubPaneWidths({ cardWidth: 1200 });
    const el = splitter();
    el.dispatchEvent(keyEvent('ArrowRight'));
    expect(card().style.getPropertyValue('--list-pane-width')).toBe('521px');
    expect(window.localStorage.getItem('puter-mail:list-width')).toBe('521');
  });
});
