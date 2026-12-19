/**
 * Preferences owned by the BkCad desktop host (Options > Email). The host
 * passes them in `globalThis.__bkcadMail.prefs` and pushes later changes as a
 * `preferences` host notice; the page reads them through the same get() shape
 * as settings.js. Writes stay with the host, except the one-time import of
 * values saved in localStorage before the host took them over.
 */

/** The host-supplied preferences object, or null when this page is not managed by BkCad. */
export const hostPrefs = () => {
  const prefs = globalThis.__bkcadMail?.prefs;
  return prefs && typeof prefs === 'object' && !Array.isArray(prefs) ? prefs : null;
};

/** A read-mostly settings store backed by the host preferences. */
export function createHostSettings(initial = {}) {
  let values = initial && typeof initial === 'object' && !Array.isArray(initial) ? { ...initial } : {};

  return {
    managed: true,

    get(name, fallback) {
      const value = values[name];
      if (value === undefined || value === null) return fallback;
      if (fallback !== undefined && typeof value !== typeof fallback) return fallback;
      return value;
    },

    // The host owns the saved copy; a caller still gets the value for this
    // session, which is what a refused localStorage write did before.
    set(name, value) {
      if (value === undefined || value === null) delete values[name];
      else values[name] = value;
      return false;
    },

    /** Replace everything with the host's latest snapshot. */
    replace(next) {
      if (next && typeof next === 'object' && !Array.isArray(next)) values = { ...next };
      return values;
    },
  };
}

/**
 * Preferences saved in this browser profile by the mail app's old gear menu:
 * the per-account settings JSON and the separate conversation-view flag.
 * Returns null when there is nothing to import.
 */
export function readLegacySettings(scope, storage = window.localStorage) {
  const legacy = {};
  try {
    const raw = JSON.parse(storage.getItem(`puter-mail:settings:${scope}`) || 'null');
    if (raw && typeof raw === 'object' && !Array.isArray(raw)) {
      if (raw.density === 'compact' || raw.density === 'default') legacy.density = raw.density;
      if (typeof raw.autoAdvance === 'boolean') legacy.autoAdvance = raw.autoAdvance;
      if ([0, 5, 10, 20, 30].includes(raw.undoSend)) legacy.undoSend = raw.undoSend;
      if (typeof raw.signature === 'string') legacy.signature = raw.signature;
    }
  } catch {}
  try {
    const conversations = storage.getItem('puter-mail:conversations');
    if (conversations === 'on') legacy.conversationView = true;
    else if (conversations === 'off') legacy.conversationView = false;
  } catch {}
  return Object.keys(legacy).length ? legacy : null;
}
