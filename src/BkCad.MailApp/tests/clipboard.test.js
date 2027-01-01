import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { readClipboard, base64ToBytes } from '../src/lib/clipboard.js';

/**
 * What the compose menu's Paste reads from the clipboard: the BkCad desktop
 * host (copied files and screenshots included) and the browser Clipboard API
 * in a standalone page.
 */

const CHUNK = 256 * 1024;

const toBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

let posted;
let onHostMessage;
let replyTo;

// One webview object for the whole file: the host bridge binds its message
// listener once, so the handler has to survive between tests.
const fakeWebview = {
  addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
  postMessage(message) {
    posted.push(message);
    if (message.id == null) return;
    const answer = replyTo?.(message);
    if (!answer) return;
    onHostMessage?.({
      data: answer.ok === false
        ? { id: message.id, ok: false, error: answer.error || 'failed', code: answer.code }
        : { id: message.id, ok: true, result: answer.result },
    });
  },
};

const serveClipboard = (reading, files = {}) => {
  replyTo = (message) => {
    if (message.type === 'clipboard.read') return { result: reading };
    if (message.type === 'clipboard.file-read') {
      const file = files[message.file];
      if (!file) {
        return { ok: false, error: 'The clipboard item is no longer available.', code: 'not_found' };
      }
      const slice = file.bytes.subarray(message.offset, message.offset + message.count);
      return { result: { data: slice.length ? toBase64(slice) : '' } };
    }
    if (message.type === 'clipboard.file-done') return { result: true };
    return undefined;
  };
};

describe('base64ToBytes', () => {
  it('decodes base64 into the bytes it stood for', () => {
    expect([...base64ToBytes('aGVsbG8=')]).toEqual([104, 101, 108, 108, 111]);
  });

  it('gives an empty array for nothing', () => {
    expect(base64ToBytes('').length).toBe(0);
    expect(base64ToBytes(null).length).toBe(0);
  });
});

describe('the desktop host clipboard', () => {
  beforeEach(() => {
    posted = [];
    replyTo = () => undefined;
    globalThis.chrome = { webview: fakeWebview };
  });

  afterEach(() => {
    delete globalThis.chrome;
  });

  it('reads copied text', async () => {
    serveClipboard({ kind: 'text', text: 'Hello there' });
    expect(await readClipboard()).toEqual({ text: 'Hello there', files: [], images: [], image: null });
    expect(posted.map((message) => message.type)).toEqual(['clipboard.read']);
  });

  it('reads a copied worksheet with the pictures its cells hold', async () => {
    const cell = new Uint8Array([1, 2, 3, 4]);
    const whole = new Uint8Array([9, 8, 7, 6, 5, 4, 3, 2]);
    serveClipboard({
      kind: 'html',
      html: '<table><tr><td><img src="bkcad-clip:1"></td></tr></table>',
      text: '58\tBK58-PC',
      images: [{ id: 'p1', name: 'clip_image001.png', type: 'image/png', size: cell.length }],
      image: { id: 'b2', name: 'image.png', type: 'image/png', size: whole.length },
    }, { p1: { bytes: cell }, b2: { bytes: whole } });

    const { html, text, images, image } = await readClipboard();
    expect(html).toContain('bkcad-clip:1');
    expect(text).toBe('58\tBK58-PC');
    // Listing the pictures still asks for no bytes.
    expect(posted.map((message) => message.type)).toEqual(['clipboard.read']);
    expect(images).toHaveLength(1);
    expect(images[0].id).toBe('p1');
    expect(images[0].name).toBe('clip_image001.png');
    expect(await images[0].read()).toEqual(cell);
    expect(image.name).toBe('image.png');
    expect(await image.read()).toEqual(whole);
  });

  it('has no pictures when the copied markup carried none', async () => {
    serveClipboard({ kind: 'html', html: '<table><tr><td>58</td></tr></table>', text: '58' });
    const { images, image } = await readClipboard();
    expect(images).toEqual([]);
    expect(image).toBe(null);
  });

  it('describes copied files without moving their bytes, then reads and releases them in chunks', async () => {
    const bytes = new Uint8Array(CHUNK + 1000);
    for (let i = 0; i < bytes.length; i++) bytes[i] = i % 251;
    serveClipboard({
      kind: 'files',
      files: [{ id: 'f1', name: 'big.bin', type: 'application/octet-stream', size: bytes.length }],
    }, { f1: { bytes } });

    const { text, files } = await readClipboard();
    expect(text).toBe('');
    expect(files).toHaveLength(1);
    expect(files[0].name).toBe('big.bin');
    expect(files[0].type).toBe('application/octet-stream');
    expect(files[0].size).toBe(bytes.length);
    // Listing the files asks for no bytes: the size check comes first.
    expect(posted.map((message) => message.type)).toEqual(['clipboard.read']);

    expect(await files[0].read()).toEqual(bytes);
    const reads = posted.filter((message) => message.type === 'clipboard.file-read');
    expect(reads.map((message) => [message.file, message.offset, message.count])).toEqual([
      ['f1', 0, CHUNK],
      ['f1', CHUNK, 1000],
    ]);
    // The file id travels as its own field: the envelope's id is the bridge's.
    expect(reads.every((message) => typeof message.id === 'number')).toBe(true);
    expect(posted.filter((message) => message.type === 'clipboard.file-done').map((message) => message.file))
      .toContain('f1');
  });

  it('fills in what the host left out of a file entry', async () => {
    serveClipboard({ kind: 'files', files: [{ id: 'f2', size: 0 }] }, { f2: { bytes: new Uint8Array(0) } });
    const { files } = await readClipboard();
    expect(files[0].name).toBe('attachment');
    expect(files[0].type).toBe('');
    expect(files[0].size).toBe(0);
    expect((await files[0].read()).length).toBe(0);
  });

  it('releases a file even when a chunk cannot be read, and reports the failure', async () => {
    serveClipboard({ kind: 'files', files: [{ id: 'gone', name: 'a.txt', size: 10 }] });
    const { files } = await readClipboard();
    await expect(files[0].read()).rejects.toThrow('The clipboard item is no longer available.');
    expect(posted.some((message) => message.type === 'clipboard.file-done' && message.file === 'gone'))
      .toBe(true);
  });

  it('reads nothing when the clipboard holds nothing', async () => {
    serveClipboard({ kind: 'empty' });
    expect(await readClipboard()).toEqual({ text: '', files: [], images: [], image: null });
  });
});

