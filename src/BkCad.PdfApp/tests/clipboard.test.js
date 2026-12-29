import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { PDFDocument, StandardFonts, rgb } from 'pdf-lib';
import { OPS } from 'pdfjs-dist/legacy/build/pdf.mjs';
import { blankPdf, visibleBox } from '../src/core/document.js';
import {
  addCallout,
  addInkAnnotation,
  addShapeAnnotation,
  addTextBox,
  listAnnotations,
} from '../src/core/annotations.js';
import {
  canCopyAnnotationEntry,
  captureAnnotation,
  captureText,
  parsePdfClipboard,
  pastePdfClipboard,
  placementDelta,
  serializePdfClipboard,
} from '../src/core/clipboard.js';
import { inspectText } from '../src/core/text-edit.js';
import { openPdf, stubFontFetch } from './helpers/pdf.js';

let restoreFetch;
beforeAll(() => {
  restoreFetch = stubFontFetch();
});
afterAll(() => restoreFetch?.());

const boxClose = (actual, expected, digits = 2) => {
  expect(actual.x).toBeCloseTo(expected.x, digits);
  expect(actual.y).toBeCloseTo(expected.y, digits);
  expect(actual.width).toBeCloseTo(expected.width, digits);
  expect(actual.height).toBeCloseTo(expected.height, digits);
};
const pointClose = (actual, expected, digits = 2) => {
  expect(actual.x).toBeCloseTo(expected.x, digits);
  expect(actual.y).toBeCloseTo(expected.y, digits);
};

async function inspectRuns(bytes) {
  const doc = await PDFDocument.load(bytes);
  const { doc: pdfjsDoc, task } = await openPdf(bytes);
  try {
    const page = await pdfjsDoc.getPage(1);
    return await inspectText(doc, 0, page, OPS);
  } finally {
    await task.destroy();
  }
}

async function textPage(text, { size = [300, 400], x = 90, y = 260, fontSize = 18 } = {}) {
  const doc = await PDFDocument.create();
  const page = doc.addPage(size);
  const font = await doc.embedFont(StandardFonts.Helvetica);
  page.drawText(text, { x, y, size: fontSize, font, color: rgb(0.1, 0.2, 0.3) });
  return doc.save();
}

describe('PDF clipboard placement', () => {
  it('keeps source coordinates when they fit and clamps to the nearest target edge', () => {
    const source = { x: 0, y: 0, width: 400, height: 500 };
    const same = { x: 0, y: 0, width: 400, height: 500 };
    const bounds = { x: 300, y: 20, width: 80, height: 30 };
    expect(placementDelta(source, same, bounds)).toEqual({ dx: 0, dy: 0 });

    const smaller = { x: 0, y: 0, width: 250, height: 200 };
    expect(placementDelta(source, smaller, bounds)).toEqual({ dx: -130, dy: 0 });
    expect(placementDelta(source, smaller, { x: 20, y: 480, width: 80, height: 30 })).toEqual({
      dx: 0,
      dy: -310,
    });

    const offset = { x: 10, y: 20, width: 400, height: 500 };
    expect(placementDelta(source, offset, bounds)).toEqual({ dx: 10, dy: 20 });
    const offsetSmaller = { x: 10, y: 20, width: 250, height: 200 };
    expect(placementDelta(source, offsetSmaller, bounds)).toEqual({ dx: -120, dy: 20 });
  });

  it('starts oversized items at the target lower-left corner', () => {
    const delta = placementDelta(
      { x: 0, y: 0, width: 400, height: 500 },
      { x: 5, y: 7, width: 200, height: 100 },
      { x: 50, y: 60, width: 300, height: 150 },
    );
    expect(delta).toEqual({ dx: -45, dy: -53 });
  });
});

