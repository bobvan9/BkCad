import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { IDBFactory } from 'fake-indexeddb';
import { openCompose } from '../src/ui/compose.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';
import {
  splitMessage, parseHeaders, extractHtml, listInlineParts,
} from '../src/lib/mime.js';

const PNG = Uint8Array.from([
  0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4, 5, 6, 7, 8,
]);

const fileOf = (name = 'image.png', type = 'image/png', bytes = PNG) => ({
  name, type, size: bytes.length, arrayBuffer: async () => bytes.slice().buffer,
});

const rect = (width, height, left = 0, top = 0) => ({
  x: left, y: top, top, left, right: left + width, bottom: top + height, width, height,
  toJSON() { return this; },
});

const pointerEvent = (type, props = {}) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.assign(event, { button: 0, pointerId: 1, clientX: 0, clientY: 0, ...props });
  return event;
};

const keyEvent = (key, props = {}) => new KeyboardEvent('keydown', {
  key, bubbles: true, cancelable: true, ...props,
});

const editorOf = (modal) => modal.panel.querySelector('.rte-body');
const overlayOf = (modal) => modal.panel.querySelector('.rte-image-resize');
const gripOf = (modal) => modal.panel.querySelector('.rte-image-grip');

const paste = (modal, files) => {
  const event = new Event('paste', { bubbles: true, cancelable: true });
  event.clipboardData = { files, getData: () => '' };
  editorOf(modal).dispatchEvent(event);
  return event;
};

const submit = (modal) => modal.panel.querySelector('form')
  .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

const stubEditorLayout = (modal, width = 600) => {
  const root = modal.panel.querySelector('.rte');
  const body = editorOf(modal);
  Object.defineProperty(root, 'getBoundingClientRect', {
    configurable: true,
    value: () => rect(width, 420),
  });
  Object.defineProperty(body, 'getBoundingClientRect', {
    configurable: true,
    value: () => rect(width, 360, 0, 60),
  });
};

const stubImageLayout = (img, {
  width = 400, height = 200, naturalWidth = 800, naturalHeight = 400,
} = {}) => {
  Object.defineProperty(img, 'naturalWidth', { configurable: true, get: () => naturalWidth });
  Object.defineProperty(img, 'naturalHeight', { configurable: true, get: () => naturalHeight });
  Object.defineProperty(img, 'getBoundingClientRect', {
    configurable: true,
    value: () => {
      const shownWidth = Number.parseFloat(img.getAttribute('width')) || width;
      const shownHeight = Number.parseFloat(img.getAttribute('height')) || height;
      return rect(shownWidth, shownHeight, 20, 10);
    },
  });
};

const pastedImage = async (modal) => {
  paste(modal, [fileOf()]);
  await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
  return editorOf(modal).querySelector('img');
};

const clickImage = (img) => {
  img.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
};

let drafts;
let modals;

const ready = (extra = {}) => {
  const modal = openCompose({
    username: 'me', mailPath: '/me/.mail', drafts,
    prefill: { to: 'ana@example.com', subject: 'Screenshot', body: 'See this:' },
    ...extra,
  });
  modals.push(modal);
  return modal;
};

beforeEach(() => {
  modals = [];
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('puter', {
    ui: {}, APIOrigin: 'https://api.example', authToken: 'test', fs: { write: async () => {} },
  });
  vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => ({}) })));
  drafts = createDraftStore('me', memoryStorage());
});

afterEach(() => {
  modals.forEach((modal) => modal.close(true));
  document.querySelectorAll('.modal-root, .toast, .menu, .context-menu').forEach((node) => node.remove());
  vi.unstubAllGlobals();
});

