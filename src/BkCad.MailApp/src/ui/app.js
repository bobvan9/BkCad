import { el, clear, append, raw } from './dom.js';
import { t, tf, isZh } from '../lib/i18n.js';
import { icon } from './icons.js';
import { loadingPlaceholder } from './loading.js';
import { calendarCard } from './calendar.js';
import { attachMenu, openContextMenu } from './menu.js';
import { openModal } from './modal.js';
import { toast } from './toast.js';
import { applyTheme, currentTheme, isDarkTheme, onThemeChange, THEMES } from './theme.js';
import { notify as hostNotify, hostAvailable, request as hostRequest } from '../lib/host.js';
import { base64ToBytes } from '../lib/clipboard.js';
import { userMenu } from './usermenu.js';
import { openSnooze } from './snooze.js';
import { createSnooze, snoozeTime } from '../lib/snooze.js';
import { openSignatureDialog } from './signature.js';
import { openReminderDialog } from './reminders-dialog.js';
import { discardComposer } from './compose.js';
import {
  turnOnPush, turnOffPush, ensureSubscription, listenForPushes, stopListening,
  pushNeedsHomeScreen, openHomeScreenHint, pushErrorCode, notificationStatus, dismissNewMail,
  pushHealth, subscriptionIssue, healthText, healthAction, openUnblockHint,
} from './push.js';
import {
  createMailbox, enrichMessage, enrichMessageBody, moveMessage, boxPath, BOX_DIRS, dayFolder, messageOrder,
} from '../lib/mailbox.js';
import { createMessageReads } from '../lib/messagereads.js';
import { createBodyIndex } from '../lib/bodyindex.js';
import { yieldTask } from '../lib/work.js';
import { mailSubject, locate, planChanges } from '../lib/watch.js';
import {
  createReadState, createStarState, createRepliedState, createReminderReadState,
  createReminderDeletedState, createOriginState, memoryStorage, flagId,
} from '../lib/readstate.js';
import { draftToMessage } from '../lib/drafts.js';
import { accountIcon } from '../lib/accountIcons.js';
import { mergeContacts } from '../lib/contacts.js';
import { createSettings } from '../lib/settings.js';
import {
  splitMessage, parseHeaders, parseAddress, parseAddressList, decodeWords, decodeBytes, subjectFromFilename,
  extractBodyText, extractHtml, listAttachments, listInlineParts, inlineImageType, isRasterImageType,
  parseListUnsubscribe, referencedCids, listCalendarInvites,
} from '../lib/mime.js';
import { sanitizeHtml } from '../lib/sanitize.js';
import { adaptHtmlForDark } from '../lib/darkmail.js';
import {
  cleanQuoteHtml, replyQuoteHtml, inlineImageCids, withoutInlineImages, textToHtml,
} from '../lib/richtext.js';
import { parseSenderAuth, senderNotice } from '../lib/senderauth.js';
import { linkify } from '../lib/linkify.js';
import {
  formatWhen, formatFullDate, initialFor, hueFor, formatSize,
  dateGroupFor, DATE_GROUPS, DATE_GROUP_LABELS,
} from '../lib/format.js';
import {
  replyRecipients, replySubject, forwardSubject, forwardBlock, bytesToBase64, safeFilename,
  PUTER_DOMAINS, signatureFromSettings,
} from '../lib/compose.js';
import {
  parseQuery, matchesQuery, needsIndexFor, needsSearchRead, mayMatchSubject, createSearchIndex,
  needsBody, needsBodyRead, normalizeSearchText,
} from '../lib/search.js';
import {
  parseMessageId, parseReferences,
} from '../lib/message.js';
import {
  reminderRules, reminderRulesKey, hasReminderRules, rulesNeedBody, rulesNeedRecipientAddresses,
  matchesReminder, isWithinReminderPeriod, reminderSettings, reminderHandled, isReminderScopeFolder,
} from '../lib/reminders.js';
import {
  draftRelatedRecord, findRelated, readRelatedMeta, relatedKey,
} from '../lib/related.js';

/**
 * Reads in flight while a folder's headers are read for the page about to be
 * shown. Higher than the row enrichment above because these rows are about to
 * be drawn and each head is kept in the index, so it is read once rather than
 * again as the list scrolls. Not as many as a search over the rest of a
 * folder, which the user is waiting on.
 */
const HEAD_CONCURRENCY = 12;
const ENRICH_CONCURRENCY = 6;
/**
 * Reads in flight while a search indexes the rest of the folder. The results
 * are what the user is waiting on -- a search over a folder of thousands is
 * the one place the app makes them wait on the index -- so it gets as many
 * reads as the visible rows do; at three, a folder of fifteen hundred took
 * twice as long to search as it does now. Not as many as the row enrichment,
 * which leaves room for the rows and the message being read meanwhile.
 */
const INDEX_CONCURRENCY = 6;
const RELATED_CONCURRENCY = 8;
const INDEX_FLUSH_MS = 2000;
const SEARCH_DEBOUNCE_MS = 200;
const RESULT_PAGE_SIZE = 60;
const FOLDER_WINDOW_SIZE = 300;
const NAV_LS_KEY = 'puter-mail:nav';
const LIST_WIDTH_LS_KEY = 'puter-mail:list-width';
/** Matches the list-pane clamp and splitter width in app.css. */
const LIST_MIN_WIDTH = 280;
const PREVIEW_MIN_WIDTH = 420;
const SPLITTER_WIDTH = 6;
const LIST_WIDTH_STEP = 16;
const LIST_WIDTH_STEP_LARGE = 64;
// New-mail notifications are on unless turned off here; this marks the off.
const NOTIFY_OFF_LS_KEY = 'puter-mail:notify-off';
// Set once this device has been asked; after that only the menu asks.
const NOTIFY_ASKED_LS_KEY = 'puter-mail:notify-asked';
// When the "notifications are off" notice was put away, and for what.
const PUSH_NOTICE_LS_KEY = 'puter-mail:push-notice';
const PUSH_NOTICE_SNOOZE_MS = 7 * 24 * 3600_000;
// A tab coming back checks pushes again, at most this often.
const PUSH_CHECK_MS = 60_000;
// Seconds a send can be taken back for, and the one it is until changed.
const UNDO_SEND_CHOICES = [0, 5, 10, 20, 30];
const UNDO_SEND_DEFAULT = 5;
const BASE_TITLE = 'Mail';
// What the reader shows where a message has no text of its own -- a photo
// sent from a phone with nothing typed under it. A note about the message,
// not part of it, so it is never quoted into an answer.
const EMPTY_BODY = '(no text content)';

/**
 * How often a visible tab looks for new mail when the mailbox cannot be
 * watched -- a Puter without the Events API, a server with it turned off, a
 * subscription that lapsed and could not be made again. Every check is a
 * readdir against the user's own filesystem -- normally one sorted recursive
 * page, or a root/day traversal for large roots and older SDKs. With the
 * watch standing nothing polls: mail is pushed as it lands. A hidden tab does
 * not poll at all; it checks once when it comes back, which is when the
 * answer matters.
 */
const POLL_MS = 60_000;
/**
 * How long a run of filesystem events is gathered before anything is done
 * about it. The server coalesces writes to one file over 250ms; this is per
 * batch, so a dozen messages delivered together are one listing rather than
 * twelve -- and it is long enough that a write this shell made has answered
 * before the event it caused is looked at, so it is recognised as the shell's
 * own rather than another device's.
 */
const WATCH_SETTLE_MS = 500;
const mobile = () => matchMedia('(max-width: 800px)').matches;

/**
 * The inbox shell: top bar with search, folder sidebar, and a
 * content card that swaps between the message list and an open message.
 * `ctx` carries the fs to read from (puter.fs in the app, the in-memory
 * sample mailbox in the tests) plus account/session callbacks. `ctx.events`
 * is the Events API when this Puter has one; the shell watches `.mail` over it
 * and polls only where it cannot.
 *
 * A folder is a mailbox listing plus a way of reading it. Inbox, Sent,
 * Snoozed and Trash are separate mailboxes over sibling folders under `.mail`,
 * all read by the same listing code; Starred is the inbox filtered by the
 * star flags. Sent only exists where sending does.
 *
 * Moving and deleting are moves between those folders, which is what makes
 * undo exact: the reverse move restores the file, and read and star flags are
 * keyed on the filename, so they survive both.
 */
