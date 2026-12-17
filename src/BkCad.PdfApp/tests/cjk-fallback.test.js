import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import { CJK_FALLBACK_URL, patchCjkFallbackSource } from '../scripts/cjk-fallback.mjs';
import { buildDisplayCharset, buildDisplayFont, DISPLAY_FONT_PATH } from '../scripts/cjk-display.mjs';

const WORKER = new URL('../node_modules/pdfjs-dist/build/pdf.worker.mjs', import.meta.url);

describe('CJK font fallback patch', () => {
  it('points every CJK standard-font substitution at the bundled Noto Sans SC', () => {
    const source = readFileSync(WORKER, 'utf8');
    const patched = patchCjkFallbackSource(source);
    expect(CJK_FALLBACK_URL).toBe('cjk/NotoSansSC-Regular.ttf');
    // 13 families with a local list and the 2 bold aliases of HYGoThic-Medium.
    expect(patched.split(`path: "${CJK_FALLBACK_URL}",`).length - 1).toBe(15);
    expect(patched).toContain(
      '  local: ["SimSun", "SimSun Regular", "NSimSun"],\n  path: "cjk/NotoSansSC-Regular.ttf",\n  style: NORMAL,',
    );
    expect(patched).toContain(
      '  local: ["Apple SD Gothic Neo", "AppleGothic", "Source Han Sans KR", "Noto Sans KR", "Noto Sans CJK KR", "Nanum Gothic", "Malgun Gothic", "Dotum", "Gulim"],\n  path: "cjk/NotoSansSC-Regular.ttf",\n  style: MEDIUM,',
    );
    expect(patched).toContain('  alias: "HYGoThic-Medium",\n  path: "cjk/NotoSansSC-Regular.ttf",\n  style: BOLD');
  });

  it('refuses a worker source without the expected entries', () => {
    expect(() => patchCjkFallbackSource('const substitutionMap = new Map();')).toThrow(/Expected one/);
  });
});

describe('CJK display fallback font', () => {
  it('covers simplified and traditional Chinese, kana and Latin', () => {
    const chars = buildDisplayCharset();
    for (const char of ['A', '宋', '体', '黑', '體', '國', 'あ', 'ア', '　', '，', '…']) {
      expect(chars.has(char.codePointAt(0)), char).toBe(true);
    }
  });

  it('matches the committed vendor font', () => {
    const built = buildDisplayFont();
    const committed = readFileSync(DISPLAY_FONT_PATH);
    expect(built.length).toBe(committed.length);
    expect(Buffer.compare(Buffer.from(built), committed)).toBe(0);
    expect(Buffer.from(built.subarray(0, 4)).toString('hex')).toBe('00010000');
  });
});
