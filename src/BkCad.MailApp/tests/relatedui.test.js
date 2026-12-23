import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));

let root;
let sequence = 0;
let scrollCalls;
let originalScrollIntoView;

const b64url = (text) => btoa(String.fromCharCode(...new TextEncoder().encode(text)))
  .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const fakeUuid7 = (date) => {
  const ms = date.getTime().toString(16).padStart(12, '0');
  sequence++;
  return `${ms.slice(0, 8)}-${ms.slice(8, 12)}-7${String(sequence).padStart(3, '0')}-8000-000000000000`;
};

const dayKey = (date) => {
  const pad = (value) => String(value).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
};

const rawMail = ({
  from, to, cc = '', subject, date, messageId = '', inReplyTo = '', references = '', body,
}) => [
  `From: ${from}`,
  `To: ${to}`,
  cc && `Cc: ${cc}`,
  `Subject: ${subject}`,
  `Date: ${date.toUTCString()}`,
  messageId && `Message-ID: ${messageId}`,
  inReplyTo && `In-Reply-To: ${inReplyTo}`,
  references && `References: ${references}`,
  'Content-Type: text/plain; charset=utf-8',
].filter(Boolean).concat(['', body, '']).join('\r\n');

const addMail = async (mailbox, boxDir, date, mail) => {
  const name = `${fakeUuid7(date)}--${b64url(mail.subject)}`;
  const path = `${mailbox.mailPath}/${boxDir}/${dayKey(date)}/${name}`;
  await mailbox.fs.write(path, new Blob([rawMail(mail)]));
  return path;
};

const mount = (mailbox = createSampleMailbox(), extra = {}) => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  const calls = [];
  renderApp(root, {
    fs: mailbox.fs,
    mailPath: mailbox.mailPath,
    objectsPath: mailbox.objectsPath,
    sample: true,
    account: { username: 'sample@puter.com' },
    onCompose: (prefill, hooks) => calls.push({ prefill, extra: hooks }),
    ...extra,
  });
  return calls;
};

const visibleRows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const rowWithSubject = (subject) => visibleRows()
  .find((row) => row.querySelector('.row-subject')?.textContent === subject);
const panel = () => root.querySelector('#msg-related-panel');
const toggle = () => root.querySelector('.msg-related-toggle');
const relatedRows = () => [...(panel()?.querySelectorAll('.msg-related-row') ?? [])];
const tagsOf = (row) => [...row.querySelectorAll('.msg-related-tag')].map((tag) => tag.textContent);
const folderTag = (row) => row.querySelector('.msg-related-tag-folder')?.textContent;
const routeOf = (row) => row.querySelector('.msg-related-route')?.textContent;

const openAndToggle = async (subject) => {
  rowWithSubject(subject).click();
  await settle(400);
  toggle().click();
};

const waitFor = (assertion, timeout = 4000) => vi.waitFor(assertion, { timeout });

beforeEach(() => {
  window.localStorage.clear();
  scrollCalls = [];
  originalScrollIntoView = Element.prototype.scrollIntoView;
  Element.prototype.scrollIntoView = function (options) {
    scrollCalls.push({ row: this, options });
  };
});

afterEach(() => {
  if (originalScrollIntoView === undefined) delete Element.prototype.scrollIntoView;
  else Element.prototype.scrollIntoView = originalScrollIntoView;
  delete globalThis.__bkcadMail;
  root?.remove();
  document.querySelectorAll('.toast, .menu, .modal-root, .compose-dock').forEach((node) => node.remove());
});

