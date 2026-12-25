import { describe, it, expect } from 'vitest';
import { splitMessage, parseHeaders, extractSearchText } from '../src/lib/mime.js';
import { enrichMessageBody } from '../src/lib/mailbox.js';

const crlf = (lines) => lines.join('\r\n');

const rawMessage = (contentType, body) => crlf([
  'From: Ana Petrova <ana@example.com>',
  'To: Leo Tanaka <leo@example.com>',
  'Subject: Invoice for August',
  'Date: Tue, 20 Aug 2026 16:30:00 +0000',
  `Content-Type: ${contentType}`,
  '',
  body,
]);

describe('extractSearchText', () => {
  it('includes every textual part, flattened HTML, and skips attachments', () => {
    const boundary = 'outer';
    const alt = 'inner';
    const raw = rawMessage(`multipart/mixed; boundary="${boundary}"`, crlf([
      `--${boundary}`,
      `Content-Type: multipart/alternative; boundary="${alt}"`,
      '',
      `--${alt}`,
      'Content-Type: text/plain; charset=utf-8',
      '',
      'Plain wording here.',
      `--${alt}`,
      'Content-Type: text/html; charset=utf-8',
      '',
      '<html><body><p>HTML <b>wording</b> here.</p></body></html>',
      `--${alt}--`,
      `--${boundary}`,
      'Content-Type: text/plain; name="notes.txt"',
      'Content-Disposition: attachment; filename="notes.txt"',
      '',
      'Attached wording must not match.',
      `--${boundary}--`,
    ]));
    const { head, body } = splitMessage(raw);
    const text = extractSearchText(body, parseHeaders(head));
    expect(text).toContain('Plain wording here.');
    expect(text).toContain('HTML wording here.');
    expect(text).not.toContain('Attached wording');
  });

  it('flattens a single HTML body and ignores non-text bodies', () => {
    const html = rawMessage('text/html; charset=utf-8', '<p>Hello <b>world</b></p>');
    const htmlParts = splitMessage(html);
    expect(extractSearchText(htmlParts.body, parseHeaders(htmlParts.head))).toBe('Hello world');

    const image = rawMessage('image/png', 'binary');
    const imageParts = splitMessage(image);
    expect(extractSearchText(imageParts.body, parseHeaders(imageParts.head))).toBe('');
  });
});

describe('enrichMessageBody', () => {
  it('prefers the slim host view and never reads attachment bytes from the raw file', async () => {
    const slim = rawMessage('text/plain; charset=utf-8', 'Line one.\r\n\r\nThe INVOICE is attached.');
    let rawReads = 0;
    const fs = {
      readView: async (path) => new Blob([slim]),
      read: async () => { rawReads++; return new Blob([slim]); },
    };
    const patch = await enrichMessageBody(fs, { path: '/mail/message' });
    expect(rawReads).toBe(0);
    expect(patch.from).toEqual({ name: 'Ana Petrova', email: 'ana@example.com' });
    expect(patch.snippet).toBe('Line one. The INVOICE is attached.');
    expect(patch.bodyText).toBe('line one. the invoice is attached.');
    expect(patch.unreadable).toBe(false);
  });

  it('falls back to the raw file when the host view is unavailable', async () => {
    const raw = rawMessage('text/plain; charset=utf-8', 'Fallback body text.');
    const fs = {
      readView: async () => { throw new Error('no view'); },
      read: async () => new Blob([raw]),
    };
    const patch = await enrichMessageBody(fs, { path: '/mail/message' });
    expect(patch.bodyText).toBe('fallback body text.');
  });

  it('marks a failed body read without pretending the message itself is unreadable', async () => {
    const fs = {
      readView: async () => { throw new Error('offline'); },
      read: async () => { throw new Error('offline'); },
    };
    const withMetadata = await enrichMessageBody(fs, {
      path: '/mail/message',
      from: { name: 'Ana', email: 'ana@example.com' },
    });
    expect(withMetadata).toEqual({ bodyUnreadable: true, searchIncomplete: false });

    const withoutMetadata = await enrichMessageBody(fs, { path: '/mail/message' });
    expect(withoutMetadata.bodyUnreadable).toBe(true);
    expect(withoutMetadata.unreadable).toBe(true);
  });
});
