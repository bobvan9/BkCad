/**
 * The editable BkCad dimension file (`.bk2d`): a ZIP container with `manifest.json`
 * (page geometry plus the editable dimension `items` array), a dedicated `log.json`
 * modification log, and one PNG preview per page, wrapped in a lightweight AES-256-GCM
 * envelope. The built-in key only deters casual archive editing and detects tampering;
 * it is not password-grade protection.
 */
import { crc32 } from '../lib/crc32.js';
import { zipPackage } from './ooxml-zip.js';
import {
  BK2D_LOG_ENTRY,
  MAX_DIMENSION_LOG_BYTES,
  createDimensionLog,
  normalizeDimensionLog,
  parseDimensionLog,
} from './dimension-log.js';
import {
  DEFAULT_INCREMENT,
  DEFAULT_START_NUMBER,
  DIMENSION_TYPE_NAMES,
  INSPECT_TOOL_NAMES,
  QUANTITY_INSPECT_TOOL,
  defaultInspectTool,
  dimensionTypeName,
  isNumericDimensionType,
  isQuantityDimensionType,
  isValidIncrement,
  isValidStartNumber,
  normalizeManualDimensionNumbers,
  renumberDimensions,
} from './dimension-recognition.js';

export const BK2D_EXTENSION = '.bk2d';
export const BK2D_FORMAT = 'bk2d';
export const BK2D_VERSION = 1;
export const BK2D_MIME = 'application/vnd.bkcad.bk2d';
export const BK2D_ENVELOPE_MAGIC = 'BK2DENC1';
export const MAX_DIMENSION_FILE_BYTES = 512 * 1024 * 1024;

const MAX_ZIP_ENTRIES = 4096;
const MAX_PAGES = 1000;
const MAX_MANIFEST_BYTES = 64 * 1024 * 1024;
const MAX_PAGE_IMAGE_BYTES = 64 * 1024 * 1024;
const MAX_UNCOMPRESSED_BYTES = 768 * 1024 * 1024;
const PNG_SIGNATURE = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true });
const ENVELOPE_MAGIC_BYTES = encoder.encode(BK2D_ENVELOPE_MAGIC);
const ENVELOPE_IV_BYTES = 12;
const ENVELOPE_TAG_BYTES = 16;
const ENVELOPE_OVERHEAD =
  ENVELOPE_MAGIC_BYTES.length + ENVELOPE_IV_BYTES + ENVELOPE_TAG_BYTES;
const ENVELOPE_KEY_BYTES = new Uint8Array([
  0x7b, 0x2b, 0x9d, 0x5e, 0x41, 0xc3, 0x86, 0x1f, 0xa4, 0x62, 0x0d, 0xf8, 0x39, 0xe5,
  0x73, 0xbc, 0x18, 0x4a, 0xd6, 0x92, 0x6c, 0x07, 0xaf, 0x55, 0xe1, 0x3c, 0x80, 0x2f,
  0xb9, 0x64, 0x0e, 0xc7,
]);
let envelopeKeyPromise = null;

const invalidFile = () => new Error('This is not a valid BkCad dimension file.');
const writeFailed = () => new Error('The dimension file could not be written.');

function getEnvelopeKey() {
  if (!globalThis.crypto?.subtle) throw new Error('Secure crypto is unavailable.');
  if (!envelopeKeyPromise) {
    envelopeKeyPromise = crypto.subtle
      .importKey('raw', ENVELOPE_KEY_BYTES, 'AES-GCM', false, ['encrypt', 'decrypt'])
      .catch((error) => {
        envelopeKeyPromise = null;
        throw error;
      });
  }
  return envelopeKeyPromise;
}

function hasDimensionEnvelope(bytes) {
  return (
    bytes.length >= ENVELOPE_OVERHEAD &&
    ENVELOPE_MAGIC_BYTES.every((byte, index) => bytes[index] === byte)
  );
}

