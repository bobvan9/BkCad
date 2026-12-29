/**
 * Thin, semantically coloured icons for the PDF ribbon, matching the desktop BkCad ribbon
 * (src/BkCad.App/Chrome/RibbonIconStyle.cs): Lucide icons tint each shape with the palette and
 * the drawn tool glyphs keep their outline in blue with a semantic accent. Interface glyphs
 * (chevrons, scroll arrows, carets) stay single-ink in lib/ui.js.
 */
import { lucideIconNodes } from '../lib/ui.js';
import { toolGlyph } from './icons.js';

const NS = 'http://www.w3.org/2000/svg';
const TONE_LETTERS = new Set(['b', 't', 'a', 'v', 'r', 'g']);

/**
 * One tone per shape in document order, matching the desktop palette:
 * b blue, t teal, a amber, v violet, r rose, g green.
 * For the drawn glyphs in shell/icons.js the first tone is the outline path and the second
 * (when present) is the accent path.
 */
export const RIBBON_ICON_TONES = {
  // Lucide line icons used by the ribbon
  ArrowDown: 'ba',
  ArrowUp: 'ab',
  BookOpen: 'tb',
  Bookmark: 'a',
  Check: 'g',
  ChevronDown: 'v',
  Circle: 'b',
  ClipboardPaste: 'btaba',
  Copy: 'bt',
  Download: 'aba',
  Droplets: 'tt',
  Expand: 'bbbbbbbb',
  FileOutput: 'btaa',
  FilePlus2: 'btgg',
  FileText: 'btaaa',
  Files: 'bta',
  FolderOpen: 'a',
  Hand: 'bbbt',
  Hash: 'vvvv',
  Highlighter: 'ab',
  Image: 'bat',
  ImageDown: 'btta',
  Images: 'tbab',
  Info: 'baa',
  LayoutGrid: 'bttt',
  ListChecks: 'bbbgg',
  ListTree: 'tttbb',
  LockOpen: 'aa',
  Maximize: 'bbbb',
  MessageSquareText: 'baaa',
  Minus: 'r',
  Moon: 'v',
  MousePointer2: 'b',
  MoveHorizontal: 'aba',
  PanelLeft: 'bt',
  Pencil: 'ba',
  Plus: 'gg',
  Redo2: 'ab',
  RotateCcw: 'ba',
  RotateCw: 'ba',
  Save: 'bta',
  SaveAll: 'aatb',
  Scissors: 'rbbrb',
  Search: 'tb',
  Settings2: 'btbt',
  Shrink: 'bbbb',
  Signature: 'vb',
  Square: 'b',
  StickyNote: 'bt',
  Strikethrough: 'bbr',
  Trash2: 'rrrrr',
  Type: 'baa',
  Underline: 'ba',
  Undo2: 'ab',
  Upload: 'aab',
  Volume2: 'bta',
  ZoomIn: 'btaa',
  ZoomOut: 'bta',
  // Drawn tool glyphs (shell/icons.js)
  accessibility: 'bt',
  'add-image': 'bt',
  'add-text': 'ba',
  'all-tools': 'br',
  attachments: 'b',
  background: 'bg',
  batch: 'ba',
  bates: 'bv',
  certificate: 'ba',
  combine: 'bv',
  comment: 'ba',
  compare: 'bt',
  compress: 'br',
  convert: 'bt',
  create: 'bg',
  crop: 'bt',
  'document-properties': 'ba',
  edit: 'br',
  export: 'ba',
  extract: 'bg',
  'fill-sign': 'bv',
  flatten: 'bt',
  form: 'bv',
  'header-footer': 'br',
  'insert-pages': 'bg',
  layers: 'bt',
  link: 'bt',
  measure: 'ba',
  ocr: 'bg',
  organize: 'bg',
  'page-numbers': 'bv',
  print: 'ba',
  protect: 'bv',
  'read-aloud': 'bt',
  redact: 'br',
  rotate: 'ba',
  signatures: 'bv',
  split: 'bg',
  stamp: 'ba',
  standards: 'bg',
  watermark: 'bt',
};

function toneAt(name, index) {
  const tones = RIBBON_ICON_TONES[name];
  const tone = tones && tones[index];
  return tone && TONE_LETTERS.has(tone) ? tone : 'b';
}

function rootSvg(size, strokeWidth) {
  const svg = document.createElementNS(NS, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', String(size));
  svg.setAttribute('height', String(size));
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('focusable', 'false');
  svg.setAttribute('class', 'tool-icon ribbon-icon');
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke-width', String(strokeWidth));
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  return svg;
}

function toneClass(tone, fill = false) {
  return `rb-tone-${tone}${fill ? ' rb-tone-fill' : ''}`;
}

function lucideRibbonIcon(name, size, big) {
  const nodes = lucideIconNodes(name);
  if (!nodes) return null;
  const svg = rootSvg(size, big ? 0.8 : 2);
  nodes.forEach(([tag, attrs], index) => {
    const shape = document.createElementNS(NS, tag);
    const solid = attrs.fill === 'currentColor';
    for (const [key, value] of Object.entries(attrs)) {
      if (key === 'fill' || key === 'stroke' || key === 'stroke-width') continue;
      shape.setAttribute(key, String(value));
    }
    shape.setAttribute('class', toneClass(toneAt(name, index), solid));
    svg.append(shape);
  });
  return svg;
}

function glyphRibbonIcon(name, size, big) {
  const glyph = toolGlyph(name);
  if (!glyph) return null;
  const [outline, accent, kind] = glyph;
  const svg = rootSvg(size, big ? 0.8 : 2);
  const addPath = (d, index, fill) => {
    if (!d) return;
    const shape = document.createElementNS(NS, 'path');
    shape.setAttribute('d', d);
    shape.setAttribute('class', toneClass(toneAt(name, index), fill));
    svg.append(shape);
  };
  addPath(outline, 0, false);
  addPath(accent, 1, kind === 'fill');
  return svg;
}

export function ribbonIcon(name, size = 30, big = true) {
  if (!name) return null;
  return glyphRibbonIcon(name, size, big) || lucideRibbonIcon(name, size, big);
}
