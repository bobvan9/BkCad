import { describe, it, expect } from 'vitest';

describe('desktop startup with no account set up', () => {
  it('mounts the inbox shell in Chinese instead of the setup gate or welcome modal', async () => {
    const root = document.createElement('div');
    root.id = 'app';
    document.body.append(root);
    globalThis.__bkcadMail = { account: null, lang: 'zh' };
    await import('../src/main.js');
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(root.querySelector('.gate')).toBeNull();
    expect(document.querySelector('.modal-root')).toBeNull();
    const labels = [...root.querySelectorAll('.nav-label')].map((node) => node.textContent);
    expect(labels).toEqual(expect.arrayContaining(['收件箱', '星标', '已发送', '草稿', '已延后', '归档', '垃圾箱']));
    expect(root.textContent).toContain('还没有邮件。');
  });
});
