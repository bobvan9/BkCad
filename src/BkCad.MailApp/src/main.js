import './lib/puter-bridge.js';
import './styles/tokens.css';
import './styles/base.css';
import './styles/app.css';

import { renderApp } from './ui/app.js';
import { openCompose, closeComposers, isDraftSending, saveOpenDrafts } from './ui/compose.js';
import { renderIntro, renderLoading, renderError, renderPermission } from './ui/gate.js';
import { shouldOnboard, openOnboarding } from './ui/onboarding.js';
import { toast } from './ui/toast.js';
import { MAIL_DIR } from './lib/mailbox.js';
import { createDraftStore } from './lib/drafts.js';
import { createSettings } from './lib/settings.js';
import { hostPrefs, createHostSettings, readLegacySettings } from './lib/hostprefs.js';
import { hostAvailable, request, uploadBytes } from './lib/host.js';
import { memoryStorage } from './lib/readstate.js';
import { createEmptyMailbox } from './lib/empty.js';
import { createSampleDataPopulator } from './lib/demo.js';
import { clickedMessage } from './lib/notify.js';
import { releasePushHere } from './ui/push.js';
import { t, tf } from './lib/i18n.js';
import { normalizeShortcuts, matchShortcut } from './lib/shortcuts.js';

const MAIL_SHORTCUT_ACTIONS = ['undo', 'redo', 'save'];
let hostShortcuts = normalizeShortcuts(
  globalThis.__bkcadMail?.shortcuts,
  MAIL_SHORTCUT_ACTIONS,
);

let demoSession = null;
let mailApp = null;
window.email = { populateSampleData: createSampleDataPopulator(() =>
  window.puter?.auth.isSignedIn() ? demoSession : null,
) };

const root = document.getElementById('app');

globalThis.addEventListener?.('bkcad-host-notice', (event) => {
  const notice = event.detail;
  if (notice?.kind === 'preferences') {
    const next = notice.preferences;
    if (!next || typeof next !== 'object') return;
    if (globalThis.__bkcadMail) {
      globalThis.__bkcadMail.prefs = next;
      globalThis.__bkcadMail.prefsStored = true;
    }
    const pending = mailApp?.applyPreferences?.(next);
    if (pending?.catch) pending.catch(() => {});
    return;
  }
  if (notice?.kind === 'shortcuts') {
    if (globalThis.__bkcadMail && notice.shortcuts && typeof notice.shortcuts === 'object') {
      globalThis.__bkcadMail.shortcuts = notice.shortcuts;
    }
    hostShortcuts = normalizeShortcuts(notice.shortcuts, MAIL_SHORTCUT_ACTIONS);
    return;
  }
  if (notice?.kind === 'storage-trimmed') {
    toast(tf(
      'Local storage was full: {x} oldest local message copies were deleted. Messages on the mail server are unchanged.',
      Number(notice.count) || 0,
    ), { iconName: 'alert' });
  }
});

globalThis.addEventListener?.('bkcad-host-command', (event) => {
  const command = event.detail;
  if (!command || typeof command.name !== 'string') return;
  const pending = mailApp?.handleCommand?.(command.name, command);
  if (pending?.catch) pending.catch(() => {});
});

const nonTextInputs = new Set([
  'button', 'checkbox', 'color', 'file', 'hidden', 'image', 'radio', 'range', 'reset', 'submit',
]);
const isEditableTarget = (target) => {
  if (!(target instanceof Element)) return false;
  if (target.isContentEditable) return true;
  if (target.closest?.('[contenteditable="true"], [contenteditable=""], [contenteditable="plaintext-only"]')) {
    return true;
  }
  if (target.tagName === 'TEXTAREA') return true;
  if (target.tagName === 'INPUT') {
    const type = (target.getAttribute('type') || 'text').toLowerCase();
    return !nonTextInputs.has(type);
  }
  return false;
};
globalThis.addEventListener?.('keydown', (event) => {
  if (event.isComposing) return;
  const action = matchShortcut(event, hostShortcuts);
  if (!action) return;
  const activeModal = [...document.querySelectorAll('.modal-root:not([hidden])')].at(-1);
  if (activeModal && !activeModal.querySelector('.compose-panel')) return;
  if (action === 'undo' || action === 'redo') {
    if (!isEditableTarget(event.target)) return;
    event.preventDefault();
    try { document.execCommand?.(action, false, null); } catch { /* nothing to undo in this field */ }
    return;
  }
  if (action === 'save') {
    event.preventDefault();
    if (saveOpenDrafts()) toast('Draft saved.', { iconName: 'pencil' });
  }
});

