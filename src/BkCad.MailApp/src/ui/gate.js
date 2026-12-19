import { el, clear } from './dom.js';
import { icon } from './icons.js';
import { loadingPlaceholder } from './loading.js';
import { t, tf } from '../lib/i18n.js';

/** Full-screen states shown before the inbox: intro, permission, loading, error. */

const screen = (root, ...children) => {
  // The inbox puts its unread count in the title; a screen without an inbox
  // behind it must not keep it.
  document.title = t('Mail');
  clear(root).append(el('div.gate', {}, el('div.gate-inner', {}, ...children)));
};

// The app's own icon, not a glyph on a plate: it carries its own plate.
const brandMark = () => el('img.brand-logo', {
  src: './app-icon.png', width: 64, height: 64, alt: '',
});

export function renderIntro(root, { onSignIn }) {
  const signInBtn = el('button.btn.btn-primary.btn-block', {
    type: 'button',
    onclick: async () => {
      signInBtn.disabled = true;
      try {
        await onSignIn();
      } finally {
        if (signInBtn.isConnected) signInBtn.disabled = false;
      }
    },
  }, 'Set up mailbox');

  screen(root,
    brandMark(),
    el('h1.gate-title', {}, 'Mail'),
    el('p.gate-tagline', {}, 'Your own mailbox, inside BkCad.'),
    el('ul.gate-features', {},
      feature('shield', 'Your account, your server', 'Mail signs in to your own mailbox over IMAP and SMTP. Messages stay on your mail server.'),
      feature('send', 'Send and receive', 'Compose from your own address, to any recipient.'),
      feature('mailOpen', 'Original formatting', 'Messages open the way the sender laid them out, in a sandbox where scripts cannot run.'),
    ),
    signInBtn,
  );
}

function feature(iconName, title, text) {
  return el('li.gate-feature', {},
    el('span.gate-feature-icon', { html: icon(iconName, 18) }),
    el('span', {},
      el('strong', {}, title),
      el('span.gate-feature-text', {}, text),
    ),
  );
}

export function renderLoading(root, label = 'Loading your inbox') {
  // Startup can advance from the SDK wait to an account check while the
  // placeholder is already visible. Keep it mounted so its reveal delay
  // does not restart and briefly blank the screen between those steps.
  const pending = root.querySelector('.loading-boot');
  if (pending) {
    pending.setAttribute('aria-label', t(label));
    const spoken = pending.querySelector('.sr-only');
    if (spoken) spoken.textContent = t(label);
    return;
  }
  screen(root,
    loadingPlaceholder('boot', label),
  );
}

export function renderError(root, message, onRetry) {
  screen(root,
    el('div.brand-mark.danger', { html: icon('alert', 30, 1.6) }),
    el('h1.gate-title', {}, 'Something went wrong'),
    // Said as well as shown: the loading status this replaces was the only
    // live region on the page, and the failure arrived in silence.
    el('p.gate-tagline', { role: 'alert' }, message),
    onRetry && el('button.btn.btn-primary', { type: 'button', onclick: onRetry }, 'Try again'),
  );
}

export function renderPermission(root, { mailPath, requestAccess, onGranted, onSignOut }) {
  // A live region: the outcome of a refused request is otherwise only
  // visible, and the button simply becoming clickable again says nothing.
  const note = el('p.gate-note', { role: 'status', hidden: true });
  const grantBtn = el('button.btn.btn-primary.btn-block', {
    type: 'button',
    onclick: async () => {
      grantBtn.disabled = true;
      note.hidden = true;
      note.textContent = '';   // don't leave a stale explanation in the DOM
      const granted = await requestAccess();
      if (granted) {
        onGranted();
        return;
      }
      grantBtn.disabled = false;
      note.hidden = false;
      note.textContent = tf('Still no access. This happens if the request was declined, or if {x} does not exist yet. The folder is created when your first message arrives.', mailPath);
    },
  }, 'Grant read access');

  screen(root,
    brandMark(),
    el('h1.gate-title', {}, 'One quick permission'),
    el('p.gate-tagline', {},
      `Mail reads the messages of your mailbox (${mailPath}).`),
    grantBtn,
    note,
    onSignOut && el('button.btn.btn-link', { type: 'button', onclick: onSignOut }, 'Sign out'),
  );
}
