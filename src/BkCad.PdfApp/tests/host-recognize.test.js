import { afterEach, describe, expect, it, vi } from 'vitest';

function fakeHost(respond) {
  const sent = [];
  let listener = null;
  globalThis.chrome = {
    webview: {
      addEventListener(type, handler) {
        if (type === 'message') listener = handler;
      },
      postMessage(message) {
        sent.push(message);
        listener({ data: { id: message.id, ...respond(message) } });
      },
    },
  };
  return sent;
}

function hostWithPendingEnd(token = 't-1') {
  const sent = [];
  let listener = null;
  globalThis.chrome = {
    webview: {
      addEventListener(type, handler) {
        if (type === 'message') listener = handler;
      },
      postMessage(message) {
        sent.push(message);
        if (message.type === 'recognize-begin') {
          listener({ data: { id: message.id, ok: true, result: { token } } });
        } else if (message.type === 'recognize-chunk') {
          listener({ data: { id: message.id, ok: true, result: true } });
        }
      },
    },
  };
  return {
    sent,
    emit(data) {
      listener({ data });
    },
    complete(message, result) {
      listener({ data: { id: message.id, ok: true, result } });
    },
  };
}

describe('hostRecognizeAccess', () => {
  afterEach(() => {
    delete globalThis.chrome;
    vi.resetModules();
  });

  it('asks the host before recognition', async () => {
    vi.resetModules();
    const { hostRecognizeAccess } = await import('../src/lib/host.js');
    const sent = fakeHost(() => ({ ok: true, result: true }));

    await expect(hostRecognizeAccess()).resolves.toBe(true);
    expect(sent).toEqual([{ id: expect.any(Number), type: 'recognize-access' }]);
  });

  it('rejects with the refusal message from the host', async () => {
    vi.resetModules();
    const { hostRecognizeAccess } = await import('../src/lib/host.js');
    fakeHost(() => ({ ok: false, error: '该账号未开通尺寸识别服务，请联系管理员在「尺寸识别」中开通。' }));

    await expect(hostRecognizeAccess()).rejects.toThrow('该账号未开通尺寸识别服务');
  });
});

describe('hostRecognizeDimensions progress hints', () => {
  afterEach(() => {
    delete globalThis.chrome;
    vi.resetModules();
  });

  it('forwards matching progress hints and stops listening after completion', async () => {
    vi.resetModules();
    const { hostRecognizeDimensions } = await import('../src/lib/host.js');
    const host = hostWithPendingEnd('t-1');
    const hints = [];

    const pending = hostRecognizeDimensions(new Uint8Array([1, 2]), {
      page: 2,
      fileName: '图纸.pdf',
      onProgress: (hint) => hints.push(hint),
    });
    await vi.waitFor(() => expect(host.sent.some((m) => m.type === 'recognize-end')).toBe(true));

    const progress = {
      sections: [{ key: 'surfaceRoughness', count: 1, done: true }],
      dimensionCount: 1,
      defaultToleranceDone: true,
      defaultToleranceLabel: 'ISO 2768-M',
      elapsedMs: 120,
    };
    host.emit({ type: 'recognize-progress', token: 'other', progress });
    host.emit({ type: 'recognize-progress', token: 't-1', progress });
    expect(hints).toEqual([progress]);

    const end = host.sent.find((m) => m.type === 'recognize-end');
    const result = { dimensions: [], truncated: false, elapsedMs: 500 };
    host.complete(end, result);
    await expect(pending).resolves.toEqual(result);

    host.emit({ type: 'recognize-progress', token: 't-1', progress });
    expect(hints).toEqual([progress]);
  });

  it('does not let a failing progress handler break recognition', async () => {
    vi.resetModules();
    const { hostRecognizeDimensions } = await import('../src/lib/host.js');
    const host = hostWithPendingEnd('t-2');

    const pending = hostRecognizeDimensions(new Uint8Array([1]), {
      onProgress: () => {
        throw new Error('hint crashed');
      },
    });
    await vi.waitFor(() => expect(host.sent.some((m) => m.type === 'recognize-end')).toBe(true));

    host.emit({
      type: 'recognize-progress',
      token: 't-2',
      progress: { sections: [], dimensionCount: 0, defaultToleranceDone: false, elapsedMs: 5 },
    });
    const end = host.sent.find((m) => m.type === 'recognize-end');
    const result = { dimensions: [], truncated: false, elapsedMs: 20 };
    host.complete(end, result);

    await expect(pending).resolves.toEqual(result);
  });
});