export async function encryptDimensionArchive(zipBytes) {
  const plain = toBytes(zipBytes);
  const iv = crypto.getRandomValues(new Uint8Array(ENVELOPE_IV_BYTES));
  const cipherBytes = new Uint8Array(
    await crypto.subtle.encrypt(
      { name: 'AES-GCM', iv, additionalData: ENVELOPE_MAGIC_BYTES },
      await getEnvelopeKey(),
      plain,
    ),
  );
  const output = new Uint8Array(
    ENVELOPE_MAGIC_BYTES.length + iv.length + cipherBytes.length,
  );
  output.set(ENVELOPE_MAGIC_BYTES, 0);
  output.set(iv, ENVELOPE_MAGIC_BYTES.length);
  output.set(cipherBytes, ENVELOPE_MAGIC_BYTES.length + iv.length);
  return output;
}

async function decryptDimensionBytes(bytes) {
  if (!hasDimensionEnvelope(bytes)) throw invalidFile();
  const iv = bytes.subarray(
    ENVELOPE_MAGIC_BYTES.length,
    ENVELOPE_MAGIC_BYTES.length + ENVELOPE_IV_BYTES,
  );
  const cipherBytes = bytes.subarray(ENVELOPE_MAGIC_BYTES.length + ENVELOPE_IV_BYTES);
  try {
    return new Uint8Array(
      await crypto.subtle.decrypt(
        { name: 'AES-GCM', iv, additionalData: ENVELOPE_MAGIC_BYTES },
        await getEnvelopeKey(),
        cipherBytes,
      ),
    );
  } catch {
    throw invalidFile();
  }
}

function isPng(bytes) {
  return (
    bytes instanceof Uint8Array &&
    bytes.length >= PNG_SIGNATURE.length &&
    PNG_SIGNATURE.every((byte, index) => bytes[index] === byte)
  );
}

function toBytes(input) {
  if (input instanceof Uint8Array) return input;
  if (input instanceof ArrayBuffer) return new Uint8Array(input);
  if (ArrayBuffer.isView(input))
    return new Uint8Array(input.buffer, input.byteOffset, input.byteLength);
  throw invalidFile();
}

/** The default tolerance metadata carried into and out of the dimension file. */
export function readDefaultTolerance(value) {
  if (!value || typeof value !== 'object') return null;
  const kind = typeof value.kind === 'string' ? value.kind.trim() : '';
  if (!kind) return null;
  const source = typeof value.source === 'string' ? value.source.trim() : '';
  const rawText = typeof value.rawText === 'string' ? value.rawText.trim() : '';
  const appliedCount = Number.isFinite(Number(value.appliedCount))
    ? Math.max(0, Math.trunc(Number(value.appliedCount)))
    : 0;
  const ranges = Array.isArray(value.ranges)
    ? value.ranges
        .filter((range) => range && typeof range === 'object')
        .map((range) => ({
          minSize: Number(range.minSize) || 0,
          maxSize:
            Number.isFinite(Number(range.maxSize)) &&
            range.maxSize !== null &&
            range.maxSize !== ''
              ? Number(range.maxSize)
              : null,
          upperTolerance: Math.abs(Number(range.upperTolerance) || 0),
          lowerTolerance: Math.abs(Number(range.lowerTolerance) || 0),
        }))
    : [];
  return { kind, source, rawText, appliedCount, ranges };
}

