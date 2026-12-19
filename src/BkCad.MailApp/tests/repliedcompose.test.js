import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { openCompose } from '../src/ui/compose.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * The replied marker is not set when Reply is clicked, only once the reply has
 * actually been delivered. Failed sends and undone sends leave it alone, and a
 * reply closed and resumed as a draft still remembers which message it answers.
 */

const NAME = '019965b0-0000-7000-8000-000000000001--UGhvdG8';

const REPLY = {
  kind: 'reply',
  to: 'ana@example.com',
  cc: '',
  subject: 'Re: Photo',
  body: '\n\nOn Monday, Ana wrote:\n> Hi',
  inReplyTo: '<photo-1@meridianlabs.example>',
  references: ['<photo-1@meridianlabs.example>'],
  repliedId: NAME,
};

let posts;
let drafts;
let replied;

const submit = (modal) => modal.panel.querySelector('.compose-form')
  .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
const flush = () => vi.advanceTimersByTimeAsync(0);

beforeEach(() => {
  vi.useFakeTimers();
  posts = [];
  drafts = createDraftStore('me', memoryStorage());
  replied = [];
  globalThis.puter = {
    ui: {}, APIOrigin: 'https://api.example', authToken: 't',
    fs: { write: async () => {} },
  };
  globalThis.fetch = async (url, init) => {
    posts.push({ url, body: init.body });
    return { ok: true, json: async () => ({}) };
  };
});

afterEach(() => {
  vi.useRealTimers();
  document.querySelectorAll('.modal-root, .toast').forEach((node) => node.remove());
  delete globalThis.puter;
  delete globalThis.fetch;
});

const openReply = (extra = {}) => openCompose({
  username: 'me',
  mailPath: '/me/.mail',
  prefill: REPLY,
  drafts,
  undoSend: 0,
  onReplied: (name) => replied.push(name),
  ...extra,
});

describe('replied status on send', () => {
  it('marks the original message after a reply is delivered', async () => {
    const modal = openReply();
    submit(modal);
    await flush();

    expect(posts).toHaveLength(1);
    expect(replied).toEqual([NAME]);
  });

  it('does not mark when delivery fails', async () => {
    globalThis.fetch = async () => ({
      ok: false, status: 500, json: async () => ({ message: 'server down' }),
    });
    const modal = openReply();
    submit(modal);
    await flush();

    expect(replied).toEqual([]);
    expect(document.querySelector('.modal-root')).not.toBe(null);
  });

  it('does not mark when the held reply is undone', async () => {
    const modal = openReply({ undoSend: 5 });
    submit(modal);
    await flush();
    expect(replied).toEqual([]);

    [...document.querySelectorAll('.toast-action')].pop().click();
    await flush();
    await vi.advanceTimersByTimeAsync(10_000);

    expect(posts).toHaveLength(0);
    expect(replied).toEqual([]);
  });

  it('marks when a held send finally goes out', async () => {
    const modal = openReply({ undoSend: 5 });
    submit(modal);
    await flush();
    expect(replied).toEqual([]);

    await vi.advanceTimersByTimeAsync(5_100);
    expect(posts).toHaveLength(1);
    expect(replied).toEqual([NAME]);
  });

  it('remembers the replied target across closing and resuming the draft', async () => {
    const modal = openReply();
    modal.panel.querySelector('#compose-subject').value = 'Re: Photo (updated)';
    modal.close();

    const saved = drafts.list();
    expect(saved).toHaveLength(1);
    expect(saved[0].repliedId).toBe(NAME);

    const reopened = openCompose({
      username: 'me',
      mailPath: '/me/.mail',
      prefill: null,
      draft: saved[0],
      drafts,
      undoSend: 0,
      onReplied: (name) => replied.push(name),
    });
    submit(reopened);
    await flush();
    expect(replied).toEqual([NAME]);
  });

  it('does not mark anything when the reply has no replied target', async () => {
    const modal = openReply({ prefill: { ...REPLY, repliedId: '' } });
    submit(modal);
    await flush();

    expect(posts).toHaveLength(1);
    expect(replied).toEqual([]);
  });
});