// The SDK loads with `defer` ahead of this module; the poll only covers a
// slow network still fetching it.
const waitForPuter = () => new Promise((resolve) => {
  if (window.puter) return resolve(true);
  // A script that failed to load has already said so (index.html marks it):
  // waiting out the poll only kept a skeleton up for ten more seconds.
  if (window.puterSdkFailed) return resolve(false);
  let tries = 0;
  const timer = setInterval(() => {
    if (window.puter || window.puterSdkFailed || ++tries > 100) {
      clearInterval(timer);
      resolve(Boolean(window.puter));
    }
  }, 100);
});

/**
 * The account-scoped key-value store behind read and starred state, so flags
 * follow the account across devices instead of belonging to one browser. No
 * filesystem permission is involved, so this costs no prompt. Absent on a
 * Puter without kv, in which case the flag stores stay local.
 */
const accountStore = () => (window.puter?.kv ? {
  get: (key) => puter.kv.get(key),
  set: (key, value) => puter.kv.set(key, value),
} : null);

/**
 * A request that never got an answer: the SDK's own network and timeout
 * errors, a failed fetch, or the bare request object its older transport
 * rejects with. None of these says anything about access.
 */
const unreachable = (error) => !error?.code || error instanceof TypeError
  || error.code === 'network_error' || error.code === 'request_timeout';

/**
 * Whether the folder can be read. Puter answers a refused or missing path
 * with a coded API error, which is the answer "no". A request that failed
 * to get an answer at all is thrown, not taken for "no": a network blip at
 * start-up showed the permission screen, whose only way on asked for a
 * permission already held.
 */
const canRead = async (path) => {
  try {
    await puter.fs.stat(path);
    return true;
  } catch (error) {
    if (unreachable(error)) throw error;
    return false;
  }
};

const requestPermission = (permission) =>
  puter.perms?.request
    ? puter.perms.request(permission)
    : puter.ui.requestPermission({ permission });

// Puter apps have their own session chrome; a logout option inside the app
// would fight it, so it only exists in the web environment.
const canSignOut = () => window.puter && puter.env !== 'app';

/**
 * A click on a new-mail notification, the one that opened this page
 * included: the SDK hands that one to the first click handler, so this is
 * added before anything else is awaited and held until an inbox is on screen.
 */
let openClicked = null;
let heldClick = null;
const onNotificationClick = (click) => {
  // The tap's target, `?message=<id>`, has served its purpose once read.
  const url = new URL(location.href);
  if (url.searchParams.has('message')) {
    url.searchParams.delete('message');
    history.replaceState(history.state, '', url.href);
  }
  if (openClicked) openClicked(click);
  else heldClick = click;
  // Closes the same notification on the user's other devices.
  if (click?.uid) puter.notifications.dismiss(click.uid).catch(() => {});
};

const signOut = async () => {
  if (!closeComposers()) return;
  await releasePushHere();
  try {
    await puter.auth.signOut();
  } catch {}
  start();
};

// A sign-in or a sign-out <puter-user-menu> did by itself (src/ui/usermenu.js):
// the session has already changed, so what is open cannot be asked about
// first. The composers are closed as far as they will go, which keeps their
// drafts, and start-up runs again for whoever is here now.
const sessionChanged = () => {
  closeComposers();
  start();
};

/**
 * Preferences for the signed-in account. On the desktop host the Options
 * dialog owns them; when the host has not stored them yet, values left in
 * localStorage by the old gear menu are imported once.
 */
async function hostSettingsFor(scope) {
  const boot = globalThis.__bkcadMail;
  if (boot?.prefs && boot.prefsStored === false && hostAvailable()) {
    const legacy = readLegacySettings(scope);
    if (legacy) {
      try {
        const saved = await request('preferences.import', { preferences: legacy });
        if (saved && typeof saved === 'object') {
          boot.prefs = saved;
          boot.prefsStored = true;
        }
      } catch {
        // Keep the host's values; the legacy copy stays in localStorage.
      }
    }
  }
  return createHostSettings(hostPrefs() ?? {});
}