export function renderApp(root, ctx) {
  const messageReads = createMessageReads(ctx.fs);
  // Sending is what creates Sent and Drafts, so neither exists without it.
  const canSend = Boolean(ctx.onCompose);
  const draftStore = canSend ? ctx.drafts : null;

  /**
   * Drafts are not files, so they are not a mailbox -- but the list only
   * knows how to render a mailbox, so the store is wrapped in one. Nothing
   * here reads the filesystem: everything a draft row shows is already in the
   * stored draft.
   */
  const draftsBox = draftStore && (() => {
    const messages = [];
    const relist = () => {
      messages.length = 0;
      // The recipients as the chips they were typed into show them: by name,
      // where the address book has one. A draft stores bare addresses, so its
      // row read `ana@meridianlabs.example` where every other row -- and the
      // chip for the same person in the dialog it opens -- reads "Ana
      // Petrova". The book is the header index asked a second question, as
      // it is for the chips, and is read once per listing rather than per
      // row.
      const names = new Map(mergeContacts(searchIndex.addresses())
        .filter((contact) => contact.name)
        .map((contact) => [contact.email, contact.name]));
      messages.push(...draftStore.list().map((draft) => {
        const message = draftToMessage(draft);
        message.to = message.to.map((person) => ({
          ...person, name: names.get(person.email.toLowerCase()) || person.name,
        }));
        message.bodyText = normalizeSearchText(draft.body ?? '');
        return message;
      }));
      return [...messages];
    };
    return {
      box: 'drafts',
      messages,
      open: async () => relist(),
      loadMore: async () => [],
      // Every draft is already in memory, so the whole folder is the listing.
      listAll: async () => messages,
      get total() { return messages.length; },
      remove(message) {
        const at = messages.indexOf(message);
        if (at !== -1) messages.splice(at, 1);
        return at;
      },
      insert(message) {
        messages.unshift(message);
        return 0;
      },
      get hasMore() { return false; },
      get listError() { return null; },
    };
  })();

  const scope = ctx.sample ? 'sample' : (ctx.account?.username || 'local');
  const storage = ctx.sample ? memoryStorage() : window.localStorage;

  // Custom folders on the mail server, as listed by the desktop host. Each
  // carries a `box` id that is safe as a path segment and is read and moved
  // into like the built-in boxes. Entries without a usable id or name, or
  // whose id is already taken, are skipped rather than drawn twice.
  const normalizeCustomFolders = (entries) => {
    const out = [];
    const seen = new Set(Object.keys(BOX_DIRS));
    for (const entry of Array.isArray(entries) ? entries : []) {
      if (typeof entry?.box !== 'string' || !/^f-[A-Za-z0-9_-]+$/.test(entry.box)) continue;
      if (typeof entry.name !== 'string' || !entry.name) continue;
      if (seen.has(entry.box)) continue;
      seen.add(entry.box);
      out.push({
        box: entry.box,
        label: entry.name,
        path: typeof entry.path === 'string' && entry.path.trim() ? entry.path.trim() : entry.name,
        icon: 'folder',
        custom: true,
        depth: Number.isInteger(entry.depth) && entry.depth > 0 ? entry.depth : 0,
      });
    }
    return out;
  };
  let CUSTOM_FOLDERS = normalizeCustomFolders(ctx.customFolders);
  let CUSTOM_IDS = new Set(CUSTOM_FOLDERS.map((f) => f.box));
  // Priority reminders deliberately cover only the built-in inbox and the
  // server's 规则收件箱 branch (including subfolders); other custom folders
  // never raise reminders.
  const isReminderScopeBox = (box) =>
    box === 'inbox'
    || CUSTOM_FOLDERS.some((folder) => folder.box === box && isReminderScopeFolder(folder));
  const reminderScopeBoxIds = () => [
    'inbox',
    ...CUSTOM_FOLDERS.filter(isReminderScopeFolder).map((folder) => folder.box),
  ];
  const reminderBoxLoaded = new Set();
  const snooze = createSnooze({
    fs: ctx.fs, mailPath: ctx.mailPath, scope, storage,
    kv: ctx.sample ? null : ctx.kv ?? null,
    events: ctx.sample ? null : ctx.events ?? null,
    perms: ctx.sample ? null : ctx.perms ?? null,
    // A snoozed message goes back to the folder it came from; if that folder
    // has since been removed, the inbox is the fallback.
    wakeBox: (box) => (box === 'inbox' || CUSTOM_IDS.has(box) ? box : 'inbox'),
  });
  // A folder name shown in a sentence: the user's own folder names are not UI
  // text and are never translated.
  const viewLabel = (v) => (v?.custom ? v.label : t(v?.label ?? ''));

  const customMailbox = (f) => createMailbox({
    fs: ctx.fs,
    objectsPath: boxPath(ctx.mailPath, f.box),
    box: f.box,
    promotions: snooze.promotions,
    ...(ctx.pageSize ? { pageSize: ctx.pageSize } : {}),
  });

  let boxes = {
    ...Object.fromEntries(Object.keys(BOX_DIRS)
      .filter((box) => box !== 'sent' || canSend)
      .map((box) => [box, createMailbox({
        fs: ctx.fs,
        objectsPath: box === 'inbox' ? ctx.objectsPath : boxPath(ctx.mailPath, box),
        box,
        promotions: snooze.promotions,
        // Only the tests set this: a small page is how "more than one page"
        // is reached over a sample mailbox of thirteen messages.
        ...(ctx.pageSize ? { pageSize: ctx.pageSize } : {}),
      })])),
    ...Object.fromEntries(CUSTOM_FOLDERS.map((f) => [f.box, customMailbox(f)])),
    ...(draftsBox ? { drafts: draftsBox } : {}),
  };
  // Folders whose messages the Starred view gathers: the inbox and every
  // custom server folder. Everything is sorted newest first, as in a folder.
  const isStarredSource = (box) => box === 'inbox' || CUSTOM_IDS.has(box);
  const starredSources = () => ['inbox', ...CUSTOM_FOLDERS.map((f) => f.box)]
    .map((id) => boxes[id])
    .filter(Boolean);
  boxes.starred = {
    box: 'starred',
    get messages() {
      const all = [];
      for (const source of starredSources()) all.push(...source.messages);
      return all.sort((a, b) => messageOrder(b).localeCompare(messageOrder(a)));
    },
    async open() {
      const results = await Promise.allSettled(starredSources().map((source) => source.open()));
      const failed = results.find((result) => result.status === 'rejected');
      if (failed) throw failed.reason;
    },
    async loadMore() {
      const sources = starredSources().filter((source) => source.hasMore);
      const parts = await Promise.all(sources.map((source) => source.loadMore()));
      return parts.flat().sort((a, b) => messageOrder(b).localeCompare(messageOrder(a)));
    },
    cancelLoad() {
      let cancelled = false;
      for (const source of starredSources()) {
        if (source.cancelLoad?.()) cancelled = true;
      }
      return cancelled;
    },
    async listAll({ signal, onProgress } = {}) {
      const all = [];
      let soFar = 0;
      for (const source of starredSources()) {
        if (signal?.aborted) break;
        const entries = await source.listAll({
          signal,
          onProgress: (count) => onProgress?.(soFar + count),
        });
        all.push(...entries);
        soFar += entries.length;
        onProgress?.(soFar);
      }
      return all.sort((a, b) => messageOrder(b).localeCompare(messageOrder(a)));
    },
    forget() {},
    get hasMore() { return starredSources().some((source) => source.hasMore); },
    get total() {
      const sources = starredSources();
      if (sources.some((source) => source.total == null)) return null;
      return sources.reduce((sum, source) => sum + source.total, 0);
    },
    get listError() {
      for (const source of starredSources()) if (source.listError) return source.listError;
      return null;
    },
  };

  const customView = (f) => ({ id: f.box, label: f.label, icon: f.icon, box: f.box, custom: true, depth: f.depth });
  const BUILTIN_VIEWS = [
    { id: 'inbox', label: 'Inbox', icon: 'inbox', box: 'inbox' },
    { id: 'starred', label: 'Starred', icon: 'star', box: 'starred' },
    ...(canSend ? [{ id: 'sent', label: 'Sent', icon: 'send', box: 'sent' }] : []),
    ...(draftsBox ? [{ id: 'drafts', label: 'Drafts', icon: 'pencil', box: 'drafts' }] : []),
    { id: 'snoozed', label: 'Snoozed', icon: 'clock', box: 'snoozed' },
    { id: 'trash', label: 'Trash', icon: 'trash', box: 'trash' },
  ];
  let VIEWS = [...BUILTIN_VIEWS, ...CUSTOM_FOLDERS.map(customView)];

  /**
   * What each folder offers on a row and in the message toolbar. Every action
   * here is an undoable move or a local draft removal: BkCad never deletes a
   * message on the mail server, so there is no permanent delete to offer.
   */
  const ACTIONS = {
    snooze: { label: 'Snooze', icon: 'clock', to: 'snoozed', done: 'Snoozed', busy: 'Snoozing' },
    resnooze: { label: 'Change snooze time', icon: 'clock' },
    unsnooze: { label: 'Unsnooze', icon: 'restore', to: 'inbox', done: 'Unsnoozed', busy: 'Unsnoozing' },
    trash: { label: 'Delete', icon: 'trash', to: 'trash', done: 'Moved', busy: 'Moving' },
    restore: { label: 'Restore', icon: 'restore', to: null, done: 'Restored', busy: 'Restoring' },
    discard: { label: 'Discard draft', icon: 'trash', danger: true },
  };
  const ACTIONS_BY_VIEW = {
    inbox: ['snooze', 'trash'],
    starred: ['snooze', 'trash'],
    sent: ['trash'],
    drafts: ['discard'],
    snoozed: ['unsnooze', 'resnooze', 'trash'],
    trash: ['restore'],
  };
  // A custom folder on the server behaves like the inbox: its mail can be
  // snoozed or moved to Trash.
  const CUSTOM_ACTIONS = ['snooze', 'trash'];
  const actionsFor = (id) => ACTIONS_BY_VIEW[id] ?? (CUSTOM_IDS.has(id) ? CUSTOM_ACTIONS : []);
  // Which listings have been read at least once, so a folder is listed when
  // it is first opened rather than at launch.
  const listed = new Set();
  /**
   * A folder whose contents changed behind its listing -- a message filed
   * into it, a sent copy written, a change heard from another device. It is
   * listed again when next opened, and the catalog that search runs over is
   * read again when next asked for, rather than answering from before the
   * change.
   */
  const outdate = (box) => {
    listed.delete(box);
    boxes[box]?.forget?.();
    reminderBoxLoaded.delete(box);
    relatedConversations.clear();
  };
  // Only the tests set `ctx.sample`: it mounts the shell over the in-memory
  // sample mailbox, which is static and belongs to no account, so its flags
  // stay in memory and nothing is watched or polled for it.
  // Flags render from the local cache immediately and reconcile with the
  // account store in the background.
  const flagOptions = {
    remote: ctx.sample ? null : ctx.flagStore ?? null,
    onChange: () => {
      for (const unit of shownUnits()) if (unit.row) updateRow(unit);
      currentCard?.syncReplied?.();
      updateMeta();
      updateNavCounts();
      scheduleReminders();
    },
  };
  // The mail server's own flags (read, starred, answered) are the account's
  // state. The host reads them at every sync (below) and writes them back
  // whenever this page changes one, which is what makes a message opened or
  // starred at home arrive that way in the office.
  const pushFlagToHost = (flag) => (id, on) => {
    if (ctx.sample || !hostAvailable() || !id) return;
    hostRequest('mail.flag', { id, flag, on }).catch(() => {});
  };
  const readState = createReadState(scope, storage, { ...flagOptions, onWrite: pushFlagToHost('seen') });
  const starState = createStarState(scope, storage, { ...flagOptions, onWrite: pushFlagToHost('starred') });
  const repliedState = createRepliedState(scope, storage, flagOptions);
  const reminderReadState = createReminderReadState(scope, storage, flagOptions);
  const reminderDeletedState = createReminderDeletedState(scope, storage, flagOptions);
  const originState = createOriginState(scope, storage);
  // Preferences that are not flags on a message. Shared with whoever mounted
  // the shell when it has one -- main.js scopes it to the account -- and kept
  // in memory otherwise, which is what the tests want.
  const settings = ctx.settings ?? createSettings(scope, storage);
  const managed = settings.managed === true;
  // The stored choice, held to the choices offered: a hand-edited entry of
  // 600 would be ten minutes of a message that says it was sent.
  // How tight the list is. Compact is the 36px row of a client for someone
  // who reads a lot of mail; the default is the 44px one that reads better.
  const DENSITIES = ['default', 'compact'];
  const density = () => {
    const value = settings.get('density', 'default');
    return DENSITIES.includes(value) ? value : 'default';
  };
  const applyDensity = () => frame.classList.toggle('density-compact', density() === 'compact');

  const undoSendSeconds = () => {
    const value = settings.get('undoSend', UNDO_SEND_DEFAULT);
    return UNDO_SEND_CHOICES.includes(value) ? value : UNDO_SEND_DEFAULT;
  };

  // Reconciling costs one read of the account store, so it happens when the
  // answer might have changed: at startup, on a manual refresh, and when the
  // tab comes back.
  let lastPull = 0;
  const pullFlags = (force = false) => {
    if (!flagOptions.remote) return;
    const now = Date.now();
    if (!force && now - lastPull < 30_000) return;
    lastPull = now;
    readState.pull();
    starState.pull();
    repliedState.pull();
    reminderReadState.pull();
    reminderDeletedState.pull();
  };

  // Replied flags live in this PC's flag store, so a reply sent on another
  // computer is not there. The desktop host can tell which received messages
  // are answered by scanning the synced Sent folder, and those ids are merged
  // into the local flags like any other change.
  const applyHostReplied = (ids) => {
    if (!Array.isArray(ids) || !ids.length) return;
    let changed = false;
    for (const raw of ids) {
      const id = flagId(raw);
      if (!id || repliedState.isReplied(id)) continue;
      repliedState.markReplied(id);
      changed = true;
    }
    if (!changed) return;
    for (const unit of shownUnits()) if (unit.row) updateRow(unit);
    currentCard?.syncReplied?.();
    refreshReminders();
  };

  // The mail server's flags, merged in as changes this device did not make.
  // Local flags for messages the server does not carry the flag on are left
  // alone: an unread here is a message this device has not opened yet.
  const applyHostFlags = (flags) => {
    if (!flags || typeof flags !== 'object') return;
    let changed = false;
    for (const box of Object.values(flags)) {
      if (!box || typeof box !== 'object') continue;
      const seen = Array.isArray(box.seen) ? box.seen : [];
      const starred = Array.isArray(box.starred) ? box.starred : [];
      const answered = Array.isArray(box.answered) ? box.answered : [];
      for (const raw of seen) {
        const id = flagId(raw);
        if (id && !readState.isRead(id)) { readState.importSeen([id]); changed = true; }
      }
      for (const raw of starred) {
        const id = flagId(raw);
        if (id && !starState.isStarred(id)) { starState.importStarred([id]); changed = true; }
      }
      for (const raw of answered) {
        const id = flagId(raw);
        if (id && !repliedState.isReplied(id)) { repliedState.importReplied([id]); changed = true; }
      }
    }
    if (!changed) return;
    for (const unit of shownUnits()) if (unit.row) updateRow(unit);
    currentCard?.syncReplied?.();
    updateMeta();
    updateNavCounts();
  };

  // `mail.sync` answers with the replied ids and the server's flags.
  const applyHostSync = (answer) => {
    if (Array.isArray(answer)) {
      applyHostReplied(answer);
      return;
    }
    if (!answer || typeof answer !== 'object') return;
    applyHostReplied(answer.replied);
    applyHostFlags(answer.flags);
  };

  const HOST_REPLIED_SETTLE_MS = 250;
  const HOST_SYNC_MIN_MS = 30_000;
  let hostRepliedTimer = null;
  let hostRepliedRunning = false;
  let hostRepliedAgain = false;
  let hostServerSyncedAt = Date.now();

  const syncRepliedFromHost = () => {
    if (ctx.sample || !hostAvailable()) return;
    const run = async () => {
      if (hostRepliedRunning) {
        hostRepliedAgain = true;
        return;
      }
      hostRepliedRunning = true;
      try {
        do {
          hostRepliedAgain = false;
          if (!frame.isConnected) return;
          const ids = await hostRequest('mail.replied').catch(() => null);
          if (!frame.isConnected) return;
          applyHostReplied(ids);
        } while (hostRepliedAgain);
      } finally {
        hostRepliedRunning = false;
      }
    };
    run();
  };

  const scheduleRepliedScan = () => {
    if (ctx.sample || !hostAvailable()) return;
    clearTimeout(hostRepliedTimer);
    hostRepliedTimer = setTimeout(() => {
      hostRepliedTimer = null;
      syncRepliedFromHost();
    }, HOST_REPLIED_SETTLE_MS);
  };

  const syncServerFromHost = (force = false) => {
    if (ctx.sample || !hostAvailable()) return;
    const now = Date.now();
    if (!force && now - hostServerSyncedAt < HOST_SYNC_MIN_MS) return;
    hostServerSyncedAt = now;
    hostRequest('mail.sync')
      .then((answer) => { if (frame.isConnected) applyHostSync(answer); })
      .catch(() => { if (frame.isConnected) syncRepliedFromHost(); });
  };

  let opened = null;      // message currently shown in the message view
  // The reader's related-messages panel: what it is showing, its last result
  // and the per-reader DOM that draws it.
  const relatedMetaCache = new Map();     // path -> Promise<metadata>
  const relatedConversations = new Map(); // member key -> conversation entry
  let relatedOpen = false;
  let relatedOpenKey = '';
  let relatedEntry = null;
  let relatedLoading = false;
  let relatedLookupId = 0;
  let relatedAbort = null;
  let relatedNavId = 0;
  let pendingRelated = null;
  let relatedUi = null;
  // Reply, Reply all and Forward for the open message, once it has been read.
  let replyActions = null;
  let queryText = '';     // what is in the search field
  let query = parseQuery('');
  let folder = 'inbox';   // one of VIEWS[].id

  // Sender and preview per filename, so the mailbox is read once for search
  // rather than once per search.
  const searchIndex = createSearchIndex(scope, storage);
  // Full body text is much larger than header metadata, so it lives in its
  // own bounded IndexedDB cache rather than the synchronous header index.
  const bodyIndex = createBodyIndex(scope, ctx.sample ? null : globalThis.indexedDB);

  const view = () => VIEWS.find((v) => v.id === folder) ?? VIEWS[0];
  const mailbox = () => boxes[view().box];
  const viewShowsBox = (box) => {
    const current = view();
    return current.box === box || (current.box === 'starred' && isStarredSource(box));
  };

  // Mail the user wrote is never new to them.
  const OUTGOING = new Set(['sent', 'drafts']);
  const isUnread = (message) =>
    !OUTGOING.has(message.box) && !readState.isRead(message.name);
  const isRepliedMessage = (message) =>
    Boolean(message) && !OUTGOING.has(message.box) && repliedState.isReplied(message.name);

  /**
   * A row in Sent or Drafts shows who the message went to, so an index entry
   * written before recipients were recorded is no answer for one.
   */
  const hydrate = (message) =>
    searchIndex.hydrate(message, { needsRecipients: OUTGOING.has(message.box) });

  // The inbox is about who wrote to you; Sent and Drafts are about who you
  // wrote to.
  const personFor = (message) => (OUTGOING.has(message.box) ? message.to?.[0] : message.from);
  const personLabelFor = (message) => {
    if (!OUTGOING.has(message.box)) return message.from?.name ?? '…';
    if (!message.to) return '…';
    if (!message.to.length) return t('(no recipient)');
    const [first, ...rest] = message.to;
    const name = first.name || first.email;
    return rest.length ? `${name}, +${rest.length}` : name;
  };

  // The reader's own addresses, so the reader and the "to" line call the user
  // "me" rather than repeating an address they own. The desktop host signs
  // the account in as the full mailbox address; the web app signs in with a
  // bare Puter username on its sending domains.
  const ownAddresses = new Set([
    ...(ctx.account?.username
      ? (ctx.account.username.includes('@')
        ? [ctx.account.username]
        : PUTER_DOMAINS.map((domain) => `${ctx.account.username}@${domain}`))
      : []),
    ...(ctx.account?.email ? [ctx.account.email] : []),
  ].map((address) => String(address).trim().toLowerCase()).filter(Boolean));

  // -- rows ---------------------------------------------------------------------

  /**
   * Every row is one message. `units` mirrors the rows in `optionsEl`, in
   * order, so a row's place in the folder is `units.indexOf(unit)` and nothing
   * has to be remembered.
   */
  let units = [];
  let folderOffset = 0;

  const makeRow = (message) => ({
    id: message.name,
    messages: [message],
    oldest: message,
    latest: message,
    subject: message.subject ?? '',
  });

  // Which rows show a message, so a header read or a changed flag repaints
  // every one of them: the row in the folder or the result of its own in a
  // search.
  const track = (unit) => {
    for (const message of unit.messages) {
      if (!message.units) message.units = new Set();
      message.units.add(unit);
    }
    return unit;
  };
  const forget = (unit) => {
    for (const message of unit.messages) message.units?.delete(unit);
  };

  /**
   * Rebuild the folder's rows from its listing, keeping the row element of
   * every message that is still there -- so a re-listing or a page of older
   * mail does not empty the scroller under the reader.
   *
   * Keyed by folder as well as filename: a row carries the actions of the
   * folder it was built in, and the same file exists under both `objects/`
   * and `trash/` at different times.
   */
  const regroup = () => {
    const at = (unit) => `${unit.latest.box}/${unit.latest.name}`;
    const previous = new Map(units.map((unit) => [at(unit), unit]));
    for (const unit of units) forget(unit);
    units = mailbox().messages.map((message) => track(makeRow(message)));
    for (const unit of units) {
      const old = previous.get(at(unit));
      if (!old) continue;
      if (old.row) {
        unit.row = old.row;
        rowUnit.set(old.row, unit);
      }
      if (selected.has(old)) {
        selected.delete(old);
        selected.add(unit);
      }
      if (opened === old) opened = unit;
    }
    // Whatever the listing no longer holds falls out of the selection: the
    // action bar went on offering to act on rows that had been replaced under
    // it.
    const held = new Set(units);
    for (const unit of [...selected]) if (!held.has(unit)) selected.delete(unit);
    // A row that was kept may have been built before its header was read, so
    // it says what it says now rather than what it said then.
    for (const unit of units) if (unit.row) updateRow(unit);
    // A message the listing no longer holds cannot stay open over it.
    if (opened && !searching() && !units.includes(opened)) closeReader({ focusRow: false });
  };

  // A message shown as one result of a search, kept per message so its row
  // survives the repaints that indexing drives.
  const resultUnits = new WeakMap();
  const resultUnit = (message) => {
    let unit = resultUnits.get(message);
    if (!unit) {
      unit = track(makeRow(message));
      resultUnits.set(message, unit);
    }
    return unit;
  };

  // Whichever set of rows is on screen: the folder's rows, or the search
  // results.
  const shownUnits = () => (searching() ? results.slice(resultOffset, resultOffset + RESULT_PAGE_SIZE).map(resultUnit) : folderWindow());

  const unitStarred = (unit) => starState.isStarred(unit.latest.name);
  const unitUnread = (unit) => isUnread(unit.latest);
  const unitReplied = (unit) => isRepliedMessage(unit.latest);
  const unitClipped = (unit) => Boolean(unit.latest.hasAttachments);
  // The subject a filename gave can be corrected by the header read, so it is
  // asked for rather than cached.
  const unitSubject = (unit) => unit.latest?.subject ?? '';
  const personLabel = (unit) => personLabelFor(unit.latest);

  /** Every message the actions on these rows apply to. */
  const messagesOf = (list) => list.map((unit) => unit.latest);
  const countOf = (list) => list.length;

  // -- top bar ----------------------------------------------------------------

  const menuBtn = el('button.icon-btn', {
    type: 'button', html: icon('menu', 20), 'aria-label': 'Main menu', 'aria-expanded': 'false',
  });

  let searchTimer = null;
  const searchInput = el('input.search-input', {
    type: 'search',
    placeholder: 'Search mail',
    'aria-label': 'Search mail',
    // Typing in a mailbox of thousands cannot start a listing per keystroke.
    oninput: () => {
      searchController?.abort();
      indexQueue.length = 0;
      indexNext = 0;
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => runSearch(searchInput.value), SEARCH_DEBOUNCE_MS);
    },
  });

  // In BkCad the gear menu's options and mailbox account settings live in the
  // desktop Options dialog (Options > Email); the page keeps only the account
  // switcher on this side.
  const themeBtn = !managed && el('button.icon-btn', {
    type: 'button', html: icon('settings', 20), 'aria-label': 'Settings', title: 'Settings',
  });
  if (themeBtn) attachMenu(themeBtn, () => [
    { header: 'Theme' },
    ...THEMES.map((t) => ({
      label: t.label,
      icon: t.icon,
      checked: currentTheme() === t.id,
      onSelect: () => applyTheme(t.id),
    })),
    { separator: true },
    { header: 'Density' },
    ...DENSITIES.map((id) => ({
      label: id === 'compact' ? 'Compact' : 'Default',
      icon: id === 'compact' ? 'rows3' : 'rows2',
      checked: density() === id,
      onSelect: () => {
        settings.set('density', id);
        applyDensity();
      },
    })),
    { separator: true },
    {
      label: 'Priority reminders…',
      icon: 'alert',
      onSelect: () => {
        openReminderDialog({
          value: reminderSettings(settings),
          onSave: (next) => {
            const ok = [
              settings.set('remindRecipientFirst', next.recipientFirst),
              settings.set('remindRecipientSecond', next.recipientSecond),
              settings.set('remindRecipientLater', next.recipientLater),
              settings.set('remindSubjectKeywordsEnabled', next.subjectKeywordsEnabled),
              settings.set('remindSubjectKeywords', next.subjectKeywords),
              settings.set('remindBodyKeywordsEnabled', next.bodyKeywordsEnabled),
              settings.set('remindBodyKeywords', next.bodyKeywords),
              settings.set('remindSenderAddressKeywordsEnabled', next.senderAddressKeywordsEnabled),
              settings.set('remindSenderAddressKeywords', next.senderAddressKeywords),
              settings.set('remindRecipientAddressKeywordsEnabled', next.recipientAddressKeywordsEnabled),
              settings.set('remindRecipientAddressKeywords', next.recipientAddressKeywords),
              settings.set('remindEndReply', next.endReply),
              settings.set('remindEndRead', next.endRead),
              settings.set('remindEndDeleted', next.endDeleted),
              settings.set('remindReadSeconds', next.readSeconds),
              settings.set('remindWithinDays', next.withinDays),
            ].every(Boolean);
            refreshReminders();
            toast(
              ok ? 'Priority reminder settings saved.'
                : 'The priority reminder settings could not be saved on this device.',
              { iconName: 'alert' },
            );
          },
        });
      },
    },
    // Writing only exists where sending does.
    canSend && { separator: true },
    canSend && { header: 'Writing' },
    // How long a send is held with an Undo before the message goes. Five
    // seconds is the length of the moment in which the missing attachment is
    // noticed; anything longer and "Sent" stops meaning sent.
    ...(canSend ? UNDO_SEND_CHOICES.map((seconds) => ({
      label: seconds ? `Undo send for ${seconds} seconds` : 'No undo send',
      icon: seconds ? 'undo' : 'send',
      checked: undoSendSeconds() === seconds,
      onSelect: () => {
        settings.set('undoSend', seconds);
        toast(seconds
          ? `A sent message can be taken back for ${seconds} seconds.`
          : 'Messages are sent as soon as you press Send.', { iconName: seconds ? 'undo' : 'send' });
      },
    })) : []),
    canSend && {
      label: 'Signature…',
      icon: 'signature',
      onSelect: () => openSignatureDialog({
        value: settings.get('signature', ''),
        onSave: (text) => {
          const ok = settings.set('signature', text);
          toast(
            !ok ? 'The signature could not be saved on this device.'
              : text ? 'Signature saved.' : 'Signature removed.',
            { iconName: ok ? 'signature' : 'alert' },
          );
        },
      }),
    },
    // A browser asks for notification permission only from a click, so this
    // menu item and the welcome dialog are where it can be asked for. The
    // desktop host without Puter's notifications has no device banners to
    // toggle, so the section stays out of the menu there.
    !ctx.sample && (ctx.notifications || globalThis.puter?.env !== 'app') && { separator: true },
    !ctx.sample && (ctx.notifications || globalThis.puter?.env !== 'app') && { header: 'New mail' },
    !ctx.sample && (ctx.notifications || globalThis.puter?.env !== 'app') && {
      label: 'Notify me on this device',
      icon: 'bell',
      checked: notifyWanted(),
      sub: ctx.canPush ? healthText(currentHealth()) : null,
      // On or off, not one of a set: the three themes above are the set.
      toggle: true,
      onSelect: () => setNotify(!notifyWanted()),
    },
    pushOn() && {
      label: 'Show sender and subject',
      icon: 'eye',
      checked: previewsOn(),
      toggle: true,
      onSelect: () => setPreviews(!previewsOn()),
    },
  ], { beforeOpen: ctx.canPush ? () => refreshPushStatus() : null });

  // The account, at the end of the bar: puter.js's <puter-user-menu> where the
  // SDK has it (usermenu.js), with the Apps launcher beside the picture, and
  // otherwise the app's own button. The element's Sign out is the app's.
  // Under the desktop host (managed preferences) the switcher lives in the
  // brand at the start of the bar instead, showing the current account's icon
  // and name.
  const accounts = Array.isArray(ctx.accounts) ? ctx.accounts : [];
  const profileAccount = ctx.account?.email || ctx.account?.username
    ? {
        email: ctx.account.email || ctx.account.username,
        username: ctx.account.username || ctx.account.email,
        name: ctx.account.name || '',
        icon: ctx.account.icon,
      }
    : null;
  const activeAccount = accounts.find((a) => a.active)
    ?? accounts.find((a) => profileAccount && a.email === profileAccount.email)
    ?? profileAccount;
  const accountLabel = (a) => (a?.name && a.name !== a.email ? a.name : (a?.email || a?.name || ''));
  const accountIdentity = (a) => {
    const email = a?.email || a?.username || '';
    const name = a?.name && a.name !== email ? a.name : '';
    return name && email ? `${name} <${email}>` : (email || name || '');
  };
  const accountBadge = (meta, size = 12, cls = 'account-badge account-badge-sm') =>
    `<span class="${cls}" style="--account-color:${meta.color}" aria-hidden="true">${icon(meta.icon, size, 2)}</span>`;

  const accountMenu = userMenu({
    onSignOut: ctx.onSignOut, onSessionChanged: ctx.onSessionChanged,
  });
  const accountButton = () => {
    const username = ctx.account?.username ?? '';
    const accountAvatar = el('span.avatar.avatar-sm', {
      'aria-hidden': 'true', style: { '--hue': hueFor(scope) },
    }, initialFor(username));
    const accountBtn = el('button.icon-btn.avatar-btn', {
      type: 'button', 'aria-label': 'Account', title: 'Account',
    }, accountAvatar);
    // Loading the picture must not delay the mailbox. Keep the initial until
    // the image decodes successfully, including when the SDK returns no picture.
    if (ctx.getProfilePicture) {
      Promise.resolve().then(() => ctx.getProfilePicture()).then((picture) => {
        if (!picture) return;
        const image = el('img.account-picture', {
          alt: '',
          onload: () => accountAvatar.replaceChildren(image),
        });
        image.src = picture;
      }).catch(() => {});
    }
    const manyAccounts = accounts.length > 1;
    attachMenu(accountBtn, () => [
      { header: raw(username || t('No mailbox account was set up.')) },
      manyAccounts && { separator: true },
      manyAccounts && { header: t('Accounts') },
      ...(manyAccounts ? accounts.map((a) => ({
        label: raw(a.email),
        sub: a.name && a.name !== a.email ? raw(a.name) : null,
        icon: accountIcon(a.icon).icon,
        checked: Boolean(a.active),
        onSelect: () => {
          if (!a.active) ctx.onSwitchAccount?.(a.email);
        },
      })) : []),
      ctx.onSignOut && { separator: true },
      ctx.onSignOut && { label: 'Sign out', icon: 'logout', danger: true, onSelect: ctx.onSignOut },
    ]);
    return el('div.menu-anchor', {}, accountBtn);
  };

  // The unread count hung off the account name in the brand. It counts the
  // inbox alone, exactly like the window title and the tray badge, and is
  // written by updateNavCounts() so all three agree at every moment.
  let brandCount = null;

  // Both brand layouts hang the same count off the name: the account brand for
  // a signed-in mailbox, and the plain "Mail" brand the preview uses.
  const brandCountEl = () => {
    brandCount = el('span.brand-count', { 'aria-hidden': 'true' });
    brandCount.hidden = true;
    return brandCount;
  };

  const brandAccount = () => {
    const identity = accountIdentity(activeAccount);
    const label = activeAccount ? (accountLabel(activeAccount) || identity) : 'Mail';
    const meta = accountIcon(activeAccount?.icon);
    const button = el('button.brand.brand-account', {
      type: 'button',
      'aria-label': activeAccount ? tf('Account: {x}', identity || label) : t('Account'),
    },
      el('span.account-badge', {
        'aria-hidden': 'true',
        style: { '--account-color': meta.color },
        html: icon(meta.icon, 17, 2),
      }),
      el('span.brand-name', {}, activeAccount ? raw(label) : 'Mail'),
      brandCountEl(),
    );
    if (identity) button.title = identity;
    attachMenu(button, () => {
      const manyAccounts = accounts.length > 1;
      return [
        { header: raw(identity || t('No mailbox account was set up.')) },
        manyAccounts && { separator: true },
        manyAccounts && { header: t('Accounts') },
        ...(manyAccounts ? accounts.map((a) => ({
          label: raw(a.email),
          sub: a.name && a.name !== a.email ? raw(a.name) : null,
          iconHtml: accountBadge(accountIcon(a.icon)),
          checked: Boolean(a.active),
          onSelect: () => {
            if (!a.active) ctx.onSwitchAccount?.(a.email);
          },
        })) : []),
        ctx.onSignOut && { separator: true },
        ctx.onSignOut && { label: 'Sign out', icon: 'logout', danger: true, onSelect: ctx.onSignOut },
      ];
    }, { align: 'start' });
    return el('div.menu-anchor', {}, button);
  };

  const reminderTrack = el('div.priority-reminder-track');
  const priorityReminder = el('div.priority-reminder', {
    hidden: true,
    role: 'region',
    'aria-label': 'Priority reminders',
    onclick: (event) => {
      if (event.target?.closest?.('button')) return;
      const first = reminderMessages[0];
      if (first) openReminder(first).catch(() => {});
    },
  },
    el('span.priority-reminder-label', {},
      el('span.priority-reminder-icon', { html: icon('alert', 16), 'aria-hidden': 'true' }),
      el('span', {}, 'Priority reminders'),
    ),
    el('div.priority-reminder-viewport', {}, reminderTrack),
  );

  const brand = managed
    ? brandAccount()
    : el('div.brand', {},
        el('img.brand-icon', { src: './app-icon.png', width: 24, height: 24, alt: '' }),
        el('h1.brand-name', {}, 'Mail'),
        brandCountEl(),
      );

  const topbar = el('header.topbar', {},
    menuBtn,
    brand,
    el('div.search', { role: 'search' },
      el('span.search-icon', { html: icon('search', 18) }),
      searchInput,
    ),
    priorityReminder,
    el('div.topbar-actions', {},
      themeBtn && el('div.menu-anchor', {}, themeBtn),
      !managed && (accountMenu ?? accountButton()),
    ),
  );

  // -- sidebar ----------------------------------------------------------------

  // With sending available the tonal pill is Compose, and
  // refreshing lives in the list toolbar; without it the pill stays a refresh
  // button. The BkCad desktop host puts both on its ribbon, so there the pill
  // is left out rather than repeating them under the search bar.
  // A listing that another part of the app has just changed is reloaded if it
  // is on screen, and otherwise left for the next visit to the folder.
  const invalidate = (box) => {
    outdate(box);
    if (isStarredSource(box)) listed.delete('starred');
    updateNavCounts();
    if (isReminderScopeBox(box)) scheduleReminders();
    if (viewShowsBox(box)) return loadFolder();
  };

  const compose = (prefill, extra = {}) => ctx.onCompose(prefill, {
    ...extra,
    onFiled: async (path) => {
      own(path);
      await invalidate('sent');
    },
    onDraftsChanged: draftsBox ? () => invalidate('drafts') : undefined,
    // The address book To and Cc complete against. It is the header index
    // asked a second question -- every sender the list has read, and every
    // recipient of everything sent -- so it costs no read of its own and is
    // as complete as the browsing that has happened so far.
    contacts: () => searchIndex.addresses(),
    // Read when the dialog opens rather than once at launch, so a signature
    // saved a moment ago is on the next message.
    signature: signatureFromSettings(settings),
    undoSend: undoSendSeconds(),
    onReplied: (name) => {
      if (!name) return;
      repliedState.markReplied(name);
      for (const unit of shownUnits()) if (unit.row) updateRow(unit);
      currentCard?.syncReplied?.();
      refreshReminders();
    },
  });

  // On a phone the pill is in the drawer, and choosing it is done with the
  // drawer: left open, it was still there behind the dialog, and still there
  // covering the list when the dialog closed.
  const composeBtn = ctx.onCompose && !managed && el('button.side-compose', {
    type: 'button', title: 'Compose a new message',
    onclick: () => {
      if (mobile()) setNavOpen(false);
      compose();
    },
  },
    el('span.nav-icon', { html: icon('pencil', 18) }),
    el('span.nav-label', {}, 'Compose'),
  );

  const refreshBtn = el('button.side-refresh', { type: 'button', title: 'Refresh inbox' },
    el('span.nav-icon', { html: icon('refresh', 18) }),
    el('span.nav-label', {}, 'Refresh'),
  );

  /**
   * Rows can be dragged onto a folder in the sidebar, which is the other way
   * every desktop mail client has always moved mail. What is dragged is what
   * a row action would act on -- the ticked rows if there are any, else the
   * row under the pointer -- and the drop is the same move the buttons make,
   * with the same Undo. Except for Drafts, mail can be dropped on Inbox,
   * Trash or any custom folder, but never on the folder it is already in.
   * Starred is a view, not a destination, and Sent and Snoozed are not drop
   * targets either. A draft is not a file and cannot be dragged anywhere.
   */
  let dragging = null; // the messages in flight, or null
  const isDropBox = (box) => box === 'inbox' || box === 'trash' || CUSTOM_IDS.has(box);
  const canDropOn = (id) => {
    if (!dragging?.length) return false;
    const target = VIEWS.find((v) => v.id === id);
    if (!target || !isDropBox(target.box)) return false;
    if (view().box === target.box) return false;
    return dragging.some((unit) => unit.messages.some((message) => message.box !== target.box));
  };

  const dropOn = async (id) => {
    const list = dragging;
    dragging = null;
    if (!list?.length) return;
    // The drop is the end of the drag, and the rows are unfaded here rather
    // than in `dragend`, which fires after this with `dragging` already
    // cleared and so had nothing to unfade. A row keeps its node across the
    // move -- one that fails stays on screen, and one that went comes back
    // through Undo -- so left faded it stayed faded for good.
    for (const unit of list) unit.row?.classList.remove('is-dragging');
    const target = VIEWS.find((v) => v.id === id);
    const to = target?.box;
    if (!to) return;
    const at = Math.max(0, visibleRows().indexOf(list[0].row));
    const from = view().box;
    // Leaving Trash is a restore, whatever it is dropped on: recording Trash
    // as where a message came from would send the next Restore straight back
    // into it. Leaving Snoozed for Inbox or a custom folder returns the mail.
    const { moved, failed } = await move(list, to, {
      restoring: from === 'trash',
      unsnoozing: from === 'snoozed' && to !== 'trash',
      onProgress: progressLine('Moving', countOf(list)),
    });
    renderAfterChange();
    restoreFocus(at);
    const label = target ? viewLabel(target) : to;
    if (!moved.length) {
      if (!failed) return;
      toast(tf('Could not move {x}.', describe(failed)), { iconName: 'alert' });
      return;
    }
    const base = tf('Moved {x} to {x}.', describe(moved.length), label);
    toast(
      failed ? base + ' ' + tf('{x} could not be moved.', describe(failed)) : base,
      { iconName: failed ? 'alert' : 'folder', action: { label: 'Undo', onSelect: () => undo(moved) } },
    );
  };

  const navItem = (id, iconName, label, { custom = false, depth = 0 } = {}) => {
    const count = el('span.nav-count');
    const item = el(custom ? 'button.nav-item.is-custom' : 'button.nav-item', {
      type: 'button', 'aria-current': 'false',
      ...(custom ? { style: { '--depth': String(depth) } } : {}),
      onclick: () => setFolder(id),
      ondragenter: (e) => {
        if (!canDropOn(id)) return;
        e.preventDefault();
        item.classList.add('is-drop-target');
      },
      ondragover: (e) => {
        if (!canDropOn(id)) return;
        e.preventDefault();
        if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
        item.classList.add('is-drop-target');
      },
      ondragleave: () => item.classList.remove('is-drop-target'),
      ondrop: (e) => {
        item.classList.remove('is-drop-target');
        if (!canDropOn(id)) return;
        e.preventDefault();
        dropOn(id);
      },
    },
      el('span.nav-icon', { html: icon(iconName, 18) }),
      el('span.nav-label', {}, custom ? raw(label) : label),
      count,
    );
    return { id, item, count };
  };

  const builtInNavs = BUILTIN_VIEWS.map((v) => navItem(v.id, v.icon, v.label));
  let customNavs = CUSTOM_FOLDERS.map((f) =>
    navItem(f.box, f.icon, f.label, { custom: true, depth: f.depth }));
  let navs = [...builtInNavs, ...customNavs];
  // A hairline separates the built-in boxes from the user's own server folders.
  let navSep = customNavs.length ? el('div.nav-sep', { 'aria-hidden': 'true' }) : null;

  const sidebar = el('nav.sidebar', { 'aria-label': 'Folders' },
    ctx.onCompose ? composeBtn : refreshBtn,
    builtInNavs.map((n) => n.item),
    navSep,
    customNavs.map((n) => n.item),
  );
  const navScrim = el('div.nav-scrim', { onclick: () => setNavOpen(false) });

  /**
   * What the hamburger controls depends on the width: the drawer on a
   * phone, the rail on a desktop. Its expanded state is read from whichever
   * of the two it stands for now, so resizing across the breakpoint does not
   * leave it announcing a rail that is a hidden drawer, or the reverse.
   */
  const syncMenuBtn = () => {
    const expanded = mobile()
      ? frame.classList.contains('nav-open')
      : !frame.classList.contains('nav-collapsed');
    menuBtn.setAttribute('aria-expanded', String(expanded));
  };

  const setNavOpen = (open) => {
    // Only pull focus back to the trigger when the drawer actually had it.
    // setFolder() closes the drawer on every folder switch, including the
    // setFolder('inbox') that runs at startup, and an unconditional focus()
    // there put a focus ring on the hamburger before the user touched
    // anything.
    const wasOpen = frame.classList.contains('nav-open');
    if (wasOpen === open) return;
    frame.classList.toggle('nav-open', open);
    syncMenuBtn();
    // Behind the scrim nothing is clickable, so nothing there should be
    // tabbable either -- the same reason openModal() inerts the app root.
    // Must happen before the focus calls below: focus() on a descendant of
    // an inert element does nothing.
    for (const region of [topbar, content]) region.toggleAttribute('inert', open);
    // The Compose/Refresh pill is the first control in the drawer; focusing
    // the first folder skipped past it.
    if (open) sidebar.querySelector('button')?.focus();
    else menuBtn.focus();
  };

  // Listeners on the document, the window and media queries outlive the
  // shell: signing out renders the gate over the same root. Each one stood
  // down when the shell had gone, but went on holding all of it -- every
  // listing, the header index, the last search -- about 11 MB per sign-out.
  // This signal removes them when the shell leaves the page.
  const shellListeners = new AbortController();
  const listening = { signal: shellListeners.signal };

  // Growing past the breakpoint turns the drawer back into a static rail, so
  // an open drawer has to be folded away or the page would stay inert with
  // no scrim left to dismiss it.
  matchMedia('(max-width: 800px)').addEventListener('change', (e) => {
    if (!frame.isConnected) return;
    if (!e.matches) setNavOpen(false);
    syncMenuBtn();
  }, listening);

  menuBtn.addEventListener('click', () => {
    if (mobile()) {
      setNavOpen(!frame.classList.contains('nav-open'));
      return;
    }
    const collapsed = frame.classList.toggle('nav-collapsed');
    syncMenuBtn();
    try {
      storage.setItem(NAV_LS_KEY, collapsed ? 'collapsed' : 'open');
    } catch {}
  });

  const setFolder = (id, { relatedNav = false } = {}) => {
    if (!relatedNav) relatedNavId++;
    const previous = mailbox();
    if (VIEWS.find(view => view.id === id)?.box !== previous.box && previous.cancelLoad?.()) {
      // A cancelled older page may have appended some messages whose heads
      // are not read yet. Reopen cleanly instead of treating them as ready.
      listed.delete(previous.box);
    }
    folderLoadRevision++;
    searchController?.abort();
    indexQueue.length = 0;
    indexNext = 0;
    folder = id;
    folderOffset = 0;
    // A new folder's results start at their first page, whichever way the
    // search over it is started.
    resultOffset = 0;
    clearNewMail(id);
    if (id === 'inbox' && !ctx.sample && !document.hidden) dismissNewMail().catch(() => {});
    clearSelection();
    renderActionBar();
    for (const n of navs) n.item.setAttribute('aria-current', String(n.id === id));
    if (frame.classList.contains('reading')) closeReader({ focusRow: false });
    if (mobile()) setNavOpen(false);
    publishHostState();
    if (!listed.has(view().box)) {
      showListLoading();
      return loadFolder();
    }
    // A query belongs to the folder it was typed in: switching folder
    // searches the new one rather than showing the old folder's results.
    if (searching()) {
      runSearch(searchInput.value);
      return;
    }
    renderList();
  };

  // Complete per-folder message ids behind the sidebar unread badges. In the
  // desktop host the index answers for every folder at once, including ones
  // never paged in; locally loaded, moved or removed messages fill the same
  // map when there is no host.
  const folderIds = new Map();
  let folderIdsRevision = 0;
  let hostFolderIdsTimer = null;
  let hostFolderIdsRunning = false;
  let hostFolderIdsAgain = false;
  let hostUnreadCount = null;

  const folderIdsFor = (box) => {
    let set = folderIds.get(box);
    if (!set) {
      set = new Set();
      folderIds.set(box, set);
    }
    return set;
  };

  const rememberFolderIds = (box, ids) => {
    if (!box || OUTGOING.has(box)) return false;
    const set = folderIdsFor(box);
    let changed = false;
    for (const raw of ids ?? []) {
      const id = flagId(typeof raw === 'string' ? raw : raw?.name ?? '');
      if (id && !set.has(id)) {
        set.add(id);
        changed = true;
      }
    }
    return changed;
  };

  const rememberFolderMessages = (box, messages) =>
    rememberFolderIds(box, (messages ?? []).map((message) => message?.name));

  const forgetFolderIds = (box, ids) => {
    if (!box || OUTGOING.has(box)) return false;
    const set = folderIds.get(box);
    if (!set) return false;
    let changed = false;
    for (const raw of ids ?? []) {
      const id = flagId(typeof raw === 'string' ? raw : raw?.name ?? '');
      if (id && set.delete(id)) changed = true;
    }
    return changed;
  };

  const forgetFolderMessages = (box, messages) =>
    forgetFolderIds(box, (messages ?? []).map((message) => message?.name));

  const replaceFolderIds = (box, ids) => {
    if (!box || OUTGOING.has(box)) return;
    const set = new Set();
    for (const raw of ids ?? []) {
      const id = flagId(typeof raw === 'string' ? raw : raw?.name ?? '');
      if (id) set.add(id);
    }
    folderIds.set(box, set);
  };

  const syncLoadedFolderIds = (box, messages, complete = false) => {
    if (!box || OUTGOING.has(box)) return;
    if (box === 'starred') {
      const byBox = new Map();
      for (const message of messages ?? []) {
        const source = message?.box;
        if (!isStarredSource(source)) continue;
        if (!byBox.has(source)) byBox.set(source, []);
        byBox.get(source).push(message?.name);
      }
      for (const source of ['inbox', ...CUSTOM_FOLDERS.map((f) => f.box)]) {
        const ids = byBox.get(source) ?? [];
        if (complete && (ctx.sample || !hostAvailable())) replaceFolderIds(source, ids);
        else rememberFolderIds(source, ids);
      }
      return;
    }
    if (complete && (ctx.sample || !hostAvailable())) {
      replaceFolderIds(box, (messages ?? []).map((message) => message?.name));
    } else {
      rememberFolderMessages(box, messages);
    }
  };

  const applyHostFolderIds = (map) => {
    if (!map || typeof map !== 'object' || Array.isArray(map)) return;
    for (const [box, ids] of Object.entries(map)) {
      if (!box || OUTGOING.has(box) || !Array.isArray(ids)) continue;
      const set = new Set();
      for (const raw of ids) {
        const id = flagId(typeof raw === 'string' ? raw : raw?.id ?? '');
        if (id) set.add(id);
      }
      folderIds.set(box, set);
    }
    updateNavCounts();
  };

  const syncFolderIdsFromHost = () => {
    if (ctx.sample || !hostAvailable()) return;
    const run = async () => {
      if (hostFolderIdsRunning) {
        hostFolderIdsAgain = true;
        return;
      }
      hostFolderIdsRunning = true;
      try {
        do {
          hostFolderIdsAgain = false;
          if (!frame.isConnected) return;
          const revision = folderIdsRevision;
          const map = await hostRequest('mail.folderIds').catch(() => null);
          if (!frame.isConnected) return;
          if (!map) continue;
          if (revision !== folderIdsRevision) {
            hostFolderIdsAgain = true;
            continue;
          }
          applyHostFolderIds(map);
        } while (hostFolderIdsAgain);
      } finally {
        hostFolderIdsRunning = false;
      }
    };
    run();
  };

  const HOST_FOLDER_IDS_SETTLE_MS = 250;
  const scheduleFolderIdsSync = (delay = HOST_FOLDER_IDS_SETTLE_MS) => {
    if (ctx.sample || !hostAvailable()) return;
    clearTimeout(hostFolderIdsTimer);
    hostFolderIdsTimer = setTimeout(() => {
      hostFolderIdsTimer = null;
      syncFolderIdsFromHost();
    }, delay);
  };

  const folderIdsChanged = () => {
    folderIdsRevision++;
    scheduleFolderIdsSync();
  };

  const countUnreadIds = (ids) => {
    let count = 0;
    for (const id of ids) if (!readState.isRead(id)) count++;
    return count;
  };

  // The account name, the window title and the tray badge all answer "how much
  // of my mail have I not read yet", so they add up every folder that holds
  // mail waiting: the inbox, Snoozed and every custom server folder, each
  // message once. Sent and Drafts are the user's own mail, and Trash is mail
  // the user already threw away, so neither adds to the total.
  const accountBoxes = () => ['inbox', 'snoozed', ...CUSTOM_FOLDERS.map((f) => f.box)];
  const countUnreadEverywhere = () => {
    const seen = new Set();
    for (const sourceId of accountBoxes()) {
      const ids = folderIds.get(sourceId);
      if (ids) {
        for (const id of ids) if (!readState.isRead(id)) seen.add(id);
        continue;
      }
      for (const message of boxes[sourceId]?.messages ?? []) {
        if (message.box !== sourceId) continue;
        const id = flagId(message.name);
        if (!readState.isRead(id)) seen.add(id);
      }
    }
    return seen.size;
  };

  const updateNavCounts = () => {
    for (const nav of navs) {
      const v = VIEWS.find((item) => item.id === nav.id);
      let count = 0;
      if (nav.id === 'drafts') {
        count = draftStore.count || 0;
      } else if (nav.id === 'starred') {
        // Starred gathers the inbox and every custom server folder, so its
        // badge counts unread starred mail across all of them, once each.
        const seen = new Set();
        for (const sourceId of ['inbox', ...CUSTOM_FOLDERS.map((f) => f.box)]) {
          const ids = folderIds.get(sourceId);
          if (ids) {
            for (const id of ids) {
              if (!readState.isRead(id) && starState.isStarred(id)) seen.add(id);
            }
            continue;
          }
          for (const message of boxes[sourceId]?.messages ?? []) {
            if (message.box !== sourceId) continue;
            const id = flagId(message.name);
            if (!readState.isRead(id) && starState.isStarred(message.name)) seen.add(id);
          }
        }
        count = seen.size;
      } else if (!v || OUTGOING.has(v.box)) {
        count = 0;
      } else {
        count = countUnreadIds(folderIds.get(v.box) ?? []);
      }
      nav.count.textContent = count > 0 ? String(count) : '';
    }
    // The tab, the account name and the tray badge all report the same
    // whole-mailbox total, so a user working in another window and a user
    // glancing at the sidebar are never told two different numbers.
    const accountUnread = countUnreadEverywhere();
    document.title = accountUnread ? tf('{x} ({x})', t(BASE_TITLE), accountUnread) : t(BASE_TITLE);
    if (brandCount) {
      brandCount.textContent = accountUnread
        ? (accountUnread > 99 ? '99+' : String(accountUnread))
        : '';
      brandCount.hidden = !accountUnread;
    }
    if (!ctx.sample && hostAvailable() && accountUnread !== hostUnreadCount) {
      hostUnreadCount = accountUnread;
      hostNotify('mail.unread', { count: accountUnread });
    }
  };

  // The desktop host refreshes the server's folder list in the background and
  // announces changes as a `mail-folders` notice. Built-in boxes stay put;
  // custom folders are added, renamed, re-indented or removed in place.
  const applyCustomFolders = (entries) => {
    const next = normalizeCustomFolders(entries);
    const same = next.length === CUSTOM_FOLDERS.length && next.every((f, i) =>
      f.box === CUSTOM_FOLDERS[i].box && f.label === CUSTOM_FOLDERS[i].label
      && f.path === CUSTOM_FOLDERS[i].path && f.depth === CUSTOM_FOLDERS[i].depth);
    if (same) return;
    const nextIds = new Set(next.map((f) => f.box));
    const removed = CUSTOM_FOLDERS.filter((f) => !nextIds.has(f.box));
    CUSTOM_FOLDERS = next;
    CUSTOM_IDS = nextIds;
    reminderBoxLoaded.clear();
    VIEWS = [...BUILTIN_VIEWS, ...next.map(customView)];
    for (const f of removed) {
      boxes[f.box]?.cancelLoad?.();
      listed.delete(f.box);
      delete boxes[f.box];
      if (folderIds.delete(f.box)) folderIdsRevision++;
      clearNewMail(f.box);
    }
    for (const f of next)
      if (!Object.prototype.hasOwnProperty.call(boxes, f.box)) boxes[f.box] = customMailbox(f);
    for (const n of customNavs) n.item.remove();
    if (navSep) navSep.remove();
    customNavs = next.map((f) => navItem(f.box, f.icon, f.label, { custom: true, depth: f.depth }));
    navSep = customNavs.length ? el('div.nav-sep', { 'aria-hidden': 'true' }) : null;
    navs = [...builtInNavs, ...customNavs];
    if (navSep) sidebar.append(navSep, ...customNavs.map((n) => n.item));
    for (const n of navs) n.item.setAttribute('aria-current', String(n.id === folder));
    // Starred gathers the custom folders, so its listing is out of date too.
    listed.delete('starred');
    updateNavCounts();
    if (!VIEWS.some((v) => v.id === folder)) {
      setFolder('inbox');
      scheduleReminders();
      return;
    }
    if (view().box === 'starred') {
      outdate('starred');
      if (searching()) runSearch(searchInput.value, { relist: true });
      else loadFolder().catch(() => {});
    }
    scheduleReminders();
  };

  // -- content card: list view -------------------------------------------------

  const meta = el('p.list-meta', { 'aria-live': 'polite' });
  // The scroller and the listbox are separate elements on purpose: a listbox
  // may only contain options, and the empty-state panel and the "Load older
  // messages" button both have to live inside the scroll area.
  const listEl = el('div.msglist');
  // Several rows can be ticked at once, and a screen reader is told so.
  const optionsEl = el('div.msglist-options', {
    role: 'listbox', 'aria-label': 'Messages', 'aria-multiselectable': 'true',
  });
  const listRefreshBtn = el('button.icon-btn', {
    type: 'button', html: icon('refresh', 18), 'aria-label': 'Refresh this folder', title: 'Refresh',
  });
  /**
   * Mark everything on screen as read, in one press. Ticking every row and
   * pressing Mark as read did a page of it; a folder of three hundred unread
   * newsletters wanted the rest as well, and the tab title went on counting
   * them until it got it. What "everything" is follows the list: the whole
   * folder ordinarily, the results in a search, the starred ones in Starred.
   * It is only offered while something listed is unread, and the toast that
   * says what it did carries the one way back.
   */
  const markAllBtn = el('button.icon-btn', {
    type: 'button', html: icon('checkCheck', 18), 'aria-label': 'Mark all as read',
    title: 'Mark all as read', hidden: true,
    onclick: () => markAllRead(),
  });

  const selectAll = el('input.select-all', {
    type: 'checkbox',
    // What it does, which is the rows under it rather than the folder behind
    // them: the folder is what the strip above the rows offers, and saying
    // "in this folder" here told anyone who could not see the difference that
    // this box had already done it.
    'aria-label': 'Select everything on this page',
    title: 'Select all',
    onchange: () => {
      const rows = visibleRows();
      for (const row of rows) {
        const unit = rowUnit.get(row);
        if (unit) setSelected(unit, selectAll.checked);
      }
      syncSelection();
    },
  });

  // Bulk actions: one click for a page of newsletters rather than sixty.
  const actionBar = el('div.list-actions', { role: 'group', 'aria-label': 'Actions for the selected messages', hidden: true });

  // Mail that arrived while the user was reading something, or was scrolled
  // down the list, is announced here rather than by moving what they are
  // looking at.
  // Says when new mail cannot reach this device, and the one way to fix it.
  const pushNotice = el('div.push-notice', { role: 'status', hidden: true });

  const newMailPill = el('button.new-mail', {
    type: 'button', hidden: true,
    onclick: () => showArrived(null, { folderId: newMailPill.dataset.target || 'inbox' }),
  });

  // The shell paints before the first readdir resolves, so the card needs
  // something to say while the mailbox is being listed. renderList() and the
  // error path both clear listEl, which retires this.
  listEl.append(loadingPlaceholder('list', 'Loading your messages'));

  const listView = el('div.list-view', {},
    el('div.list-toolbar', {},
      el('span.select-all-box', {}, selectAll),
      listRefreshBtn,
      markAllBtn,
      actionBar,
      newMailPill,
      meta,
    ),
    pushNotice,
    listEl,
  );

  // Rebuilt per folder: Trash offers restore, the inbox offers snooze and
  // delete, and Sent offers only delete.
  const renderActionBar = () => {
    clear(actionBar);
    append(actionBar, [
      ...actionsFor(folder).map((id) => el(`button.icon-btn${ACTIONS[id].danger ? '.danger' : ''}`, {
        type: 'button', html: icon(ACTIONS[id].icon, 18),
        'aria-label': ACTIONS[id].label, title: ACTIONS[id].label,
        onclick: () => runAction(id, selection()),
      })),
      !OUTGOING.has(view().box) && el('button.icon-btn', {
        type: 'button', html: icon('mailOpen', 18),
        'aria-label': 'Mark as read', title: 'Mark as read',
        onclick: () => setRead(selection(), true),
      }),
      !OUTGOING.has(view().box) && el('button.icon-btn', {
        type: 'button', html: icon('mail', 18),
        'aria-label': 'Mark as unread', title: 'Mark as unread',
        onclick: () => setRead(selection(), false),
      }),
      el('button.icon-btn', {
        type: 'button', html: icon('x', 18),
        'aria-label': 'Clear selection', title: 'Clear selection',
        onclick: () => clearSelection(),
      }),
    ]);
  };

  // -- content card: message view ----------------------------------------------

  const backBtn = el('button.icon-btn', {
    type: 'button', html: icon('back', 20), 'aria-label': 'Back to list', title: 'Back',
    onclick: () => closeReader(),
  });
  const sourceBtn = el('button.icon-btn.msg-tool-wide', {
    type: 'button', html: icon('source', 18), 'aria-label': 'View source',
    title: 'View source', 'aria-pressed': 'false', hidden: true,
  });
  /**
   * Print the open message. The page's print stylesheet already prints the
   * reader and nothing else, so the browser's own Print command has done this
   * since there was a reader; the button is how anyone finds out.
   */
  const printBtn = el('button.icon-btn.msg-tool-wide', {
    type: 'button', html: icon('print', 18), 'aria-label': 'Print',
    title: 'Print', hidden: true,
    onclick: async () => {
      const unit = opened;
      printBtn.disabled = true;
      try {
        await readerReady;
        if (opened !== unit || !frame.isConnected) return;
        if (currentCard && (!currentCard.open || !currentCard.data)) await currentCard.expand();
        if (opened === unit && currentCard?.data) window.print?.();
      } finally {
        printBtn.disabled = false;
      }
    },
  });
  const msgScroll = el('div.msg-scroll');
  const previewEmpty = el('div.preview-empty', {},
    el('span.preview-empty-icon', { html: icon('mail', 34, 1.4), 'aria-hidden': 'true' }),
    el('p.preview-empty-title', {}, t('Select a message to preview')),
    el('p.preview-empty-note', {}, t('Choose a message from the list to read it here.')));
  // Filled per message, since which actions apply depends on the folder.
  const msgActions = el('div.msg-actions-bar', { role: 'group', 'aria-label': 'Message actions' });
  // Reply, Reply all and Forward, built once the message has been read.
  const replyBar = el('div.msg-reply', { role: 'group', 'aria-label': 'Reply actions', hidden: true });
  const resetReplies = () => {
    replyActions = null;
    clear(replyBar);
    replyBar.hidden = true;
  };

  /**
   * The message before and after the open one, in the order the list shows
   * them, so a folder can be read through without going back to the list
   * between messages. Newer is to the left and older to the right, as the
   * list runs top to bottom.
   */
  const newerBtn = el('button.icon-btn', {
    type: 'button', html: icon('chevronLeft', 20), 'aria-label': 'Newer message',
    title: 'Newer', onclick: () => step(-1),
  });
  const olderBtn = el('button.icon-btn', {
    type: 'button', html: icon('chevronRight', 20), 'aria-label': 'Older message',
    title: 'Older', onclick: () => step(1),
  });
  // Where the open message is in the list: "3 of 42".
  const position = el('span.msg-position', { 'aria-live': 'polite' });
  const readerNav = el('div.msg-nav', {
    role: 'group', 'aria-label': 'Move through the list', hidden: true,
  }, position, newerBtn, olderBtn);

  /** The message `offset` rows from the open one, or null at the end. */
  const neighbour = (offset) => {
    if (searching()) {
      const at = opened ? results.indexOf(opened.latest) : -1;
      return at >= 0 && results[at + offset] ? resultUnit(results[at + offset]) : null;
    }
    if (!opened?.row) return null;
    const rows = visibleRows();
    const at = rows.indexOf(opened.row);
    if (at < 0) return null;
    const row = rows[at + offset];
    return row ? rowUnit.get(row) ?? null : null;
  };

  const syncReaderNav = () => {
    const rows = visibleRows();
    const at = searching() ? results.indexOf(opened?.latest) : opened?.row ? rows.indexOf(opened.row) : -1;
    readerNav.hidden = at < 0;
    if (at < 0) return;
    position.textContent = tf('{x} of {x}', at + 1, searching() ? results.length : rows.length);
    newerBtn.disabled = !neighbour(-1);
    olderBtn.disabled = !neighbour(1);
  };

  const step = (offset) => {
    const next = neighbour(offset);
    if (!next) return false;
    // Whatever the reader was doing with the keyboard, the next message
    // starts at its subject, the way one opened from the list does.
    openMessage(next);
    return true;
  };

  /**
   * On a narrow screen the toolbar cannot hold every control at a size a
   * finger can hit: buttons of 44px are wider than a phone, and the last of
   * them were cut off at the edge of the card. There, Print and View source
   * move behind one button at the end of the toolbar, whose menu presses the
   * same two; on a wide screen those stand as buttons and this one is not
   * shown. Shown and hidden with them, since both wait on the message being
   * read.
   */
  const toolsBtn = el('button.icon-btn.msg-tools', {
    type: 'button', html: icon('more', 20), 'aria-label': 'More actions', title: 'More', hidden: true,
  });
  attachMenu(toolsBtn, () => [
    { label: 'Print', icon: 'print', onSelect: () => printBtn.click() },
    {
      label: 'View source', icon: 'source', toggle: true, checked: showingSource,
      onSelect: () => sourceBtn.click(),
    },
  ]);
  const showReaderTools = (on) => {
    sourceBtn.hidden = !on;
    printBtn.hidden = !on;
    toolsBtn.hidden = !on;
  };

  const messageView = el('div.message-view', {},
    el('div.msg-toolbar', {},
      backBtn, replyBar, msgActions, el('span.spacer'), readerNav, printBtn, sourceBtn,
      el('span.menu-anchor.msg-tools-anchor', {}, toolsBtn)),
    previewEmpty,
    msgScroll,
  );

  const renderMsgActions = (unit) => {
    clear(msgActions);
    if (!OUTGOING.has(unit.latest.box)) {
      msgActions.append(el('button.icon-btn', {
        type: 'button', html: icon('mail', 18),
        'aria-label': 'Mark as unread', title: 'Mark as unread',
        onclick: () => setRead([unit], false),
      }));
    }
    append(msgActions, actionsFor(folder).map((id) =>
      el(`button.icon-btn${ACTIONS[id].danger ? '.danger' : ''}`, {
        type: 'button', html: icon(ACTIONS[id].icon, 18),
        'aria-label': ACTIONS[id].label, title: ACTIONS[id].label,
        onclick: () => runAction(id, [unit]),
      })));
  };

  const paneSplitter = el('div.pane-splitter', {
    role: 'separator',
    'aria-orientation': 'vertical',
    'aria-label': t('Resize message list'),
    title: t('Resize message list'),
    tabindex: '0',
  });
  const card = el('div.card', {}, listView, paneSplitter, messageView);
  const content = el('main.content', {}, card);

  const frame = el('div.app-frame', {},
    topbar,
    el('div.app-body', {},
      sidebar,
      navScrim,
      content,
    ),
  );
  clear(root).append(frame);

  // The stored rail state is applied whatever the width: the phone layout
  // draws the drawer the same either way, and a window that starts narrow
  // and is widened then shows the rail the way it was left.
  try {
    if (storage.getItem(NAV_LS_KEY) === 'collapsed') frame.classList.add('nav-collapsed');
  } catch {}
  applyDensity();
  // On mobile the sidebar starts as a closed drawer; on desktop it reflects
  // the stored rail state.
  syncMenuBtn();

  // -- list / preview splitter ---------------------------------------------------
  //
  // On wide windows the list and the preview share the content card, and the
  // separator between them can be dragged (or nudged with the arrow keys).
  // CSS clamps the chosen width to the current card so a width picked on a
  // wide window never squeezes the preview away when the window shrinks.

  const readListWidth = () => {
    try {
      const raw = Number.parseFloat(storage.getItem(LIST_WIDTH_LS_KEY) ?? '');
      return Number.isFinite(raw) && raw > 0 ? Math.round(raw) : null;
    } catch {
      return null;
    }
  };
  const storeListWidth = (width) => {
    try {
      storage.setItem(LIST_WIDTH_LS_KEY, String(Math.round(width)));
    } catch {}
  };
  const splitMetrics = () => {
    const cardWidth = card.getBoundingClientRect().width;
    const splitterWidth = paneSplitter.getBoundingClientRect().width || SPLITTER_WIDTH;
    const maxListWidth = Math.max(LIST_MIN_WIDTH, Math.round(cardWidth - splitterWidth - PREVIEW_MIN_WIDTH));
    const renderedWidth = listView.getBoundingClientRect().width;
    const customWidth = Number.parseFloat(card.style.getPropertyValue('--list-pane-width'));
    const currentWidth = Math.round(
      renderedWidth > 0 ? renderedWidth
        : Number.isFinite(customWidth) && customWidth > 0 ? customWidth
          : Math.min(390, maxListWidth),
    );
    return { cardWidth, maxListWidth, currentWidth };
  };
  const syncSplitterAria = (overrideNow = null) => {
    const { maxListWidth, currentWidth } = splitMetrics();
    const raw = overrideNow ?? currentWidth;
    const now = Math.min(Math.max(Math.round(raw), LIST_MIN_WIDTH), maxListWidth);
    paneSplitter.setAttribute('aria-valuemin', String(LIST_MIN_WIDTH));
    paneSplitter.setAttribute('aria-valuemax', String(maxListWidth));
    paneSplitter.setAttribute('aria-valuenow', String(now));
    return now;
  };
  const applyListWidth = (width, { persist = false } = {}) => {
    const { maxListWidth } = splitMetrics();
    const clamped = Math.min(Math.max(Math.round(width), LIST_MIN_WIDTH), maxListWidth);
    card.style.setProperty('--list-pane-width', `${clamped}px`);
    syncSplitterAria(clamped);
    if (persist) storeListWidth(clamped);
    return clamped;
  };

  const storedListWidth = readListWidth();
  if (storedListWidth != null) card.style.setProperty('--list-pane-width', `${storedListWidth}px`);
  syncSplitterAria();

  let listResize = null;
  const finishListResize = () => {
    if (!listResize) return;
    const { pointerId, lastWidth, moved } = listResize;
    listResize = null;
    frame.classList.remove('resizing-list');
    paneSplitter.classList.remove('is-dragging');
    try {
      if (pointerId != null && paneSplitter.hasPointerCapture?.(pointerId)) {
        paneSplitter.releasePointerCapture(pointerId);
      }
    } catch {}
    if (moved) storeListWidth(lastWidth);
    syncSplitterAria();
  };
  paneSplitter.addEventListener('pointerdown', (event) => {
    if (event.button !== 0) return;
    if (!(paneSplitter.getBoundingClientRect().width > 0)) return;
    const metrics = splitMetrics();
    if (!(metrics.cardWidth > 0)) return;
    listResize = {
      pointerId: event.pointerId,
      startX: event.clientX,
      startWidth: metrics.currentWidth,
      lastWidth: metrics.currentWidth,
      moved: false,
    };
    frame.classList.add('resizing-list');
    paneSplitter.classList.add('is-dragging');
    paneSplitter.focus({ preventScroll: true });
    try {
      paneSplitter.setPointerCapture?.(event.pointerId);
    } catch {}
    event.preventDefault();
  });
  document.addEventListener('pointermove', (event) => {
    if (!listResize) return;
    if (listResize.pointerId != null && event.pointerId !== listResize.pointerId) return;
    const dx = event.clientX - listResize.startX;
    if (dx !== 0) listResize.moved = true;
    listResize.lastWidth = applyListWidth(listResize.startWidth + dx);
    event.preventDefault();
  }, listening);
  const endListResize = (event) => {
    if (!listResize) return;
    if (listResize.pointerId != null && event?.pointerId != null && event.pointerId !== listResize.pointerId) return;
    finishListResize();
  };
  document.addEventListener('pointerup', endListResize, listening);
  document.addEventListener('pointercancel', endListResize, listening);
  window.addEventListener('blur', endListResize, listening);
  paneSplitter.addEventListener('keydown', (event) => {
    const step = event.shiftKey ? LIST_WIDTH_STEP_LARGE : LIST_WIDTH_STEP;
    const { currentWidth, maxListWidth } = splitMetrics();
    let next;
    if (event.key === 'ArrowLeft') next = currentWidth - step;
    else if (event.key === 'ArrowRight') next = currentWidth + step;
    else if (event.key === 'Home') next = LIST_MIN_WIDTH;
    else if (event.key === 'End') next = maxListWidth;
    else return;
    event.preventDefault();
    event.stopPropagation();
    applyListWidth(next, { persist: true });
  });
  if (typeof ResizeObserver !== 'undefined') {
    const splitObserver = new ResizeObserver(() => syncSplitterAria());
    splitObserver.observe(card);
    shellListeners.signal.addEventListener('abort', () => splitObserver.disconnect(), { once: true });
  } else {
    window.addEventListener('resize', () => syncSplitterAria(), listening);
  }

  // -- header enrichment ---------------------------------------------------------

  // Sender and preview come from reading just the head of each file; rows
  // are enriched as they become visible, a few at a time.
  const enrichQueue = [];
  let enrichRunning = 0;
  const rowUnit = new WeakMap();

  /** Repaint every row that shows this message. */
  const repaint = (message) => {
    for (const unit of message.units ?? []) if (unit.row) updateRow(unit);
  };

  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      observer.unobserve(entry.target);
      const unit = rowUnit.get(entry.target);
      if (!unit) continue;
      for (const message of unit.messages) {
        if (message.from !== undefined || message.queued) continue;
        // The search index holds exactly what a row shows, so a message that
        // has been read once never needs reading again.
        if (hydrate(message)) updateRow(unit);
        else {
          message.queued = true;
          enrichQueue.push(message);
        }
      }
    }
    pumpEnrich();
  }, { root: listEl, rootMargin: '400px' });

  const pumpEnrich = () => {
    while (enrichRunning < ENRICH_CONCURRENCY && enrichQueue.length) {
      const message = enrichQueue.shift();
      if (![...(message.units ?? [])].some(unit => unit.row?.isConnected && !unit.row.hidden)) {
        message.queued = false;
        continue;
      }
      enrichRunning++;
      enrichMessage(messageReads, message)
        .then((patch) => {
          Object.assign(message, patch);
          remember(message);
          repaint(message);
          scheduleReminders(120);
        })
        .finally(() => {
          enrichRunning--;
          pumpEnrich();
        });
    }
  };

  // -- rows ------------------------------------------------------------------------

  const rowPending = (unit) => Boolean(unit.latest.path && unit.latest.from === undefined);

  const rowLabel = (unit) => {
    const bits = [];
    if (unitUnread(unit)) bits.push(t('Unread'));
    if (unitStarred(unit)) bits.push(t('Starred'));
    if (unitReplied(unit)) bits.push(t('Replied'));
    bits.push(rowPending(unit) ? t('Loading message details') : OUTGOING.has(unit.latest.box)
      ? tf('To {x}', personLabel(unit))
      : tf('From {x}', personLabel(unit)));
    bits.push(unitSubject(unit) || t('no subject'));
    if (!rowPending(unit)) bits.push(formatWhen(unit.latest));
    if (unit.latest.box === 'snoozed' && snooze.get(unit.latest.name)) {
      bits.push(tf('Snoozed until {x}', snoozeTime(snooze.get(unit.latest.name).until)));
    }
    return bits.join(', ');
  };

  /**
   * `what` names the thing being starred, because the star appears on the row
   * and again in the reader. A stack of controls all called "Star" is no
   * answer to which message a screen reader is about to star -- and the row's
   * other controls already name their message this way.
   */
  const syncStarBtn = (btn, starred, what = '') => {
    const verb = starred ? 'Unstar' : 'Star';
    btn.setAttribute('aria-pressed', String(starred));
    btn.setAttribute('aria-label', what ? tf(starred ? 'Unstar {x}' : 'Star {x}', what) : t(verb));
    btn.title = t(starred ? 'Starred' : 'Not starred');
  };

  const updateRow = (unit) => {
    const row = unit.row;
    if (!row) return;
    // Refresh creates new message objects even when their rows survive. Fill
    // known headers before painting so sender, preview and date never revert
    // to placeholders while an already-observed row waits for a new read.
    for (const message of unit.messages) {
      if (message.from === undefined) hydrate(message);
    }
    const message = unit.latest;
    const pending = rowPending(unit);
    row.classList.toggle('row-pending', pending);
    row.setAttribute('aria-busy', String(pending));
    const subject = unitSubject(unit);
    row.querySelector('.row-sender').textContent = pending ? '' : personLabel(unit);
    row.querySelector('.row-when').textContent = pending ? '' : formatWhen(message);
    row.querySelector('.row-subject').textContent = subject || t('(no subject)');
    const wake = message.box === 'snoozed' && snooze.get(message.name);
    row.querySelector('.row-snippet').textContent = wake
      ? tf('Until {x} · {x}', snoozeTime(wake.until), message.snippet ?? '') : message.snippet ?? '';
    row.querySelector('.row-clip').hidden = !unitClipped(unit);
    row.querySelector('.row-replied').hidden = !unitReplied(unit);
    // Until the header read lands there is no sender to draw an avatar from,
    // and falling through to initialFor('')/hueFor('') painted a red "?" disc
    // -- alarm colours on what is really a skeleton. Draw a neutral disc.
    const avatar = row.querySelector('.row-avatar');
    const person = personFor(message);
    const label = person?.name || person?.email || '';
    avatar.classList.toggle('avatar-pending', !label);
    avatar.textContent = label ? initialFor(label) : '';
    if (label) {
      avatar.style.setProperty('--hue', hueFor(person.email || person.name || ''));
    }
    const unread = unitUnread(unit);
    row.classList.toggle('unread', unread);
    const readBtn = row.querySelector('.read-toggle');
    if (readBtn) {
      readBtn.innerHTML = icon(unread ? 'mailOpen' : 'mail', 16);
      readBtn.title = unread ? t('Mark as read') : t('Mark as unread');
      readBtn.setAttribute('aria-label',
        tf('{x}: {x}', t(unread ? 'Mark as read' : 'Mark as unread'), subject || t('this message')));
    }
    row.classList.toggle('is-selected', selected.has(unit));
    row.classList.toggle('is-open', unit === opened);
    row.setAttribute('aria-selected', String(selected.has(unit) || unit === opened));
    row.querySelector('.row-check').checked = selected.has(unit);
    row.querySelector('.row-check').setAttribute('aria-label', tf('Select {x}', subject || t('this message')));
    syncStarBtn(row.querySelector('.star-btn'), unitStarred(unit), subject || t('this message'));
    row.setAttribute('aria-label', rowLabel(unit));
    // A failed/evicted header has no cache entry. Reused rows must be observed
    // again too, so visible messages can retry through the bounded read queue.
    if (message.path && message.from === undefined) observer.observe(row);
  };

  const toggleStar = (unit) => {
    starState.set(unit.latest.name, !unitStarred(unit));
    updateRow(unit);
    updateNavCounts();
    if (opened === unit) syncCardStars();
    if (folder === 'starred' || searching()) {
      // Unstarring in Starred hides the row under the star that did it, and
      // the keyboard with it.
      const at = Math.max(0, visibleRows().indexOf(unit.row));
      refreshList();
      restoreFocus(at);
    }
  };

  const buildRow = (unit) => {
    const box = unit.latest.box;
    let row;
    /**
     * What this row stands for *now*. A row is kept across a regrouping -- a
     * re-listing or a page of older mail -- so it reads the unit the row is
     * bound to now rather than the one it was built for.
     */
    const current = () => rowUnit.get(row) ?? unit;
    const what = () => unitSubject(current()) || t('this message');
    // The star and the tick sit inside the option row; they stay out of the
    // Tab order so 60 rows do not add 120 tab stops.
    const starBtn = el('button.star-btn', {
      type: 'button', tabindex: -1, html: icon('star', 18),
      onclick: (e) => { e.stopPropagation(); toggleStar(current()); },
    });
    const check = el('input.row-check', {
      type: 'checkbox', tabindex: -1,
      'aria-label': tf('Select {x}', what()),
      onclick: (e) => e.stopPropagation(),
      onchange: () => {
        setSelected(current(), check.checked);
        syncSelection();
      },
    });
    // Row actions replace the timestamp on hover and focus.
    const readBtn = !OUTGOING.has(box) && el('button.row-action.read-toggle', {
      type: 'button', tabindex: -1,
      onclick: (e) => {
        e.stopPropagation();
        const now = current();
        setRead(targets(now), unitUnread(now));
      },
    });
    const actions = el('span.row-actions', {},
      readBtn,
      actionsFor(folder).map((id) => el(`button.row-action${ACTIONS[id].danger ? '.danger' : ''}`, {
        type: 'button', tabindex: -1, html: icon(ACTIONS[id].icon, 16),
        'aria-label': tf('{x}: {x}', t(ACTIONS[id].label), what()),
        title: t(ACTIONS[id].label),
        onclick: (e) => {
          e.stopPropagation();
          runAction(id, targets(current()));
        },
      })),
    );
    row = el('div.row', {
      role: 'option', tabindex: -1, 'aria-selected': 'false',
      // A draft is not a file, so there is nowhere for it to go.
      draggable: box !== 'drafts',
      ondragstart: (e) => {
        if (box === 'drafts') return;
        dragging = targets(current());
        for (const unit of dragging) unit.row?.classList.add('is-dragging');
        if (e.dataTransfer) {
          e.dataTransfer.effectAllowed = 'move';
          // Something has to be set for the drag to start in every browser;
          // the subject is what a drop outside the app would make of it.
          try {
            e.dataTransfer.setData('text/plain', what());
          } catch {}
        }
        sidebar.classList.add('is-dragging-rows');
      },
      ondragend: () => {
        for (const unit of dragging ?? []) unit.row?.classList.remove('is-dragging');
        dragging = null;
        sidebar.classList.remove('is-dragging-rows');
        for (const n of navs) n.item.classList.remove('is-drop-target');
      },
    },
      el('span.row-marks', {},
        check,
        el('span.row-replied', { html: icon('reply', 15, 2.2), hidden: true, title: 'Replied' })),
      el('span.avatar.row-avatar', { 'aria-hidden': 'true' }, ''),
      el('span.row-people', {},
        el('span.row-sender', {}, '…'),
      ),
      el('span.row-text', {},
        el('span.row-subject', {}, unitSubject(unit) || t('(no subject)')),
        el('span.row-snippet', {}, ''),
      ),
      // The paperclip and the date end the row together: one flex item on a
      // desktop, and one grid cell on a phone, where the two-line row has a
      // single slot at the top right for them both.
      el('span.row-end', {},
        el('span.row-clip', { html: icon('paperclip', 14), hidden: true }),
        el('span.row-when', {}, ''),
      ),
      actions,
      el('span.row-star', {}, starBtn),
    );
    row.addEventListener('click', () => {
      // A draft has no file to read: it opens back into the dialog it came
      // from, which is the only place it can be worked on.
      if (box === 'drafts') compose(null, { draft: current().latest.draft });
      else openMessage(current());
    });
    if (box === 'drafts') row.classList.add('row-draft');
    unit.row = row;
    rowUnit.set(row, unit);
    updateRow(unit);
    // Nothing to enrich for a draft: there is no file behind it.
    if (box !== 'drafts') observer.observe(row);
    return row;
  };

  const visibleRows = () => [...listEl.querySelectorAll('.row')].filter((r) => !r.hidden);

  /**
   * Which row the keyboard is on, even when focus sits on one of the row's own
   * controls: clicking a star or a tick box focuses that button, and reading
   * that as "no row" sent the next arrow key to the top of the list rather
   * than to the next message. -1 when the keyboard is somewhere else entirely,
   * which is the ordinary case while reading.
   */
  const focusedRowIndex = (rows = visibleRows()) => {
    const focused = document.activeElement?.closest?.('.row');
    return focused ? rows.indexOf(focused) : -1;
  };

  /**
   * One row in the Tab order: the one the keyboard is on, where it is on
   * one, else the first. Every repaint of the list used to hand the stop to
   * the first row whatever had focus, so after marking the fifth row read
   * the keyboard stood on a row that was no longer a tab stop, and Shift+Tab
   * from it went to the top of the list rather than to the control before
   * it.
   */
  const settleTabStops = (rows) => {
    const at = Math.max(0, focusedRowIndex(rows));
    rows.forEach((r, i) => { r.tabIndex = i === at ? 0 : -1; });
  };

  /**
   * Put the keyboard on a row, clamped to the ends of the list rather than
   * wrapping: arrowing off the bottom of a list that has more to load should
   * stop there, not reappear at the top. Only one row is ever in the Tab
   * order, so moving the keyboard moves that too.
   */
  const focusRow = (index) => {
    const rows = visibleRows();
    if (!rows.length) return;
    const next = Math.min(Math.max(index, 0), rows.length - 1);
    rows.forEach((r) => { r.tabIndex = -1; });
    rows[next].tabIndex = 0;
    rows[next].focus();
  };

  listEl.addEventListener('keydown', (e) => {
    // A modifier combination belongs to the browser and the OS.
    if (e.metaKey || e.ctrlKey || e.altKey) return;
    const rows = visibleRows();
    if (!rows.length) return;
    const focused = document.activeElement?.closest?.('.row');
    const current = focusedRowIndex(rows);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Home' || e.key === 'End') {
      e.preventDefault();
      focusRow(e.key === 'Home' ? 0
        : e.key === 'End' ? rows.length - 1
        : e.key === 'ArrowDown' ? current + 1
        : current - 1);
      // Enter and Space belong to whatever has focus: a button inside the row
      // already answers them itself, and opening the message as well would be
      // two answers to one keypress.
    } else if ((e.key === 'Enter' || e.key === ' ')
      && current >= 0 && document.activeElement === focused) {
      e.preventDefault();
      rows[current].click();
    }
  });

  /**
   * A control that has just removed itself takes the keyboard with it: the
   * Delete button on a row, or in the message toolbar of the message it
   * deletes, or a bulk action whose toolbar empties out behind it. Focus
   * fell back to the document, so the next Tab started again from the top of
   * the page and the reader lost their place in the folder.
   *
   * Where the message was is where the keyboard should carry on from, so
   * focus goes to whatever row took its place -- and to the folder's own
   * toolbar when nothing did.
   */
  const restoreFocus = (index) => {
    const active = document.activeElement;
    const lost = !active || active === document.body || !active.isConnected
      || Boolean(active.closest?.('[hidden]'));
    if (!lost) return;
    const rows = visibleRows();
    const next = rows[Math.min(index, rows.length - 1)];
    if (next) {
      next.tabIndex = 0;
      next.focus();
    } else {
      listRefreshBtn.focus();
    }
  };

  // -- selection ---------------------------------------------------------------

  // Messages ticked in the current folder. Switching folder empties it:
  // the rows it referred to are no longer on screen.
  const selected = new Set();

  /**
   * Whether the selection is the whole folder rather than the rows on screen.
   * The rows are one page of it, and "select all" over a page of sixty is
   * not the same thing as the three hundred behind it. The strip above
   * the rows offers the rest. Taking any row out of the
   * selection makes it a selection of rows again.
   */
  let wholeFolder = false;
  let folderEntries = [];

  const setSelected = (unit, on) => {
    if (on) selected.add(unit);
    else {
      selected.delete(unit);
      wholeFolder = false;
    }
    unit.row?.classList.toggle('is-selected', on);
    // What is ticked is what is selected, to a screen reader as on screen:
    // ticked rows went on saying "not selected". The open row is selected too.
    unit.row?.setAttribute('aria-selected', String(on || unit === opened));
    const box = unit.row?.querySelector('.row-check');
    if (box) box.checked = on;
  };

  const clearSelection = () => {
    wholeFolder = false;
    for (const unit of [...selected]) setSelected(unit, false);
    syncSelection();
  };

  /**
   * The messages an action on the selection applies to. Ordinarily the ticked
   * rows; with the whole folder selected, those plus every message the folder
   * holds that no row stands for -- which is all that is known about a message
   * that was never paged in. In Starred the rest are the starred rest, since
   * that is what the view is.
   */
  const selection = () => {
    const ticked = [...selected];
    if (!wholeFolder) return ticked;
    const shown = new Set(ticked.flatMap((unit) => unit.messages));
    const rest = folderEntries.filter((message) => !shown.has(message)
      && (folder !== 'starred' || starState.isStarred(message.name)));
    return [...ticked, ...rest.map((message) => track(makeRow(message)))];
  };

  const selectionCount = () => selection().length;

  /**
   * The strip above the rows: that the page is selected, and the way to the
   * rest of the folder -- or that the folder is, and the way back.
   */
  const selectNoteText = el('span.folder-note-text');
  const selectNoteBtn = el('button.btn.btn-small', { type: 'button' });
  const selectNote = el('div.folder-note.select-note', { hidden: true }, selectNoteText, selectNoteBtn);

  const selectWholeFolder = async () => {
    const box = mailbox();
    selectNoteBtn.disabled = true;
    try {
      folderEntries = searching() ? [...results] : await box.listAll();
    } catch (e) {
      toast(tf('Could not list this folder: {x}', e?.message ?? e), { iconName: 'alert' });
      return;
    } finally {
      selectNoteBtn.disabled = false;
    }
    // The folder changed under the listing, or the selection did.
    if (box !== mailbox() || !selected.size) return;
    if (!searching()) {
      syncLoadedFolderIds(box.box, folderEntries, true);
      updateNavCounts();
    }
    wholeFolder = true;
    syncSelection();
  };

  selectNoteBtn.addEventListener('click', () => {
    if (wholeFolder) clearSelection();
    else selectWholeFolder();
  });

  const syncSelectNote = () => {
    const rows = visibleRows();
    // Offered where there is more to the folder than the rows: a folder that
    // has not all been paged in, or the page is everything and the note has
    // nothing to add. A search already lists the whole folder.
    const more = searching() ? results.length > rows.length
      : mailbox().hasMore || (mailbox().total ?? 0) > mailbox().messages.length;
    const show = selected.size > 0 && selected.size === rows.length && (more || wholeFolder);
    selectNote.hidden = !show;
    if (!show) return;
    const label = searching() ? t('these search results') : viewLabel(view());
    if (wholeFolder) {
      selectNoteText.textContent = tf('All {x} in {x} are selected.', describe(selectionCount()), label);
      selectNoteBtn.textContent = t('Clear selection');
    } else {
      const total = searching() ? results.length : mailbox().total;
      selectNoteText.textContent = tf('All {x} on this page are selected.', describe(rows.length));
      selectNoteBtn.textContent = total
        ? tf('Select all {x} in {x}', describe(total), label)
        : tf('Select everything in {x}', label);
    }
    if (optionsEl.isConnected && selectNote.parentNode !== listEl) listEl.prepend(selectNote);
  };

  // The selection toolbar replaces the folder counts while anything is
  // ticked, the way it does in every mail client.
  //
  // The tick box at the head of the list is about the rows under it.
  const syncSelection = () => {
    const rows = visibleRows();
    const count = selected.size;
    // A selection that has emptied -- by an action that took every ticked row
    // away -- is no longer of the whole folder either.
    if (!count) wholeFolder = false;
    selectAll.checked = count > 0 && count === rows.length;
    selectAll.indeterminate = count > 0 && count < rows.length;
    selectAll.disabled = rows.length === 0;
    actionBar.hidden = count === 0;
    syncSelectNote();
    updateMeta();
  };

  // -- move, delete, restore -----------------------------------------------------

  // Moving mail needs write access to .mail. Asking on launch would mean a
  // permission dialog every single launch, so -- exactly like sending -- the
  // app tries first and only asks when the write is refused, then retries
  // once. One request, however many writes were refused at the same moment:
  // a bulk action has several in flight, and each of them refused before the
  // answer came is retried on it rather than counted as failed.
  let writeAsk = null;      // the one permission request, once a write was refused
  let writeAnswered = false;
  const mailWrite = async (op) => {
    try {
      return await op();
    } catch (e) {
      if (writeAnswered || !ctx.requestWrite) throw e;
      writeAsk ??= Promise.resolve()
        .then(() => ctx.requestWrite())
        .catch(() => false)
        .finally(() => {
          writeAnswered = true;
        });
      if (!(await writeAsk)) throw e;
      return op();
    }
  };

  /**
   * Moves and deletes in flight at once during a bulk action. Each is one
   * request, and a whole folder is hundreds of them: one after another, a
   * deletion of three hundred was most of a minute; a few at a time it is
   * seconds, and asks no more of the server than the header reads do.
   */
  const WRITE_CONCURRENCY = 4;
  // Day folders this shell has asked for, shared by every move it makes.
  const madeDirs = new Map();

  /** `work` over each of `items`, a few at a time, taken in the order given. */
  const eachInFlight = async (items, work) => {
    let next = 0;
    const worker = async () => {
      while (next < items.length) await work(items[next++]);
    };
    await Promise.all(Array.from({ length: Math.min(WRITE_CONCURRENCY, items.length) }, worker));
  };

  const describe = (count) => (count === 1
    ? tf('{x} message', count)
    : tf('{x} messages', count));

  // Messages with a move or a delete in flight. A second press of Delete --
  // a double click, Delete twice -- arrives before the first move has taken
  // the row away, and moving the same file twice failed the second time: it
  // said "Could not delete" under "Moved", and asked for write permission.
  const writing = new Set();
  const idle = (list) => list.filter((unit) => !unit.messages.some((message) => writing.has(message)));

  /**
   * The meta line counting a bulk operation down: "Moving 40 of 300…".
   * Every move is one request, and a whole folder is hundreds of them in a
   * row. The rows on screen leave as their files do, which is progress enough
   * for a page -- but the rest of the folder has no rows, and for the minute
   * or two it took the toolbar went on saying how many were selected, as if
   * nothing had happened. Nothing for a move of one: its row is the sign.
   */
  const progressLine = (verb, total) => {
    if (total < 2) return undefined;
    let done = 0;
    return () => {
      meta.textContent = tf('{x} {x} of {x}…', t(verb), ++done, total);
    };
  };

  /**
   * Take a message that has left the list out of it: its row goes with it.
   *
   * Returns where the row was, so the keyboard can carry on from there.
   */
  const shrink = (unit, gone, from = null) => {
    const at = units.indexOf(unit);
    if (!gone.length) return at === -1 ? 0 : at;
    // Only in the folder the messages left: by now the list on screen may be
    // the folder they went to, where the same names are the messages that
    // have just arrived.
    if (at === -1 && !searching() && from && viewShowsBox(from)) {
      // A listing made while the move was in flight rebuilt this row over an
      // entry of its own for the same file, and that is the row on screen:
      // left alone, a deleted message stayed in the inbox.
      const names = new Set(gone.map((message) => message.name));
      for (const other of units.filter((candidate) => candidate !== unit
        && candidate.messages.some((message) => names.has(message.name)))) {
        shrink(other, other.messages.filter((message) => names.has(message.name)));
      }
    }
    const left = unit.messages.filter((message) => !gone.includes(message));
    for (const message of gone) message.units?.delete(unit);
    unit.messages = left;
    if (left.length) {
      unit.oldest = left[0];
      unit.latest = left[left.length - 1];
      unit.subject = unit.latest.subject ?? '';
      updateRow(unit);
      return at === -1 ? 0 : at;
    }
    if (at !== -1) units.splice(at, 1);
    // A row that never scrolled into view is still observed, and the
    // observer held it after it had gone. An undo that puts the row back
    // observes it again if it still needs to.
    if (unit.row) observer.unobserve(unit.row);
    unit.row?.remove();
    selected.delete(unit);
    if (opened === unit) closeReader({ focusRow: false });
    return at === -1 ? 0 : at;
  };

  /**
   * Put a message back into the list at the place its filename gives it. Day
   * and filename both sort newest-first as text, so the position is found
   * rather than remembered -- correct even if other mail arrived in between.
   */
  const grow = (unit, back, owners) => {
    if (viewShowsBox(back[0]?.box) && !searching()) {
      // A listing made while the undo was in flight may already show these
      // files, as rows of its own; putting this one back as well listed the
      // message twice. `owners` -- which row on screen holds each file -- is
      // built once per undo by the caller: built here, an undo of a whole
      // folder rebuilt it for every row it put back.
      back = back.filter((message) => {
        const owner = owners.get(message.name);
        return !owner || owner === unit;
      });
      if (!back.length) return;
      for (const message of back) owners.set(message.name, unit);
    }
    unit.messages = back.length === 1 ? back : [unit.latest, ...back.filter((message) => message !== unit.latest)];
    unit.oldest = unit.messages[0];
    unit.latest = unit.messages[unit.messages.length - 1];
    unit.subject = unit.latest.subject ?? '';
    track(unit);
    if (units.includes(unit)) {
      updateRow(unit);
      return;
    }
    if (!viewShowsBox(unit.latest.box)) return;
    const key = (other) => messageOrder(other.latest);
    const found = units.findIndex((other) => key(other) < key(unit));
    const at = found === -1 ? units.length : found;
    units.splice(at, 0, unit);
    // The row is left to the render that follows every undo, which builds
    // rows for the loaded window only. Built here, an undo of a whole folder
    // made one per message put back -- ten thousand rows, nearly all of them
    // removed again by that render.
    if (unit.row) updateRow(unit);
  };

  /**
   * `restoring` marks a move that undoes a deletion rather than performing
   * one. Where a message came from is only worth recording while it is being
   * moved to Trash: recording it on the way back made Trash the remembered
   * origin of a message restored out of it, so the next Restore filed it
   * straight back into Trash -- and said "Restored to Trash" while doing it.
   */
  const move = async (list, to, { restoring = false, onProgress, until, background = false, unsnoozing = false } = {}) => {
    list = idle(list);
    const moved = [];
    let failed = 0;
    // The last message's answer takes the row away once every message in it
    // has answered, in whatever order the answers came.
    const gone = new Map(list.map((unit) => [unit, []]));
    const waiting = new Map(list.map((unit) => [unit, unit.messages.length]));
    const jobs = list.flatMap((unit) => unit.messages.map((message) => ({ unit, message })));
    const fromOf = new Map(list.map((unit) => [unit, unit.messages[0]?.box]));
    for (const { message } of jobs) writing.add(message);
    await eachInFlight(jobs, async ({ unit, message }) => {
      const from = message.box;
      const was = message.path;
      if (from !== to) {
        try {
          // Marked before the request goes out, so the event it causes cannot
          // reach a shell that has not yet heard of the write.
          const oldDay = message.day;
          const returning = unsnoozing && from === 'snoozed' && to !== 'trash';
          const targetDay = returning ? dayFolder(new Date()) : oldDay;
          own(was, `${boxPath(ctx.mailPath, to)}/${targetDay}/${message.name}`);
          let previousSnooze = null;
          let fallback = null;
          const path = await mailWrite(async () => {
            if (until) {
              const result = await snooze.snooze(message, until, { background, previews: previewsOn() });
              fallback = result.background ? null : result.reason;
              return result.path;
            }
            const operation = () => moveMessage({ fs: ctx.fs, mailPath: ctx.mailPath,
              message: { ...message, day: targetDay }, to, dirs: madeDirs });
            if (from === 'snoozed') {
              const result = await snooze.leave(message, operation);
              previousSnooze = result.previous;
              if (returning && to === 'inbox') {
                await snooze.markReturned(message.name, result.result).catch(() => {});
              }
              return result.result;
            }
            const path = await operation();
            if (from === 'inbox') await snooze.forgetPromotion(message.name).catch(() => {});
            return path;
          });
          boxes[from].remove(message);
          moved.push({ unit, message, from, was, restoring, oldDay, previousSnooze, fallback });
          gone.get(unit).push(message);
          forgetFolderIds(from, [message.name]);
          message.path = path;
          message.box = to;
          message.day = targetDay;
          rememberFolderMessages(to, [message]);
          if (returning && to === 'inbox') message.wakeAt = Date.now();
          else delete message.wakeAt;
          // Restoring should put a message back where it came from, not
          // wherever the default is; Sent mail deleted by mistake is the case
          // that makes the difference. A snoozed message deleted from Snoozed
          // remembers the folder it was snoozed from.
          const snoozedOrigin = previousSnooze?.from?.box;
          const origin = from === 'snoozed'
            ? (snoozedOrigin === 'inbox' || CUSTOM_IDS.has(snoozedOrigin) ? snoozedOrigin : 'inbox')
            : from;
          if (!restoring && to === 'trash') {
            originState.set(message.name, origin);
          } else {
            originState.clear(message.name);
          }
          // Restoring from Trash keeps the marker so "Deleted counts as handled"
          // stays in effect; undo of the delete clears it below.
          if (to === 'trash' && from !== 'trash') {
            reminderDeletedState.markDeleted(message.name, true);
          }
          // The destination listing is now out of date, and Starred gathers
          // both ends of the move.
          outdate(to);
          if (isStarredSource(from) || isStarredSource(to)) listed.delete('starred');
        } catch {
          failed++;
        }
      }
      writing.delete(message);
      onProgress?.();
      const left = waiting.get(unit) - 1;
      waiting.set(unit, left);
      if (left === 0) shrink(unit, gone.get(unit), fromOf.get(unit));
    });
    if (moved.length) folderIdsChanged();
    return { moved, failed };
  };

  const undo = async (moved) => {
    let failed = 0;
    let restored = 0;
    const restoredSnoozes = [];
    const onProgress = progressLine('Restoring', moved.length);
    // Which messages belong to which row, so one is put back once rather than
    // once per message.
    const back = new Map();
    await eachInFlight([...moved].reverse(), async ({ unit, message, from, was, restoring, oldDay, previousSnooze }) => {
      // Where the move had put it, which for a restore is where it came from.
      const landed = message.box;
      try {
        own(message.path, was);
        await mailWrite(async () => {
          const operation = () => moveMessage({ fs: ctx.fs, mailPath: ctx.mailPath,
            message: { ...message, day: oldDay ?? message.day }, to: from, dirs: madeDirs });
          if (landed === 'snoozed') await snooze.leave(message, operation);
          else await operation();
          if (previousSnooze) {
            const result = await snooze.restore(message, {
              ...previousSnooze, token: crypto.randomUUID(), scheduleId: undefined,
            }, Boolean(previousSnooze.scheduleId));
            restoredSnoozes.push({ fallback: result.background ? null : result.reason });
          }
        });
        // The folder the move had filed it in may have been opened since, and
        // listed the file under an entry of its own. The file has left it, so
        // the entry and its row go too: they stayed, over a file that was no
        // longer there, after an Undo pressed from that folder.
        const there = boxes[landed]?.find?.(message.name);
        if (there) {
          boxes[landed].remove(there);
          if (viewShowsBox(landed) && !searching()) {
            for (const other of units.filter((candidate) => candidate.messages.includes(there))) {
              shrink(other, [there]);
            }
          }
        }
        message.path = was;
        message.box = from;
        message.day = oldDay ?? message.day;
        delete message.wakeAt;
        boxes[from].insert(message);
        forgetFolderIds(landed, [message.name]);
        rememberFolderMessages(from, [message]);
        if (isStarredSource(landed) || isStarredSource(from)) listed.delete('starred');
        restored++;
        // Undoing a delete forgets the origin the delete recorded. Undoing a
        // restore puts the message back in Trash, and it came from wherever
        // the restore had just returned it to -- the origin the restore
        // cleared. Forgetting it here sent a Sent message that was deleted,
        // restored and un-restored into the inbox on the next Restore.
        if (restoring) originState.set(message.name, landed);
        else originState.clear(message.name);
        if (from === 'trash' && landed !== 'trash') {
          reminderDeletedState.markDeleted(message.name, true);
        } else if (landed === 'trash' && from !== 'trash') {
          reminderDeletedState.markDeleted(message.name, false);
        }
        // Not outdate(from): insert() has put the message back into the
        // listing and its catalog in place, and dropping the catalog detached
        // it from a search running over it, which then went on listing
        // whatever was deleted after the undo.
        back.set(unit, [...(back.get(unit) ?? []), message]);
      } catch {
        failed++;
      }
      onProgress?.();
    });
    const owners = new Map(units.flatMap((other) => other.messages.map((message) => [message.name, other])));
    for (const [unit, messages] of back) grow(unit, messages, owners);
    if (restored) folderIdsChanged();
    renderAfterChange();
    toast(
      (failed ? tf('Could not restore {x}.', describe(failed))
        : tf('Restored {x}.', describe(moved.length - failed)))
        + snoozeFallback(restoredSnoozes),
      { iconName: failed ? 'alert' : 'undo' },
    );
  };

  // A folder that has just lost its last row needs its empty panel; anything
  // else only needs the counts brought up to date -- unless the empty panel is
  // what is on screen, because that replaced the whole scroller, options list
  // included. Filtering a list that is no longer in the document left an undo
  // of "delete everything" showing "No mail yet." over messages it had just
  // put back.
  const renderAfterChange = () => {
    if (searching()) renderResults();
    else if (!listed.has(view().box)) loadFolder().catch(() => {});
    else if (!mailbox().messages.length || !optionsEl.isConnected) renderList();
    else applyFilter();
    syncSelection();
    updateNavCounts();
    scheduleReminders();
  };

  // Sits above the rows in Trash. BkCad never deletes messages on the mail
  // server, so Trash is a move, not a shredder: there is no "empty" action,
  // and the note says where the messages really are.
  const trashNote = el('div.folder-note', {},
    el('span.folder-note-text', {}, 'BkCad never deletes messages on the mail server. Mail in Trash stays in the server\'s Trash folder until you empty it in your mail provider\'s own app or web page.'),
  );

  // Discarding a draft is not a move -- there is no file -- so it is its own
  // path, with the same undo the moves have.
  const discardDrafts = (list) => {
    const gone = messagesOf(list).map((message) => message.draft);
    // Begin reads before remove queues deletion. Undo owns these snapshots
    // only for the lifetime of its toast.
    const keptFiles = gone.map((draft) => draftStore.loadAttachments?.(draft.id).catch(() => []) ?? Promise.resolve([]));
    for (const unit of list) {
      for (const message of unit.messages) {
        // A composer still open for this draft -- minimized to the dock while
        // its row was discarded here -- goes with it, or its next autosave
        // would put the draft straight back.
        discardComposer({ username: ctx.account?.username ?? '', mailPath: ctx.mailPath, id: message.name });
        draftStore.remove(message.name);
        boxes[message.box].remove(message);
      }
      shrink(unit, unit.messages);
    }
    renderAfterChange();
    updateNavCounts();
    toast(tf('{x} discarded.', describe(countOf(list))), {
      iconName: 'trash',
      action: {
        label: 'Undo',
        onSelect: () => {
          gone.forEach((draft, index) => {
            draftStore.save(draft);
            keptFiles[index].then((files) => draftStore.saveAttachments?.(draft.id, files)).catch(() => {});
          });
          invalidate('drafts');
          updateNavCounts();
        },
      },
    });
  };

  const performSnooze = async (list, until) => {
    list = idle(list);
    if (!list.length) return;
    const background = await snooze.consent();
    list = idle(list);
    if (!list.length) return;
    const changing = list.every((unit) => unit.latest.box === 'snoozed');
    if (changing) {
      const changed = [];
      let failed = 0;
      await eachInFlight(messagesOf(list), async (message) => {
        const previous = snooze.get(message.name);
        writing.add(message);
        try {
          const result = await snooze.snooze(message, until, { background, previews: previewsOn() });
          changed.push({ message, previous, fallback: result.background ? null : result.reason });
        } catch { failed++; }
        finally { writing.delete(message); }
      });
      for (const unit of list) updateRow(unit);
      if (!changed.length) {
        toast(t('Could not change snooze time.'), { iconName: 'alert' });
        return;
      }
      toast(tf('Snoozed until {x}.', snoozeTime(until))
        + (failed ? tf('{x} could not be changed.', failed) : '')
        + snoozeFallback(changed), {
        iconName: 'clock', action: { label: 'Undo', onSelect: async () => {
          for (const { message, previous } of changed) {
            if (!previous) continue;
            await snooze.snooze(message, previous.until, {
              background: Boolean(previous.scheduleId), previews: previous.previews,
            }).catch(() => toast(t('Could not restore snooze time.'), { iconName: 'alert' }));
          }
          for (const unit of list) updateRow(unit);
        } },
      });
      return;
    }
    const at = Math.max(0, visibleRows().indexOf(list[0].row));
    const { moved, failed } = await move(list, 'snoozed', { until, background,
      onProgress: progressLine('Snoozing', countOf(list)) });
    renderAfterChange();
    restoreFocus(at);
    if (!moved.length) {
      toast(t('Could not snooze messages.'), { iconName: 'alert' });
      return;
    }
    toast(tf('Snoozed until {x}.', snoozeTime(until))
      + (failed ? tf('{x} could not be snoozed.', failed) : '')
      + snoozeFallback(moved), {
      iconName: 'clock', action: { label: 'Undo', onSelect: () => undo(moved) },
    });
  };

  const snoozeFallback = (results) => {
    if (!results.some((result) => result.fallback)) return '';
    return (results.some((result) => result.fallback === 'events_schedule_limit')
      ? ' ' + t('Background schedule limit reached.') : '')
      + ' ' + t('It will come back when Mail is open.');
  };

  const runAction = async (id, list) => {
    // What is already on its way somewhere is not sent again.
    if (id !== 'discard') list = idle(list);
    if (!list.length) return;
    // Where the keyboard is, so it can be handed on if this takes the control
    // that has it off the page.
    const at = Math.max(0, visibleRows().indexOf(list[0].row));
    const count = countOf(list);
    if (id === 'snooze' || id === 'resnooze') {
      openSnooze((until) => performSnooze(list, until),
        id === 'resnooze' ? snooze.get(list[0].latest.name)?.until : null);
      return;
    }
    if (id === 'discard') {
      discardDrafts(list);
      restoreFocus(at);
      return;
    }

    // Restore sends each message back where it came from, and Unsnooze sends
    // each one back to the folder it was snoozed from; either may differ
    // between messages in a selection.
    const snoozeReturnBox = (name) => {
      const box = snooze.get(name)?.from?.box;
      return box === 'inbox' || CUSTOM_IDS.has(box) ? box : 'inbox';
    };
    const groups = id === 'restore'
      ? [...list.reduce((map, unit) => {
        const to = originState.get(unit.latest.name);
        map.set(to, [...(map.get(to) ?? []), unit]);
        return map;
      }, new Map())]
      : id === 'unsnooze'
        ? [...list.reduce((map, unit) => {
          const to = snoozeReturnBox(unit.latest.name);
          map.set(to, [...(map.get(to) ?? []), unit]);
          return map;
        }, new Map())]
        : [[ACTIONS[id].to, list]];

    // Filing the open message from the reader carries on to the next one, or
    // the previous one when it was the last. Which one is decided before the
    // move, while the row is still there to count from; whether it is still on
    // screen is checked after, because the move may have taken it.
    const fromReader = frame.classList.contains('reading') && opened
      && list.length === 1 && list[0] === opened;
    const next = fromReader ? (neighbour(1) ?? neighbour(-1)) : null;

    const moved = [];
    let failed = 0;
    const onProgress = progressLine(ACTIONS[id].busy, count);
    for (const [to, group] of groups) {
      const result = await move(group, to, { restoring: id === 'restore', unsnoozing: id === 'unsnooze', onProgress });
      moved.push(...result.moved);
      failed += result.failed;
    }
    renderAfterChange();
    if (next && moved.length && !opened && shownUnits().includes(next) && next.row && !next.row.hidden) {
      openMessage(next);
    } else {
      restoreFocus(at);
    }

    if (!moved.length) {
      toast(tf('Could not {x} {x}.', t(ACTIONS[id].label).toLowerCase(), describe(failed)), { iconName: 'alert' });
      return;
    }
    const dest = id === 'trash'
      ? t('Trash')
      : (id === 'restore' || id === 'unsnooze') && groups.length === 1
        ? viewLabel(VIEWS.find((v) => v.box === groups[0][0]) ?? { label: 'Inbox' })
        : null;
    // What moved, then where it went: "Moved 3 messages to Trash". The other
    // way round read as a folder called "Trash 3 messages".
    let line = t(ACTIONS[id].done);
    if (count > 1) line = tf('{x} {x}', line, describe(moved.length));
    if (dest) line = isZh() ? `${line}至${dest}` : `${line} to ${dest}`;
    line = failed
      ? tf('{x}. {x} could not be moved.', line, describe(failed))
      : tf('{x}.', line);
    toast(line, {
      iconName: failed ? 'alert' : ACTIONS[id].icon, action: { label: 'Undo', onSelect: () => undo(moved) },
    });
  };

  // The target of a row or toolbar action: the ticked messages if there are
  // any, otherwise the one the action was clicked on.
  const targets = (unit) => (selected.size ? selection() : [unit]);

  /**
   * Flags changed in one go share a stamp, and the flag store keeps the later
   * of them when it is full, so they are changed oldest first. Changed in the
   * order a listing returns them -- newest first -- marking more than the
   * store holds as read left the *newest* messages unread again.
   */
  const oldestFirst = (messages) => messages.map((message) => [`${message.day}/${message.name}`, message])
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .map(([, message]) => message);

  /**
   * Mark as read, or back to unread -- which is how people queue mail for
   * later, and until now the app could only go one way.
   */
  const setRead = (list, read) => {
    // Where the keyboard is, in case this takes the control that has it off
    // the page: the bulk toolbar empties itself behind its own buttons, and
    // marking the open message unread closes the reader around it.
    const at = Math.max(0, visibleRows().indexOf(list[0]?.row));
    const changed = messagesOf(list).filter((message) =>
      !OUTGOING.has(message.box) && isUnread(message) === read);
    for (const message of oldestFirst(changed)) {
      if (read) readState.markRead(message.name);
      else readState.markUnread(message.name);
    }
    for (const unit of list) updateRow(unit);
    clearSelection();
    refreshList();
    updateNavCounts();
    // Marking the open message unread is a way of putting it back on the
    // list, so that is where the reader goes.
    if (changed.length && !read && list.includes(opened)) closeReader({ focusRow: false });
    restoreFocus(at);
    if (!changed.length) return;
    toast(
      tf('{x} marked as {x}.', describe(changed.length), t(read ? 'read' : 'unread')),
      { iconName: read ? 'mailOpen' : 'mail' },
    );
  };

  /**
   * What "everything" is for Mark all as read, where it can be known without
   * a listing: the results in a search, and the starred messages in Starred --
   * which is what the view is, not the inbox behind it. Null for a folder,
   * whose answer is the whole folder and costs a listing.
   */
  const markAllShown = () => {
    if (searching()) return results;
    if (folder === 'starred') return messagesOf(units.filter((unit) => matches(unit)));
    return null;
  };

  let markingAll = false;
  const markAllRead = async () => {
    if (markingAll) return;
    markingAll = true;
    markAllBtn.disabled = true;
    let messages;
    try {
      messages = markAllShown();
      if (!messages) {
        // The folder, not the page of it that happens to be loaded.
        const box = mailbox();
        try {
          messages = await box.listAll();
        } catch (error) {
          // A failed listing is not permission to mark a partial page, or
          // the different folder the user opened while this one was loading.
          toast(tf('Could not mark all as read: {x}', error?.message ?? error), { iconName: 'alert' });
          return;
        }
        syncLoadedFolderIds(box.box, messages, true);
        updateNavCounts();
      }
    } finally {
      markingAll = false;
      markAllBtn.disabled = false;
    }
    const changed = messages.filter((message) => isUnread(message));
    if (!changed.length) {
      syncMarkAll();
      return;
    }
    const at = Math.max(0, visibleRows().indexOf(document.activeElement?.closest?.('.row')));
    const apply = (read) => {
      for (const message of oldestFirst(changed)) {
        if (read) readState.markRead(message.name);
        else readState.markUnread(message.name);
      }
      for (const unit of shownUnits()) if (unit.row) updateRow(unit);
      refreshList();
      updateNavCounts();
      updateMeta();
    };
    apply(true);
    // The button hid itself under the press that used it.
    restoreFocus(at);
    toast(tf('{x} marked as read.', describe(changed.length)), {
      iconName: 'mailOpen',
      action: { label: 'Undo', onSelect: () => apply(false) },
    });
  };

  /**
   * Offered only where it would do something: a folder of mail the user
   * wrote is never unread, and neither is a folder they have read.
   *
   * Asked of exactly what the press would act on, which in Starred is the
   * starred messages rather than the inbox they are filtered out of.
   * Reading the inbox instead offered the button over an empty Starred, and
   * pressing it there did nothing at all -- no toast, no change, no reason
   * given.
   */
  const syncMarkAll = () => {
    markAllBtn.hidden = OUTGOING.has(view().box)
      || (searching() && (searchStatus || searchBox !== mailbox()))
      || !(markAllShown() ?? mailbox().messages).some((message) => isUnread(message));
  };

  // -- list rendering -----------------------------------------------------------

  const filterEmpty = el('div.center', { hidden: true },
    el('span.center-icon'),
    el('p.center-note'),
  );

  const searching = () => !query.empty;
  // Every folder list is divided by date; only search results stay flat.
  const dateGrouped = () => !searching();

  let hostStateKey = null;
  const publishHostState = () => {
    if (!frame.isConnected) return;
    const reading = frame.classList.contains('reading');
    const state = {
      folder,
      reading,
      canCompose: Boolean(ctx.onCompose),
      canReply: Boolean(ctx.onCompose && replyActions?.reply),
      canReplyAll: Boolean(ctx.onCompose && replyActions?.replyAll),
      canForward: Boolean(ctx.onCompose && replyActions?.forward),
      canSelectAll: !reading && visibleRows().length > 0,
      hasSelection: selected.size > 0,
      canMarkAllRead: !markAllBtn.hidden,
    };
    const key = JSON.stringify(state);
    if (key === hostStateKey) return;
    hostStateKey = key;
    hostNotify('state', state);
  };

  const updateMeta = () => {
    syncMarkAll();
    publishHostState();
    if (!searching() || selected.size) meta.classList.remove('loading-delayed');
    if (selected.size) {
      meta.textContent = wholeFolder
        ? tf('All {x} in {x} selected', describe(selectionCount()), viewLabel(view()))
        : tf('{x} selected', selected.size);
      return;
    }
    if (searching()) {
      updateSearchMeta();
      return;
    }
    const total = mailbox().messages.length;
    if (!total) {
      meta.textContent = '';
      return;
    }
    if (folder === 'starred') {
      const rows = visibleRows();
      const shown = rows.length;
      const unread = readState.unreadCount(rows
        .map((row) => rowUnit.get(row)?.latest?.name)
        .filter(Boolean));
      meta.textContent = tf(shown === 1 ? '{x} starred message' : '{x} starred messages', shown)
        + (unread ? tf(', {x} unread', unread) : '');
    } else if (folder === 'drafts') {
      meta.textContent = tf(total === 1 ? '{x} draft' : '{x} drafts', total);
    } else if (folder === 'sent') {
      meta.textContent = describe(total);
    } else {
      const unread = readState.unreadCount(mailbox().messages.map((m) => m.name));
      meta.textContent = describe(total) + (unread ? tf(', {x} unread', unread) : '');
    }
    updateNavCounts();
  };

  const flags = (message) => ({
    isRead: !isUnread(message),
    isStarred: starState.isStarred(message.name),
  });

  /** Starred filters by flag; search answers about each message. */
  const matchesMessage = (message) => {
    if (folder === 'starred' && !starState.isStarred(message.name)) return false;
    if (!searching()) return true;
    return matchesQuery(query, message, query.flags.length ? flags(message) : undefined);
  };

  const matches = (unit) => (searching()
    ? matchesMessage(unit.latest)
    : folder !== 'starred' || unitStarred(unit));

  const applyFilter = () => {
    if (!searching() && optionsEl.isConnected) {
      const wanted = folderWindow();
      const keep = new Set(wanted);
      for (const unit of units) if (!keep.has(unit) && unit.row && unit !== opened) {
        observer.unobserve(unit.row);
        unit.row.remove();
        unit.row = null;
      }
      syncRows(wanted);
      syncFolderPages();
    }
    for (const unit of units) {
      if (unit.row) unit.row.hidden = !matches(unit);
      // A message the filter hides is not something the next bulk action
      // should quietly include.
      if (!matches(unit) && selected.has(unit)) setSelected(unit, false);
    }
    for (const section of optionsEl.querySelectorAll('.date-section')) {
      section.hidden = ![...section.querySelectorAll('.row')].some((row) => !row.hidden);
    }
    const rows = visibleRows();
    settleTabStops(rows);

    if (opened) syncReaderNav();

    if (mailbox().messages.length && !rows.length) {
      filterEmpty.querySelector('.center-icon').innerHTML = icon('star', 28, 1.4);
      // Starred filters the messages the inbox has listed, and there are
      // usually more of those than one page. "No starred messages" was a
      // claim about mail this view has never looked at -- and a wrong one for
      // anybody who had starred something further back than the first page.
      filterEmpty.querySelector('.center-note').textContent = mailbox().hasMore
        ? t('Nothing starred in the messages loaded so far.')
          + ' ' + t('Load older messages to look further back.')
        : t('No starred messages. Star a message to find it here.');
      filterEmpty.hidden = false;
    } else {
      filterEmpty.hidden = true;
    }
    syncSelection();
  };

  /** Whichever of the two lists is on screen: the folder, or search results. */
  const refreshList = () => (searching() ? renderResults() : applyFilter());

  const folderWindow = () => {
    const matching = units.filter(unit => folder !== 'starred' || unitStarred(unit));
    folderOffset = Math.min(folderOffset, Math.max(0, Math.ceil(matching.length / FOLDER_WINDOW_SIZE) - 1) * FOLDER_WINDOW_SIZE);
    return matching.slice(folderOffset, folderOffset + FOLDER_WINDOW_SIZE);
  };

  const syncFolderPages = () => {
    listEl.querySelector('.folder-pages')?.remove();
    const count = units.filter(unit => folder !== 'starred' || unitStarred(unit)).length;
    if (count <= FOLDER_WINDOW_SIZE) return;
    const go = (offset) => {
      clearSelection();
      folderOffset = offset;
      applyFilter();
      listEl.scrollTop = 0;
      focusRow(0);
    };
    listEl.append(el('nav.result-pages.folder-pages', { 'aria-label': 'Loaded message pages' },
      el('button.btn.btn-small', { type: 'button', disabled: folderOffset === 0,
        onclick: () => go(folderOffset - FOLDER_WINDOW_SIZE) }, 'Newer loaded messages'),
      el('span', {}, tf('{x}–{x} of {x} loaded messages', folderOffset + 1, Math.min(count, folderOffset + FOLDER_WINDOW_SIZE), count)),
      el('button.btn.btn-small', { type: 'button', disabled: folderOffset + FOLDER_WINDOW_SIZE >= count,
        onclick: () => go(folderOffset + FOLDER_WINDOW_SIZE) }, 'Older loaded messages')));
  };

  const dropUnwantedRows = (keep) => {
    for (const row of [...optionsEl.querySelectorAll('.row')]) {
      if (keep.has(row)) continue;
      observer.unobserve(row);
      const old = rowUnit.get(row);
      if (old && resultUnits.get(old.latest) === old) old.row = null;
      row.remove();
    }
  };

  /**
   * Make the options list hold exactly these rows, in this order. The rows are
   * moved into place rather than cleared and re-appended: emptying the
   * scroller puts its scroll position back to the top, and something is being
   * read in there.
   */
  const syncFlatRows = (wanted) => {
    const rows = wanted.map((unit) => unit.row ?? buildRow(unit));
    dropUnwantedRows(new Set(rows));
    for (const section of [...optionsEl.querySelectorAll('.date-section')]) {
      for (const row of [...section.querySelectorAll('.row')]) {
        optionsEl.insertBefore(row, section);
      }
      section.remove();
    }
    rows.forEach((row, i) => {
      // A row built while the folder was on screen may have been hidden by
      // the folder's own filter.
      row.hidden = false;
      if (optionsEl.children[i] !== row) {
        optionsEl.insertBefore(row, optionsEl.children[i] ?? null);
      }
    });
    settleTabStops(rows);
    return rows;
  };

  const syncGroupedRows = (wanted) => {
    const rows = wanted.map((unit) => unit.row ?? buildRow(unit));
    dropUnwantedRows(new Set(rows));
    const now = new Date();
    const buckets = new Map(DATE_GROUPS.map((group) => [group, []]));
    for (let i = 0; i < rows.length; i++) {
      const group = dateGroupFor(wanted[i].latest, now);
      (buckets.get(group) ?? buckets.get('today')).push(rows[i]);
    }
    const existing = new Map();
    for (const child of [...optionsEl.children]) {
      if (!child.classList?.contains('date-section') || !child.dataset.dateGroup) continue;
      const group = child.dataset.dateGroup;
      if (existing.has(group)) child.remove();
      else existing.set(group, child);
    }
    const used = [];
    for (const group of DATE_GROUPS) {
      const bucket = buckets.get(group);
      if (!bucket?.length) continue;
      let section = existing.get(group);
      if (!section) {
        section = el('div.date-section', { role: 'group', dataset: { dateGroup: group } });
        section.append(el('div.date-sep', { 'aria-hidden': 'true' }));
      }
      const label = t(DATE_GROUP_LABELS[group]);
      const head = section.querySelector('.date-sep');
      if (!head) section.prepend(el('div.date-sep', { 'aria-hidden': 'true' }));
      section.querySelector('.date-sep').textContent = label;
      section.setAttribute('aria-label', label);
      section.hidden = false;
      used.push(section);
      bucket.forEach((row, index) => {
        row.hidden = false;
        const at = index + 1;
        if (section.children[at] !== row) {
          section.insertBefore(row, section.children[at] ?? null);
        }
      });
    }
    used.forEach((section, index) => {
      if (optionsEl.children[index] !== section) {
        optionsEl.insertBefore(section, optionsEl.children[index] ?? null);
      }
    });
    const keepSections = new Set(used);
    for (const child of [...optionsEl.children]) {
      if (!keepSections.has(child)) child.remove();
    }
    settleTabStops(rows);
    return rows;
  };

  const syncRows = (wanted) => (dateGrouped() ? syncGroupedRows(wanted) : syncFlatRows(wanted));

  const releaseResultRows = () => {
    for (const row of optionsEl.querySelectorAll('.row')) {
      const unit = rowUnit.get(row);
      if (unit && resultUnits.get(unit.latest) === unit) {
        observer.unobserve(row);
        unit.row = null;
      }
    }
  };

  /**
   * Carry a selection across a rebuild. The rows may be new objects over the
   * same files, so the ticks follow the message by name rather than being left
   * on rows that are gone -- the action bar went on offering to act on
   * messages whose rows had been replaced under it.
   */
  const carrySelection = (next) => {
    if (!selected.size) return;
    const ticked = new Set([...selected].map((unit) => unit.id));
    selected.clear();
    for (const unit of next) if (ticked.has(unit.id)) selected.add(unit);
  };

  // -- searching the whole folder ----------------------------------------------

  /**
   * Search is not a filter over the rows on screen. The rows on screen are
   * one page of the folder, and their sender and preview only exist once a
   * row has been looked at -- so filtering them reported "no messages match"
   * for mail that was there all along. Instead the whole folder is listed
   * (filenames carry the subject, so that alone searches every subject), the
   * header index fills in sender and preview, and the list becomes the result
   * set.
   */
  let searchToken = 0;
  let searchController = null;
  let resultOffset = 0;
  let searchEntries = [];
  let searchCandidates = [];
  let results = [];
  let indexedCount = 0;
  let unreadableCount = 0;
  let lastResultKey = '';
  let searchBox = null;
  let searchStatus = '';
  // Whether the running search has to read message heads to answer: set from
  // the query and the listing when the search starts (needsIndexFor), because
  // a subject-only query is answered by the filenames unless some filename
  // carries no subject -- the host lists the older mail of a large folder by
  // date and size only.
  let headReadNeeded = false;
  // Whether terms may match text beyond the preview line, requiring each
  // candidate's full body to be read and cached.
  let bodyNeeded = false;

  /**
   * Whether an entry has been read successfully, or there is no file to read.
   * A failed attempt can be retried by the next search. A draft has no file --
   * everything its row shows is already in the draft -- so it counts as done
   * rather than leaving the folder "still searching" for good.
   */
  const searched = (entry) => (entry.from !== undefined && !entry.unreadable && !entry.searchIncomplete) || !entry.path;

  const searchState = () => {
    const needsReads = headReadNeeded || bodyNeeded;
    return {
      total: searchEntries.length,
      indexed: indexedCount,
      failed: needsReads ? unreadableCount : 0,
      complete: !needsReads || indexedCount >= searchEntries.length,
    };
  };

  const updateSearchMeta = () => {
    meta.classList.toggle('loading-delayed', searchStatus !== 'Search unavailable'
      && Boolean(searchStatus || searchBox !== mailbox() || !searchState().complete));
    if (searchStatus || searchBox !== mailbox()) {
      meta.textContent = searchBox !== mailbox() ? t('Searching…') : t(searchStatus);
      return;
    }
    const { total, indexed, failed, complete } = searchState();
    const found = results.length === 1 ? tf('{x} result', results.length) : tf('{x} results', results.length);
    // While the index is incomplete, say what has actually been searched
    // rather than implying a complete answer.
    meta.textContent = complete
      ? failed ? tf('{x} · could not read {x}', found, describe(failed))
        : tf(total === 1 ? '{x} in {x} message' : '{x} in {x} messages', found, total)
      : tf('{x} · searching {x} of {x}', found, indexed, total);
  };

  // What the empty panel says under "no messages match": that the folder is
  // still being read, or -- once it has been -- what the search covered. It
  // changes without the (empty) result set changing, so it is brought up to
  // date on its own.
  const noResultsTitle = el('p.no-results-title');
  const noResultsNote = el('p.center-note');
  const syncNoResultsNote = () => {
    const { complete, failed } = searchState();
    noResultsTitle.textContent = failed ? t('No matching messages found so far.') : t('No messages match your search.');
    noResultsNote.textContent = complete
      ? failed ? t('Some messages could not be read. Search again to retry.')
        : t('With text in the search box, search covers the sender, recipients, subject, and full body of every message in this folder.')
      : t('Still reading the rest of this folder…');
  };

  const renderResults = ({ force = false, rescan = true } = {}) => {
    // An older index read can finish while a new folder is being listed, or
    // after that listing failed. It may populate the cache, but it cannot
    // turn a pending or failed search into an answer from the previous one.
    if (searchStatus || searchBox !== mailbox()) return;
    // The search panel only belongs to a query in the box; otherwise the
    // folder's own list or empty state is what should be on screen.
    if (!searchInput.value.trim()) {
      if (!searching()) renderList();
      return;
    }
    results = [];
    // Only immutable subject mismatches are excluded. Rebuild after folder
    // mutations; header progress and result-page navigation reuse this set.
    if (rescan) searchCandidates = searchEntries.filter(entry => mayMatchSubject(query, entry));
    const indexNeeded = headReadNeeded || bodyNeeded;
    indexedCount = indexNeeded ? searchEntries.length - searchCandidates.length : searchEntries.length;
    unreadableCount = 0;
    for (const entry of searchCandidates) {
      if (matchesMessage(entry)) results.push(entry);
      // Failed attempts are finished for progress, but not successful reads:
      // report the gap instead of claiming a complete answer or waiting forever.
      if (indexNeeded) {
        const metaNeeds = headReadNeeded && needsSearchRead(query, entry);
        const bodyNeeds = bodyNeeded && needsBodyRead(query, entry);
        const metaDone = !metaNeeds || searched(entry) || entry.unreadable;
        const bodyDone = !bodyNeeds || typeof entry.bodyText === 'string' || entry.bodyUnreadable;
        if (metaDone && bodyDone) indexedCount++;
        if ((metaNeeds && entry.unreadable) || (bodyNeeded && entry.bodyUnreadable)) unreadableCount++;
      }
    }

    // Indexing keeps finding matches; rebuilding the list on every one of
    // them would fight the user's scrolling for nothing.
    resultOffset = Math.min(resultOffset, Math.max(0, Math.ceil(results.length / RESULT_PAGE_SIZE) - 1) * RESULT_PAGE_SIZE);
    const pageResults = results.slice(resultOffset, resultOffset + RESULT_PAGE_SIZE);
    const waitingForResults = !results.length && !searchState().complete;
    const key = `${waitingForResults}:${results.length}:${resultOffset}:${pageResults.map(entry => entry.name).join('|')}`;
    if (!force && key === lastResultKey) {
      updateSearchMeta();
      // The note under an empty result is about the reading, not the
      // results, and the reading has moved on: left alone it went on saying
      // "still reading" under a meta line that said the search was done.
      if (!results.length) syncNoResultsNote();
      return;
    }
    lastResultKey = key;

    if (!results.length) {
      releaseResultRows();
      clear(optionsEl);
      if (waitingForResults) {
        clear(listEl).append(loadingPlaceholder('list', 'Searching your messages'));
      } else {
        syncNoResultsNote();
        clear(listEl).append(el('div.center.no-results', {},
          el('span.center-icon', { html: icon('search', 28, 1.4) }),
          noResultsTitle,
          noResultsNote));
      }
      updateSearchMeta();
      syncSelection();
      return;
    }

    // Each result is the message the search found.
    const wanted = pageResults.map(resultUnit);
    carrySelection(wanted);
    syncRows(wanted);
    if (opened) syncReaderNav();
    // The empty panel replaced the whole scroller, so the options list has to
    // be put back; while it is already the only thing in there, leaving it
    // alone is the entire point of the above.
    if (optionsEl.parentNode !== listEl) clear(listEl).append(optionsEl);
    for (const child of [...listEl.children]) if (child !== optionsEl && child !== selectNote) child.remove();
    if (results.length > RESULT_PAGE_SIZE) {
      const go = (offset) => {
        clearSelection();
        resultOffset = offset;
        renderResults({ force: true, rescan: false });
        listEl.scrollTop = 0;
        focusRow(0);
      };
      listEl.append(el('nav.result-pages', { 'aria-label': 'Search result pages' },
        el('button.btn.btn-small', { type: 'button', disabled: resultOffset === 0,
          onclick: () => go(resultOffset - RESULT_PAGE_SIZE) }, 'Previous results'),
        el('span', { 'aria-live': 'polite' }, `${resultOffset + 1}–${resultOffset + pageResults.length} of ${results.length}`),
        el('button.btn.btn-small', { type: 'button', disabled: resultOffset + RESULT_PAGE_SIZE >= results.length,
          onclick: () => go(resultOffset + RESULT_PAGE_SIZE) }, 'Next results')));
    }
    updateSearchMeta();
    syncSelection();
  };

  // -- the header index --------------------------------------------------------

  const indexQueue = [];
  let indexNext = 0;
  let indexRunning = 0;
  let flushTimer = null;
  let bodyFlushTimer = null;

  const rememberBody = (name, text) => {
    if (typeof text !== 'string') return;
    bodyIndex.set(name, text);
    if (bodyFlushTimer) return;
    bodyFlushTimer = setTimeout(() => {
      bodyFlushTimer = null;
      bodyIndex.flush();
    }, INDEX_FLUSH_MS);
  };

  const remember = (message) => {
    // A read that failed says nothing about the message, so it is not worth
    // keeping: the index is never invalidated, and a cached "(unreadable)"
    // would outlive the blip that caused it by every future session.
    if (message.unreadable) return;
    // Whose recipients these are decides what the address book makes of
    // them: people written to, or only people on the same message.
    searchIndex.add(message, { outgoing: OUTGOING.has(message.box) });
    // Written every couple of seconds while reads are landing, not a couple
    // of seconds after the last of them: while a folder is being indexed a
    // read lands every few milliseconds, and a timer reset by each one held
    // the write until the whole folder was done -- so a tab closed partway
    // through a long search kept nothing of what it had read.
    if (flushTimer) return;
    flushTimer = setTimeout(() => {
      flushTimer = null;
      searchIndex.flush();
    }, INDEX_FLUSH_MS);
  };

  /**
   * Fill in the headers of a listed page before its rows are drawn. These are
   * the same 8 KB heads each row would otherwise read as it scrolled past,
   * kept by the index so a folder pays for them only once.
   */
  const readHeads = async (messages, { signal, active = () => true } = {}) => {
    const pending = [];
    for (const message of messages) {
      // A draft has no file behind it: reading its path failed and overwrote
      // the row with the failure, leaving no preview line and "(no recipient)"
      // where the draft's own recipient had been.
      if (!message.path) continue;
      if (hydrate(message)) continue;
      pending.push(message);
    }
    if (!pending.length) return;

    const total = pending.length;
    let next = 0;
    const worker = async () => {
      for (;;) {
        if (signal?.aborted || !active() || !frame.isConnected) return;
        const message = pending[next++];
        if (!message) return;
        Object.assign(message, await enrichMessage(messageReads, message));
        remember(message);
      }
    };
    await Promise.all(Array.from({ length: Math.min(HEAD_CONCURRENCY, total) }, worker));
    searchIndex.flush();
  };

  // -- priority reminders -------------------------------------------------------

  const REMINDER_BODY_CONCURRENCY = 3;
  let reminderMessages = [];
  let reminderByKey = new Map();
  let reminderSignature = '';
  let reminderRulesKeyValue = null;
  let reminderScannedBodies = new Set();
  let reminderScannedHeads = new Set();
  let reminderHeadActive = new Set();
  let reminderBodyActive = new Set();
  let reminderUpdateTimer = null;
  let reminderBodiesReady = false;
  let reminderBodiesLoading = null;
  let reminderBodyQueue = [];
  let reminderBodyRunning = 0;
  let openReminderToken = 0;
  let reminderDwell = null;
  const reminderBoxLoads = new Map();
  const reminderHidden = () => document.hidden === true;

  function ensureReminderBoxesLoaded() {
    if (!frame.isConnected) return;
    for (const boxId of reminderScopeBoxIds()) {
      if (boxId === 'inbox' || listed.has(boxId) || reminderBoxLoaded.has(boxId)
        || reminderBoxLoads.has(boxId) || viewShowsBox(boxId)) continue;
      const box = boxes[boxId];
      if (!box) continue;
      reminderBoxLoaded.add(boxId);
      const loading = (async () => {
        try {
          await box.open();
          if (!frame.isConnected || boxes[boxId] !== box) return;
          await readHeads(box.messages, {
            active: () => frame.isConnected && boxes[boxId] === box,
          });
          if (!frame.isConnected || boxes[boxId] !== box) return;
          if (!box.listError || box.messages.length) listed.add(boxId);
          syncLoadedFolderIds(boxId, box.messages, !box.hasMore && !box.listError);
          updateNavCounts();
        } catch {
          // A failed background listing is retried after the next host sync.
        }
      })().finally(() => {
        if (reminderBoxLoads.get(boxId) === loading) reminderBoxLoads.delete(boxId);
        if (frame.isConnected) scheduleReminders(0);
      });
      reminderBoxLoads.set(boxId, loading);
    }
  }

  function ensureReminderBodies() {
    if (reminderBodiesReady || reminderBodiesLoading) return;
    reminderBodiesLoading = Promise.resolve(bodyIndex.load()).catch(() => {}).then(() => {
      reminderBodiesReady = true;
      reminderBodiesLoading = null;
      if (frame.isConnected) refreshReminders();
    });
  }

  function scheduleReminders(delay = 40) {
    if (reminderUpdateTimer) return;
    reminderUpdateTimer = setTimeout(() => {
      reminderUpdateTimer = null;
      updateReminders();
    }, delay);
  }

  function refreshReminders() {
    if (reminderUpdateTimer) {
      clearTimeout(reminderUpdateTimer);
      reminderUpdateTimer = null;
    }
    updateReminders();
  }

  function pumpReminderBodies() {
    if (!frame.isConnected) {
      reminderBodyQueue.length = 0;
      return;
    }
    while (reminderBodyRunning < REMINDER_BODY_CONCURRENCY && reminderBodyQueue.length) {
      const job = reminderBodyQueue.shift();
      const message = job.message;
      reminderBodyRunning++;
      const read = job.kind === 'head'
        ? enrichMessage(messageReads, message)
        : enrichMessageBody(ctx.fs, message);
      read.then((patch) => {
        Object.assign(message, patch);
        if (typeof patch.bodyText === 'string') rememberBody(message.name, patch.bodyText);
        remember(message);
        repaint(message);
      }).catch(() => {}).finally(() => {
        reminderBodyRunning--;
        if (job.kind === 'head') reminderHeadActive.delete(message.name);
        else reminderBodyActive.delete(message.name);
        if (!frame.isConnected) {
          reminderBodyQueue.length = 0;
          return;
        }
        scheduleReminders(0);
        pumpReminderBodies();
      });
    }
  }

  function renderReminderBanner(messages) {
    reminderMessages = messages;
    reminderByKey = new Map(messages.map((message) => [message.name, message]));
    if (!messages.length) {
      if (reminderSignature) {
        reminderSignature = '';
        clear(reminderTrack);
        priorityReminder.style.removeProperty('--reminder-duration');
      }
      priorityReminder.hidden = true;
      return;
    }
    const signature = messages
      .map((message) => `${message.name}\u0000${message.subject ?? ''}`)
      .join('\u0001');
    if (signature !== reminderSignature) {
      reminderSignature = signature;
      const makeGroup = (duplicate) => {
        const group = el('div.priority-reminder-group');
        if (duplicate) {
          group.setAttribute('aria-hidden', 'true');
          group.classList.add('priority-reminder-clone');
        }
        for (const message of messages) {
          const subject = message.subject || t('(no subject)');
          const item = el('button.priority-reminder-item', {
            type: 'button',
            'aria-label': tf('Open reminder: {x}', subject),
            dataset: { reminderKey: message.name },
            onclick: (event) => {
              event.stopPropagation();
              const current = reminderByKey.get(message.name);
              if (current) openReminder(current).catch(() => {});
            },
          }, raw(subject));
          item.title = subject;
          if (duplicate) item.tabIndex = -1;
          group.append(item);
        }
        return group;
      };
      clear(reminderTrack).append(makeGroup(false), makeGroup(true));
      priorityReminder.style.setProperty(
        '--reminder-duration', `${Math.max(14, messages.length * 6)}s`);
    }
    priorityReminder.hidden = false;
  }

  function reminderCandidate(message, data) {
    const to = typeof data.to === 'string' ? parseAddressList(data.to) : [];
    const cc = typeof data.cc === 'string' ? parseAddressList(data.cc) : [];
    return {
      ...message,
      subject: data.subject || message.subject,
      bodyText: typeof data.text === 'string' ? data.text : message.bodyText,
      from: data.from && (data.from.email || data.from.name) ? data.from : message.from,
      to: message.to?.length ? message.to : to,
      cc: message.cc?.length ? message.cc : cc,
    };
  }

  function reminderDwellWanted(name) {
    if (!name || opened?.latest?.name !== name) return null;
    if (!frame.isConnected || !currentCard || currentCard.disposed || !currentCard.data) return null;
    const message = opened.latest;
    if (!isReminderScopeBox(message.box)) return null;
    if (OUTGOING.has(message.box)) return null;
    const rules = reminderRules(settings);
    if (!hasReminderRules(rules) || !rules.endRead) return null;
    if (reminderReadState.isHandled(message.name)) return null;
    if (reminderHandled(rules, {
      replied: isRepliedMessage(message),
      read: false,
      deleted: reminderDeletedState.isDeleted(message.name),
    })) return null;
    if (!matchesReminder(reminderCandidate(message, currentCard.data), rules, { ownAddresses })) {
      return null;
    }
    return rules;
  }

  function clearReminderDwellTimer(dwell) {
    if (!dwell?.timer) return;
    clearTimeout(dwell.timer);
    dwell.timer = null;
  }

  function pauseReminderDwell(dwell) {
    if (!dwell) return;
    clearReminderDwellTimer(dwell);
    if (dwell.since !== null) {
      dwell.elapsedMs += Math.max(0, Date.now() - dwell.since);
      dwell.since = null;
    }
  }

  function stopReminderDwell(name = null) {
    if (!reminderDwell || (name !== null && reminderDwell.name !== name)) return;
    clearReminderDwellTimer(reminderDwell);
    reminderDwell = null;
  }

  function reminderDwellElapsed(dwell) {
    return dwell.elapsedMs
      + (dwell.since === null ? 0 : Math.max(0, Date.now() - dwell.since));
  }

  function checkReminderDwell(dwell) {
    dwell.timer = null;
    if (reminderDwell !== dwell) return;
    if (reminderHidden()) {
      pauseReminderDwell(dwell);
      return;
    }
    const rules = reminderDwellWanted(dwell.name);
    if (!rules) {
      stopReminderDwell(dwell.name);
      return;
    }
    const threshold = rules.readSeconds * 1000;
    if (reminderDwellElapsed(dwell) < threshold) {
      scheduleReminderDwell(dwell, rules.readSeconds);
      return;
    }
    stopReminderDwell(dwell.name);
    reminderReadState.markHandled(dwell.name);
    refreshReminders();
  }

  function scheduleReminderDwell(dwell, seconds) {
    const threshold = Math.max(1, seconds) * 1000;
    clearReminderDwellTimer(dwell);
    if (reminderHidden()) {
      pauseReminderDwell(dwell);
      return;
    }
    if (dwell.since === null) dwell.since = Date.now();
    const remaining = threshold - reminderDwellElapsed(dwell);
    dwell.timer = setTimeout(
      () => checkReminderDwell(dwell),
      remaining > 0 ? remaining : 0,
    );
  }

  function syncReminderDwell() {
    const message = opened?.latest;
    const rules = message ? reminderDwellWanted(message.name) : null;
    if (!rules) {
      stopReminderDwell();
      return;
    }
    if (!reminderDwell || reminderDwell.name !== message.name) {
      stopReminderDwell();
      reminderDwell = { name: message.name, elapsedMs: 0, since: null, timer: null };
    }
    if (reminderHidden()) {
      pauseReminderDwell(reminderDwell);
      return;
    }
    scheduleReminderDwell(reminderDwell, rules.readSeconds);
  }

  document.addEventListener('visibilitychange', () => {
    if (!frame.isConnected || !reminderDwell) return;
    if (reminderHidden()) {
      pauseReminderDwell(reminderDwell);
      return;
    }
    const rules = reminderDwellWanted(reminderDwell.name);
    if (!rules) {
      stopReminderDwell();
      return;
    }
    scheduleReminderDwell(reminderDwell, rules.readSeconds);
  }, listening);

  function updateReminders() {
    if (!frame.isConnected) return;
    const rules = reminderRules(settings);
    const key = reminderRulesKey(rules);
    if (key !== reminderRulesKeyValue) {
      reminderRulesKeyValue = key;
      reminderScannedBodies = new Set();
      reminderScannedHeads = new Set();
    }
    const matched = [];
    const pendingHeads = [];
    const pendingBodies = [];
    if (hasReminderRules(rules)) {
      ensureReminderBoxesLoaded();
      for (const boxId of reminderScopeBoxIds()) {
        for (const message of boxes[boxId]?.messages ?? []) {
          if (!message || OUTGOING.has(message.box)) continue;
          if (reminderHandled(rules, {
            replied: isRepliedMessage(message),
            read: reminderReadState.isHandled(message.name),
            deleted: reminderDeletedState.isDeleted(message.name),
          })) continue;
          hydrate(message);
          if (!isWithinReminderPeriod(message, rules)) continue;
          if (typeof message.bodyText !== 'string') {
            const cached = bodyIndex.get(message.name);
            if (typeof cached === 'string') message.bodyText = cached;
          }
          if (matchesReminder(message, rules, { ownAddresses })) {
            matched.push(message);
            continue;
          }
          if (rulesNeedRecipientAddresses(rules) && message.cc === undefined
            && message.path && !message.unreadable) {
            if (!reminderScannedHeads.has(message.name) && !reminderHeadActive.has(message.name)) {
              pendingHeads.push(message);
            }
            continue;
          }
          if (rulesNeedBody(rules) && message.path && typeof message.bodyText !== 'string'
            && !message.bodyUnreadable && !reminderScannedBodies.has(message.name)
            && !reminderBodyActive.has(message.name)) {
            pendingBodies.push(message);
          }
        }
      }
    }
    matched.sort((a, b) => messageOrder(b).localeCompare(messageOrder(a)));
    renderReminderBanner(matched);
    syncReminderDwell();
    if (!pendingHeads.length && !pendingBodies.length) return;
    if (pendingBodies.length) ensureReminderBodies();
    for (const message of pendingHeads) {
      reminderScannedHeads.add(message.name);
      reminderHeadActive.add(message.name);
      reminderBodyQueue.push({ message, kind: 'head', key });
    }
    if (reminderBodiesReady) {
      for (const message of pendingBodies) {
        reminderScannedBodies.add(message.name);
        reminderBodyActive.add(message.name);
        reminderBodyQueue.push({ message, kind: 'body', key });
      }
    }
    pumpReminderBodies();
  }

  async function openReminder(message) {
    const token = ++openReminderToken;
    if (!message) return;
    const boxId = message.box;
    if (!isReminderScopeBox(boxId)) return;
    const name = message.name;
    if (searching()) {
      searchInput.value = '';
      clearTimeout(searchTimer);
      await runSearch('');
      if (token !== openReminderToken || !frame.isConnected) return;
    }
    const target = viewForBox(boxId);
    if (!target) return;
    if (folder !== target.id) {
      const loading = setFolder(target.id);
      if (!listed.has(target.box)) await loading;
      if (token !== openReminderToken || !frame.isConnected || folder !== target.id) return;
    }
    if (token !== openReminderToken || !frame.isConnected) return;
    const box = boxes[boxId];
    if (!box) return;
    const unitFor = () => units.find((unit) =>
      unit.latest?.box === boxId && unit.latest?.name === name) ?? null;
    let targetUnit = unitFor();
    if (!targetUnit) {
      const inBox = () => box.messages.some((item) => item.box === boxId && item.name === name);
      let found = inBox();
      while (!found && box.hasMore && !box.listError) {
        const before = box.messages.length;
        const added = await box.loadMore();
        if (token !== openReminderToken || !frame.isConnected
          || folder !== target.id || box !== boxes[boxId]) return;
        found = inBox();
        if (!found && !added?.length && box.messages.length === before) break;
      }
      if (found) {
        syncLoadedFolderIds(box.box, box.messages, !box.hasMore && !box.listError);
        updateNavCounts();
        const at = box.messages.findIndex((item) => item.name === name);
        if (at >= 0) {
          const offset = Math.floor(at / FOLDER_WINDOW_SIZE) * FOLDER_WINDOW_SIZE;
          if (offset !== folderOffset) {
            clearSelection();
            folderOffset = offset;
          }
        }
        renderList();
        if (token !== openReminderToken || !frame.isConnected || folder !== target.id) return;
        targetUnit = unitFor();
      }
    }
    if (targetUnit && !targetUnit.row) {
      const at = units.indexOf(targetUnit);
      if (at >= 0) {
        const offset = Math.floor(at / FOLDER_WINDOW_SIZE) * FOLDER_WINDOW_SIZE;
        if (offset !== folderOffset) {
          clearSelection();
          folderOffset = offset;
        }
        applyFilter();
      }
    }
    if (!targetUnit) {
      const current = box.messages.find((item) => item.name === name) ?? message;
      if (!current) return;
      targetUnit = track(makeRow(current));
    }
    openMessage(targetUnit);
  }

  let repaintTimer = null;
  const repaintResults = () => {
    if (repaintTimer) return;
    repaintTimer = setTimeout(() => {
      repaintTimer = null;
      if (searching()) renderResults({ rescan: false });
    }, 250);
  };

  const pumpIndex = () => {
    if (!frame.isConnected || searchController?.signal.aborted || !searching()) {
      indexQueue.length = 0;
      indexNext = 0;
      return;
    }
    while (indexRunning < INDEX_CONCURRENCY && indexNext < indexQueue.length) {
      const message = indexQueue[indexNext++];
      const wantBody = needsBodyRead(query, message);
      const wantHead = !searched(message) && needsSearchRead(query, message);
      if (!wantBody && !wantHead) continue;
      indexRunning++;
      (wantBody
        ? enrichMessageBody(ctx.fs, message)
        : enrichMessage(messageReads, message))
        .then((patch) => {
          Object.assign(message, patch);
          if (typeof patch.bodyText === 'string') rememberBody(message.name, patch.bodyText);
          remember(message);
          repaint(message);
          scheduleReminders();
        })
        .finally(() => {
          indexRunning--;
          repaintResults();
          pumpIndex();
        });
    }
    if (!indexRunning && indexNext >= indexQueue.length) {
      indexQueue.length = 0;
      indexNext = 0;
      searchIndex.flush();
      bodyIndex.flush();
      if (searching()) renderResults({ rescan: false });
    }
  };

  /** Queue the heads and bodies the index does not have yet, and read them. */
  const indexMore = (entries) => {
    // Only entries with a file behind them. Queueing a draft read its
    // non-existent path, failed, and overwrote the row with the failure: no
    // preview line and "(no recipient)" where the draft's own recipient had
    // been.
    for (const entry of entries) {
      if ((!searched(entry) && needsSearchRead(query, entry)) || needsBodyRead(query, entry)) {
        indexQueue.push(entry);
      }
    }
    pumpIndex();
  };

  /** Read the heads of everything the index does not have yet. */
  const buildIndex = (entries) => {
    indexQueue.length = 0;
    indexNext = 0;
    indexMore(entries);
  };

  /**
   * `relist` is the same query asked again because the folder under it was
   * listed again -- a gap in the watch, mail restored from another device. It
   * is not the reader searching, so the open message, the ticks and the page
   * of results stay where they are.
   */
  const runSearch = async (value, { relist = false } = {}) => {
    searchController?.abort();
    searchController = new AbortController();
    const { signal } = searchController;
    if (!relist) resultOffset = 0;
    queryText = (value ?? '').trim();
    query = parseQuery(queryText);
    const token = ++searchToken;
    lastResultKey = '';
    searchBox = mailbox();
    searchStatus = 'Searching…';
    indexQueue.length = 0;
    indexNext = 0;
    searchEntries = [];
    searchCandidates = [];
    results = [];
    indexedCount = 0;
    unreadableCount = 0;
    headReadNeeded = false;
    bodyNeeded = false;
    const wantsBody = needsBody(query);
    if (!relist) {
      if (frame.classList.contains('reading')) closeReader({ focusRow: false });
      clearSelection();
    }

    if (!searching()) {
      searchStatus = '';
      // A folder whose listing was outdated while the search was open -- a
      // paced sync batch arrived for it -- is listed again before it shows.
      if (!listed.has(mailbox().box)) {
        await loadFolder();
        return;
      }
      renderList();
      return;
    }

    const box = mailbox();
    updateSearchMeta();
    let entries;
    try {
      entries = await box.listAll({
        signal,
        onProgress: (listedSoFar) => {
          if (signal.aborted || token !== searchToken || box !== mailbox()) return;
          searchStatus = tf('Listing {x} messages…', listedSoFar);
          updateSearchMeta();
        },
      });
    } catch (e) {
      if (signal.aborted || token !== searchToken || box !== mailbox()) return;
      searchStatus = 'Search unavailable';
      updateSearchMeta();
      clear(listEl).append(el('div.center', {},
        el('span.center-icon', { html: icon('alert', 28, 1.4) }),
        el('p', {}, `Could not search this folder: ${e?.message ?? e}`)));
      return;
    }
    // A newer query, or another folder, has taken over.
    if (signal.aborted || token !== searchToken || box !== mailbox()) return;
    syncLoadedFolderIds(box.box, entries, true);
    updateNavCounts();
    if (wantsBody) {
      await bodyIndex.load();
      if (signal.aborted || token !== searchToken || box !== mailbox()) return;
    }

    // Everything the index already knows costs nothing to fill in. A row may
    // already exist for one of these -- built by the folder listing before it
    // was ever scrolled to -- and it has to be repainted here: the observer
    // that would otherwise have done it only acts on a message with nothing
    // filled in yet, so the row stayed at '…' with no sender and no preview
    // for as long as it was on screen.
    const candidates = [];
    for (let i = 0; i < entries.length; i++) {
      if (i && i % 500 === 0) {
        await yieldTask();
        if (signal.aborted || token !== searchToken || box !== mailbox()) return;
      }
      const entry = entries[i];
      if (!mayMatchSubject(query, entry)) continue;
      if (wantsBody && entry.path) {
        const cached = bodyIndex.get(entry.name);
        if (cached !== undefined) entry.bodyText = cached;
        else delete entry.bodyUnreadable;
      }
      candidates.push(entry);
      if (entry.from === undefined && hydrate(entry)) repaint(entry);
    }
    searchEntries = entries;
    searchCandidates = candidates;
    searchStatus = '';
    headReadNeeded = needsIndexFor(query, entries);
    bodyNeeded = wantsBody;
    if (relist) {
      // The listing built new entries for the same files. What was open or
      // ticked follows its file to the entry that replaced it, and goes if
      // the file has left the folder.
      const byName = new Map(entries.map((entry) => [entry.name, entry]));
      const follow = (unit) => {
        const now = byName.get(unit.latest.name);
        return !now ? null : now === unit.latest ? unit : resultUnit(now);
      };
      for (const unit of [...selected]) {
        const now = follow(unit);
        if (now === unit) continue;
        selected.delete(unit);
        if (now) selected.add(now);
      }
      if (opened && frame.classList.contains('reading')) {
        const now = follow(opened);
        if (!now) closeReader({ focusRow: false });
        else if (now !== opened) {
          opened.row?.classList.remove('is-open');
          opened.row?.setAttribute('aria-selected', String(selected.has(opened)));
          opened = now;
          if (opened.row) {
            opened.row.classList.add('is-open');
            opened.row.setAttribute('aria-selected', 'true');
          }
          renderMsgActions(now);
        }
      }
    }
    renderResults({ force: true, rescan: false });

    // Subjects come from the filenames, so a subject-only query over named
    // messages is already complete; anything else needs the heads and bodies
    // read.
    if (headReadNeeded || bodyNeeded) buildIndex(candidates);
  };

  const renderList = () => {
    // regroup() carries the selection and the open message across itself.
    regroup();
    releaseResultRows();
    if (!mailbox().messages.length) {
      syncRows([]);
      clear(listEl);
      if (mailbox().hasMore && mailbox().total !== 0) {
        // Moving the loaded page does not empty the dates still behind it.
        // Only a complete catalog can prove those remaining dates are empty.
        const failed = Boolean(mailbox().listError);
        listEl.append(el('div.center', {},
          el('span.center-icon', { html: icon(failed ? 'alert' : 'inbox', 28, 1.4) }),
          el('p', {}, failed ? 'Could not load messages.' : 'No messages left on this page.'),
          el('p.center-note', {}, failed
            ? 'Retry loading the messages in this folder.'
            : 'Load older messages to check the rest of this folder.')),
        buildMoreButton());
        syncSelection();
        scheduleReminders();
        return;
      }
      const EMPTY = {
        sent: ['send', 'Nothing sent yet.',
          'A copy of every message you send is filed here, in your own account.'],
        snoozed: ['clock', 'Nothing snoozed.', 'Snoozed messages return to the inbox at the time you choose.'],
        trash: ['trash', 'Trash is empty.',
          'Messages you move to Trash stay in the server\'s Trash folder until you empty it in your mail provider\'s app or web page.'],
        drafts: ['pencil', 'No drafts.',
          'A message you close before sending is kept here, on this device, until you send or discard it.'],
      };
      if (mailbox().listError) {
        // Nothing is listed because the listing failed. "No mail yet" was a
        // claim about mail this view could not read, with nothing to press,
        // and nothing retried it.
        listEl.append(el('div.center', { role: 'alert' },
          el('span.center-icon', { html: icon('alert', 28, 1.4) }),
          el('p', {}, 'Could not load this folder.'),
          el('p.center-note', {}, String(mailbox().listError?.message ?? mailbox().listError)),
          el('button.btn.btn-small', { type: 'button', onclick: () => refresh() }, 'Retry')));
        syncSelection();
        scheduleReminders();
        return;
      }
      const [iconName, title, note] = EMPTY[folder] ?? (view().custom
        ? ['folder', 'This folder is empty.', 'Messages in this folder on the mail server appear here.']
        : []);
      listEl.append(iconName
        ? el('div.center', {},
          el('span.center-icon', { html: icon(iconName, 28, 1.4) }),
          el('p', {}, title),
          el('p.center-note', {}, note))
        : el('div.center', {},
          el('span.center-icon', { html: icon('inbox', 28, 1.4) }),
          el('p', {}, 'No mail yet.'),
          el('p.center-note', {}, 'Messages delivered to your Puter mailbox appear here. Check back after your first message arrives.')));
      syncSelection();
      scheduleReminders();
      return;
    }

    // Keep existing rows attached during refresh. Even removing and restoring
    // the same nodes loses browser focus and can reset the scroller.
    if (optionsEl.parentNode !== listEl) clear(listEl).append(optionsEl);
    for (const child of [...listEl.children]) {
      if (child !== optionsEl && child !== selectNote) child.remove();
    }
    if (folder === 'trash') listEl.insertBefore(trashNote, optionsEl);
    listEl.append(filterEmpty);
    if (mailbox().hasMore) listEl.append(buildMoreButton());
    applyFilter();
    scheduleReminders();
  };

  const showListLoading = () => {
    clear(listEl).append(loadingPlaceholder('list', 'Loading your messages'));
    meta.classList.remove('loading-delayed');
    meta.textContent = '';
    publishHostState();
  };

  const loadingPages = new Set();
  const buildMoreButton = () => {
    const loading = loadingPages.has(mailbox());
    const more = el('button.btn-more', { type: 'button', disabled: loading, 'aria-busy': String(loading) },
      mailbox().listError ? 'Retry loading messages' : 'Load older messages');
    more.addEventListener('click', async () => {
      const box = mailbox();
      const revision = folderLoadRevision;
      if (loadingPages.has(box)) return;
      const hadFocus = document.activeElement === more;
      loadingPages.add(box);
      more.disabled = true;
      more.setAttribute('aria-busy', 'true');
      try {
        const added = await box.loadMore();
        syncLoadedFolderIds(box.box, box.messages, !box.hasMore && !box.listError);
        updateNavCounts();
        await readHeads(added, {
          active: () => box === mailbox() && revision === folderLoadRevision && !searching(),
        });
      } finally {
        loadingPages.delete(box);
        // The user may have returned while this unabortable SDK call was
        // finishing. Release the replacement control without painting an
        // obsolete page over the new listing or stealing its focus.
        if (box === mailbox() && revision !== folderLoadRevision) {
          const current = listEl.querySelector('.btn-more');
          if (current) {
            current.disabled = false;
            current.setAttribute('aria-busy', 'false');
            current.textContent = t(box.listError ? 'Retry loading messages' : 'Load older messages');
          }
        }
      }
      // The folder can change while the batch is being listed, and so can what
      // is on screen. A search takes the scroller over and lists the whole
      // folder itself, so an older page has no business being appended to it:
      // it arrived as hidden rows, a second "Load older messages" button, and
      // the folder's own empty panel, in the middle of a result set. The page
      // is listed either way, and the folder shows it when the search is
      // cleared.
      if (box !== mailbox() || revision !== folderLoadRevision || searching()) return;
      const previousRows = hadFocus ? new Set(visibleRows()) : null;
      const resumeFocus = () => {
        if (!hadFocus) return;
        const active = document.activeElement;
        if (active && active !== document.body && active !== more) return;
        // Disabling/removing the button can drop focus on the document.
        // Continue at the newly shown rows, or Retry if no rows appeared,
        // unless the user moved to another control while the read was pending.
        const rows = visibleRows();
        const next = rows.findIndex((row) => !previousRows.has(row));
        if (next !== -1) focusRow(next);
        else {
          const retry = listEl.querySelector('.btn-more');
          if (retry) retry.focus();
          else restoreFocus(rows.length - 1);
        }
      };
      if (box.listError) {
        toast(tf('Could not load some messages: {x}', box.listError?.message ?? box.listError), { iconName: 'alert' });
      }
      if (!box.messages.length) {
        renderList();
        resumeFocus();
        return;
      }
      // Searching and returning can replace the button while this request
      // runs. Remove the current control before adding its updated version.
      listEl.querySelectorAll('.btn-more').forEach((button) => button.remove());
      // New rows keep the order the folder lists and stay below the ones already on screen.
      regroup();
      folderOffset = Math.max(0, Math.ceil(units.length / FOLDER_WINDOW_SIZE) - 1) * FOLDER_WINDOW_SIZE;
      syncRows(folderWindow());
      if (optionsEl.parentNode !== listEl) clear(listEl).append(optionsEl);
      listEl.append(filterEmpty);
      if (box.hasMore) listEl.append(buildMoreButton());
      applyFilter();
      scheduleReminders();
      resumeFocus();
    });
    return more;
  };

  // -- message view ---------------------------------------------------------------

  /**
   * The card of the open message. The toolbar's source switch and a star
   * toggled from the list both have to reach it.
   */
  let currentCard = null;
  let readerReady = Promise.resolve();

  const releaseCards = () => {
    stopReminderDwell();
    currentCard?.dispose();
    currentCard = null;
  };
  // The heading and the stack the card goes in.
  let headingEl = null;
  let stackEl = null;
  let readerRevision = 0;
  let showingSource = false;

  const syncCardStars = () => currentCard?.syncStar();

  const closeReader = ({ focusRow = true } = {}) => {
    readerRevision++;
    frame.classList.remove('reading');
    previewEmpty.hidden = false;
    showReaderTools(false);
    readerNav.hidden = true;
    showingSource = false;
    sourceBtn.setAttribute('aria-pressed', 'false');
    releaseCards();
    headingEl = null;
    stackEl = null;
    abortRelatedLookup();
    relatedUi = null;
    resetReplies();
    clear(msgActions);
    clear(msgScroll);
    if (opened?.row) {
      opened.row.classList.remove('is-open');
      opened.row.setAttribute('aria-selected', String(selected.has(opened)));
      if (focusRow) {
        // The row the keyboard comes back to is the list's one tab stop;
        // left on whichever row had it before, Shift+Tab from here jumped to
        // the top of the list.
        for (const row of visibleRows()) row.tabIndex = row === opened.row ? 0 : -1;
        opened.row.focus();
      }
    }
    opened = null;
    publishHostState();
  };

  /**
   * Attachment bytes are embedded in the message normally, or fetched from
   * the desktop host on demand when the message arrived in its slim form.
   */
  const readAttachment = async (attachment) => (typeof attachment.read === 'function'
    ? attachment.read()
    : attachment.bytes());

  const useAttachmentBytes = (attachment, onBytes) => {
    const failed = () => toast(t('Could not decode this attachment.'), { iconName: 'alert' });
    if (typeof attachment.read === 'function') {
      Promise.resolve().then(() => attachment.read()).then((bytes) => {
        try { onBytes(bytes); } catch { failed(); }
      }, failed);
      return;
    }
    try {
      onBytes(attachment.bytes());
    } catch {
      failed();
    }
  };

  /**
   * Save an attachment into the user's own Puter files, through the OS's save
   * dialog. Inside a cloud OS the download folder of the device is the wrong
   * place for a file half the time: the file belongs next to the other files,
   * where the other apps are. The picker writes the bytes itself and rejects
   * when it is dismissed, which is not a failure worth reporting.
   */
  const saveAttachment = async (attachment) => {
    let blob;
    try {
      blob = new Blob([await readAttachment(attachment)], { type: attachment.type });
    } catch {
      toast(t('Could not decode this attachment.'), { iconName: 'alert' });
      return;
    }
    const name = safeFilename(attachment.filename);
    let saved;
    try {
      saved = await ctx.saveToPuter(blob, name);
    } catch {
      return; // dismissed
    }
    toast(tf('Saved {x} to your Puter files.', saved?.name || name), { iconName: 'cloudUpload' });
  };

  /**
   * Save an attachment to a place the user picks in the desktop host's save
   * dialog. The host owns the dialog and the write; a dismissed dialog comes
   * back as `cancelled`, which is not a failure worth reporting.
   */
  const saveAttachmentAs = async (attachment) => {
    const name = safeFilename(attachment.filename);
    let blob;
    try {
      blob = new Blob([await readAttachment(attachment)], { type: attachment.type });
    } catch {
      toast(t('Could not decode this attachment.'), { iconName: 'alert' });
      return;
    }
    let saved;
    try {
      saved = await ctx.saveAttachmentAs(blob, name);
    } catch (e) {
      toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
      return;
    }
    if (!saved || saved.cancelled) return;
    toast(tf('Saved {x}.', saved.name || name), { iconName: 'save' });
  };

  const describeAttachments = (count) => (count === 1
    ? tf('{x} attachment', count)
    : tf('{x} attachments', count));

  /**
   * Save every attachment of the open message into one folder picked in the
   * desktop host's folder dialog: one dialog and one pass for the whole
   * message instead of a dialog (or a download) per file. Existing files are
   * left alone; the host adds " (1)" style suffixes.
   */
  const saveAllAttachmentsAs = async (attachments, button) => {
    if (!ctx.saveAllAttachmentsAs) return;
    if (button) button.disabled = true;
    try {
      const files = [];
      for (const a of attachments) {
        try {
          files.push({
            blob: new Blob([await readAttachment(a)], { type: a.type }),
            name: safeFilename(a.filename),
          });
        } catch {
          toast(t('Could not decode this attachment.'), { iconName: 'alert' });
          return;
        }
      }
      let result;
      try {
        result = await ctx.saveAllAttachmentsAs(files);
      } catch (e) {
        toast(tf('Could not save the attachments: {x}', e?.message ?? e), { iconName: 'alert' });
        return;
      }
      if (!result || result.cancelled) return;
      const folder = result.folder || '';
      const saved = Number(result.saved) || 0;
      const failed = Number(result.failed) || 0;
      if (!saved) {
        toast(tf('Could not save {x}: {x}', describeAttachments(saved + failed || attachments.length),
          result.error || t('The desktop request failed.')), { iconName: 'alert' });
        return;
      }
      if (failed) {
        toast(tf('Saved {x} to {x}. {x} could not be saved.',
          describeAttachments(saved), folder, describeAttachments(failed)), { iconName: 'alert' });
        return;
      }
      toast(tf('Saved {x} to {x}.', describeAttachments(saved), folder), { iconName: 'save' });
    } finally {
      if (button) button.disabled = false;
    }
  };

  const downloadBlob = (blob, name) => {
    const url = URL.createObjectURL(blob);
    const a = el('a', { href: url, download: name });
    document.body.append(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
  };

  /**
   * Which attachments the reader can show rather than only hand over: the
   * image types every browser draws. SVG is left out on purpose -- it is a
   * document that can carry script, and although an <img> would not run it,
   * a file that is not what it looks like is not one to open in place. A
   * very large image is a download, not a preview.
   */
  const PREVIEW_TYPES = /^image\/(png|jpe?g|gif|webp|bmp|avif)$/i;
  const PREVIEW_MAX_BYTES = 15 * 1024 * 1024;
  const previewable = (attachment) => PREVIEW_TYPES.test(attachment.type)
    && attachment.size <= PREVIEW_MAX_BYTES;

  /**
   * Show an image attachment in a dialog of its own, with the download beside
   * it. A photo sent by mail is looked at far more often than it is filed,
   * and downloading it to find out what it was is the long way round. The
   * bytes are decoded here and only here, into a blob URL that goes when the
   * dialog does.
   */
  const previewAttachment = (attachment) => {
    const name = safeFilename(attachment.filename);
    useAttachmentBytes(attachment, (bytes) => {
      const url = URL.createObjectURL(new Blob([bytes], { type: attachment.type }));
      let modal;
      const image = el('img.preview-image', {
        src: url, alt: name,
        // A file that claims to be an image and is not draws nothing; say so
        // rather than leaving an empty dialog.
        onerror: () => {
          image.replaceWith(el('p.preview-failed', {}, 'This file could not be shown as an image.'));
        },
      });
      const content = el('div.preview', {},
        el('div.preview-stage', {}, image),
        el('div.preview-actions', {},
          el('span.preview-size', {}, formatSize(attachment.size)),
          el('span.spacer'),
          ctx.saveToPuter && el('button.btn', {
            type: 'button', onclick: () => saveAttachment(attachment),
          }, el('span.btn-icon', { html: icon('cloudUpload', 15) }), 'Save to Puter'),
          ctx.saveAttachmentAs && el('button.btn', {
            type: 'button', onclick: () => saveAttachmentAs(attachment),
          }, el('span.btn-icon', { html: icon('save', 15) }), 'Save as…'),
          el('button.btn.btn-primary', {
            type: 'button', onclick: () => downloadAttachment(attachment),
          }, el('span.btn-icon', { html: icon('download', 15) }), 'Download'),
        ),
      );
      modal = openModal({
        title: name,
        content,
        onClose: () => URL.revokeObjectURL(url),
      });
      modal.panel.classList.add('preview-panel');
    });
  };

  const downloadAttachment = (attachment) => {
    useAttachmentBytes(attachment, (bytes) => {
      // The name the message chose is a label, not a path, and not a place to
      // hide a right-to-left override that makes .exe read as .pdf.
      downloadBlob(new Blob([bytes], { type: attachment.type }),
        safeFilename(attachment.filename));
    });
  };

  /**
   * The sender's address onto the clipboard. It is on screen beside the name,
   * in angle brackets, and selecting exactly the part between them with a
   * pointer is the fiddly thing it has always been. Where the clipboard is
   * not available -- an insecure context, or a browser that asks first and
   * was told no -- the toast says so rather than claiming a copy that did not
   * happen.
   */
  const copyAddress = async (card) => {
    const email = card.data?.from?.email;
    if (!email) return;
    try {
      await navigator.clipboard.writeText(email);
      toast(tf('Copied {x}.', email), { iconName: 'copy' });
    } catch {
      toast(t('Could not copy to the clipboard.'), { iconName: 'alert' });
    }
  };

  /**
   * Right-click actions inside a message's content: copy the selected text,
   * open or copy links, and save or copy images. The desktop host turns off
   * WebView2's built-in menu, so the reader draws its own -- the same menu
   * component the compose dialog uses.
   */
  const IMAGE_EXTENSIONS = {
    'image/png': 'png',
    'image/jpeg': 'jpg',
    'image/jpg': 'jpg',
    'image/gif': 'gif',
    'image/webp': 'webp',
    'image/bmp': 'bmp',
    'image/avif': 'avif',
    'image/svg+xml': 'svg',
    'image/x-icon': 'ico',
    'image/vnd.microsoft.icon': 'ico',
  };

  const mediaType = (type) => String(type || '').split(';')[0].trim().toLowerCase();

  const extensionForImage = (type) => {
    const media = mediaType(type);
    if (Object.prototype.hasOwnProperty.call(IMAGE_EXTENSIONS, media)) return IMAGE_EXTENSIONS[media];
    const sub = media.startsWith('image/') ? media.slice(6).replace(/[^a-z0-9]/g, '') : '';
    return sub || 'png';
  };

  /**
   * The name a saved image gets. A filename from the message keeps its own
   * extension; one without an extension gets the one its type calls for, and
   * an unknown remote type stays extensionless for the host to complete from
   * the response's Content-Type.
   */
  const imageFilename = (suggested, type, fallback = 'image') => {
    const raw = String(suggested || '').trim();
    const cleaned = raw ? safeFilename(raw) : '';
    const base = cleaned && cleaned !== 'attachment' ? cleaned : fallback;
    if (/\.[a-z0-9]{1,8}$/i.test(base)) return base;
    return mediaType(type).startsWith('image/') ? `${base}.${extensionForImage(type)}` : base;
  };

  const filenameFromUrl = (value) => {
    try {
      const name = new URL(value).pathname.split('/').filter(Boolean).pop() || '';
      return decodeURIComponent(name);
    } catch {
      return '';
    }
  };

  const dataUrlType = (value) => {
    const match = /^data:([^;,]*)/i.exec(String(value || ''));
    return mediaType(match?.[1] || '');
  };

  const blobFromDataUrl = (value) => {
    const match = /^data:([^;,]*)(;base64)?,([\s\S]*)$/i.exec(String(value || ''));
    if (!match) return null;
    const type = mediaType(match[1] || 'text/plain');
    try {
      const bytes = match[2]
        ? base64ToBytes(decodeURIComponent(match[3]).replace(/\s+/g, ''))
        : new TextEncoder().encode(decodeURIComponent(match[3]));
      return new Blob([bytes], { type });
    } catch {
      return null;
    }
  };

  const copyTextToClipboard = async (text, message) => {
    try {
      await navigator.clipboard.writeText(text);
      toast(t(message), { iconName: 'copy' });
    } catch {
      toast(t('Could not copy to the clipboard.'), { iconName: 'alert' });
    }
  };

  const openExternalLink = (href) => {
    const url = /^https?:\/\//i.test(href) ? href : '';
    if (!url) return;
    try {
      window.open(url, '_blank', 'noopener,noreferrer');
    } catch { /* the host decides what a web link opens in */ }
  };

  /**
   * Put a downloaded image into the user's chosen file. On the desktop the
   * host shows its own save dialog, the same one attachments use; in a plain
   * browser it becomes a download.
   */
  const saveBlobToUser = async (blob, name) => {
    if (!ctx.saveAttachmentAs) {
      try {
        downloadBlob(blob, name);
      } catch (e) {
        toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
      }
      return;
    }
    let saved;
    try {
      saved = await ctx.saveAttachmentAs(blob, name);
    } catch (e) {
      toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
      return;
    }
    if (!saved || saved.cancelled) return;
    toast(tf('Saved {x}.', saved.name || name), { iconName: 'save' });
  };

  const asPngBlob = (blob) => {
    if (mediaType(blob.type) === 'image/png') return Promise.resolve(blob);
    // Windows Chromium only puts PNG on the clipboard as an image, so other
    // formats are redrawn on a canvas and encoded as PNG first.
    return new Promise((resolve, reject) => {
      const url = URL.createObjectURL(blob);
      const image = new Image();
      image.onload = () => {
        URL.revokeObjectURL(url);
        try {
          const canvas = document.createElement('canvas');
          canvas.width = image.naturalWidth || image.width;
          canvas.height = image.naturalHeight || image.height;
          if (!canvas.width || !canvas.height) throw new Error('The image has no size.');
          const context = canvas.getContext('2d');
          if (!context) throw new Error('The image could not be drawn.');
          context.drawImage(image, 0, 0);
          canvas.toBlob((png) => {
            if (png) resolve(png);
            else reject(new Error('The image could not be encoded.'));
          }, 'image/png');
        } catch (error) {
          reject(error);
        }
      };
      image.onerror = () => {
        URL.revokeObjectURL(url);
        reject(new Error('The image could not be decoded.'));
      };
      image.src = url;
    });
  };

  const copyImageBlob = async (blob) => {
    try {
      if (!navigator.clipboard?.write || typeof ClipboardItem === 'undefined') {
        throw new Error('Clipboard images are not supported.');
      }
      const png = await asPngBlob(blob);
      await navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]);
      toast(t('Copied image.'), { iconName: 'image' });
    } catch {
      toast(t('Could not copy the image.'), { iconName: 'alert' });
    }
  };

  const readRemoteImage = async (url) => {
    if (hostAvailable()) {
      const answer = await hostRequest('image.read-url', { url });
      return new Blob([base64ToBytes(answer?.data || '')], { type: answer?.type || '' });
    }
    const response = await fetch(url, { credentials: 'omit', referrerPolicy: 'no-referrer' });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    return response.blob();
  };

  const saveImageAs = async (src, name) => {
    if (/^data:/i.test(src)) {
      const blob = blobFromDataUrl(src);
      if (!blob) {
        toast(t('Could not decode this attachment.'), { iconName: 'alert' });
        return;
      }
      await saveBlobToUser(blob, imageFilename(name, blob.type));
      return;
    }
    const url = /^https?:\/\//i.test(src) ? src : '';
    if (!url) return;
    if (hostAvailable()) {
      let saved;
      try {
        saved = await hostRequest('image.save-url', { url, name });
      } catch (e) {
        toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
        return;
      }
      if (!saved || saved.cancelled) return;
      toast(tf('Saved {x}.', saved.name || name), { iconName: 'save' });
      return;
    }
    try {
      const response = await fetch(url, { credentials: 'omit', referrerPolicy: 'no-referrer' });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const blob = await response.blob();
      downloadBlob(blob, imageFilename(name, blob.type));
    } catch (e) {
      toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
    }
  };

  const copyImage = async (src) => {
    try {
      let blob;
      if (/^data:/i.test(src)) {
        blob = blobFromDataUrl(src);
        if (!blob) throw new Error('The image could not be decoded.');
      } else if (/^https?:\/\//i.test(src)) {
        blob = await readRemoteImage(src);
      } else {
        return;
      }
      await copyImageBlob(blob);
    } catch {
      toast(t('Could not copy the image.'), { iconName: 'alert' });
    }
  };

  /**
   * The headers of a message that say who it is from and to, laid out as a
   * table: what the reader wants when the sender's name is not enough, and
   * View source is too much. Encoded words are decoded, so a name written as
   * `=?UTF-8?B?...?=` reads as the name; everything else is shown as it came,
   * because a Message-ID or a Reply-To is exactly the thing being checked.
   */
  const showDetails = (card) => {
    const { headers, attachments } = card.data;
    const decoded = (name) => (headers.get(name) ? decodeWords(headers.get(name)) : '');
    const date = new Date(headers.get('date') || '');
    const rows = [
      ['From', decoded('from')],
      ['Reply-To', decoded('reply-to')],
      ['To', decoded('to')],
      ['Cc', decoded('cc')],
      ['Date', Number.isNaN(date.valueOf()) ? headers.get('date') || '' : formatFullDate(date)],
      ['Subject', decoded('subject')],
      ['Message-ID', headers.get('message-id') || ''],
      ['In-Reply-To', headers.get('in-reply-to') || ''],
      ['List', decoded('list-id')],
      ['Attachments', attachments.length
        ? attachments.map((a) => `${safeFilename(a.filename)} (${formatSize(a.size)})`).join(', ')
        : ''],
    ].filter(([, value]) => value);
    const modal = openModal({
      title: 'Message details',
      content: el('dl.details', {}, rows.map(([name, value]) => [
        el('dt.details-name', {}, name),
        el('dd.details-value', {}, raw(value)),
      ])),
    });
    modal.panel.classList.add('details-panel');
    return modal;
  };

  /**
   * The message as it arrived, as a file: the same bytes View source shows,
   * under the subject's name with `.eml` on the end, which every mail client
   * opens. On the desktop the host writes the cached original straight to the
   * chosen path; elsewhere the bytes come from the message view.
   */
  const downloadMessage = async (card) => {
    const { raw: source, subject } = card.data;
    const base = safeFilename(subject || 'message').replace(/\.eml$/i, '') || 'message';
    const name = `${base}.eml`;
    if (ctx.saveOriginalMessage && card.message?.path) {
      let saved;
      try {
        saved = await ctx.saveOriginalMessage(card.message.path, name);
      } catch (e) {
        toast(tf('Could not save {x}: {x}', name, e?.message ?? e), { iconName: 'alert' });
        return;
      }
      if (!saved || saved.cancelled) return;
      toast(tf('Saved {x}.', saved.name || name), { iconName: 'save' });
      return;
    }
    try {
      downloadBlob(new Blob([source], { type: 'message/rfc822' }), name);
    } catch {
      toast(t('Could not download this message.'), { iconName: 'alert' });
    }
  };

  /**
   * A message body, built node by node from the segments the linkifier
   * returns. No mail-derived string is ever assigned to innerHTML: a URL
   * becomes an anchor, an address becomes the same compose the Reply button
   * uses, and everything else stays a text node.
   */
  const linkNodes = (text) => linkify(text).map((segment) => {
    if (segment.text !== undefined) return document.createTextNode(segment.text);

    if (segment.email) {
      const prefill = { to: segment.email, ...segment.prefill };
      return ctx.onCompose
        ? el('button.msg-link', {
          type: 'button',
          'data-email': segment.email,
          title: tf('Write to {x}', segment.email),
          onclick: () => compose(prefill),
        }, raw(segment.label))
        : el('a.msg-link', {
          href: `mailto:${segment.email}`,
          title: tf('Write to {x}', segment.email),
        }, raw(segment.label));
    }

    const anchor = el('a.msg-link', {
      href: segment.url,
      target: '_blank',
      rel: 'noopener noreferrer',
    }, raw(segment.label));
    // Hover and focus both show where it actually goes.
    anchor.title = segment.url;

    // Mail is where phishing arrives. When the host as written is not the
    // host the browser would connect to -- a homograph, or userinfo in
    // front of the real host -- say so next to the link.
    if (!segment.mismatch) return anchor;
    return el('span.msg-link-pair', {}, anchor, el('span.msg-link-host', {
      title: tf('This link goes to {x}', segment.host),
    }, raw(` (${segment.host})`)));
  });

  /**
   * A "to" or "cc" line in an open message's header: the people by name, the
   * way the rows name them, with the header as it was written held in the
   * tooltip for anyone who wants the addresses. The reader's own address
   * reads as "me", so a message to three people says who the other two are
   * rather than repeating an address they own. A header that names nobody
   * this parser can read is shown as it came.
   */
  const peopleLine = (label, value) => {
    if (!value || (Array.isArray(value) && !value.length)) return null;
    // List headers already contain parsed recipients; the full body carries
    // the original header text. Both should paint the same visible names.
    const parsed = Array.isArray(value) ? value : parseAddressList(value);
    const original = Array.isArray(value) ? value.map(person => person.email
      ? `${person.name || person.email} <${person.email}>` : person.name).join(', ') : value;
    const people = parsed.map((person) => {
      if (ownAddresses.has((person.email || '').toLowerCase())) return t('me');
      return person.name || person.email;
    }).filter(Boolean);
    const shown = isZh() ? t(label === 'to' ? 'To' : 'Cc') : label;
    const line = el('div.msg-to', {},
      raw(isZh()
        ? `${shown} ${people.length ? people.join('、') : original}`
        : `${label} ${people.length ? people.join(', ') : original}`));
    line.title = isZh() ? `${shown}：${original}` : `${label}: ${original}`;
    return line;
  };

  /**
   * The way off a mailing list, beside the sender of a message that names one
   * in `List-Unsubscribe`. Most of what a newsletter offers for this is a
   * link buried at the foot of its HTML, which the plain text view flattens
   * and the sanitizer may well have disarmed -- and the header is what the
   * list actually honours.
   *
   * A `mailto:` becomes a message from this app, prefilled and shown before
   * it goes, so the user sees exactly what is sent and from where; failing
   * that a URL is opened as an ordinary link, in a new tab, with the host said
   * in the tooltip. Nothing is posted on the user's behalf: a one-click POST
   * from the browser would be an opaque request whose outcome could not be
   * reported, to a host the header chose.
   */
  const unsubscribeControl = (data) => {
    const ways = data?.unsubscribe;
    if (!ways || (!ways.mailto && !ways.url)) return null;
    if (ways.mailto && ctx.onCompose) {
      return el('button.msg-unsubscribe', {
        type: 'button',
        title: tf('Write to {x} to unsubscribe', ways.mailto.to),
        onclick: () => compose({
          kind: 'unsubscribe',
          to: ways.mailto.to,
          subject: ways.mailto.subject || t('Unsubscribe'),
          body: ways.mailto.body,
        }),
      }, 'Unsubscribe');
    }
    const href = ways.url ?? `mailto:${ways.mailto.to}`;
    let host = '';
    try {
      host = new URL(href).host;
    } catch {}
    return el('a.msg-unsubscribe', {
      href,
      target: '_blank',
      rel: 'noopener noreferrer',
      title: ways.url ? tf('Unsubscribe at {x}', host) : tf('Write to {x} to unsubscribe', ways.mailto.to),
    }, 'Unsubscribe');
  };

  /**
   * A message with attachments is mostly base64, and putting the whole raw
   * source into a pre-wrapped text node made WebView2 lay out a document tens
   * of thousands of lines tall -- the UI froze the moment View source opened.
   * The inspector shows a bounded prefix instead; the full bytes stay one
   * click away through Download original (.eml).
   */
  const SOURCE_PREVIEW_BYTES = 128 * 1024;

  /**
   * One message in the reader.
   */
  const messageCard = (message, onRead = () => {}) => {
    // The star is a sibling of the header content, not a child of a control.
    const head = el('div.msg-meta.msg-item-head');
    const full = el('div.msg-full');
    const node = el('div.msg-item', {}, head, full);

    let reading = null; // the read in flight, so two clicks make one read
    let repaintBody = () => {};
    let frameObserver = null;
    let contentMenu = null;
    let paintHtmlForTheme = () => {};
    let stopThemeWatch = () => {};

    const star = el('button.star-btn', {
      type: 'button',
      html: icon('star', 18),
      onclick: () => {
        starState.toggle(message.name);
        card.syncStar();
        for (const other of message.units ?? []) if (other.row) updateRow(other);
        updateNavCounts();
        if (folder === 'starred' || searching()) refreshList();
      },
    });

    // Who wrote this one. Until the file has been read this is what the row
    // knew, and '…' after that -- the same placeholder the row shows at the
    // same moment.
    const sender = () => {
      const person = card.data?.from ?? message.from ?? { name: '…', email: '' };
      // The reader's own message reads as "me", as it does in the rows and
      // on the "to" line. The composer sends from the bare address, with no
      // display name.
      const mine = ownAddresses.has((person.email || '').toLowerCase());
      return { person, mine, name: mine ? t('me') : (person.name || person.email || t('(unknown sender)')) };
    };

    const which = () => tf('the message from {x}, {x}', sender().name, formatWhen(message));

    const card = {
      message,
      node,
      open: false,
      disposed: false,
      data: null,
      // Told when the file has been read. The reader points this at its reply
      // block so a read that lands still counts.
      onRead,
      syncStar: () => syncStarBtn(star, starState.isStarred(message.name), which()),
      syncReplied: () => {
        const badge = head.querySelector('.msg-replied');
        if (badge) badge.hidden = !isRepliedMessage(message);
      },
      paint: () => repaintBody(),
      prepareSource: () => Promise.resolve(),
    };

    stopThemeWatch = onThemeChange(() => {
      if (!card.disposed) paintHtmlForTheme();
    });

    /**
     * What else can be done with this message, beside its date. Reply, Reply
     * all and Forward live in the reader's top row; this menu holds the
     * actions that are about the message as a file.
     */
    const moreMenu = () => {
      const anchor = el('span.menu-anchor');
      const button = el('button.icon-btn.msg-more', {
        type: 'button', html: icon('more', 18),
        'aria-label': tf('More actions for {x}', which()),
        title: 'More',
      });
      anchor.append(button);
      attachMenu(button, () => [
        card.data?.from?.email && {
          label: 'Copy sender\'s address', icon: 'copy', onSelect: () => copyAddress(card),
        },
        { label: 'Show details', icon: 'info', onSelect: () => showDetails(card) },
        { label: 'Download original (.eml)', icon: 'fileDown', onSelect: () => downloadMessage(card) },
      ]);
      return anchor;
    };

    const renderHead = () => {
      const { person, mine, name } = sender();
      const hadKeyboard = head.contains(document.activeElement);
      clear(head);
      append(head, [
        // The disc is the reader's own, from their address, rather than an M.
        el('span.avatar', {
          'aria-hidden': 'true',
          style: { '--hue': hueFor(person.email || person.name || '') },
        }, initialFor(mine ? person.email : name)),
        el('div.msg-who', {},
          el('div.msg-from', {},
            el('span.msg-from-name', {}, raw(name)),
            card.data && person.email && person.email !== name
              && el('span.msg-from-email', {}, raw(`<${person.email}>`)),
            card.data && unsubscribeControl(card.data),
          ),
          card.data && [
            peopleLine('to', card.data.to ?? message.to),
            peopleLine('cc', card.data.cc),
          ].filter(Boolean),
        ),
        el('div.msg-side', {},
          !OUTGOING.has(message.box) && el('span.msg-replied', {
            hidden: !isRepliedMessage(message),
          },
          el('span.msg-replied-icon', { html: icon('reply', 14, 2.2) }),
          el('span', {}, 'Replied')),
          // formatFullDate() answers '' for a Date header that will not parse,
          // so fall back to what the row shows -- which knows about the file's
          // own timestamp.
          el('time.msg-date', {}, card.data
            ? formatFullDate(card.data.date ?? message.date) || formatWhen(message)
            : formatWhen(message)),
          card.data ? moreMenu()
            : el('span.msg-more-placeholder', { 'aria-hidden': 'true' }),
        ),
      ]);
      head.append(star);
      card.syncStar();
      card.syncReplied();
      if (hadKeyboard) {
        // Keep the keyboard on a control in the head if the redraw took it.
        const focusable = head.querySelector('.msg-more, .msg-unsubscribe, .star-btn');
        if (focusable && document.activeElement === document.body) focusable.focus({ preventScroll: true });
      }
    };

    // -- the message itself, once its file has been read ----------------------

    const build = (source) => {
      const { head: rawHead, body } = splitMessage(source);
      const headers = parseHeaders(rawHead);
      // Kept as it is, empty included: it is what a reply and a forward are
      // built on, and a placeholder written here went out as a subject line
      // reading "Re: (no subject)". Where it is shown, it is shown as one.
      const subject = decodeWords(headers.get('subject') || '') || message.subject || '';
      const from = parseAddress(headers.get('from') || '');
      const date = new Date(headers.get('date') || '');
      // The markup first, because the attachment list needs it: a part the
      // HTML shows by `cid:` is layout rather than a file. Given it, the list
      // does not walk the message again looking for the same part.
      const html = extractHtml(body, headers);
      const readPart = typeof ctx.fs?.readPart === 'function' && message.path
        ? (part) => ctx.fs.readPart(message.path, part)
        : null;
      const attachments = listAttachments(body, headers, 0, referencedCids(html), readPart);
      const invites = listCalendarInvites(body, headers);
      const text = extractBodyText(body, headers).text;
      // Kept as it is, empty included, for the same reason the subject above
      // is: a reply and a forward are built on it. A photo sent from a phone
      // with nothing typed under it is a message with no text, and the note
      // the reader shows in its place went out inside the answer to it, as
      // `> (no text content)`. Where it is shown, it is shown as one.

      card.data = {
        raw: source, headers, subject, from, date, attachments, text, html,
        to: headers.get('to') ? decodeWords(headers.get('to')) : '',
        // Who else it went to. The header shows it once the message is open;
        // Reply all also answers these recipients, not only the sender.
        cc: headers.get('cc') ? decodeWords(headers.get('cc')) : '',
        // The way out of the list this came from, if it names one. Mail the
        // user sent names none, whatever its headers say.
        unsubscribe: OUTGOING.has(message.box) ? null : parseListUnsubscribe(headers.get('list-unsubscribe')),
      };

      const bodyPre = el('pre.msg-body');
      const sourceNote = el('div.msg-source-note', { hidden: true });
      // The desktop host serves the message in a slim form with attachment
      // payloads left out. The inspector therefore fetches the first bytes of
      // the original file when it is first shown, and keeps that prefix.
      const hostOriginal = typeof ctx.fs?.readView === 'function'
        && typeof ctx.fs?.read === 'function' && message.path;
      let slimSourcePreview = null;
      let originalSourcePreview = null;
      let sourceLoading = null;
      let sourceLoadFailed = false;
      const previewBytes = (bytes, total) => {
        const truncated = total > SOURCE_PREVIEW_BYTES;
        const cut = bytes.length > SOURCE_PREVIEW_BYTES
          ? bytes.subarray(0, SOURCE_PREVIEW_BYTES) : bytes;
        let preview = decodeBytes(cut);
        // A cut through a multi-byte character leaves one replacement mark at
        // the end; the notice already says the rest is omitted.
        if (truncated && preview.endsWith('\uFFFD')) preview = preview.slice(0, -1);
        return { text: preview, truncated, total };
      };
      const slimPreview = () => {
        if (!slimSourcePreview) {
          const bytes = source instanceof Uint8Array ? source : new TextEncoder().encode(String(source));
          slimSourcePreview = previewBytes(bytes, bytes.length);
        }
        return slimSourcePreview;
      };
      const currentSourcePreview = () => {
        if (originalSourcePreview) return originalSourcePreview;
        if (hostOriginal && !sourceLoadFailed) return null;
        return slimPreview();
      };
      const loadSourcePreview = () => {
        if (originalSourcePreview || !hostOriginal || sourceLoadFailed) {
          return Promise.resolve(currentSourcePreview());
        }
        if (sourceLoading) return sourceLoading;
        sourceLoading = (async () => {
          try {
            const blob = await ctx.fs.read(message.path, { byte_count: SOURCE_PREVIEW_BYTES });
            const bytes = new Uint8Array(await blob.arrayBuffer());
            const total = Math.max(Number(message.size) || 0, bytes.length);
            originalSourcePreview = previewBytes(bytes, total);
          } catch {
            sourceLoadFailed = true;
          } finally {
            sourceLoading = null;
          }
          return currentSourcePreview();
        })();
        return sourceLoading;
      };
      card.prepareSource = loadSourcePreview;
      const paintSourceNote = (preview) => {
        clear(sourceNote);
        sourceNote.hidden = !preview?.truncated;
        if (sourceNote.hidden) return;
        append(sourceNote, [
          el('span.msg-source-note-text', {},
            tf('Showing the first {x} of this {x} message. The rest is omitted from this preview.',
              formatSize(SOURCE_PREVIEW_BYTES), formatSize(preview.total))),
          el('button.btn.btn-small.msg-source-download', {
            type: 'button', onclick: () => downloadMessage(card),
          }, el('span.btn-icon', { html: icon('fileDown', 14) }), 'Download original (.eml)'),
        ]);
      };

      // -- the HTML view ------------------------------------------------------
      //
      // A message written as HTML is read the way the sender laid it out. It
      // renders in an iframe without allow-scripts: no mail script can run.
      // allow-same-origin is there only so the parent can measure the frame and
      // let the message grow into the reading pane instead of scrolling inside a
      // fixed box; scripts stay blocked, and the markup is sanitized first
      // anyway. Remote images load directly, as they do in a desktop mail client.

      // Both of these walk the whole message, and inline images are looked up
      // lazily the first time the sanitizer resolves a `cid:` reference.
      let inline = null;
      const dataUrls = new Map();
      // Inline parts carry the filename the sender gave them; the menu offers
      // it as the default name when that image is saved.
      const inlineNames = new Map();
      const inlineLoading = new Set();
      let inlineRefresh = false;
      const refreshInlineHtml = () => {
        if (inlineRefresh) return;
        inlineRefresh = true;
        Promise.resolve().then(() => {
          inlineRefresh = false;
          if (!card.disposed && !showingSource) renderHtml();
        });
      };
      // An inline image arrived with the message, so it is not remote content:
      // cid: references become data: URLs from the part they name. A part left
      // out of the slim copy is fetched on demand and the HTML repainted when
      // its bytes arrive.
      const resolveCid = (cid) => {
        if (!dataUrls.has(cid)) {
          inline ??= listInlineParts(body, headers, 0, readPart);
          const part = inline.find((item) => item.cid === cid);
          if (!part) {
            dataUrls.set(cid, null);
          } else if (typeof part.read === 'function') {
            if (!inlineLoading.has(cid)) {
              inlineLoading.add(cid);
              Promise.resolve().then(() => part.read()).then((raw) => {
                const bytes = raw instanceof Uint8Array ? raw : new Uint8Array(raw ?? []);
                const type = inlineImageType(part.type, bytes, part.filename);
                const url = type ? `data:${type};base64,${bytesToBase64(bytes)}` : null;
                dataUrls.set(cid, url);
                if (url) inlineNames.set(url, part.filename || '');
                if (type) refreshInlineHtml();
              }).catch(() => {
                dataUrls.set(cid, null);
              }).finally(() => {
                inlineLoading.delete(cid);
              });
            }
            return null;
          } else {
            try {
              const bytes = part.bytes();
              const type = inlineImageType(part.type, bytes, part.filename);
              const url = type ? `data:${type};base64,${bytesToBase64(bytes)}` : null;
              dataUrls.set(cid, url);
              if (url) inlineNames.set(url, part.filename || '');
            } catch {
              dataUrls.set(cid, null);
            }
          }
        }
        return dataUrls.get(cid);
      };

      const htmlWrap = el('div.msg-html', { hidden: true });

      const frameDocument = (safe, dark) => [
        '<!doctype html><html><head><meta charset="utf-8">',
        // Scripts, forms, plugins and extra stylesheets stay blocked; images
        // load directly.
        '<meta http-equiv="Content-Security-Policy" content="',
        "default-src 'none'; base-uri 'none'; form-action 'none'; ",
        "style-src 'unsafe-inline'; ",
        'img-src data: https: http:',
        '">',
        '<meta name="referrer" content="no-referrer">',
        '<style>',
        // The frame shares the workspace's surface instead of painting its
        // own: the used colour scheme matches the page's, so a transparent
        // body lets the card show through. Mail that sets its own colours is
        // mapped onto the dark canvas by adaptHtmlForDark; uncoloured mail
        // simply takes the workspace's ink.
        dark
          ? 'html{color-scheme:dark;background:transparent}'
          : 'html{color-scheme:light;background:transparent}',
        dark
          ? 'body{margin:0;padding:0;background:transparent;color:#e3e3e3;'
          : 'body{margin:0;padding:0;background:transparent;color:#1f1f1f;',
        'font:14px/1.5 Roboto,-apple-system,"Segoe UI",Arial,sans-serif;',
        // A wide table scrolls inside the frame rather than dragging the page
        // sideways; the frame's height follows the content, so this does not
        // add a vertical scrollbar.
        'overflow-x:auto;overflow-y:hidden;overflow-wrap:break-word}',
        'img{max-width:100%;height:auto}',
        'table{max-width:100%}',
        dark ? 'a{color:#a8c7fa}' : 'a{color:#0b57d0}',
        // A link the sanitizer took the href off -- a javascript: URL, or a
        // relative one with nothing to resolve against -- is text now, and
        // should not go on looking like something to click. The message's own
        // inline colour is overridden on purpose: it was written for a link.
        'a:not([href]){color:inherit!important;text-decoration:none!important;cursor:inherit}',
        '</style></head><body>',
        dark ? adaptHtmlForDark(safe) : safe,
        '</body></html>',
      ].join('');

      const fitFrame = (box) => {
        const doc = box.contentDocument;
        if (!doc) return;
        const root = doc.documentElement;
        const body = doc.body;
        const height = Math.max(
          root?.scrollHeight ?? 0,
          body?.scrollHeight ?? 0,
          body?.offsetHeight ?? 0,
        );
        if (height > 0 && box.style.height !== `${height}px`) box.style.height = `${height}px`;
      };

      const openContentMenu = (event, { doc, root, isHtml, frame = null }) => {
        event.preventDefault();
        event.stopPropagation?.();
        const target = event.target && typeof event.target.closest === 'function'
          ? event.target
          : event.target?.parentElement ?? null;
        const selection = doc.getSelection?.();
        const anchor = selection?.anchorNode ?? null;
        // A selection is only the message's when it started inside this
        // surface; text selected elsewhere on the page is not what was
        // right-clicked.
        const selected = selection && (!root || !anchor || root.contains(anchor))
          ? selection.toString() : '';
        const link = target?.closest?.('a[href]');
        const href = (link?.getAttribute('href') || '').trim();
        const webLink = /^https?:\/\//i.test(href);
        const mailLink = /^mailto:/i.test(href);
        // An email written out in a plain-text message is a compose button
        // rather than a mailto link when the host can write mail, so its
        // address is kept where the menu can still copy it.
        const emailButton = !isHtml ? target?.closest?.('button.msg-link[data-email]') : null;
        const email = (emailButton?.getAttribute('data-email') || '').trim();
        const image = isHtml ? target?.closest?.('img') : null;
        const src = (image?.getAttribute('src') || '').trim();
        const dataImage = /^data:image\//i.test(src);
        const remoteImage = /^https?:\/\//i.test(src);

        const entries = [];
        const addGroup = (items) => {
          const present = items.filter(Boolean);
          if (!present.length) return;
          if (entries.length) entries.push({ separator: true });
          entries.push(...present);
        };

        addGroup([
          Boolean(selected) && {
            label: 'Copy', icon: 'copy',
            onSelect: () => { copyTextToClipboard(selected, 'Copied.'); },
          },
        ]);
        addGroup([
          webLink && {
            label: 'Open link', icon: 'link',
            onSelect: () => openExternalLink(href),
          },
          (webLink || mailLink) && {
            label: 'Copy link address', icon: 'link',
            onSelect: () => { copyTextToClipboard(href, 'Copied link address.'); },
          },
          email && {
            label: 'Copy email address', icon: 'mail',
            onSelect: () => { copyTextToClipboard(email, 'Copied email address.'); },
          },
        ]);
        if (dataImage || remoteImage) {
          let name;
          if (dataImage) {
            name = imageFilename(inlineNames.get(src) || '', dataUrlType(src));
          } else {
            const fromUrl = filenameFromUrl(src);
            if (fromUrl && /\.[a-z0-9]{1,8}$/i.test(fromUrl)) name = safeFilename(fromUrl);
            else {
              const ext = /\.(png|jpe?g|gif|webp|bmp|avif|svg|ico)(?:$|[?#])/i.exec(src)?.[1]?.toLowerCase() || '';
              name = imageFilename(fromUrl, ext ? `image/${ext === 'jpg' ? 'jpeg' : ext}` : '');
            }
          }
          addGroup([
            {
              label: 'Save image as…', icon: 'save',
              onSelect: () => { saveImageAs(src, name); },
            },
            {
              label: 'Copy image', icon: 'image',
              onSelect: () => { copyImage(src); },
            },
            remoteImage && {
              label: 'Copy image address', icon: 'link',
              onSelect: () => { copyTextToClipboard(src, 'Copied image address.'); },
            },
          ]);
        }
        addGroup([
          {
            label: 'Select all', icon: 'check',
            onSelect: () => {
              if (!root) return;
              try {
                if (doc !== document) doc.defaultView?.focus?.();
                const range = doc.createRange();
                range.selectNodeContents(root);
                const current = doc.getSelection?.();
                current?.removeAllRanges?.();
                current?.addRange?.(range);
              } catch { /* the frame went away with nothing left to select */ }
            },
          },
        ]);

        // A contextmenu inside a frame reports viewport coordinates local to that
        // frame, while the menu is fixed to this document's viewport.
        const frameBox = frame?.getBoundingClientRect?.();
        contentMenu?.close();
        contentMenu = openContextMenu(entries, {
          x: (event.clientX ?? 0) + (frameBox?.left ?? 0),
          y: (event.clientY ?? 0) + (frameBox?.top ?? 0),
          container: document.body,
          label: 'Message body',
          onClose: () => { contentMenu = null; },
        });
      };

      const renderHtml = () => {
        contentMenu?.close();
        contentMenu = null;
        frameObserver?.disconnect();
        frameObserver = null;
        clear(htmlWrap);
        const safe = sanitizeHtml(html, { resolveCid });

        // Built with setAttribute rather than the element helper so the sandbox
        // is exactly this and nothing else.
        const box = document.createElement('iframe');
        box.className = 'msg-frame';
        box.setAttribute('title', subject || t('(no subject)'));
        // allow-popups is what lets a link open; allow-popups-to-escape-sandbox
        // means the page it opens is an ordinary tab rather than a crippled
        // one. allow-same-origin only lets the parent measure the document;
        // allow-scripts is deliberately absent, so mail scripts cannot run.
        box.setAttribute('sandbox', 'allow-popups allow-popups-to-escape-sandbox allow-same-origin');
        box.setAttribute('referrerpolicy', 'no-referrer');
        box.addEventListener('load', () => {
          fitFrame(box);
          const doc = box.contentDocument;
          if (doc) {
            doc.addEventListener('contextmenu', (event) => {
              if (!card.disposed) {
                openContentMenu(event, {
                  doc, root: doc.body || doc.documentElement, isHtml: true, frame: box,
                });
              }
            });
            // The menu lives in the parent document, so a press inside the
            // frame never reaches its outside-press listener.
            doc.addEventListener('pointerdown', () => {
              contentMenu?.close();
            }, true);
          }
          const target = doc?.documentElement;
          if (!target || typeof ResizeObserver === 'undefined') return;
          frameObserver?.disconnect();
          frameObserver = new ResizeObserver(() => fitFrame(box));
          frameObserver.observe(target);
          if (doc.body && doc.body !== target) frameObserver.observe(doc.body);
        });
        box.srcdoc = frameDocument(safe, isDarkTheme());
        htmlWrap.append(box);
      };

      let htmlThemeStale = false;
      paintHtmlForTheme = () => {
        if (!html) return;
        if (showingSource) {
          htmlThemeStale = true;
          return;
        }
        htmlThemeStale = false;
        renderHtml();
      };

      repaintBody = () => {
        const formatted = Boolean(html);
        if (htmlThemeStale && !showingSource) {
          htmlThemeStale = false;
          renderHtml();
        }
        bodyPre.hidden = formatted && !showingSource;
        htmlWrap.hidden = !formatted || showingSource;
        clear(bodyPre);
        // The source view stays raw and unlinkified: it is there to show what
        // actually arrived.
        if (showingSource) {
          const preview = currentSourcePreview();
          if (preview) {
            bodyPre.append(document.createTextNode(preview.text));
            paintSourceNote(preview);
          } else {
            paintSourceNote(null);
            bodyPre.append(document.createTextNode(t('Loading message')));
          }
        } else {
          paintSourceNote(null);
          // The note that stands in for a message with nothing in it. Said
          // here, where it is read, rather than in `text`, which is what an
          // answer to this message quotes.
          append(bodyPre, linkNodes(text || (invites.length ? '' : t(EMPTY_BODY))));
        }
        bodyPre.classList.toggle('msg-source', showingSource);
      };

      bodyPre.addEventListener('contextmenu', (event) => {
        if (!card.disposed) openContentMenu(event, { doc: document, root: bodyPre, isHtml: false });
      });
      if (html) renderHtml();

      // Mail the user sent is not checked against anyone's claim.
      const notice = OUTGOING.has(message.box) ? null : senderNotice(parseSenderAuth(headers));

      clear(full);
      append(full, [
        // First, and an alert, so it is read before anything the message says.
        notice && el(`div.msg-sender-check.is-${notice.level}`, { role: 'alert' },
          el('span.msg-sender-check-icon', { html: icon('alert', 16) }),
          el('span.msg-sender-check-text', {}, notice.text)),
        invites.map((event) => calendarCard(event, downloadAttachment)),
        attachments.length > 0 && el('div.msg-attachments', {
          role: 'group',
          'aria-label': describeAttachments(attachments.length),
        }, [
          ctx.saveAllAttachmentsAs && el('div.msg-attachments-head', {},
            el('span.msg-attachments-title', {}, describeAttachments(attachments.length)),
            el('button.btn.btn-small.msg-attachments-saveall', {
              type: 'button',
              onclick: (event) => saveAllAttachmentsAs(attachments, event.currentTarget),
            }, el('span.btn-icon', { html: icon('save', 14) }), 'Save all as…'),
          ),
          ...attachments.map((a) => {
            // Shown and downloaded under the same defused name, so what the reader
            // reads is what lands in their downloads folder.
            const name = safeFilename(a.filename);
            // An image opens in place, with the download inside the preview;
            // everything else downloads, which is all there is to do with it.
            const preview = previewable(a);
            const download = el('button.attachment', {
              type: 'button',
              title: preview ? tf('Preview {x}', name) : tf('Download {x}', name),
              onclick: () => (preview ? previewAttachment(a) : downloadAttachment(a)),
            },
              el('span.attachment-icon', { html: icon(preview ? 'image' : 'paperclip', 14) }),
              el('span.attachment-name', {}, raw(name)),
              el('span.attachment-size', {}, formatSize(a.size)),
              el('span.attachment-dl', { html: icon(preview ? 'eye' : 'download', 14) }),
            );
            const actions = [];
            // The other place a file can go inside a cloud OS: the user's own
            // Puter files, the way the compose dialog can attach from them.
            if (ctx.saveToPuter) {
              actions.push(el('button.attachment-action.attachment-save', {
                type: 'button', html: icon('cloudUpload', 15),
                title: tf('Save {x} to your Puter files', name),
                'aria-label': tf('Save {x} to your Puter files', name),
                onclick: () => saveAttachment(a),
              }));
            }
            // On the desktop the file can go anywhere on the computer, not
            // only into the download folder.
            if (ctx.saveAttachmentAs) {
              actions.push(el('button.attachment-action.attachment-save-as', {
                type: 'button',
                title: tf('Save {x} as…', name),
                'aria-label': tf('Save {x} as…', name),
                onclick: () => saveAttachmentAs(a),
              },
                el('span.attachment-action-icon', { html: icon('save', 14) }),
                'Save as…',
              ));
            }
            if (!actions.length) return download;
            return el('span.attachment-group', {}, download, actions);
          }),
        ]),
        sourceNote,
        bodyPre,
        htmlWrap,
      ]);
      repaintBody();
      // The header shows more once the file has been read: the full date, the
      // sender's address, and who else it went to.
      renderHead();
    };

    const load = () => {
      if (card.disposed) return Promise.resolve(null);
      if (reading) return reading;
      clear(full).append(loadingPlaceholder('body', 'Loading message'));
      reading = (async () => {
        let source;
        try {
          const blob = await messageReads.read(message.path);
          if (card.disposed) return null;
          source = new Uint8Array(await blob.arrayBuffer());
          if (card.disposed) return null;
        } catch (e) {
          if (card.disposed) return null;
          // Left null before the button below is built, so the click it is
          // waiting for starts a read rather than handing back this one.
          reading = null;
          clear(full).append(el('div.center', {},
            el('span.center-icon', { html: icon('alert', 28, 1.4) }),
            el('p', {}, tf('Could not read this message: {x}', e?.message ?? e)),
            el('button.btn.btn-small', { type: 'button', onclick: () => load() }, 'Try again'),
          ));
          return null;
        }
        build(source);
        card.onRead();
        return card.data;
      })();
      return reading;
    };

    card.expand = () => {
      if (card.disposed) return Promise.resolve(null);
      card.open = true;
      node.classList.add('is-open');
      full.hidden = false;
      renderHead();
      return load();
    };

    card.dispose = () => {
      card.disposed = true;
      stopThemeWatch();
      stopThemeWatch = () => {};
      contentMenu?.close();
      contentMenu = null;
      frameObserver?.disconnect();
      frameObserver = null;
      paintHtmlForTheme = () => {};
      card.data = null;
      card.onRead = () => {};
      repaintBody = () => {};
      card.prepareSource = () => Promise.resolve();
      reading = null;
      clear(full);
      node.remove();
    };
    renderHead();
    return card;
  };

  /**
   * What answering one message means: who a reply goes to, the quote it
   * carries, and the headers that point at the message it answers. Built for
   * the open message.
   */
  const answersFor = (card) => {
    const {
      headers, subject, from, date, text, html, raw, attachments,
    } = card.data;
    const when = formatFullDate(date);

    // What the user may not be replied to as: their own addresses on the
    // sending domains, removed from every reply-all.
    const own = [...ownAddresses];

    // A reply points at the message it answers and carries the chain it
    // belongs to, so the recipient's client can show the exchange as a thread.
    const messageId = parseMessageId(headers);
    const chain = parseReferences(headers);
    const replyHeaders = {
      inReplyTo: messageId,
      references: messageId ? [...chain, messageId] : chain,
    };
    const readPart = typeof ctx.fs?.readPart === 'function' && card.message?.path
      ? (part) => ctx.fs.readPart(card.message.path, part)
      : null;

    const attribution = `${when ? `On ${when}, ` : ''}`
      + `${from.name || from.email || 'unknown sender'} wrote:`;
    const quoted = `\n\n${attribution}\n`
      + text.split('\n').map((line) => `> ${line}`).join('\n');

    // A message written in HTML is quoted as HTML, reply or forward, with the
    // inline image parts handed over alongside it so the answer carries them
    // too. An image part that cannot be recovered is removed from the quote
    // instead of flattening the whole message to text.
    const richQuote = () => {
      if (!html) return null;
      let quotedHtml = cleanQuoteHtml(html);
      if (!quotedHtml) return null;
      const refs = inlineImageCids(quotedHtml);
      const slots = [];
      const missing = new Set();
      if (refs.size) {
        const { body } = splitMessage(raw ?? '');
        const parts = new Map(listInlineParts(body, headers, 0, readPart).map((part) => [part.cid, part]));
        for (const cid of refs) {
          const part = parts.get(cid);
          if (!part) { missing.add(cid); continue; }
          if (typeof part.read === 'function') {
            slots.push({ cid, part });
            continue;
          }
          try {
            const bytes = part.bytes();
            const type = inlineImageType(part.type, bytes, part.filename);
            if (!isRasterImageType(type)) { missing.add(cid); continue; }
            slots.push({
              cid,
              entry: {
                cid,
                filename: part.filename || 'image',
                type,
                bytes,
                read: async () => bytes,
              },
            });
          } catch {
            missing.add(cid);
          }
        }
      }
      const finish = () => {
        let result = quotedHtml;
        if (missing.size) {
          result = withoutInlineImages(result, missing);
          if (!result.replace(/<[^>]*>/g, '').trim() && !/<img\b/i.test(result)) {
            return null;
          }
        }
        return {
          html: result,
          inlineImages: slots.map((slot) => slot.entry).filter(Boolean),
        };
      };
      const pending = slots.filter((slot) => slot.part);
      if (!pending.length) return finish();
      return Promise.all(pending.map(async (slot) => {
        try {
          const raw = await slot.part.read();
          const bytes = raw instanceof Uint8Array ? raw : new Uint8Array(raw ?? []);
          const type = inlineImageType(slot.part.type, bytes, slot.part.filename);
          if (!isRasterImageType(type)) {
            missing.add(slot.cid);
            return;
          }
          slot.entry = {
            cid: slot.cid,
            filename: slot.part.filename || 'image',
            type,
            bytes,
            read: async () => bytes,
          };
        } catch {
          missing.add(slot.cid);
        }
      })).then(finish);
    };

    const repliedId = !OUTGOING.has(card.message?.box) ? card.message?.name ?? '' : '';

    const reply = (all) => {
      const { to: recipients, cc } = replyRecipients(headers, own, { all });
      const send = (rich) => compose({
        kind: all ? 'replyAll' : 'reply',
        to: recipients.join(', '),
        cc: cc.join(', '),
        subject: replySubject(subject),
        ...(rich
          ? {
            html: replyQuoteHtml(attribution, rich.html),
            inlineImages: rich.inlineImages,
          }
          : { body: quoted }),
        repliedId,
        ...replyHeaders,
      });
      const rich = richQuote();
      if (rich && typeof rich.then === 'function') rich.then(send, () => send(null));
      else send(rich);
    };

    const forward = () => {
      const block = forwardBlock({
        from: decodeWords(headers.get('from') || '') || from.email,
        date: when,
        subject,
        to: decodeWords(headers.get('to') || ''),
        cc: decodeWords(headers.get('cc') || ''),
      });
      const send = (rich) => compose({
        kind: 'forward',
        to: '',
        subject: forwardSubject(subject),
        ...(rich
          ? {
            html: `${textToHtml(`${block}\n`)}${rich.html}`,
            inlineImages: rich.inlineImages,
          }
          : { body: `\n\n${block}\n\n${text}` }),
        // The bytes are already decoded here, so the forward carries the
        // original files rather than losing them.
        attachments: attachments.map((attachment) => ({
          filename: attachment.filename,
          type: attachment.type,
          size: attachment.size,
          read: () => readAttachment(attachment),
        })),
      });
      const rich = richQuote();
      if (rich && typeof rich.then === 'function') rich.then(send, () => send(null));
      else send(rich);
    };

    // Reply all is always offered for an open message: it answers the sender
    // and every original recipient (To and Cc), even when that happens to be
    // the same set Reply would use.
    return {
      reply: () => reply(false),
      replyAll: () => reply(true),
      forward,
    };
  };

  /**
   * Reply, Reply all and Forward in the top row of the reader, answering the
   * open message.
   */
  const buildReplies = (node, card) => {
    if (!ctx.onCompose || !card?.data) return;
    const answers = answersFor(card);
    replyActions = answers;
    publishHostState();

    const actionBtn = (label, iconName, onclick) => el('button.btn.btn-small.msg-reply-btn', {
      type: 'button', title: label, 'aria-label': label, onclick,
    }, el('span.btn-icon', { html: icon(iconName, 15) }), el('span.btn-label', {}, label));

    clear(node);
    append(node, [
      actionBtn('Reply', 'reply', answers.reply),
      actionBtn('Reply all', 'replyAll', answers.replyAll),
      actionBtn('Forward', 'forward', answers.forward),
    ]);
    node.hidden = false;
  };

  /**
   * Open one message in the reader: its subject, then its card. The body is
   * read before the reply buttons are built, so they answer the message on
   * screen.
   */
  function openMessage(unit, options = {}) {
    const key = relatedKey(unit.latest);
    if (options.related === true) {
      pendingRelated = { open: true, key, entry: options.entry ?? null };
    } else if (options.related === false) {
      relatedNavId++;
      pendingRelated = { open: false, key };
    } else {
      relatedNavId++;
      pendingRelated = { key };
    }
    readerReady = renderMessage(unit);
    return readerReady;
  }

  async function renderMessage(unit) {
    if (searching()) {
      const at = results.indexOf(unit.latest);
      if (at >= 0 && Math.floor(at / RESULT_PAGE_SIZE) * RESULT_PAGE_SIZE !== resultOffset) {
        resultOffset = Math.floor(at / RESULT_PAGE_SIZE) * RESULT_PAGE_SIZE;
        renderResults({ force: true });
      }
    }
    const revision = ++readerRevision;
    const relatedFor = relatedKey(unit.latest);
    applyRelatedRequest(relatedFor, pendingRelated);
    pendingRelated = null;
    const changed = opened !== unit;
    // The card already on screen for this message, when the same one is
    // opened again (a re-listing, a flag change).
    const kept = !changed && currentCard?.message.path === unit.latest.path && stackEl?.isConnected
      ? currentCard : null;
    if (changed && opened?.row) {
      opened.row.classList.remove('is-open');
      opened.row.setAttribute('aria-selected', String(selected.has(opened)));
    }
    opened = unit;
    if (unit.row) {
      unit.row.classList.add('is-open');
      unit.row.setAttribute('aria-selected', 'true');
    }
    frame.classList.add('reading');
    previewEmpty.hidden = true;
    if (changed && unit.row?.isConnected && !unit.row.hidden) {
      unit.row.scrollIntoView?.({ block: 'nearest' });
    }
    if (!kept) {
      releaseCards();
      showingSource = false;
      sourceBtn.setAttribute('aria-pressed', 'false');
      showReaderTools(false);
    }
    renderMsgActions(unit);
    syncReaderNav();
    resetReplies();
    publishHostState();

    const message = unit.latest;
    if (isUnread(message)) {
      readState.markRead(message.name);
      updateRow(unit);
      updateMeta();
      // updateMeta() ends at the meta line during a search -- a search's line
      // is about the results, not the folder -- so what was just read has to
      // be counted out of the inbox badge and the tab title here, or a result
      // opened from a search left both saying it was still unread.
      updateNavCounts();
    }

    const subject = unitSubject(unit) || t('(no subject)');
    if (!kept) {
      headingEl = el('h2.msg-subject', { tabindex: -1 }, raw(subject));
      const relatedToggle = el('button.msg-related-toggle', {
        type: 'button',
        html: icon('related', 18),
        'aria-label': 'Related messages',
        title: 'Related messages',
        'aria-expanded': 'false',
        'aria-controls': 'msg-related-panel',
        onclick: () => toggleRelated(),
      });
      const relatedBadge = el('span.msg-related-badge', { hidden: true });
      relatedToggle.append(relatedBadge);
      const relatedPanel = el('section.msg-related-panel', {
        id: 'msg-related-panel',
        'aria-label': 'Related messages',
        hidden: true,
      });
      relatedUi = {
        key: relatedKey(message),
        toggle: relatedToggle,
        badge: relatedBadge,
        panel: relatedPanel,
      };
      stackEl = el('div.msg-thread');
      clear(msgScroll).append(el('article.message', {},
        el('div.msg-title-row', {}, headingEl, relatedToggle),
        relatedPanel,
        stackEl));
    } else if (headingEl) {
      headingEl.textContent = subject;
    }
    syncRelatedUi(unit);
    if (relatedOpen && relatedOpenKey === relatedFor && !relatedEntry && !relatedLoading) {
      startRelatedLookup(unit);
    }

    /**
     * Reply, Reply all and Forward cannot be built until the message has been
     * read. A read that failed and was tried again is one the reply buttons
     * may still be waiting on, which is why the card says when it has read
     * rather than only being waited on once.
     */
    const readyReplies = () => {
      if (opened !== unit || revision !== readerRevision) return;
      if (!replyBar.firstChild) buildReplies(replyBar, currentCard);
      syncReminderDwell();
    };

    if (kept) {
      kept.onRead = readyReplies;
    } else {
      currentCard = messageCard(message, readyReplies);
      stackEl.append(currentCard.node);
      msgScroll.scrollTop = 0;
      headingEl.focus({ preventScroll: true });
    }

    await currentCard.expand();
    if (opened !== unit || revision !== readerRevision) return; // another reader request won
    showReaderTools(true);
    readyReplies();
    syncReminderDwell();
  }

  // -- related messages -----------------------------------------------------------

  function relatedAbortError() {
    const error = new Error('Aborted');
    error.name = 'AbortError';
    return error;
  }

  function abortRelatedLookup() {
    relatedLookupId++;
    if (relatedAbort) {
      relatedAbort.abort();
      relatedAbort = null;
    }
    relatedLoading = false;
  }

  /** Drop cached results (and, when asked, parsed headers) after mail changes. */
  function forgetRelated(prefix = '') {
    relatedConversations.clear();
    if (!prefix) {
      relatedMetaCache.clear();
      return;
    }
    for (const path of [...relatedMetaCache.keys()]) {
      if (path === prefix || path.startsWith(`${prefix}/`)) relatedMetaCache.delete(path);
    }
  }

  function applyRelatedRequest(key, request) {
    if (request?.open === true) {
      const entry = request.entry ?? relatedConversations.get(key) ?? null;
      if (relatedOpenKey === key && relatedOpen && (entry ? relatedEntry === entry : relatedLoading)) {
        if (entry) relatedEntry = entry;
        return;
      }
      abortRelatedLookup();
      relatedOpenKey = key;
      relatedOpen = true;
      relatedEntry = entry;
      return;
    }
    if (request?.open === false) {
      if (relatedOpenKey === key && !relatedOpen) return;
      abortRelatedLookup();
      relatedOpenKey = key;
      relatedOpen = false;
      relatedEntry = relatedConversations.get(key) ?? null;
      return;
    }
    if (key === relatedOpenKey) return;
    const openEntry = relatedOpen ? relatedEntry : null;
    if (openEntry?.keys?.has(key)) {
      relatedOpenKey = key;
      relatedEntry = openEntry;
      return;
    }
    abortRelatedLookup();
    relatedOpenKey = key;
    relatedOpen = false;
    relatedEntry = relatedConversations.get(key) ?? null;
  }

  async function relatedRecordFor(message) {
    if (message.box === 'drafts') return draftRelatedRecord(message);
    const path = message.path;
    let pending = path ? relatedMetaCache.get(path) : null;
    if (!pending) {
      pending = readRelatedMeta(messageReads, message);
      if (path) relatedMetaCache.set(path, pending);
    }
    const base = await pending;
    if (base.unreadable && path && relatedMetaCache.get(path) === pending) {
      relatedMetaCache.delete(path);
    }
    return {
      ...base,
      key: relatedKey(message),
      box: message.box,
      name: message.name,
      path: message.path ?? base.path ?? null,
      day: message.day ?? base.day ?? null,
      size: message.size ?? base.size,
      modified: message.modified ?? base.modified,
      subject: base.subject || message.subject || '',
      from: base.from && (base.from.name || base.from.email)
        ? base.from : (message.from ?? base.from ?? null),
      to: base.to?.length ? base.to : (message.to ?? base.to ?? []),
      snippet: base.snippet || message.snippet || '',
      message,
    };
  }

  function relatedFallbackRecord(message) {
    if (message.box === 'drafts') return draftRelatedRecord(message);
    const parsed = message.date ? new Date(message.date) : null;
    const date = parsed && !Number.isNaN(parsed.valueOf()) ? parsed : null;
    return {
      key: relatedKey(message),
      box: message.box,
      name: message.name,
      path: message.path ?? null,
      day: message.day ?? null,
      size: message.size,
      modified: message.modified,
      subject: message.subject ?? '',
      from: message.from ?? null,
      to: message.to ?? [],
      cc: [],
      snippet: message.snippet ?? '',
      date,
      timestamp: date ? date.valueOf() : 0,
      orderKey: messageOrder(message),
      messageId: '',
      references: [],
      draft: null,
      message,
      unreadable: true,
    };
  }

  async function relatedRecordsFor(messages, signal) {
    const records = new Array(messages.length);
    let next = 0;
    const worker = async () => {
      for (;;) {
        if (signal?.aborted) throw relatedAbortError();
        const index = next++;
        if (index >= messages.length) return;
        records[index] = await relatedRecordFor(messages[index]);
        if (signal?.aborted) throw relatedAbortError();
      }
    };
    await Promise.all(
      Array.from({ length: Math.min(RELATED_CONCURRENCY, messages.length) }, worker),
    );
    return records;
  }

  async function loadRelatedConversation(message, signal) {
    let incomplete = false;
    const records = [await relatedRecordFor(message)];
    const scanIds = Object.keys(boxes).filter((id) => {
      const box = boxes[id];
      return box && box.box !== 'trash' && box.box !== 'starred' && box.box !== 'drafts';
    });
    const results = await Promise.allSettled(scanIds.map(async (id) => {
      const entries = await boxes[id].listAll({ signal });
      if (signal?.aborted) throw relatedAbortError();
      return entries;
    }));
    if (signal?.aborted) throw relatedAbortError();
    const candidates = [];
    results.forEach((result) => {
      if (result.status === 'fulfilled') candidates.push(...result.value);
      else if (result.reason?.name !== 'AbortError') incomplete = true;
    });
    records.push(...await relatedRecordsFor(candidates, signal));
    if (draftsBox) {
      try {
        const drafts = await draftsBox.open();
        if (signal?.aborted) throw relatedAbortError();
        records.push(...drafts.map((draft) => draftRelatedRecord(draft)));
      } catch (error) {
        if (signal?.aborted || error?.name === 'AbortError') throw relatedAbortError();
        incomplete = true;
      }
    }
    if (signal?.aborted) throw relatedAbortError();
    const items = findRelated(records[0], records, { ownAddresses: [...ownAddresses] });
    return { items, keys: new Set(items.map((item) => item.key)), incomplete };
  }

  function startRelatedLookup(unit) {
    if (!unit || !frame.isConnected) return;
    const message = unit.latest;
    const key = relatedKey(message);
    abortRelatedLookup();
    const token = ++relatedLookupId;
    const controller = new AbortController();
    relatedAbort = controller;
    relatedOpenKey = key;
    relatedOpen = true;
    relatedEntry = null;
    relatedLoading = true;
    syncRelatedUi(unit);
    (async () => {
      let entry;
      try {
        entry = await loadRelatedConversation(message, controller.signal);
      } catch (error) {
        if (controller.signal.aborted || token !== relatedLookupId) return;
        const fallback = relatedFallbackRecord(message);
        entry = {
          items: findRelated(fallback, [fallback], { ownAddresses: [...ownAddresses] }),
          keys: new Set([fallback.key]),
          incomplete: true,
        };
      }
      if (controller.signal.aborted || token !== relatedLookupId) return;
      relatedAbort = null;
      relatedLoading = false;
      if (!entry.incomplete) {
        for (const item of entry.items) relatedConversations.set(item.key, entry);
      }
      const current = opened;
      if (current && relatedKey(current.latest) === key) {
        relatedOpenKey = key;
        relatedEntry = entry;
        syncRelatedUi(current);
      }
    })();
  }

  function toggleRelated() {
    const unit = opened;
    if (!unit || !relatedUi) return;
    const key = relatedKey(unit.latest);
    if (relatedOpenKey !== key) {
      relatedOpenKey = key;
      relatedOpen = false;
      relatedEntry = relatedConversations.get(key) ?? null;
      relatedLoading = false;
    }
    if (relatedOpen) {
      relatedOpen = false;
      abortRelatedLookup();
      relatedEntry = relatedConversations.get(key) ?? null;
      syncRelatedUi(unit);
      return;
    }
    relatedOpen = true;
    relatedOpenKey = key;
    const cached = relatedConversations.get(key);
    if (cached && !cached.incomplete) {
      relatedEntry = cached;
      relatedLoading = false;
      syncRelatedUi(unit);
      return;
    }
    startRelatedLookup(unit);
  }

  function closeRelated({ focusToggle = false } = {}) {
    if (!relatedOpen) return;
    relatedOpen = false;
    abortRelatedLookup();
    const unit = opened;
    if (unit && relatedUi?.key === relatedKey(unit.latest)) {
      relatedEntry = relatedConversations.get(relatedKey(unit.latest)) ?? null;
      syncRelatedUi(unit);
      if (focusToggle && relatedUi.toggle?.isConnected) {
        relatedUi.toggle.focus({ preventScroll: true });
      }
    }
  }

  function syncRelatedUi(unit) {
    if (!unit || !relatedUi) return;
    const key = relatedKey(unit.latest);
    if (relatedUi.key !== key) return;
    const open = relatedOpen && relatedOpenKey === key;
    const count = relatedEntry?.items?.length ?? 0;
    const many = count > 1;
    relatedUi.badge.hidden = !many;
    if (many) relatedUi.badge.textContent = String(count);
    const label = many ? tf('Related messages ({x})', count) : t('Related messages');
    relatedUi.toggle.setAttribute('aria-label', label);
    relatedUi.toggle.title = label;
    relatedUi.toggle.setAttribute('aria-expanded', String(open));
    relatedUi.panel.hidden = !open;
    if (!open) {
      clear(relatedUi.panel);
      return;
    }
    renderRelatedPanel(relatedUi.panel, unit);
  }

  function renderRelatedPanel(panel, unit) {
    const key = relatedKey(unit.latest);
    const entry = relatedEntry;
    const loading = !entry;
    const head = el('div.msg-related-head', {},
      el('span.msg-related-title', {},
        raw(loading ? t('Related messages') : tf('Related messages · {x}', entry.items.length))));
    const collapse = el('button.msg-related-collapse', {
      type: 'button',
      onclick: () => closeRelated({ focusToggle: true }),
    });
    collapse.textContent = `${t('Collapse')} ×`;
    head.append(collapse);
    const children = [head];
    if (loading) {
      children.push(el('p.msg-related-note', { role: 'status', 'aria-live': 'polite' },
        t('Finding related messages…')));
    } else {
      const list = el('div.msg-related-list');
      for (const item of entry.items) list.append(relatedRow(item, key, entry));
      children.push(list);
      if (entry.items.length <= 1) {
        children.push(el('p.msg-related-note', {}, t('No other related messages.')));
      }
      if (entry.incomplete) {
        children.push(el('p.msg-related-note', {}, t('Could not check all folders.')));
      }
    }
    clear(panel);
    append(panel, children);
  }

  function relatedPersonLabel(person) {
    if (!person) return '';
    const email = String(person.email || '').trim().toLowerCase();
    if (email && ownAddresses.has(email)) return t('me');
    return person.name || person.email || '';
  }

  function relatedFolderLabel(box) {
    if (box === 'inbox') return t('Inbox');
    if (box === 'sent') return t('Sent');
    if (box === 'drafts') return t('Drafts');
    if (box === 'snoozed') return t('Snoozed');
    if (box === 'trash') return t('Trash');
    const custom = CUSTOM_FOLDERS.find((folder) => folder.box === box);
    return custom?.label ?? t('Inbox');
  }

  function relatedRow(item, currentKey, entry) {
    const isCurrent = item.key === currentKey;
    const unread = isUnread(item);
    const senderLabel = item.box === 'drafts'
      ? t('me')
      : (relatedPersonLabel(item.from) || t('(unknown sender)'));
    const recipients = Array.isArray(item.to) ? item.to : [];
    let recipientLabel = '';
    if (recipients.length) {
      recipientLabel = relatedPersonLabel(recipients[0]) || recipients[0]?.email || '';
      if (recipients.length > 1) recipientLabel += ` +${recipients.length - 1}`;
    }
    if (!recipientLabel) recipientLabel = t('(no recipient)');
    const tags = el('span.msg-related-tags');
    if (isCurrent) {
      tags.append(el('span.msg-related-tag.msg-related-tag-current', {}, raw(t('Current'))));
    }
    if (item.relation === 'reply') {
      tags.append(el('span.msg-related-tag.msg-related-tag-relation', {}, t('Reply')));
    } else if (item.relation === 'forward') {
      tags.append(el('span.msg-related-tag.msg-related-tag-relation', {}, t('Forward')));
    } else if (item.relation === 'sameSubject') {
      tags.append(el('span.msg-related-tag.msg-related-tag-relation', {}, t('Same subject')));
    }
    tags.append(el('span.msg-related-tag.msg-related-tag-folder', {}, raw(relatedFolderLabel(item.box))));
    const date = item.date instanceof Date ? item.date : (item.date ? new Date(item.date) : null);
    const dateText = formatFullDate(date) || formatWhen(item);
    const top = el('span.msg-related-top', {},
      unread && el('span.msg-related-dot', { 'aria-hidden': 'true' }),
      unread && el('span.sr-only', {}, t('Unread')),
      el('span.msg-related-route', {},
        el('span.msg-related-sender', {}, raw(senderLabel)),
        el('span.msg-related-arrow', { 'aria-hidden': 'true' }, ' → '),
        el('span.msg-related-recipient', {}, raw(recipientLabel))),
      tags,
      dateText && el('span.msg-related-date', {}, raw(dateText)));
    const subject = item.subject?.trim() || t('(no subject)');
    const snippet = item.snippet?.trim() || t('(no text content)');
    return el(`button.msg-related-row${isCurrent ? '.is-current' : ''}${unread ? '.unread' : ''}`, {
      type: 'button',
      'aria-current': isCurrent ? 'true' : null,
      dataset: { box: item.box ?? '', key: item.key ?? '' },
      onclick: () => onRelatedRowClick(item, entry),
    },
      top,
      el('span.msg-related-subject', {}, raw(subject)),
      el('span.msg-related-snippet', {}, raw(snippet)));
  }

  function relatedMessageFromRecord(item) {
    if (item.message) return item.message;
    if (!item.path || !item.name || !item.box) return null;
    return {
      path: item.path,
      name: item.name,
      box: item.box,
      day: item.day ?? null,
      size: item.size,
      modified: item.modified,
      subject: item.subject ?? '',
      from: item.from ?? undefined,
      to: item.to ?? undefined,
      snippet: item.snippet ?? '',
    };
  }

  async function navigateRelated(item, entry) {
    const token = ++relatedNavId;
    if (searching()) {
      searchInput.value = '';
      clearTimeout(searchTimer);
      await runSearch('');
      if (token !== relatedNavId || !frame.isConnected) return;
    }
    const target = viewForBox(item.box);
    if (!target) return;
    if (folder !== target.id) {
      const loading = setFolder(target.id, { relatedNav: true });
      if (!listed.has(target.box)) await loading;
      if (token !== relatedNavId || !frame.isConnected || folder !== target.id) return;
    }
    if (token !== relatedNavId || !frame.isConnected) return;
    const unitFor = () => units.find((unit) =>
      unit.latest?.box === item.box && unit.latest?.name === item.name) ?? null;
    let targetUnit = unitFor();
    if (!targetUnit) {
      const box = mailbox();
      const inBox = () => box.messages.some((message) =>
        message.box === item.box && message.name === item.name);
      let found = inBox();
      while (!found && box.hasMore && !box.listError) {
        const before = box.messages.length;
        const added = await box.loadMore();
        if (token !== relatedNavId || !frame.isConnected
          || folder !== target.id || box !== mailbox()) return;
        found = inBox();
        if (!found && !added?.length && box.messages.length === before) break;
      }
      if (found) {
        syncLoadedFolderIds(box.box, box.messages, !box.hasMore && !box.listError);
        updateNavCounts();
        const matching = folder === 'starred'
          ? box.messages.filter((message) => starState.isStarred(message.name))
          : box.messages;
        const at = matching.findIndex((message) =>
          message.box === item.box && message.name === item.name);
        if (at >= 0) {
          const offset = Math.floor(at / FOLDER_WINDOW_SIZE) * FOLDER_WINDOW_SIZE;
          if (offset !== folderOffset) {
            clearSelection();
            folderOffset = offset;
          }
        }
        renderList();
        if (token !== relatedNavId || !frame.isConnected || folder !== target.id) return;
        targetUnit = unitFor();
      }
    }
    if (targetUnit && !targetUnit.row) {
      const matching = folder === 'starred'
        ? units.filter((unit) => unitStarred(unit))
        : units;
      const at = matching.indexOf(targetUnit);
      if (at >= 0) {
        const offset = Math.floor(at / FOLDER_WINDOW_SIZE) * FOLDER_WINDOW_SIZE;
        if (offset !== folderOffset) {
          clearSelection();
          folderOffset = offset;
        }
        applyFilter();
      }
    }
    if (!targetUnit) {
      const message = relatedMessageFromRecord(item);
      if (!message) return;
      targetUnit = track(makeRow(message));
    }
    openMessage(targetUnit, { related: true, entry });
  }

  function onRelatedRowClick(item, entry) {
    const current = opened;
    if (!current || item.key === relatedKey(current.latest)) return;
    if (item.box === 'drafts') {
      if (item.draft) compose(null, { draft: item.draft });
      return;
    }
    navigateRelated(item, entry).catch(() => {});
  }

  document.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape' || event.defaultPrevented || !relatedOpen) return;
    if (!frame.isConnected) return;
    if (document.querySelector('.modal-root:not([hidden])') || document.querySelector('.menu')) return;
    event.preventDefault();
    closeRelated({ focusToggle: true });
  }, listening);

  sourceBtn.onclick = async () => {
    showingSource = !showingSource;
    sourceBtn.setAttribute('aria-pressed', String(showingSource));
    const card = currentCard;
    if (!card || !showingSource) {
      card?.paint();
      return;
    }
    card.paint();
    await card.prepareSource?.();
    if (currentCard !== card || card.disposed || !showingSource) return;
    card.paint();
  };

  searchInput.addEventListener('search', () => {
    // The native clear button fires this; the query has to follow the field.
    clearTimeout(searchTimer);
    runSearch(searchInput.value);
  });

  searchInput.addEventListener('keydown', (e) => {
    // Escape empties the field. Chrome and Safari do that themselves for a
    // type=search input; Firefox draws no clear button and does nothing on
    // Escape, so a search there could only be undone by selecting the text
    // and deleting it. Doing it here makes the behaviour the same everywhere,
    // and there is nothing left for the browser to clear afterwards.
    if (e.key !== 'Escape' || !searchInput.value) return;
    e.preventDefault();
    searchInput.value = '';
    clearTimeout(searchTimer);
    runSearch('');
  });

  // -- loading ---------------------------------------------------------------------

  /** Lists the current folder. Resolves to whether it was actually listed. */
  let folderLoadRevision = 0;
  // How many folder loads are in flight, so a host sync notice waits its turn.
  let folderLoads = 0;
  const runFolderLoad = async () => {
    const box = mailbox();
    const revision = ++folderLoadRevision;
    const active = () => box === mailbox() && revision === folderLoadRevision && frame.isConnected;
    if (ctx.kv) {
      await initialSnoozes;
      await snooze.pull().catch(() => {});
    }
    if (!active()) return false;
    try {
      await box.open();
    } catch (e) {
      if (!active()) return false;
      clear(listEl).append(el('div.center', {},
        el('span.center-icon', { html: icon('alert', 28, 1.4) }),
        el('p', {}, tf('Could not load this folder: {x}', e?.message ?? e)),
      ));
      return false;
    }
    // Another folder may have been opened while this listing was read; its
    // own load is the one that should paint.
    if (!active()) return false;
    // Rows show a sender and preview line, so the page's heads are read once
    // here and kept in the index rather than read again row by row.
    await readHeads(box.messages, { active });
    if (!active()) return false;
    // A folder that could not be read at all is listed again when next opened.
    if (!box.listError || box.messages.length) listed.add(box.box);
    syncLoadedFolderIds(box.box, box.messages, !box.hasMore && !box.listError);
    updateNavCounts();
    refreshReminders();
    // A listing that could not be read leaves the previous one in place, so
    // there is still something to render; the caller reports the failure.
    // Both paths carry the selection across the rebuild themselves: a
    // re-listing builds a new entry per file, so anything ticked would
    // otherwise be an object the folder no longer holds -- and the action bar
    // went on offering to act on messages whose rows had been replaced under
    // it.
    if (searching()) runSearch(searchInput.value, { relist: true });
    else renderList();
    return !box.listError;
  };
  const loadFolder = async () => {
    folderLoads++;
    try {
      return await runFolderLoad();
    } finally {
      folderLoads--;
    }
  };

  // The desktop host syncs with the mail server in the background and only
  // reads from the local store for the page. A `mail-sync` notice says a
  // folder's local store gained mail: the folder on screen is listed again
  // without a loading placeholder, and other folders wait for their next
  // visit. `mail-folders` updates the custom folder list in the sidebar, and
  // `storage-trimmed` says local copies were removed from the oldest end, so
  // every folder is listed again from the local store.
  const HOST_SYNC_SETTLE_MS = 120;
  const hostSyncDue = new Set();
  let hostSyncTimer = null;
  const onHostNotice = (event) => {
    const notice = event.detail;
    if (notice?.kind === 'mail-folders') {
      applyCustomFolders(notice.folders);
      scheduleFolderIdsSync();
      return;
    }
    if (notice?.kind === 'storage-trimmed') {
      if (!frame.isConnected) return;
      scheduleFolderIdsSync();
      messageReads.forget();
      forgetRelated();
      for (const boxId of Object.keys(boxes)) if (boxId !== 'drafts') outdate(boxId);
      if (searching()) {
        runSearch(searchInput.value, { relist: true });
        return;
      }
      const boxId = view().box;
      if (boxId === 'drafts') return;
      hostSyncDue.add(boxId);
      if (!hostSyncTimer) hostSyncTimer = setTimeout(flushHostSync, HOST_SYNC_SETTLE_MS);
      return;
    }
    if (notice?.kind !== 'mail-sync' || typeof notice.box !== 'string') return;
    const boxId = notice.box;
    const added = Number(notice.added) || 0;
    scheduleRepliedScan();
    scheduleFolderIdsSync();
    if (boxId === 'drafts' || !Object.prototype.hasOwnProperty.call(boxes, boxId)) return;
    outdate(boxId);
    if (isStarredSource(boxId)) listed.delete('starred');
    if (isReminderScopeBox(boxId)) scheduleReminders();
    const target = viewForBox(boxId);
    const incoming = target && (boxId === 'inbox' || CUSTOM_IDS.has(boxId));
    const quiet = incoming && view().box === boxId && !searching()
      && !frame.classList.contains('reading') && listEl.scrollTop <= 8;
    if (incoming && added > 0) {
      if (!quiet) showNewMail(added, boxId);
      notifyHostArrival(boxId, added);
    }
    if (viewShowsBox(boxId) && !searching()) {
      // The folder on screen (or the Starred aggregate of its sources) is
      // listed again without a placeholder; other folders wait for their
      // next visit.
      hostSyncDue.add(view().box === 'starred' ? 'starred' : boxId);
      if (!hostSyncTimer) hostSyncTimer = setTimeout(flushHostSync, HOST_SYNC_SETTLE_MS);
    }
  };
  const flushHostSync = () => {
    hostSyncTimer = null;
    if (!frame.isConnected) {
      hostSyncDue.clear();
      return;
    }
    for (const boxId of [...hostSyncDue]) {
      if (view().box !== boxId || searching()) {
        hostSyncDue.delete(boxId);
        continue;
      }
      // A listing already in flight is about to finish; let it, then list again.
      if (folderLoads > 0) continue;
      hostSyncDue.delete(boxId);
      loadFolder().catch(() => {});
    }
    if (hostSyncDue.size) hostSyncTimer = setTimeout(flushHostSync, 200);
  };
  globalThis.addEventListener?.('bkcad-host-notice', onHostNotice, listening);

  // -- new mail ---------------------------------------------------------------

  /**
   * Two ways to hear about new mail. Pushes, where this Puter has them: the
   * published handler notifies, and the notification reaches this browser
   * whether or not the app is open. They are on per account and per browser,
   * since enable() registers the browser it runs in. Failing that, the tab
   * shows a Notification itself while it is open but not looked at.
   */
  let browserPushStatus = 'off';
  let subscriptionReady = false;
  // Why the account's new-mail subscription will not run (see subscriptionIssue).
  let subscriptionProblem = null;
  const pushOn = () => Boolean(ctx.canPush) && browserPushStatus === 'on';
  const refreshPushStatus = async () => {
    if (ctx.canPush) browserPushStatus = await notificationStatus();
    return pushOn();
  };

  const previewsOn = () => settings.get('notifyPreviews', true);
  const notifyOff = () => {
    try {
      return storage.getItem(NOTIFY_OFF_LS_KEY) === '1';
    } catch {
      return false;
    }
  };
  const rememberNotifyOff = (off) => {
    try {
      if (off) storage.setItem(NOTIFY_OFF_LS_KEY, '1');
      else storage.removeItem(NOTIFY_OFF_LS_KEY);
    } catch {}
  };
  const tabNotifyOn = () => !notifyOff() && window.Notification?.permission === 'granted';
  // With pushes the switch is this browser's push status; the tab's own
  // banner stays the fallback while one is open.
  const notifyWanted = () => (ctx.canPush ? pushOn() : tabNotifyOn());
  const currentHealth = () => pushHealth({
    canPush: Boolean(ctx.canPush),
    off: notifyOff(),
    homeScreen: pushNeedsHomeScreen(),
    env: globalThis.puter?.env === 'app' ? 'app' : 'web',
    status: browserPushStatus,
    permission: window.Notification?.permission,
    subscription: subscriptionProblem,
  });

  const noticeSnoozed = (health) => {
    try {
      const put = JSON.parse(storage.getItem(PUSH_NOTICE_LS_KEY) ?? 'null');
      return put?.health === health && put.until > Date.now();
    } catch {
      return false;
    }
  };
  const asked = () => {
    try {
      return Boolean(storage.getItem(NOTIFY_ASKED_LS_KEY));
    } catch {
      return true;
    }
  };

  const updatePushNotice = () => {
    if (!frame.isConnected) return;
    const health = currentHealth();
    const text = ctx.sample ? null : healthText(health);
    // Not yet asked here: the first click asks, which says it better.
    const waiting = health === 'not-set-up' && window.Notification?.permission === 'default' && !asked();
    if (!text || waiting || noticeSnoozed(health)) {
      pushNotice.hidden = true;
      clear(pushNotice);
      return;
    }
    const action = healthAction(health);
    clear(pushNotice);
    append(pushNotice, [
      el('span.btn-icon', { html: icon('bell', 15), 'aria-hidden': 'true' }),
      el('span.push-notice-text', {}, text),
      action && el('button.btn.btn-small', {
        type: 'button',
        // From the click: turnOnPush() reaches enable() before any await.
        onclick: action === 'turn-on' ? () => setNotify(true)
          : action === 'unblock' ? () => openUnblockHint()
            : () => openHomeScreenHint(),
      }, action === 'turn-on' ? 'Turn on' : action === 'unblock' ? 'How to allow' : 'How to set up'),
      el('button.icon-btn', {
        type: 'button', html: icon('x', 16), 'aria-label': 'Dismiss', title: 'Dismiss',
        onclick: () => {
          try {
            storage.setItem(PUSH_NOTICE_LS_KEY, JSON.stringify({ health, until: Date.now() + PUSH_NOTICE_SNOOZE_MS }));
          } catch {}
          pushNotice.hidden = true;
        },
      }),
    ]);
    pushNotice.hidden = false;
  };

  // What the handler runs with: whether to name sender and subject, and the
  // user's own addresses, whose mail to themselves is not announced.
  const pushContext = () => ({ previews: previewsOn(), self: [...ownAddresses] });

  const pushProblem = (error) => {
    const code = pushErrorCode(error);
    if (code.startsWith('push_')) return t('This browser could not be set up for notifications.');
    switch (code) {
      case 'events_handler_not_found':
      case 'events_handler_hash_mismatch':
        return t('New mail notifications are not set up for this app yet.');
      case 'events_handler_suspended':
        return t('The notification handler needs to be published again.');
      case 'insufficient_funds':
        return t('Background notifications are paused until your Puter account has credit.');
      case 'events_background_consent_required':
        return t('Notifications need permission to run while Puter Mail is closed.');
      case 'events_durable_requires_account':
        return t('Notifications need a full Puter account.');
      case 'events_disabled':
        return t('This Puter server cannot run tasks in the background.');
      case 'events_subscription_limit':
      case 'too_many_requests':
        return t('Too many requests. Try again in a moment.');
      default:
        return error?.message || t('Something went wrong.');
    }
  };

  // Pushes could not be had, but the tab can still say so while it is open.
  // Returns whether it will.
  const fallBackToTab = (why) => {
    if (window.Notification?.permission !== 'granted') {
      toast(why, { iconName: 'alert' });
      return false;
    }
    toast(tf('{x} You will be notified while Puter Mail is open.', why), { iconName: 'bell' });
    return true;
  };

  // One run at a time: the first-gesture ask and the welcome dialog's button
  // can start together. turnOnPush() reaches enable() synchronously.
  let pushing = null;
  const startPush = () => (pushing ??= turnOnPush(pushContext()).finally(() => {
    pushing = null;
  }));

  // From a click: nothing may be awaited before turnOnPush() reaches the
  // browser's prompt.
  const enablePush = async () => {
    if (pushNeedsHomeScreen()) {
      openHomeScreenHint();
      return false;
    }
    const working = toast(t('Turning on notifications…'), { iconName: 'bell', duration: 60_000 });
    let result;
    try {
      result = await startPush();
    } catch (error) {
      working();
      subscriptionProblem = subscriptionIssue(error) ?? subscriptionProblem;
      await refreshPushStatus();
      return fallBackToTab(pushProblem(error));
    }
    working();
    if (result === 'declined') subscriptionProblem = 'permission_revoked';
    if (result === 'on') {
      subscriptionProblem = null;
      await refreshPushStatus();
      subscriptionReady = true;
      toast(pushOn() ? t('You will be notified when mail arrives.')
        : t('Notification setup saved. This browser is being confirmed.'),
      { iconName: 'bell' });
      return pushOn();
    }
    if (result === 'unavailable') return fallBackToTab(t('This Puter server does not send push notifications.'));
    await refreshPushStatus();
    let why = t('This browser did not turn on notifications.');
    if (result === 'declined') why = t('Notifications need permission to run while Puter Mail is closed.');
    else if (browserPushStatus === 'blocked') why = t('Notifications are blocked for this site.');
    toast(why, { iconName: 'alert' });
    return false;
  };

  // Where this Puter has no pushes at all.
  const enableTabNotify = async () => {
    if (!window.Notification) {
      toast(t('This browser cannot show notifications.'), { iconName: 'alert' });
      return false;
    }
    let permission = Notification.permission;
    // Only a user gesture may ask, which is why this lives in a menu.
    if (permission === 'default') permission = await Notification.requestPermission();
    if (permission !== 'granted') {
      toast(t('Notifications are blocked for this site.'), { iconName: 'alert' });
      return false;
    }
    toast(t('You will be notified when mail arrives.'), { iconName: 'bell' });
    return true;
  };

  /** Resolves whether notifications ended up on. */
  const setNotify = async (on) => {
    rememberNotifyOff(!on);
    if (on) {
      const turning = ctx.canPush ? enablePush() : enableTabNotify();
      turning.finally(updatePushNotice).catch(() => {});
      return turning;
    }
    if (ctx.canPush) {
      subscriptionReady = false;
      await turnOffPush();
      await refreshPushStatus();
    }
    updatePushNotice();
    toast(t('New mail notifications are off.'), { iconName: 'bell' });
    return false;
  };

  // The handler's `context` is fixed when its subscription is made, so this
  // makes a new one.
  const setPreviews = async (on) => {
    settings.set('notifyPreviews', on);
    try {
      await ensureSubscription(pushContext(), { replace: true });
    } catch (error) {
      settings.set('notifyPreviews', !on);
      toast(tf('Could not change notifications: {x}', pushProblem(error)), { iconName: 'alert' });
      return;
    }
    toast(t(on ? 'Notifications show the sender and subject.' : 'Notifications only say that mail arrived.'),
      { iconName: 'bell' });
  };

  /**
   * What a click on a new-mail notification asks to see: the message, where
   * `wanted` finds it in the inbox, else the top of the inbox. A search on
   * screen is cleared first, since what arrived is in the folder and not
   * necessarily in the results. A tap can open the app before the inbox is
   * listed, or before the message it is about has been, so `wait` lists both.
   */
  const showArrived = async (wanted, { wait = false, folderId = 'inbox' } = {}) => {
    if (!frame.isConnected) return;
    const target = VIEWS.find((v) => v.id === folderId)
      ?? VIEWS.find((v) => v.id === 'inbox');
    if (!target) return;
    if (searching()) {
      searchInput.value = '';
      clearTimeout(searchTimer);
      await runSearch('');
    }
    let loading = null;
    if (folder !== target.id) loading = setFolder(target.id);
    clearNewMail(target.id);
    if (wait) {
      if (!listed.has(target.box)) await (loading ?? loadFolder());
      if (wanted && !units.some(wanted)) {
        if (target.box === 'inbox') {
          await syncInbox();
        } else if (target.box !== 'drafts') {
          outdate(target.box);
          await loadFolder();
        }
      }
      if (!frame.isConnected || folder !== target.id) return;
    }
    const one = wanted ? units.find(wanted) : null;
    if (one) {
      openMessage(one);
      return;
    }
    if (frame.classList.contains('reading')) closeReader({ focusRow: false });
    listEl.scrollTop = 0;
    visibleRows()[0]?.focus();
  };

  const folderForMessageId = (rawId) => {
    const id = flagId(rawId ?? '');
    const sources = ['inbox', ...CUSTOM_FOLDERS.map((f) => f.box)];
    if (id) {
      for (const boxId of sources) {
        if (folderIds.get(boxId)?.has(id)) return boxId;
        if (boxes[boxId]?.messages?.some((message) => flagId(message.name) === id)) return boxId;
      }
      for (const entry of snooze.promotions()) {
        const path = entry?.path ?? '';
        const prefix = `${ctx.mailPath}/`;
        if (!path.startsWith(prefix) || !path.includes(`/${id}`)) continue;
        const segment = path.slice(prefix.length).split('/')[0];
        if (segment === 'objects') return 'inbox';
        if (CUSTOM_IDS.has(segment)) return segment;
      }
    }
    return 'inbox';
  };

  const notifyNewMail = async (added) => {
    // A notification while the user is looking at the app would tell them
    // something they can already see. With pushes on, Puter's notification
    // is the one: a page in the background shows it itself.
    if ((pushOn() && subscriptionReady) || !tabNotifyOn() || document.hasFocus()) return;
    const target = viewForBox('inbox');
    let body = arrivalText(target, added.length);
    if (added.length === 1) {
      const [message] = added;
      // One extra 8 KB head read buys the sender's name; a bare subject in a
      // notification is not much use.
      if (!message.from) Object.assign(message, await enrichMessage(messageReads, message));
      repaint(message);
      body = tf('{x} — {x}', message.from?.name || t('Unknown sender'), message.subject || t('(no subject)'));
    }
    try {
      const note = new Notification(tf('{x}: new mail', t(BASE_TITLE)), {
        body,
        // One replaceable notification rather than a pile of them.
        tag: 'puter-mail-new',
        icon: './icon-192.png',
      });
      // The click is the reader asking to see it. One message opens; a
      // handful of them goes to the top of the inbox, which is where they
      // are.
      note.onclick = () => {
        window.focus();
        note.close();
        showArrived(added.length === 1 ? (unit) => unit.messages.includes(added[0]) : null,
          { folderId: 'inbox' });
      };
    } catch {
      // Some browsers only allow notifications from a service worker.
    }
  };

  const notifyHostArrival = (boxId, count) => {
    const target = viewForBox(boxId);
    if (!target || !(count > 0)) return;
    if ((pushOn() && subscriptionReady) || !tabNotifyOn() || document.hasFocus()) return;
    try {
      const note = new Notification(tf('{x}: new mail', t(BASE_TITLE)), {
        body: arrivalText(target, count),
        tag: boxId === 'inbox' ? 'puter-mail-new' : `puter-mail-new-${boxId}`,
        icon: './icon-192.png',
      });
      note.onclick = () => {
        window.focus();
        note.close();
        showArrived(null, { wait: true, folderId: target.id });
      };
    } catch {
      // Some browsers only allow notifications from a service worker.
    }
  };

  const viewForBox = (boxId) => VIEWS.find((v) => v.id !== 'starred' && v.box === boxId) ?? null;

  const arrivalText = (target, count) => {
    const base = count === 1 ? t('1 new message') : tf('{x} new messages', count);
    if (!target || target.box === view().box) return base;
    const label = viewLabel(target);
    return count === 1
      ? tf('1 new message in {x}', label)
      : tf('{x} new messages in {x}', count, label);
  };

  const renderNewMailPill = () => {
    if (!pendingArrivals.size) {
      newMailPill.hidden = true;
      newMailPill.textContent = '';
      delete newMailPill.dataset.target;
      return;
    }
    const current = view().id;
    const targetId = pendingArrivals.has(current) ? current : [...pendingArrivals.keys()].at(-1);
    const target = VIEWS.find((v) => v.id === targetId);
    if (!target) {
      pendingArrivals.clear();
      newMailPill.hidden = true;
      newMailPill.textContent = '';
      delete newMailPill.dataset.target;
      return;
    }
    newMailPill.hidden = false;
    newMailPill.dataset.target = targetId;
    newMailPill.textContent = arrivalText(target, pendingArrivals.get(targetId));
  };

  const clearNewMail = (targetId = null) => {
    if (targetId == null) pendingArrivals.clear();
    else pendingArrivals.delete(targetId);
    renderNewMailPill();
  };

  const showNewMail = (count, boxId = 'inbox') => {
    if (!(count > 0)) return;
    const target = viewForBox(boxId);
    if (!target || target.id === 'drafts') return;
    const total = (pendingArrivals.get(target.id) ?? 0) + count;
    pendingArrivals.delete(target.id);
    pendingArrivals.set(target.id, total);
    renderNewMailPill();
  };

  /**
   * Prepend whatever has arrived. The rows already on screen stay where they
   * are -- scroll anchoring keeps what the reader is looking at in place -- so
   * new mail lands at the top rather than the list being rebuilt around it.
   */
  const joinArrived = (added) => {
    // Oldest first, so each one lands above the one before it.
    for (const message of [...added].reverse()) {
      const unit = track(makeRow(message));
      units.unshift(unit);
    }
    applyFilter();
  };

  /** Show whatever has arrived, without disturbing the reader or the list. */
  const receive = async (added) => {
    await readHeads(added);
    if (!frame.isConnected) return;
    rememberFolderMessages('inbox', added);
    scheduleFolderIdsSync();
    if (view().box === 'inbox') {
      if (searching()) {
        // A search is on screen, not the folder: new mail joins the results
        // only if it matches -- and it has to be read before it can. The
        // folder was indexed before this message existed, so without this the
        // "searching 11 of 12" line never finished and the message matched
        // nothing but its own subject.
        if (headReadNeeded || bodyNeeded) indexMore(added);
        renderResults();
      } else if (optionsEl.isConnected) {
        joinArrived(added);
      } else {
        renderList(); // the folder was showing its empty panel
      }
    }
    updateNavCounts();
    refreshReminders();
    // Mail arriving under an open message, or above where the user has
    // scrolled to, needs saying out loud rather than silently inserting.
    if (added.length && (frame.classList.contains('reading') || view().box !== 'inbox' || listEl.scrollTop > 8)) {
      showNewMail(added.length, 'inbox');
    }
    notifyNewMail(added);
  };

  // -- watching the mailbox ---------------------------------------------------------

  const pendingArrivals = new Map();
  let syncing = false;
  let syncAgain = false;

  /**
   * List what has arrived in the inbox and show it. A check that finds nothing
   * says nothing: no toast, no re-render, no scroll movement, no cleared
   * search. The only visible effect of an uneventful check is that nothing
   * happens.
   *
   * Serialised: a call made while one is running is folded into one more pass
   * after it, so a run of events costs at most two listings, and two checks
   * never race each other into listing the same message twice.
   */
  const syncInbox = async () => {
    if (ctx.sample || !frame.isConnected) return;
    if (syncing) {
      syncAgain = true;
      return;
    }
    // The inbox on screen has never been read: its first listing failed. A
    // check now is the next try at reading it, and what it finds is the
    // folder, not new mail -- listed the way opening it would. Elsewhere the
    // mailbox lists it again quietly itself, and an inbox that was read once
    // and failed a check since is checked as usual.
    if (boxes.inbox.unread && view().box === 'inbox' && !searching()) {
      loadFolder();
      return;
    }
    syncing = true;
    try {
      do {
        syncAgain = false;
        const unread = boxes.inbox.unread;
        const added = await boxes.inbox.sync();
        if (frame.isConnected) {
          const complete = !boxes.inbox.hasMore && !boxes.inbox.listError;
          syncLoadedFolderIds('inbox', boxes.inbox.messages, complete);
        }
        if (added.length && frame.isConnected) await receive(added);
        // Read for the first time, quietly: its count is news to the folders.
        else if (unread && !boxes.inbox.unread) updateNavCounts();
        if (frame.isConnected) scheduleReminders();
      } while (syncAgain && frame.isConnected);
    } catch {
      // A failed check is not worth reporting; the next one may succeed, and
      // the rows on screen are still the ones that were listed.
    } finally {
      syncing = false;
    }
  };

  /**
   * Paths this shell has just written, so the events they cause are not taken
   * for another device's. An event says nothing about who made a change
   * beyond the account, and this account's other tabs and devices are exactly
   * what the watch is listening for. A mark is spent by the first event that
   * answers it, so what another device does to the same file next -- restore
   * what was deleted here a moment ago -- is heard; ten seconds is how long
   * an unanswered one is kept, long past the settle and any coalescing on the
   * server.
   */
  const OWN_WRITE_MS = 10_000;
  const ownWrites = new Map();
  const own = (...paths) => {
    const now = Date.now();
    // Kept in the order they were marked, so the expired marks are the ones
    // at the front: a bulk move marking thousands of paths no longer walks
    // every live mark again for each one.
    for (const [path, at] of ownWrites) {
      if (now - at <= OWN_WRITE_MS) break;
      ownWrites.delete(path);
    }
    for (const path of paths) {
      if (!path) continue;
      ownWrites.delete(path);
      ownWrites.set(path, now);
    }
  };
  const heardOwn = (path) => {
    const at = ownWrites.get(path);
    if (at === undefined) return false;
    ownWrites.delete(path);
    return Date.now() - at <= OWN_WRITE_MS;
  };

  const nameOf = (path) => path.slice(path.lastIndexOf('/') + 1);
  /** Whether a folder's listing holds the message at this path. */
  const holds = (box, path) => Boolean(boxes[box]?.find?.(nameOf(path)));

  /**
   * Take messages another hand moved or deleted out of the folder they were
   * listed in, the way an action here would have: the row goes, and nothing
   * is re-listed. Returns whether any of them were held at all.
   */
  const dropMessages = (box, paths) => {
    if (!boxes[box]?.find) return false;
    const gone = paths.map((path) => boxes[box].find(nameOf(path))).filter(Boolean);
    // Unloaded messages may already be buffered from a partially shown day.
    // A departure there must invalidate that buffer too.
    if (gone.length < paths.length) boxes[box].forget();
    if (!gone.length) return false;
    for (const message of gone) boxes[box].remove(message);
    if (forgetFolderMessages(box, gone)) folderIdsChanged();
    if (viewShowsBox(box)) {
      for (const unit of units.filter((unit) => unit.messages.some((m) => gone.includes(m)))) {
        shrink(unit, unit.messages.filter((m) => gone.includes(m)));
      }
      renderAfterChange();
    } else {
      updateNavCounts();
    }
    if (isReminderScopeBox(box)) scheduleReminders();
    return true;
  };

  /**
   * Act on what a run of events said. Mail delivered to the inbox is the
   * common case and the cheap one: sync() lists exactly what landed above the
   * newest message held, the rows already on screen stay where they are, and
   * what landed is announced. Arrivals in custom folders are announced by
   * folder and listed again when that folder is on screen. Everything else is
   * what a manual refresh used to be for -- a message filed, restored or
   * deleted from another device -- and is patched in place where it can be,
   * re-listed where it cannot, and never announced: mail put back where it
   * was is not new.
   */
  const applyPlan = (plan) => {
    if (plan.gap) {
      messageReads.forget();
      forgetRelated();
    }
    for (const box of plan.disturbed) {
      messageReads.forget(boxPath(ctx.mailPath, box));
      forgetRelated(boxPath(ctx.mailPath, box));
    }
    for (const [, paths] of [...plan.arrived, ...plan.filed, ...plan.left]) {
      for (const path of paths) {
        messageReads.forget(path);
        forgetRelated(path);
      }
    }
    if (plan.gap) {
      // Something happened that the events did not say. Every folder is
      // re-read: the one on screen now, the others when next opened.
      for (const box of Object.keys(boxes)) if (box !== 'drafts') outdate(box);
      updateNavCounts();
      if (view().box === 'drafts') return;
      if (searching()) runSearch(searchInput.value, { relist: true });
      else loadFolder().catch(() => {});
      return;
    }
    // What this shell did not do and does not already show.
    const fresh = (box, paths) => [...paths].filter((path) => !heardOwn(path) && !holds(box, path));
    // Whether a message at this path would be among the days the inbox has
    // listed. Below them it needs nothing: "Load older messages" lists those
    // days fresh when it reaches them.
    const withinListed = (path) => {
      const oldest = boxes.inbox.messages.at(-1)?.day ?? '';
      return (locate(ctx.mailPath, path)?.day ?? '') >= oldest;
    };

    for (const [box, paths] of plan.left) dropMessages(box, [...paths].filter((path) => !heardOwn(path)));
    for (const box of plan.disturbed) invalidate(box);

    const announceDelivery = (box, count) => {
      const target = viewForBox(box);
      if (!target || !(count > 0)) return;
      const quiet = view().box === box && !searching()
        && !frame.classList.contains('reading') && listEl.scrollTop <= 8;
      if (!quiet) showNewMail(count, box);
      notifyHostArrival(box, count);
    };

    for (const [box, paths] of plan.arrived) {
      if (plan.disturbed.has(box)) continue;
      const unknown = fresh(box, paths);
      if (!unknown.length) continue;
      if (box !== 'inbox') {
        invalidate(box);
        if (CUSTOM_IDS.has(box)) announceDelivery(box, unknown.length);
        continue;
      }
      syncInbox().then(() => {
        // Mail lands above everything held, and sync() lists exactly that.
        // A file written into an older day did not, and only a re-listing
        // finds it.
        const missed = unknown.some((path) => !holds('inbox', path) && withinListed(path));
        if (missed && frame.isConnected) invalidate('inbox');
      });
    }
    for (const [box, paths] of plan.filed) {
      if (plan.disturbed.has(box)) continue;
      const unknown = fresh(box, paths);
      if (!unknown.length) continue;
      if (box === 'inbox') {
        // Restored into the inbox from another device. It sorts wherever its
        // day puts it, so the listing is read again rather than patched.
        if (unknown.some(withinListed)) invalidate('inbox');
      } else {
        invalidate(box);
      }
    }
  };

  const watch = { sub: null, starting: null, live: false, queue: [], timer: null };

  const applyEvents = () => {
    watch.timer = null;
    const batch = watch.queue.splice(0);
    if (!frame.isConnected) {
      stopWatching();
      return;
    }
    applyPlan(planChanges(ctx.mailPath, batch));
  };

  /**
   * One event per file that changed, gathered for a moment before anything is
   * done about them: a dozen messages delivered together are then one listing
   * rather than twelve, and a write this shell made has answered by the time
   * the event it caused is looked at, so it is recognised as the shell's own.
   */
  const onMailEvent = ({ event } = {}) => {
    if (!frame.isConnected) {
      stopWatching();
      return;
    }
    watch.queue.push(event);
    clearTimeout(watch.timer);
    watch.timer = setTimeout(applyEvents, WATCH_SETTLE_MS);
  };

  const stopWatching = () => {
    clearTimeout(watch.timer);
    watch.timer = null;
    watch.queue.length = 0;
    watch.live = false;
    const { sub } = watch;
    watch.sub = null;
    try {
      Promise.resolve(sub?.off?.()).catch(() => {});
    } catch {
      // Nothing is listening for the answer.
    }
  };

  let pollTimer = null;

  const canPoll = () => !ctx.sample && frame.isConnected && !watch.live
    && !document.hidden && navigator.onLine !== false;

  const stopPolling = () => {
    clearTimeout(pollTimer);
    pollTimer = null;
  };

  const schedulePoll = () => {
    stopPolling();
    if (!canPoll()) return;
    pollTimer = setTimeout(poll, POLL_MS);
  };

  /**
   * Subscribe to changes under `.mail`. One subscription covers every folder,
   * and it costs nothing while nothing changes. Where it cannot be had -- a
   * Puter without the Events API, a server with it turned off, a lapse the
   * SDK could not reconnect from -- the shell falls back to the timed check,
   * and asks for the subscription again at the moments a connection tends to
   * come back. Every path out of here that does not end with the watch
   * standing leaves the timer running.
   */
  const startWatching = () => {
    if (ctx.sample || !frame.isConnected || watch.live || watch.starting) return watch.starting;
    if (!ctx.events?.onLocal) {
      schedulePoll();
      return null;
    }
    let sub = null;
    watch.starting = (async () => {
      try {
        sub = await ctx.events.onLocal(mailSubject(ctx.mailPath), onMailEvent, {
          // The subscription is over and the SDK could not make it again.
          // Until this shell can, mail is looked for the old way.
          onError: () => {
            if (watch.sub !== sub) return;
            watch.sub = null;
            watch.live = false;
            schedulePoll();
          },
        });
        if (!frame.isConnected) {
          Promise.resolve(sub.off?.()).catch(() => {});
          return;
        }
        watch.sub = sub;
        watch.live = true;
        stopPolling();
        // Mail that landed between the listing and the subscription standing
        // was heard by neither.
        syncInbox();
      } catch {
        schedulePoll();
      } finally {
        watch.starting = null;
      }
    })();
    return watch.starting;
  };

  /**
   * The fallback: a visible tab looks for new mail on a timer. Every tick is
   * also another try for the subscription, which stops the timer if it gets
   * one and keeps it running if it does not.
   */
  const poll = async () => {
    if (!canPoll()) {
      schedulePoll();
      return;
    }
    await startWatching();
    if (!watch.live) await syncInbox();
  };

  // Stop background consumers when sign-out or navigation replaces the shell.
  new MutationObserver((records, observer) => {
    if (frame.isConnected) return;
    observer.disconnect();
    originState.flush();
    clearInterval(snoozeTimer);
    shellListeners.abort();
    searchController?.abort();
    indexQueue.length = 0;
    enrichQueue.length = 0;
    searchIndex.flush();
    bodyIndex.flush();
    for (const box of Object.values(boxes)) box.cancelLoad?.();
    releaseCards();
    messageReads.forget();
    forgetRelated();
  }).observe(root, { childList: true });

  if (!ctx.sample) {
    // The subscription is the shell's, and the shell can be replaced:
    // signing out renders the gate over the same root. The one left behind
    // ends its subscription, or the socket would stay open for a handler
    // with nothing to show events to.
    new MutationObserver((records, observer) => {
      if (frame.isConnected) return;
      observer.disconnect();
      stopWatching();
      stopPolling();
      // The next shell may be another account's.
      stopListening();
    }).observe(root, { childList: true });

    // A tab coming back is when the answer matters most -- and the moment a
    // connection that slept with the laptop is back. One check covers what a
    // dropped connection may have missed, and the subscription is made again
    // if it had lapsed. A hidden tab stops the fallback timer; the watch
    // costs nothing to leave standing.
    document.addEventListener('visibilitychange', () => {
      if (!frame.isConnected) return;
      if (document.hidden) {
        stopPolling();
        // A tab put away may not come back, and what it has read is worth
        // keeping.
        searchIndex.flush();
        bodyIndex.flush();
        originState.flush();
        return;
      }
      startWatching();
      syncInbox();
      pullFlags();
      syncServerFromHost();
      checkSnoozes();
      if (ctx.canPush && !ctx.sample) checkPush();
      if (folder === 'inbox' && !ctx.sample) dismissNewMail().catch(() => {});
    }, listening);
    window.addEventListener('online', () => {
      if (!frame.isConnected) return;
      startWatching();
      syncInbox();
      checkSnoozes();
    }, listening);
    // Offline, every check is a failure waiting to happen.
    window.addEventListener('offline', stopPolling, listening);
    listEl.addEventListener('scroll', () => {
      const current = viewForBox(view().box);
      if (current && pendingArrivals.has(current.id)
        && listEl.scrollTop <= 8 && !frame.classList.contains('reading')) clearNewMail(current.id);
    }, { passive: true });
  }

  const setRefreshBusy = (busy) => {
    for (const btn of [refreshBtn, listRefreshBtn]) {
      btn.disabled = busy;
      btn.classList.toggle('is-busy', busy);
      btn.setAttribute('aria-busy', busy ? 'true' : 'false');
    }
  };

  const refresh = async () => {
    messageReads.forget();
    forgetRelated();
    // A refresh keeps the current rows on screen rather than flashing an
    // empty card, so the only place it can report progress is the control
    // that started it.
    setRefreshBusy(true);
    closeReader({ focusRow: false });
    clearNewMail();
    pullFlags(true);
    syncRepliedFromHost();
    syncServerFromHost(true);
    scheduleFolderIdsSync();
    const box = mailbox();
    // Captured with the mailbox: the folder can change while the listing is
    // read, and the toast is about the folder that was refreshed.
    const label = viewLabel(view());
    const ok = await loadFolder();
    setRefreshBusy(false);
    // Confirming a refresh that did not happen is worse than saying nothing:
    // the rows on screen would be the ones from before. A mailbox whose
    // objects folder has not been created yet -- a new account -- is not a
    // failure, and lists as empty.
    toast(
      ok ? tf('{x} refreshed.', label)
        : box.messages.length ? t('Could not refresh. Showing the last messages loaded.')
          : tf('Could not load {x}.', label),
      { iconName: ok ? 'refresh' : 'alert' },
    );
  };
  refreshBtn.addEventListener('click', () => {
    if (mobile()) setNavOpen(false);
    refresh();
  });
  listRefreshBtn.addEventListener('click', refresh);

  let fetching = false;
  // The ribbon's Fetch button syncs with the server right away and waits for
  // that sync to finish, then lists the folder from the updated local store.
  const fetchMail = async () => {
    if (ctx.sample || !hostAvailable()) return refresh();
    if (fetching) return;
    fetching = true;
    hostServerSyncedAt = Date.now();
    setRefreshBusy(true);
    const working = toast(t('Fetching mail…'), { iconName: 'refresh', duration: 60_000 });
    let failure = null;
    let replied = null;
    try {
      replied = await hostRequest('mail.sync');
    } catch (e) {
      failure = e;
    } finally {
      fetching = false;
    }
    working();
    try {
      if (!frame.isConnected) return;
      if (!failure) {
        applyHostSync(replied);
        syncFolderIdsFromHost();
      }
      pullFlags(true);
      const label = viewLabel(view());
      const ok = await loadFolder();
      if (failure) {
        toast(tf('Could not fetch mail: {x}', failure?.message ?? failure), { iconName: 'alert' });
        return;
      }
      toast(
        ok ? t('Fetched the latest mail from the server.')
          : mailbox().messages.length ? t('Could not refresh. Showing the last messages loaded.')
            : tf('Could not load {x}.', label),
        { iconName: ok ? 'refresh' : 'alert' },
      );
    } finally {
      setRefreshBusy(false);
    }
  };

  const checkSnoozes = async () => {
    const returned = await snooze.wakeDue().catch(() => []);
    if (!frame.isConnected || !returned.length) return;
    const destinations = new Map();
    for (const { name, box } of returned) {
      const dest = box === 'inbox' || CUSTOM_IDS.has(box) ? box : 'inbox';
      forgetFolderIds('snoozed', [name]);
      rememberFolderIds(dest, [name]);
      destinations.set(dest, (destinations.get(dest) ?? 0) + 1);
    }
    folderIdsChanged();
    invalidate('snoozed');
    for (const dest of destinations.keys()) invalidate(dest);
    for (const { id, name, record } of returned) {
      const subject = subjectFromFilename(name) || t('(no subject)');
      await ctx.notifications?.notify({
        title: t('Snoozed message'), text: subject.slice(0, 240),
        target: `/?message=${id}`, data: { id }, channel: 'mail', group: `snooze-${id}`,
        ...(record.previews === false ? { sensitive: true } : {}),
      }).catch(() => {});
    }
    for (const [dest, count] of destinations) {
      const text = dest === 'inbox'
        ? tf('{x} returned to the inbox.', describe(count))
        : tf('{x} returned to {x}.', describe(count), viewLabel(viewForBox(dest)));
      toast(text, { iconName: 'clock' });
    }
  };
  const snoozeTimer = ctx.sample ? null : setInterval(checkSnoozes, 30_000);
  const initialSnoozes = checkSnoozes();
  Promise.resolve(setFolder('inbox')).then(() => { if (frame.isConnected) startWatching(); });
  pullFlags(true);
  syncRepliedFromHost();
  syncFolderIdsFromHost();
  // Notifications are on unless turned off. Where this browser already allows
  // them, pushes are turned on without asking; where it hasn't decided, it is
  // asked once, from the first click or key press.
  const browserAllows = async () => (globalThis.puter?.env !== 'app'
    ? window.Notification?.permission === 'granted'
    : Boolean(await Promise.resolve(globalThis.puter?.notifications?.hasPermission?.()).catch(() => false)));
  const autoNotify = async () => {
    if (ctx.sample || notifyOff() || !frame.isConnected) return;
    const web = globalThis.puter?.env !== 'app';
    if (web && !window.Notification) return;
    if (ctx.canPush) {
      if (pushNeedsHomeScreen()) return;
      if (await browserAllows()) {
        await quietPush();
        return;
      }
    } else if (Notification.permission === 'granted') return;
    if (web && Notification.permission === 'denied') return;
    try {
      if (storage.getItem(NOTIFY_ASKED_LS_KEY)) return;
    } catch {
      return;
    }
    const ask = () => {
      document.removeEventListener('pointerdown', ask, true);
      document.removeEventListener('keydown', ask, true);
      try {
        storage.setItem(NOTIFY_ASKED_LS_KEY, '1');
      } catch {}
      // Synchronously from the gesture, so the browser shows its prompt.
      if (ctx.canPush) quietPush();
      else Notification.requestPermission().catch(() => {});
    };
    document.addEventListener('pointerdown', ask, true);
    document.addEventListener('keydown', ask, true);
  };
  // Not from a control of its own: Puter's "Notifications are on" push is the
  // confirmation, and failures are only logged.
  const quietPush = () => startPush().then(async (result) => {
    if (result === 'declined') subscriptionProblem = 'permission_revoked';
    if (result !== 'on') return;
    subscriptionProblem = null;
    await refreshPushStatus();
    subscriptionReady = true;
  }).catch((error) => {
    subscriptionProblem = subscriptionIssue(error) ?? subscriptionProblem;
    console.warn('[puter-mail] notifications not turned on', error);
  }).finally(async () => {
    await refreshPushStatus().catch(() => {});
    updatePushNotice();
  });

  /**
   * Repair what can be repaired without asking, and say what cannot: on
   * load, and when the tab comes back. Pushes meant to be on where the
   * browser allows them are turned on again; with them on, the account's
   * subscription is made again if it lapsed, or its suspension is named.
   */
  let pushCheckedAt = 0;
  let pushChecking = null;
  const checkPush = ({ load = false } = {}) => {
    if (!load && Date.now() - pushCheckedAt < PUSH_CHECK_MS) return pushChecking;
    pushCheckedAt = Date.now();
    pushChecking = (async () => {
      const on = await refreshPushStatus().catch(() => false);
      if (!frame.isConnected) return;
      if (!on) {
        if (load) await autoNotify();
        else if (!notifyOff() && !pushNeedsHomeScreen() && await browserAllows()) await quietPush();
        updatePushNotice();
        return;
      }
      listenForPushes();
      try {
        await ensureSubscription(pushContext());
        subscriptionReady = true;
        subscriptionProblem = null;
      } catch (error) {
        subscriptionReady = false;
        subscriptionProblem = subscriptionIssue(error);
        console.warn('[puter-mail] new-mail subscription', pushErrorCode(error) || error);
        // A problem the notice names is said there; anything else, once.
        if (load && !subscriptionProblem) fallBackToTab(pushProblem(error));
      }
      updatePushNotice();
    })().finally(() => {
      pushChecking = null;
    });
    return pushChecking;
  };

  // Inside the desktop host without Puter's notification service there is no
  // banner to ask this browser for: the host has no Notification permission of
  // its own to grant, so unlike the web app nothing is asked on first use.
  if (!ctx.canPush && !ctx.sample && globalThis.puter?.env !== 'app') autoNotify();
  if (ctx.canPush && !ctx.sample) checkPush({ load: true });
  const handleCommand = (name, command = {}) => {
    if (!frame.isConnected) return;
    switch (name) {
      case 'compose': {
        if (!ctx.onCompose) return;
        if (frame.classList.contains('nav-open')) setNavOpen(false);
        const prefill = {};
        for (const field of ['to', 'cc', 'subject', 'body']) {
          if (typeof command[field] === 'string' && command[field]) prefill[field] = command[field];
        }
        compose(Object.keys(prefill).length ? prefill : undefined);
        return;
      }
      case 'refresh':
        return refresh();
      case 'fetch':
        return fetchMail();
      case 'search':
        if (frame.classList.contains('nav-open')) setNavOpen(false);
        searchInput.focus();
        searchInput.select();
        return;
      case 'folder': {
        const to = VIEWS.find((v) => v.id === command.folder);
        if (to && to.id !== folder) setFolder(to.id);
        return;
      }
      case 'selectAll': {
        if (frame.classList.contains('reading')) return;
        const rows = visibleRows();
        if (!rows.length) return;
        for (const row of rows) {
          const unit = rowUnit.get(row);
          if (unit) setSelected(unit, true);
        }
        syncSelection();
        return;
      }
      case 'clearSelection':
        if (selected.size) clearSelection();
        return;
      case 'markAllRead':
        if (!markAllBtn.hidden) return markAllRead();
        return;
      case 'reply':
        if (replyActions?.reply) replyActions.reply();
        return;
      case 'replyAll':
        if (replyActions?.replyAll) replyActions.replyAll();
        return;
      case 'forward':
        if (replyActions?.forward) replyActions.forward();
        return;
      case 'back':
        if (frame.classList.contains('reading')) closeReader();
        return;
      default:
    }
  };
  return {
    handleCommand,
    mailWrite,
    /** Apply a fresh host preferences snapshot (BkCad Options > Email) without reloading. */
    async applyPreferences(next) {
      if (!next || typeof next !== 'object' || typeof settings.replace !== 'function') return;
      settings.replace(next);
      applyDensity();
      refreshReminders();
    },
    async refreshInbox() {
      searchInput.value = '';
      clearTimeout(searchTimer);
      runSearch('');
      setFolder('inbox');
      await refresh();
    },
    /** Turn notifications on, from a click. Resolves whether they are on. */
    enableNotifications: () => setNotify(true),
    notificationsOn: () => refreshPushStatus(),
    /** Open the message a notification was about, by its id. */
    openMessage: (id) => showArrived(
      id ? (unit) => unit.messages.some((message) => flagId(message.name) === flagId(id)) : null,
      { wait: true, folderId: folderForMessageId(id) },
    ),
  };
}
