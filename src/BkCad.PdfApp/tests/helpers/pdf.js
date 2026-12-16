import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import * as pdfjs from 'pdfjs-dist/legacy/build/pdf.mjs';
import { PDFDocument, StandardFonts } from 'pdf-lib';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(HERE, '../..');
const PUBLIC_DIR = path.join(PROJECT_ROOT, 'public');

/**
 * Replace global fetch so the bundled fonts (public/fonts/...) load from disk in Node, where
 * the relative URLs used by the browser build have no server behind them.
 */
export function stubFontFetch() {
  const original = globalThis.fetch;
  globalThis.fetch = async (input, init) => {
    const url =
      typeof input === 'string' ? input : input instanceof URL ? input.href : input?.url ?? '';
    const clean = url.split(/[?#]/)[0];
    const marker = clean.indexOf('fonts/');
    if (marker >= 0 && !clean.startsWith('blob:') && !clean.startsWith('data:')) {
      const file = path.join(PUBLIC_DIR, clean.slice(marker));
      try {
        return new Response(await readFile(file), { status: 200 });
      } catch (error) {
        if (error?.code === 'ENOENT') return new Response(null, { status: 404 });
        throw error;
      }
    }
    return original(input, init);
  };
  return () => {
    globalThis.fetch = original;
  };
}

export async function openPdf(bytes) {
  const task = pdfjs.getDocument({
    data: bytes.slice(),
    useSystemFonts: true,
    disableFontFace: true,
  });
  const doc = await task.promise;
  return { doc, task };
}

/** Text of every page, in order, with the text items of each page joined without separators. */
export async function pageTexts(bytes) {
  const { doc, task } = await openPdf(bytes);
  const pages = [];
  try {
    for (let i = 1; i <= doc.numPages; i++) {
      const page = await doc.getPage(i);
      const content = await page.getTextContent();
      pages.push(content.items.map((item) => item.str ?? '').join(''));
    }
  } finally {
    await task.destroy();
  }
  return pages;
}

export async function extractText(bytes) {
  return (await pageTexts(bytes)).join('\n');
}

export const compact = (text) => String(text).replace(/\s+/g, '');

/**
 * A PDF whose pages are lists of lines; a line is a string or a list of [text, size] runs drawn
 * one after another.
 */
export async function buildPdf(pages) {
  const doc = await PDFDocument.create();
  const font = await doc.embedFont(StandardFonts.Helvetica);
  for (const lines of pages) {
    const page = doc.addPage([612, 792]);
    lines.forEach((line, k) => {
      let x = 72;
      const y = 700 - k * 30;
      for (const [text, size] of typeof line === 'string' ? [[line, 12]] : line) {
        page.drawText(text, { x, y, size, font });
        x += font.widthOfTextAtSize(text, size);
      }
    });
  }
  return { bytes: await doc.save(), font };
}

/** A simple PDF with one page per entry; each page has a single numbered marker line. */
export async function numberedPdf(count) {
  const pages = Array.from({ length: count }, (_, i) => [`Page ${i + 1}`]);
  return (await buildPdf(pages)).bytes;
}
