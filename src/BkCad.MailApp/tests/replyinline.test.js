import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));

const PNG_B64 = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==';
const PNG = Uint8Array.from(atob(PNG_B64), (ch) => ch.charCodeAt(0));

const FOX_CID = '_Foxmail.1@b3baf688-99eb-9ba7-d3ad-2c3e7d64d568';
const ALI_CID = '__aliyun456';

const rawMessage = (subject) => [
  'From: Letty <letty@boke3d.example>',
  'To: sample@puter.email',
  `Subject: ${subject}`,
  'Date: Tue, 22 Dec 2026 08:51:00 +0800',
  'Message-ID: <drawing-1@boke3d.example>',
  'MIME-Version: 1.0',
  'Content-Type: multipart/related; boundary="rel"; type="text/html"',
  '',
  '--rel',
  'Content-Type: text/html; charset=UTF-8',
  '',
  '<html><body><div>Hi Bob</div>'
    + `<div><img src="cid:${FOX_CID}" width="893"></div>`
    + `<div><img src="cid:${ALI_CID}" style="width: 120px; height: 40px"></div>`
    + '<div><img src="https://track.example/pixel.png"></div>'
    + '<script>window.top.pwned = 1</script>'
    + '<div>THX (see cid:not-an-image inline)</div></body></html>',
  '--rel',
  'Content-Type: image/png',
  `Content-ID: <${FOX_CID}>`,
  'Content-Disposition: inline; filename="drawing.png"',
  'Content-Transfer-Encoding: base64',
  '',
  PNG_B64,
  '--rel',
  'Content-Type: application/octet-stream',
  `Content-ID: <${ALI_CID}>`,
  'Content-Disposition: inline; filename="pasted-image.png"',
  'Content-Transfer-Encoding: base64',
  '',
  PNG_B64,
  '--rel--',
  '',
].join('\r\n');

const htmlOnly = (subject) => [
  'From: Letty <letty@boke3d.example>',
  'To: sample@puter.email',
  `Subject: ${subject}`,
  'Date: Tue, 22 Dec 2026 08:51:00 +0800',
  'Message-ID: <plain-html-1@boke3d.example>',
  'MIME-Version: 1.0',
  'Content-Type: text/html; charset=UTF-8',
  '',
  '<div><b>Hi Bob</b>, see <a href="https://example.com/plan">the plan</a>.</div>'
    + '<div><img src="https://track.example/pixel.png"></div>',
  '',
].join('\r\n');

const missingInline = (subject) => [
  'From: Letty <letty@boke3d.example>',
  'To: sample@puter.email',
  `Subject: ${subject}`,
  'Date: Tue, 22 Dec 2026 08:51:00 +0800',
  'Message-ID: <missing-inline-1@boke3d.example>',
  'MIME-Version: 1.0',
  'Content-Type: text/html; charset=UTF-8',
  '',
  '<div>Hi Bob</div><div><img src="cid:gone@boke3d.example" alt="lost.png"></div><div>THX</div>',
  '',
].join('\r\n');

const darkInk = (subject) => [
  'From: Letty <letty@boke3d.example>',
  'To: sample@puter.email',
  `Subject: ${subject}`,
  'Date: Tue, 22 Dec 2026 08:51:00 +0800',
  'Message-ID: <dark-ink-1@boke3d.example>',
  'MIME-Version: 1.0',
  'Content-Type: text/html; charset=UTF-8',
  '',
  '<div style="font-family: verdana; font-size: 18px; color: rgb(0, 0, 0);">Hi Bob,</div>'
    + '<div style="color: #000000">customer reply:</div>'
    + '<blockquote style="font-family: Tahoma; font-size: 14px; color: #000000">quoted</blockquote>',
  '',
].join('\r\n');

let root;

const openMessage = async (raw, subject) => {
  const mailbox = createSampleMailbox();
  const now = new Date();
  const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
  const name = `01900000-0000-7000-8000-000000000079--${btoa(subject).replace(/=+$/, '')}`;
  await mailbox.fs.write(`${mailbox.objectsPath}/${day}/${name}`, new Blob([raw]));
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  const calls = [];
  renderApp(root, {
    ...mailbox, sample: true, account: { username: 'sample@puter.email' },
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
  });
  await settle(500);
  const row = [...root.querySelectorAll('.row')]
    .find((item) => item.querySelector('.row-subject').textContent === subject);
  row.click();
  await settle(500);
  return calls;
};

