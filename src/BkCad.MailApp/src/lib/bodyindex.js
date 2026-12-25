/**
 * Per-account cache of normalized message body text for full-body search.
 * IndexedDB keeps it across sessions; the size cap drops the oldest messages
 * first, and the key includes the account scope so accounts never see each
 * other's mail in search.
 */
export function createBodyIndex(scope, indexedDB = globalThis.indexedDB,
  { cap = 16 * 1024 * 1024 } = {}) {
  const owner = String(scope);
  const memory = new Map();
  let chars = 0;
  let opening;
  let loading;

  const open = () => {
    if (!indexedDB) return Promise.resolve(null);
    return opening ??= new Promise((resolve) => {
      if (!indexedDB) return resolve(null);
      let request;
      try {
        request = indexedDB.open('puter-mail-bodies', 1);
      } catch {
        return resolve(null);
      }
      let blocked = false;
      request.onupgradeneeded = () => {
        request.result.createObjectStore('bodies');
      };
      request.onsuccess = () => {
        const db = request.result;
        if (blocked) {
          db.close();
          return resolve(null);
        }
        db.onversionchange = () => {
          db.close();
          if (opening) opening = null;
        };
        resolve(db);
      };
      request.onerror = () => {
        opening = null;
        resolve(null);
      };
      request.onblocked = () => {
        blocked = true;
        opening = null;
        resolve(null);
      };
    }).catch(() => null);
  };

  const trim = () => {
    if (chars <= cap) return;
    // Drop a batch at a time, oldest ids first (uuidv7 sorts by time), so a
    // long scan does not sort the whole cache for every new message.
    const target = Math.max(0, cap - Math.max(1, Math.ceil(cap / 10)));
    const names = [...memory.keys()].sort();
    for (const name of names) {
      if (chars <= target) break;
      const text = memory.get(name);
      memory.delete(name);
      chars -= text.length;
      dirty.set(name, null);
    }
  };

  const dirty = new Map();

  const load = () => loading ??= (async () => {
    if (!indexedDB) return;
    const db = await open();
    if (!db) return;
    await new Promise((resolve) => {
      let tx;
      try {
        tx = db.transaction('bodies', 'readonly');
      } catch {
        return resolve();
      }
      const request = tx.objectStore('bodies').openCursor();
      request.onsuccess = () => {
        const cursor = request.result;
        if (!cursor) return;
        const key = cursor.key;
        if (Array.isArray(key) && key[0] === owner && typeof cursor.value === 'string') {
          const name = key[1];
          if (!memory.has(name)) {
            memory.set(name, cursor.value);
            chars += cursor.value.length;
          }
        }
        cursor.continue();
      };
      tx.oncomplete = resolve;
      tx.onerror = tx.onabort = resolve;
    });
    trim();
  })().catch(() => {});

  const set = (name, text) => {
    if (typeof text !== 'string') return;
    const key = String(name);
    const old = memory.get(key);
    if (old === text) return;
    if (text.length > cap) {
      if (old !== undefined) {
        memory.delete(key);
        chars -= old.length;
        dirty.set(key, null);
        trim();
      }
      return;
    }
    if (old !== undefined) {
      memory.delete(key);
      chars -= old.length;
    }
    memory.set(key, text);
    chars += text.length;
    dirty.set(key, text);
    trim();
  };

  const restore = (entries) => {
    for (const [name, text] of entries) {
      if (!dirty.has(name)) dirty.set(name, text);
    }
  };

  let tail = Promise.resolve();

  const flush = () => {
    const run = tail.catch(() => false).then(async () => {
      if (!indexedDB) return false;
      await load();
      if (!dirty.size) return true;
      const batch = [...dirty];
      dirty.clear();
      const db = await open();
      if (!db) {
        restore(batch);
        return false;
      }
      return new Promise((resolve) => {
        let tx;
        try {
          tx = db.transaction('bodies', 'readwrite');
        } catch {
          restore(batch);
          return resolve(false);
        }
        const store = tx.objectStore('bodies');
        for (const [name, text] of batch) {
          if (text === null) store.delete([owner, name]);
          else store.put(text, [owner, name]);
        }
        tx.oncomplete = () => resolve(true);
        tx.onerror = tx.onabort = () => {
          restore(batch);
          resolve(false);
        };
      });
    });
    tail = run.catch(() => false);
    return tail;
  };

  return {
    load,
    get: (name) => memory.get(String(name)),
    has: (name) => memory.has(String(name)),
    set,
    flush,
    get size() { return chars; },
  };
}