/**
 * The desktop host with no mailbox account yet: open the inbox shell straight
 * away on an empty mailbox. Compose and the account menu open the host's
 * account dialog, and saving there reloads the page signed in.
 */
function startEmpty() {
  const { fs, mailPath, objectsPath } = createEmptyMailbox();
  const storage = memoryStorage();
  const drafts = createDraftStore('local', storage);
  const settings = hostPrefs() ? createHostSettings(hostPrefs()) : createSettings('local', storage);
  const openAccountSettings = () => {
    const pending = puter.auth.openAccountSettings?.();
    if (pending?.catch) pending.catch(() => {});
  };
  mailApp = renderApp(root, {
    fs,
    mailPath,
    objectsPath,
    sample: true,
    account: { username: '' },
    drafts,
    settings,
    onCompose: () => { openAccountSettings(); },
  });
}

/**
 * Save one attachment to wherever the user picks in the desktop host's save
 * dialog. The bytes go up the same chunked channel as fs.write; the host
 * shows the dialog once it has them and writes the file.
 */
async function saveAttachmentAs(blob, name) {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  const token = await uploadBytes('attachment.save', bytes);
  return request('attachment.save-end', { token, name });
}

/**
 * Save the original .eml through the desktop host, which writes straight from
 * the cached file without sending the message bytes through the page.
 */
function saveOriginalMessage(path, name) {
  return request('mail.save-original', { path, name });
}

/**
 * Save every attachment of a message into one folder picked in the host's
 * folder dialog. One dialog for the batch; files already in the folder are
 * kept (the host adds " (1)" style suffixes), and a file that fails does not
 * stop the rest.
 */
async function saveAllAttachmentsAs(files) {
  const picked = await request('attachment.folder-pick');
  if (!picked || picked.cancelled) return { cancelled: true };
  let saved = 0;
  let failed = 0;
  let error = '';
  for (const file of files) {
    try {
      const bytes = new Uint8Array(await file.blob.arrayBuffer());
      const token = await uploadBytes('attachment.save', bytes);
      const result = await request('attachment.save-end', { token, name: file.name, folder: picked.ticket });
      if (result?.saved) saved++;
      else { failed++; error = error || (result?.error || ''); }
    } catch (e) {
      failed++;
      error = error || e?.message || String(e);
    }
  }
  return { saved, failed, folder: picked.name || picked.folder || '', error };
}