describe('PDF clipboard payloads', () => {
  it('rejects foreign, malformed and empty payloads', () => {
    const page = { x: 0, y: 0, width: 300, height: 400 };
    const item = { kind: 'text', text: 'Hi', x: 1, y: 2, size: 12 };
    expect(parsePdfClipboard('plain text')).toBeNull();
    expect(parsePdfClipboard('')).toBeNull();
    expect(parsePdfClipboard('{')).toBeNull();
    expect(parsePdfClipboard(JSON.stringify({ app: 'other', v: 1, kind: 'pdf', data: {} }))).toBeNull();
    expect(
      parsePdfClipboard(JSON.stringify({ app: 'bkcad', v: 2, kind: 'pdf', data: { page, items: [item] } })),
    ).toBeNull();
    expect(
      parsePdfClipboard(JSON.stringify({ app: 'bkcad', v: 1, kind: 'paint', data: { page, items: [item] } })),
    ).toBeNull();
    expect(
      parsePdfClipboard(JSON.stringify({ app: 'bkcad', v: 1, kind: 'pdf', data: { page, items: [] } })),
    ).toBeNull();
    expect(
      parsePdfClipboard(
        JSON.stringify({
          app: 'bkcad',
          v: 1,
          kind: 'pdf',
          data: { type: 'text', page: { x: 0, y: 0, width: 0, height: 1 }, items: [item] },
        }),
      ),
    ).toBeNull();
  });

  it('round-trips native page text and keeps its position when pasted', async () => {
    const source = await textPage('Hello');
    const runs = await inspectRuns(source);
    const run = runs.find((entry) => entry.text.includes('Hello'));
    expect(run).toBeTruthy();

    const doc = await PDFDocument.load(source);
    const data = captureText(doc, 0, run);
    expect(data).toMatchObject({
      type: 'text',
      page: { x: 0, y: 0, width: 300, height: 400 },
    });
    expect(data.items[0]).toMatchObject({
      kind: 'text',
      text: 'Hello',
      x: 90,
      y: 260,
      size: 18,
      hex: '#1a334c',
    });
    expect(data.items[0].bounds.width).toBeGreaterThan(40);
    expect(captureText(doc, 0, { ...run, text: '   ' })).toBeNull();

    const parsed = parsePdfClipboard(serializePdfClipboard(data));
    expect(parsed).toMatchObject({ type: 'text', items: data.items });

    const target = await PDFDocument.load(await blankPdf([300, 400]));
    const pasted = await pastePdfClipboard(target, 0, parsed);
    expect(pasted).toMatchObject({ count: 1, dx: 0, dy: 0 });

    const saved = await target.save();
    const pastedRuns = await inspectRuns(saved);
    const pastedRun = pastedRuns.find((entry) => entry.text.includes('Hello'));
    expect(pastedRun).toBeTruthy();
    expect(pastedRun.transform[4]).toBeCloseTo(90, 2);
    expect(pastedRun.transform[5]).toBeCloseTo(260, 2);
    expect(Math.hypot(pastedRun.transform[2], pastedRun.transform[3])).toBeCloseTo(18, 2);
  });

  it('pastes Chinese text and moves it inside a smaller target page', async () => {
    const source = await PDFDocument.load(await blankPdf([300, 400]));
    const { addText } = await import('../src/core/document.js');
    await addText(source, 0, { text: '尺寸标注', x: 250, y: 30, size: 14, hex: '#cc0000' });
    const bytes = await source.save();
    const runs = await inspectRuns(bytes);
    const run = runs.find((entry) => entry.text.includes('尺寸标注'));
    expect(run).toBeTruthy();
    const data = captureText(await PDFDocument.load(bytes), 0, run);
    expect(data.items[0]).toMatchObject({ text: '尺寸标注', hex: '#cc0000', size: 14 });

    const target = await PDFDocument.load(await blankPdf([180, 240]));
    const pasted = await pastePdfClipboard(target, 0, data);
    expect(pasted.count).toBe(1);
    const saved = await target.save();
    const targetRuns = await inspectRuns(saved);
    const pastedRun = targetRuns.find((entry) => entry.text.includes('尺寸标注'));
    expect(pastedRun).toBeTruthy();
    const pastedSize = Math.hypot(pastedRun.transform[2], pastedRun.transform[3]);
    const width = data.items[0].bounds.width;
    const left = pastedRun.transform[4];
    expect(pastedSize).toBeCloseTo(14, 2);
    expect(left).toBeGreaterThanOrEqual(0);
    expect(left).toBeLessThanOrEqual(180 - width + 0.5);
    expect(left).toBeCloseTo(180 - width, 1);
  });

  it('skips malformed items and mismatched kinds', async () => {
    const doc = await PDFDocument.load(await blankPdf([300, 400]));
    const page = visibleBox(doc.getPage(0));
    const data = {
      type: 'text',
      page,
      items: [
        { kind: 'text', text: 'Valid', x: 20, y: 40, size: 12 },
        { kind: 'text', text: '', x: 20, y: 80, size: 12 },
        { kind: 'text', text: 'Bad', x: Number.NaN, y: 80, size: 12 },
      ],
    };
    const result = await pastePdfClipboard(doc, 0, data);
    expect(result.count).toBe(1);
    expect(listAnnotations(doc, 0)).toHaveLength(0);
    const mixed = await pastePdfClipboard(doc, 0, {
      type: 'text',
      page,
      items: [
        { kind: 'text', text: 'Valid', x: 20, y: 120, size: 12 },
        { kind: 'annotation', subtype: 'Square', rect: { x: 1, y: 2, width: 3, height: 4 } },
      ],
    });
    expect(mixed.count).toBe(0);
    const mismatch = await pastePdfClipboard(doc, 0, {
      type: 'annotations',
      page,
      items: [{ kind: 'text', text: 'Wrong', x: 1, y: 1, size: 10 }],
    });
    expect(mismatch.count).toBe(0);
  });
});

