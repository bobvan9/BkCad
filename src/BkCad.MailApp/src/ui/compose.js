import { el, clear, append, raw } from './dom.js';
import { icon } from './icons.js';
import { openModal } from './modal.js';
import { openContextMenu } from './menu.js';
import { toast } from './toast.js';
import { createEditor } from './editor.js';
import { t, tf } from '../lib/i18n.js';
import {
  PUTER_DOMAINS, ADDRESS_RE, parseAddresses, draftProblem, draftProblemField, buildMessage,
  safeFilename, withSignature, withHtmlSignature, isSignatureOnly, MAX_ATTACHMENT_BYTES,
  mentionsAttachment, bytesToBase64, hasRichSignature, signatureHtmlStart, signatureSpec,
  subjectFromFilename, SIGNATURE_LOGO_CID,
} from '../lib/compose.js';
import { inlineImageType, isInlineCid, isRasterImageType, referencedCids } from '../lib/mime.js';
import { htmlToText, messageHtml, textToHtml } from '../lib/richtext.js';
import { mergeContacts, rankContacts } from '../lib/contacts.js';
import { readClipboard } from '../lib/clipboard.js';
import { formatSize, initialFor, hueFor } from '../lib/format.js';
import { fileSentCopy } from '../lib/mailbox.js';
import { isEmptyDraft } from '../lib/drafts.js';

const COMPOSE_SIZE_LS_PREFIX = 'puter-mail:compose-size:';
const COMPOSE_MIN_WIDTH_RATIO = 0.8;
const COMPOSE_MIN_HEIGHT = 360;
const COMPOSE_RESIZE_STEP = 16;
const COMPOSE_RESIZE_STEP_LARGE = 64;
const COMPOSE_RESIZE_SVG = '<svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true" focusable="false"><path d="M11 5 5 11M11 9 9 11" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"/></svg>';

/**
 * Compose dialog, wired to the `useremailtx` backend extension:
 *
 *   POST {APIOrigin}/email/send   content-type: message/rfc822
 *
 * The endpoint takes a whole RFC 822 message, enforces that `From:` is
 * <username>@puter.email — the one address this dialog sends as — and
 * delivers to each To/Cc recipient: into the mailbox of anyone on that
 * domain, over SMTP for everyone else.
 *
 * There is deliberately no Bcc field: the server writes the same bytes to
 * every recipient, so a Bcc header would be delivered to — and readable
 * by — everyone on the message. Rather than ship a Bcc that silently isn't
 * blind, this app doesn't offer one.
 *
 * The message body is written in a small formatting editor (editor.js) rather
 * than a textarea: bold, italic, underline, strikethrough, one of a few fonts,
 * one of a few sizes, a colour, lists and quotes. What that produces is HTML,
 * so what is *sent* is decided here -- a message the writer never formatted
 * goes out as text/plain and nothing else, exactly as it did before there was
 * an editor, and a formatted one goes out as multipart/alternative carrying
 * both the text and the markup. Neither recipient is asked to install
 * anything.
 *
 * Attachments are read into memory as bytes here and composed into a
 * multipart/mixed message at send time. Two sources, because this client
 * lives inside a cloud OS: the local device, and the user's Puter files.
 *
 * A half-written message used to exist only inside this modal: closing it,
 * reloading, or losing the tab lost the text with no way back. The dialog now
 * autosaves to the draft store on a short debounce and again on close, so
 * closing keeps the message and reopening Compose continues it. Discard is the
 * explicit way to throw one away, and a successful send clears it.
 *
 * The extension writes only into the recipients' mailboxes, so the sender's
 * copy is filed by this client: once the POST succeeds the same bytes are
 * written to `.mail/sent/<day>/<uuidv7>--<subject>`. That write can fail on
 * its own, and when it does the send still happened -- so it is reported as a
 * quieter, separate failure rather than making the user think nothing went
 * out.
 */

// A minimized composer stays in the document, so one opened beside it must
// not reuse its ids: a label, aria-describedby and aria-activedescendant all
// resolve to the first element in the document with the id -- the hidden one.
let idSeq = 0;
const idFor = (base) => (document.getElementById(base) ? `${base}-${++idSeq}` : base);

const readBlob = async (blob) => new Uint8Array(await blob.arrayBuffer());
const pendingDrafts = new Map();
const openDrafts = new Map();

/**
 * Whether a stored draft is a message on its way: held for Undo, or posted
 * and not yet answered. The bare Compose pill continues the newest draft,
 * and for the length of a hold the newest draft is the one that was just
 * sent -- so for those seconds the pill answered "this draft is already
 * sending" and opened nothing at all. A caller choosing a draft to continue
 * asks this first and passes over the ones that are going.
 */
export const isDraftSending = ({ username, mailPath, id }) =>
  pendingDrafts.has(JSON.stringify([username, mailPath, id]));

/**
 * Close the composer of a draft that was discarded somewhere else -- from its
 * row in Drafts, while the dialog for it sat minimized in the dock. Left
 * standing, the dialog went on holding a message the store no longer had,
 * and its next autosave, or simply closing it, put the discarded draft back.
 * The keyboard stays where the discard was made. Returns whether there was a
 * composer to close.
 */
export const discardComposer = ({ username, mailPath, id }) => {
  const key = JSON.stringify([username, mailPath, id]);
  // The row discarded was a message being held for Undo. Discarding it is the
  // plainest way there is of saying "do not send this" -- and the message
  // went anyway: the row left Drafts, and the hold, which knew nothing of
  // that, fired on time. Taking the hold back is what the discard means.
  const held = pendingDrafts.get(key);
  if (held?.cancelHold) {
    held.cancelHold();
    held.discard({ focusOpener: false });
    return true;
  }
  const modal = openDrafts.get(key);
  if (!modal) return false;
  modal.discard({ focusOpener: false });
  return true;
};

/** Signing out must also close minimized drafts from the current account. */
export const closeComposers = () => {
  let allClosed = true;
  for (const modal of [...openDrafts.values()]) {
    modal.close();
    if (modal.panel.isConnected) {
      modal.restore();
      allClosed = false;
    }
  }
  // A message held for Undo is this account's too. Signing out is leaving,
  // and leaving keeps the draft rather than posting it once the hold runs
  // out -- with no session by then, or with whoever signed in next.
  if (allClosed) for (const held of [...pendingDrafts.values()]) held.cancelHold?.();
  return allClosed;
};

/** Save every open composer, minimized ones included, without closing it. */
export const saveOpenDrafts = () => {
  let saved = false;
  for (const modal of [...openDrafts.values()]) {
    if (modal.save?.()) saved = true;
  }
  return saved;
};

const deliver = async (message) => {
  // In the BkCad desktop the bridge carries the message to the host's SMTP
  // connection; on the web the Puter endpoint still takes it as posted.
  if (typeof puter !== 'undefined' && puter?.email?.send) {
    try {
      return await puter.email.send(message);
    } catch (e) {
      return { ok: false, status: 0, message: e?.message || t('Send failed.') };
    }
  }
  const response = await fetch(`${puter.APIOrigin}/email/send`, {
    method: 'POST',
    headers: {
      'content-type': 'message/rfc822',
      authorization: `Bearer ${puter.authToken}`,
    },
    body: message,
  });

  if (response.ok) return { ok: true };

  // The endpoint answers errors as JSON, but a 500 from elsewhere in the
  // stack may not be JSON at all.
  const detail = await response.json().catch(() => null);
  return {
    ok: false,
    status: response.status,
    message: detail?.message || detail?.error || tf('Send failed ({x}).', response.status),
  };
};

// `/email/send` rejects with 403 until the user has granted this app write
// access to their mailbox. Asking up front would mean a permission dialog on
// every launch, since the request always prompts — so ask only once the
// server has actually said no. The other 403 this endpoint returns (sending
// from an address that isn't yours) stays an ordinary error.
const needsMailAccess = (result) =>
  result.status === 403 && /write access/i.test(result.message);

/**
 * Whether a separator typed at the end of `text` would fall inside a single
 * address rather than between two. `"Doe, Jane" <jane@example.com>` holds a
 * comma that belongs to the name, and the same is true of anything between
 * angle brackets -- ending the address there would break one address into two
 * halves, neither of which is one.
 */
