import { describe, it, expect, afterEach } from 'vitest';
import { el, raw } from '../src/ui/dom.js';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { t, tf, isZh, locale } from '../src/lib/i18n.js';

afterEach(() => {
  delete globalThis.__bkcadMail;
});

describe('without a host language', () => {
  it('leaves every string in English', () => {
    expect(isZh()).toBe(false);
    expect(locale()).toBeUndefined();
    expect(t('Inbox')).toBe('Inbox');
    expect(t('3 messages')).toBe('3 messages');
    expect(tf('Moved {x} to {x}.', '3 messages', 'Trash')).toBe('Moved 3 messages to Trash.');
    const node = el('button', { title: 'Compose' }, 'Send');
    expect(node.textContent).toBe('Send');
    expect(node.title).toBe('Compose');
  });
});

describe('with Chinese asked for', () => {
  const zh = () => {
    globalThis.__bkcadMail = { lang: 'zh' };
  };

  it('maps exact strings from the dictionary', () => {
    zh();
    expect(isZh()).toBe(true);
    expect(locale()).toBe('zh-CN');
    expect(t('Inbox')).toBe('收件箱');
    expect(t('Replied')).toBe('已回复');
    expect(t('Something went wrong')).toBe('出错了');
    expect(el('button', { title: 'Compose' }, 'Send').textContent).toBe('发送');
  });

  it('maps runtime strings through their template patterns', () => {
    zh();
    expect(t('3 messages')).toBe('3 封邮件');
    expect(t('(no subject)')).toBe('（无主题）');
  });

  it('fills templates without touching what the caller passed in', () => {
    zh();
    expect(tf('{x} of {x}', 1, 3)).toBe('1 / 3');
    expect(tf('Moved {x} to {x}.', '2 封邮件', t('Trash'))).toBe('已将 2 封邮件 移至垃圾箱。');
    // A subject or sender is user data, never a dictionary key.
    expect(tf('{x} could not be moved.', 'Inbox')).toBe('Inbox无法移动。');
    expect(tf(
      'Local storage was full: {x} oldest local message copies were deleted. Messages on the mail server are unchanged.',
      3,
    )).toBe('本地存储已满：已删除最早的 3 封本地邮件副本，服务器上的邮件不受影响。');
  });

  it('keeps raw user data and strings without Latin letters out of the dictionary', () => {
    zh();
    const node = el('span', {}, raw('Inbox'), 'Inbox', 42, '中文');
    expect(node.childNodes[0].textContent).toBe('Inbox');
    expect(node.childNodes[1].textContent).toBe('收件箱');
    expect(node.childNodes[2].textContent).toBe('42');
    expect(node.childNodes[3].textContent).toBe('中文');
  });

  it('renders the inbox chrome in Chinese', async () => {
    zh();
    const root = document.createElement('div');
    root.id = 'app';
    document.body.append(root);
    try {
      const { fs, mailPath, objectsPath } = createSampleMailbox();
      renderApp(root, {
        fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
      });
      await new Promise((resolve) => setTimeout(resolve, 250));
      const labels = [...root.querySelectorAll('.nav-label')].map((node) => node.textContent);
      expect(labels).toEqual(expect.arrayContaining(['收件箱', '星标', '已延后', '垃圾箱']));
      expect(root.querySelector('[aria-label="设置"]')).not.toBeNull();
      expect(root.querySelector('[aria-label="Settings"]')).toBeNull();
    } finally {
      root.remove();
    }
  });
});
