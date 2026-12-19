import { describe, it, expect, vi, afterEach } from 'vitest';

afterEach(() => {
  vi.unstubAllGlobals();
  delete globalThis.puter;
  delete globalThis.puterSdkFailed;
});

describe('host bridge range reads', () => {
  it('reads a whole message in fixed slices from the local store without a prefetch flag', async () => {
    const body = Uint8Array.from({ length: 600_000 }, (_, i) => i % 251);
    const requests = [];
    const listeners = [];
    const webview = {
      addEventListener: (type, fn) => { if (type === 'message') listeners.push(fn); },
      postMessage: (message) => {
        requests.push(message);
        const { id, type, path, offset, count } = message;
        expect(type).toBe('fs.read');
        expect(path).toBe('/user/.mail/objects/2026-12-17/message');
        const slice = body.subarray(offset, offset + count);
        let binary = '';
        for (let i = 0; i < slice.length; i++) binary += String.fromCharCode(slice[i]);
        const result = { data: btoa(binary), size: body.length };
        for (const fn of listeners) fn({ data: { id, ok: true, result } });
      },
    };
    vi.stubGlobal('chrome', { webview });
    vi.stubGlobal('__bkcadMail', { account: { email: 'user@example.com', name: 'User' } });
    const { request } = await import('../src/lib/host.js');
    await import('../src/lib/puter-bridge.js');

    const blob = await globalThis.puter.fs.read('/user/.mail/objects/2026-12-17/message');
    expect(new Uint8Array(await blob.arrayBuffer())).toEqual(body);
    expect(requests.map((r) => r.offset)).toEqual([0, 262144, 524288]);
    expect(requests.map((r) => r.count)).toEqual([262144, 262144, 262144]);
    expect(requests.every((r) => !Object.prototype.hasOwnProperty.call(r, 'prefetch'))).toBe(true);

    requests.length = 0;
    await globalThis.puter.fs.read('/user/.mail/objects/2026-12-17/message', { offset: 10, byte_count: 20 });
    expect(requests).toHaveLength(1);
    expect(requests[0].offset).toBe(10);
    expect(requests[0].count).toBe(20);
    expect(requests[0].prefetch).toBeUndefined();
    expect(typeof request).toBe('function');
  });
});
