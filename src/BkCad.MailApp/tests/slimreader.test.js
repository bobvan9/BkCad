import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * The desktop host serves a slim copy of a message: bodies, small inline
 * parts and stubs for the rest. The reader paints embedded inline images,
 * fetches stubbed ones and attachments on demand, quotes them when replying,
 * previews the original source lazily and saves the original on the host.
 */

const settle = (ms = 250) => new Promise((resolve) => setTimeout(resolve, ms));

const SUBJECT = 'Slim host message';
const SMALL_B64 = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==';
const SMALL_PNG = Uint8Array.from(atob(SMALL_B64), (ch) => ch.charCodeAt(0));
const BIG_PNG = Uint8Array.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4]);
const BIG_B64 = btoa(String.fromCharCode(...BIG_PNG));
const REPORT = new TextEncoder().encode('%PDF-1.4 slim report');
const REPORT_B64 = btoa(String.fromCharCode(...REPORT));
const PHOTO = Uint8Array.from([0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7, 6]);
const PHOTO_B64 = btoa(String.fromCharCode(...PHOTO));
const RAW_MARKER = 'RAW-PAYLOAD-START';
const TAIL_MARKER = 'TAIL-MARKER-7f3a';

const defaultParts = { 3: BIG_PNG, 4: REPORT, 5: PHOTO };

const headers = () => [
  'From: Letty <letty@boke3d.example>',
  'To: sample@puter.com',
  `Subject: ${SUBJECT}`,
  'Date: Tue, 22 Dec 2026 08:51:00 +0800',
  'Message-ID: <slim-1@boke3d.example>',
  'MIME-Version: 1.0',
  'Content-Type: multipart/mixed; boundary="mix"',
];

const rawMessage = () => [
  ...headers(),
  '',
  '--mix',
  'Content-Type: multipart/related; boundary="rel"; type="text/html"',
  '',
  '--rel',
  'Content-Type: text/plain; charset=utf-8',
  '',
  'plain fallback',
  '--rel',
  'Content-Type: text/html; charset=utf-8',
  '',
  '<html><body><p>Hi <b>Bob</b></p><img src="cid:small@x" alt="dot"><img src="cid:big@x" alt="big"></body></html>',
  '--rel',
  'Content-Type: image/png',
  'Content-ID: <small@x>',
  'Content-Disposition: inline; filename="dot.png"',
  'Content-Transfer-Encoding: base64',
  '',
  SMALL_B64,
  '--rel',
  'Content-Type: application/octet-stream',
  'Content-ID: <big@x>',
  'Content-Disposition: inline; filename="pasted.png"',
  'Content-Transfer-Encoding: base64',
  '',
  BIG_B64,
  '--rel--',
  '--mix',
  'Content-Type: application/pdf; name="report.pdf"',
  'Content-Disposition: attachment; filename="report.pdf"',
  'Content-Transfer-Encoding: base64',
  '',
  `${RAW_MARKER}${'QUJD'.repeat(60000)}`,
  '--mix',
  'Content-Type: image/jpeg; name="photo.jpg"',
  'Content-Disposition: attachment; filename="photo.jpg"',
  'Content-Transfer-Encoding: base64',
  '',
  PHOTO_B64,
  '--mix--',
  TAIL_MARKER,
  '',
].join('\r\n');

const slimMessage = () => [
  ...headers(),
  '',
  '--mix',
  'Content-Type: multipart/related; boundary="rel"; type="text/html"',
  '',
  '--rel',
  'Content-Type: text/plain; charset=utf-8',
  '',
  'plain fallback',
  '--rel',
  'Content-Type: text/html; charset=utf-8',
  '',
  '<html><body><p>Hi <b>Bob</b></p><img src="cid:small@x" alt="dot"><img src="cid:big@x" alt="big"></body></html>',
  '--rel',
  'Content-Type: image/png',
  'Content-ID: <small@x>',
  'Content-Disposition: inline; filename="dot.png"',
  'Content-Transfer-Encoding: base64',
  '',
  SMALL_B64,
  '--rel',
  'Content-Type: application/octet-stream',
  'Content-ID: <big@x>',
  'Content-Disposition: inline; filename="pasted.png"',
  'X-BkCad-Part: 3',
  `X-BkCad-Size: ${BIG_PNG.length}`,
  '',
  '--rel--',
  '--mix',
  'Content-Type: application/pdf; name="report.pdf"',
  'Content-Disposition: attachment; filename="report.pdf"',
  'X-BkCad-Part: 4',
  `X-BkCad-Size: ${REPORT.length}`,
  '',
  '--mix',
  'Content-Type: image/jpeg; name="photo.jpg"',
  'Content-Disposition: attachment; filename="photo.jpg"',
  'X-BkCad-Part: 5',
  `X-BkCad-Size: ${PHOTO.length}`,
  '',
  '--mix--',
  '',
].join('\r\n');

let root;
let made;