describe('the related-messages control beside the subject', () => {
  it('opens the inline thread, labels every row and reopens from cache', async () => {
    mount();
    await settle(400);
    rowWithSubject('Re: Thursday walkthrough').click();
    await settle(400);

    const titleRow = root.querySelector('.msg-title-row');
    const heading = titleRow.querySelector('.msg-subject');
    const button = titleRow.querySelector('.msg-related-toggle');
    expect(heading.textContent).toBe('Re: Thursday walkthrough');
    expect(heading.nextElementSibling).toBe(button);
    expect(button.getAttribute('aria-label')).toBe('Related messages');
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(button.getAttribute('aria-controls')).toBe('msg-related-panel');
    expect(button.querySelector('.msg-related-badge').hidden).toBe(true);
    expect(panel().hidden).toBe(true);

    button.click();
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(panel().hidden).toBe(false);
    expect(panel().querySelector('.msg-related-note')?.textContent).toBe('Finding related messages…');

    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('Related messages · 3'));
    expect(button.getAttribute('aria-label')).toBe('Related messages (3)');
    expect(button.querySelector('.msg-related-badge').textContent).toBe('3');
    expect(button.querySelector('.msg-related-badge').hidden).toBe(false);

    const rows = relatedRows();
    expect(rows).toHaveLength(3);
    expect(rows.map((row) => row.querySelector('.msg-related-sender').textContent))
      .toEqual(['Priya Raman', 'Tom Beckett', 'Priya Raman']);
    expect(rows.map(routeOf)).toEqual([
      'Priya Raman → me', 'Tom Beckett → me', 'Priya Raman → me',
    ]);
    expect(rows.map(tagsOf)).toEqual([
      ['Current', 'Reply', 'Inbox'],
      ['Reply', 'Inbox'],
      ['Inbox'],
    ]);
    expect(rows[0].classList.contains('is-current')).toBe(true);
    expect(rows[0].getAttribute('aria-current')).toBe('true');
    expect(rows[1].classList.contains('is-current')).toBe(false);
    expect(rows[1].getAttribute('aria-current')).toBe(null);
    expect(rows[0].querySelector('.msg-related-subject').textContent).toBe('Re: Thursday walkthrough');
    expect(rows[0].querySelector('.msg-related-snippet').textContent)
      .toContain("Two o'clock is perfect");
    expect(rows[2].querySelector('.msg-related-subject').textContent).toBe('Thursday walkthrough');
    expect(rows[2].querySelector('.msg-related-snippet').textContent)
      .toContain('walk through the storage figures');
    for (const row of rows) {
      expect(row.querySelector('.msg-related-date').textContent).toMatch(/\d{4}/);
    }

    // The open message is read; the two older replies are still unread.
    expect(rows[0].classList.contains('unread')).toBe(false);
    expect(rows[0].querySelector('.msg-related-dot')).toBeNull();
    expect(rows[1].classList.contains('unread')).toBe(true);
    expect(rows[2].classList.contains('unread')).toBe(true);
    expect(rows[1].querySelector('.msg-related-dot')).toBeTruthy();
    expect(rows[1].querySelector('.sr-only')?.textContent).toBe('Unread');

    panel().querySelector('.msg-related-collapse').click();
    expect(panel().hidden).toBe(true);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);

    // Reopening the same conversation uses the cached result with no search.
    button.click();
    expect(panel().hidden).toBe(false);
    expect(panel().querySelector('.msg-related-note')).toBeNull();
    expect(relatedRows()).toHaveLength(3);

    const escape = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    document.body.dispatchEvent(escape);
    expect(escape.defaultPrevented).toBe(true);
    expect(panel().hidden).toBe(true);
    expect(document.activeElement).toBe(button);
  });

  it('keeps the panel open while moving between related messages and collapses on others', async () => {
    mount();
    await settle(400);
    await openAndToggle('Re: Thursday walkthrough');
    await waitFor(() => expect(relatedRows()).toHaveLength(3));
    expect(relatedRows()[0].querySelector('.msg-related-sender').textContent).toBe('Priya Raman');
    const previous = visibleRows().find((row) =>
      row.querySelector('.row-sender')?.textContent === 'Priya Raman'
      && row.querySelector('.row-subject')?.textContent === 'Re: Thursday walkthrough');
    expect(previous.classList.contains('is-open')).toBe(true);
    expect(previous.getAttribute('aria-selected')).toBe('true');

    // Follow the older reply from inside the panel; its row in the left list
    // is highlighted and scrolled into view, without ticking it for bulk work.
    scrollCalls.length = 0;
    relatedRows()[1].click();
    await waitFor(() => expect(relatedRows()[1].classList.contains('is-current')).toBe(true));
    expect(panel().hidden).toBe(false);
    expect(toggle().getAttribute('aria-expanded')).toBe('true');
    expect(relatedRows()[0].classList.contains('is-current')).toBe(false);
    expect(relatedRows()[1].querySelector('.msg-related-sender').textContent).toBe('Tom Beckett');
    expect(relatedRows()[1].getAttribute('aria-current')).toBe('true');
    expect(relatedRows()[1].classList.contains('unread')).toBe(false);
    expect(relatedRows()[0].classList.contains('unread')).toBe(false);
    expect(relatedRows()[2].classList.contains('unread')).toBe(true);
    const target = visibleRows().find((row) =>
      row.querySelector('.row-sender')?.textContent === 'Tom Beckett'
      && row.querySelector('.row-subject')?.textContent === 'Re: Thursday walkthrough');
    expect(target).toBeTruthy();
    expect(target.classList.contains('is-open')).toBe(true);
    expect(target.getAttribute('aria-selected')).toBe('true');
    expect(target.classList.contains('is-selected')).toBe(false);
    expect(previous.classList.contains('is-open')).toBe(false);
    expect(previous.getAttribute('aria-selected')).toBe('false');
    expect(scrollCalls.some((call) => call.row === target && call.options?.block === 'nearest')).toBe(true);

    // Opening an unrelated message from the list folds the panel away and
    // moves the active-row highlight with it.
    const receipt = rowWithSubject('Your receipt from Nimbus Coffee');
    receipt.click();
    await settle(400);
    expect(receipt.classList.contains('is-open')).toBe(true);
    expect(target.classList.contains('is-open')).toBe(false);
    expect(panel().hidden).toBe(true);
    expect(toggle().getAttribute('aria-expanded')).toBe('false');
    expect(toggle().querySelector('.msg-related-badge').hidden).toBe(true);
    expect(panel().children).toHaveLength(0);
  });

  it('shows the current message when it is opened from Trash', async () => {
    const mailbox = createSampleMailbox();
    const date = new Date();
    await addMail(mailbox, 'trash', date, {
      from: 'Priya Raman <priya@northgate.example>',
      to: 'sample@puter.com',
      subject: 'Re: Thursday walkthrough',
      date,
      messageId: '<trashed-walkthrough@northgate.example>',
      references: '<walkthrough-3@northgate.example>',
      body: 'A trashed follow-up about the walkthrough.',
    });
    mount(mailbox);
    await settle(400);
    [...root.querySelectorAll('.nav-item')].find((item) => item.textContent.includes('Trash')).click();
    await settle(400);
    rowWithSubject('Re: Thursday walkthrough').click();
    await settle(400);
    toggle().click();
    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('Related messages · 4'));

    const rows = relatedRows();
    expect(rows).toHaveLength(4);
    const current = rows.find((row) => row.classList.contains('is-current'));
    expect(current).toBeTruthy();
    expect(folderTag(current)).toBe('Trash');
    expect(tagsOf(current)).toEqual(['Current', 'Reply', 'Trash']);
    expect(current.querySelector('.msg-related-snippet').textContent)
      .toContain('A trashed follow-up');
    expect(rows.filter((row) => folderTag(row) === 'Trash')).toHaveLength(1);
    expect(rows.filter((row) => folderTag(row) === 'Inbox')).toHaveLength(3);
  });

  it('notes when one folder could not be checked instead of reporting a complete thread', async () => {
    const mailbox = createSampleMailbox();
    const realReaddir = mailbox.fs.readdir.bind(mailbox.fs);
    mailbox.fs.readdir = async (path) => {
      if (String(path).endsWith('/sent')) throw new Error('offline');
      return realReaddir(path);
    };
    mount(mailbox);
    await settle(400);
    await openAndToggle('Re: Thursday walkthrough');
    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('Related messages · 3'));
    const notes = [...panel().querySelectorAll('.msg-related-note')].map((note) => note.textContent);
    expect(notes).toContain('Could not check all folders.');
  });
});