describe('the browser clipboard', () => {
  let had;
  beforeEach(() => { had = navigator.clipboard; });
  afterEach(() => {
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: had });
  });
  const withClipboard = (value) => Object.defineProperty(navigator, 'clipboard', {
    configurable: true, value,
  });

  it('reads copied text through navigator.clipboard.read()', async () => {
    withClipboard({
      async read() {
        return [{ types: ['text/plain'], getType: async () => new Blob(['copied words'], { type: 'text/plain' }) }];
      },
    });
    expect(await readClipboard()).toEqual({ text: 'copied words', files: [], images: [], image: null });
  });

  it('reads a copied image as a lazily read file named after its type', async () => {
    const png = new Uint8Array([137, 80, 78, 71]);
    withClipboard({
      async read() {
        return [{ types: ['image/png'], getType: async () => new Blob([png], { type: 'image/png' }) }];
      },
    });
    const { text, files } = await readClipboard();
    expect(text).toBe('');
    expect(files).toHaveLength(1);
    expect(files[0].name).toBe('image.png');
    expect(files[0].type).toBe('image/png');
    expect(files[0].size).toBe(4);
    expect(await files[0].read()).toEqual(png);
  });

  it('falls back to readText when read() is not there', async () => {
    withClipboard({ readText: async () => 'plain words' });
    expect(await readClipboard()).toEqual({ text: 'plain words', files: [], images: [], image: null });
  });

  it('reads nothing when the clipboard API is missing or empty', async () => {
    withClipboard(undefined);
    expect(await readClipboard()).toEqual({ text: '', files: [], images: [], image: null });
    withClipboard({ readText: async () => '' });
    expect(await readClipboard()).toEqual({ text: '', files: [], images: [], image: null });
  });

  it('lets a refused read fail so the caller can say so', async () => {
    withClipboard({ read: async () => { throw new Error('denied'); } });
    await expect(readClipboard()).rejects.toThrow('denied');
  });
});