const seed = async (mailbox) => {
  const now = new Date();
  const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
  const name = `01900000-0000-7000-8000-000000000090--${btoa(SUBJECT).replace(/=+$/, '')}`;
  const path = `${mailbox.objectsPath}/${day}/${name}`;
  const raw = rawMessage();
  await mailbox.fs.write(path, new Blob([raw]));
  return { path, rawSize: raw.length };
};

const mountSlim = async ({ parts = defaultParts, readPart, extra = {}, deferPreview = false } = {}) => {
  const mailbox = createSampleMailbox();
  const seeded = await seed(mailbox);
  let releasePreview = null;
  const previewGate = deferPreview ? new Promise((resolve) => { releasePreview = resolve; }) : null;
  const rawRead = vi.fn((path, opts) => {
    if (previewGate && path === seeded.path && opts?.byte_count === 128 * 1024) {
      return previewGate.then(() => mailbox.fs.read(path, opts));
    }
    return mailbox.fs.read(path, opts);
  });
  const fs = {
    ...mailbox.fs,
    read: rawRead,
    readView: vi.fn(async (path) => (path === seeded.path
      ? new Blob([slimMessage()])
      : mailbox.fs.read(path))),
    readPart: readPart ?? vi.fn(async (path, part) => parts[part] ?? new Uint8Array()),
  };
  const calls = [];
  renderApp(root, {
    fs,
    mailPath: mailbox.mailPath,
    objectsPath: mailbox.objectsPath,
    sample: true,
    account: { username: 'sample@puter.com' },
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
    ...extra,
  });
  await settle(500);
  const row = [...root.querySelectorAll('.row')]
    .find((item) => item.querySelector('.row-subject').textContent === SUBJECT);
  expect(row).toBeTruthy();
  row.click();
  await settle(250);
  return {
    mailbox, path: seeded.path, rawSize: seeded.rawSize, fs, rawRead, calls, releasePreview,
  };
};

const commandButton = (label) => [...root.querySelectorAll('.msg-reply .btn')]
  .find((btn) => btn.textContent.trim() === label);

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  made = [];
  URL.createObjectURL = (blob) => { made.push(blob); return `blob:${made.length}`; };
  URL.revokeObjectURL = () => {};
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
  delete globalThis.__bkcadMail;
});