/** Suggest a `.bk2d` file name from a drawing name, without changing the drawing itself. */
export function dimensionFileName(value) {
  const clean = String(value ?? '')
    .replace(/[\x00-\x1f\x7f/\\:*?"<>|]/g, ' ')
    .trim()
    .replace(/\.(?:pdf|bk2d)$/i, '')
    .trim();
  let name = '';
  let bytes = 0;
  for (const char of clean) {
    const size = encoder.encode(char).length;
    if (bytes + size > 180) break;
    name += char;
    bytes += size;
  }
  return `${name.trim() || 'drawing'}${BK2D_EXTENSION}`;
}

function readFrame(frame, fail) {
  if (
    !frame ||
    typeof frame !== 'object' ||
    !Number.isFinite(frame.width) ||
    frame.width <= 0 ||
    !Number.isFinite(frame.height) ||
    frame.height <= 0
  )
    throw fail();
  return { width: frame.width, height: frame.height };
}

function serializeText(value) {
  if (value == null) return '';
  if (typeof value === 'string') return value;
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  throw writeFailed();
}

function parseText(value, fallback = '') {
  if (value == null) return fallback;
  if (typeof value === 'string') return value;
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  throw invalidFile();
}

function serializeItem(item, index, pageNumbers) {
  if (!item || typeof item !== 'object') throw writeFailed();
  if (!pageNumbers.has(item.page)) throw writeFailed();
  if (!Number.isInteger(item.type) || item.type < 0 || item.type >= DIMENSION_TYPE_NAMES.length)
    throw writeFailed();
  const readBox = (value) => {
    const number = Number(value);
    if (!Number.isFinite(number)) throw writeFailed();
    return Math.min(1000, Math.max(0, Math.round(number)));
  };
  const left = readBox(item.left);
  const top = readBox(item.top);
  const right = readBox(item.right);
  const bottom = readBox(item.bottom);
  if (right <= left || bottom <= top) throw writeFailed();
  const quantity = isQuantityDimensionType(item.type);
  const isNumeric = quantity
    ? true
    : typeof item.isNumeric === 'boolean'
      ? item.isNumeric
      : isNumericDimensionType(item.type);
  const nominalText = serializeText(item.nominalText);
  const nominalValue = serializeText(item.nominalValue ?? '0');
  const upperTolerance = serializeText(item.upperTolerance ?? '0');
  const lowerTolerance = serializeText(item.lowerTolerance ?? '0');
  const record = {
    id: index + 1,
    page: item.page,
    left,
    top,
    right,
    bottom,
    type: item.type,
    isNumeric,
    nominalText: quantity ? dimensionTypeName(item.type) : nominalText,
    nominalValue,
    upperTolerance: quantity ? '0' : upperTolerance,
    lowerTolerance: quantity ? '0' : lowerTolerance,
    inspectTool: quantity
      ? QUANTITY_INSPECT_TOOL
      : Number.isInteger(item.inspectTool) && INSPECT_TOOL_NAMES[item.inspectTool]
        ? item.inspectTool
        : defaultInspectTool(item.type, isNumeric),
    importance: [0, 1, 2].includes(item.importance) ? item.importance : 0,
    isActive: item.isActive !== false,
    remarks: serializeText(item.remarks),
    changeLog: serializeText(item.changeLog),
    rawText: serializeText(item.rawText),
    included: !!item.included,
    seqNo: Number.isInteger(item.seqNo) ? item.seqNo : 0,
  };
  if (Number.isFinite(item.badgeU) && Number.isFinite(item.badgeV)) {
    record.badgeU = item.badgeU;
    record.badgeV = item.badgeV;
  }
  return record;
}

function parseItem(raw, index, pageNumbers) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw invalidFile();
  if (!Number.isInteger(raw.page) || !pageNumbers.has(raw.page)) throw invalidFile();
  if (!Number.isInteger(raw.type) || raw.type < 0 || raw.type >= DIMENSION_TYPE_NAMES.length)
    throw invalidFile();
  const readBox = (value) => {
    if (typeof value !== 'number' || !Number.isFinite(value)) throw invalidFile();
    return Math.min(1000, Math.max(0, Math.round(value)));
  };
  const left = readBox(raw.left);
  const top = readBox(raw.top);
  const right = readBox(raw.right);
  const bottom = readBox(raw.bottom);
  if (right <= left || bottom <= top) throw invalidFile();
  if (raw.isNumeric != null && typeof raw.isNumeric !== 'boolean') throw invalidFile();
  const quantity = isQuantityDimensionType(raw.type);
  const isNumeric = quantity
    ? true
    : typeof raw.isNumeric === 'boolean'
      ? raw.isNumeric
      : isNumericDimensionType(raw.type);
  if (raw.included != null && typeof raw.included !== 'boolean') throw invalidFile();
  if (raw.isActive != null && typeof raw.isActive !== 'boolean') throw invalidFile();
  const importance = [0, 1, 2].includes(raw.importance) ? raw.importance : 0;
  const nominalText = parseText(raw.nominalText);
  const nominalValue = parseText(raw.nominalValue, '0');
  const upperTolerance = parseText(raw.upperTolerance, '0');
  const lowerTolerance = parseText(raw.lowerTolerance, '0');
  const item = {
    id: index + 1,
    page: raw.page,
    left,
    top,
    right,
    bottom,
    type: raw.type,
    isNumeric,
    nominalText: quantity ? dimensionTypeName(raw.type) : nominalText,
    nominalValue,
    upperTolerance: quantity ? '0' : upperTolerance,
    lowerTolerance: quantity ? '0' : lowerTolerance,
    inspectTool: quantity
      ? QUANTITY_INSPECT_TOOL
      : Number.isInteger(raw.inspectTool) && INSPECT_TOOL_NAMES[raw.inspectTool]
        ? raw.inspectTool
        : defaultInspectTool(raw.type, isNumeric),
    importance,
    isActive: raw.isActive !== false,
    remarks: parseText(raw.remarks),
    changeLog: parseText(raw.changeLog),
    rawText: parseText(raw.rawText),
    included: raw.included !== false,
    seqNo: Number.isInteger(raw.seqNo) && raw.seqNo > 0 ? raw.seqNo : 0,
  };
  if (typeof raw.badgeU === 'number' && Number.isFinite(raw.badgeU) &&
      typeof raw.badgeV === 'number' && Number.isFinite(raw.badgeV)) {
    item.badgeU = Math.min(1000, Math.max(0, raw.badgeU));
    item.badgeV = Math.min(1000, Math.max(0, raw.badgeV));
  }
  return item;
}

/**
 * Pack the editable dimension records, page geometry and PNG previews into `.bk2d` bytes.
 * `pages` entries carry `pageNumber`, `frame` and PNG `bytes` (or `previewBytes`).
 */
export async function buildDimensionFileBytes({
  pages,
  items,
  truncated = false,
  elapsedMs = 0,
  defaultTolerance = null,
  autoNumber = true,
  startNumber = DEFAULT_START_NUMBER,
  increment = DEFAULT_INCREMENT,
  user = '',
  log = null,
  now = new Date(),
} = {}) {
  if (!Array.isArray(pages) || !pages.length || pages.length > MAX_PAGES) throw writeFailed();
  if (!Array.isArray(items)) throw writeFailed();
  if (!isValidStartNumber(startNumber)) throw writeFailed();
  if (!isValidIncrement(increment)) throw writeFailed();
  const pageNumbers = new Set();
  const manifestPages = [];
  const files = [];
  for (const page of pages) {
    if (!page || typeof page !== 'object') throw writeFailed();
    if (!Number.isInteger(page.pageNumber) || page.pageNumber <= 0) throw writeFailed();
    if (pageNumbers.has(page.pageNumber)) throw writeFailed();
    pageNumbers.add(page.pageNumber);
    const frame = readFrame(page.frame, writeFailed);
    const bytes = page.bytes ?? page.previewBytes;
    if (!isPng(bytes)) throw writeFailed();
    if (bytes.length > MAX_PAGE_IMAGE_BYTES) throw writeFailed();
    const image = `pages/${page.pageNumber}.png`;
    manifestPages.push({ pageNumber: page.pageNumber, frame, image });
    files.push({ name: image, data: bytes, store: true });
  }
  const tolerance = readDefaultTolerance(defaultTolerance);
  const manifest = {
    format: BK2D_FORMAT,
    version: BK2D_VERSION,
    pages: manifestPages,
    items: items.map((item, index) => serializeItem(item, index, pageNumbers)),
    truncated: !!truncated,
    elapsedMs: Math.max(0, Math.trunc(Number(elapsedMs) || 0)),
    defaultTolerance: tolerance,
    autoNumber: autoNumber !== false,
    startNumber,
    increment,
  };
  let logBytes;
  try {
    const logRecord =
      log == null
        ? createDimensionLog({
            pageCount: pages.length,
            itemCount: items.length,
            truncated,
            elapsedMs,
            defaultTolerance: tolerance,
            user,
            now,
          })
        : normalizeDimensionLog(log);
    logBytes = encoder.encode(JSON.stringify(logRecord));
  } catch {
    throw writeFailed();
  }
  if (logBytes.length > MAX_DIMENSION_LOG_BYTES)
    throw new Error('This dimension file is too large to save.');
  let zipBytes;
  try {
    zipBytes = await zipPackage(
      [
        { name: 'manifest.json', data: JSON.stringify(manifest), store: false },
        { name: BK2D_LOG_ENTRY, data: logBytes, store: false },
        ...files,
      ],
      { date: now },
    );
  } catch {
    throw writeFailed();
  }
  if (zipBytes.length > MAX_DIMENSION_FILE_BYTES - ENVELOPE_OVERHEAD)
    throw new Error('This dimension file is too large to save.');
  let output;
  try {
    output = await encryptDimensionArchive(zipBytes);
  } catch {
    throw writeFailed();
  }
  if (output.length > MAX_DIMENSION_FILE_BYTES)
    throw new Error('This dimension file is too large to save.');
  return output;
}

function readZipDirectory(bytes) {
  if (bytes.length < 22) throw invalidFile();
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const searchStart = Math.max(0, bytes.length - 22 - 0xffff);
  let eocd = -1;
  for (let index = bytes.length - 22; index >= searchStart; index--) {
    if (
      view.getUint32(index, true) === 0x06054b50 &&
      index + 22 + view.getUint16(index + 20, true) === bytes.length
    ) {
      eocd = index;
      break;
    }
  }
  if (eocd < 0) throw invalidFile();
  const disk = view.getUint16(eocd + 4, true);
  const directoryDisk = view.getUint16(eocd + 6, true);
  const diskEntries = view.getUint16(eocd + 8, true);
  const totalEntries = view.getUint16(eocd + 10, true);
  const directorySize = view.getUint32(eocd + 12, true);
  const directoryOffset = view.getUint32(eocd + 16, true);
  if (disk !== 0 || directoryDisk !== 0 || diskEntries !== totalEntries) throw invalidFile();
  if (!totalEntries || totalEntries > MAX_ZIP_ENTRIES) throw invalidFile();
  if (
    directoryOffset === 0xffffffff ||
    directorySize === 0xffffffff ||
    directoryOffset + directorySize > eocd
  )
    throw invalidFile();
  const directoryEnd = directoryOffset + directorySize;
  const entries = new Map();
  let totalUncompressed = 0;
  let position = directoryOffset;
  for (let count = 0; count < totalEntries; count++) {
    if (position + 46 > directoryEnd) throw invalidFile();
    if (view.getUint32(position, true) !== 0x02014b50) throw invalidFile();
    const flags = view.getUint16(position + 8, true);
    const method = view.getUint16(position + 10, true);
    const crc = view.getUint32(position + 16, true);
    const compressedSize = view.getUint32(position + 20, true);
    const uncompressedSize = view.getUint32(position + 24, true);
    const nameLength = view.getUint16(position + 28, true);
    const extraLength = view.getUint16(position + 30, true);
    const commentLength = view.getUint16(position + 32, true);
    const localOffset = view.getUint32(position + 42, true);
    const recordSize = 46 + nameLength + extraLength + commentLength;
    if (position + recordSize > directoryEnd) throw invalidFile();
    if ((flags & 0x0001) !== 0) throw invalidFile();
    if (method !== 0 && method !== 8) throw invalidFile();
    if (
      compressedSize === 0xffffffff ||
      uncompressedSize === 0xffffffff ||
      localOffset === 0xffffffff
    )
      throw invalidFile();
    let name;
    try {
      name = decoder.decode(bytes.subarray(position + 46, position + 46 + nameLength));
    } catch {
      throw invalidFile();
    }
    if (
      !name ||
      name.startsWith('/') ||
      name.includes('\\') ||
      name.split('/').includes('..') ||
      entries.has(name)
    )
      throw invalidFile();
    totalUncompressed += uncompressedSize;
    if (totalUncompressed > MAX_UNCOMPRESSED_BYTES) throw invalidFile();
    if (localOffset + 30 > bytes.length || localOffset + 30 > directoryOffset)
      throw invalidFile();
    if (view.getUint32(localOffset, true) !== 0x04034b50) throw invalidFile();
    const localFlags = view.getUint16(localOffset + 6, true);
    const localMethod = view.getUint16(localOffset + 8, true);
    if ((localFlags & 0x0001) !== 0 || localMethod !== method) throw invalidFile();
    const localNameLength = view.getUint16(localOffset + 26, true);
    const localExtraLength = view.getUint16(localOffset + 28, true);
    const localNameStart = localOffset + 30;
    const dataStart = localNameStart + localNameLength + localExtraLength;
    if (dataStart > bytes.length || dataStart + compressedSize > bytes.length) throw invalidFile();
    let localName;
    try {
      localName = decoder.decode(bytes.subarray(localNameStart, localNameStart + localNameLength));
    } catch {
      throw invalidFile();
    }
    if (localName !== name) throw invalidFile();
    entries.set(name, { method, crc, compressedSize, uncompressedSize, dataStart });
    position += recordSize;
  }
  if (position !== directoryEnd) throw invalidFile();
  return entries;
}

async function inflateRaw(bytes, expectedLength) {
  if (typeof DecompressionStream !== 'function') throw invalidFile();
  let stream;
  try {
    stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
  } catch {
    throw invalidFile();
  }
  const reader = stream.getReader();
  const parts = [];
  let total = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      if (!value?.length) continue;
      total += value.length;
      if (total > expectedLength) throw invalidFile();
      parts.push(value);
    }
  } catch {
    await reader.cancel().catch(() => {});
    throw invalidFile();
  }
  if (total !== expectedLength) throw invalidFile();
  const output = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    output.set(part, offset);
    offset += part.length;
  }
  return output;
}

