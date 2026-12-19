/**
 * Per-account badge icons offered in the mailbox account dialog. Ids, glyphs
 * and colours match the desktop picker (BkCad.App/Mail/MailAccountIcons.cs).
 */
export const ACCOUNT_ICONS = [
  { id: 'mail', icon: 'mail', color: '#1d4ed8', label: 'Default' },
  { id: 'briefcase', icon: 'briefcase', color: '#b45309', label: 'Work' },
  { id: 'user', icon: 'user', color: '#047857', label: 'Personal' },
  { id: 'users', icon: 'users', color: '#6d28d9', label: 'Team' },
  { id: 'building', icon: 'building', color: '#0e7490', label: 'Company' },
  { id: 'star', icon: 'star', color: '#b91c1c', label: 'VIP' },
  { id: 'shield', icon: 'shieldPlain', color: '#4d7c0f', label: 'Finance' },
  { id: 'folder', icon: 'folder', color: '#475569', label: 'Project' },
];

export const DEFAULT_ACCOUNT_ICON = 'mail';

/** The badge for an account icon id; unknown or missing ids fall back to the default. */
export function accountIcon(id) {
  const key = String(id ?? '').trim().toLowerCase();
  return ACCOUNT_ICONS.find((entry) => entry.id === key) ?? ACCOUNT_ICONS[0];
}