const button = (label) => [...root.querySelectorAll('.msg-reply .btn')]
  .find((btn) => btn.textContent.trim() === label);

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  root?.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('replying to a message with inline images', () => {
  it('keeps the message HTML and its inline images in the reply quote', async () => {
    const calls = await openMessage(rawMessage('Drawing complaint'), 'Drawing complaint');

    expect(root.querySelector('.msg-html iframe.msg-frame').srcdoc)
      .toContain(`data:image/png;base64,${PNG_B64}`);

    button('Reply').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill).toMatchObject({
      kind: 'reply',
      to: 'letty@boke3d.example',
      subject: 'Re: Drawing complaint',
      inReplyTo: '<drawing-1@boke3d.example>',
    });
    expect(prefill.body).toBeUndefined();
    expect(prefill.html).toContain('<div>Hi Bob</div>');
    expect(prefill.html).toContain('<div>THX (see cid:not-an-image inline)</div>');
    expect(prefill.html).toContain('Letty wrote:');
    expect(prefill.html).toContain(`<blockquote>`);
    expect(prefill.html).toContain(`src="cid:${FOX_CID}"`);
    expect(prefill.html).toContain(`src="cid:${ALI_CID}"`);
    // The quote keeps an image's displayed size instead of letting a small
    // logo expand to the intrinsic width of its file.
    expect(prefill.html).toContain(`<img src="cid:${FOX_CID}" width="893" style="max-width: 100%; height: auto">`);
    expect(prefill.html).toContain(`<img src="cid:${ALI_CID}" style="width: 120px; height: 40px; max-width: 100%">`);
    // Remote images and scripts are not part of the composer's vocabulary.
    expect(prefill.html).not.toContain('track.example');
    expect(prefill.html).not.toContain('<script');
    expect(prefill.inlineImages).toHaveLength(2);
    expect(prefill.inlineImages[0]).toMatchObject({
      cid: FOX_CID, filename: 'drawing.png', type: 'image/png',
    });
    expect([...prefill.inlineImages[0].bytes]).toEqual([...PNG]);
    expect(prefill.inlineImages[1]).toMatchObject({
      cid: ALI_CID, filename: 'pasted-image.png', type: 'image/png',
    });
    expect([...prefill.inlineImages[1].bytes]).toEqual([...PNG]);
    expect([...await prefill.inlineImages[1].read()]).toEqual([...PNG]);
  });

  it('keeps the inline images on Reply all too', async () => {
    const calls = await openMessage(rawMessage('Drawing complaint'), 'Drawing complaint');

    button('Reply all').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill.kind).toBe('replyAll');
    expect(prefill.html).toContain(`src="cid:${FOX_CID}"`);
    expect(prefill.inlineImages).toHaveLength(2);
  });

  it('quotes an HTML message without inline images as HTML, keeping its markup', async () => {
    const calls = await openMessage(htmlOnly('Plain HTML notice'), 'Plain HTML notice');

    button('Reply').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill.html).toContain('Letty wrote:');
    expect(prefill.html).toContain('<blockquote>');
    expect(prefill.html).toContain('<b>Hi Bob</b>');
    expect(prefill.html).toContain('<a href="https://example.com/plan">the plan</a>');
    expect(prefill.html).not.toContain('track.example');
    expect(prefill.body).toBeUndefined();
    expect(prefill.inlineImages).toEqual([]);
  });

  it('forwards an HTML message as HTML, with its inline images and header', async () => {
    const calls = await openMessage(rawMessage('Drawing complaint'), 'Drawing complaint');

    button('Forward').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill).toMatchObject({
      kind: 'forward',
      subject: 'Fwd: Drawing complaint',
    });
    expect(prefill.body).toBeUndefined();
    expect(prefill.html).toContain('---------- Forwarded message ----------');
    expect(prefill.html).toContain('From: Letty &lt;letty@boke3d.example&gt;');
    expect(prefill.html).toContain('<div>Hi Bob</div>');
    expect(prefill.html).toContain(`src="cid:${FOX_CID}"`);
    expect(prefill.html).toContain(`src="cid:${ALI_CID}"`);
    expect(prefill.html).not.toContain('track.example');
    expect(prefill.html).not.toContain('<script');
    expect(prefill.inlineImages).toHaveLength(2);
  });

  it('forwards an HTML-only message with its formatting intact', async () => {
    const calls = await openMessage(htmlOnly('Plain HTML notice'), 'Plain HTML notice');

    button('Forward').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill.html).toContain('---------- Forwarded message ----------');
    expect(prefill.html).toContain('<b>Hi Bob</b>');
    expect(prefill.html).toContain('<a href="https://example.com/plan">the plan</a>');
    expect(prefill.html).not.toContain('track.example');
  });

  it('keeps the HTML when an inline image part is missing and drops only that image', async () => {
    const calls = await openMessage(missingInline('Missing image'), 'Missing image');

    button('Reply').click();
    expect(calls).toHaveLength(1);
    const { prefill } = calls[0];
    expect(prefill.html).toContain('<div>Hi Bob</div>');
    expect(prefill.html).toContain('<div>THX</div>');
    expect(prefill.html).not.toContain('gone@boke3d.example');
    expect(prefill.inlineImages).toEqual([]);
  });

  it('drops the sender\'s black text colour from reply and forward quotes', async () => {
    const calls = await openMessage(darkInk('Customer reply'), 'Customer reply');

    button('Reply').click();
    button('Forward').click();
    expect(calls).toHaveLength(2);
    for (const { prefill } of calls) {
      expect(prefill.html).toContain('Hi Bob,');
      expect(prefill.html).toContain('font-family: verdana');
      expect(prefill.html).toContain('quoted');
      expect(prefill.html).not.toContain('color: rgb(0, 0, 0)');
      expect(prefill.html).not.toContain('#000000');
    }
  });
});