async function extractEntry(bytes, entry) {
  if (entry.uncompressedSize > MAX_UNCOMPRESSED_BYTES) throw invalidFile();
  const compressed = bytes.subarray(entry.dataStart, entry.dataStart + entry.compressedSize);
  let raw;
  if (entry.method === 0) {
    if (entry.compressedSize !== entry.uncompressedSize) throw invalidFile();
    raw = compressed;
  } else {
    raw = await inflateRaw(compressed, entry.uncompressedSize);
  }
  if (crc32(raw) !== entry.crc) throw invalidFile();
  return raw;
}

function parseManifest(raw) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw invalidFile();
  if (raw.format !== BK2D_FORMAT) throw invalidFile();
  if (!Number.isInteger(raw.version) || raw.version < 1) throw invalidFile();
  if (raw.version > BK2D_VERSION)
    throw new Error('The dimension file was created by a newer version of BkCad.');
  if (!Array.isArray(raw.pages) || !raw.pages.length || raw.pages.length > MAX_PAGES)
    throw invalidFile();
  const pageNumbers = new Set();
  const imageNames = new Set();
  const pages = raw.pages.map((page, index) => {
    if (!page || typeof page !== 'object') throw invalidFile();
    const pageNumber =
      Number.isInteger(page.pageNumber) && page.pageNumber > 0 ? page.pageNumber : index + 1;
    if (pageNumbers.has(pageNumber)) throw invalidFile();
    pageNumbers.add(pageNumber);
    const frame = readFrame(page.frame, invalidFile);
    const image =
      typeof page.image === 'string' && page.image
        ? page.image
        : `pages/${pageNumber}.png`;
    if (!/^pages\/[A-Za-z0-9._-]+\.png$/i.test(image) || image.includes('..'))
      throw invalidFile();
    if (imageNames.has(image)) throw invalidFile();
    imageNames.add(image);
    return { pageNumber, frame, image };
  });
  if (!Array.isArray(raw.items)) throw invalidFile();
  if (raw.autoNumber != null && typeof raw.autoNumber !== 'boolean') throw invalidFile();
  const autoNumber = raw.autoNumber !== false;
  const startNumber = raw.startNumber == null ? DEFAULT_START_NUMBER : raw.startNumber;
  if (!isValidStartNumber(startNumber)) throw invalidFile();
  const increment = raw.increment == null ? DEFAULT_INCREMENT : raw.increment;
  if (!isValidIncrement(increment)) throw invalidFile();
  const items = raw.items.map((item, index) => parseItem(item, index, pageNumbers));
  if (autoNumber) renumberDimensions(items, startNumber, increment);
  else normalizeManualDimensionNumbers(items, startNumber, increment);
  return {
    pages,
    items,
    truncated: raw.truncated === true,
    elapsedMs: Math.max(0, Math.trunc(Number(raw.elapsedMs) || 0)),
    defaultTolerance: readDefaultTolerance(raw.defaultTolerance),
    autoNumber,
    startNumber,
    increment,
  };
}

