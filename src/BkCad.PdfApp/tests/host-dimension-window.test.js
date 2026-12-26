import { afterEach, describe, expect, it, vi } from 'vitest';

function fakeHost({ failType = '', onRequest = null } = {}) {
  const sent = [];
  let listener = null;
  globalThis.chrome = {
    webview: {
      addEventListener(type, handler) {
        if (type === 'message') listener = handler;
      },
      postMessage(message) {
        sent.push(message);
        if (message.id == null) return;
        onRequest?.(message, listener);
        if (message.type === failType) {
          listener({ data: { id: message.id, ok: false, error: 'Chunk rejected.' } });
          return;
        }
        if (message.type === 'dimension-open-begin') {
          listener({ data: { id: message.id, ok: true, result: { token: 'open-1' } } });
        } else {
          listener({ data: { id: message.id, ok: true, result: true } });
        }
      },
    },
  };
  return sent;
}

describe('standalone dimension window bridge', () => {
  afterEach(() => {
    delete globalThis.chrome;
    vi.resetModules();
  });

  it('uploads the snapshot metadata and both buffers before opening the window', async () => {
    vi.resetModules();
    const { hostOpenDimensionWindow } = await import('../src/lib/host.js');
    const sent = fakeHost();
    const documentBytes = new Uint8Array(512 * 1024 + 2).fill(1);
    const previewBytes = Uint8Array.of(9, 8, 7);
    const meta = { version: 1, pageNumber: 3, frame: { width: 100, height: 200 } };

    await hostOpenDimensionWindow(meta, [documentBytes, previewBytes]);

    const begin = sent.find((message) => message.type === 'dimension-open-begin');
    expect(begin).toMatchObject({
      meta,
      lengths: [documentBytes.length, previewBytes.length],
    });
    expect(sent.filter((message) => message.type === 'dimension-open-chunk')).toHaveLength(3);
    const end = sent.find((message) => message.type === 'dimension-open-end');
    expect(end).toMatchObject({ token: 'open-1' });
    expect(sent.some((message) => message.type === 'dimension-open-fail')).toBe(false);
  });

  it('removes the temporary transfer when the upload is aborted or rejected', async () => {
    vi.resetModules();
    const { hostOpenDimensionWindow } = await import('../src/lib/host.js');
    const controller = new AbortController();
    const sentAbort = fakeHost({
      onRequest(message) {
        if (message.type === 'dimension-open-chunk') controller.abort();
      },
    });
    await expect(
      hostOpenDimensionWindow({ version: 1 }, [Uint8Array.of(1), Uint8Array.of(2)], {
        signal: controller.signal,
      }),
    ).rejects.toMatchObject({ name: 'AbortError' });
    expect(sentAbort.some((message) => message.type === 'dimension-open-fail')).toBe(true);
    expect(sentAbort.some((message) => message.type === 'dimension-open-end')).toBe(false);

    vi.resetModules();
    const { hostOpenDimensionWindow: upload } = await import('../src/lib/host.js');
    const sentFail = fakeHost({ failType: 'dimension-open-chunk' });
    await expect(upload({ version: 1 }, [Uint8Array.of(1)])).rejects.toThrow('Chunk rejected.');
    expect(sentFail.some((message) => message.type === 'dimension-open-fail')).toBe(true);
  });

  it('posts close and toast notifications without a request id', async () => {
    vi.resetModules();
    const { hostCloseWindow, hostWindowToast } = await import('../src/lib/host.js');
    const sent = fakeHost();
    hostWindowToast('已保存编号 PDF 和 BKERP C 尺寸 JSON。');
    hostCloseWindow();
    expect(sent).toEqual([
      { type: 'window-toast', message: '已保存编号 PDF 和 BKERP C 尺寸 JSON。' },
      { type: 'window-close' },
    ]);
  });
});