describe('resizing pasted images', () => {
  it('selects a pasted image, drags its corner, saves the size and sends it', async () => {
    const modal = ready();
    const img = await pastedImage(modal);
    const cid = img.getAttribute('data-inline-id');
    stubEditorLayout(modal);
    stubImageLayout(img);

    clickImage(img);
    const overlay = overlayOf(modal);
    const grip = gripOf(modal);
    expect(overlay.hidden).toBe(false);
    expect(overlay.style.width).toBe('400px');
    expect(overlay.style.height).toBe('200px');
    expect(overlay.querySelector('.rte-image-size').textContent).toBe('400 × 200 px');
    expect(grip.getAttribute('aria-label')).toBe('Resize image');
    expect(grip.getAttribute('title')).toBe('Resize image');

    grip.dispatchEvent(pointerEvent('pointerdown', { clientX: 420, clientY: 210 }));
    expect(overlay.closest('.rte').classList.contains('resizing-image')).toBe(true);
    document.dispatchEvent(pointerEvent('pointermove', { clientX: 520, clientY: 260 }));
    expect(img.getAttribute('width')).toBe('500');
    expect(img.getAttribute('height')).toBe('250');
    expect(img.getAttribute('style')).toBe('width: 500px; height: auto; max-width: 100%');
    expect(overlay.style.width).toBe('500px');
    expect(overlay.querySelector('.rte-image-size').textContent).toBe('500 × 250 px');
    document.dispatchEvent(pointerEvent('pointerup', { clientX: 520, clientY: 260 }));
    expect(overlay.closest('.rte').classList.contains('resizing-image')).toBe(false);

    await vi.waitFor(() => {
      const [draft] = drafts.list();
      expect(draft?.html).toContain(
        `width="500" height="250" style="width: 500px; height: auto; max-width: 100%"`,
      );
    }, { timeout: 2000 });

    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    const htmlPart = extractHtml(mimeBody, headers);
    expect(htmlPart).toContain(`<img src="cid:${cid}" alt="image.png" width="500" height="250"`);
    expect(htmlPart).toContain('style="width: 500px; height: auto; max-width: 100%"');
    const parts = listInlineParts(mimeBody, headers);
    expect(parts).toHaveLength(1);
    expect([...parts[0].bytes()]).toEqual([...PNG]);
  });

  it('resizes with the keyboard, clamps to the editor width and minimum, and clears on Escape', async () => {
    const modal = ready();
    const img = await pastedImage(modal);
    stubEditorLayout(modal, 600);
    stubImageLayout(img);
    clickImage(img);
    const overlay = overlayOf(modal);
    const grip = gripOf(modal);

    grip.focus();
    grip.dispatchEvent(keyEvent('ArrowRight'));
    expect(img.getAttribute('width')).toBe('410');
    expect(img.getAttribute('height')).toBe('205');
    grip.dispatchEvent(keyEvent('ArrowRight', { shiftKey: true }));
    expect(img.getAttribute('width')).toBe('460');
    expect(img.getAttribute('height')).toBe('230');
    grip.dispatchEvent(keyEvent('ArrowDown', { shiftKey: true }));
    expect(img.getAttribute('width')).toBe('510');
    expect(img.getAttribute('height')).toBe('255');

    for (let i = 0; i < 10; i += 1) grip.dispatchEvent(keyEvent('ArrowRight', { shiftKey: true }));
    expect(img.getAttribute('width')).toBe('600');
    expect(img.getAttribute('height')).toBe('300');

    for (let i = 0; i < 20; i += 1) grip.dispatchEvent(keyEvent('ArrowLeft', { shiftKey: true }));
    expect(img.getAttribute('width')).toBe('32');
    expect(img.getAttribute('height')).toBe('16');

    grip.dispatchEvent(keyEvent('Escape'));
    expect(overlay.hidden).toBe(true);
    expect(modal.panel.isConnected).toBe(true);
  });

  it('keeps the adjusted size when the draft is reopened and sends it again', async () => {
    const modal = ready();
    const img = await pastedImage(modal);
    stubEditorLayout(modal);
    stubImageLayout(img);
    clickImage(img);
    const grip = gripOf(modal);
    grip.dispatchEvent(pointerEvent('pointerdown', { clientX: 420, clientY: 210 }));
    document.dispatchEvent(pointerEvent('pointermove', { clientX: 320, clientY: 160 }));
    document.dispatchEvent(pointerEvent('pointerup', { clientX: 320, clientY: 160 }));
    expect(img.getAttribute('width')).toBe('300');
    expect(img.getAttribute('height')).toBe('150');

    await vi.waitFor(() => {
      const [draft] = drafts.list();
      expect(draft?.html).toContain('width="300" height="150"');
    }, { timeout: 2000 });
    modal.close(true);

    const [saved] = drafts.list();
    const reopened = ready({ draft: saved, prefill: null });
    await vi.waitFor(() => {
      const restored = editorOf(reopened).querySelector('img');
      expect(restored).not.toBeNull();
      expect(restored.getAttribute('width')).toBe('300');
      expect(restored.getAttribute('height')).toBe('150');
      expect(restored.getAttribute('style')).toContain('width: 300px');
    });
    await vi.waitFor(() => expect(reopened.panel.querySelector('.compose-note')).toBeNull());

    submit(reopened);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    const htmlPart = extractHtml(mimeBody, headers);
    expect(htmlPart).toContain('width="300" height="150"');
    expect(htmlPart).toContain('style="width: 300px; height: auto; max-width: 100%"');
  });
});