/** Read and validate `.bk2d` bytes. Resolves previews plus the editable page/item records. */
export async function parseDimensionFile(input) {
  let bytes = toBytes(input);
  if (bytes.length > MAX_DIMENSION_FILE_BYTES)
    throw new Error('This dimension file is too large to open.');
  if (!hasDimensionEnvelope(bytes)) throw invalidFile();
  bytes = await decryptDimensionBytes(bytes);
  if (bytes.length > MAX_DIMENSION_FILE_BYTES)
    throw new Error('This dimension file is too large to open.');
  const entries = readZipDirectory(bytes);
  const manifestEntry = entries.get('manifest.json');
  if (!manifestEntry || manifestEntry.uncompressedSize > MAX_MANIFEST_BYTES) throw invalidFile();
  const manifestBytes = await extractEntry(bytes, manifestEntry);
  let rawManifest;
  try {
    rawManifest = JSON.parse(decoder.decode(manifestBytes));
  } catch {
    throw invalidFile();
  }
  const manifest = parseManifest(rawManifest);
  const logEntry = entries.get(BK2D_LOG_ENTRY);
  if (!logEntry || logEntry.uncompressedSize > MAX_DIMENSION_LOG_BYTES) throw invalidFile();
  const logBytes = await extractEntry(bytes, logEntry);
  let rawLog;
  try {
    rawLog = JSON.parse(decoder.decode(logBytes));
  } catch {
    throw invalidFile();
  }
  const log = parseDimensionLog(rawLog);
  const previews = [];
  for (const page of manifest.pages) {
    const entry = entries.get(page.image);
    if (!entry || entry.uncompressedSize > MAX_PAGE_IMAGE_BYTES) throw invalidFile();
    const previewBytes = await extractEntry(bytes, entry);
    if (!isPng(previewBytes)) throw invalidFile();
    previews.push(previewBytes);
  }
  return {
    pages: manifest.pages.map((page, index) => ({
      pageNumber: page.pageNumber,
      frame: page.frame,
      previewBytes: previews[index],
    })),
    items: manifest.items,
    truncated: manifest.truncated,
    elapsedMs: manifest.elapsedMs,
    defaultTolerance: manifest.defaultTolerance,
    autoNumber: manifest.autoNumber,
    startNumber: manifest.startNumber,
    increment: manifest.increment,
    log,
  };
}
