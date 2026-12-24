import { describe, expect, it } from 'vitest';
import { PDFDocument } from 'pdf-lib';
import { PdfSession } from '../src/core/document.js';
import {
  deserializeProtection,
  openedProtection,
  permissionsOf,
  protectPdf,
  serializeProtection,
  unlockPdf,
} from '../src/core/security.js';

async function samplePdf() {
  const doc = await PDFDocument.create();
  doc.addPage([300, 400]);
  doc.addPage([300, 400]);
  return doc.save();
}

describe('moving a PDF session between windows', () => {
  it('restores bytes, history, geometry and page identities', () => {
    const buffers = [
      Uint8Array.of(1, 2, 3),
      Uint8Array.of(4, 5),
      Uint8Array.of(6),
    ];
    const session = PdfSession.restore(
      {
        revision: 3,
        savedRevision: 1,
        nextRevision: 2,
        geometry: 2,
        nextGeometry: 1,
        pages: ['page-a', 'page-b'],
        past: [{ buffer: 1, revision: 1, geometry: 1, pages: ['page-a'] }],
        future: [{ buffer: 2, revision: 2, geometry: 2, pages: null }],
      },
      buffers,
    );

    expect(session.bytes).toBe(buffers[0]);
    expect(session.past).toHaveLength(1);
    expect(session.past[0].bytes).toBe(buffers[1]);
    expect(session.future[0].bytes).toBe(buffers[2]);
    expect(session.pages).toEqual(['page-a', 'page-b']);
    expect(session.nextRevision).toBe(4);
    expect(session.nextGeometry).toBe(3);
    expect(session.dirty).toBe(true);
  });

  it('rejects malformed snapshots and buffers', () => {
    const valid = {
      revision: 0,
      savedRevision: -1,
      nextRevision: 1,
      geometry: 0,
      nextGeometry: 1,
      pages: null,
      past: [],
      future: [],
    };
    expect(() => PdfSession.restore(valid, [])).toThrow('could not be moved');
    expect(() => PdfSession.restore(valid, ['not bytes'])).toThrow('could not be moved');
    expect(() =>
      PdfSession.restore({ ...valid, past: [{ buffer: 1, revision: 0, geometry: 0, pages: null }] }, [
        Uint8Array.of(1),
      ]),
    ).toThrow('could not be moved');
    expect(() => PdfSession.restore({ ...valid, savedRevision: -2 }, [Uint8Array.of(1)])).toThrow(
      'could not be moved',
    );
    expect(() =>
      PdfSession.restore({ ...valid, pages: ['page', 7] }, [Uint8Array.of(1)]),
    ).toThrow('could not be moved');
  });
});

describe('moving PDF protection between windows', () => {
  it('keeps passwords, permissions and the export key across a JSON transfer', async () => {
    const plain = await samplePdf();
    const encrypted = await protectPdf(plain, {
      open: 'reader-pass',
      permissions: 'owner-pass',
      allow: { print: true, copy: false, annotate: true, edit: false },
    });
    const opened = await unlockPdf(encrypted, 'owner-pass');
    expect(opened.owner).toBe(true);

    const protection = openedProtection(opened, 'owner-pass');
    const wire = JSON.parse(JSON.stringify(serializeProtection(protection)));
    expect(Array.isArray(wire.original.security.O)).toBe(true);
    expect(Array.isArray(wire.original.fileKey)).toBe(true);
    const restored = deserializeProtection(wire);
    expect(restored.original.security.O).toBeInstanceOf(Uint8Array);
    expect(restored.original.fileKey).toBeInstanceOf(Uint8Array);

    const reencrypted = await protectPdf(plain, restored);
    const openedByReader = await unlockPdf(reencrypted, 'reader-pass');
    expect(openedByReader.owner).toBe(false);
    expect(permissionsOf(openedByReader.encryption.security.P)).toMatchObject({
      print: true,
      copy: false,
      annotate: true,
      edit: false,
    });
    const openedByOwner = await unlockPdf(reencrypted, 'owner-pass');
    expect(openedByOwner.owner).toBe(true);
  });

  it('carries an unchanged open password when only the permissions password changes', async () => {
    const plain = await samplePdf();
    const encrypted = await protectPdf(plain, {
      open: 'reader-pass',
      permissions: 'owner-pass',
      allow: { copy: false },
    });
    const protection = openedProtection(await unlockPdf(encrypted, 'owner-pass'), 'owner-pass');
    expect(protection.open).toBeNull();
    const restored = deserializeProtection(
      JSON.parse(JSON.stringify(serializeProtection(protection))),
    );

    const next = {
      open: null,
      permissions: 'new-owner',
      allow: { print: true, copy: true, annotate: true, edit: false },
      base: restored.original.security.P,
      openFrom: restored.original,
    };
    const wire = JSON.parse(JSON.stringify(serializeProtection(next)));
    expect(Array.isArray(wire.openFrom.security.U)).toBe(true);
    const restoredNext = deserializeProtection(wire);
    expect(restoredNext.openFrom.fileKey).toBeInstanceOf(Uint8Array);
    const reencrypted = await protectPdf(plain, restoredNext);
    const reader = await unlockPdf(reencrypted, 'reader-pass');
    expect(reader.owner).toBe(false);
    expect(permissionsOf(reader.encryption.security.P)).toMatchObject({
      print: true,
      copy: true,
      annotate: true,
      edit: false,
    });
    expect((await unlockPdf(reencrypted, 'new-owner')).owner).toBe(true);
  });
});
