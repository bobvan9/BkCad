import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import { lucideIconNodes } from '../src/lib/ui.js';
import { toolGlyph } from '../src/shell/icons.js';
import { RIBBON_ICON_TONES } from '../src/shell/ribbon-icons.js';

const editorSource = readFileSync(new URL('../src/editor.js', import.meta.url), 'utf8');
const ribbonStart = editorSource.indexOf('const ribbon = createRibbon({');
const ribbonBlock = editorSource.slice(ribbonStart, editorSource.indexOf('\n  });', ribbonStart));
const ribbonIcons = [
  ...new Set([...ribbonBlock.matchAll(/icon:\s*'([^']+)'/g)].map((match) => match[1])),
];

describe('ribbon icon tones', () => {
  it('gives every ribbon command one semantic tone per drawn shape', () => {
    expect(ribbonIcons.length).toBeGreaterThan(0);
    for (const name of ribbonIcons) {
      const tones = RIBBON_ICON_TONES[name];
      if (!tones) throw new Error(`Ribbon icon "${name}" has no semantic tones`);
      expect(tones, name).toMatch(/^[btavrg]+$/);
      const glyph = toolGlyph(name);
      const shapes = glyph ? 1 + (glyph[1] ? 1 : 0) : lucideIconNodes(name)?.length;
      if (!shapes) throw new Error(`Ribbon icon "${name}" is not a known glyph or Lucide icon`);
      expect(tones.length, name).toBe(shapes);
    }
  });
});