describe('related messages across folders and drafts', () => {
  it('lists Sent, custom, Snoozed and Drafts, leaves Trash and strangers out, and follows them', async () => {
    const mailbox = createSampleMailbox();
    const now = Date.now();
    const at = (offset) => new Date(now - offset);

    await addMail(mailbox, 'sent', at(60_000), {
      from: 'sample@puter.com',
      to: 'Priya Raman <priya@northgate.example>',
      subject: 'Re: Thursday walkthrough',
      date: at(60_000),
      messageId: '<walkthrough-4@northgate.example>',
      inReplyTo: '<walkthrough-3@northgate.example>',
      references: '<walkthrough-1@northgate.example> <walkthrough-2@northgate.example>',
      body: 'I will bring the updated cost sheet.',
    });
    await addMail(mailbox, 'f-work', at(180_000), {
      from: 'Priya Raman <priya@northgate.example>',
      to: 'sample@puter.com',
      subject: 'Fwd: Thursday walkthrough',
      date: at(180_000),
      body: 'Forwarding the walkthrough notes for the team.',
    });
    await addMail(mailbox, 'snoozed', at(120_000), {
      from: 'Priya Raman <priya@northgate.example>',
      to: 'sample@puter.com',
      subject: 'Fwd: Thursday walkthrough',
      date: at(120_000),
      messageId: '<snoozed-walkthrough@northgate.example>',
      inReplyTo: '<walkthrough-3@northgate.example>',
      body: 'Snoozed follow-up with the final numbers.',
    });
    await addMail(mailbox, 'trash', at(30_000), {
      from: 'Priya Raman <priya@northgate.example>',
      to: 'sample@puter.com',
      subject: 'Re: Thursday walkthrough',
      date: at(30_000),
      messageId: '<trash-walkthrough@northgate.example>',
      references: '<walkthrough-1@northgate.example>',
      body: 'This message is in the trash and should stay out of the list.',
    });
    await addMail(mailbox, 'objects', at(90_000), {
      from: 'Mallory <mallory@external.example>',
      to: 'sample@puter.com',
      subject: 'Fwd: Thursday walkthrough',
      date: at(90_000),
      body: 'A stranger with the same subject should not join.',
    });

    const drafts = createDraftStore('sample', memoryStorage());
    drafts.save({
      id: 'd1',
      to: 'Priya Raman <priya@northgate.example>',
      cc: '',
      subject: 'Re: Thursday walkthrough',
      body: 'Draft notes for the walkthrough.',
      html: '',
      inReplyTo: '',
      references: '<walkthrough-3@northgate.example>',
      domain: 'puter.email',
    });

    const calls = mount(mailbox, {
      customFolders: [{ box: 'f-work', name: 'Work' }],
      drafts,
    });
    await settle(400);
    await openAndToggle('Re: Thursday walkthrough');
    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('Related messages · 7'));

    const rows = relatedRows();
    expect(rows).toHaveLength(7);
    expect(rows.some((row) => folderTag(row) === 'Trash')).toBe(false);
    expect(rows.some((row) => routeOf(row)?.includes('Mallory'))).toBe(false);
    expect(rows.some((row) => row.querySelector('.msg-related-snippet').textContent
      .includes('stay out of the list'))).toBe(false);
    expect(rows.map(folderTag)).toEqual([
      'Drafts', 'Sent', 'Snoozed', 'Work', 'Inbox', 'Inbox', 'Inbox',
    ]);

    const draftRow = rows[0];
    expect(tagsOf(draftRow)).toEqual(['Reply', 'Drafts']);
    expect(routeOf(draftRow)).toBe('me → Priya Raman');
    expect(draftRow.querySelector('.msg-related-snippet').textContent)
      .toContain('Draft notes for the walkthrough.');
    expect(draftRow.classList.contains('unread')).toBe(false);

    const sentRow = rows[1];
    expect(tagsOf(sentRow)).toEqual(['Reply', 'Sent']);
    expect(routeOf(sentRow)).toBe('me → Priya Raman');
    expect(sentRow.querySelector('.msg-related-snippet').textContent)
      .toBe('I will bring the updated cost sheet.');

    const snoozedRow = rows[2];
    expect(tagsOf(snoozedRow)).toEqual(['Forward', 'Snoozed']);
    expect(routeOf(snoozedRow)).toBe('Priya Raman → me');
    expect(snoozedRow.querySelector('.msg-related-snippet').textContent)
      .toBe('Snoozed follow-up with the final numbers.');

    const workRow = rows[3];
    expect(tagsOf(workRow)).toEqual(['Same subject', 'Work']);
    expect(routeOf(workRow)).toBe('Priya Raman → me');
    expect(workRow.querySelector('.msg-related-snippet').textContent)
      .toBe('Forwarding the walkthrough notes for the team.');

    const current = rows[4];
    expect(tagsOf(current)).toEqual(['Current', 'Reply', 'Inbox']);
    expect(current.querySelector('.msg-related-snippet').textContent)
      .toContain("Two o'clock is perfect");

    // Opening a draft row starts the composer and leaves the panel where it was.
    draftRow.click();
    await settle(50);
    expect(calls).toHaveLength(1);
    expect(calls[0].prefill).toBeNull();
    expect(calls[0].extra.draft.id).toBe('d1');
    expect(panel().hidden).toBe(false);
    expect(relatedRows()).toHaveLength(7);

    // Following a related message in another folder switches there and keeps
    // the conversation open with the new message highlighted.
    scrollCalls.length = 0;
    workRow.click();
    await waitFor(() => expect(root.querySelector('.msg-subject')?.textContent)
      .toBe('Fwd: Thursday walkthrough'));
    await waitFor(() => expect(panel().hidden).toBe(false));
    await waitFor(() => expect(relatedRows()).toHaveLength(7));
    const moved = relatedRows().find((row) => row.classList.contains('is-current'));
    expect(folderTag(moved)).toBe('Work');
    expect(tagsOf(moved)).toEqual(['Current', 'Same subject', 'Work']);
    expect(moved.querySelector('.msg-related-snippet').textContent)
      .toBe('Forwarding the walkthrough notes for the team.');
    expect(toggle().getAttribute('aria-expanded')).toBe('true');
    const workListRow = rowWithSubject('Fwd: Thursday walkthrough');
    expect(workListRow).toBeTruthy();
    expect(workListRow.classList.contains('is-open')).toBe(true);
    expect(workListRow.getAttribute('aria-selected')).toBe('true');
    expect(visibleRows().filter((row) => row.classList.contains('is-open'))).toEqual([workListRow]);
    expect(scrollCalls.some((call) => call.row === workListRow && call.options?.block === 'nearest')).toBe(true);
  });

  it('loads older pages until a related target has a selected row in the left list', async () => {
    mount(createSampleMailbox(), { pageSize: 2 });
    await settle(400);
    await openAndToggle('Re: Thursday walkthrough');
    await waitFor(() => expect(relatedRows()).toHaveLength(3));
    expect(rowWithSubject('Thursday walkthrough')).toBeUndefined();

    const original = relatedRows().find((row) =>
      row.querySelector('.msg-related-subject')?.textContent === 'Thursday walkthrough');
    expect(original).toBeTruthy();
    scrollCalls.length = 0;
    original.click();
    await waitFor(() => expect(root.querySelector('.msg-subject')?.textContent)
      .toBe('Thursday walkthrough'));
    await waitFor(() => expect(rowWithSubject('Thursday walkthrough')?.classList.contains('is-open')).toBe(true));

    const target = rowWithSubject('Thursday walkthrough');
    expect(target.getAttribute('aria-selected')).toBe('true');
    expect(visibleRows().filter((row) => row.classList.contains('is-open'))).toEqual([target]);
    expect(scrollCalls.some((call) => call.row === target && call.options?.block === 'nearest')).toBe(true);
    expect(relatedRows().find((row) => row.classList.contains('is-current'))?.querySelector('.msg-related-subject').textContent)
      .toBe('Thursday walkthrough');
  });

  it('renders the panel in Chinese, including the lone-message note', async () => {
    globalThis.__bkcadMail = { lang: 'zh' };
    mount();
    await settle(400);
    await openAndToggle('Re: Thursday walkthrough');
    const button = toggle();
    expect(button.getAttribute('aria-label')).toBe('相关邮件');
    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('相关邮件 · 3 封'));
    expect(panel().querySelector('.msg-related-collapse').textContent).toBe('收起 ×');
    expect(button.getAttribute('aria-label')).toBe('相关邮件（3）');
    const rows = relatedRows();
    expect(tagsOf(rows[0])).toEqual(['当前', '回复', '收件箱']);
    expect(routeOf(rows[0])).toBe('Priya Raman → 我');
    expect(rows[1].querySelector('.sr-only').textContent).toBe('未读');

    panel().querySelector('.msg-related-collapse').click();
    rowWithSubject('Your receipt from Nimbus Coffee').click();
    await settle(400);
    const loneToggle = toggle();
    loneToggle.click();
    await waitFor(() => expect(panel().querySelector('.msg-related-title')?.textContent)
      .toBe('相关邮件 · 1 封'));
    expect(panel().querySelector('.msg-related-note').textContent).toBe('没有其他相关邮件。');
    expect(loneToggle.getAttribute('aria-label')).toBe('相关邮件');
    expect(loneToggle.querySelector('.msg-related-badge').hidden).toBe(true);
    const lone = relatedRows();
    expect(lone).toHaveLength(1);
    expect(tagsOf(lone[0])).toEqual(['当前', '收件箱']);
    expect(lone[0].classList.contains('is-current')).toBe(true);
  });
});
