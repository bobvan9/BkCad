import { describe, it, expect, vi, afterEach } from 'vitest';

afterEach(() => {
  vi.unstubAllGlobals();
  delete globalThis.puter;
  delete globalThis.puterSdkFailed;
});

const toBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

const connect = async (respond) => {
  const requests = [];
  const listeners = [];
  const webview = {
    addEventListener: (type, fn) => { if (type === 'message') listeners.push(fn); },
    postMessage: (message) => {
      requests.push(message);
      const reply = respond(message);
      if (!reply) return;
      for (const fn of listeners) fn({ data: { id: message.id, ...reply } });
    },
  };
  vi.stubGlobal('chrome', { webview });
  vi.stubGlobal('__bkcadMail', { account: { email: 'user@example.com', name: 'User' } });
  vi.resetModules();
  await import('../src/lib/host.js');
  await import('../src/lib/puter-bridge.js');
  return { requests };
};

describe('desktop host slim message reads', () => {
  it('pages the slim view through mail.view in 256 KB chunks', async () => {
    const body = Uint8Array.from({ length: 600_000 }, (_, i) => i % 251);
    const { requests } = await connect((message) => {
      expect(message.type).toBe('mail.view');
      expect(message.path).toBe('/user/.mail/objects/2026-12-23/message');
      const slice = body.subarray(message.offset, message.offset + message.count);
      return { ok: true, result: { data: toBase64(slice), size: body.length } };
    });
    const blob = await globalThis.puter.fs.readView('/user/.mail/objects/2026-12-23/message');
    expect(blob.type).toBe('message/rfc822');
    expect(new Uint8Array(await blob.arrayBuffer())).toEqual(body);
    expect(requests.map((r) => r.offset)).toEqual([0, 262144, 524288]);
    expect(requests.map((r) => r.count)).toEqual([262144, 262144, 262144]);
  });

  it('opens a decoded part token, pages it and closes it after reading', async () => {
    const bytes = Uint8Array.from({ length: 600_000 }, (_, i) => (i * 7) % 256);
    const { requests } = await connect((message) => {
      if (message.type === 'mail.part-open') {
        expect(message).toMatchObject({ path: '/m', part: 3 });
        return { ok: true, result: { token: 'tok-1', size: bytes.length } };
      }
      if (message.type === 'mail.part-read') {
        expect(message.token).toBe('tok-1');
        const slice = bytes.subarray(message.offset, message.offset + message.count);
        return { ok: true, result: { data: toBase64(slice), size: bytes.length } };
      }
      if (message.type === 'mail.part-close') return { ok: true, result: true };
      throw new Error(`unexpected ${message.type}`);
    });
    const out = await globalThis.puter.fs.readPart('/m', 3);
    expect(out).toEqual(bytes);
    expect(requests.map((r) => r.type)).toEqual([
      'mail.part-open', 'mail.part-read', 'mail.part-read', 'mail.part-read', 'mail.part-close',
    ]);
    expect(requests.filter((r) => r.type === 'mail.part-read').map((r) => [r.offset, r.count]))
      .toEqual([[0, 262144], [262144, 262144], [524288, 75712]]);
    expect(requests.at(-1)).toMatchObject({ type: 'mail.part-close', token: 'tok-1' });
  });

  it('reads one part at a time so tokens stay bounded', async () => {
    const payloads = { 1: Uint8Array.from([1, 2, 3]), 2: Uint8Array.from([4, 5, 6, 7]) };
    const tokens = new Map();
    let seq = 0;
    const { requests } = await connect((message) => {
      if (message.type === 'mail.part-open') {
        const token = `tok-${++seq}`;
        tokens.set(token, payloads[message.part]);
        return { ok: true, result: { token, size: payloads[message.part].length } };
      }
      if (message.type === 'mail.part-read') {
        const bytes = tokens.get(message.token);
        const slice = bytes.subarray(message.offset, message.offset + message.count);
        return { ok: true, result: { data: toBase64(slice), size: bytes.length } };
      }
      if (message.type === 'mail.part-close') {
        tokens.delete(message.token);
        return { ok: true, result: true };
      }
      throw new Error(`unexpected ${message.type}`);
    });
    const [a, b] = await Promise.all([
      globalThis.puter.fs.readPart('/m', 1),
      globalThis.puter.fs.readPart('/m', 2),
    ]);
    expect(a).toEqual(payloads[1]);
    expect(b).toEqual(payloads[2]);
    expect(requests.filter((r) => r.type === 'mail.part-open').map((r) => r.part)).toEqual([1, 2]);
    expect(requests.map((r) => r.type)).toEqual([
      'mail.part-open', 'mail.part-read', 'mail.part-close',
      'mail.part-open', 'mail.part-read', 'mail.part-close',
    ]);
  });

  it('closes the part token when reading a chunk fails', async () => {
    const closes = [];
    const { requests } = await connect((message) => {
      if (message.type === 'mail.part-open') return { ok: true, result: { token: 'tok-err', size: 10 } };
      if (message.type === 'mail.part-read') {
        return { ok: false, error: 'part went away', code: 'not_found' };
      }
      if (message.type === 'mail.part-close') {
        closes.push(message.token);
        return { ok: true, result: true };
      }
      throw new Error(`unexpected ${message.type}`);
    });
    await expect(globalThis.puter.fs.readPart('/m', 1)).rejects.toMatchObject({
      message: 'part went away', code: 'not_found',
    });
    expect(closes).toEqual(['tok-err']);
    expect(requests.map((r) => r.type)).toEqual(['mail.part-open', 'mail.part-read', 'mail.part-close']);
  });

  it('keeps the bytes when closing the token fails after a successful read', async () => {
    const bytes = Uint8Array.from([9, 8, 7]);
    await connect((message) => {
      if (message.type === 'mail.part-open') {
        return { ok: true, result: { token: 'tok-ok', size: bytes.length } };
      }
      if (message.type === 'mail.part-read') {
        return { ok: true, result: { data: toBase64(bytes), size: bytes.length } };
      }
      if (message.type === 'mail.part-close') {
        return { ok: false, error: 'token already gone', code: 'not_found' };
      }
      throw new Error(`unexpected ${message.type}`);
    });
    await expect(globalThis.puter.fs.readPart('/m', 1)).resolves.toEqual(bytes);
  });
});
