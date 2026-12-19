import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { createHostSettings } from '../src/lib/hostprefs.js';

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = ({ accounts = [], onSwitchAccount = vi.fn() } = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'ada@x.com' },
    accounts, onSwitchAccount,
  });
  return { onSwitchAccount };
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

  it('shows no account list and no duplicate account settings entry for a single account', async () => {
    mount({
      accounts: [{ email: 'ada@x.com', name: 'Ada', active: true }],
    });
    await settle();
    openAccountMenu();
    expect(document.querySelectorAll('.menu [role="menuitemradio"]')).toHaveLength(0);
    expect([...document.querySelectorAll('.menu [role="menuitem"]')]
      .some((item) => item.textContent.includes('Account settings'))).toBe(false);
  });
});

describe('the account switcher in the brand under the desktop host', () => {
  const mountManaged = ({
    accounts = [], account = { username: 'ada@x.com', email: 'ada@x.com', name: 'Ada', icon: 'mail' },
    onSwitchAccount = vi.fn(),
  } = {}) => {
    const { fs, mailPath, objectsPath } = createSampleMailbox();
    renderApp(root, {
      fs, mailPath, objectsPath, sample: true, account, accounts,
      settings: createHostSettings({}), onSwitchAccount,
    });
    return { onSwitchAccount };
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

  it('shows the single account with a fallback icon and no account settings entry', async () => {
    mountManaged({
      accounts: [{ email: 'ada@x.com', name: 'Ada', icon: 'unknown', active: true }],
    });
    await settle();
    expect(brand().querySelector('.brand-name').textContent).toBe('Ada');
    expect(brand().querySelector('.account-badge').style.getPropertyValue('--account-color')).toBe('#1d4ed8');
    openBrandMenu();
    expect(document.querySelectorAll('.menu [role="menuitemradio"]')).toHaveLength(0);
    expect(document.querySelector('.menu').textContent).toContain('Ada <ada@x.com>');
    expect([...document.querySelectorAll('.menu [role="menuitem"]')]
      .some((item) => item.textContent.includes('Account settings'))).toBe(false);
  });

  it('keeps the brand clickable with no account, showing Mail and no settings entry', async () => {
    mountManaged({ account: { username: '' } });
    await settle();
    expect(brand().querySelector('.brand-name').textContent).toBe('Mail');
    expect(brand().getAttribute('aria-label')).toBe('Account');
    openBrandMenu();
    expect(document.querySelector('.menu').textContent).toContain('No mailbox account was set up.');
    expect([...document.querySelectorAll('.menu [role="menuitem"]')]
      .some((item) => item.textContent.includes('Account settings'))).toBe(false);
  });
});
