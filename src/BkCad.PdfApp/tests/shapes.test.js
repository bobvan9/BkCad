import { describe, expect, it } from 'vitest';
import { PDFDocument } from 'pdf-lib';
import { blankPdf, drawMark } from '../src/core/document.js';
import { t } from '../src/lib/i18n.js';

const contentOf = async (mark) => {
  const doc = await PDFDocument.load(await blankPdf());
  drawMark(doc, 0, mark);
  const contents = doc.getPage(0).node.Contents();
  const stream = doc.context.lookup(contents.get(0));
  return new TextDecoder().decode(stream.getUnencodedContents());
};

describe('shape tool', () => {
  const rect = { x: 10, y: 20, width: 100, height: 50 };

  it('draws a solid rectangle as a filled path in the chosen color', async () => {
    const content = await contentOf({
      type: 'shape',
      shape: 'solid-rectangle',
      hex: '#ff0000',
      width: 2,
      rect,
    });
    expect(content).toContain('1 0 0 rg');
    expect(content).not.toContain('1 0 0 RG');
    expect(content).toMatch(/\bh\nf\n/);
  });

  it('keeps an ordinary rectangle as an outline', async () => {
    const content = await contentOf({
      type: 'shape',
      shape: 'rectangle',
      hex: '#ff0000',
      width: 2,
      rect,
    });
    expect(content).toContain('1 0 0 RG');
    expect(content).toMatch(/\bh\nS\n/);
    expect(content).not.toContain('1 0 0 rg');
  });

  it('names and explains the solid rectangle in Chinese', () => {
    expect(t('Solid rectangle')).toBe('实心矩形');
    expect(t('Drag to draw a solid rectangle. Hold Shift for a square.')).toBe(
      '拖动以绘制实心矩形。按住 Shift 可绘制正方形。',
    );
  });
});
