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
    expect(t('Resize image')).toBe('调整图片大小');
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

  it('maps the priority reminder strings', () => {
    zh();
    expect(t('Priority reminders')).toBe('重点提醒');
    expect(t('Priority reminders…')).toBe('重点提醒…');
    expect(t('I am the first recipient')).toBe('我是第一收件人');
    expect(t('I am the second recipient')).toBe('我是第二收件人');
    expect(t('I am the third or later recipient')).toBe('我是第三及以后收件人');
    expect(t('Checks your address position in the To order; Cc addresses are not counted.'))
      .toBe('按收件人顺序判断当前邮箱地址的位置，不计算抄送地址，所有抄送地址均不计算。');
    expect(t('Subject keywords')).toBe('标题关键词');
    expect(t('Separate multiple keywords with commas. Matches the message subject.'))
      .toBe('可填写多个关键词，用逗号分隔，匹配邮件标题。');
    expect(t('Body keywords')).toBe('正文关键词');
    expect(t('Separate multiple keywords with commas. Matches the message body.'))
      .toBe('可填写多个关键词，用逗号分隔，匹配邮件正文。');
    expect(t('Sender address keywords')).toBe('发件人地址关键词');
    expect(t('Separate multiple addresses or keywords with commas. Matches the sender address.'))
      .toBe('可填写多个地址或关键词，用逗号分隔，匹配发件人地址。');
    expect(t('Recipient address keywords')).toBe('收件人地址关键词');
    expect(t('Separate multiple addresses or keywords with commas. Matches the To and Cc addresses.'))
      .toBe('可填写多个地址或关键词，用逗号分隔，匹配收件人和抄送地址。');
    expect(t('Open reminder: {x}')).toBe('打开提醒邮件：{x}');
    expect(tf('Open reminder: {x}', '发票')).toBe('打开提醒邮件：发票');
    expect(t('Priority reminder settings saved.')).toBe('重点提醒设置已保存。');
    expect(t('Messages that match any rule appear in the reminder banner above the mailbox until they are handled. Click a title to open the message.'))
      .toBe('符合任一条件的邮件会显示在邮箱顶部的提醒横幅中并滚动标题；点击标题可打开邮件，直到该邮件被视作已处理。');
    expect(t('These rules only apply to messages in Inbox and the 规则收件箱 folder (including its subfolders).'))
      .toBe('此规则只对收件箱和规则收件箱（含子文件夹）中的邮件生效。');
    expect(t('End reminder')).toBe('终止提醒');
    expect(t('Must reply to end the reminder')).toBe('必须回复才终止提醒');
    expect(t('Delayed reading')).toBe('延迟阅读');
    expect(t('Reading time (seconds)')).toBe('阅读时间（秒）');
    expect(t('When delayed reading is selected, a reminder ends after the message body has been open for this long. Default: 10 seconds.'))
      .toBe('选择“延迟阅读”后，在邮件正文界面阅读超过此秒数即视为已处理，提醒随之消失。默认 10 秒。');
    expect(t('The reading time must be a whole number of seconds between 1 and 600.'))
      .toBe('阅读时间必须是 1 到 600 之间的整数秒。');
    expect(t('Reminder period')).toBe('提醒时间范围');
    expect(t('Only remind messages from the last month')).toBe('只提醒一个月之内的邮件');
    expect(t('Only remind messages from the last week')).toBe('只提醒一周之内的邮件');
    expect(t('Only remind messages from the last 3 days')).toBe('只提醒三天之内的邮件');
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
      expect(root.querySelector('.priority-reminder-label').textContent).toContain('重点提醒');
      expect(root.querySelector('[role="region"]').getAttribute('aria-label')).toBe('重点提醒');
    } finally {
      root.remove();
    }
  });
});
