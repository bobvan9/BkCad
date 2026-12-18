import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createEmptyMailbox } from '../src/lib/empty.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { createSettings } from '../src/lib/settings.js';
import { memoryStorage } from '../src/lib/readstate.js';

const settle = (ms = 150) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
});

const mount = ({ onCompose = vi.fn(), onAccountSettings = vi.fn() } = {}) => {
  const { fs, mailPath, objectsPath } = createEmptyMailbox();
  const storage = memoryStorage();
  renderApp(root, {
    fs,
    mailPath,
    objectsPath,
    sample: true,
    account: { username: '' },
    drafts: createDraftStore('local', storage),
    settings: createSettings('local', storage),
    onCompose,
    onAccountSettings,
  });
  return { onCompose, onAccountSettings };
};

describe('desktop mail with no account set up', () => {
  it('opens straight on the empty inbox list with the full folder chrome', async () => {
    mount();
    await settle();
    expect(root.querySelector('.gate')).toBeNull();
    expect(document.querySelector('.modal-root')).toBeNull();
    const labels = [...root.querySelectorAll('.nav-label')].map((node) => node.textContent);
    expect(labels).toEqual(expect.arrayContaining(['Inbox', 'Starred', 'Sent', 'Drafts', 'Snoozed', 'Archive', 'Trash']));
    expect(root.textContent).toContain('No mail yet.');
    expect(root.querySelector('.side-compose')).not.toBeNull();
  });

  it('sends Compose to the host account dialog instead of opening an unusable composer', async () => {
    const { onCompose } = mount();
    await settle();
    root.querySelector('.side-compose').click();
    expect(onCompose).toHaveBeenCalledTimes(1);
    expect(root.querySelector('.compose-dock, .modal-root')).toBeNull();
  });
});
