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