const midAddress = (text) =>
  (text.match(/"/g)?.length ?? 0) % 2 === 1
  || text.lastIndexOf('<') > text.lastIndexOf('>');

const requestMailWrite = (mailPath) => {
  const permission = `fs:${mailPath}:write`;
  return puter.perms?.request
    ? puter.perms.request(permission)
    : puter.ui.requestPermission({ permission });
};

/**
 * openCompose({ username, mailPath, prefill, onFiled }) — prefill carries
 * { to, subject, body } for replies; onFiled runs after the sent copy has
 * been written, so the Sent folder can pick it up. The server checks mailbox
 * write access before anything else in the request, so a 403 there is never a
 * partial send and the same message can safely be posted again once access is
 * granted.
 *
 * `contacts` is a function returning every address the header index has seen,
 * which is what To and Cc complete against. It is optional, and the field is
 * exactly what it was without one — a dialog opened with no address book
 * simply never has anything to offer.
 *
 * `signature` is the text to sign a new message with. It goes in where a mail
 * client puts one -- at the foot of a new message, and between the reply and
 * the quoted text in an answer -- and only into a message that is being
 * started here: a resumed draft already holds whatever it was signed with.
 *
 * `undoSend` is how many seconds a send is held before the message actually
 * goes, with an Undo in a toast for the length of it. Zero -- the default,
 * and what every earlier caller gets -- sends at once.
 */
export function openCompose({
  username, mailPath, prefill: given, onFiled, onReplied, drafts, draft, onDraftsChanged, contacts,
  signature = '', undoSend = 0,
}) {
  const pendingKey = (id) => JSON.stringify([username, mailPath, id]);
  if (draft?.id && pendingDrafts.has(pendingKey(draft.id))) {
    toast('This draft is already sending. Use Undo if it is still available, or wait for the result.', { iconName: 'info' });
    return pendingDrafts.get(pendingKey(draft.id));
  }
  const existing = draft?.id && openDrafts.get(pendingKey(draft.id));
  if (existing?.panel.isConnected) {
    existing.restore();
    return existing;
  }
  // Everything a second dialog over the same message needs, which is what
  // Undo on a held send opens.
  const reopenWith = {
    username, mailPath, onFiled, onReplied, drafts, onDraftsChanged, contacts, signature, undoSend,
  };
  // Opening a draft has nothing to prefill, and says so by passing null --
  // which a default parameter does not cover, so it is normalised here rather
  // than left to throw on the first property read.
  const prefill = given ?? {};
  // The desktop host signs the account in as the full mailbox address; the
  // web app still signs in with a bare Puter username.
  const at = username.indexOf('@');
  const sendingDomain = at > 0 ? username.slice(at + 1) : PUTER_DOMAINS[0];
  const fromAddress = at > 0 ? username : `${username}@${sendingDomain}`;
  // A resumed draft wins over a prefill: Reply always starts a new draft,
  // and the Compose pill continues the newest one.
  const start = {
    to: '', cc: '', subject: '', body: '', html: '', inReplyTo: '', references: '', repliedId: '',
    ...(draft ?? prefill),
  };
  if (typeof start.repliedId !== 'string') start.repliedId = '';
  // A message being started is signed; a draft was signed when it was
  // started, or was not, and either way that is what it says now. A prefill
  // that arrives as markup has been laid out by whoever built it, except a
  // reply quote built from the original HTML: that starts at the attribution
  // line and gets the same blank lines and signature slot as a text reply.
  // A forward quote does the same above its forwarded header. Nor is an
  // unsubscribe request signed: its body is whatever the list asked to see,
  // often a token on its own, and it is read by a machine that may want
  // exactly that and nothing above it.
  if (!draft && prefill.kind !== 'unsubscribe') {
    const quotedHtml = prefill.kind === 'reply' || prefill.kind === 'replyAll' || prefill.kind === 'forward';
    if (start.html && quotedHtml) {
      start.html = withHtmlSignature(start.html, signature);
    } else if (!start.html) {
      if (hasRichSignature(signature)) {
        const body = String(start.body ?? '');
        start.html = body.trim()
          ? withHtmlSignature(textToHtml(body.replace(/^\n+/, '')), signature)
          : signatureHtmlStart(signature);
        start.body = '';
      } else {
        start.body = withSignature(start.body, signature);
      }
    }
  }
  // References travel as a string in the draft store and as an array from a
  // reply; buildMessage takes either.
  const references = Array.isArray(start.references)
    ? start.references.join(' ')
    : start.references;
  const draftId = draft?.id ?? crypto.randomUUID();
  let closed = false;
  let discarded = false;
  let sending = false;
  let restoringFiles = false;
  let filesSaving = false;
  let filesSaved = false;
  let filesRevision = 0;
  let missingFiles = draft?.attachments || 0;
  let restoreGeneration = 0;
  let restoreCancelledRegular = false;
  let restoreSnapshotDirty = false;
  let warnedOnClose = false;
  let reviewed = null;
  let dockItem = null;
  const removeDockItem = () => {
    const dock = dockItem?.parentElement;
    dockItem?.remove();
    dockItem = null;
    if (dock && !dock.children.length) {
      dock.remove();
      document.documentElement.classList.remove('has-compose-dock');
    }
  };

  /**
   * What the dialog opened with, in the shape a draft is judged in. Set once
   * the prefill is in place -- its attachments included, so a forward's files
   * count as part of what it arrived with -- and only for a message being
   * started here: a resumed draft was written already, by definition.
   */
  let untouchedKey = null;
  const keyOf = (entry) => JSON.stringify([
    entry.to, entry.cc, entry.subject, entry.body, entry.attachments, entry.inlineImages ?? 0,
  ]);

  // A draft with nothing in it but the signature every message starts with is
  // a draft with nothing in it: opening Compose and closing it again has
  // written nothing, and must not leave a row in Drafts saying who the writer
  // is. The same goes for a reply, a forward or an address clicked in a body
  // that is closed before a word is typed into it: what it holds is the quote
  // of a message nobody answered, and it left a row in Drafts for every reply
  // opened by mistake -- with a "Draft saved" for good measure.
  const blank = (entry) => (untouchedKey !== null && keyOf(entry) === untouchedKey)
    || isEmptyDraft(isSignatureOnly(entry.body, signature) ? { ...entry, body: '' } : entry);

  /**
   * The address book, merged once for the life of the dialog rather than once
   * per keystroke: the index behind it holds thousands of messages carrying
   * tens of thousands of addresses, and the deduped list is a few hundred.
   * Built on the first character typed rather than on open, so a dialog nobody
   * addresses never pays for it -- and left alone afterwards, because a
   * contact learned while this message was being written is not one anybody is
   * waiting to be offered.
   */
  let book = null;
  const addressBook = () => (book ??= contacts ? mergeContacts(contacts()) : []);

  /**
   * The name the address book has for an address, or nothing. A chip shows it
   * in place of the address, because `ana@meridianlabs.example` is who to a
   * machine and "Ana Petrova" is who to the person writing -- the address is
   * still there, in the tooltip and underneath, and is what the message is
   * sent to. Looked up through a map built once, since a reply arrives with
   * its recipients already on it and should not pay a search per chip.
   */
  let byEmail = null;
  const nameFor = (address) => {
    if (!contacts) return '';
    byEmail ??= new Map(addressBook().map((contact) => [contact.email, contact]));
    return byEmail.get(String(address).trim().toLowerCase())?.name || '';
  };

  const field = (id, label, value, placeholder, onEnter) => {
    const input = el('input', {
      id, type: 'text', autocomplete: 'off', value, placeholder: t(placeholder),
      // Editing the field the error points at retracts the error, rather
      // than leaving a stale red underline until the next send.
      oninput: () => {
        if (input.getAttribute('aria-invalid')) clearProblem();
        queueSave();
      },
      onkeydown: (event) => {
        if (event.isComposing || event.keyCode === 229) return;
        if (event.key !== 'Enter' || event.metaKey || event.ctrlKey) return;
        event.preventDefault();
        onEnter?.();
      },
    });
    return { input, row: el('div.compose-field', {}, el('label', { htmlFor: id }, label), input) };
  };

  /**
   * A recipient field: To and Cc.
   *
   * A message can go to any number of people, and the field is a list rather
   * than a line of prose to say so. Each address entered becomes a chip that
   * can be removed on its own -- so taking one name off a message of six is a
   * click, not an exercise in editing a comma-separated string without
   * breaking the addresses either side of it.
   *
   * An address is entered by typing it and pressing Enter, or by typing a
   * comma or semicolon after it, or by pasting a list of them in any of the
   * forms another mail client hands out: `a@b.co, c@d.co`, or names and
   * angle brackets, or a mix. Pasting one address alone leaves it as text,
   * because a half-typed address that turns into a chip the moment it is
   * pasted cannot be corrected without deleting it first. Backspace on an
   * empty input takes the last chip back into it, which is what corrects a
   * typo without retyping the whole address.
   *
   * Whether something is an address is now answered where it is entered:
   * an entry that names no address is chipped as an error immediately,
   * rather than being reported at the end of a send that was refused for it.
   * Duplicates collapse, because two identical chips are two copies of one
   * message to one person.
   *
   * Underneath it is still the single comma-separated string that a draft
   * stores, that `parseAddresses` reads, and that every caller of this field
   * already expects -- `value()` composes the chips and whatever is still
   * being typed back into one.
   *
   * Typing into it completes against the addresses the app has already seen
   * (contacts.js). The best match starts highlighted, so Enter takes it, while
   * the arrow keys move through the list and Escape puts it away to keep the
   * address that was typed.
   */
  const recipientField = (id, label, value, placeholder) => {
    const recipients = parseAddresses(value);

    // The offered contacts, and which one the keyboard is on (-1 for none).
    const listId = `${id}-suggestions`;
    const optionId = (index) => `${listId}-${index}`;
    const list = el('ul.suggestions', { id: listId, role: 'listbox', hidden: true });
    let offered = [];
    let active = -1;

    const input = el('input', {
      id, type: 'text', autocomplete: 'off', placeholder: t(placeholder),
      /**
       * A phone keyboard's defaults are written for prose, and an address is
       * not prose. Left alone, iOS and Android capitalised the first letter of
       * every address typed here, autocorrected the domain of anything that
       * looked like a misspelling, and offered no `@` without a trip to the
       * symbols layer -- so a field whose entire vocabulary is
       * `name@host.tld` was the hardest field in the app to type into.
       *
       * `inputmode` rather than `type="email"`: the field takes a whole list,
       * and names with angle brackets in it, so the browser's own idea of one
       * address per box is not the shape of what goes here.
       */
      inputmode: 'email',
      autocapitalize: 'off',
      autocorrect: 'off',
      // ARIA's combobox: an input that owns a list of options, one of which
      // may be current without focus ever leaving the input.
      role: 'combobox', 'aria-autocomplete': 'list', 'aria-expanded': 'false',
      'aria-controls': listId,
      oninput: () => {
        if (input.getAttribute('aria-invalid')) clearProblem();
        queueSave();
        suggest();
      },
      onkeydown: (event) => {
        if (event.isComposing || event.keyCode === 229) return;
        if (!list.hidden && handleSuggestionKey(event)) return;
        const typed = input.value.trim();
        if ((event.key === ',' || event.key === ';') && !midAddress(input.value)) {
          // A separator's whole job is to end an address, so it never
          // reaches the field as a character of one.
          event.preventDefault();
          if (typed) commit();
          return;
        }
        // Enter ends the address being typed, and does nothing else.
        //
        // It used to fall through on an empty field to the form's own
        // meaning for Enter, which is send -- so a second press after
        // entering an address, or one press after removing the last, sent
        // the message. That is the one action in this dialog nobody can take
        // back, one stray keystroke away, in the field where the same key's
        // other meaning is "yes, that address".
        if (event.key === 'Enter') {
          event.preventDefault();
          if (typed) commit();
          return;
        }
        // Backspace on an empty field takes the last chip back to be
        // corrected -- which is what pressing a chip does, to that chip. The
        // same path, so the two say the same thing and mean the same thing.
        if (event.key === 'Backspace' && !input.value && recipients.length) {
          event.preventDefault();
          editChip(recipients[recipients.length - 1]);
        }
      },
      onpaste: (event) => {
        const text = event.clipboardData?.getData('text') ?? '';
        if (!/[,;\n]/.test(text)) return;
        event.preventDefault();
        // Where the paste goes, over whatever was selected -- as a paste
        // anywhere else does. Added to the end of the field instead, a list
        // pasted over a half-typed address was joined onto it.
        const { value } = input;
        const from = input.selectionStart ?? value.length;
        const to = input.selectionEnd ?? value.length;
        commit(value.slice(0, from) + text + value.slice(to));
      },
      // Moving on ends the address too: clicking Send with a name still in
      // the field is sending to that name, not abandoning it.
      onblur: () => {
        hideSuggestions();
        commit();
      },
    });
    // Set rather than passed: `el` drops a `false` outright, and the string
    // 'false' would come back through the IDL attribute as true.
    input.spellcheck = false;

    /**
     * What just happened to the list, for someone who cannot see it happen.
     *
     * A line of its own rather than a live region wrapped around the field:
     * the completion list lives inside that field, so every keystroke that
     * offered six names read all six of them back on top of everything the
     * combobox was already saying. What is worth hearing is the change -- one
     * address on, one address off, and how many there are now.
     */
    const spoken = el('span.sr-only', { role: 'status', 'aria-live': 'polite' });
    const held = (count) => tf(count === 1 ? '{x} recipient' : '{x} recipients', count);
    const announce = (text) => { spoken.textContent = `${text} ${held(recipients.length)}.`; };

    const box = el('div.recipient-box', {
      role: 'group',
      'aria-label': `${label} recipients`,
      // The box is as wide as the row but the input inside it is only as wide
      // as the space left over, so clicking the gap has to reach the input --
      // otherwise most of a half-empty field is dead to the pointer.
      onmousedown: (event) => {
        if (event.target !== box) return;
        event.preventDefault();
        input.focus();
      },
    }, input, list);

    const drop = (address) => {
      const at = recipients.indexOf(address);
      if (at < 0) return;
      recipients.splice(at, 1);
      render();
      announce(tf('{x} removed.', address));
      queueSave();
      if (input.getAttribute('aria-invalid')) clearProblem();
      // The control that was pressed has just been removed, so the keyboard
      // has to be handed somewhere -- and the input is where this field is
      // written.
      input.focus();
    };

    /**
     * Take a recipient back into the input to be corrected.
     *
     * `bo@exmaple.com`, second of five, could be deleted and typed again from
     * nothing, and that was all: the field could say an address was wrong and
     * offer no way to fix it short of retyping the whole thing. Backspace
     * already does exactly this for the last chip -- which is the same
     * gesture, and was only ever available at one end of the list.
     *
     * Whatever is half-typed is ended first, so the two never run together
     * into one line that is neither address.
     */
    const editChip = (address) => {
      commit();
      drop(address);
      input.value = address;
      input.focus();
    };

    const chipFor = (address) => {
      const bad = !ADDRESS_RE.test(address);
      // Who this is, where the address book knows: the name is what is shown,
      // and the address is what is meant.
      const name = bad ? '' : nameFor(address);
      const who = name ? `${name} <${address}>` : address;
      // A red chip that says only the address leaves the reader to guess what
      // is wrong with it, and a screen reader hears nothing at all -- the mark
      // was a colour and an icon and no words.
      const why = bad ? tf('{x} is not an email address', address) : who;
      return el(`span.chip.recipient-chip${bad ? '.is-error' : ''}${name ? '.is-named' : ''}`, {
        // What the chip stands for, so a rebuild can leave the ones that have
        // not changed exactly where they are.
        dataset: { address },
      },
        // One tab stop per recipient, carrying both of the things there are to
        // do with one. The remove button beside it is the pointer's way to the
        // second, and is out of the tab order rather than doubling the walk
        // through a field of six names.
        el('button.chip-edit', {
          type: 'button',
          'aria-label': tf('{x}. Press Enter to correct it, Delete to remove it.', why),
          title: bad ? tf('{x} — click to correct it', why) : tf('{x} — click to edit', who),
          onmousedown: (event) => event.preventDefault(),
          onclick: () => editChip(address),
          onkeydown: (event) => {
            if (event.key !== 'Backspace' && event.key !== 'Delete') return;
            event.preventDefault();
            drop(address);
          },
        },
          bad && el('span.chip-icon', { html: icon('alert', 13) }),
          el('span.chip-name', {}, raw(name || address)),
        ),
        el('button.chip-remove', {
          type: 'button', html: icon('x', 13), tabindex: -1,
          'aria-label': tf('Remove {x}', address), title: tf('Remove {x}', address),
          // Pressing a control that belongs to this field is not leaving it.
          // Without this the press blurs the input, blurring commits whatever
          // was half-typed, committing rebuilds every chip -- and the button
          // under the pointer is gone before the click it was waiting for.
          // The address was never removed, and a fragment nobody finished
          // typing became a chip of its own instead.
          onmousedown: (event) => event.preventDefault(),
          onclick: () => drop(address),
        }),
      );
    };

    const render = () => {
      const chips = [...box.querySelectorAll('.recipient-chip')];

      // A chip already standing for the right address is left exactly as it
      // is. Replacing one that has not changed would drop the focus a
      // keyboard user has on its remove button, and take the click a pointer
      // user has already started on it.
      let index = 0;
      for (; index < recipients.length; index++) {
        if (chips[index]?.dataset.address === recipients[index]) continue;
        const fresh = chipFor(recipients[index]);
        if (chips[index]) chips[index].replaceWith(fresh);
        else box.insertBefore(fresh, input);
      }
      for (const extra of chips.slice(index)) extra.remove();

      // The placeholder is an example of what to put here, so it goes once
      // there are examples on the row already.
      input.placeholder = recipients.length ? '' : t(placeholder);
    };

    // Returns whether anything was taken out of the input, which is what
    // decides between saving the draft and leaving it alone.
    const commit = (text = input.value) => {
      const added = parseAddresses(text);
      if (!added.length) return false;
      const fresh = [];
      for (const address of added) {
        const key = address.toLowerCase();
        if (recipients.some((already) => already.toLowerCase() === key)) continue;
        recipients.push(address);
        fresh.push(address);
      }
      input.value = '';
      // An address entered is the end of the search for one. Nothing here
      // types, so no fresh list is coming to replace a stale one.
      hideSuggestions();
      render();
      // A duplicate that collapsed is worth saying too: the field looks
      // unchanged, and the reason is that the address was already on it.
      announce(fresh.length ? tf('{x} added.', fresh.join(', ')) : t('Already on the message.'));
      queueSave();
      if (input.getAttribute('aria-invalid')) clearProblem();
      return true;
    };

    // -- completing against the address book ---------------------------------

    const paintActive = () => {
      [...list.children].forEach((option, index) => {
        option.classList.toggle('is-active', index === active);
        option.setAttribute('aria-selected', String(index === active));
      });
      // Which option is current is said on the input, because that is where
      // focus is and where a screen reader is listening.
      if (active < 0) input.removeAttribute('aria-activedescendant');
      else input.setAttribute('aria-activedescendant', optionId(active));
      list.children[active]?.scrollIntoView?.({ block: 'nearest' });
    };

    const hideSuggestions = () => {
      if (list.hidden) return;
      list.hidden = true;
      offered = [];
      active = -1;
      input.setAttribute('aria-expanded', 'false');
      input.removeAttribute('aria-activedescendant');
    };

    /**
     * Offer what the app has seen that matches what is being typed.
     *
     * Nothing is offered for an empty field, and the reason is the dialog
     * itself: opening Compose focuses To, and a list of names unfurling over
     * the form every time would not be a suggestion but a lid. Nothing is
     * offered mid-address either -- inside quotes or angle brackets the
     * characters being typed are part of a name, not a search for one.
     */
    const suggest = () => {
      const typed = input.value.trim();
      if (!typed || midAddress(input.value)) return hideSuggestions();

      offered = rankContacts(addressBook(), typed, { exclude: recipients });
      if (!offered.length) return hideSuggestions();

      clear(list);
      append(list, offered.map((contact, index) => el('li.suggestion', {
        id: optionId(index),
        role: 'option',
        'aria-selected': 'false',
        // Taking focus off the input would blur it, and blurring commits what
        // is in it and puts this list away -- before the click ever landed on
        // an option. So the press never moves focus at all.
        onmousedown: (event) => event.preventDefault(),
        onclick: () => accept(index),
      },
        el('span.avatar.avatar-sm', {
          'aria-hidden': 'true',
          style: { '--hue': hueFor(contact.email) },
        }, initialFor(contact.name || contact.email)),
        el('span.suggestion-who', {},
          contact.name && el('span.suggestion-name', {}, raw(contact.name)),
          el('span.suggestion-address', {}, raw(contact.email)),
        ),
      )));

      // The best match starts highlighted so Enter takes it; an arrow key
      // moves the highlight and Escape puts the list away.
      active = 0;
      list.hidden = false;
      input.setAttribute('aria-expanded', 'true');
      paintActive();
    };

    const accept = (index) => {
      const contact = offered[index];
      if (!contact) return false;
      hideSuggestions();
      // The chip holds a bare address -- that is what `parseAddresses` keeps
      // and what a draft stores -- so the name is what the list showed, not
      // something that then has to survive a round trip through the field.
      commit(contact.email);
      input.focus();
      return true;
    };

    /** Returns whether the open list answered this key, and the field must not. */
    const handleSuggestionKey = (event) => {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        const step = event.key === 'ArrowDown' ? 1 : -1;
        // From nothing highlighted, Down reaches the first and Up the last.
        active = active < 0
          ? (step > 0 ? 0 : offered.length - 1)
          : (active + step + offered.length) % offered.length;
        paintActive();
        return true;
      }
      if (event.key === 'Escape') {
        // The dialog's own Escape closes it, and this one must not reach
        // that: putting the list away is the whole of what was asked for.
        event.preventDefault();
        event.stopPropagation();
        hideSuggestions();
        return true;
      }
      if ((event.key === 'Enter' || event.key === 'Tab') && active >= 0) {
        // Tab is the modal's focus trap as well as this list's accept key, so
        // it is stopped here rather than left to do both.
        event.preventDefault();
        event.stopPropagation();
        accept(active);
        return true;
      }
      // Anything else -- a character, a comma, Backspace -- belongs to the
      // field, which will ask for a fresh list on the way out.
      return false;
    };

    render();
    return {
      input,
      commit,
      value: () => [...recipients, input.value.trim()].filter(Boolean).join(', '),
      row: el('div.compose-field.compose-recipients', {},
        el('label', { htmlFor: id }, label), box, spoken),
    };
  };

  const to = recipientField(idFor('compose-to'), 'To', start.to, 'someone@example.com');
  const cc = recipientField(idFor('compose-cc'), 'Cc', start.cc, 'optional');
  // Enter in the subject goes to the message, the way it does in every other
  // mail client -- rather than submitting the form, which on a message with a
  // recipient and a subject and nothing written yet is a send.
  const subject = field(idFor('compose-subject'), 'Subject', start.subject, '',
    () => focusMessage());

  // A subject nobody has written yet is named after the first file attached: the
  // file usually *is* the message. Anything typed in the field -- a draft that
  // arrived with a subject, or a subject the writer wrote and then cleared --
  // stays theirs, so this only ever fills a field that is empty and untouched.
  let subjectTouched = Boolean(String(start.subject ?? '').trim());
  subject.input.addEventListener('input', () => { subjectTouched = true; });
  const suggestSubject = (filename) => {
    if (subjectTouched || subject.input.value.trim()) return;
    const inferred = subjectFromFilename(filename);
    if (!inferred) return;
    subject.input.value = inferred;
    if (subject.input.getAttribute('aria-invalid')) clearProblem();
    queueSave();
  };
  const editor = createEditor({
    label: 'Message body',
    placeholder: 'Write your message…',
    onInput: () => {
      if (syncInlineImages(editor.getHtml())) saveFiles();
      syncDraftNote();
      queueSave();
    },
    onImages: (files) => addInlineImages(files.map((file) => ({
      filename: file.name, type: file.type, size: file.size, read: () => readBlob(file),
    }))),
    onFiles: (files) => addFiles(files),
    // A worksheet's pictures reach the clipboard as `file:` links this page may
    // not follow; the desktop reads the clipboard itself, pictures and all.
    onLocalFilePaste: () => pasteClipboard(),
  });

  // A draft written before there was an editor -- and a reply or forward
  // whose quoted text was built as text -- arrives with a body and no markup.
  if (start.html) editor.setHtml(start.html);
  else editor.setText(start.body);
  editor.separateQuote();

  // Where the writing happens. A reply and a forward both arrive with text
  // already in them and are both written above it; everything else is written
  // from the end of what is there.
  const writesAbove = !draft && Boolean(start.body || start.html);
  const focusMessage = () => (writesAbove ? editor.focusStart() : editor.focusOwnEnd());

  // -- autosave --------------------------------------------------------------

  const currentDraft = () => {
    const html = editor.getHtml();
    syncInlineImages(html);
    return {
      id: draftId,
      domain: sendingDomain,
      to: to.value(),
      cc: cc.value(),
      subject: subject.input.value,
      // Both, and not only the markup: `body` is what the drafts folder shows
      // as a preview line and what decides whether a draft counts as empty,
      // and it is what a draft saved before there was an editor holds.
      body: htmlToText(html),
      html,
      inReplyTo: start.inReplyTo,
      references,
      repliedId: start.repliedId,
      // The count detects missing files if attachment storage is unavailable.
      attachments: attachments.length + missingFiles,
      inlineImages: inlineImages.length + missingInlineCount(html),
    };
  };

  let saveTimer = null;
  let stored = false;     // whether the store currently holds this draft
  let saveFailed = false; // a quota error: the draft is only in this dialog
  let sent = false;       // a sent message must not come back as a draft
  /**
   * The draft as the store last received it, so a save that would write the
   * same thing again is not made. Every way out of the dialog flushes --
   * close, minimize, the tab going hidden, the page unloading -- and each of
   * them stamped the draft anew whether or not a word had changed: a draft
   * opened to look at and closed again jumped to the top of Drafts with the
   * time of the look, and "Draft saved" was said about a save of nothing.
   */
  let lastSaved = null;
  let wrote = false;      // whether this dialog has stored anything
  const saveState = el('span.compose-save-state', { role: 'status', 'aria-live': 'polite' });
  const updateSaveState = () => {
    saveState.textContent = saveFailed ? t('Draft could not be saved')
      : restoringFiles ? t('Loading attachments…')
      : filesSaving ? t('Saving attachments…')
      : (attachments.length || inlineImages.length) && !filesSaved
        ? (stored ? t('Text saved · attachments not saved') : t('Attachments not saved'))
      : stored ? t('Draft saved on this device') : '';
    saveState.classList.toggle('error', saveFailed);
  };

  /**
   * `keep` stores the draft even where nothing was written into it. A message
   * on its way is kept whatever it says: the hold promises that leaving the
   * page keeps the draft, and a reply sent as the bare quote is still a
   * message the writer chose to send.
   *
   * That holds for every flush while the message is going, not only the one
   * the send itself makes: closing the dialog flushes too, and it judged the
   * draft afresh. A reply sent without a word typed above the quote reads as
   * untouched, so the close that follows a held send -- or a close during a
   * send still in flight -- took the draft the send had just stored straight
   * back out, and leaving the page in those seconds lost the message: not
   * sent, not kept.
   */
  const flushSave = (options) => {
    clearTimeout(saveTimer);
    if (sent || discarded || !drafts) return;
    const entry = currentDraft();
    const keep = options?.keep === true || holding || sending;
    if (!keep && blank(entry)) {
      // Emptying every field is a way of discarding it.
      if (stored) {
        drafts.remove(draftId);
        stored = false;
        lastSaved = null;
        onDraftsChanged?.();
      }
      saveFailed = false;
      updateSaveState();
      return;
    }
    const key = JSON.stringify(entry);
    if (stored && !saveFailed && key === lastSaved) {
      updateSaveState();
      return;
    }
    saveFailed = !drafts.save(entry);
    stored = !saveFailed;
    if (stored) {
      lastSaved = key;
      wrote = true;
    }
    updateSaveState();
    onDraftsChanged?.();
  };

  // Typing writes on a debounce rather than per keystroke, and every close
  // path flushes, so what is stored is never more than a moment behind.
  const queueSave = () => {
    if (sent || discarded || sending) return;
    warnedOnClose = false;
    clearTimeout(saveTimer);
    if (drafts) saveState.textContent = t('Saving…');
    saveTimer = setTimeout(flushSave, 600);
  };

  const forget = () => {
    clearTimeout(saveTimer);
    if (!drafts) return;
    const had = stored || Boolean(drafts.get(draftId));
    drafts.remove(draftId);
    stored = false;
    if (had) onDraftsChanged?.();
  };

  // -- attachments -----------------------------------------------------------

  // One entry per attached file: bytes stay null until the read resolves,
  // which is what the "Reading…" chip and the send-time wait are about.
  const attachments = [];
  // Inline pictures live in the body, not the attachment box, but their bytes
  // are snapshotted alongside attachments so drafts keep them across reloads.
  const inlineImages = [];
  const discardedInline = new Map();
  const inlineDomain = /^[A-Za-z0-9.-]+$/.test(sendingDomain) ? sendingDomain : 'bkcad.local';
  const newInlineCid = () => `${crypto.randomUUID()}@${inlineDomain}`;
  const inlineMime = (declared, bytes, filename) => {
    let type = inlineImageType(declared, bytes, filename);
    if (!isRasterImageType(type)) type = inlineImageType('', bytes, filename);
    return isRasterImageType(type) ? type : '';
  };
  const releaseInline = (image) => {
    if (image?.url) {
      try { URL.revokeObjectURL(image.url); } catch {}
    }
    if (image) {
      image.url = null;
      image.src = null;
    }
  };
  const inlineSrc = (image) => {
    if (image.src) return image.src;
    try {
      if (typeof URL?.createObjectURL === 'function' && typeof Blob === 'function') {
        image.url = URL.createObjectURL(new Blob([image.bytes], { type: image.type }));
        image.src = image.url;
        return image.src;
      }
    } catch { /* fall back to an inline data URL */ }
    image.src = `data:${image.type};base64,${bytesToBase64(image.bytes)}`;
    return image.src;
  };
  const syncInlineImages = (html) => {
    const refs = referencedCids(html);
    let changed = false;
    for (let i = inlineImages.length - 1; i >= 0; i--) {
      const image = inlineImages[i];
      if (refs.has(image.cid)) continue;
      if (image.bytes) discardedInline.set(image.cid, {
        cid: image.cid, filename: image.filename, type: image.type, bytes: image.bytes,
      });
      releaseInline(image);
      inlineImages.splice(i, 1);
      changed = true;
    }
    for (const cid of refs) {
      const held = discardedInline.get(cid);
      if (!held || inlineImages.some((image) => image.cid === cid)) continue;
      const image = inlineRecord(held);
      if (!image) continue;
      discardedInline.delete(cid);
      editor.resolveInlineImages([{ cid: image.cid, src: inlineSrc(image) }]);
      changed = true;
    }
    return changed;
  };
  const missingInlineCount = (html = editor.getHtml()) => {
    const refs = referencedCids(html);
    if (!refs.size) return 0;
    const known = new Set(inlineImages.filter((image) => image.bytes).map((image) => image.cid));
    let missing = 0;
    for (const cid of refs) if (!known.has(cid)) missing += 1;
    return missing;
  };
  const inlineRecord = ({ cid, filename, type, bytes }) => {
    if (!isInlineCid(cid) || !(bytes instanceof Uint8Array)) return null;
    if (inlineImages.some((image) => image.cid === cid)) return null;
    const safeType = inlineMime(type, bytes, filename);
    if (!safeType) return null;
    const image = {
      id: ++nextId,
      cid,
      filename: safeFilename(filename || 'image'),
      type: safeType,
      bytes,
      size: bytes.length,
      src: null,
      url: null,
    };
    inlineImages.push(image);
    discardedInline.delete(cid);
    return image;
  };
  const reservedFileBytes = () => [
    ...attachments.filter((item) => !item.error),
    ...inlineImages.filter((item) => !item.error),
  ].reduce((sum, item) => sum + (item.bytes?.length ?? item.size ?? 0), 0);

  const saveFiles = () => {
    if (closed || sent || discarded || restoringFiles) return;
    const revision = ++filesRevision;
    filesSaving = false;
    filesSaved = false;
    const pending = attachments.some((item) => !item.bytes || item.error)
      || inlineImages.some((item) => !item.bytes || item.error);
    if (!drafts?.saveAttachments || pending) {
      updateSaveState();
      return;
    }
    filesSaving = true;
    const snapshot = [
      ...attachments.map(({ filename, type, bytes }) => ({ filename, type, bytes })),
      ...inlineImages.map(({ filename, type, bytes, cid }) => ({
        filename, type, bytes, inline: true, cid,
      })),
    ];
    updateSaveState();
    Promise.resolve(drafts.saveAttachments(draftId, snapshot))
      .then((ok) => { if (revision === filesRevision) filesSaved = ok !== false; })
      .catch(() => { if (revision === filesRevision) filesSaved = false; })
      .finally(() => {
        if (revision !== filesRevision) return;
        filesSaving = false;
        // Closing already saved the text. A late file write must not replace
        // newer edits made after reopening this same draft.
        if (!closed) flushSave();
      });
  };
  let nextId = 0;

  const fileInput = el('input', {
    type: 'file', multiple: true, hidden: true, tabindex: -1,
    onchange: () => {
      addFiles([...fileInput.files]);
      // Without this, picking the same file twice fires no change event.
      fileInput.value = '';
    },
  });

  // The box's heading -- a paperclip and the running total -- kept as one node
  // at the start of the list rather than rebuilt: the chips after it are
  // addressed by position.
  const attachTotal = el('p.attach-total');
  const attachHead = el('div.compose-attachments-head', {},
    el('span.compose-attachments-icon', { html: icon('paperclip', 15) }),
    attachTotal,
  );

  const attachList = el('div.compose-attachments', {
    role: 'group', 'aria-label': 'Attachments', hidden: true,
  }, attachHead);

  /**
   * One node per file, built once and repainted as its read lands.
   *
   * The list used to be thrown away and rebuilt on every change, and one of
   * the changes is "another file finished reading" -- which happens on its own
   * schedule, while the writer is doing something else. A chip replaced under
   * a pointer takes the click that had already started on it: pressing Remove
   * on one file did nothing at all if a second file's read landed in the
   * moment between the press and its release. Under the keyboard it took the
   * focus instead.
   */
  const attachChip = (item) => {
    const name = safeFilename(item.filename);
    const size = el('span.chip-size');
    const chip = el('span.chip', {},
      el('span.chip-icon'),
      el('span.chip-name', { title: name }, raw(name)),
      size,
      el('button.chip-remove', {
        type: 'button', html: icon('x', 14),
        'aria-label': tf('Remove {x}', name), title: tf('Remove {x}', name),
        onclick: () => {
          attachments.splice(attachments.indexOf(item), 1);
          renderAttachments();
          saveFiles();
          queueSave();
          if (status.classList.contains('error')) clearProblem();
          attachBtn.focus();
        },
      }),
    );

    item.node = chip;
    item.paint = () => {
      const pending = !item.bytes && !item.error;
      chip.classList.toggle('is-error', Boolean(item.error));
      chip.setAttribute('aria-busy', String(pending));
      size.classList.toggle('loading-delayed', pending && !item.size);
      // Keep the icon container: repainting a different attachment must not
      // restart this pending file's delayed spinner.
      const glyph = item.error ? 'alert' : 'paperclip';
      if (chip.firstChild.dataset.icon !== glyph) {
        chip.firstChild.dataset.icon = glyph;
        chip.firstChild.innerHTML = icon(glyph, 14);
      }
      size.textContent = item.error ? (typeof item.error === 'string' ? item.error : t('Could not be read'))
        : item.bytes || item.size ? formatSize(item.bytes?.length ?? item.size)
        : t('Reading…');
    };
    return chip;
  };

  const renderAttachments = () => {
    attachList.hidden = attachments.length === 0;

    attachments.forEach((item, index) => {
      const node = item.node ?? attachChip(item);
      item.paint();
      // Slot 0 is the heading; the chips follow it.
      const at = attachList.children[index + 1];
      if (at !== node) attachList.insertBefore(node, at ?? null);
    });
    // Whatever is left after the last chip is a file that has been taken off
    // the message.
    while (attachList.children.length > attachments.length + 1) {
      attachList.children[attachments.length + 1].remove();
    }

    const total = attachments.reduce((sum, a) => sum + (a.bytes?.length ?? 0), 0);
    const over = total > MAX_ATTACHMENT_BYTES;
    attachTotal.className = `attach-total${over ? ' over' : ''}`;
    attachTotal.textContent =
      tf(attachments.length === 1 ? '{x} attachment · {x}' : '{x} attachments · {x}', attachments.length, formatSize(total))
      + (over ? tf(' of {x} allowed', formatSize(MAX_ATTACHMENT_BYTES)) : '');
  };

  // `read` is a thunk so a large file is only pulled into memory once, and
  // the same code covers a local File and a Puter FSItem.
  const attach = ({ filename, type, read, size }) => {
    if (closed || sending || sent || discarded) return;
    if (restoringFiles) { setStatus(t('Wait for draft attachments to load.'), 'error'); return; }
    // What the files already accepted take up. A file refused for its size
    // is not going anywhere, and counting it refused every file after it --
    // still, after it had been removed, since they kept the mark.
    const reserved = reservedFileBytes();
    const item = {
      id: ++nextId,
      filename: filename || 'attachment',
      type: type || 'application/octet-stream',
      bytes: null,
      error: null,
      size: Number(size) || 0,
    };
    attachments.push(item);
    renderAttachments();
    queueSave();
    ++filesRevision;
    filesSaving = false;
    filesSaved = false;
    if (size > MAX_ATTACHMENT_BYTES || reserved + (Number(size) || 0) > MAX_ATTACHMENT_BYTES) {
      item.error = t('File exceeds the attachment limit');
      renderAttachments();
      setStatus(tf('Attachments exceed {x}. Remove a file to continue.', formatSize(MAX_ATTACHMENT_BYTES)), 'error');
      return;
    }
    // Picked, pasted or dropped: the way a file arrives does not matter, an empty
    // subject takes its name from it either way.
    suggestSubject(filename);
    Promise.resolve().then(read)
      .then((bytes) => { item.bytes = bytes; })
      .catch(() => { item.error = true; })
      .finally(() => {
        if (attachments.includes(item)) {
          renderAttachments();
          saveFiles();
        }
      });
  };

  const addFiles = (files) => {
    for (const file of files) {
      attach({ filename: file.name, type: file.type, size: file.size, read: () => readBlob(file) });
    }
  };

  /**
   * Read pasted images into the body as inline pictures. Each gets a
   * Content-ID that the editor shows as a short local preview URL and the
   * outgoing HTML references as `cid:`; the bytes are saved with the draft
   * and sent as `multipart/related` parts. A file that turns out not to be a
   * raster image falls back to an ordinary attachment rather than vanishing.
   */
  const addInlineImages = async (entries) => {
    if (closed || sending || sent || discarded) return 0;
    if (restoringFiles) { setStatus(t('Wait for draft attachments to load.'), 'error'); return 0; }
    let inserted = 0;
    for (const entry of entries) {
      if (closed || sending || sent || discarded) break;
      const filename = safeFilename(entry?.filename || 'image.png');
      const declared = String(entry?.type || '');
      const size = Number(entry?.size) || 0;
      if (size > MAX_ATTACHMENT_BYTES || reservedFileBytes() + size > MAX_ATTACHMENT_BYTES) {
        setStatus(tf('Attachments exceed {x}. Remove a file to continue.', formatSize(MAX_ATTACHMENT_BYTES)), 'error');
        continue;
      }
      let raw;
      try {
        raw = await entry.read();
      } catch {
        setStatus(t('Could not add the pasted image.'), 'error');
        continue;
      }
      if (closed || sending || sent || discarded) break;
      const bytes = raw instanceof Uint8Array ? raw : new Uint8Array(raw ?? []);
      const type = inlineMime(declared, bytes, filename);
      if (!type) {
        attach({
          filename,
          type: declared || 'application/octet-stream',
          size: bytes.length,
          read: async () => bytes,
        });
        continue;
      }
      if (bytes.length > MAX_ATTACHMENT_BYTES || reservedFileBytes() + bytes.length > MAX_ATTACHMENT_BYTES) {
        setStatus(tf('Attachments exceed {x}. Remove a file to continue.', formatSize(MAX_ATTACHMENT_BYTES)), 'error');
        continue;
      }
      const image = inlineRecord({ cid: newInlineCid(), filename, type, bytes });
      if (!image) continue;
      const src = inlineSrc(image);
      if (!editor.insertImage({ cid: image.cid, src, alt: image.filename })) {
        inlineImages.splice(inlineImages.indexOf(image), 1);
        releaseInline(image);
        setStatus(t('Could not add the pasted image.'), 'error');
        continue;
      }
      inserted += 1;
    }
    if (inserted) {
      reviewed = null;
      clearProblem();
      setStatus('');
      ++filesRevision;
      filesSaving = false;
      filesSaved = false;
      updateSaveState();
      saveFiles();
      queueSave();
    }
    return inserted;
  };

  /**
   * Take over the pictures a pasted worksheet carried in its cells. The desktop
   * cannot hand them over as links -- they point into a temporary folder the
   * page may not read, and which is gone by the time the message is read -- so
   * it rewrote each one to `bkcad-clip:<id>` and holds its bytes. Here each
   * becomes an inline picture like any other pasted image: re-sent with the
   * message, drawn in the cell it came from. A picture whose bytes cannot be
   * had is dropped from the markup rather than left as a broken image.
   *
   * Answers the markup to paste, and the previews to resolve once it is in the
   * body; `records` are the pictures added, for undo on a failed paste.
   */
  const adoptPastedImages = async (html, images) => {
    if (!images?.length || !String(html).includes('bkcad-clip:')) {
      return { html, previews: [], records: [] };
    }
    let markup = String(html);
    const previews = [];
    const records = [];
    for (const entry of images) {
      if (closed || sending || sent || discarded) break;
      const token = `bkcad-clip:${entry.id}`;
      if (!entry.id || !markup.includes(token)) continue;
      const filename = safeFilename(entry.name || 'image.png');
      const declared = String(entry.type || '');
      const size = Number(entry.size) || 0;
      if (size > MAX_ATTACHMENT_BYTES || reservedFileBytes() + size > MAX_ATTACHMENT_BYTES) {
        setStatus(tf('Attachments exceed {x}. Remove a file to continue.', formatSize(MAX_ATTACHMENT_BYTES)), 'error');
        continue;
      }
      let raw;
      try {
        raw = await entry.read();
      } catch {
        continue;
      }
      const bytes = raw instanceof Uint8Array ? raw : new Uint8Array(raw ?? []);
      const type = inlineMime(declared, bytes, filename);
      if (!type) {
        // Not something a message can show inline -- attached instead, so the
        // picture is not simply gone.
        attach({ filename, type: declared || 'application/octet-stream', size: bytes.length, read: async () => bytes });
        markup = markup.split(token).join('');
        continue;
      }
      const image = inlineRecord({ cid: newInlineCid(), filename, type, bytes });
      if (!image) continue;
      records.push(image);
      previews.push({ cid: image.cid, src: inlineSrc(image) });
      markup = markup.split(token).join(`cid:${image.cid}`);
    }
    if (records.length) {
      ++filesRevision;
      filesSaving = false;
      filesSaved = false;
      updateSaveState();
      saveFiles();
    }
    return { html: markup, previews, records };
  };

  const dropInlineRecords = (records) => {
    for (const image of records) {
      const at = inlineImages.indexOf(image);
      if (at >= 0) inlineImages.splice(at, 1);
      releaseInline(image);
    }
  };

  // Replies, Undo Send and Reopen draft hand inline bytes back through a
  // prefill, with the body HTML already referring to their Content-IDs. Reply
  // bytes are already decoded and are adopted at once; stored snapshots arrive
  // through `read`.
  const adoptPrefillInline = (entry) => {
    if (!entry || !isInlineCid(entry.cid)) return;
    const adopt = (raw) => {
      if (closed || sent || discarded) return;
      if (!referencedCids(editor.getHtml()).has(entry.cid)) return;
      const bytes = raw instanceof Uint8Array ? raw : new Uint8Array(raw ?? []);
      const image = inlineRecord({
        cid: entry.cid, filename: entry.filename, type: entry.type, bytes,
      });
      if (!image) return;
      editor.resolveInlineImages([{ cid: image.cid, src: inlineSrc(image) }]);
      saveFiles();
    };
    if (entry.bytes instanceof Uint8Array) {
      adopt(entry.bytes);
      return;
    }
    Promise.resolve().then(() => entry.read?.()).then(adopt).catch(() => {});
  };

  // The rich signature's logo travels through the same inline part path as
  // pasted pictures, so drafts keep it and outgoing mail sends it by Content-ID.
  const adoptSignatureLogo = () => {
    const spec = signatureSpec(signature);
    if (!spec?.logo) return;
    if (!referencedCids(editor.getHtml()).has(SIGNATURE_LOGO_CID)) return;
    const image = inlineRecord({
      cid: SIGNATURE_LOGO_CID,
      filename: spec.logo.name || 'logo',
      type: spec.logo.type,
      bytes: spec.logo.bytes,
    });
    if (!image) return;
    editor.resolveInlineImages([{ cid: image.cid, src: inlineSrc(image) }]);
    saveFiles();
  };

  // Forwarding carries the original attachments over. They are already
  // decoded in the open message, so `read` just hands the bytes across.

  const attachBtn = el('button.icon-btn', {
    type: 'button', html: icon('paperclip', 18),
    'aria-label': 'Attach files from this device', title: 'Attach files',
    onclick: () => fileInput.click(),
  });

  // Inside a cloud OS the other obvious source is the user's own files.
  const puterBtn = window.puter?.ui?.showOpenFilePicker && el('button.icon-btn', {
    type: 'button', html: icon('folder', 18),
    'aria-label': 'Attach files from your Puter files', title: 'Attach from Puter',
    onclick: async () => {
      let picked;
      try {
        picked = await puter.ui.showOpenFilePicker({ multiple: true });
      } catch {
        return; // the picker throws when it is dismissed
      }
      for (const fsItem of (Array.isArray(picked) ? picked : [picked]).filter(Boolean)) {
        attach({
          filename: fsItem.name,
          type: fsItem.type,
          size: fsItem.size,
          read: async () => readBlob(await fsItem.read()),
        });
      }
    },
  });

  const status = el('p.compose-status', { id: idFor('compose-status'), role: 'status' });
  // Whether the reader has already been told what closing would cost. Said
  // once per dialog: the second close is the answer.
  const setStatus = (text, kind = '') => {
    status.textContent = text;
    status.className = `compose-status${kind ? ` ${kind}` : ''}`;
  };

  /**
   * A failure has to land somewhere the writer will see it. The status line
   * goes with the dialog, and the dialog can be gone by the time a slow send
   * comes back -- closing it keeps the draft, so leaving is a reasonable thing
   * to do while waiting. Reported into a toast in that case rather than into a
   * node that is no longer on the page, which is what "the send failed and
   * nothing was said" looked like.
   */
  const reportFailure = (message) => {
    if (status.isConnected) setStatus(message, 'error');
    if (!status.isConnected || dockItem) toast(message, { iconName: 'alert', duration: 15000, action: {
      label: 'Reopen draft',
      onSelect: () => openCompose({ ...reopenWith,
        draft: { ...currentDraft(), attachments: missingFiles, inlineImages: missingInlineCount() },
        prefill: {
          attachments: attachments.filter((item) => item.bytes).map((item) => ({
            filename: item.filename, type: item.type, read: async () => item.bytes,
          })),
          inlineImages: inlineImages.filter((item) => item.bytes).map((item) => ({
            cid: item.cid, filename: item.filename, type: item.type, read: async () => item.bytes,
          })),
        },
      }),
    } });
  };

  const clearProblem = () => {
    attachList.classList.remove('invalid');
    for (const f of [to, cc, subject]) {
      f.input.removeAttribute('aria-invalid');
      f.input.removeAttribute('aria-describedby');
      f.row.classList.remove('invalid');
    }
    if (status.classList.contains('error')) setStatus('');
  };

  /**
   * Put the problem on the control that has to change. The message alone,
   * parked next to the Send button at the foot of the dialog, left the user
   * to work out which of three fields it meant. aria-describedby means the
   * field announces the reason when focus lands on it, so the message does
   * not need an assertive live region to be heard.
   */
  const showProblem = (message, fieldName) => {
    clearProblem();
    setStatus(message, 'error');
    if (fieldName === 'attachments') {
      attachList.classList.add('invalid');
      attachBtn.focus();
      return;
    }
    const target = { to, cc, subject }[fieldName];
    if (!target) return;
    target.input.setAttribute('aria-invalid', 'true');
    target.input.setAttribute('aria-describedby', status.id);
    target.row.classList.add('invalid');
    target.input.focus();
  };

  const formId = idFor('compose-form');
  const sendBtn = el('button.btn.btn-primary', {
    type: 'submit',
  }, el('span.btn-icon', { html: icon('send', 15) }), 'Send');
  const topSendBtn = el('button.btn.btn-primary.compose-send-toolbar', {
    type: 'submit',
  }, el('span.btn-icon', { html: icon('send', 15) }), 'Send');
  editor.toolbar.append(topSendBtn);

  /**
   * The send, while it is happening. Nothing on the button said so -- a line
   * of grey text above it was the whole of it -- and Discard sat live beside
   * it the entire time, so a message already on its way could be thrown away
   * underneath itself: the draft went, and a failure afterwards had no draft
   * left to fall back to.
   */
  const setSending = (on) => {
    sending = on;
    for (const control of form.querySelectorAll('input, select, button')) control.disabled = on;
    editor.body.setAttribute('contenteditable', String(!on));
    editor.body.setAttribute('aria-readonly', String(on));
    if (on) editor.clearImageSelection();
    for (const button of [sendBtn, topSendBtn]) {
      button.disabled = on;
      button.classList.toggle('is-busy', on);
      button.setAttribute('aria-busy', String(on));
    }
    if (discardBtn) discardBtn.disabled = on;
  };

  // Closing keeps the draft, so throwing one away needs a control of its own.
  // It is undoable, because a discarded draft is otherwise gone for good.
  const discardBtn = drafts && el('button.icon-btn.compose-discard', {
    type: 'button', html: icon('trash', 18),
    'aria-label': 'Discard draft', title: 'Discard draft',
    onclick: () => {
      const gone = currentDraft();
      const keptFiles = [
        ...attachments.filter((item) => item.bytes)
          .map(({ filename, type, bytes }) => ({ filename, type, bytes })),
        ...inlineImages.filter((item) => item.bytes)
          .map(({ filename, type, bytes, cid }) => ({ filename, type, bytes, inline: true, cid })),
      ];
      modal.discard();
      if (blank(gone)) return;
      toast('Draft discarded.', {
        iconName: 'trash',
        action: {
          label: 'Undo',
          onSelect: () => {
            drafts.save(gone);
            if (drafts.saveAttachments) drafts.saveAttachments(gone.id, keptFiles).catch(() => {});
            onDraftsChanged?.();
          },
        },
      });
    },
  });

  // Older drafts and unavailable attachment storage need an explicit warning.
  // It is removed once the asynchronous file restore succeeds.
  const attachmentNote = (count) => (count === 1
    ? t('One attachment was not saved with this draft. Add it again before sending.')
    : tf('{x} attachments were not saved with this draft. Add them again before sending.', count));
  const imageNote = (count) => (count === 1
    ? t('One image was not saved with this draft. Insert it again before sending.')
    : tf('{x} images were not saved with this draft. Insert them again before sending.', count));
  const draftNote = draft && (draft.attachments || draft.inlineImages) ? el('p.compose-note') : null;
  const syncDraftNote = () => {
    if (!draftNote) return;
    const missingInline = missingInlineCount();
    if (!missingFiles && !missingInline) {
      draftNote.remove();
      return;
    }
    draftNote.hidden = restoringFiles;
    draftNote.textContent = missingFiles && missingInline
      ? tf('{x} attachments or images were not saved with this draft. Add them again before sending.', missingFiles + missingInline)
      : missingInline
        ? imageNote(missingInline)
        : attachmentNote(missingFiles);
  };
  if (draftNote) syncDraftNote();

  const form = el('form.compose-form', { id: formId },
    el('div.compose-content', {},
      el('div.compose-from', {},
        el('span.compose-from-label', {}, 'From'),
        el('strong', {}, fromAddress),
        saveState,
      ),
      to.row, cc.row, subject.row,
      editor.root,
    ),
    // Outside the scroll area, right above the footer: the attachment box
    // stays in sight next to Send whatever part of a long message is showing.
    draftNote,
    attachList,
    // Outside the scroll area so neither the message nor its focus ring can
    // slide underneath the controls. Errors retain their own full-width row.
    el('div.compose-footer', {},
      status,
      el('div.compose-actions', {}, sendBtn, attachBtn, puterBtn, fileInput, discardBtn)),
    el('div.compose-drop', { 'aria-hidden': 'true' },
      el('span.compose-drop-inner', {},
        el('span', { html: icon('paperclip', 20) }), 'Drop files to attach')),
  );

  // -- drop target -------------------------------------------------------------

  // Only file drags are intercepted: dragging text into the body should still
  // drop text into the body.
  const hasFiles = (event) => [...(event.dataTransfer?.types ?? [])].includes('Files');
  let dragDepth = 0;
  const endDrag = () => {
    dragDepth = 0;
    form.classList.remove('dropping');
  };

  form.addEventListener('dragenter', (event) => {
    if (!hasFiles(event)) return;
    event.preventDefault();
    dragDepth++;
    form.classList.add('dropping');
  });
  form.addEventListener('dragover', (event) => {
    if (!hasFiles(event)) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = 'copy';
  });
  form.addEventListener('dragleave', (event) => {
    if (!hasFiles(event)) return;
    if (--dragDepth <= 0) endDrag();
  });
  form.addEventListener('drop', (event) => {
    if (!hasFiles(event)) return;
    event.preventDefault();
    endDrag();
    if (status.classList.contains('error')) clearProblem();
    // attach() names an empty subject after the file, so a drop is no different
    // from picking the file or pasting it.
    addFiles([...(event.dataTransfer.files ?? [])]);
  });

  // -- context menu -----------------------------------------------------------

  let composeMenu = null;
  const closeComposeMenu = () => {
    composeMenu?.close();
    composeMenu = null;
  };

  const IMAGE_CLIPBOARD_NAME = /\.(png|jpe?g|gif|webp|bmp|avif|ico)$/i;
  const clipboardImageFile = (file) => {
    const type = String(file?.type || '').trim().toLowerCase();
    if (isRasterImageType(type)) return true;
    if (type && type !== 'application/octet-stream') return false;
    return IMAGE_CLIPBOARD_NAME.test(String(file?.name || ''));
  };

  let pastePending = false;
  const pasteClipboard = async ({ asImage = false } = {}) => {
    if (pastePending || closed || discarded || sending || holding || sent) return;
    pastePending = true;
    try {
      const { text, html, files, images, image } = await readClipboard();
      if (closed || discarded || sending || sent) return;
      // "Paste as picture": the selection as one picture, which keeps a grid
      // exactly as the spreadsheet drew it -- merged cells and all. What that
      // costs is that it is a picture: not selectable, not searchable, softer
      // on a high-resolution screen, and empty in a client that shows plain
      // text. Hence the separate entry rather than the default.
      if (asImage) {
        if (image) {
          const inserted = await addInlineImages([{
            filename: image.name, type: image.type, size: image.size, read: image.read,
          }]);
          if (inserted) return;
        }
        if (!html && !text) {
          setStatus(t('The clipboard holds no picture to paste.'));
          return;
        }
        // Nothing to paste as a picture: the table is still the better answer.
      }
      // A worksheet copied in Excel comes over as markup; pasting it as text
      // is what turns a grid into one long line of words. The pictures inside
      // those cells are not in the markup, only tokens for them.
      if (html) {
        const pasted = await adoptPastedImages(html, images);
        if (closed || discarded || sending || sent) return;
        if (editor.insertHtml(pasted.html)) {
          if (pasted.previews.length) editor.resolveInlineImages(pasted.previews);
          clearProblem();
          setStatus('');
          queueSave();
          return;
        }
        dropInlineRecords(pasted.records);
      }
      if (text) {
        if (editor.insertText(text)) {
          clearProblem();
          setStatus('');
        }
        return;
      }
      if (files.length) {
        if (restoringFiles) {
          setStatus(t('Wait for draft attachments to load.'), 'error');
          return;
        }
        clearProblem();
        setStatus('');
        const images = files.filter(clipboardImageFile);
        const rest = files.filter((file) => !clipboardImageFile(file));
        for (const file of rest) {
          attach({
            filename: file.name,
            type: file.type,
            size: file.size,
            read: file.read,
          });
        }
        if (images.length) {
          await addInlineImages(images.map((file) => ({
            filename: file.name,
            type: file.type,
            size: file.size,
            read: file.read,
          })));
        }
        return;
      }
      setStatus(t('Nothing to paste.'));
    } catch {
      if (!closed && !discarded && !sending && !sent) {
        setStatus(t('Could not paste from the clipboard.'), 'error');
      }
    } finally {
      pastePending = false;
    }
  };

  const clearBody = () => {
    if (closed || discarded || sending || holding || sent) return;
    closeComposeMenu();
    const hadInline = inlineImages.length > 0 || missingInlineCount() > 0;
    for (const image of inlineImages) releaseInline(image);
    inlineImages.length = 0;
    discardedInline.clear();
    if (hadInline && restoringFiles) restoreSnapshotDirty = true;
    // Only the body is emptied: recipients, subject, attachments and the
    // stored draft stay as they are.
    editor.setHtml('');
    if (hadInline) {
      syncDraftNote();
      if (!restoringFiles) saveFiles();
    }
    reviewed = null;
    clearProblem();
    setStatus('');
    queueSave();
    editor.focusStart();
  };

  const clearAttachments = () => {
    if (closed || discarded || sending || holding || sent) return;
    closeComposeMenu();
    if (!attachments.length && !missingFiles) return;
    const had = attachments.length > 0;
    const keepInlineLoading = restoringFiles && missingInlineCount() > 0;
    if (keepInlineLoading) {
      // The regular files are gone, but inline pictures still being restored
      // are part of the body and must be allowed to finish.
      restoreCancelledRegular = true;
      missingFiles = 0;
      attachments.length = 0;
    } else {
      // A draft whose attachments are still being restored must not put them
      // back after they have been taken off.
      restoreGeneration++;
      restoreCancelledRegular = false;
      restoringFiles = false;
      missingFiles = 0;
      attachments.length = 0;
    }
    // Reads and saves still in flight belong to files that are gone now.
    ++filesRevision;
    filesSaving = false;
    filesSaved = false;
    renderAttachments();
    reviewed = null;
    warnedOnClose = false;
    clearProblem();
    setStatus('');
    syncDraftNote();
    saveFiles();
    queueSave();
    if (had) attachBtn.focus();
  };

  const saveDraft = () => {
    if (closed || discarded || sending || holding || sent) return;
    modal.close();
  };

  const openComposeMenu = (event) => {
    composeMenu = openContextMenu([
      { label: 'Paste', icon: 'paste', onSelect: () => pasteClipboard() },
      // For when the grid itself is the message and its words are not what the
      // reader needs to copy out: the whole selection arrives looking exactly
      // as it does in the spreadsheet, as one picture.
      { label: 'Paste as picture', icon: 'image', onSelect: () => pasteClipboard({ asImage: true }) },
      { label: 'Clear body', icon: 'eraser', danger: true, onSelect: () => clearBody() },
      { label: 'Clear attachments', icon: 'trash', danger: true, onSelect: () => clearAttachments() },
      { label: 'Save as draft', icon: 'save', onSelect: () => saveDraft() },
    ], {
      x: event.clientX,
      y: event.clientY,
      container: modal.panel.closest('.modal-root') ?? document.body,
      label: 'Compose',
    });
  };

  let composeResizeLifecycle = null;
  const modal = openModal({
    title: draft ? 'Draft'
      : prefill.kind === 'reply' ? 'Reply'
      : prefill.kind === 'replyAll' ? 'Reply all'
      : prefill.kind === 'forward' ? 'Forward'
      : prefill.kind === 'unsubscribe' ? 'Unsubscribe'
      : 'New message',
    content: form,
    /**
     * Closing no longer loses anything, so it no longer asks -- except for
     * what closing really would lose: attachments, whose bytes are not
     * stored, and a draft the store refused to keep.
     *
     * It says so and lets the next close through, rather than asking with
     * `window.confirm`. A Puter app runs in a cross-origin iframe, where
     * Chrome suppresses the native dialogs and answers `false` without showing
     * anything -- which here meant "veto the close": Escape, the scrim and the
     * ✕ all did nothing and the dialog could not be closed at all.
     */
    beforeClose: () => {
      flushSave();
      if (blank(currentDraft())) return true;
      const cost = saveFailed
        ? t('This draft could not be saved, so closing loses it. Close again to discard it.')
        : (attachments.length || inlineImages.length) && !filesSaved
          ? filesSaving
            ? t('Attachments are still saving. Wait, or close again to keep just the text.')
            : t('Attachments could not be saved with this draft. Close again to keep just the text.')
          : null;
      if (!cost || warnedOnClose) return true;
      warnedOnClose = true;
      setStatus(cost, 'error');
      return false;
    },
    onClose: () => {
      closeComposeMenu();
      closed = true;
      editor.destroy();
      for (const image of inlineImages) releaseInline(image);
      discardedInline.clear();
      composeResizeLifecycle?.abort();
      composeResizeLifecycle = null;
      openDrafts.delete(pendingKey(draftId));
      removeDockItem();
      flushSave();
      clearTimeout(saveTimer);
      // Nothing was kept -- a forward closed untouched -- but its files may
      // have been written already, and there is no row left in Drafts to
      // discard them from: they stayed on the device for good.
      if (drafts && !sent && !discarded && !holding && !sending && !drafts.get(draftId)) drafts.remove(draftId);
      window.removeEventListener('pagehide', flushSave);
      document.removeEventListener('visibilitychange', saveWhenHidden);
      // A message on its way is not a draft that was put down, even though
      // the store still holds it until the send has gone through.
      // Only a draft the store still holds: one emptied before closing has
      // just been removed, and one past a failed save was never kept.
      if (wrote && stored && !sent && !holding && !sending) toast('Draft saved.', { iconName: 'pencil' });
    },
  });
  modal.panel.classList.add('compose-panel');
  modal.panel.addEventListener('contextmenu', (event) => {
    event.preventDefault();
    if (closed || discarded || sending || holding || sent) return;
    openComposeMenu(event);
  });
  modal.restore = () => {
    removeDockItem();
    modal.resume();
  };
  /**
   * Throw the message away: the draft leaves the store and the dialog closes
   * without saving it again on the way out. The Discard button's own path,
   * and the one a discard made from the Drafts folder takes to a composer
   * that is still open for the same draft.
   */
  modal.discard = ({ focusOpener = true } = {}) => {
    discarded = true;
    forget();
    modal.close(true, { focusOpener });
  };
  modal.save = () => {
    if (closed || discarded || sending || holding || sent) return false;
    flushSave();
    return stored;
  };
  modal.minimize = () => {
    if (closed || dockItem) return;
    closeComposeMenu();
    flushSave();
    let dock = document.querySelector('.compose-dock');
    if (!dock) {
      dock = el('div.compose-dock', { role: 'region', 'aria-label': 'Minimized drafts' });
      document.body.append(dock);
    }
    const title = subject.input.value.trim() || t('New message');
    dockItem = el('div.compose-dock-item', {},
      el('button.compose-dock-restore', {
        type: 'button', title: tf('Restore {x}', title), 'aria-label': tf('Restore draft: {x}', title),
        onclick: () => modal.restore(),
      }, el('span', { html: icon('pencil', 16) }), el('span.compose-dock-title', {}, raw(title))),
      el('button.icon-btn', {
        type: 'button', html: icon('x', 16), 'aria-label': tf('Close draft: {x}', title),
        title: 'Close and save draft', onclick: () => { modal.restore(); modal.close(); },
      }),
    );
    dock.append(dockItem);
    // The list and the reader leave room for the dock at their end, so their
    // last row can be scrolled out from under it.
    document.documentElement.classList.add('has-compose-dock');
    modal.suspend();
    if (document.activeElement === document.body) dockItem.querySelector('button').focus();
  };
  openDrafts.set(pendingKey(draftId), modal);
  const minimizeBtn = el('button.icon-btn', {
    type: 'button', html: icon('minimize', 17), title: 'Minimize composer',
    'aria-label': 'Minimize composer',
    onmousedown: (event) => event.preventDefault(),
    onclick: () => modal.minimize(),
  });
  const saveWhenHidden = () => { if (document.visibilityState === 'hidden') flushSave(); };
  window.addEventListener('pagehide', flushSave);
  document.addEventListener('visibilitychange', saveWhenHidden);
  const expandBtn = el('button.icon-btn', {
    type: 'button', html: icon('maximize', 17), title: 'Expand composer',
    'aria-label': 'Expand composer', 'aria-pressed': 'false',
    onclick: () => toggleComposeExpanded(),
  });
  const closeDialogBtn = modal.panel.querySelector(`[aria-label="${t('Close dialog')}"]`);
  const head = modal.panel.querySelector('.modal-head');
  head.insertBefore(minimizeBtn, closeDialogBtn);
  head.insertBefore(expandBtn, closeDialogBtn);

  const composeSizeKey = `${COMPOSE_SIZE_LS_PREFIX}${username || 'local'}`;
  const composeBounds = () => {
    const root = modal.panel.closest('.modal-root');
    const rect = root?.getBoundingClientRect?.();
    const width = Math.round(rect?.width || document.documentElement.clientWidth || window.innerWidth || 0);
    const height = Math.round(rect?.height || document.documentElement.clientHeight || window.innerHeight || 0);
    const compact = width <= 639;
    const maxWidth = Math.max(0, width - (compact ? 0 : 32));
    const minWidth = compact ? maxWidth : Math.min(maxWidth, Math.ceil(width * COMPOSE_MIN_WIDTH_RATIO));
    const maxHeight = Math.max(0, height - (compact ? 40 : 48));
    const minHeight = Math.min(COMPOSE_MIN_HEIGHT, maxHeight);
    return { minWidth, maxWidth, minHeight, maxHeight };
  };
  const applyComposeSize = (width, height) => {
    const bounds = composeBounds();
    if (Number.isFinite(width) && bounds.maxWidth > 0) {
      const clamped = Math.min(Math.max(Math.round(width), bounds.minWidth), bounds.maxWidth);
      modal.panel.style.width = `${clamped}px`;
    }
    if (Number.isFinite(height) && bounds.maxHeight > 0) {
      const clamped = Math.min(Math.max(Math.round(height), bounds.minHeight), bounds.maxHeight);
      modal.panel.style.height = `${clamped}px`;
    }
  };
  const currentComposeSize = () => {
    const rect = modal.panel.getBoundingClientRect();
    const bounds = composeBounds();
    const styledWidth = Number.parseFloat(modal.panel.style.width);
    const styledHeight = Number.parseFloat(modal.panel.style.height);
    return {
      width: rect.width > 0 ? rect.width : Number.isFinite(styledWidth) ? styledWidth : bounds.minWidth,
      height: rect.height > 0 ? rect.height : Number.isFinite(styledHeight) ? styledHeight : bounds.maxHeight,
    };
  };
  const storeComposeSize = () => {
    try {
      const styledWidth = Number.parseFloat(modal.panel.style.width);
      const styledHeight = Number.parseFloat(modal.panel.style.height);
      window.localStorage.setItem(composeSizeKey, JSON.stringify({
        width: Number.isFinite(styledWidth) ? Math.round(styledWidth) : null,
        height: Number.isFinite(styledHeight) ? Math.round(styledHeight) : null,
      }));
    } catch {
      // Storage being unavailable only costs the remembered size.
    }
  };
  try {
    const stored = JSON.parse(window.localStorage.getItem(composeSizeKey) || 'null');
    if (stored && typeof stored === 'object') {
      applyComposeSize(
        Number.isFinite(stored.width) ? stored.width : NaN,
        Number.isFinite(stored.height) ? stored.height : NaN,
      );
    }
  } catch {
    // A malformed stored size falls back to the stylesheet default.
  }
  let expanded = false;
  let preExpandSize = null;
  const syncExpandBtn = () => {
    const label = t(expanded ? 'Restore composer size' : 'Expand composer');
    expandBtn.setAttribute('aria-pressed', String(expanded));
    expandBtn.setAttribute('aria-label', label);
    expandBtn.title = label;
  };
  const leaveExpanded = () => {
    if (!expanded) return;
    expanded = false;
    preExpandSize = null;
    syncExpandBtn();
  };
  const toggleComposeExpanded = () => {
    if (expanded) {
      const restore = preExpandSize;
      expanded = false;
      preExpandSize = null;
      modal.panel.style.width = restore?.width ?? '';
      modal.panel.style.height = restore?.height ?? '';
      if (restore?.width) applyComposeSize(Number.parseFloat(restore.width), NaN);
      if (restore?.height) applyComposeSize(NaN, Number.parseFloat(restore.height));
      syncExpandBtn();
      return;
    }
    preExpandSize = { width: modal.panel.style.width, height: modal.panel.style.height };
    expanded = true;
    const bounds = composeBounds();
    if (bounds.maxWidth > 0) modal.panel.style.width = `${bounds.maxWidth}px`;
    if (bounds.maxHeight > 0) modal.panel.style.height = `${bounds.maxHeight}px`;
    syncExpandBtn();
  };
  const resizeGrip = el('button.compose-resize', {
    type: 'button',
    'aria-label': t('Resize compose window'),
    title: t('Resize compose window'),
    html: COMPOSE_RESIZE_SVG,
  });
  modal.panel.append(resizeGrip);
  composeResizeLifecycle = new AbortController();
  const resizeSignal = composeResizeLifecycle.signal;
  let resizeDrag = null;
  resizeGrip.addEventListener('pointerdown', (event) => {
    if (event.button !== 0) return;
    const rect = modal.panel.getBoundingClientRect();
    if (!(rect.width > 0) || !(rect.height > 0)) return;
    resizeDrag = {
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      startWidth: rect.width,
      startHeight: rect.height,
      moved: false,
    };
    modal.panel.classList.add('resizing-compose');
    resizeGrip.focus({ preventScroll: true });
    try { resizeGrip.setPointerCapture?.(event.pointerId); } catch {}
    event.preventDefault();
  });
  const onResizeMove = (event) => {
    if (!resizeDrag) return;
    if (resizeDrag.pointerId != null && event.pointerId != null && event.pointerId !== resizeDrag.pointerId) return;
    const dx = event.clientX - resizeDrag.startX;
    const dy = event.clientY - resizeDrag.startY;
    if (dx === 0 && dy === 0) return;
    resizeDrag.moved = true;
    leaveExpanded();
    applyComposeSize(
      resizeDrag.startWidth + dx,
      dy !== 0 ? resizeDrag.startHeight + dy : NaN,
    );
  };
  const finishComposeResize = (event) => {
    if (!resizeDrag) return;
    if (resizeDrag.pointerId != null && event?.pointerId != null && event.pointerId !== resizeDrag.pointerId) return;
    const { pointerId, moved } = resizeDrag;
    resizeDrag = null;
    modal.panel.classList.remove('resizing-compose');
    try {
      if (pointerId != null && resizeGrip.hasPointerCapture?.(pointerId)) {
        resizeGrip.releasePointerCapture(pointerId);
      }
    } catch {}
    if (moved) storeComposeSize();
  };
  document.addEventListener('pointermove', onResizeMove, { signal: resizeSignal });
  document.addEventListener('pointerup', finishComposeResize, { signal: resizeSignal });
  document.addEventListener('pointercancel', finishComposeResize, { signal: resizeSignal });
  window.addEventListener('blur', () => finishComposeResize(), { signal: resizeSignal });
  resizeGrip.addEventListener('keydown', (event) => {
    const step = event.shiftKey ? COMPOSE_RESIZE_STEP_LARGE : COMPOSE_RESIZE_STEP;
    let dw = 0;
    let dh = 0;
    if (event.key === 'ArrowRight') dw = step;
    else if (event.key === 'ArrowLeft') dw = -step;
    else if (event.key === 'ArrowDown') dh = step;
    else if (event.key === 'ArrowUp') dh = -step;
    else return;
    event.preventDefault();
    event.stopPropagation();
    const current = currentComposeSize();
    leaveExpanded();
    applyComposeSize(
      dw ? current.width + dw : NaN,
      dh ? current.height + dh : NaN,
    );
    storeComposeSize();
  });
  for (const attachment of prefill.attachments ?? []) attach(attachment);
  for (const image of prefill.inlineImages ?? []) adoptPrefillInline(image);
  adoptSignatureLogo();
  if (!draft) untouchedKey = keyOf(currentDraft());
  if ((missingFiles || missingInlineCount()) && drafts?.loadAttachments) {
    restoringFiles = true;
    syncDraftNote();
    updateSaveState();
    const generation = ++restoreGeneration;
    restoreCancelledRegular = false;
    restoreSnapshotDirty = false;
    drafts.loadAttachments(draftId).then((files) => {
      if (closed || generation !== restoreGeneration) return;
      const valid = (Array.isArray(files) ? files : [])
        .filter((file) => file && file.bytes instanceof Uint8Array && typeof file.filename === 'string');
      const regular = valid.filter((file) => !file.inline);
      const inlineFiles = valid.filter((file) => file.inline && isInlineCid(file.cid));
      if (restoreCancelledRegular) {
        restoreSnapshotDirty = true;
      } else {
        for (const file of regular) {
          attachments.push({ ...file, id: ++nextId, error: null });
        }
        missingFiles = Math.max(0, missingFiles - regular.length);
      }
      const refs = referencedCids(editor.getHtml());
      const updates = [];
      for (const file of inlineFiles) {
        if (!refs.has(file.cid)) {
          restoreSnapshotDirty = true;
          continue;
        }
        const image = inlineRecord({
          cid: file.cid,
          filename: file.filename,
          type: file.type,
          bytes: file.bytes,
        });
        if (!image) {
          restoreSnapshotDirty = true;
          continue;
        }
        updates.push({ cid: image.cid, src: inlineSrc(image) });
      }
      if (updates.length) editor.resolveInlineImages(updates);
      filesSaved = true;
      syncDraftNote();
      renderAttachments();
    }).catch(() => {}).finally(() => {
      if (closed || generation !== restoreGeneration) return;
      restoringFiles = false;
      syncDraftNote();
      updateSaveState();
      if (restoreSnapshotDirty) {
        restoreSnapshotDirty = false;
        saveFiles();
        queueSave();
      }
    });
  }
  if (draft) {
    // The store holds this draft already, as it stands now: a save that finds
    // it unchanged has nothing to write.
    stored = true;
    lastSaved = JSON.stringify(currentDraft());
    // Carry on where the draft left off: the end of the writer's own text,
    // which in a reply or a forward is above the signature and the quote.
    editor.focusOwnEnd();
  } else if (prefill.kind === 'forward') {
    // A forward has no recipient yet, and that is the first thing to fill in.
    to.input.focus();
  } else if (prefill.kind === 'reply' || prefill.kind === 'replyAll' || prefill.to) {
    // Replies start writing above the quoted message, even when the original
    // was sent by this account and leaves the recipient fields empty.
    focusMessage();
  } else {
    to.input.focus();
  }

  /**
   * Post the message, asking for mailbox access the one time the server says
   * it is missing, and file the copy once it has gone. Reports into the status
   * line while the dialog is up and into a toast once it is not, which is the
   * normal case for a held send. Resolves to whether the message went.
   */
  const send = async (message, outgoing, sentAt) => {
    try {
      let result = await deliver(message);

      if (needsMailAccess(result)) {
        setStatus(tf('Asking for write access to {x}…', mailPath));
        if (!(await requestMailWrite(mailPath))) {
          reportFailure(
            tf('Sending needs write access to {x}. If you did not decline, the folder may not exist yet. It is created when your first message arrives.', mailPath),
          );
          return false;
        }
        result = await deliver(message);
      }

      if (!result.ok) {
        reportFailure(result.message);
        return false;
      }

      const count = outgoing.to.length + outgoing.cc.length;
      sent = true;
      forget();
      modal.close(true); // idempotent: a held send closed it already
      toast(tf(count === 1 ? 'Sent to {x} recipient.' : 'Sent to {x} recipients.', count), { iconName: 'send' });

      if (start.repliedId) {
        try { onReplied?.(start.repliedId); } catch {}
      }

      // The copy is filed after the dialog has gone: the send is already
      // done, and nothing here can undo it.
      try {
        const filed = await fileSentCopy({
          fs: puter.fs, mailPath, raw: message, subject: outgoing.subject, date: sentAt,
        });
        // Told where, so the shell knows the file that has just appeared in
        // Sent is its own rather than another device's.
        onFiled?.(filed);
      } catch {
        toast('Sent, but the copy could not be saved to Sent.', { iconName: 'alert' });
      }
      return true;
    } catch (e) {
      reportFailure(tf('Could not reach the server: {x}', e?.message ?? e));
      return false;
    } finally {
      pendingDrafts.delete(pendingKey(draftId));
    }
  };

  // Whether the dialog closed on a send that is being held rather than on the
  // writer putting the message down.
  let holding = false;

  /**
   * Hold the message for a moment before it goes.
   *
   * Sending is the one thing in this app nobody can take back, and the moment
   * after pressing Send is when the missing attachment, the wrong name and
   * the typo in the first line are all noticed. So the dialog closes as if
   * the message had gone, and a toast holds it for `undoSend` seconds with
   * the one word that brings it back. Undo reopens the same message --
   * attachments included, even when durable file storage is unavailable.
   *
   * The draft stays stored throughout the hold. Leaving the page cancels
   * delivery and keeps that draft: an unload request cannot guarantee delivery
   * and must not shorten the cancellation period. Success removes the draft.
   */
  const hold = (message, outgoing, sentAt) => {
    flushSave({ keep: true });
    const entry = currentDraft();
    const missingInline = missingInlineCount(entry.html);
    const kept = attachments.filter((item) => item.bytes);
    const keptInline = inlineImages.filter((item) => item.bytes);
    holding = true;
    pendingDrafts.set(pendingKey(draftId), modal);
    modal.close(true);

    let settled = false;
    let timer = null;
    let dismiss = () => {};
    const fire = () => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      window.removeEventListener('pagehide', leave);
      dismiss();
      send(message, outgoing, sentAt);
    };
    // A browser cannot guarantee an asynchronous POST while unloading. Keep
    // the draft instead of shortening Undo and risking an ambiguous delivery.
    const leave = () => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      window.removeEventListener('pagehide', leave);
      pendingDrafts.delete(pendingKey(draftId));
      dismiss();
    };
    // The same way out, for a discard made from the Drafts folder while the
    // message is held: the hold is given up and the draft goes with it.
    modal.cancelHold = leave;
    const count = outgoing.to.length + outgoing.cc.length;
    dismiss = toast(tf(count === 1 ? 'Sending to {x} recipient… Keep this tab open.' : 'Sending to {x} recipients… Keep this tab open.', count), {
      iconName: 'send',
      duration: undoSend * 1000 + 400,
      action: {
        label: 'Undo',
        onSelect: () => {
          if (settled) return;
          settled = true;
          clearTimeout(timer);
          window.removeEventListener('pagehide', leave);
          pendingDrafts.delete(pendingKey(draftId));
          openCompose({
            ...reopenWith,
            // The store holds the text; the bytes come back from here, so the
            // count that would say they were lost is left off.
            draft: { ...entry, attachments: 0, inlineImages: missingInline },
            prefill: {
              attachments: kept.map((item) => ({
                filename: item.filename, type: item.type, read: async () => item.bytes,
              })),
              inlineImages: keptInline.map((item) => ({
                cid: item.cid, filename: item.filename, type: item.type, read: async () => item.bytes,
              })),
            },
          });
        },
      },
    });
    timer = setTimeout(fire, undoSend * 1000);
    window.addEventListener('pagehide', leave);
  };

  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    if (sending || holding || sent || closed) return;
    if (restoringFiles) { setStatus(t('Wait for draft attachments to load.'), 'error'); return; }
    // Whatever is still being typed is part of the message: an address left
    // in the field when Send was clicked becomes a recipient here, so it is
    // visibly on the message -- or visibly not an address -- before the draft
    // is judged.
    to.commit();
    cc.commit();
    // `outgoing`, not `draft`: the draft being resumed is a different thing
    // and shadowing it here would be a trap.
    const primary = parseAddresses(to.value());
    const addressed = new Set(primary.map((address) => address.toLowerCase()));
    const html = editor.getHtml();
    syncInlineImages(html);
    const refs = referencedCids(html);
    const outgoingInline = inlineImages
      .filter((image) => image.bytes && refs.has(image.cid))
      .map(({ cid, filename, type, bytes }) => ({ cid, filename, type, bytes }));
    const missingInlineRefs = [...refs]
      .filter((cid) => !outgoingInline.some((image) => image.cid === cid)).length;
    const outgoing = {
      to: primary,
      cc: parseAddresses(cc.value()).filter((address) => !addressed.has(address.toLowerCase())),
      subject: subject.input.value,
      attachments,
      inlineImages: outgoingInline,
    };

    const problem = draftProblem(outgoing);
    if (problem) {
      showProblem(problem, draftProblemField(outgoing));
      return;
    }
    clearProblem();

    const body = htmlToText(html);
    const reviewKey = JSON.stringify([
      outgoing.to, outgoing.cc, outgoing.subject, body, attachments.length, missingFiles,
      outgoingInline.length, missingInlineRefs,
    ]);
    if ((missingFiles || missingInlineRefs
      || (!attachments.length && mentionsAttachment(body))) && reviewed !== reviewKey) {
      reviewed = reviewKey;
      setStatus(missingFiles
        ? t('This draft has missing attachments. Add them again, or press Send again to send without them.')
        : missingInlineRefs
          ? t('This draft has missing images. Insert them again, or press Send again to send without them.')
          : t('Your message mentions an attachment, but no files are attached. Add a file, or press Send again to send anyway.'), 'error');
      attachBtn.focus();
      return;
    }

    const sentAt = new Date();
    let message;
    try { message = buildMessage({
      from: fromAddress,
      ...outgoing,
      body: htmlToText(html),
      // Every message is sent with an HTML part. A plain-looking message is
      // still HTML, so quoting, forwarding and formatting never downgrade it.
      html: messageHtml(html),
      messageId: `<${crypto.randomUUID()}@${sendingDomain}>`,
      date: sentAt,
      inReplyTo: start.inReplyTo,
      references,
    }); } catch (error) { setStatus(error.message, 'error'); return; }

    if (undoSend > 0) {
      hold(message, outgoing, sentAt);
      return;
    }

    flushSave({ keep: true });
    pendingDrafts.set(pendingKey(draftId), modal);
    setSending(true);
    setStatus(t('Sending…'));
    try {
      await send(message, outgoing, sentAt);
    } finally {
      setSending(false);
    }
  });

  return modal;
}