describe('PDF clipboard annotations', () => {
  async function sourceWithAnnotations() {
    const doc = await PDFDocument.load(await blankPdf([400, 500]));
    await addTextBox(doc, 0, {
      rect: { x: 50, y: 360, width: 150, height: 40 },
      text: '复核尺寸',
      author: '张三',
      fontSize: 12,
      color: '#123456',
      fill: '#fff2cc',
      borderColor: '#cc0000',
      borderWidth: 2,
      align: 'center',
      opacity: 0.8,
    });
    await addCallout(doc, 0, {
      rect: { x: 180, y: 260, width: 150, height: 36 },
      anchor: { x: 100, y: 180 },
      ending: 'ClosedArrow',
      text: 'Callout text',
      author: '李四',
      fontSize: 11,
      color: '#224466',
      fill: '#eef5ff',
      borderColor: '#224466',
      borderWidth: 1,
    });
    await addShapeAnnotation(doc, 0, {
      kind: 'square',
      rect: { x: 30, y: 90, width: 80, height: 40 },
      color: null,
      fill: '#ffee00',
      width: 0,
      author: '王五',
      text: 'filled rectangle',
    });
    await addShapeAnnotation(doc, 0, {
      kind: 'arrow',
      points: [
        { x: 150, y: 100 },
        { x: 260, y: 140 },
      ],
      color: '#e5322d',
      width: 2,
      dash: [4, 3],
      opacity: 0.7,
      author: '王五',
      text: 'arrow note',
    });
    await addShapeAnnotation(doc, 0, {
      kind: 'polyline',
      points: [
        { x: 20, y: 40 },
        { x: 60, y: 60 },
        { x: 90, y: 45 },
      ],
      color: '#0088aa',
      width: 1.5,
      lineEndings: ['None', 'OpenArrow'],
      author: '张三',
    });
    await addShapeAnnotation(doc, 0, {
      kind: 'polygon',
      points: [
        { x: 220, y: 400 },
        { x: 280, y: 400 },
        { x: 280, y: 450 },
        { x: 220, y: 450 },
      ],
      color: '#333333',
      fill: '#dddddd',
      width: 1,
      author: '张三',
    });
    await addShapeAnnotation(doc, 0, {
      kind: 'cloud',
      rect: { x: 240, y: 300, width: 120, height: 60 },
      color: '#aa00aa',
      fill: '#f5ddff',
      width: 1.2,
      intensity: 1.5,
      author: '李四',
    });
    await addInkAnnotation(doc, 0, {
      strokes: [
        [
          { x: 40, y: 200 },
          { x: 70, y: 220 },
          { x: 100, y: 205 },
        ],
        [
          { x: 50, y: 180 },
          { x: 90, y: 170 },
        ],
      ],
      color: '#1a5fb4',
      width: 2.5,
      opacity: 0.9,
      author: '王五',
      text: 'sketch',
    });
    return { doc, bytes: await doc.save() };
  }

  it('copies every supported comment type into another PDF with matching geometry', async () => {
    const source = await sourceWithAnnotations();
    const sourceDoc = await PDFDocument.load(source.bytes);
    const sourceEntries = listAnnotations(sourceDoc, 0);
    expect(sourceEntries).toHaveLength(8);
    expect(sourceEntries.every(canCopyAnnotationEntry)).toBe(true);

    const target = await PDFDocument.load(await blankPdf([400, 500]));
    for (const entry of sourceEntries) {
      const data = captureAnnotation(sourceDoc, 0, entry);
      expect(data).toBeTruthy();
      const parsed = parsePdfClipboard(serializePdfClipboard(data));
      expect(parsed).toMatchObject({ type: 'annotations' });
      const result = await pastePdfClipboard(target, 0, parsed);
      expect(result.count).toBe(1);
    }

    const pasted = listAnnotations(target, 0);
    expect(pasted).toHaveLength(8);

    const textBox = pasted.find((entry) => entry.subtype === 'FreeText' && !entry.points);
    expect(textBox).toMatchObject({
      contents: '复核尺寸',
      author: '张三',
      color: '#123456',
      fill: '#fff2cc',
      borderColor: '#cc0000',
      width: 2,
      align: 'center',
      opacity: 0.8,
      fontSize: 12,
    });
    expect(textBox.box.x).toBeCloseTo(50, 1);
    expect(textBox.box.y).toBeCloseTo(360, 1);
    expect(textBox.box.width).toBeCloseTo(150, 1);
    expect(textBox.box.height).toBeCloseTo(40, 1);

    const callout = pasted.find((entry) => entry.subtype === 'FreeText' && entry.points);
    expect(callout).toMatchObject({
      contents: 'Callout text',
      author: '李四',
      intent: 'FreeTextCallout',
      lineEndings: ['ClosedArrow', 'None'],
      color: '#224466',
      fill: '#eef5ff',
      fontSize: 11,
    });
    expect(callout.box.x).toBeCloseTo(180, 1);
    expect(callout.box.y).toBeCloseTo(260, 1);
    expect(callout.box.width).toBeCloseTo(150, 1);
    expect(callout.box.height).toBeCloseTo(36, 1);
    pointClose(callout.points[0], { x: 100, y: 180 }, 1);

    const square = pasted.find((entry) => entry.subtype === 'Square');
    expect(square).toMatchObject({
      color: null,
      fill: '#ffee00',
      width: 0,
      author: '王五',
      contents: 'filled rectangle',
    });

    const arrow = pasted.find((entry) => entry.subtype === 'Line');
    expect(arrow).toMatchObject({
      intent: 'LineArrow',
      color: '#e5322d',
      width: 2,
      opacity: 0.7,
      author: '王五',
      contents: 'arrow note',
    });
    expect(arrow.dash).toEqual([4, 3]);
    pointClose(arrow.points[0], { x: 150, y: 100 }, 1);
    pointClose(arrow.points[1], { x: 260, y: 140 }, 1);

    const polyline = pasted.find((entry) => entry.subtype === 'PolyLine');
    expect(polyline).toMatchObject({ color: '#0088aa', width: 1.5 });
    expect(polyline.points).toHaveLength(3);
    pointClose(polyline.points[2], { x: 90, y: 45 }, 1);
    expect(polyline.lineEndings).toEqual(['None', 'OpenArrow']);

    const polygons = pasted.filter((entry) => entry.subtype === 'Polygon');
    expect(polygons).toHaveLength(2);
    const polygon = polygons.find((entry) => entry.intent !== 'PolygonCloud');
    expect(polygon).toMatchObject({ color: '#333333', fill: '#dddddd', width: 1 });
    expect(polygon.points).toHaveLength(4);
    pointClose(polygon.points[2], { x: 280, y: 450 }, 1);
    const cloud = polygons.find((entry) => entry.intent === 'PolygonCloud');
    expect(cloud).toMatchObject({ color: '#aa00aa', fill: '#f5ddff', width: 1.2 });
    expect(cloud.cloud).toBeCloseTo(1.5, 2);

    const ink = pasted.find((entry) => entry.subtype === 'Ink');
    expect(ink).toMatchObject({
      color: '#1a5fb4',
      width: 2.5,
      opacity: 0.9,
      author: '王五',
      contents: 'sketch',
    });
    expect(ink.points).toHaveLength(2);
    expect(ink.points[0]).toHaveLength(3);
    pointClose(ink.points[0][2], { x: 100, y: 205 }, 1);
    pointClose(ink.points[1][1], { x: 90, y: 170 }, 1);
  });

  it('moves pasted comments inside a smaller target while keeping their relative spot', async () => {
    const source = await PDFDocument.load(await blankPdf([400, 500]));
    await addTextBox(source, 0, {
      rect: { x: 300, y: 20, width: 80, height: 30 },
      text: 'Corner note',
      fontSize: 10,
    });
    const entry = listAnnotations(source, 0)[0];
    const data = captureAnnotation(source, 0, entry);

    const target = await PDFDocument.load(await blankPdf([250, 300]));
    const pasted = await pastePdfClipboard(target, 0, data);
    expect(pasted.count).toBe(1);
    const moved = listAnnotations(target, 0)[0];
    expect(moved.box.x).toBeCloseTo(170, 1);
    expect(moved.box.y).toBeCloseTo(20, 1);
    expect(moved.box.x + moved.box.width).toBeLessThanOrEqual(250.01);
  });

  it('refuses comments that cannot be redrawn', () => {
    expect(canCopyAnnotationEntry({ subtype: 'Square', editable: false, rect: { x: 1, y: 2, width: 3, height: 4 } })).toBe(false);
    expect(canCopyAnnotationEntry({ subtype: 'Stamp', editable: true, rect: { x: 1, y: 2, width: 3, height: 4 } })).toBe(false);
    expect(canCopyAnnotationEntry({ subtype: 'Square', editable: true, rect: { x: 1, y: 2, width: 3, height: 4 }, group: [{ x: 1, y: 2, width: 1, height: 1 }] })).toBe(false);
    expect(canCopyAnnotationEntry({ subtype: 'Square', editable: true, rect: { x: 1, y: 2, width: 0, height: 4 } })).toBe(false);
    expect(captureAnnotation({ getPage: () => { throw new Error('should not read'); } }, 0, { subtype: 'Stamp', editable: true, rect: { x: 1, y: 2, width: 3, height: 4 } })).toBeNull();
  });
});
