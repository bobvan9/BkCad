import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createEmptyMailbox } from '../src/lib/empty.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { createHostSettings, readLegacySettings } from '../src/lib/hostprefs.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * Preferences owned by the BkCad desktop host (Options > Email): the page
 * reads them from the host and has no settings gear of its own.
 */

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const frame = () => root.querySelector('.app-frame');

const mount = async (prefs) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  const settings = createHostSettings(prefs);
  const app = renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' }, settings,
  });
  await settle();
  return { settings, app };
};

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.menu, .toast').forEach((node) => node.remove());
});

describe('createHostSettings', () => {
  it('reads the host values with settings.js fallback and type rules', () => {
    const settings = createHostSettings({ density: 'compact', undoSend: 10 });
    expect(settings.managed).toBe(true);
    expect(settings.get('density', 'default')).toBe('compact');
    expect(settings.get('undoSend', 5)).toBe(10);
    expect(settings.get('signature', '')).toBe('');
    expect(settings.get('signature')).toBeUndefined();
    expect(settings.get('undoSend', '5')).toBe('5');
  });

  it('keeps a write for the session and replaces the whole snapshot on notice', () => {
    const settings = createHostSettings({ density: 'compact' });
    expect(settings.set('density', 'default')).toBe(false);
    expect(settings.get('density', '')).toBe('default');
    settings.replace({ density: 'compact', undoSend: 20, signature: 'Bye' });
    expect(settings.get('density', '')).toBe('compact');
    expect(settings.get('undoSend', 5)).toBe(20);
    expect(settings.get('signature', '')).toBe('Bye');
  });
});

describe('readLegacySettings', () => {
  it('picks up valid values from the old gear menu stores', () => {
    const storage = memoryStorage();
    storage.setItem('puter-mail:settings:ana', JSON.stringify({
      density: 'compact', autoAdvance: true, undoSend: 20, signature: 'Ana\n--', notifyPreviews: false,
    }));
    storage.setItem('puter-mail:conversations', 'off');
    expect(readLegacySettings('ana', storage)).toEqual({
      density: 'compact', undoSend: 20, signature: 'Ana\n--',
    });
  });

  it('skips damaged entries and reports nothing when there is nothing to import', () => {
    const storage = memoryStorage();
    expect(readLegacySettings('ana', storage)).toBeNull();
    storage.setItem('puter-mail:settings:ana', '{oops');
    storage.setItem('puter-mail:conversations', 'maybe');
    expect(readLegacySettings('ana', storage)).toBeNull();
    storage.setItem('puter-mail:settings:ana', JSON.stringify({
      density: 'tiny', undoSend: 600, signature: 42, autoAdvance: 'yes',
    }));
    expect(readLegacySettings('ana', storage)).toBeNull();
  });

  it('has nothing to import from a store that only held the retired settings', () => {
    const storage = memoryStorage();
    storage.setItem('puter-mail:settings:ana', JSON.stringify({ autoAdvance: true }));
    storage.setItem('puter-mail:conversations', 'off');
    expect(readLegacySettings('ana', storage)).toBeNull();
  });
});

describe('the mail app under host preferences', () => {
  it('hides the settings gear and applies host density at launch', async () => {
    await mount({ density: 'compact' });
    expect(root.querySelector('[aria-label="Settings"]')).toBeNull();
    expect(root.querySelector('.brand-account')).not.toBeNull();
    expect(root.querySelector('[aria-label="Account"]')).toBeNull();
    expect(root.querySelector('.topbar-actions .avatar-btn')).toBeNull();
    expect(frame().classList.contains('density-compact')).toBe(true);
    // Every sample message is a row of its own.
    expect(rows()).toHaveLength(14);
  });

  it('applies a new host snapshot without a reload', async () => {
    const { settings, app } = await mount({ density: 'default' });
    expect(frame().classList.contains('density-compact')).toBe(false);
    expect(rows()).toHaveLength(14);

    await app.applyPreferences({
      density: 'compact', undoSend: 0, signature: 'Bye',
    });
    expect(frame().classList.contains('density-compact')).toBe(true);
    expect(rows()).toHaveLength(14);
    expect(settings.get('density', '')).toBe('compact');
    expect(settings.get('undoSend', 5)).toBe(0);
    expect(settings.get('signature', '')).toBe('Bye');

    await app.applyPreferences({ density: 'default' });
    expect(frame().classList.contains('density-compact')).toBe(false);
    expect(rows()).toHaveLength(14);
  });

  it('leaves the sidebar without a Compose/Refresh pill, since the host ribbon carries both', async () => {
    const { fs, mailPath, objectsPath } = createEmptyMailbox();
    renderApp(root, {
      fs, mailPath, objectsPath, sample: true, account: { username: '' },
      drafts: createDraftStore('local', memoryStorage()),
      settings: createHostSettings({}),
      onCompose: () => {},
    });
    await settle();
    expect(root.querySelector('.side-compose')).toBeNull();
    expect(root.querySelector('.side-refresh')).toBeNull();
    const sidebar = root.querySelector('.sidebar');
    expect(sidebar.querySelector('.nav-item .nav-label').textContent).toBe('Inbox');
  });

  it('keeps the gear and localStorage behavior when no host preferences are supplied', async () => {
    const { fs, mailPath, objectsPath } = createSampleMailbox();
    renderApp(root, { fs, mailPath, objectsPath, sample: true, account: { username: 'sample' } });
    await settle();
    expect(root.querySelector('[aria-label="Settings"]')).not.toBeNull();
    expect(root.querySelectorAll('.row')).toHaveLength(14);
  });
});
