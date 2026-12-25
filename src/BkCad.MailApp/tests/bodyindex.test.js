import { describe, it, expect } from 'vitest';
import { IDBFactory } from 'fake-indexeddb';
import { createBodyIndex } from '../src/lib/bodyindex.js';

describe('body index', () => {
  it('persists text across instances and isolates accounts', async () => {
    const db = new IDBFactory();
    const alice = createBodyIndex('alice', db);
    alice.set('m1', 'hello body');
    await alice.flush();

    const fresh = createBodyIndex('alice', db);
    await fresh.load();
    expect(fresh.get('m1')).toBe('hello body');

    const bob = createBodyIndex('bob', db);
    await bob.load();
    expect(bob.get('m1')).toBeUndefined();
    expect(bob.has('m1')).toBe(false);
  });

  it('keeps working in memory when IndexedDB is unavailable', async () => {
    const store = createBodyIndex('solo', null);
    store.set('m1', 'only here');
    await store.load();
    expect(store.get('m1')).toBe('only here');
    expect(await store.flush()).toBe(false);
  });

  it('does not store a body larger than the whole cache', () => {
    const store = createBodyIndex('alice', null, { cap: 10 });
    store.set('big', 'x'.repeat(11));
    expect(store.get('big')).toBeUndefined();
    expect(store.size).toBe(0);
  });

  it('drops the oldest messages first and keeps the cache under its cap', () => {
    const store = createBodyIndex('alice', null, { cap: 10 });
    store.set('a', '1234');
    store.set('b', '5678');
    store.set('c', '9012');
    expect(store.size).toBeLessThanOrEqual(10);
    expect(store.has('a')).toBe(false);
    expect(store.get('b')).toBe('5678');
    expect(store.get('c')).toBe('9012');
  });

  it('trims a batch at a time rather than on every message', () => {
    const store = createBodyIndex('alice', null, { cap: 40 });
    for (let i = 0; i < 20; i++) store.set(`m${String(i).padStart(2, '0')}`, 'x'.repeat(8));
    expect(store.size).toBeLessThanOrEqual(40);
    expect(store.has('m00')).toBe(false);
    expect(store.has('m19')).toBe(true);
  });

  it('deletes evicted bodies from storage on flush', async () => {
    const db = new IDBFactory();
    const store = createBodyIndex('alice', db, { cap: 10 });
    store.set('a', '1234');
    await store.flush();
    store.set('b', '5678');
    store.set('c', '9012');
    await store.flush();

    const fresh = createBodyIndex('alice', db, { cap: 10 });
    await fresh.load();
    expect(fresh.has('a')).toBe(false);
    expect(fresh.get('b')).toBe('5678');
    expect(fresh.get('c')).toBe('9012');
  });
});
