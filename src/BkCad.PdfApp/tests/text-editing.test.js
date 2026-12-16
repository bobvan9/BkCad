import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { PdfSession, addText, blankPdf, safeName } from '../src/core/document.js';
import { extractText, stubFontFetch } from './helpers/pdf.js';

let restoreFetch;
beforeAll(() => {
  restoreFetch = stubFontFetch();
});
afterAll(() => restoreFetch?.());

describe('PDF text editing', () => {
  it('adds Chinese text to a page and keeps it through save', async () => {
    const source = await blankPdf();
    const session = new PdfSession(source);
    expect(session.dirty).toBe(false);

    await session.change(async (doc) => {
      await addText(doc, 0, { text: '测试添加文本', x: 72, y: 700, size: 18 });
    });

    expect(session.dirty).toBe(true);
    expect(await extractText(session.bytes)).toContain('测试添加文本');

    session.markSaved();
    expect(session.dirty).toBe(false);
    expect(await extractText(session.bytes)).toContain('测试添加文本');
  });

  it('keeps single-line and multi-line additions together with undo and redo', async () => {
    const session = new PdfSession(await blankPdf());
    await session.change(async (doc) => {
      await addText(doc, 0, {
        text: '第一行\n第二行',
        x: 72,
        y: 650,
        size: 14,
        underline: true,
      });
    });
    const added = session.bytes;
    expect(await extractText(added)).toContain('第一行');
    expect(await extractText(added)).toContain('第二行');

    expect(session.undo()).toBe(true);
    expect(session.dirty).toBe(false);
    expect(await extractText(session.bytes)).not.toContain('第一行');

    expect(session.redo()).toBe(true);
    expect(session.dirty).toBe(true);
    expect(await extractText(session.bytes)).toContain('第二行');
  });

  it('rejects empty and oversized text additions', async () => {
    const source = await blankPdf();
    const session = new PdfSession(source);
    await expect(
      session.change(async (doc) => {
        await addText(doc, 0, { text: '   ', x: 72, y: 700 });
      }),
    ).rejects.toThrow('Enter some text.');
    await expect(
      session.change(async (doc) => {
        await addText(doc, 0, { text: 'a'.repeat(5001), x: 72, y: 700 });
      }),
    ).rejects.toThrow('Keep text edits under 5,000 characters.');
    expect(session.dirty).toBe(false);
  });
});

describe('exported file names', () => {
  it('falls back to a Chinese untitled name and cleans separators', () => {
    expect(safeName('')).toBe('未命名.pdf');
    expect(safeName('   ')).toBe('未命名.pdf');
    expect(safeName('季度:报告/终稿.PDF')).toBe('季度 报告 终稿.pdf');
    expect(safeName('报告.docx')).toBe('报告.docx.pdf');
  });

  it('keeps names within the byte budget without splitting characters', () => {
    const name = safeName('报'.repeat(100));
    expect(name.endsWith('.pdf')).toBe(true);
    expect(Buffer.byteLength(name.replace(/\.pdf$/, ''), 'utf8')).toBeLessThanOrEqual(180);
    expect(name.replace(/\.pdf$/, '')).toBe('报'.repeat(60));
  });
});
