import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import * as pdfjs from 'pdfjs-dist/legacy/build/pdf.mjs';
import { PDFDocument, StandardFonts, degrees } from 'pdf-lib';
import {
  OPS,
  buildCompareReport,
  compareDocuments,
  describeSummary,
  diffSequences,
  extractComparable,
  pageTransform,
} from '../src/core/compare.js';
import { t } from '../src/lib/i18n.js';
import {
  buildPdf,
  compact,
  extractText,
  openPdf,
  stubFontFetch,
} from './helpers/pdf.js';

const tasks = [];
let restoreFetch;
beforeAll(() => {
  restoreFetch = stubFontFetch();
});
afterAll(async () => {
  restoreFetch?.();
  await Promise.all(tasks.map((task) => task.destroy()));
});
afterEach(() => vi.restoreAllMocks());

async function open(bytes) {
  const { doc, task } = await openPdf(bytes);
  tasks.push(task);
  return doc;
}

const intro = [
  'Alpha report on quarterly results',
  'Revenue grew strongly in the third quarter of the year.',
  'Costs remained stable across all regions and divisions.',
];
const roadmap = (count, size) => [
  'Section two describes the product roadmap in detail.',
  `We plan to deliver ${count} new features before winter.`,
  [
    ['The ', 12],
    ['launch', size],
    [' date is planned for the middle of May.', 12],
  ],
];
const appendix = [
  'Appendix lists every supplier contract signed this year.',
  'Each contract includes renewal terms and penalties.',
];
const glossary = [
  'Glossary of zebra xylophone quokka terminology entries.',
  'Narwhal ocelot pangolin vocabulary remains unexplained.',
];
const closing = ['Closing remarks thank the entire team for the effort.'];

