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
        } else if (message.type === 'dimension-file-info') {
          listener({
            data: {
              id: message.id,
              ok: true,
              result: {
                path: 'C:\\work\\part.bk2d',
                name: 'part.bk2d',
                size: 42,
                user: 'alice',
              },
            },
          });
        } else {
          listener({ data: { id: message.id, ok: true, result: true } });
        }
      },
    },
  };
  return { sent, emit: (data) => listener?.({ data }) };
}

describe('standalone dimension window bridge', () => {
  afterEach(() => {
    delete globalThis.chrome;
    vi.resetModules();
  });

  it('uploads the snapshot metadata and preview buffers before opening the window', async () => {
    vi.resetModules();
    const { hostOpenDimensionWindow } = await import('../src/lib/host.js');
    const { sent } = fakeHost();
    const previewBytes = new Uint8Array(512 * 1024 + 2).fill(1);
    const meta = { version: 1, pageNumber: 3, frame: { width: 100, height: 200 } };

    await hostOpenDimensionWindow(meta, [previewBytes]);

    const begin = sent.find((message) => message.type === 'dimension-open-begin');
    expect(begin).toMatchObject({
      meta,
      lengths: [previewBytes.length],
    });
    expect(sent.filter((message) => message.type === 'dimension-open-chunk')).toHaveLength(2);
    const end = sent.find((message) => message.type === 'dimension-open-end');
    expect(end).toMatchObject({ token: 'open-1' });
    expect(sent.some((message) => message.type === 'dimension-open-fail')).toBe(false);
  });

  it('uploads one preview buffer per page for a multi-page snapshot', async () => {
    vi.resetModules();
    const { hostOpenDimensionWindow } = await import('../src/lib/host.js');
    const { sent } = fakeHost();
    const previewOne = Uint8Array.of(4, 5);
    const previewTwo = Uint8Array.of(6);
    const previewThree = Uint8Array.of(7, 8, 9);
    const meta = {
      version: 2,
      pages: [
        { pageNumber: 1, frame: { width: 100, height: 200 } },
        { pageNumber: 2, frame: { width: 200, height: 100 } },
        { pageNumber: 3, frame: { width: 100, height: 100 } },
      ],
    };

    await hostOpenDimensionWindow(meta, [previewOne, previewTwo, previewThree]);

    const begin = sent.find((message) => message.type === 'dimension-open-begin');
    expect(begin).toMatchObject({
      meta,
      lengths: [previewOne.length, previewTwo.length, previewThree.length],
    });
    expect(sent.filter((message) => message.type === 'dimension-open-chunk')).toHaveLength(3);
    expect(sent.some((message) => message.type === 'dimension-open-end')).toBe(true);
    expect(sent.some((message) => message.type === 'dimension-open-fail')).toBe(false);
  });

  it('removes the temporary transfer when the upload is aborted or rejected', async () => {
    vi.resetModules();
    const { hostOpenDimensionWindow } = await import('../src/lib/host.js');
    const controller = new AbortController();
    const { sent: sentAbort } = fakeHost({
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
    const { sent: sentFail } = fakeHost({ failType: 'dimension-open-chunk' });
    await expect(upload({ version: 1 }, [Uint8Array.of(1)])).rejects.toThrow('Chunk rejected.');
    expect(sentFail.some((message) => message.type === 'dimension-open-fail')).toBe(true);
  });

  it('asks the host for the opened dimension file info', async () => {
    vi.resetModules();
    const { hostDimensionFileInfo } = await import('../src/lib/host.js');
    const { sent } = fakeHost();
    await expect(hostDimensionFileInfo()).resolves.toEqual({
      path: 'C:\\work\\part.bk2d',
      name: 'part.bk2d',
      size: 42,
      user: 'alice',
    });
    expect(sent).toEqual([{ id: 1, type: 'dimension-file-info' }]);
  });

  it('asks the host to pick and open another dimension file', async () => {
    vi.resetModules();
    const { hostOpenDimensionFile } = await import('../src/lib/host.js');
    const { sent } = fakeHost();
    await expect(hostOpenDimensionFile()).resolves.toBe(true);
    expect(sent).toEqual([{ id: 1, type: 'open-dimension-file' }]);
  });

  it('posts tolerance recalculation requests and forwards host failures', async () => {
    vi.resetModules();
    const { hostRecalcDimensionTolerances } = await import('../src/lib/host.js');
    const { sent } = fakeHost();
    const payload = {
      dimensions: [
        {
          index: 0,
          type: 1,
          isNumeric: true,
          nominalValue: 10,
          upperTolerance: 0.1,
          lowerTolerance: 0.1,
        },
      ],
      drawingDefaultTolerance: { kind: 'ISO2768M', rawText: '未注公差按 ISO 2768-m', ranges: [] },
    };
    await expect(hostRecalcDimensionTolerances(payload)).resolves.toBe(true);
    expect(sent).toEqual([{ id: 1, type: 'dimension-recalc-tolerances', ...payload }]);

    vi.resetModules();
    const { hostRecalcDimensionTolerances: recalc } = await import('../src/lib/host.js');
    fakeHost({ failType: 'dimension-recalc-tolerances' });
    await expect(recalc({ dimensions: [] })).rejects.toThrow('Chunk rejected.');
  });

  it('forwards host save requests and answers save-done', async () => {
    vi.resetModules();
    const { onSaveRequested, hostSaveDone } = await import('../src/lib/host.js');
    const { sent, emit } = fakeHost();
    let called = 0;
    onSaveRequested(() => {
      called += 1;
      hostSaveDone(true);
    });
    emit({ type: 'save' });
    expect(called).toBe(1);
    expect(sent).toEqual([{ type: 'save-done', saved: true }]);
  });

  it('posts close, dirty, state and toast notifications without a request id', async () => {
    vi.resetModules();
    const { hostCloseWindow, hostWindowDirty, hostWindowState, hostWindowToast } = await import(
      '../src/lib/host.js'
    );
    const { sent } = fakeHost();
    hostWindowDirty(true);
    hostWindowState({ autoNumber: true, total: 2 });
    hostWindowToast('已保存尺寸文件 part.bk2d。');
    hostCloseWindow();
    expect(sent).toEqual([
      { type: 'window-dirty', dirty: true },
      { type: 'window-state', autoNumber: true, total: 2 },
      { type: 'window-toast', message: '已保存尺寸文件 part.bk2d。' },
      { type: 'window-close' },
    ]);
  });
});
