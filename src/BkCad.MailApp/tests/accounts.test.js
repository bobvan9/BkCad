import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createHostSettings } from '../src/lib/hostprefs.js';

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

describe('the account switcher in the brand under the desktop host', () => {
  const mountManaged = ({
    accounts = [], account = { username: 'ada@x.com', email: 'ada@x.com', name: 'Ada', icon: 'mail' },
    onSwitchAccount = vi.fn(), onAccountSettings = vi.fn(),
  } = {}) => {
    const { fs, mailPath, objectsPath } = createSampleMailbox();
    renderApp(root, {
      fs, mailPath, objectsPath, sample: true, account, accounts,
      settings: createHostSettings({}), onSwitchAccount, onAccountSettings,
    });
    return { onSwitchAccount, onAccountSettings };
  };
  const brand = () => root.querySelector('.brand-account');
  const openBrandMenu = () => brand().click();

  it('shows the active account icon and name in the brand, with no right-side account button', async () => {
    mountManaged({
      accounts: [
        { email: 'ada@x.com', name: 'Ada', icon: 'briefcase', active: false },
        { email: 'bob@y.com', name: 'Bob', icon: 'shield', active: true },
      ],
    });
    await settle();
    expect(root.querySelector('.brand .brand-icon')).toBeNull();
    expect(brand().querySelector('.brand-name').textContent).toBe('Bob');
    expect(brand().querySelector('.account-badge').style.getPropertyValue('--account-color')).toBe('#4d7c0f');
    expect(brand().getAttribute('aria-label')).toBe('Account: Bob <bob@y.com>');
    expect(brand().title).toBe('Bob <bob@y.com>');
    expect(root.querySelector('.topbar-actions [aria-label="Account"]')).toBeNull();
    expect(root.querySelector('.topbar-actions .avatar-btn')).toBeNull();
    expect(root.querySelector('[aria-label="Settings"]')).toBeNull();
  });

  it('opens the account list from the brand and switches accounts', async () => {
    const { onSwitchAccount } = mountManaged({
      accounts: [
        { email: 'ada@x.com', name: 'Ada', icon: 'mail', active: false },
        { email: 'bob@y.com', name: 'Bob', icon: 'shield', active: true },
      ],
    });
    await settle();
    openBrandMenu();
    const items = [...document.querySelectorAll('.menu [role="menuitemradio"]')];
    expect(items).toHaveLength(2);
    expect(items[0].getAttribute('aria-checked')).toBe('false');
    expect(items[0].querySelector('.account-badge').style.getPropertyValue('--account-color')).toBe('#1d4ed8');
    expect(items[1].getAttribute('aria-checked')).toBe('true');
    expect(items[1].querySelector('.account-badge').style.getPropertyValue('--account-color')).toBe('#4d7c0f');
    expect(items[0].textContent).toContain('ada@x.com');

    items[1].click();
    expect(onSwitchAccount).not.toHaveBeenCalled();

    openBrandMenu();
    [...document.querySelectorAll('.menu [role="menuitemradio"]')][0].click();
    expect(onSwitchAccount).toHaveBeenCalledTimes(1);
    expect(onSwitchAccount).toHaveBeenCalledWith('ada@x.com');
  });

  it('offers Account settings from the brand for a single account and falls back to the default icon', async () => {
    const { onAccountSettings } = mountManaged({
      accounts: [{ email: 'ada@x.com', name: 'Ada', icon: 'unknown', active: true }],
    });
    await settle();
    expect(brand().querySelector('.brand-name').textContent).toBe('Ada');
    expect(brand().querySelector('.account-badge').style.getPropertyValue('--account-color')).toBe('#1d4ed8');
    openBrandMenu();
    expect(document.querySelectorAll('.menu [role="menuitemradio"]')).toHaveLength(0);
    const settings = [...document.querySelectorAll('.menu [role="menuitem"]')]
      .find((item) => item.textContent.includes('Account settings'));
    expect(settings).toBeTruthy();
    settings.click();
    expect(onAccountSettings).toHaveBeenCalledTimes(1);
  });

  it('keeps the brand clickable with no account, showing Mail and opening settings', async () => {
    const { onAccountSettings } = mountManaged({ account: { username: '' } });
    await settle();
    expect(brand().querySelector('.brand-name').textContent).toBe('Mail');
    expect(brand().getAttribute('aria-label')).toBe('Account');
    openBrandMenu();
    expect(document.querySelector('.menu').textContent).toContain('No mailbox account was set up.');
    const settings = [...document.querySelectorAll('.menu [role="menuitem"]')]
      .find((item) => item.textContent.includes('Account settings'));
    settings.click();
    expect(onAccountSettings).toHaveBeenCalledTimes(1);
  });
});
