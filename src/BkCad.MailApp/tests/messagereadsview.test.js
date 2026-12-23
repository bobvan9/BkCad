import { describe, it, expect, vi } from 'vitest';
import { createMessageReads } from '../src/lib/messagereads.js';

describe('desktop host slim reads in the message session', () => {
  it('serves full messages from the slim view and uses raw reads before one is cached', async () => {
    const slim = new Blob(['slim-message']);
    const raw = new Blob(['12345678']);
    const fs = {
      readView: vi.fn(async () => slim),
      read: vi.fn(async (path, options) => {
        if (!options?.byte_count) return raw;
        const start = options.offset ?? 0;
        return raw.slice(start, start + options.byte_count);
      }),
    };
    const reads = createMessageReads(fs);
    const head = await reads.read('/mail/a', { byte_count: 3 });
    expect(await head.text()).toBe('123');
    expect(fs.read).toHaveBeenCalledWith('/mail/a', { byte_count: 3 });
    expect(fs.readView).not.toHaveBeenCalled();
    expect(reads.hasComplete('/mail/a')).toBe(false);

    const full = await reads.read('/mail/a');
    expect(full).toBe(slim);
    expect(fs.readView).toHaveBeenCalledWith('/mail/a');
    expect(fs.readView).toHaveBeenCalledTimes(1);
    expect(await reads.read('/mail/a')).toBe(full);
    expect(fs.readView).toHaveBeenCalledTimes(1);

    // A cached full view already starts with the raw header block.
    expect(await (await reads.read('/mail/a', { byte_count: 4 })).text()).toBe('slim');
    expect(fs.read).toHaveBeenCalledTimes(1);

    reads.forget();
    expect(reads.hasComplete('/mail/a')).toBe(false);
    await reads.read('/mail/a');
    expect(fs.readView).toHaveBeenCalledTimes(2);
  });

  it('uses the raw file for offset reads and falls back to it when the slim view fails', async () => {
    const slim = new Blob(['slim']);
    const fs = {
      readView: vi.fn().mockRejectedValueOnce(new Error('not available')).mockResolvedValue(slim),
      read: vi.fn(async (path, options) => {
        if (path === '/mail/raw' && options?.offset) return new Blob(['vanced']);
        return new Blob(['raw-full']);
      }),
    };
    const reads = createMessageReads(fs);
    const offset = await reads.read('/mail/raw', { offset: 2 });
    expect(await offset.text()).toBe('vanced');
    expect(fs.read).toHaveBeenCalledWith('/mail/raw', { offset: 2 });
    expect(fs.readView).not.toHaveBeenCalled();
    expect(reads.hasComplete('/mail/raw')).toBe(false);

    const fallback = await reads.read('/mail/fb');
    expect(await fallback.text()).toBe('raw-full');
    expect(fs.readView).toHaveBeenCalledWith('/mail/fb');
    expect(fs.read).toHaveBeenLastCalledWith('/mail/fb', undefined);
    expect(reads.hasComplete('/mail/fb')).toBe(true);

    reads.forget('/mail/fb');
    expect(await (await reads.read('/mail/fb')).text()).toBe('slim');
    expect(fs.readView).toHaveBeenCalledTimes(2);
    expect(fs.read).toHaveBeenCalledTimes(2);
  });

  it('does not retain a slim view larger than the body budget', async () => {
    const fs = { readView: vi.fn(async () => new Blob(['123456789'])), read: vi.fn() };
    const reads = createMessageReads(fs, { maxBytes: 4 });
    await reads.read('/big');
    expect(reads.hasComplete('/big')).toBe(false);
    await reads.read('/big');
    expect(fs.readView).toHaveBeenCalledTimes(2);
    expect(fs.read).not.toHaveBeenCalled();
  });
});
