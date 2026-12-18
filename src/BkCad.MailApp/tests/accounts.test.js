import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = ({ accounts = [], onSwitchAccount = vi.fn(), onAccountSettings = vi.fn() } = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'ada@x.com' },
    accounts, onSwitchAccount, onAccountSettings,
  });
  return { onSwitchAccount, onAccountSettings };
};

const openAccountMenu = () => root.querySelector('.topbar-actions [aria-label="Account"]').click();

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('multiple mailbox accounts in the account menu', () => {
  it('lists every account with the current one checked and switches on click', async () => {
    const accounts = [
      { email: 'ada@x.com', name: 'Ada', active: true },
      { email: 'bob@y.com', name: 'Bob', active: false },
    ];
    const { onSwitchAccount } = mount({ accounts });
    await settle();
    openAccountMenu();
    const items = [...document.querySelectorAll('.menu [role="menuitemradio"]')];
    expect(items).toHaveLength(2);
    expect(items[0].getAttribute('aria-checked')).toBe('true');
    expect(items[1].getAttribute('aria-checked')).toBe('false');
    expect(items[1].textContent).toContain('bob@y.com');
    expect(items[1].textContent).toContain('Bob');

    items[0].click();
    expect(onSwitchAccount).not.toHaveBeenCalled();

    openAccountMenu();
    const again = [...document.querySelectorAll('.menu [role="menuitemradio"]')];
    again[1].click();
    expect(onSwitchAccount).toHaveBeenCalledTimes(1);
    expect(onSwitchAccount).toHaveBeenCalledWith('bob@y.com');
  });

  it('leaves the menu as before when only one account is configured', async () => {
    const { onAccountSettings } = mount({
      accounts: [{ email: 'ada@x.com', name: 'Ada', active: true }],
    });
    await settle();
    openAccountMenu();
    expect(document.querySelectorAll('.menu [role="menuitemradio"]')).toHaveLength(0);
    const settings = [...document.querySelectorAll('.menu [role="menuitem"]')]
      .find((item) => item.textContent.includes('Account settings'));
    expect(settings).toBeTruthy();
    settings.click();
    expect(onAccountSettings).toHaveBeenCalledTimes(1);
  });
});