describe('comparing documents', () => {
  it('uses the operator codes of the installed PDF.js', () => {
    for (const [name, code] of Object.entries(OPS)) expect(pdfjs.OPS[name], name).toBe(code);
  });

  it('reports inserted, deleted, replaced and restyled words, and added and removed pages', async () => {
    const before = await buildPdf([intro, roadmap('three', 12), appendix, closing]);
    const after = await buildPdf([
      [
        intro[0],
        'Revenue grew very strongly in the third quarter of the year.',
        'Costs remained stable across regions and divisions.',
      ],
      roadmap('four', 16),
      glossary,
      closing,
    ]);
    const result = await compareDocuments(await open(before.bytes), await open(after.bytes));
    expect(result.summary).toEqual({
      pages: { old: 4, new: 4 },
      total: 6,
      inserted: 1,
      deleted: 1,
      replaced: 1,
      formatting: 1,
      pagesAdded: 1,
      pagesRemoved: 1,
      pagesMoved: 0,
      imageChanges: 0,
      otherChanges: 0,
    });
    expect(result.pages.map((p) => [p.oldIndex, p.newIndex, p.status])).toEqual([
      [0, 0, 'changed'],
      [1, 1, 'changed'],
      [2, null, 'removed'],
      [null, 2, 'added'],
      [3, 3, 'same'],
    ]);
    const changes = result.pages.flatMap((p) =>
      p.changes.map((c) => [c.type, c.oldText, c.newText, c.oldPage, c.newPage]),
    );
    expect(changes).toEqual([
      ['insert', '', 'very', 0, 0],
      ['delete', 'all', '', 0, 0],
      ['replace', 'three', 'four', 1, 1],
      ['format', 'launch', 'launch', 1, 1],
    ]);
    const format = result.pages[1].changes[1].format;
    expect(format).toEqual({
      old: { font: 'Helvetica', size: 12 },
      new: { font: 'Helvetica', size: 16 },
    });
    expect(describeSummary(result.summary)).toBe(
      '6 changes: 1 insertion, 1 deletion, 1 replacement, 1 formatting change, 1 page inserted, 1 page deleted',
    );
  });

  it('finds no changes between identical documents', async () => {
    const { bytes } = await buildPdf([intro, roadmap('three', 12), appendix]);
    const copy = await buildPdf([intro, roadmap('three', 12), appendix]);
    const result = await compareDocuments(await open(bytes), await open(copy.bytes));
    expect(result.summary.total).toBe(0);
    expect(result.pages.map((p) => p.status)).toEqual(['same', 'same', 'same']);
    expect(describeSummary(result.summary)).toBe('No differences found');
  });

  it('detects moved pages and still diffs them', async () => {
    const before = await buildPdf([intro, roadmap('three', 12), appendix, glossary, closing]);
    const after = await buildPdf([
      intro,
      appendix,
      glossary,
      closing,
      roadmap('five', 12),
    ]);
    const result = await compareDocuments(await open(before.bytes), await open(after.bytes));
    expect(result.summary).toMatchObject({
      pagesMoved: 1,
      pagesAdded: 0,
      pagesRemoved: 0,
      replaced: 1,
    });
    expect(result.summary.total).toBe(2);
    const moved = result.pages.find((p) => p.status === 'moved');
    expect([moved.oldIndex, moved.newIndex]).toEqual([1, 4]);
    expect(moved.changes.map((c) => [c.type, c.oldText, c.newText])).toEqual([
      ['replace', 'three', 'five'],
    ]);
    expect(result.pages.filter((p) => p.status === 'same')).toHaveLength(4);
  });

  it('does not report text that reflowed onto the next page', async () => {
    const lines = Array.from(
      { length: 20 },
      (_, k) => `Line ${k + 1} of the long body text, numbered ${k + 1}.`,
    );
    const before = await buildPdf([lines.slice(0, 10), lines.slice(10)]);
    const after = await buildPdf([
      ['A brand new opening sentence appears here.', ...lines.slice(0, 9)],
      lines.slice(9),
    ]);
    const result = await compareDocuments(await open(before.bytes), await open(after.bytes));
    expect(result.summary.total).toBe(1);
    expect(result.pages[0].changes.map((c) => [c.type, c.newText])).toEqual([
      ['insert', 'A brand new opening sentence appears here.'],
    ]);
  });

  it('maps rectangles to the viewport the way PDF.js does', async () => {
    const doc = await PDFDocument.create();
    for (const rotation of [0, 90, 180, 270]) {
      const page = doc.addPage([300, 500]);
      page.setCropBox(20, 30, 250, 400);
      page.setRotation(degrees(rotation));
    }
    const pdf = await open(await doc.save());
    for (let i = 1; i <= 4; i++) {
      const page = await pdf.getPage(i);
      const expected = page.getViewport({ scale: 1.5 });
      const ours = pageTransform({ view: page.view, rotate: page.rotate }, 1.5);
      expect(ours.width).toBeCloseTo(expected.width, 6);
      expect(ours.height).toBeCloseTo(expected.height, 6);
      ours.transform.forEach((v, k) => expect(v).toBeCloseTo(expected.transform[k], 6));
    }
  });

  it('diffs long sequences quickly through the patience and bisection paths', () => {
    let seed = 7;
    const random = () => (seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648;
    const a = Int32Array.from({ length: 60000 }, () => Math.floor(random() * 5000));
    const b = Array.from(a);
    for (let k = 0; k < 300; k++) b.splice(Math.floor(random() * b.length), 1, 999999 + k);
    const started = Date.now();
    const match = diffSequences(a, Int32Array.from(b));
    expect(Date.now() - started).toBeLessThan(1500);
    let matched = 0,
      last = -1,
      wrong = 0;
    for (let i = 0; i < a.length; i++)
      if (match[i] >= 0) {
        if (match[i] <= last || b[match[i]] !== a[i]) wrong++;
        last = match[i];
        matched++;
      }
    expect(wrong).toBe(0);
    expect(matched).toBeGreaterThanOrEqual(a.length - 300);
  });

  it('extracts words with fonts and sizes, and pictures with their place', async () => {
    const doc = await PDFDocument.create();
    const page = doc.addPage([400, 400]);
    page.drawText('Hello world', {
      x: 50,
      y: 300,
      size: 20,
      font: await doc.embedFont(StandardFonts.TimesRoman),
    });
    const png = await doc.embedPng(
      Uint8Array.from(
        atob(
          'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
        ),
        (c) => c.charCodeAt(0),
      ),
    );
    page.drawImage(png, { x: 100, y: 100, width: 100, height: 50 });
    const { pages } = await extractComparable(await open(await doc.save()));
    expect(pages[0].words.map((w) => [w.text, w.font, w.size])).toEqual([
      ['Hello', 'Times-Roman', 20],
      ['world', 'Times-Roman', 20],
    ]);
    expect(pages[0].images).toEqual([{ rect: [100, 100, 200, 150], w: 1, h: 1 }]);
  });

  it('reports a picture that moved as one change', async () => {
    const png = Uint8Array.from(
      atob(
        'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
      ),
      (c) => c.charCodeAt(0),
    );
    const build = async (x) => {
      const doc = await PDFDocument.create();
      const page = doc.addPage([400, 400]);
      page.drawText('Picture page caption', { x: 50, y: 350, size: 12 });
      page.drawImage(await doc.embedPng(png), { x, y: 100, width: 80, height: 60 });
      return doc.save();
    };
    const result = await compareDocuments(await open(await build(40)), await open(await build(250)));
    expect(result.summary).toMatchObject({ total: 1, imageChanges: 1 });
    expect(result.pages[0].changes).toMatchObject([
      {
        type: 'image',
        detail: 'Image moved',
        oldRects: [[40, 100, 120, 160]],
        newRects: [[250, 100, 330, 160]],
      },
    ]);
  });
});

describe('Chinese compare report', () => {
  const buildResult = async () => {
    const before = await buildPdf([intro, roadmap('three', 12), appendix, closing]);
    const after = await buildPdf([
      [intro[0], 'Revenue grew very strongly in the third quarter of the year.', intro[2]],
      roadmap('four', 12),
      closing,
    ]);
    return compareDocuments(await open(before.bytes), await open(after.bytes));
  };

  it('writes the full report in Chinese, including the date line', async () => {
    const result = await buildResult();
    vi.spyOn(Date.prototype, 'toLocaleString').mockReturnValue('2026/1/2 15:04:00');
    const bytes = await buildCompareReport(result, {
      oldName: 'draft-v1.pdf',
      newName: 'draft-v2.pdf',
      date: new Date(2026, 0, 2, 15, 4),
      translate: t,
    });
    expect(bytes).toBeInstanceOf(Uint8Array);
    const text = compact(await extractText(bytes));
    expect(text).toContain('对比报告');
    expect(text).toContain('旧文件：draft-v1.pdf（4页）');
    expect(text).toContain('新文件：draft-v2.pdf（3页）');
    expect(text).toContain('对比日期：2026/1/215:04:00');
    expect(text).toContain('共3处更改：插入1处，替换1处，删除页面1页');
    expect(text).toContain('第1页');
    expect(text).toContain('插入“very”');
    expect(text).toContain('第2页');
    expect(text).toContain('将“three”替换为“four”');
    expect(text).toContain('第3页（旧）');
    expect(text).toContain('已删除第3页');
    expect(text).not.toContain('?');
  });

  it('falls back to a numeric date the embedded fonts can print', async () => {
    const result = await buildResult();
    vi.spyOn(Date.prototype, 'toLocaleString').mockReturnValue('٢٠٢٦/١/٢ ٣:٠٤:٠٠ م');
    const bytes = await buildCompareReport(result, {
      date: new Date(2026, 0, 2, 15, 4),
      translate: t,
    });
    const text = compact(await extractText(bytes));
    expect(text).toContain('对比日期：2026-01-0215:04');
  });

  it('says there are no differences when both files match', async () => {
    const { bytes } = await buildPdf([intro]);
    const result = await compareDocuments(await open(bytes), await open(bytes));
    const report = await buildCompareReport(result, { translate: t });
    const text = compact(await extractText(report));
    expect(text).toContain('对比报告');
    expect(text).toContain('未发现差异');
    expect(text).toContain('对比日期：');
  });
});