describe('reading a slim message from the desktop host', () => {
  it('resolves embedded inline images immediately and fetches stubbed ones on demand', async () => {
    let releaseBig;
    const gate = new Promise((resolve) => { releaseBig = resolve; });
    const readPart = vi.fn((path, part) => {
      if (part === 3) return gate.then(() => BIG_PNG);
      return Promise.resolve(defaultParts[part] ?? new Uint8Array());
    });
    const { fs, path } = await mountSlim({ readPart });
    await vi.waitFor(() => expect(readPart).toHaveBeenCalled());
    expect(readPart.mock.calls).toEqual([[path, 3]]);
    expect(fs.readPart.mock.calls.map(([, part]) => part)).not.toContain(4);

    const initial = root.querySelector('.msg-html iframe.msg-frame');
    expect(initial).not.toBe(null);
    expect(initial.srcdoc).toContain(`src="data:image/png;base64,${SMALL_B64}"`);
    expect(initial.srcdoc).not.toContain(`data:image/png;base64,${BIG_B64}`);
    expect(initial.srcdoc).toContain('Hi <b>Bob</b>');

    releaseBig();
    await vi.waitFor(() => expect(root.querySelector('.msg-frame').srcdoc)
      .toContain(`src="data:image/png;base64,${BIG_B64}"`));
    expect(readPart.mock.calls.map(([, part]) => part)).toEqual([3]);
  });

  it('fetches attachment bytes only when previewed or downloaded', async () => {
    const readPart = vi.fn(async (path, part) => defaultParts[part]);
    const { path } = await mountSlim({ readPart });
    await vi.waitFor(() => expect(readPart).toHaveBeenCalledWith(path, 3));
    expect(readPart.mock.calls.filter(([, part]) => part === 4 || part === 5)).toEqual([]);

    const chips = root.querySelectorAll('.attachment');
    expect(chips).toHaveLength(2);
    expect(chips[0].title).toBe('Download report.pdf');
    expect(chips[1].title).toBe('Preview photo.jpg');

    chips[1].click();
    await vi.waitFor(() => expect(document.querySelector('.modal-root .preview-image')).not.toBeNull());
    expect(readPart).toHaveBeenCalledWith(path, 5);
    expect(document.querySelector('.preview-image').alt).toBe('photo.jpg');
    expect(made[0].type).toBe('image/jpeg');
    expect(new Uint8Array(await made[0].arrayBuffer())).toEqual(PHOTO);
    document.querySelector('.modal-root [aria-label="Close dialog"]').click();

    const clicked = [];
    const realClick = HTMLAnchorElement.prototype.click;
    HTMLAnchorElement.prototype.click = function () { clicked.push(this.getAttribute('download')); };
    try {
      chips[0].click();
      await vi.waitFor(() => expect(clicked).toEqual(['report.pdf']));
    } finally {
      HTMLAnchorElement.prototype.click = realClick;
    }
    expect(readPart).toHaveBeenCalledWith(path, 4);
    const report = made.find((blob) => blob.type === 'application/pdf');
    expect(report).toBeTruthy();
    expect(new Uint8Array(await report.arrayBuffer())).toEqual(REPORT);
  });

  it('quotes stubbed inline images and forwards stubbed attachments by reading them on demand', async () => {
    const readPart = vi.fn(async (path, part) => defaultParts[part]);
    const { path, calls } = await mountSlim({ readPart });

    commandButton('Reply').click();
    await vi.waitFor(() => expect(calls).toHaveLength(1));
    const reply = calls[0].prefill;
    expect(reply.kind).toBe('reply');
    expect(reply.html).toContain('Hi <b>Bob</b>');
    expect(reply.html).toContain('src="cid:small@x"');
    expect(reply.html).toContain('src="cid:big@x"');
    expect(reply.inlineImages).toHaveLength(2);
    const [small, big] = reply.inlineImages;
    expect(small).toMatchObject({ cid: 'small@x', filename: 'dot.png', type: 'image/png' });
    expect([...small.bytes]).toEqual([...SMALL_PNG]);
    expect(big).toMatchObject({ cid: 'big@x', filename: 'pasted.png', type: 'image/png' });
    expect([...big.bytes]).toEqual([...BIG_PNG]);
    expect([...await big.read()]).toEqual([...BIG_PNG]);
    expect(readPart).toHaveBeenCalledWith(path, 3);

    commandButton('Forward').click();
    await vi.waitFor(() => expect(calls).toHaveLength(2));
    const forward = calls[1].prefill;
    expect(forward.kind).toBe('forward');
    expect(forward.html).toContain('---------- Forwarded message ----------');
    expect(forward.html).toContain('src="cid:big@x"');
    expect(forward.inlineImages).toHaveLength(2);
    expect(forward.attachments.map((a) => [a.filename, a.type, a.size])).toEqual([
      ['report.pdf', 'application/pdf', REPORT.length],
      ['photo.jpg', 'image/jpeg', PHOTO.length],
    ]);
    expect([...await forward.attachments[0].read()]).toEqual([...REPORT]);
    expect([...await forward.attachments[1].read()]).toEqual([...PHOTO]);
    expect(readPart).toHaveBeenCalledWith(path, 4);
    expect(readPart).toHaveBeenCalledWith(path, 5);
  });

  it('loads a lazy source preview from the raw file and saves the original through the host', async () => {
    const saveOriginalMessage = vi.fn()
      .mockResolvedValueOnce({ cancelled: true })
      .mockResolvedValueOnce({ saved: true, name: `${SUBJECT}.eml`, dir: 'D:\\Docs' });
    const { path, rawSize, rawRead, releasePreview } = await mountSlim({
      deferPreview: true,
      extra: { saveOriginalMessage },
    });
    expect(rawSize).toBeGreaterThan(128 * 1024);

    root.querySelector('.msg-toolbar [aria-label="View source"]').click();
    const loading = root.querySelector('.msg-body.msg-source');
    expect(loading).not.toBe(null);
    expect(loading.textContent).toBe('Loading message');
    expect(root.querySelector('.msg-source-note').hidden).toBe(true);

    releasePreview();
    await vi.waitFor(() => expect(root.querySelector('.msg-body.msg-source').textContent)
      .toContain('From: Letty'));
    const source = root.querySelector('.msg-body.msg-source').textContent;
    expect(source).toContain(RAW_MARKER);
    expect(source).not.toContain(TAIL_MARKER);
    expect(source.length).toBeLessThanOrEqual(128 * 1024);

    const note = root.querySelector('.msg-source-note');
    expect(note.hidden).toBe(false);
    expect(note.textContent).toContain('Showing the first 128 KB');
    expect(note.textContent).toContain('Download original (.eml)');
    const rawCalls = rawRead.mock.calls.filter(([at]) => at === path);
    expect(rawCalls.length).toBeGreaterThan(0);
    expect(rawCalls.every(([, opts]) => Boolean(opts?.byte_count))).toBe(true);
    expect(rawCalls.some(([, opts]) => opts?.byte_count === 128 * 1024)).toBe(true);

    const download = note.querySelector('.msg-source-download');
    download.click();
    await settle(30);
    expect(saveOriginalMessage).toHaveBeenCalledTimes(1);
    expect(saveOriginalMessage).toHaveBeenLastCalledWith(path, `${SUBJECT}.eml`);
    expect(document.querySelectorAll('.toast')).toHaveLength(0);

    download.click();
    await vi.waitFor(() => expect(saveOriginalMessage).toHaveBeenCalledTimes(2));
    expect(saveOriginalMessage).toHaveBeenLastCalledWith(path, `${SUBJECT}.eml`);
    await vi.waitFor(() => expect([...document.querySelectorAll('.toast')]
      .some((node) => node.textContent === `Saved ${SUBJECT}.eml.`)).toBe(true));
  });
});