async function start() {
  demoSession = null;
  mailApp = null;
  if (!window.puter) {
    renderError(root, 'The Puter SDK could not be loaded. Check your connection and try again.',
      () => location.reload());
    return;
  }
  openClicked = null;

  if (!puter.auth.isSignedIn() && puter.env !== 'app') {
    renderIntro(root, {
      // A dismissed sign-in popup rejects. Letting that escape the button's
      // click handler was an unhandled rejection and told the user nothing;
      // coming back to the same screen is the honest answer, and the button
      // is ready to try again.
      onSignIn: async () => {
        try {
          await puter.auth.signIn();
        } catch {
          return;
        }
        start();
      },
    });
    return;
  }

  if (!puter.auth.isSignedIn()) {
    startEmpty();
    return;
  }

  renderLoading(root, 'Checking your mailbox');

  let username;
  let me = {};
  try {
    me = (await puter.auth.whoami()) ?? {};
    username = me.username;
  } catch (e) {
    renderError(root, tf('Could not look up your account: {x}', e?.message ?? e), start);
    return;
  }

  const mailPath = `/${username}/${MAIL_DIR}`;
  const objectsPath = `${mailPath}/objects`;

  // Being able to stat the folder means read access is already held.
  let readable;
  try {
    readable = await canRead(mailPath);
  } catch (e) {
    renderError(root, tf('Could not reach your mailbox: {x}', e?.message ?? t('the network request failed')), start);
    return;
  }
  if (!readable) {
    renderPermission(root, {
      mailPath,
      requestAccess: async () => {
        try {
          await requestPermission(`fs:${mailPath}:read`);
        } catch {}
        return canRead(mailPath).catch(() => false);
      },
      onGranted: start,
      onSignOut: canSignOut() ? signOut : null,
    });
    return;
  }

  // One store shared by the shell (which lists drafts) and the dialog (which
  // writes them), so neither reads a stale copy. Scoped per account, so
  // drafts never leak between accounts.
  const drafts = createDraftStore(username);
  // Signature and the like: owned by the desktop Options dialog on BkCad;
  // per account in a browser, like the drafts beside it.
  const settings = hostPrefs() ? await hostSettingsFor(username) : createSettings(username);
  // The draft the Compose pill continues: the newest one that is not on its
  // way. For the seconds a send is held with an Undo the newest draft is the
  // message just sent, and continuing that one meant Compose opened nothing.
  const resumable = () => drafts.list()
    .find((entry) => !isDraftSending({ username, mailPath, id: entry.id })) ?? null;

  // New-mail pushes need both: notifications to receive them, and a
  // persistent subscription to run the handler that sends them.
  const canPush = Boolean(puter.notifications?.enable && puter.notifications?.status && puter.events?.onPersistent);

  const accounts = await puter.auth.listAccounts?.() ?? [];
  // Custom folders live on the mail server; the desktop host knows them. A
  // host that cannot answer (or an old build) simply shows the built-in boxes.
  const customFolders = hostAvailable()
    ? await request('folders.list').catch(() => [])
    : [];
  const app = renderApp(root, {
    fs: puter.fs,
    mailPath,
    objectsPath,
    customFolders,
    account: {
      username,
      email: me.email || username,
      name: me.name || '',
      icon: me.icon || 'mail',
    },
    accounts,
    onSwitchAccount: puter.auth.switchAccount
      ? (email) => { puter.auth.switchAccount(email).catch(() => {}); }
      : null,
    getProfilePicture: () => puter.auth.getProfilePicture?.(),
    drafts,
    settings,
    flagStore: accountStore(),
    kv: puter.kv ?? null,
    notifications: puter.notifications ?? null,
    perms: puter.perms ?? null,
    // The Events API, where this Puter has it: the shell watches `.mail` over
    // it instead of polling, so mail shows up as it lands and a change made
    // on another device shows up here. Without it the shell falls back to a
    // timed check.
    events: window.puter?.events ?? null,
    canPush,
    // `hooks` lets the shell hear about the sent copy it has to list, and
    // carries the signature, read fresh on every open.
    onCompose: (prefill, hooks) => openCompose({
      ...hooks,
      username,
      mailPath,
      prefill,
      drafts,
      // A reply always starts its own draft; the bare Compose pill continues
      // the newest one, which is what "closing keeps the draft" has to mean
      // to be worth anything.
      draft: hooks?.draft ?? (prefill ? null : resumable()),
    }),
    // Filing and deleting move files inside .mail. Like sending, the app
    // tries first and only asks when the write is refused -- the permission
    // dialog prompts every time it is called, so asking on launch would mean
    // a dialog on every launch.
    requestWrite: () => requestPermission(`fs:${mailPath}:write`),
    // An attachment can be saved into the user's own files as well as
    // downloaded to the device. The OS's save dialog writes the bytes itself.
    saveToPuter: puter.ui?.showSaveFilePicker
      ? (blob, name) => puter.ui.showSaveFilePicker(blob, name)
      : null,
    // On the desktop the host's own save dialog writes the bytes anywhere on
    // the computer: one file at a time, or a whole message into one folder.
    saveAttachmentAs: hostAvailable() ? saveAttachmentAs : null,
    saveAllAttachmentsAs: hostAvailable() ? saveAllAttachmentsAs : null,
    saveOriginalMessage: hostAvailable() ? saveOriginalMessage : null,
    onSignOut: canSignOut() ? signOut : null,
    onSessionChanged: sessionChanged,
  });

  demoSession = { fs: puter.fs, mailPath, app };
  mailApp = app;
  openClicked = (click) => app.openMessage(clickedMessage(click));
  if (heldClick) {
    openClicked(heldClick);
    heldClick = null;
  }
  if (puter.env !== 'app' && shouldOnboard()) {
    openOnboarding({
      notificationsOn: await app.notificationsOn(),
      onNotify: canPush ? () => app.enableNotifications() : null,
    });
  }
}

waitForPuter().then(() => {
  window.puter?.notifications?.on?.('click', onNotificationClick);
  return start();
}).catch((e) => {
  renderError(root, tf('Something went wrong: {x}', e?.message ?? e), () => location.reload());
  toast(t('Startup failed.'), { iconName: 'alert' });
});
