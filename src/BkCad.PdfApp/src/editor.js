import * as pdfjs from 'pdfjs-dist';
import workerUrl from 'virtual:pdf-worker-url';
import { PDFDocument, PDFName, PDFString } from 'pdf-lib';
import { loadPdfDocument, savePdf } from './core/version.js';
import { findMatches, indexPageText, searchQuery } from './core/search.js';
import { inspectText, matrix, textColor } from './core/text-edit.js';
import { groupTextRuns, replaceTextGroup } from './core/text-group.js';
import { draftText, needsDraftText, textLineInput } from './text-line-input.js';
import { groupTextParagraphs } from './core/text-paragraph.js';
import { readingOrder, reorderSegments, reorderText } from './core/bidi.js';
import { textPositionControls } from './text-position.js';
import { placeTextCaret, wrappedTextareaValue } from './text-caret.js';
import { textWidthControls } from './text-width.js';
import { createFormLayer } from './form-layer.js';
import { choiceInputOptions, structureAnnotations } from './core/form-draft.js';
import { createImageLayer } from './image-layer.js';
import { createPropertiesPanel } from './properties-panel.js';
import { toolIcon } from './shell/icons.js';
import { createRibbon } from './shell/ribbon.js';
import { createPageStack } from './page-stack.js';
import { inspectImages, editImage, imagePreview, replaceImage } from './core/image-edit.js';
import { inspectPaths, editPath, pathPreview } from './core/path-edit.js';
import { selectedTextQuads, alignTextLayer, pageTextRange } from './text-selection.js';
import { addHighlight, listHighlights, editHighlight, MARKUP_KINDS } from './core/highlight.js';
import { openMenu as showMenu, closeMenu } from './lib/menu.js';
import { createColorPicker, DEFAULT_COLOR } from './lib/color-picker.js';
import { parsePageRange, formatPageRange, extractPages } from './core/pages.js';
import { normalizeShortcuts, matchShortcut } from './lib/shortcuts.js';
import { printPages, pageImage } from './print.js';
import { signatureDialog } from './signature-dialog.js';
import { drawSignature } from './core/signature.js';
import { enableThumbnailReorder } from './page-organizer.js';
import { addNote, listNotes, editNote, NOTE_SIZE } from './core/notes.js';
import { pageSpeechText, speechChunks } from './core/speech.js';
import { createOutlinePanel, destinationPage, destinationTarget } from './outline.js';
import { createCommentsPanel } from './comments.js';
import { createAttachmentsPanel, createLayersPanel } from './side-panels.js';
import {
  MAX_ATTACHMENT_SIZE,
  addAttachment,
  attachmentBytes,
  commentFile,
  removeAttachment,
} from './core/attachments.js';
import {
  listFonts,
  readInitialView,
  pdfaClaimOf,
  readPdfaClaim,
  writeInitialView,
} from './core/initial-view.js';
import {
  findFontInfo,
  fontInfoByKey,
  isStandardFont,
  resolveFontSubstitution,
} from './core/font-substitution.js';
import { createAccessibilityReport } from './accessibility-report.js';
import {
  DIMENSION_TYPE_NAMES,
  MAX_DIMENSION_IMAGE_BYTES,
  annotateDimensions,
  applyDimensionType,
  buildContentMap,
  dimensionIssues,
  dimensionTypeName,
  layoutBadges,
  normalizeRecognizedDimensions,
  orderedDimensions,
  renumberDimensions,
  serializePartQcDimensions,
} from './core/dimension-recognition.js';
import { createFormDesigner, fieldTypeLabel } from './form-designer.js';
import {
  createAnnotationLayer,
  ANNOTATION_KINDS,
  reshapable,
  resizeBox,
} from './annotation-layer.js';
import { measureLabel, MEASURE_UNITS } from './core/measure.js';
import {
  addTextBox,
  addCallout,
  addShapeAnnotation,
  addInkAnnotation,
  listAnnotations,
  editAnnotation,
  deleteAnnotation,
  addReply,
  setReviewState,
  groupAnnotation,
  exportXfdf,
  importXfdf,
  MAX_XFDF_SIZE,
  exportCommentSummary,
  annotationAccepts,
  directAnnotationIds,
  REVIEW_STATES,
} from './core/annotations.js';
import { COMMENT_KINDS } from './core/comments.js';
import { ensureStyledFontFaces, cjkDraftFace, fallbackDraftFace } from './text-fonts.js';
import {
  documentAccess,
  requireDocumentAccess,
  passwordsSupported,
  protectPdf,
  serializeProtection,
} from './core/security.js';
import { compressPdf, COMPRESSION_LEVELS } from './core/compress.js';
import { createImageCodec, normalizeImageFiles } from './image-codec.js';
import { addImagePages, defaultPaper } from './core/image-pages.js';
import { cropMargins, cropPages, resetCrop } from './core/crop.js';
import { drawStamp } from './core/stamp.js';
import { addLink, normalizeUrl, removeLink, safeLinkUrl, updateLink } from './core/links.js';
import { annotationLayerVisible } from './core/optional-content.js';
import { flattenCounts, flattenDocument } from './core/flatten.js';
import {
  MAX_SPLIT_BYTES,
  MAX_SPLIT_FILES,
  parseSplitPoints,
  splitPdf,
  splitRanges,
  zipParts,
} from './core/split.js';
import { addBookmark, removeBookmark, renameBookmark } from './core/outline-edit.js';
import { stampDialog } from './stamp-dialog.js';
import {
  addWatermark,
  addPageNumbers,
  addHeaderFooter,
  HEADER_SLOTS,
  WATERMARK_SIZES,
  NUMBER_FORMATS,
  NUMBER_POSITIONS,
} from './core/page-marks.js';
import { protectDialog } from './protect-dialog.js';
import { promptUnlock, promptOwner } from './unlock-dialog.js';
import {
  el,
  icon,
  appIcon,
  button,
  iconButton,
  modal as showModal,
  dialogVersion,
  beginDialogRequest,
  confirmAction as askConfirmation,
  promptText as askText,
  toast,
  download,
  copyText,
  formatBytes,
  contrastInk,
} from './lib/ui.js';
import {
  hostTitle,
  hostViewMode,
  hostAvailable,
  hostSaveFile,
  hostRenameFile,
  hostRecognizeAccess,
  hostRecognizeDimensions,
} from './lib/host.js';
import { t } from './lib/i18n.js';
import { waitFor } from './lib/abort.js';
import {
  safeName,
  validatePdf,
  rotatePage,
  rotatePages,
  rotateAllPages,
  deletePage,
  deletePages as deleteDocumentPages,
  movePage,
  reorderPages,
  insertBlankPage,
  insertPdfPages,
  duplicatePage,
  duplicatePages,
  addText,
  textVariant,
  hasCjkText,
  addImage,
  drawMark,
  arrowHead,
  normalizeRect,
  listFields,
  formButtonSelections,
  formFieldTooltips,
  radioButtonChoices,
  sharedChoiceSelections,
  fillFields,
  previewCalculations,
  resetFields,
  flattenFonts,
  MAX_FILE_SIZE,
  MAX_IMAGE_SIZE,
  MAX_PAGES,
  UNTITLED_NAME,
} from './core/document.js';
pdfjs.GlobalWorkerOptions.workerSrc = workerUrl;
// Tools used now and then load on first use, keeping the editor itself quick to start.
const loadRedaction = () => import('./core/redact.js');
const loadSanitize = () => import('./core/sanitize.js');
const loadForms = () => import('./core/form-create.js');
// One worker serves every document and preview. Left to itself, getDocument starts a new
// worker per call and destroying the document terminates it, so each edit (which reloads the
// document) and each draft preview paid for a worker start before any parsing began.
let sharedWorker = null;
const pdfWorker = () => {
  if (!sharedWorker || sharedWorker.destroyed) {
    const worker = (sharedWorker = new pdfjs.PDFWorker({ name: 'pdf-editor' }));
    // A worker that failed to start is not kept, so the next open can try again.
    worker.promise.catch(() => {
      if (sharedWorker === worker) sharedWorker = null;
    });
  }
  return sharedWorker;
};
// PDF.js fetches these files from inside its worker, where a relative URL resolves
// against the worker script (assets/) rather than the page, so resolve them against the
// page here; otherwise CMaps (needed by non-embedded CJK fonts), standard fonts, wasm
// decoders and ICC profiles all fail to load in the built app.
const pdfAsset = (path) => new URL(`${import.meta.env.BASE_URL}${path}`, document.baseURI).href;
const loadPdf = (bytes) =>
  pdfjs.getDocument({
    data: bytes,
    worker: pdfWorker(),
    isEvalSupported: false,
    enableXfa: false,
    cMapUrl: pdfAsset('pdfjs/cmaps/'),
    cMapPacked: true,
    standardFontDataUrl: pdfAsset('pdfjs/standard_fonts/'),
    wasmUrl: pdfAsset('pdfjs/wasm/'),
    iccUrl: pdfAsset('pdfjs/iccs/'),
  });

/** Whether a document path is a remote address rather than a local file (no local folder to save beside). */
const isRemotePath = (value) =>
  typeof value === 'string' &&
  /^[a-z][a-z0-9+.-]*:/i.test(value) &&
  !/^[a-z]:[\\/]/i.test(value) &&
  !/^file:/i.test(value);

/** Publish a completed bitmap in one task, so clearing/resizing never reaches the screen. */
function paintCanvas(canvas, rendered, viewport) {
  if (canvas.width !== rendered.width) canvas.width = rendered.width;
  if (canvas.height !== rendered.height) canvas.height = rendered.height;
  canvas.style.width = `${viewport.width}px`;
  canvas.style.height = `${viewport.height}px`;
  canvas.getContext('2d').drawImage(rendered, 0, 0);
}

const SVG_NS = 'http://www.w3.org/2000/svg';
function svgEl(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [key, value] of Object.entries(attrs))
    if (value != null) node.setAttribute(key, String(value));
  return node;
}

export function createEditor({
  root,
  session,
  name,
  path,
  // The new, empty PDF the app opens with (or New blank PDF), rather than a file.
  blank = false,
  // A PDF opened from disk starts as a viewing page; Edit shows the tools again.
  viewOnly = false,
  settings,
  shortcuts: initialShortcuts = null,
  onOpen,
  onNew,
  onOpenBytes = null,
  protection: initialProtection = null,
  protectionDirty: initialProtectionDirty = false,
  restoreView = null,
}) {
  let shortcuts = normalizeShortcuts(initialShortcuts);
  // Dialogs belong to this document, including ones opened after an asynchronous file read.
  // Replacing the editor cancels their choices and leaves the new document interactive.
  const dialogController = new AbortController();
  const dialogOptions = { signal: dialogController.signal };
  const modal = (title, content, actions) => showModal(title, content, actions, dialogOptions);
  const confirmAction = (title, message, label) =>
    askConfirmation(title, message, label, dialogOptions);
  const promptText = (title, label, value) => askText(title, label, value, dialogOptions);
  let pdf,
    loadingTask,
    currentPage,
    pageIndex = 0,
    pageCount = 0,
    pendingNavigation = null,
    navigationGeneration = 0,
    viewport,
    pageReady = false,
    renderedWorkspaceWidth = 0,
    renderedWorkspaceHeight = 0,
    // The page sizes arrived after the fitted zoom was chosen from the first page's alone.
    fitSizesStale = false,
    tool = 'select',
    destroyed = false,
    busy = true,
    // Busy with a job that only reads the PDF (printing, pictures, an Office file): leaving
    // then loses no changes, and the job stops with the editor.
    readingOnly = false,
    initializing = true,
    saving = false,
    generation = 0,
    renderTask,
    textLayer,
    pageTextIndex,
    scaleMode = 'fit',
    pendingZoom = null,
    zoom = 1;
  let restoringView = !!restoreView;
  let pagePixelRatio = 1;
  let shownTitle = null; // the document's own title, when it asks to be shown by it
  let reportedViewing = null; // last viewing state told to the host's title bar
  let pdfaClaim = null; // the PDF/A level the file claims, read when it opens or is converted
  // The pages' own labels (front matter in roman numerals, an appendix as A-1, A-2), when the
  // PDF gives any that differ from the page numbers; read with each document, as edits move them.
  let pageLabels = null;
  /** Page `i`'s label, or null when it has none or it is just its number. */
  const pageLabel = (i) => {
    const label = pageLabels?.[i];
    return label && label !== String(i + 1) ? label : null;
  };
  let thumbnailObserver,
    searchGeneration = 0,
    pendingSearch = null,
    matchedQuery = '',
    searchResults = [], // pages with matches, in order: { page, count }
    activeMatch = -1; // index of the current match across the document
  let downloading = false,
    saveController = null,
    saveGeneration = 0;
  // Keep the decrypted working copy private; the authenticated role gates editor actions
  // and the original encryption follows every exported PDF until its owner changes it.
  let protection = initialProtection,
    protectionDirty = initialProtectionDirty,
    activity = null;
  const access = () => documentAccess(protection);
  const requireAccess = (...actions) => requireDocumentAccess(protection, ...actions);
  const toolPermission = (id) =>
    id === 'select' || id === 'hand'
      ? null
      : ['highlight', 'note', 'link', 'textbox', 'callout', 'cshape', 'pencil', 'measure'].includes(
            id,
          )
        ? 'annotate'
        : 'edit';
  let color = DEFAULT_COLOR,
    stroke = 2,
    textSize = 16,
    textBold = false,
    textItalic = false,
    textUnderline = false,
    textStrikethrough = false;
  // Night reading: the page and its drafts are shown with inverted colors, remembered on
  // this device like the theme.
  const DARK_PAGES_KEY = 'pdf-editor:page-colors';
  let darkPages = (() => {
    try {
      return localStorage.getItem(DARK_PAGES_KEY) === 'dark';
    } catch {
      return false;
    }
  })();
  function setDarkPages(on) {
    darkPages = on;
    editorRoot.classList.toggle('dark-pages', on);
    ribbon.refresh();
    try {
      if (on) localStorage.setItem(DARK_PAGES_KEY, 'dark');
      else localStorage.removeItem(DARK_PAGES_KEY);
    } catch {
      /* The preference is optional. */
    }
  }
  // Text and drawings share a color; highlights and notes keep their own.
  const toolColors = {
    mark: DEFAULT_COLOR,
    highlight: '#f2c438',
    note: '#f2c438',
    comment: '#e5322d',
  };
  // Comments drawn as annotations: text boxes, callouts, shapes, and the pencil.
  const COMMENT_TOOLS = ['textbox', 'callout', 'cshape', 'pencil', 'measure'];
  // Freehand strokes, crops, and measurements have nothing to place at the page center.
  const UNPLACEABLE = ['ink', 'crop', 'pencil', 'measure'];
  let commentSize = 12;
  const colorGroup = () =>
    tool === 'highlight'
      ? 'highlight'
      : tool === 'note'
        ? 'note'
        : COMMENT_TOOLS.includes(tool)
          ? 'comment'
          : 'mark';
  let gesture = null;
  let committingDrawing = false;
  let editDocument,
    textEdit = null,
    // The text a finger is tapping, and the target a finger drags (see syncTextTouch).
    touchedText = null,
    textTap = null,
    movableTextTarget = null,
    finishingText = null,
    textCheckpoint = null,
    textPointer = null,
    textSelectionVersion = 0,
    textRuns = [];
  const textRunCache = new Map();
  const imageRunCache = new Map();
  /** Folded page text for find, extracted once per page and document revision. */
  const searchTextCache = new Map();
  let notes = [],
    noteEdit = null;
  let selectedHighlight = null,
    highlights = [],
    highlightSelection = null;
  // The current page's comments with their replies and review status, read when first asked.
  let commentThreads = null;
  function threadOf(id) {
    if (!editDocument) return null;
    try {
      commentThreads ??= new Map(listAnnotations(editDocument, pageIndex).map((a) => [a.id, a]));
    } catch {
      commentThreads = new Map();
    }
    return commentThreads.get(id) ?? null;
  }
  const safe =
    (fn) =>
    async (...args) => {
      try {
        return await fn(...args);
      } catch (e) {
        if (destroyed) return;
        toast(e.message || 'This action could not be completed.', { error: true });
      }
    };
  function permissionMenu(items) {
    return items.map((item) => {
      if (!item) return item;
      const permissions = item.permission ? [item.permission].flat() : [];
      return {
        ...item,
        disabled: item.disabled || permissions.some((key) => !access()[key]),
        ...(item.items && { items: permissionMenu(item.items) }),
        ...(permissions.length &&
          item.onSelect && {
            onSelect: safe(async (...args) => {
              requireAccess(...permissions);
              await item.onSelect(...args);
            }),
          }),
      };
    });
  }
  const openMenu = (options) => showMenu({ ...options, items: permissionMenu(options.items) });
  const nameButton = button(
    name.replace(/\.pdf$/i, ''),
    null,
    safe(async () => {
      if (saving || busy) return;
      const next = await promptText('Name this PDF', 'File name', name.replace(/\.pdf$/i, ''));
      const nextName = next && safeName(next);
      if (!nextName || nextName === name || destroyed) return;
      if (saving || busy) return;
      if (path && hostAvailable() && !isRemotePath(path)) {
        // A saved PDF is renamed where it is on disk, as the file manager would: saving it
        // under a new name used to leave the old file behind beside a second copy.
        saveGeneration++;
        saving = true;
        activity = 'Renaming…';
        updateStatus();
        try {
          const renamed = await hostRenameFile(path, nextName);
          if (destroyed) return;
          path = renamed?.path || path;
          name = renamed?.name || nextName;
          toast(`Renamed to ${name}.`);
        } catch (error) {
          if (destroyed) return;
          const reason = error?.message || '';
          throw new Error(
            /exist/i.test(reason)
              ? `该文件夹中已存在名为 ${nextName} 的文件，请换一个名称。`
              : `无法重命名该文件${reason ? `：${t(reason.replace(/\.$/, ''))}` : ''}。`,
          );
        } finally {
          activity = null;
          saving = false;
          if (!destroyed) updateStatus();
        }
        return;
      }
      saveGeneration++;
      name = nextName;
      path = null;
      session.savedRevision = -1;
      updateStatus();
    }),
    'document-name',
    { title: name },
  );
  const saveStatus = el('span', { class: 'save-status' });
  const protectionBadge = button(
    'Protected',
    'Lock',
    safe(() => (access().owner ? securityDialog() : unlockOwner())),
    'protection-badge',
    { title: 'Protected. Change or remove the password and restrictions.', hidden: true },
  );
  function holdNudges() {
    textEdit?.positionControl?.keys?.hold();
    textEdit?.widthControl?.keys?.hold();
    annotationLayer.hold();
  }
  /** Whether the selected text has arrow-key moves not yet saved. */
  const textKeysWaiting = () =>
    !!(
      textEdit &&
      !textEdit.editing &&
      (textEdit.positionControl?.keys?.waiting || textEdit.widthControl?.keys?.waiting)
    );
  let pageInputDirty = false;
  const pageInput = el('input', {
    type: 'number',
    min: 1,
    value: 1,
    class: 'page-input',
    // Only page numbers (not labels like "iv") go here: phones offer the number pad.
    inputmode: 'numeric',
    enterkeyhint: 'go',
    'aria-label': 'Page number',
    oninput: () => {
      pageInputDirty = true;
    },
    onchange: () => {
      if (pageInputDirty) commitPageInput();
    },
    onkeydown: (e) => {
      if (e.key === 'Enter' && !e.isComposing) {
        // Enter is a choice even when the value matches the displayed page: it may
        // supersede a pending navigation. Native change only covers different values.
        e.preventDefault();
        commitPageInput();
      }
    },
    onblur: () => {
      if (pageInputDirty) commitPageInput();
      pageInput.value = String(pageIndex + 1);
    },
  });
  function commitPageInput() {
    pageInputDirty = false;
    // An emptied or unparsable field keeps the current page instead of jumping to page 1.
    const value = Number(pageInput.value);
    if (!pageInput.value.trim() || !Number.isFinite(value)) {
      pageInput.value = String(pageIndex + 1);
      return;
    }
    navigate(value - 1);
  }
  const pageTotal = el('span', { class: 'muted' });
  /** Whether a step button (page, zoom, Undo, Redo) is off, also when kept focusable. */
  const stepOff = (button) => button.disabled || button.getAttribute('aria-disabled') === 'true';
  /**
   * Turn a page, zoom, Undo or Redo button off. One holding the focus (pressed to the end of its
   * range, or while the PDF is busy) stays focusable and is marked unavailable instead, as in an
   * accessible toolbar, so the focus is not dropped onto the page; it turns off fully once the
   * focus moves on.
   */
  function setStepOff(button, off) {
    const held = off && document.activeElement === button;
    button.disabled = off && !held;
    if (held) button.setAttribute('aria-disabled', 'true');
    else button.removeAttribute('aria-disabled');
  }
  function stepButton(label, glyph, onClick, attrs) {
    const button = iconButton(label, glyph, (e) => (stepOff(button) ? false : onClick(e)), attrs);
    // A blur from switching windows keeps the button focused, so it stays focusable then.
    button.addEventListener('blur', () => {
      if (document.activeElement !== button && button.getAttribute('aria-disabled') === 'true')
        setStepOff(button, true);
    });
    return button;
  }
  const prevButton = stepButton('Previous page', 'ChevronLeft', () => navigateBy(-1));
  const nextButton = stepButton('Next page', 'ChevronRight', () => navigateBy(1));
  /** The steps the zoom buttons and wheel move through. */
  const ZOOM_LEVELS = [0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4];
  const zoomSelect = el(
    'select',
    {
      class: 'zoom-select',
      'aria-label': 'Zoom',
      onchange: safe((e) => setZoom(e.target.value)),
    },
    ...[
      ['fit', 'Fit width'],
      ['page', 'Fit page'],
      ['0.5', '50%'],
      ['0.75', '75%'],
      ['1', '100%'],
      ['1.25', '125%'],
      ['1.5', '150%'],
      ['2', '200%'],
      ['3', '300%'],
      ['4', '400%'],
    ].map(([value, label]) => el('option', { value }, label)),
  );
  /** Names a zoom reached with the buttons or the wheel that has no fixed menu entry. */
  const customZoomOption = el('option', { value: '', 'data-custom': 'true' });
  // The status bar keeps its compact line icons; the glass drawings are for commands.
  const zoomOutButton = stepButton(
    'Zoom out',
    icon('ZoomOut', 18, { plain: true }),
    safe(() => setZoom(zoomStep(-1))),
  );
  const zoomInButton = stepButton(
    'Zoom in',
    icon('ZoomIn', 18, { plain: true }),
    safe(() => setZoom(zoomStep(1))),
  );
  /** The zoom for the current scale mode, from the page's natural size and the workspace. */
  function computeZoom(natural, mode = scaleMode) {
    if (mode === 'fit' && (stack.continuous || stack.twoUp)) natural = stack.widest(natural);
    else if (mode === 'page' && stack.continuous) natural = stack.largest(natural);
    else if (mode === 'page' && stack.twoUp)
      natural = { width: natural.width * 2, height: natural.height };
    const width = workspace.clientWidth,
      height = workspace.clientHeight;
    // Room on both sides for the floating quick tools, so they never cover a fitted page; on
    // phones the tools sit in a row above the page instead.
    const gutter = window.matchMedia('(max-width: 760px)').matches || width < 400 ? 28 : 120;
    // Side by side, the 12px gap between the pages is not zoomed, and each page is sized in
    // whole pixels: an even width keeps two rounded halves from overflowing it.
    const room = stack.twoUp ? 2 * Math.floor((width - gutter - 12) / 2) : width - gutter;
    // A fitted page fits however large it is (a poster, a roll plot): a 15% floor left pages
    // over about 4,000 points wide spilling out of a view that still said Fit width.
    const least = 0.02;
    if (mode === 'fit') return Math.min(1.5, Math.max(least, room / natural.width));
    if (mode === 'page') {
      // The sheet shares the workspace height with its padding and the caption beneath it.
      const vertical = width < 600 ? 70 : 92;
      return Math.max(
        least,
        Math.min(3, room / natural.width, (height - vertical) / natural.height),
      );
    }
    return Number(mode);
  }
  /** Step from the requested zoom, including commands received while an edit settles. */
  function zoomStep(direction) {
    const requested = pendingZoom
      ? computeZoom(viewport.clone({ scale: 1 }), pendingZoom.mode)
      : zoom;
    const levels =
      direction > 0
        ? ZOOM_LEVELS.filter((level) => level > requested * 1.01)
        : ZOOM_LEVELS.filter((level) => level < requested / 1.01).reverse();
    // Past the last step the zoom stays: zooming out of a page fitted below 25% used to jump
    // up to 25%, the opposite way.
    if (levels[0] !== undefined) return String(levels[0]);
    const end = direction > 0 ? ZOOM_LEVELS.at(-1) : ZOOM_LEVELS[0];
    return (direction > 0 ? requested < end : requested > end)
      ? String(end)
      : (pendingZoom?.mode ?? scaleMode);
  }
  /** Show the current scale mode in the menu, adding an entry for an unlisted zoom. */
  function syncZoomSelect() {
    const listed = [...zoomSelect.options].some(
      (option) => !option.dataset.custom && option.value === scaleMode,
    );
    if (listed) customZoomOption.remove();
    else {
      customZoomOption.value = scaleMode;
      customZoomOption.textContent = `${Math.round(Number(scaleMode) * 100)}%`;
      const larger = [...zoomSelect.options].find(
        (option) => !option.dataset.custom && Number(option.value) > Number(scaleMode),
      );
      zoomSelect.insertBefore(customZoomOption, larger || null);
    }
    zoomSelect.value = scaleMode;
  }
  /**
   * Change the zoom while keeping the page point under `anchor` (client coordinates; the
   * middle of the view by default) where it is, so zooming in on a spot keeps it in sight.
   */
  async function setZoom(mode, anchor = null) {
    if (!viewport || destroyed || mode === (pendingZoom?.mode ?? scaleMode)) return;
    // Claim the target before yielding. New commands supersede this request, even when
    // they return to the rendered scale while a draft or document reload is still pending.
    const previous = pendingZoom;
    const request = (pendingZoom = { mode });
    try {
      // A display-only zoom can redraw the current PDF while an isolated edit is saving.
      // Wait only when the renderer is absent, history is queued, or a draft needs saving.
      if (
        !pdf ||
        pendingHistory ||
        textEdit ||
        noteEdit ||
        pageForms.draft.dirty ||
        pageImages.dirty
      )
        await idle();
      if (destroyed || pendingZoom !== request) return;
      // A selected markup or open note stays selected, as a shape does, also when this zoom
      // follows one still drawing the page (which has taken the selection down).
      const held = (request.held = heldSelection() || previous?.held);
      const release = held ? properties.preserveLayout() : () => {};
      let point, fraction;
      try {
        await finishDrafts();
        if (destroyed || pendingZoom !== request) return;
        const view = workspace.getBoundingClientRect();
        point = anchor || { x: view.left + view.width / 2, y: view.top + view.height / 2 };
        const before = paper.getBoundingClientRect();
        fraction = [
          (point.x - before.left) / (before.width || 1),
          (point.y - before.top) / (before.height || 1),
        ];
        scaleMode = mode;
        // The anchor is kept as the page is laid out at the new zoom, in the same frame, rather
        // than once its words and fields are drawn too: a pinch's stretched picture stays until
        // then instead of springing back to the old size first.
        zoomPlacement = () => {
          clearPinchScale();
          const after = paper.getBoundingClientRect();
          workspace.scrollLeft += after.left + fraction[0] * after.width - point.x;
          workspace.scrollTop += after.top + fraction[1] * after.height - point.y;
          stack.quiet();
        };
        await renderPage();
        if (destroyed || pendingZoom !== request || paper.hidden) return;
        await restoreSelection(held);
      } finally {
        release();
      }
      if (destroyed || pendingZoom !== request || paper.hidden) return;
      const after = paper.getBoundingClientRect();
      workspace.scrollLeft += after.left + fraction[0] * after.width - point.x;
      workspace.scrollTop += after.top + fraction[1] * after.height - point.y;
      stack.quiet();
    } catch (error) {
      // A draft that cannot be committed keeps the current zoom, so the control must too.
      if (pendingZoom === request) syncZoomSelect();
      throw error;
    } finally {
      if (pendingZoom === request) pendingZoom = null;
    }
  }
  const thumbnails = el('div', {
    class: 'thumbnails',
    id: 'sidebar-panel-pages',
    role: 'tabpanel',
    'aria-labelledby': 'sidebar-tab-pages',
  });
  // The outline (bookmarks) shares the panel with the pages when the PDF has one.
  const outline = createOutlinePanel({
    onNavigate: (index, target) => {
      if (window.matchMedia('(max-width: 760px)').matches) hideSidebar();
      showDestination(target || { page: index, left: null, top: null });
    },
    onMenu: (entry, e) =>
      openMenu({
        anchor: entry.button,
        x: e.clientX,
        y: e.clientY,
        label: 'Bookmark',
        items: [
          {
            permission: 'assemble',
            label: 'Rename bookmark…',
            icon: 'Pencil',
            disabled: busy,
            onSelect: pageDialog(async () => {
              const title = await promptText('Rename bookmark', 'Bookmark name', entry.title);
              if (title == null || destroyed) return;
              await mutate(
                (doc) => renameBookmark(doc, entry.path, title),
                'Bookmark renamed.',
                'assemble',
              );
            }),
          },
          {
            permission: 'assemble',
            label: 'Remove bookmark',
            icon: 'Trash2',
            disabled: busy,
            onSelect: pageAction(() =>
              mutate((doc) => removeBookmark(doc, entry.path), 'Bookmark removed.', 'assemble'),
            ),
          },
        ],
      }),
  });
  outline.el.id = 'sidebar-panel-outline';
  outline.el.setAttribute('role', 'tabpanel');
  outline.el.setAttribute('aria-labelledby', 'sidebar-tab-outline');
  outline.el.hidden = true;
  // Every note and markup in the PDF, listed by page; choosing one opens or selects it.
  let revealComment = null;
  const comments = createCommentsPanel({
    onSelect: safe(async (comment) => {
      if (busy) return;
      // A narrow panel hides first, handing focus to the page that the comment opens on.
      if (window.matchMedia('(max-width: 760px)').matches) hideSidebar();
      const focusFrom = document.activeElement;
      // Saving the selected shared note detaches it from other pages and gives it a
      // new ID. Its position in this page's note list remains the same.
      const noteOrdinal =
        comment.page === pageIndex &&
        comment.reveal === 'note' &&
        noteEdit?.entry?.id === editorAnnotationId(comment.id)
          ? notes.indexOf(noteEdit.entry)
          : -1;
      await navigate(comment.page, {
        id: comment.id,
        // Text boxes, shapes, and other drawn comments are selected in their own layer.
        kind: comment.reveal || 'annotation',
        page: comment.page,
        rect: comment.rect,
        focusFrom,
        noteOrdinal,
      });
    }),
  });
  comments.el.id = 'sidebar-panel-comments';
  comments.el.setAttribute('role', 'tabpanel');
  comments.el.setAttribute('aria-labelledby', 'sidebar-tab-comments');
  comments.el.hidden = true;
  // Files carried in the PDF, with Save and Remove, and a way to attach another.
  const attachments = createAttachmentsPanel({
    canEdit: () => !!access().edit,
    onAdd: safe(() => attachFile()),
    onSave: safe(async (key, fileName) => {
      const pageFile = pageFiles.get(key);
      if (pageFile) {
        const bytes = await pdf.getAttachmentContent(pageFile.fileId);
        if (!bytes) throw new Error('This attachment could not be read.');
        return download(bytes, fileName, 'application/octet-stream');
      }
      const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
      const bytes = attachmentBytes(doc, key);
      if (!bytes) throw new Error('This attachment could not be read.');
      download(bytes, fileName, 'application/octet-stream');
    }),
    onRemove: safe(async (key, fileName) => {
      const pageFile = pageFiles.get(key);
      if (pageFile) {
        // A file attached on a page goes with its paperclip comment.
        requireAccess('annotate');
        if (
          !(await confirmAction(
            'Remove attachment?',
            `Remove ${fileName} and its paperclip from page ${pageFile.page + 1}? You can undo this while the PDF is open.`,
            'Remove',
          ))
        )
          return;
        return mutate(
          (doc) => deleteAnnotation(doc, pageFile.page, editorAnnotationId(pageFile.id)),
          `${fileName} removed.`,
          'annotate',
        );
      }
      requireAccess('edit');
      if (
        !(await confirmAction(
          'Remove attachment?',
          `Remove ${fileName} from this PDF? You can undo this while the PDF is open.`,
          'Remove',
        ))
      )
        return;
      await mutate((doc) => removeAttachment(doc, key) || false, `${fileName} removed.`);
    }),
  });
  // PDF.js lists the document's own attachments; files attached to paperclip comments on the
  // pages are listed after them, labelled with their page, so they can be saved too. Finding
  // those reads every page's comments, so it waits until the panel is open.
  let pageFiles = new Map();
  function loadAttachments(next) {
    const isCurrent = () => !destroyed && pdf === next;
    attachments.load(
      {
        getAttachments: async () => {
          const found = await next.getAttachments().catch(() => null);
          const entries = found instanceof Map ? [...found] : Object.entries(found || {});
          const files = new Map();
          if (sidebarTab === 'attachments') {
            const keys = new Set(entries.map(([key]) => key));
            const annotations = await next
              .getAnnotationsByType(new Set([pdfjs.AnnotationType.FILEATTACHMENT]))
              .catch(() => null);
            for (const a of (annotations || []).sort((x, y) => x.pageIndex - y.pageIndex)) {
              if (!a.fileId || !a.file) continue;
              let key = `page-file:${a.id}`;
              while (keys.has(key)) key += '+';
              keys.add(key);
              files.set(key, { fileId: a.fileId, page: a.pageIndex, id: a.id });
              const where = `Page ${a.pageIndex + 1}`;
              entries.push([
                key,
                {
                  filename: a.file.filename,
                  description: a.file.description ? `${where} · ${a.file.description}` : where,
                },
              ]);
            }
          }
          if (isCurrent()) pageFiles = files;
          return new Map(entries);
        },
      },
      { isCurrent },
    );
  }
  attachments.el.id = 'sidebar-panel-attachments';
  attachments.el.setAttribute('role', 'tabpanel');
  attachments.el.setAttribute('aria-labelledby', 'sidebar-tab-attachments');
  attachments.el.hidden = true;
  function attachFile() {
    requireAccess('edit');
    const input = el('input', { type: 'file' });
    input.onchange = safe(async () => {
      const file = input.files?.[0];
      if (!file || destroyed) return;
      // A file too large to attach is turned down before it is read: a video of several
      // gigabytes would otherwise be held in memory first, and could take the tab down.
      if (file.size > MAX_ATTACHMENT_SIZE) throw new Error('Attach files of up to 20 MB.');
      const bytes = new Uint8Array(await file.arrayBuffer());
      await mutate(
        (doc) => addAttachment(doc, { name: file.name, bytes, mimeType: file.type || undefined }),
        `${file.name} attached.`,
      );
      if (!destroyed) showSidebarTab('attachments');
    });
    input.click();
  }
  // The PDF's layers; switching one changes the view of every page, not the file.
  let documentLayers = null;
  // Resolve once a reload knows whether the Outline and Layers tabs have content.
  let outlineReady = Promise.resolve(false);
  let layersReady = Promise.resolve(false);
  // The reader's own switches, by layer, carried over to the configuration each reload
  // of the PDF (after every edit) starts afresh from the file's defaults.
  const layerChoices = new Map();
  const layers = createLayersPanel({
    onToggle: safe(async (id, visible) => {
      // The choices are made again in order after each edit; the latest goes last, so it
      // wins over earlier ones in the same radio button set.
      layerChoices.delete(id);
      layerChoices.set(id, visible);
      const config = await documentLayers;
      config?.setVisibility(id, visible);
      layers.sync();
      if (destroyed) return;
      await renderPage();
      stack.invalidate();
      renderThumbnails();
    }),
  });
  layers.el.id = 'sidebar-panel-layers';
  layers.el.setAttribute('role', 'tabpanel');
  layers.el.setAttribute('aria-labelledby', 'sidebar-tab-layers');
  layers.el.hidden = true;
  // The accessibility check's report, in its own panel once a check has run.
  const accessibilityReport = createAccessibilityReport({
    onFix: (fix) => safe(() => fixAccessibility(fix))(),
    onGoTo: (page) => navigate(page),
  });
  accessibilityReport.el.id = 'sidebar-panel-accessibility';
  accessibilityReport.el.setAttribute('role', 'tabpanel');
  accessibilityReport.el.setAttribute('aria-labelledby', 'sidebar-tab-accessibility');
  accessibilityReport.el.hidden = true;
  // A file that claims PDF/A says so in a bar above the pages, as desktop editors do.
  const standardsText = el('span', { class: 'signature-bar-text' });
  const standardsBar = el(
    'div',
    { class: 'standards-bar tone-unknown', role: 'status', hidden: true },
    el('span', { class: 'signature-bar-icon', 'aria-hidden': 'true' }, icon('Info', 15)),
    standardsText,
    button('Check compliance', null, () => pageDialog(() => pdfaDialog('check'))(), 'text-btn'),
  );
  // Fonts the pages use without embedding them; shown once the file is open.
  const missingFontsText = el('span', { class: 'signature-bar-text' });
  const missingFontsBar = el(
    'div',
    { class: 'standards-bar tone-unknown missing-fonts-bar', role: 'status', hidden: true },
    el('span', { class: 'signature-bar-icon', 'aria-hidden': 'true' }, icon('Info', 15)),
    missingFontsText,
    button('Close', null, () => { missingFontsBar.hidden = true; }, 'text-btn'),
  );
  let missingFonts = [];
  const missingFontKeys = new Map();
  const missingFontSubstitutions = new Map();
  let missingFontLookup = 0;
  let sidebarTab = 'pages';
  // The side panel's tabs run across its top, drawn like the 3D ribbon's tabs.
  const SIDEBAR_TABS = [
    ['pages', 'Pages'],
    ['outline', 'Outline'],
    ['comments', 'Comments'],
    ['attachments', 'Attachments'],
    ['layers', 'Layers'],
    ['accessibility', 'Accessibility check'],
  ];
  const commentsBadge = el('span', { class: 'tab-count', hidden: true });
  const visibleTabs = () =>
    [...sidebarTabs.querySelectorAll('[role="tab"]')].filter((tab) => !tab.hidden);
  const sidebarTabs = el(
    'div',
    {
      class: 'sidebar-tabs',
      role: 'tablist',
      'aria-label': 'Side panel',
      'aria-orientation': 'horizontal',
    },
    ...SIDEBAR_TABS.map(([id, label]) =>
      el(
        'button',
        {
          type: 'button',
          role: 'tab',
          class: 'sidebar-tab',
          id: `sidebar-tab-${id}`,
          'data-tab': id,
          'aria-label': label,
          title: label,
          'aria-selected': String(id === sidebarTab),
          'aria-controls': `sidebar-panel-${id}`,
          tabindex: id === sidebarTab ? 0 : -1,
          onclick: () => showSidebarTab(id),
          // Left/Right step through the tabs and Home/End jump to the ends, as the tabs pattern
          // expects; the panel follows the focused tab.
          onkeydown: (e) => {
            const keys = ['ArrowLeft', 'ArrowRight', 'Home', 'End'];
            if (!keys.includes(e.key) || e.altKey || e.ctrlKey || e.metaKey) return;
            // Home and End belong to the tabs, not to the document's first and last page.
            e.preventDefault();
            e.stopPropagation();
            const tabs = visibleTabs(),
              at = tabs.findIndex((tab) => tab.dataset.tab === id);
            const next =
              e.key === 'Home'
                ? tabs[0]
                : e.key === 'End'
                  ? tabs.at(-1)
                  : tabs[(at + (e.key === 'ArrowRight' ? 1 : -1) + tabs.length) % tabs.length];
            if (!next) return;
            showSidebarTab(next.dataset.tab);
            next.focus();
          },
        },
        label,
        id === 'comments' ? commentsBadge : null,
      ),
    ),
  );
  function showSidebarTab(id) {
    sidebarTab = id;
    thumbnails.hidden = id !== 'pages';
    outline.el.hidden = id !== 'outline';
    comments.el.hidden = id !== 'comments';
    attachments.el.hidden = id !== 'attachments';
    layers.el.hidden = id !== 'layers';
    accessibilityReport.el.hidden = id !== 'accessibility';
    const title = t(SIDEBAR_TABS.find(([tab]) => tab === id)[1]);
    // One landmark holds all three panels, so its name follows the tab that is open.
    sidebar.setAttribute('aria-label', `${title}面板`);
    const close = `关闭${title}面板`;
    sidebarClose.setAttribute('aria-label', close);
    sidebarClose.title = close;
    sidebarTabs.querySelectorAll('[role="tab"]').forEach((tab) => {
      const on = tab.dataset.tab === id;
      tab.setAttribute('aria-selected', String(on));
      tab.tabIndex = on ? 0 : -1;
    });
    if (id === 'pages') revealThumbnail();
    else if (id === 'attachments' && pdf) loadAttachments(pdf);
    else if (id === 'outline') outline.setCurrent(pageIndex, { reveal: true });
    ribbon.refresh();
  }
  // PDF.js names annotations "12R"; the editors use pdf-lib's "12 0 R". Comments written into
  // the page's Annots directly have IDs of PDF.js's own making, paired as the page is drawn.
  let directIds = new Map();
  function editorAnnotationId(id) {
    const m = /^(\d+)R(\d*)$/.exec(id);
    return m ? `${m[1]} ${m[2] || 0} R` : (directIds.get(id) ?? id);
  }
  /** Open the note or select the markup a comment points to, once its page is rendered. */
  async function applyRevealComment() {
    const pending = revealComment;
    revealComment = null;
    if (!pending || pending.page !== pageIndex || tool !== 'select') return;
    await selectComment(pending);
    // The page opens at its top, or stays where it was scrolled; the comment itself can be
    // further down, or out to the side at a high zoom.
    if (pending.rect && !destroyed && pageIndex === pending.page && viewport) {
      const [x1, y1] = viewport.convertToViewportPoint(pending.rect[0], pending.rect[1]);
      const [x2, y2] = viewport.convertToViewportPoint(pending.rect[2], pending.rect[3]);
      const sheet = paper.getBoundingClientRect();
      revealBox({
        left: sheet.left + Math.min(x1, x2),
        right: sheet.left + Math.max(x1, x2),
        top: sheet.top + Math.min(y1, y2),
        bottom: sheet.top + Math.max(y1, y2),
        width: Math.abs(x2 - x1),
        height: Math.abs(y2 - y1),
      });
      stack.quiet();
    }
  }
  async function selectComment(pending) {
    const id = editorAnnotationId(pending.id);
    if (pending.kind === 'annotation') {
      annotationChoice = null;
      annotationLayer.focus(id);
      // On a phone its settings open below the page and take part of its view: the comment
      // is brought into view once they are shown, not into the space they take.
      return annotationChoice;
    }
    const entry =
      pending.kind === 'note'
        ? notes.find((note) => note.id === id) || notes[pending.noteOrdinal]
        : highlights.find((highlight) => highlight.id === id);
    // A read-only markup is selected to be read, without its edit controls.
    if (!entry) return;
    // Navigation or an earlier draft can take time. Keep a newer focus choice while
    // still selecting the requested comment. A draft may focus the overlay or rebuild
    // the comments list, restoring focus to the same comment's replacement button.
    const canFocus = () => {
      const active = document.activeElement;
      return (
        active === document.body ||
        active === overlay ||
        active === pending.focusFrom ||
        (comments.el.contains(active) &&
          editorAnnotationId(active.dataset.commentId || '') === entry.id &&
          active.dataset.commentPage === String(pending.page))
      );
    };
    if (pending.kind === 'note') {
      await openNoteEditor({ entry, canFocus });
    } else {
      pageImages.close();
      annotationLayer.clear();
      selectedHighlight = entry;
      renderHighlightTargets();
      if (canFocus())
        properties.root
          .querySelector('.highlight-edit-panel input')
          ?.focus({ preventScroll: true });
    }
  }
  // The navigation panels share the page's side panel, with their tabs across its top.
  const sidebarClose = iconButton('Close pages panel', 'X', () => toggleSidebar(false));
  const sidebar = el(
    'aside',
    { id: 'page-sidebar', class: 'page-sidebar', 'aria-label': 'Pages panel' },
    el('div', { class: 'sidebar-head' }, sidebarTabs, sidebarClose),
    thumbnails,
    outline.el,
    comments.el,
    attachments.el,
    layers.el,
    accessibilityReport.el,
  );
  const canvas = el('canvas', { 'aria-hidden': 'true' });
  const textContainer = el('div', { class: 'textLayer' });
  const overlay = el('canvas', {
    class: 'drawing-overlay',
    tabindex: '0',
    'aria-label': 'PDF annotation surface. Use Place at page center for keyboard annotation.',
  });
  const textTargets = el('div', { class: 'text-targets', hidden: true });
  const highlightTargets = el('div', { class: 'highlight-targets' });
  const noteTargets = el('div', { class: 'note-targets' });
  // Links found on the page, as PDF.js reports them, shown as anchors in Select.
  const linkTargets = el('div', { class: 'link-targets' });
  let links = [];
  // The area drawn in crop mode stays until it is applied, redrawn, or dropped.
  let cropDraft = null;
  const pageForms = createFormLayer({
    onChange: () => {
      updateStatus();
      previewFormCalculations();
    },
    // A value a field refuses is said above the page, at the field it names; a message over
    // the page said it again, read out twice and covering the fields on a phone.
    onCommit: () =>
      finishDrafts().catch((error) => {
        if (destroyed || (!pageForms.error.hidden && pageForms.error.textContent === t(error.message)))
          return;
        toast(error.message || 'This action could not be completed.', { error: true });
      }),
    onTabOut: (direction) => tabToFormPage(direction),
    // The form's own Print and Reset buttons.
    onAction: (action) => {
      if (busy) return;
      if (action.kind === 'print') pageDialog(printDialog)();
      else if (action.kind !== 'signature')
        safe(async () => {
          await finishDrafts();
          await mutate((doc) => resetFields(doc, action), null, 'fill');
        })();
    },
  });
  /**
   * Totals and other calculated fields on the page show what the fields filled in so far work
   * out to, as they will once saved. The document the page was drawn from is read for it.
   */
  function previewFormCalculations() {
    if (!pageForms.calculates || !editDocument) return;
    try {
      pageForms.showCalculated(previewCalculations(editDocument, pageForms.draft.values));
    } catch {
      // A form that cannot be worked out shows its saved values.
    }
  }
  // The pages with fields to fill, read from the PDF once the fields are first used.
  const fillablePages = new WeakMap();
  pageForms.root.addEventListener('focusin', () => {
    const source = pdf;
    if (!source || fillablePages.has(source)) return;
    fillablePages.set(source, null);
    const types = new Set(['text', 'checkbox', 'radiobutton', 'combobox', 'listbox']);
    source.getFieldObjects().then(
      (fields) =>
        fillablePages.set(
          source,
          new Set(
            [...(fields?.values() ?? [])]
              .flat()
              .filter((w) => types.has(w?.type) && w.editable && !w.hidden && w.page >= 0)
              .map((w) => w.page),
          ),
        ),
      () => {},
    );
  });
  /** Tab past the page's last field (or before its first) goes on to the next page's fields. */
  function tabToFormPage(direction) {
    const pages = pdf && !busy ? fillablePages.get(pdf) : null;
    if (!pages) return false;
    const [target] = [...pages]
      .filter((page) => (page - pageIndex) * direction > 0)
      .sort((a, b) => (a - b) * direction);
    if (target === undefined) return false;
    safe(async () => {
      if (await navigate(target)) pageForms.focusEdge(direction < 0);
    })();
    return true;
  }
  const properties = createPropertiesPanel();
  // Comments drawn as annotations, selectable in Select.
  // The settings of the comment being chosen, once they are shown (see onSelect below).
  let annotationChoice = null;
  const annotationLayer = createAnnotationLayer({
    onSelect: (entry, { refresh = false } = {}) => {
      if (!entry || refresh) return showAnnotationProperties(entry);
      // Choosing a comment finishes drafts and lets go of a picture, shape, or markup, as
      // choosing any other object does. A draft that cannot be saved keeps the selection.
      const keep = keepChosenInView(() =>
        annotationLayer.root.querySelector('.annotation-target.is-selected'),
      );
      annotationChoice = safe(() =>
        selectionProperties(async () => {
          cancelTextSelection();
          try {
            await finishDrafts();
          } catch (error) {
            annotationLayer.clear();
            throw error;
          }
          pageImages.close();
          if (selectedHighlight) {
            selectedHighlight = null;
            renderHighlightTargets();
          }
          const chosen = annotationLayer.selected;
          if (chosen) showAnnotationProperties(chosen);
        }),
      )().then(keep);
    },
    // Pressing the comment saves its Comment field first; the move or deletion waits for that.
    onMove: (entry, rect) =>
      safe(async () => {
        await annotationTextDraft?.();
        const move = (doc) => editAnnotation(doc, pageIndex, entry.id, { rect });
        await mutate(move, null, 'annotate', { retainScale: true });
      })(),
    // A corner dragged resizes the comment, or a callout's text box, its point staying put.
    onResize: (entry, key, rect) =>
      safe(async () => {
        await annotationTextDraft?.();
        const resize = (doc) => editAnnotation(doc, pageIndex, entry.id, { [key]: rect });
        await mutate(resize, null, 'annotate', { retainScale: true });
      })(),
    onDelete: (entry) => {
      // Without permission to comment, the Delete button is disabled; the key matches it.
      if (access().annotate)
        safe(async () => {
          await annotationTextDraft?.();
          await removeAnnotation(entry);
        })();
    },
  });
  // Prepare a form: the fields of the page as boxes to place, move, size, and open.
  let preparing = false,
    fieldType = 'text',
    formFields = [];
  const designer = createFormDesigner({
    onMove: (field, rect) =>
      safe(() =>
        formDesignEdit(
          async (doc) =>
            (await loadForms()).moveFormWidget(doc, field.name, field.widgetIndex, rect),
          null,
          'edit',
          {
            retainScale: true,
          },
        ),
      )(),
    onOpen: (field) => pageDialog(() => fieldPropertiesDialog(field))(),
    onDelete: (field) => safe(() => removeFormField(field))(),
  });
  function canFocusSelection(previous) {
    const active = document.activeElement;
    return active === document.body || active === overlay || active === previous;
  }
  function preserveSelectionLayout() {
    const release = properties.preserveLayout();
    return () => {
      release();
      syncStyleButtons();
      refitPage();
    };
  }
  async function selectionProperties(action) {
    const release = preserveSelectionLayout();
    try {
      return await action();
    } finally {
      release();
    }
  }
  const pageImages = createImageLayer({
    beginSelection: preserveSelectionLayout,
    canFocusSelection,
    onProperties: (panel, title) =>
      panel ? properties.show('object', title, panel) : properties.clear('object'),
    beforeSelect: async () => {
      cancelTextSelection();
      // A chosen picture or shape lets go of a selected comment, as other objects do.
      annotationLayer.clear();
      await finishDrafts(true);
      selectedHighlight = null;
      renderHighlightTargets();
    },
    onChange: () => updateStatus(),
    onCommit: async (entry, change) => {
      await mutate(
        (doc) =>
          change.replacement
            ? replaceImage(doc, pageIndex, entry, change.replacement, change.transform)
            : (entry.kind && entry.kind !== 'image' ? editPath : editImage)(
                doc,
                pageIndex,
                entry,
                change,
              ),
        null,
        'edit',
        { retainScale: !change.remove },
      );
      // The deleted object's handle or Delete button held the focus; keep it on the page, as
      // deleting text or a comment does.
      if (change.remove && !destroyed && document.activeElement === document.body)
        overlay.focus({ preventScroll: true });
    },
    preparePreview: prepareImagePreview,
    // A tap or the keyboard selects an object; the dock that opens on a phone may cover it.
    onSelected: () => revealSelected(),
  });
  // Hidden until the first page has its size: an unsized canvas would show as a small blank
  // rectangle while the document loads.
  const paper = el(
    'div',
    { class: 'paper', hidden: true },
    canvas,
    pageImages.preview,
    pageImages.targets,
    textContainer,
    overlay,
    textTargets,
    linkTargets,
    highlightTargets,
    noteTargets,
    annotationLayer.root,
    pageForms.root,
    designer.root,
    pageImages.controls,
  );
  const pageCaption = el('div', { class: 'page-caption' });
  const pageStackElement = el('div', { class: 'paper-wrap page-stack' }, paper, pageCaption);
  const workspace = el(
    'div',
    { class: 'workspace', role: 'region', tabindex: '0', 'aria-label': 'PDF page view' },
    pageStackElement,
  );
  // Every page in one scrolling column; the page being worked on holds the editing layers.
  const stack = createPageStack({
    workspace,
    container: pageStackElement,
    getPdf: () => pdf,
    getZoom: () => zoom,
    getRevision: () => session.revision,
    getPageIds: (revision) => session.pagesAt(revision),
    getLayers: () => documentLayers || undefined,
    currentIndex: () => pageIndex,
    canFollowScroll: () =>
      !busy &&
      !destroyed &&
      pageReady &&
      !pendingNavigation &&
      !textEdit &&
      !textPointer &&
      !noteEdit &&
      !gesture &&
      !cropDraft &&
      !selectedHighlight &&
      !pageImages.active &&
      !pageImages.dirty &&
      !pageImages.selected &&
      !pageForms.draft.dirty &&
      !paper.contains(document.activeElement),
    onScrollPage: (index) => navigate(index, null, { scroll: false }),
  });
  // The Page tab's Organize panel acts on the pages chosen in the Pages panel, and on the
  // current page when none is chosen. Choices follow their pages through edits by page identity.
  let selectedPages = new Set();
  let selectedAnchor = null;
  let selectionRevision = null;
  const chosenPages = () => {
    const list = [...selectedPages]
      .filter((i) => pdf && i >= 0 && i < pdf.numPages)
      .sort((a, b) => a - b);
    return list.length ? list : [pageIndex];
  };
  const chosenAfter = () => chosenPages().at(-1);
  function updateThumbnailSelection() {
    thumbnails.querySelectorAll('.thumbnail').forEach((node, i) => {
      const on = String(selectedPages.has(i));
      if (node.getAttribute('aria-pressed') !== on) node.setAttribute('aria-pressed', on);
    });
    ribbon.refresh();
  }
  /** Move the choice and its Shift anchor along with the pages of an edit or history step. */
  function followSelectedPages() {
    const revision = session.revision;
    const known = pdf && session.pagesAt(revision);
    const ids = known?.length === pdf.numPages ? known : null;
    const before = selectionRevision == null ? null : session.pagesAt(selectionRevision);
    selectionRevision = revision;
    if (!ids || !before || ids === before) return;
    const where = new Map(ids.map((id, i) => [id, i]));
    const follow = (index) => (index == null ? index : where.get(before[index]));
    const old = new Set(before);
    const added = ids.flatMap((id, i) => (old.has(id) ? [] : [i]));
    if (added.length && ids.length > before.length) {
      // Pages added become the choice, as in desktop editors.
      selectedPages = new Set(added);
      selectedAnchor = added[0];
    } else {
      selectedPages = new Set([...selectedPages].map(follow).filter((i) => i != null));
      selectedAnchor = follow(selectedAnchor) ?? null;
    }
  }
  /** Choose a thumbnail: a plain click picks it (and then turns to it), Ctrl/Cmd toggles it,
   *  Shift takes the range from the last one picked. */
  function selectThumbnailPages(i, e = {}) {
    if (!pdf || i < 0 || i >= pdf.numPages) return;
    const count = pdf.numPages;
    if (e.shiftKey) {
      const anchor = Math.max(0, Math.min(count - 1, selectedAnchor ?? pageIndex));
      const [a, b] = anchor <= i ? [anchor, i] : [i, anchor];
      if (!(e.ctrlKey || e.metaKey)) selectedPages.clear();
      for (let k = a; k <= b; k++) selectedPages.add(k);
    } else if (e.ctrlKey || e.metaKey) {
      if (selectedPages.has(i)) selectedPages.delete(i);
      else selectedPages.add(i);
      selectedAnchor = i;
    } else {
      selectedPages = new Set([i]);
      selectedAnchor = i;
    }
    selectionRevision = session.revision;
    updateThumbnailSelection();
  }
  /** A single choice is simply the page on view; it follows when the reader turns the page. */
  function syncSingleSelection() {
    if (!pdf || selectedPages.size !== 1 || selectedPages.has(pageIndex)) return;
    selectedPages = new Set([pageIndex]);
    selectedAnchor = pageIndex;
    selectionRevision = session.revision;
    updateThumbnailSelection();
  }
  /** The page order with each chosen page one place earlier (-1) or later (1), past the next
   *  page that was not chosen; chosen pages already at that end stay. */
  function nudgedPages(list, delta) {
    const chosen = new Set(list);
    const order = [...Array(pdf?.numPages || 0).keys()];
    for (let n = 0; n < order.length - 1; n++) {
      const k = delta < 0 ? n + 1 : order.length - 2 - n;
      if (chosen.has(order[k]) && !chosen.has(order[k + delta]))
        [order[k], order[k + delta]] = [order[k + delta], order[k]];
    }
    return order;
  }
  const canMoveChosen = (delta) =>
    !!pdf && nudgedPages(chosenPages(), delta).some((page, k) => page !== k);
  const canDeleteChosen = () =>
    !!pdf && pdf.numPages > 1 && chosenPages().length < pdf.numPages;
  // The Organize panel's commands make one undoable change; the thumbnails and ribbon follow it.
  const organizeActions = {
    rotate: safe((indices, delta) =>
      mutate((doc) => rotatePages(doc, indices, delta), null, 'assemble'),
    ),
    remove: safe((indices) => deletePages(indices)),
    extract: safe((indices) => extractToDownload(indices)),
    duplicate: safe(async (indices) => {
      const list = [...new Set(indices)].sort((a, b) => a - b);
      const revision = session.revision;
      const from = selectedAnchor;
      // Each copy lands right after its page, pushing later chosen pages along; keep the view
      // and the choice on the pages that were chosen rather than on the copies.
      const moved = (i) => i + list.filter((k) => k < i).length;
      const current = pageIndex;
      await mutate(
        async (doc) => {
          await duplicatePages(doc, list);
          pageIndex = moved(current);
        },
        list.length === 1 ? 'Page duplicated.' : `${list.length} pages duplicated.`,
        'assemble',
      );
      if (session.revision === revision || destroyed) return;
      selectedPages = new Set(list.map(moved));
      if (from != null) selectedAnchor = moved(from);
      selectionRevision = session.revision;
      updateThumbnailSelection();
    }),
    insertBlank: safe((after) =>
      mutate(
        (doc) => {
          insertBlankPage(doc, after);
          if (after < pageIndex) pageIndex++;
        },
        'Blank page inserted.',
        'assemble',
      ),
    ),
    insertFile: (after) => pageDialog((version) => mergeDialog(after, version))(),
    insertPictures: (after) => pageAction(() => insertPicturePages(after))(),
    reorder: safe((order, moved) => reorderTo(order, moved)),
  };
  function moveChosen(delta) {
    if (!pdf) return;
    const list = chosenPages();
    const order = nudgedPages(list, delta);
    if (order.every((page, k) => page === k)) return;
    return organizeActions.reorder(order, list.length);
  }
  // A press on another page makes it the current page before anything is done there.
  pageStackElement.addEventListener(
    'pointerdown',
    (e) => {
      const slot = e.target.closest?.('.page-slot');
      if (!slot || slot.contains(paper) || busy) return;
      const index = Number(slot.dataset.page);
      if (Number.isInteger(index) && index !== pageIndex) navigate(index, null, { scroll: false });
    },
    true,
  );
  const accessibleText = el('div', { class: 'sr-only', role: 'region', 'aria-label': 'Page text' });
  // A touch screen is tapped, not clicked (a double tap edits text as a double click does), so
  // the hints use its words there.
  const touchScreen = window.matchMedia?.('(hover: none) and (pointer: coarse)');
  // While preparing a form, Select shows the fields as boxes to move and open.
  const selectHint = () =>
    preparing
      ? 'Choose a field type to add a field. Drag fields to move them; double-click one for its properties.'
      : 'Click to select, drag to move, or double-click text to edit.';
  const forPointer = (text) =>
    touchScreen?.matches
      ? text
          .replace(/double-click/g, 'double-tap')
          .replace(/Double-click/g, 'Double-tap')
          .replace(/\bClick\b/g, 'Tap')
          .replace(/\bclick\b/g, 'tap')
      : text;
  const hint = el(
    'span',
    { class: 'tool-hint' },
    forPointer('Click to select, drag to move, or double-click text to edit.'),
  );
  const colorInput = createColorPicker({
    value: color,
    label: 'Annotation color',
    onChange: (hex) => {
      color = hex;
      toolColors[colorGroup()] = color;
      if (textEdit) {
        textEdit.hex = color;
        layoutTextEdit();
        updateStatus();
      }
    },
  });
  const widthInput = el(
    'select',
    {
      'aria-label': 'Stroke width',
      onchange: (e) => {
        stroke = Number(e.target.value);
      },
    },
    ...[1, 2, 4, 8].map((n) => el('option', { value: n, selected: n === 2 }, `${n} pt`)),
  );
  const sizeInput = el(
    'select',
    {
      'aria-label': 'Text size',
      onchange: (e) => {
        // Text comments keep their own size; the Text tool keeps its own.
        if (['textbox', 'callout'].includes(tool)) {
          commentSize = Number(e.target.value);
          return;
        }
        textSize = Number(e.target.value);
        if (textEdit) {
          textEdit.size = textSize / textEdit.physicalScale;
          textEdit.sizeControl?.sync();
          layoutTextEdit();
          updateStatus();
        }
      },
    },
    ...[10, 12, 16, 20, 24, 32, 48].map((n) =>
      el('option', { value: n, selected: n === 16 }, `${n} pt`),
    ),
  );
  // PDF.js reports a face's weight and slant when the descriptor says so; the name is a
  // second witness, since embedded subsets often carry it in their base font name only.
  const isBoldRun = (run) =>
    /bold|[6-9]00/.test(String(run.fontWeight ?? '')) ||
    /bold|black|heavy|semibold/i.test(run.fontName || '');
  const isItalicRun = (run) =>
    run.fontStyle === 'italic' || /italic|oblique/i.test(run.fontName || '');
  const runStyle = (run, check) => {
    const parts = (run.parts || [run]).filter((part) => part.text);
    return parts.every(check) ? true : parts.some(check) ? null : false;
  };
  const decorationChanged = (edit) =>
    edit.underline !== Boolean(edit.run?.underline) ||
    edit.strikethrough !== Boolean(edit.run?.strikethrough);
  /** Whether a draft's bold or italic differs from what its text had. */
  const styleChanged = (edit) =>
    edit.run
      ? edit.bold !== edit.original.bold || edit.italic !== edit.original.italic
      : edit.bold || edit.italic;
  /**
   * The face a draft is previewed and measured with; the text's own unless the style changed.
   * `value`, the draft's text, is passed when faces are chosen for each of its runs: reading it
   * walks every run, and text drawn glyph by glyph has thousands.
   */
  function draftFace(edit, run = edit.run, value = edit.input.value) {
    const bold = edit.run && edit.bold === edit.original.bold ? isBoldRun(run) : edit.bold;
    const italic =
      edit.run && edit.italic === edit.original.italic ? isItalicRun(run) : edit.italic;
    const cjk = cjkDraftFace(
      run,
      value,
      !edit.run || styleChanged(edit) ? textVariant(bold, italic) : undefined,
    );
    if (cjk) return cjk;
    if (edit.run && !styleChanged(edit))
      return (
        (!edit.run.parts && fallbackDraftFace(edit.run, value)) || {
          weight: edit.run?.fontWeight || 'normal',
          style: edit.run?.fontStyle || 'normal',
          family: edit.run?.fontFamily || null,
          ligatures: edit.run?.fontVariantLigatures || 'normal',
        }
      );
    return {
      weight: bold ? 'bold' : 'normal',
      style: italic ? 'italic' : 'normal',
      family: "'Noto Sans Styled'",
      ligatures: 'normal',
    };
  }
  /**
   * Load the CJK faces a draft previews in: only the weights its parts are drawn with, as
   * loading both doubled what typing Chinese, Japanese, or Korean downloads.
   */
  function loadDraftCjkFaces(edit) {
    const text = edit.input.value;
    const weights = new Set(
      (edit.run?.parts || [edit.run]).map((run) => {
        const { weight } = draftFace(edit, run || null);
        return weight === 'bold' || Number(weight) >= 600 ? 'bold' : 'regular';
      }),
    );
    return Promise.all([...weights].map((weight) => ensureStyledFontFaces(weight, text)));
  }
  /**
   * Load the Noto Sans faces a draft previews in for characters its own font lacks, and lay it
   * out again once each has loaded: until then the browser measures a stand-in face.
   */
  function loadFallbackFaces(edit, variants) {
    for (const variant of new Set(variants)) {
      if (edit.fallbackFaces?.has(variant)) continue;
      (edit.fallbackFaces ||= new Set()).add(variant);
      ensureStyledFontFaces(variant).then((loaded) => {
        if (loaded && textEdit === edit) layoutTextEdit();
      });
    }
  }
  function applyDraftStyle(edit) {
    const value = edit.input.value;
    if (hasCjkText(value))
      loadDraftCjkFaces(edit).then(() => {
        if (textEdit === edit) layoutTextEdit();
      });
    const face = draftFace(edit, edit.run, value);
    if (!edit.run || styleChanged(edit))
      Promise.all(
        (edit.run?.parts || [edit.run]).map((run) => {
          const face = draftFace(edit, run, value);
          return ensureStyledFontFaces(
            textVariant(face.weight === 'bold', face.style === 'italic'),
            value,
          );
        }),
      ).then(() => {
        if (textEdit === edit) layoutTextEdit();
      });
    Object.assign(edit.input.style, {
      fontWeight: face.weight,
      fontStyle: face.style,
      fontVariantLigatures: face.ligatures,
      fontFamily: face.family ? `${face.family}, sans-serif` : 'Noto Sans, sans-serif',
    });
  }
  function syncStyleButtons() {
    // A selection handoff must not briefly hide and reopen the text toolbar;
    // even a one-pixel height change can clamp a workspace scrolled to the bottom.
    if (properties.switching && !textEdit) return;
    const edit = textEdit;
    boldButton.setAttribute(
      'aria-pressed',
      edit?.bold === null ? 'mixed' : String(edit ? edit.bold : textBold),
    );
    italicButton.setAttribute(
      'aria-pressed',
      edit?.italic === null ? 'mixed' : String(edit ? edit.italic : textItalic),
    );
    underlineButton.setAttribute('aria-pressed', String(edit ? edit.underline : textUnderline));
    strikethroughButton.setAttribute(
      'aria-pressed',
      String(edit ? edit.strikethrough : textStrikethrough),
    );
    const textOptions = tool === 'text' || !!edit;
    boldButton.hidden =
      italicButton.hidden =
      underlineButton.hidden =
      strikethroughButton.hidden =
        !textOptions;
    // Text boxes and callouts take a size too; drawings and shapes, comments too, a width.
    sizeInput.hidden = !textOptions && !['textbox', 'callout'].includes(tool);
    widthInput.hidden = !(
      ['ink', 'cshape', 'pencil'].includes(tool) ||
      (tool === 'shape' && shapeSelect.value !== 'solid-rectangle')
    );
    toolOptions.hidden = (tool === 'select' || tool === 'hand') && !edit;
    centerButton.hidden = !!edit || UNPLACEABLE.includes(tool);
    if (tool === 'select') colorInput.hidden = !edit;
  }
  function toggleTextStyle(key) {
    if (textEdit) textEdit[key] = !textEdit[key];
    // New text remembers the style for the next draft; an edited line keeps its own.
    if (!textEdit?.run) {
      if (key === 'bold') textBold = textEdit ? textEdit.bold : !textBold;
      else if (key === 'italic') textItalic = textEdit ? textEdit.italic : !textItalic;
      else if (key === 'underline') textUnderline = textEdit ? textEdit.underline : !textUnderline;
      else textStrikethrough = textEdit ? textEdit.strikethrough : !textStrikethrough;
    }
    syncStyleButtons();
    if (textEdit) {
      applyDraftStyle(textEdit);
      layoutTextEdit();
      updateStatus();
    }
  }
  const boldButton = iconButton('Bold', 'Bold', () => toggleTextStyle('bold'), {
    class: 'icon-btn style-toggle',
    'aria-pressed': 'false',
    hidden: true,
  });
  const italicButton = iconButton('Italic', 'Italic', () => toggleTextStyle('italic'), {
    class: 'icon-btn style-toggle',
    'aria-pressed': 'false',
    hidden: true,
  });
  const underlineButton = iconButton('Underline', 'Underline', () => toggleTextStyle('underline'), {
    class: 'icon-btn style-toggle',
    'aria-pressed': 'false',
    hidden: true,
  });
  const strikethroughButton = iconButton(
    'Strikethrough',
    'Strikethrough',
    () => toggleTextStyle('strikethrough'),
    {
      class: 'icon-btn style-toggle',
      'aria-pressed': 'false',
      hidden: true,
    },
  );
  const SHAPE_HINTS = {
    rectangle: 'Drag to draw a rectangle. Hold Shift for a square.',
    'solid-rectangle': 'Drag to draw a solid rectangle. Hold Shift for a square.',
    ellipse: 'Drag to draw an ellipse. Hold Shift for a circle.',
    line: 'Drag to draw a line. Hold Shift to snap to 45 degrees.',
    arrow: 'Drag from the tail to the tip of the arrow. Hold Shift to snap to 45 degrees.',
    check: forPointer(
      'Click to place a check mark, or drag to size it. Hold Shift for a square box.',
    ),
    cross: forPointer('Click to place a cross, or drag to size it. Hold Shift for a square box.'),
  };
  /** Marks placed with a click, in points. */
  const MARK_SIZE = 14;
  const shapeSelect = el(
    'select',
    {
      'aria-label': 'Shape type',
      hidden: true,
      onchange: () => {
        gesture = null;
        clearOverlay();
        if (tool === 'shape') {
          hint.textContent = t(SHAPE_HINTS[shapeSelect.value]);
          widthInput.hidden = shapeSelect.value === 'solid-rectangle';
        }
        ribbon.refresh();
      },
    },
    el('option', { value: 'rectangle' }, 'Rectangle'),
    el('option', { value: 'solid-rectangle' }, 'Solid rectangle'),
    el('option', { value: 'ellipse' }, 'Ellipse'),
    el('option', { value: 'line' }, 'Line'),
    el('option', { value: 'arrow' }, 'Arrow'),
    el('option', { value: 'check' }, 'Check mark'),
    el('option', { value: 'cross' }, 'Cross'),
  );
  const centerButton = button(
    'Place at page center',
    'Plus',
    safe(() => placeCentered()),
    'text-btn',
  );
  const cropMarginsButton = button(
    'Margins…',
    'Crop',
    safe(() => cropDialog()),
    'text-btn',
    {
      hidden: true,
    },
  );
  const cropDoneButton = button(
    'Done',
    'Check',
    safe(() => setTool('select')),
    'text-btn',
    {
      hidden: true,
    },
  );
  const highlightMode = el(
    'select',
    {
      'aria-label': 'Highlight mode',
      hidden: true,
      onchange: () => {
        gesture = null;
        clearOverlay();
        updateHighlightMode();
      },
    },
    el('option', { value: 'text' }, 'Text'),
    el('option', { value: 'area' }, 'Area'),
  );
  const highlightArea = () => highlightMode.value === 'area';
  const commentShape = el(
    'select',
    { 'aria-label': 'Comment shape', hidden: true },
    el('option', { value: 'square' }, 'Rectangle'),
    el('option', { value: 'circle' }, 'Oval'),
    el('option', { value: 'line' }, 'Line'),
    el('option', { value: 'arrow' }, 'Arrow'),
    el('option', { value: 'cloud' }, 'Cloud'),
  );
  // Measuring: a distance, a perimeter, or an area, in the units of a drawing scale.
  const measureScale = { unit: 'mm', ratio: 1 };
  let measurePath = []; // points clicked so far for a perimeter or an area, in PDF space
  const measureMode = el(
    'select',
    {
      'aria-label': 'Measure',
      hidden: true,
      onchange: () => {
        measurePath = [];
        clearOverlay();
        hint.textContent = measureHint();
        ribbon.refresh();
      },
    },
    el('option', { value: 'distance' }, 'Distance'),
    el('option', { value: 'perimeter' }, 'Perimeter'),
    el('option', { value: 'area' }, '面积'),
  );
  const measureUnit = el(
    'select',
    {
      'aria-label': 'Measuring unit',
      hidden: true,
      onchange: () => (measureScale.unit = measureUnit.value),
    },
    ...Object.entries(MEASURE_UNITS).map(([key, unit]) =>
      el('option', { value: key, selected: key === measureScale.unit }, unit.label),
    ),
  );
  const measureRatio = el('input', {
    type: 'number',
    class: 'input measure-ratio',
    min: 0.0001,
    step: 'any',
    value: 1,
    hidden: true,
    'aria-label': 'Scale: one page unit stands for',
    title: 'Scale: one unit on the page stands for this many real units',
    onchange: () => {
      const value = Number(measureRatio.value);
      if (value > 0) measureScale.ratio = value;
      else measureRatio.value = measureScale.ratio;
    },
  });
  const measureHint = () =>
    t(
      measureMode.value === 'distance'
        ? 'Drag to measure a distance.'
        : `依次点击${measureMode.value === 'area' ? '区域' : '路径'}的每个角点；双击或按 Enter 完成，按 Escape 重新开始。`,
    );
  // Text markup: a highlight, an underline, or a strikethrough, each with its usual color.
  const MARKUP_COLORS = { highlight: '#f2c438', underline: '#2d9d5c', strikeout: '#dc3c3c' };
  const markupKind = el(
    'select',
    {
      'aria-label': 'Markup type',
      hidden: true,
      onchange: () => {
        color = toolColors.highlight = MARKUP_COLORS[markupKind.value];
        colorInput.value = color;
        labelMarkupButton();
        updateHighlightMode();
        ribbon.refresh();
      },
    },
    el('option', { value: 'highlight' }, 'Highlight'),
    el('option', { value: 'underline' }, 'Underline'),
    el('option', { value: 'strikeout' }, 'Strikethrough'),
    el('option', { value: 'redact', hidden: true }, 'Redaction'),
  );
  function labelMarkupButton() {
    const label = t(
      {
        highlight: 'Highlight selection',
        underline: 'Underline selection',
        strikeout: 'Strike through selection',
        redact: 'Mark selection for redaction',
      }[markupKind.value],
    );
    highlightButton.querySelector('span').textContent = label;
    highlightButton.setAttribute('aria-label', label);
    highlightButton.title = label;
  }
  /** Choose the markup tool and its kind, as the comment tools do. */
  async function setMarkup(kind) {
    if (markupKind.value !== kind) {
      markupKind.value = kind;
      toolColors.highlight = MARKUP_COLORS[kind] || '#ff0000';
      labelMarkupButton();
    }
    await setTool('highlight');
  }
  // Redaction marks share the markup tool's text and area selection, and mark instead of
  // highlighting. These settings are what new marks look like once applied.
  const redactionStyle = { fill: '#000000', overlayText: '', repeat: false };
  const redacting = () => tool === 'highlight' && markupKind.value === 'redact';
  let redactionMarks = [];
  const markNumber = (mark) => {
    const onPage = redactionMarks.filter((other) => other.page === mark.page);
    return onPage.length > 1 ? ` ${onPage.indexOf(mark) + 1}` : '';
  };
  /** Read the marks waiting to be applied into redactionMarks; false once the editor has closed. */
  async function readRedactionMarks() {
    if (!pdf) return false;
    const doc = await loadPdfDocument(session.bytes, { updateMetadata: false });
    if (destroyed) return false;
    redactionMarks = (await loadRedaction()).listRedactionMarks(doc);
    return true;
  }
  /** Keep the marks fresh for the Comment tab's Redact commands. */
  async function refreshRedactionMarks() {
    if (!pdf || ribbon.selected !== 'comment') return;
    if (await readRedactionMarks()) ribbon.refresh();
  }
  const highlightButton = button(
    'Highlight selection',
    'Highlighter',
    safe(() => applyHighlight()),
    'text-btn',
    { hidden: true, disabled: true },
  );
  // Toolbar clicks must retain the browser selection until its PDF coordinates are read.
  highlightButton.addEventListener('pointerdown', (e) => {
    e.preventDefault();
    if (highlightCaptureTimer) measureHighlightSelection();
  });
  const toolOptions = el(
    'div',
    { class: 'tool-options', hidden: true },
    colorInput,
    widthInput,
    sizeInput,
    boldButton,
    italicButton,
    underlineButton,
    strikethroughButton,
    shapeSelect,
    commentShape,
    measureMode,
    measureUnit,
    measureRatio,
    markupKind,
    highlightMode,
    highlightButton,
    centerButton,
    cropMarginsButton,
    cropDoneButton,
  );
  // The find box is a combobox: the tools its words match are offered in a list beneath it.
  const searchInput = el('input', {
    type: 'search',
    class: 'input',
    placeholder: 'Find text or tools',
    'aria-label': 'Find in PDF',
    role: 'combobox',
    'aria-autocomplete': 'list',
    'aria-expanded': 'false',
    'aria-controls': 'find-tool-list',
  });
  const searchCount = el('span', { class: 'search-count', role: 'status' });
  let searchTimer;
  searchInput.addEventListener('input', () => {
    scheduleSearch(250, true);
    suggestTools();
  });
  // Typing a tool's name in the find box offers the tool too, beside the matches in the PDF.
  const toolList = el('div', {
    id: 'find-tool-list',
    role: 'listbox',
    'aria-label': 'Matching tools',
  });
  const toolSuggestions = el(
    'div',
    { class: 'find-tool-suggestions', hidden: true },
    el('div', { class: 'find-tool-heading', 'aria-hidden': 'true' }, 'Tools'),
    toolList,
  );
  const suggestedTools = () => [...toolList.querySelectorAll('[role="option"]')];
  /** Show the suggestions, or hide them, and say so on the find box. */
  function showToolSuggestions(shown) {
    toolSuggestions.hidden = !shown;
    searchInput.setAttribute('aria-expanded', String(shown));
    if (!shown) activateToolOption(-1);
  }
  /** Mark the suggestion at `index` (none for -1) as the one Enter opens. */
  function activateToolOption(index) {
    const options = suggestedTools();
    options.forEach((option, i) => {
      option.setAttribute('aria-selected', String(i === index));
      option.classList.toggle('active', i === index);
    });
    if (options[index]) searchInput.setAttribute('aria-activedescendant', options[index].id);
    else searchInput.removeAttribute('aria-activedescendant');
  }
  const activeToolOption = () =>
    suggestedTools().findIndex((option) => option.classList.contains('active'));
  /** The names and hints of a tool's commands, searched beside the tool's own name. */
  function commandWords(entry) {
    let sections;
    try {
      sections = entry.sections?.() || [];
    } catch {
      return '';
    }
    return sections
      .flatMap((section) => (section && section.search !== false && section.items) || [])
      .map((item) => (item ? `${item.label || ''} ${item.hint || ''}` : ''))
      .join(' ');
  }
  /**
   * The tools every word is found in, those named for it first, then those holding a command of
   * that name: "shape", "underline" or "blank page" found nothing, though Add comments and
   * Organize pages offer them.
   */
  function matchingTools(words) {
    const found = (text) => words.every((word) => word.test(text.toLowerCase()));
    const named = (entry) => `${entry.label} ${entry.keywords || ''} ${entry.description || ''}`;
    const tools = toolCatalog().filter((entry) => !entry.hidden);
    const byName = tools.filter((entry) => found(named(entry)));
    const byCommand = tools.filter(
      (entry) => !byName.includes(entry) && found(`${named(entry)} ${commandWords(entry)}`),
    );
    return [...byName, ...byCommand];
  }
  /** Other words for menu commands, as people ask for them. */
  const COMMAND_WORDS = {
    Download: 'save device copy',
    'Full screen mode': 'fullscreen presentation',
    'Dark page colors': 'dark pages night invert',
    'Read this page': 'read aloud speak speech listen',
    'Read to end of document': 'read aloud speak speech listen',
    'Outline panel': 'bookmarks table of contents',
    'Go to page…': 'jump page number',
  };
  /**
   * Menu commands every word is found in, for Find text or tools: Download, Full screen or Go
   * to page found nothing there, though the menus have them. The side panel's own panels
   * (attachments, layers) are offered too.
   */
  function matchingCommands(words) {
    const found = (text) => words.every((word) => word.test(text.toLowerCase()));
    const panel = (id, label, glyph, extra) => {
      const tab = sidebarTabs.querySelector(`[data-tab="${id}"]`);
      return (
        tab &&
        !tab.hidden && {
          label,
          glyph,
          words: extra,
          onSelect: safe(async () => {
            showSidebarTab(id);
            if (editorRoot.classList.contains('hide-pages')) await toggleSidebar(true);
          }),
        }
      );
    };
    const seen = new Set();
    return [
      ...menuCommands([...fileItems(), ...editItems(), ...viewItems(), ...pageItems()]),
      panel('attachments', 'Attachments panel', 'Paperclip', 'attached files paperclip'),
      panel('layers', 'Layers panel', 'Layers', 'optional content'),
    ].filter((command) => {
      if (!command?.onSelect || command.label === 'Find in PDF' || seen.has(command.label))
        return false;
      seen.add(command.label);
      return found(`${command.label} ${command.words || COMMAND_WORDS[command.label] || ''}`);
    });
  }
  /** Whether this PDF allows the tool: every permission it asks for is granted. */
  const allowsTool = (entry) =>
    !entry.permission || [entry.permission].flat().every((permission) => !!access()[permission]);
  /** Run a tool chosen in the find box: a one-step tool runs at once, and a tool that is a
   *  ribbon tab selects the tab that holds its commands. */
  function runCatalogTool(entry) {
    if (entry.run && !entry.sections) return entry.run();
    if (entry.tab) ribbon.select(entry.tab, { expand: true });
  }
  function suggestTools() {
    const query = searchInput.value.trim().toLowerCase();
    // Words are matched from their start, as typed: "rot" finds the tool that rotates pages,
    // not Protect a PDF, which merely contains the letters. Each word is looked for on its own,
    // so "delete page" or "edit text" finds a tool whose words are not side by side.
    const words = query
      .split(/\s+/)
      .map(
        (word) =>
          new RegExp(`(?:^|[^\\p{L}\\p{N}])${word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`, 'u'),
      );
    const matches = query.length < 2 ? [] : matchingTools(words).slice(0, 5);
    const commands =
      query.length < 2 ? [] : matchingCommands(words).slice(0, Math.max(2, 7 - matches.length));
    toolList.replaceChildren(
      ...matches.map((entry, i) =>
        el(
          'button',
          {
            type: 'button',
            class: 'find-tool-item',
            id: `find-tool-option-${i}`,
            role: 'option',
            'aria-selected': 'false',
            'aria-label': `打开工具：${t(entry.label)}`,
            // A tool this PDF does not allow is offered dimmed, so choosing it would not close
            // the find bar and do nothing.
            disabled: !allowsTool(entry),
            onclick: () => {
              closeSearch();
              runCatalogTool(entry);
            },
          },
          toolIcon(entry.icon || entry.id, 18),
          el('span', {}, entry.label),
        ),
      ),
      commands.length
        ? el('div', { class: 'find-tool-heading', 'aria-hidden': 'true' }, 'Commands')
        : null,
      ...commands.map((command, i) =>
        el(
          'button',
          {
            type: 'button',
            class: 'find-tool-item',
            id: `find-tool-option-${matches.length + i}`,
            role: 'option',
            'aria-selected': 'false',
            'aria-label': command.label,
            disabled: !!command.disabled,
            onclick: () => {
              closeSearch();
              command.onSelect();
            },
          },
          icon(command.glyph || 'ChevronRight', 18),
          el('span', {}, command.label),
        ),
      ),
    );
    // The Tools heading stands over tools alone.
    toolSuggestions.querySelector('.find-tool-heading').hidden = !matches.length;
    activateToolOption(-1);
    showToolSuggestions(matches.length + commands.length > 0);
  }
  // Reached with Tab, the suggestions take the arrow keys too; Escape goes back to the words.
  toolList.addEventListener('keydown', (e) => {
    const options = suggestedTools();
    const at = options.indexOf(document.activeElement);
    if (at < 0) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const next = at + (e.key === 'ArrowDown' ? 1 : -1);
      (next < 0 ? searchInput : options[next % options.length]).focus();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      searchInput.focus();
    }
  });
  searchInput.addEventListener('keydown', (e) => {
    if (e.isComposing) return;
    const options = toolSuggestions.hidden ? [] : suggestedTools();
    const active = activeToolOption();
    if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && options.length && !e.altKey) {
      // The arrow keys move through the suggested tools, as in a combobox; the focus stays here.
      e.preventDefault();
      const step = e.key === 'ArrowDown' ? 1 : -1;
      activateToolOption(
        active < 0
          ? step > 0
            ? 0
            : options.length - 1
          : (active + step + options.length) % options.length,
      );
    } else if (e.key === 'Enter' && active >= 0 && !e.shiftKey) {
      e.preventDefault();
      options[active].click();
    } else if (e.key === 'Enter') {
      e.preventDefault();
      jumpMatch(e.shiftKey ? -1 : 1);
    } else if (e.key === 'Escape' && active >= 0) {
      // A first Escape leaves the suggestions, as in a combobox; the next closes the find bar.
      e.preventDefault();
      e.stopPropagation();
      activateToolOption(-1);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      // Escape closes the find bar and nothing else: the window handler would otherwise also
      // leave Crop or Link mode, discard a drawn crop area, or close a markup editor.
      e.stopPropagation();
      closeSearch();
    }
  });
  function closeSearch() {
    searchBar.hidden = true;
    showToolSuggestions(false);
    searchInput.value = '';
    resetSearch();
    workspace.focus();
  }
  const searchBar = el(
    'div',
    { class: 'find-bar', hidden: true },
    icon('Search', 17),
    searchInput,
    searchCount,
    iconButton('Previous match', 'ChevronLeft', () => jumpMatch(-1)),
    iconButton('Next match', 'ChevronRight', () => jumpMatch(1)),
    iconButton('Close search', 'X', closeSearch),
    toolSuggestions,
  );
  const statusPage = el('span');
  const pagesButton = iconButton('Toggle pages panel', 'PanelLeft', () => toggleSidebar(), {
    class: 'rb-tool',
    'aria-controls': 'page-sidebar',
    'aria-expanded': 'true',
  });
  /** The document's name, save state and protection badge, at the right of the tab strip. */
  const docChip = el(
    'div',
    { class: 'rb-doc' },
    el('span', { class: 'rb-doc-icon', 'aria-hidden': 'true' }, appIcon(16, 'PDF Editor')),
    el('h1', { class: 'document-title' }, nameButton),
    saveStatus,
    protectionBadge,
  );
  const ribbonFindButton = iconButton('Find text or tools', 'Search', () => openSearch(), {
    class: 'rb-tool',
  });
  const ribbonSettingsButton = iconButton('Settings', 'Settings2', settings, { class: 'rb-tool' });
  /**
   * The ribbon across the top of the editor: tabs of commands in titled panels, drawn like
   * the 2D workspace's ribbon. Every state is read again whenever refresh() runs.
   */
  const ribbon = createRibbon({
    label: 'PDF tools',
    end: [
      docChip,
      el('span', { class: 'rb-sep', 'aria-hidden': 'true' }),
      pagesButton,
      ribbonFindButton,
      ribbonSettingsButton,
    ],
    onTab: (id) => {
      if (id === 'comment') refreshRedactionMarks().catch(() => {});
    },
    tabs: [
      {
        id: 'home',
        label: 'Home',
        panels: [
          {
            title: 'File',
            items: [
              {
                id: 'save',
                label: 'Save',
                icon: 'Save',
                disabled: () => saving || busy,
                run: () => safe(() => save())(),
              },
              {
                col: [
                  {
                    id: 'open',
                    label: 'Open…',
                    icon: 'FolderOpen',
                    run: () => onOpen?.(),
                  },
                  {
                    id: 'new',
                    label: 'New blank PDF',
                    icon: 'FilePlus2',
                    run: () => onNew?.(),
                  },
                  {
                    id: 'save-as',
                    label: 'Save as…',
                    icon: 'SaveAll',
                    disabled: () => saving || busy,
                    run: () => safe(saveAs)(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'save-copy',
                    label: 'Save a copy…',
                    icon: 'Copy',
                    disabled: () => saving || busy || downloading,
                    run: () => safe(downloadPdf)(),
                  },
                  {
                    id: 'print',
                    label: 'Print…',
                    icon: 'print',
                    disabled: () => busy || !access().print,
                    run: () => pageDialog(printDialog)(),
                  },
                  {
                    id: 'export',
                    label: 'Export a PDF',
                    icon: 'export',
                    menuWidth: 260,
                    menu: () => permissionMenu(exportItems()),
                  },
                ],
              },
            ],
          },
          {
            title: 'Edit a PDF',
            items: [
              {
                id: 'tool-text',
                label: 'Add text',
                icon: 'add-text',
                tool: 'text',
                pressed: () => tool === 'text',
                disabled: () => busy || !access().edit,
                run: () => safe(() => setTool('text'))(),
              },
              {
                id: 'edit-content',
                label: 'Edit text and images',
                icon: 'edit',
                pressed: () => tool === 'select',
                disabled: () => busy,
                run: () => safe(() => setTool('select'))(),
              },
              {
                id: 'add-image',
                label: 'Add image',
                icon: 'add-image',
                disabled: () => busy || !access().edit,
                run: () => safe(insertImage)(),
              },
              {
                col: [
                  {
                    id: 'crop-pages-home',
                    label: 'Crop pages',
                    icon: 'crop',
                    tool: 'crop',
                    pressed: () => tool === 'crop',
                    disabled: () => busy || !access().edit,
                    run: () => pageAction(() => setTool('crop'))(),
                  },
                  {
                    id: 'add-link-home',
                    label: 'Add link',
                    icon: 'link',
                    tool: 'link',
                    pressed: () => tool === 'link',
                    disabled: () => busy || !pdf || !access().annotate,
                    run: () => pageAction(() => setTool('link'))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Tools',
            items: [
              {
                id: 'tool-highlight',
                label: 'Highlight',
                icon: 'Highlighter',
                tool: 'highlight',
                pressed: () => tool === 'highlight' && markupKind.value === 'highlight',
                disabled: () => busy || !access().annotate,
                run: () => safe(() => setMarkup('highlight'))(),
              },
              {
                id: 'tool-ink',
                label: 'Drawing',
                icon: 'Pencil',
                tool: 'ink',
                pressed: () => tool === 'ink',
                disabled: () => busy || !access().edit,
                run: () => safe(() => setTool('ink'))(),
              },
              {
                id: 'tool-shape',
                label: 'Shape',
                icon: 'Square',
                tool: 'shape',
                pressed: () => tool === 'shape',
                disabled: () => busy || !access().edit,
                run: () => safe(() => setTool('shape'))(),
              },
              {
                id: 'tool-note',
                label: 'Note',
                icon: 'StickyNote',
                tool: 'note',
                pressed: () => tool === 'note',
                disabled: () => busy || !access().annotate,
                run: () => safe(() => setTool('note'))(),
              },
              {
                col: [
                  {
                    id: 'tool-hand',
                    label: 'Hand',
                    icon: 'Hand',
                    tool: 'hand',
                    pressed: () => tool === 'hand',
                    disabled: () => busy,
                    run: () => safe(() => setTool('hand'))(),
                  },
                  {
                    id: 'tool-select',
                    label: 'Select',
                    icon: 'MousePointer2',
                    tool: 'select',
                    pressed: () => tool === 'select',
                    disabled: () => busy,
                    run: () => safe(() => setTool('select'))(),
                  },
                  {
                    id: 'tool-textbox-home',
                    label: 'Add text comment',
                    icon: 'comment',
                    tool: 'textbox',
                    pressed: () => tool === 'textbox',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setTool('textbox'))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Recognize',
            items: [
              {
                id: 'dimension-recognize',
                label: 'Recognize dimensions',
                icon: 'ocr',
                disabled: () => busy || !pdf,
                run: () => pageDialog(recognizeDimensionsDialog)(),
              },
            ],
          },
          {
            title: 'Edit',
            items: [
              {
                id: 'undo',
                label: 'Undo',
                icon: 'Undo2',
                run: (_event, button) => {
                  if (!stepOff(button)) safe(() => history('undo'))();
                },
              },
              {
                id: 'redo',
                label: 'Redo',
                icon: 'Redo2',
                run: (_event, button) => {
                  if (!stepOff(button)) safe(() => history('redo'))();
                },
              },
              {
                col: [
                  {
                    id: 'select-all',
                    label: 'Select all text',
                    icon: 'Type',
                    disabled: () => !pageReady || !textContainer.firstChild,
                    run: () => {
                      selectPageText();
                      workspace.focus({ preventScroll: true });
                    },
                  },
                  {
                    id: 'goto',
                    label: 'Go to page…',
                    icon: 'Hash',
                    disabled: () => !pdf || pdf.numPages < 2 || busy,
                    run: () => safe(goToPage)(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'comment',
        label: 'Comment',
        panels: [
          {
            title: 'Comment',
            items: [
              {
                id: 'comment-note',
                label: 'Sticky note',
                icon: 'StickyNote',
                tool: 'note',
                pressed: () => tool === 'note',
                disabled: () => busy || !access().annotate,
                run: () => safe(() => setTool('note'))(),
              },
              {
                id: 'comment-highlight',
                label: 'Highlight text',
                icon: 'Highlighter',
                pressed: () => tool === 'highlight' && markupKind.value === 'highlight',
                disabled: () => busy || !access().annotate,
                run: () => safe(() => setMarkup('highlight'))(),
              },
              {
                id: 'comment-pencil',
                label: 'Pencil',
                icon: 'Pencil',
                tool: 'pencil',
                pressed: () => tool === 'pencil',
                disabled: () => busy || !access().annotate,
                run: () => safe(() => setTool('pencil'))(),
              },
              {
                col: [
                  {
                    id: 'comment-underline',
                    label: 'Underline text',
                    icon: 'Underline',
                    pressed: () => tool === 'highlight' && markupKind.value === 'underline',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setMarkup('underline'))(),
                  },
                  {
                    id: 'comment-strike',
                    label: 'Strike through text',
                    icon: 'Strikethrough',
                    pressed: () => tool === 'highlight' && markupKind.value === 'strikeout',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setMarkup('strikeout'))(),
                  },
                  {
                    id: 'comment-textbox',
                    label: 'Add text comment',
                    icon: 'add-text',
                    tool: 'textbox',
                    pressed: () => tool === 'textbox',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setTool('textbox'))(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'comment-callout',
                    label: 'Callout',
                    icon: 'MessageSquareText',
                    tool: 'callout',
                    pressed: () => tool === 'callout',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setTool('callout'))(),
                  },
                  {
                    id: 'comment-shapes',
                    label: 'Shapes',
                    icon: 'Square',
                    tool: 'cshape',
                    pressed: () => tool === 'cshape',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setTool('cshape'))(),
                  },
                  {
                    id: 'comment-stamp',
                    label: 'Add stamp…',
                    icon: 'stamp',
                    disabled: () => busy || !access().edit,
                    run: () => safe(insertStamp)(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Share comments',
            items: [
              {
                id: 'comments-export',
                label: 'Export comments (XFDF)',
                icon: 'Download',
                disabled: () => busy || !pdf,
                run: () => safe(() => exportComments('xfdf'))(),
              },
              {
                id: 'comments-summary',
                label: 'Comment summary',
                icon: 'FileText',
                disabled: () => busy || !pdf,
                run: () => safe(() => exportComments('summary'))(),
              },
              {
                col: [
                  {
                    id: 'comments-import',
                    label: 'Import comments…',
                    icon: 'Upload',
                    disabled: () => busy || !pdf || !access().annotate,
                    run: () => importComments(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Measure',
            items: [
              {
                id: 'measure-distance',
                label: 'Distance',
                icon: 'measure',
                tool: 'measure',
                pressed: () => tool === 'measure' && measureMode.value === 'distance',
                disabled: () => busy || !pdf || !access().annotate,
                run: () =>
                  safe(async () => {
                    measureMode.value = 'distance';
                    measurePath = [];
                    await setTool('measure');
                  })(),
              },
              {
                id: 'measure-perimeter',
                label: 'Perimeter',
                icon: 'measure',
                tool: 'measure',
                pressed: () => tool === 'measure' && measureMode.value === 'perimeter',
                disabled: () => busy || !pdf || !access().annotate,
                run: () =>
                  safe(async () => {
                    measureMode.value = 'perimeter';
                    measurePath = [];
                    await setTool('measure');
                  })(),
              },
              {
                id: 'measure-area',
                label: '面积',
                icon: 'measure',
                tool: 'measure',
                pressed: () => tool === 'measure' && measureMode.value === 'area',
                disabled: () => busy || !pdf || !access().annotate,
                run: () =>
                  safe(async () => {
                    measureMode.value = 'area';
                    measurePath = [];
                    await setTool('measure');
                  })(),
              },
            ],
          },
          {
            title: 'Redact',
            items: [
              {
                id: 'redact-mark',
                label: 'Redact text and images',
                icon: 'redact',
                pressed: () => redacting(),
                disabled: () => busy || !pdf || !access().edit,
                run: () => safe(() => setMarkup('redact'))(),
              },
              {
                id: 'redact-apply',
                label: 'Apply redactions…',
                icon: 'redact',
                disabled: () => busy || !pdf || !redactionMarks.length || !access().edit,
                run: () => pageDialog(applyRedactionsDialog)(),
              },
              {
                col: [
                  {
                    id: 'redact-find',
                    label: 'Find text and redact…',
                    icon: 'Search',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => pageDialog(findRedactDialog)(),
                  },
                  {
                    id: 'redact-pages',
                    label: 'Redact pages…',
                    icon: 'Files',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => pageDialog(redactPagesDialog)(),
                  },
                  {
                    id: 'redact-props',
                    label: 'Redaction properties…',
                    icon: 'Settings2',
                    run: () => redactionPropertiesDialog(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'redact-sanitize',
                    label: 'Remove hidden information…',
                    icon: 'Shrink',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => pageDialog(sanitizeDialog)(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'insert',
        label: 'Insert',
        panels: [
          {
            title: 'Content',
            items: [
              {
                id: 'insert-text',
                label: 'Add text',
                icon: 'add-text',
                tool: 'text',
                pressed: () => tool === 'text',
                disabled: () => busy || !access().edit,
                run: () => safe(() => setTool('text'))(),
              },
              {
                id: 'insert-image',
                label: 'Add image',
                icon: 'add-image',
                disabled: () => busy || !access().edit,
                run: () => safe(insertImage)(),
              },
              {
                id: 'insert-signature',
                label: 'Add signature…',
                icon: 'fill-sign',
                disabled: () => busy || !access().edit,
                run: () => safe(insertSignature)(),
              },
              {
                col: [
                  {
                    id: 'insert-stamp',
                    label: 'Add stamp…',
                    icon: 'stamp',
                    disabled: () => busy || !access().edit,
                    run: () => safe(insertStamp)(),
                  },
                  {
                    id: 'insert-link',
                    label: 'Add link',
                    icon: 'link',
                    tool: 'link',
                    pressed: () => tool === 'link',
                    disabled: () => busy || !pdf || !access().annotate,
                    run: () => pageAction(() => setTool('link'))(),
                  },
                  {
                    id: 'insert-note',
                    label: 'Note',
                    icon: 'StickyNote',
                    tool: 'note',
                    pressed: () => tool === 'note',
                    disabled: () => busy || !access().annotate,
                    run: () => safe(() => setTool('note'))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Page design',
            items: [
              {
                id: 'page-header-footer',
                label: 'Header and footer…',
                icon: 'header-footer',
                disabled: () => busy || !pdf || !access().edit,
                run: () => pageDialog(headerFooterDialog)(),
              },
              {
                id: 'page-watermark',
                label: 'Watermark…',
                icon: 'watermark',
                disabled: () => busy || !pdf || !access().edit,
                run: () => pageDialog(watermarkDialog)(),
              },
              {
                id: 'page-numbers',
                label: 'Page numbers…',
                icon: 'page-numbers',
                disabled: () => busy || !pdf || !access().edit,
                run: () => pageDialog(pageNumbersDialog)(),
              },
              {
                col: [
                  {
                    id: 'page-bates',
                    label: 'Bates numbering…',
                    icon: 'bates',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => pageDialog((version) => headerFooterDialog(version, { bates: true }))(),
                  },
                  {
                    id: 'page-remove-hf',
                    label: 'Remove headers and footers',
                    icon: 'Minus',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => removeMarks(['Header', 'Footer']))(),
                  },
                  {
                    id: 'page-remove-wm',
                    label: 'Remove watermarks',
                    icon: 'Droplets',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => removeMarks(['Watermark']))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Pages',
            items: [
              {
                id: 'page-blank',
                label: 'Insert blank page after',
                icon: 'FilePlus2',
                disabled: () => busy || !pdf || !access().assemble,
                run: () =>
                  pageAction(() =>
                    mutate(
                      (doc) => {
                        insertBlankPage(doc, pageIndex);
                        afterInsert(pageIndex);
                      },
                      null,
                      'assemble',
                    ),
                  )(),
              },
              {
                id: 'page-insert',
                label: 'Insert pages from PDF…',
                icon: 'insert-pages',
                disabled: () => busy || !pdf || !access().assemble,
                run: () => pageDialog((version) => mergeDialog(pageIndex, version))(),
              },
              {
                id: 'page-duplicate',
                label: 'Duplicate page',
                icon: 'Copy',
                disabled: () => busy || !pdf || !access().assemble,
                run: () =>
                  pageAction(() =>
                    mutate(
                      async (doc) => {
                        await duplicatePage(doc, pageIndex);
                        afterInsert(pageIndex);
                      },
                      'Page duplicated.',
                      'assemble',
                    ),
                  )(),
              },
              {
                col: [
                  {
                    id: 'page-pictures',
                    label: 'Insert pictures as pages…',
                    icon: 'Images',
                    disabled: () => busy || !pdf || !access().assemble,
                    run: () => pageAction(() => insertPicturePages(pageIndex))(),
                  },
                  {
                    id: 'page-extract',
                    label: 'Extract pages…',
                    icon: 'FileOutput',
                    disabled: () => busy || !pdf || !access().copy,
                    run: () => pageDialog(extractDialog)(),
                  },
                  {
                    id: 'page-combine',
                    label: 'Combine files',
                    icon: 'combine',
                    run: () =>
                      onOpenBytes
                        ? pageDialog(combineDialog)()
                        : pageDialog((version) => mergeDialog(pageIndex, version))(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'page',
        label: 'Page',
        panels: [
          {
            title: 'Organize',
            items: [
              {
                col: [
                  {
                    id: 'organize-insert',
                    label: 'Insert',
                    icon: 'FilePlus2',
                    disabled: () => busy || !pdf || !access().assemble,
                    menu: () => {
                      const after = chosenAfter();
                      return [
                        { header: `After page ${after + 1}` },
                        {
                          label: 'Blank page',
                          icon: 'FilePlus2',
                          onSelect: () => pageAction(() => organizeActions.insertBlank(after))(),
                        },
                        {
                          label: 'From PDF file…',
                          icon: 'Plus',
                          onSelect: () => organizeActions.insertFile(after),
                        },
                        {
                          label: 'Pictures…',
                          icon: 'Images',
                          onSelect: () => organizeActions.insertPictures(after),
                        },
                      ];
                    },
                  },
                  {
                    id: 'organize-duplicate',
                    label: 'Duplicate pages',
                    icon: 'Copy',
                    disabled: () => busy || !pdf || !access().assemble,
                    run: () => pageAction(() => organizeActions.duplicate(chosenPages()))(),
                  },
                  {
                    id: 'organize-extract',
                    label: 'Extract pages',
                    icon: 'Scissors',
                    disabled: () => busy || !pdf || !access().copy,
                    run: () => pageAction(() => organizeActions.extract(chosenPages()))(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'rotate-cw',
                    label: 'Rotate clockwise',
                    icon: 'RotateCw',
                    disabled: () => busy || !pdf || !access().assemble,
                    run: () => pageAction(() => organizeActions.rotate(chosenPages(), 90))(),
                  },
                  {
                    id: 'rotate-ccw',
                    label: 'Rotate counterclockwise',
                    icon: 'RotateCcw',
                    disabled: () => busy || !pdf || !access().assemble,
                    run: () => pageAction(() => organizeActions.rotate(chosenPages(), -90))(),
                  },
                  {
                    id: 'delete-page',
                    label: 'Delete pages',
                    icon: 'Trash2',
                    danger: true,
                    disabled: () =>
                      busy || !pdf || !access().assemble || !canDeleteChosen(),
                    run: () => pageDialog(() => organizeActions.remove(chosenPages()))(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'move-earlier',
                    label: 'Move pages earlier',
                    icon: 'ArrowUp',
                    disabled: () => busy || !pdf || !access().assemble || !canMoveChosen(-1),
                    run: () => pageAction(() => moveChosen(-1))(),
                  },
                  {
                    id: 'move-later',
                    label: 'Move pages later',
                    icon: 'ArrowDown',
                    disabled: () => busy || !pdf || !access().assemble || !canMoveChosen(1),
                    run: () => pageAction(() => moveChosen(1))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'All pages',
            items: [
              {
                id: 'rotate-all-cw',
                label: 'Rotate all pages clockwise',
                icon: 'rotate',
                disabled: () => busy || !pdf || !access().assemble,
                run: () =>
                  pageAction(() => mutate((doc) => rotateAllPages(doc), null, 'assemble'))(),
              },
              {
                id: 'rotate-all-ccw',
                label: 'Rotate all pages counterclockwise',
                icon: 'RotateCcw',
                disabled: () => busy || !pdf || !access().assemble,
                run: () =>
                  pageAction(() =>
                    mutate((doc) => rotateAllPages(doc, -90), null, 'assemble'),
                  )(),
              },
            ],
          },
          {
            title: 'Crop & bookmark',
            items: [
              {
                id: 'crop-pages',
                label: 'Crop pages',
                icon: 'crop',
                tool: 'crop',
                pressed: () => tool === 'crop',
                disabled: () => busy || !access().edit,
                run: () => pageAction(() => setTool('crop'))(),
              },
              {
                id: 'remove-crop',
                label: 'Remove crop',
                icon: 'Expand',
                disabled: () => busy || !pdf || !access().edit,
                run: () =>
                  pageAction(async () => {
                    // Stays null when the edit was declined (a signed PDF asks first).
                    let changed = null;
                    await mutate(
                      (doc) => (changed = resetCrop(doc, [pageIndex])),
                      'The full page is shown again.',
                    );
                    if (changed === false && !destroyed) toast('This page is not cropped.');
                  })(),
              },
              {
                id: 'add-bookmark',
                label: 'Add bookmark for this page…',
                icon: 'Bookmark',
                disabled: () => busy || !pdf || !access().assemble,
                run: () =>
                  pageDialog(async () => {
                    const title = await promptText(
                      'Add bookmark',
                      'Bookmark name',
                      `Page ${pageIndex + 1}`,
                    );
                    if (title == null || destroyed) return;
                    let added = false;
                    await mutate(
                      (doc) => {
                        addBookmark(doc, { title, pageIndex });
                        added = true;
                      },
                      'Bookmark added. Find it in the Outline tab.',
                      'assemble',
                    );
                    if (!added || destroyed || editorRoot.classList.contains('hide-pages')) return;
                    showSidebarTab('outline');
                    const tab = sidebarTabs.querySelector('[data-tab="outline"]');
                    tab.hidden = false;
                  })(),
              },
              {
                col: [
                  {
                    id: 'page-download-image',
                    label: 'Download page as image',
                    icon: 'ImageDown',
                    disabled: () => busy || !pdf || !access().copy,
                    run: () => pageAction(() => downloadPageImage(pageIndex))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Process',
            items: [
              {
                id: 'compress-pdf',
                label: 'Compress a PDF',
                icon: 'compress',
                disabled: () => busy || !pdf || !access().edit,
                run: () => pageDialog(reduceSizeDialog)(),
              },
              {
                id: 'compare-files',
                label: 'Compare files',
                icon: 'compare',
                disabled: () => busy,
                run: () => pageDialog(compareDialog)(),
              },
              {
                col: [
                  {
                    id: 'split-pdf',
                    label: 'Split a PDF',
                    icon: 'split',
                    disabled: () => busy || !pdf || pdf.numPages < 2 || !access().copy,
                    run: () => pageDialog(splitDialog)(),
                  },
                  {
                    id: 'batch-process',
                    label: 'Batch process',
                    icon: 'batch',
                    disabled: () => busy,
                    run: () => pageDialog(batchDialog)(),
                  },
                  {
                    id: 'doc-details',
                    label: 'Document details…',
                    icon: 'Info',
                    disabled: () => busy || !pdf,
                    run: () => pageDialog(detailsDialog)(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'view',
        label: 'View',
        panels: [
          {
            title: 'Zoom',
            items: [
              {
                id: 'zoom-in',
                label: 'Zoom in',
                icon: 'ZoomIn',
                run: (_event, button) => {
                  if (!stepOff(button)) safe(() => setZoom(zoomStep(1)))();
                },
              },
              {
                id: 'zoom-out',
                label: 'Zoom out',
                icon: 'ZoomOut',
                run: (_event, button) => {
                  if (!stepOff(button)) safe(() => setZoom(zoomStep(-1)))();
                },
              },
              {
                col: [
                  {
                    id: 'fit-width',
                    label: 'Fit width',
                    icon: 'MoveHorizontal',
                    pressed: () => scaleMode === 'fit',
                    run: () => safe(() => setZoom('fit'))(),
                  },
                  {
                    id: 'fit-page',
                    label: 'Fit page',
                    icon: 'Maximize',
                    pressed: () => scaleMode === 'page',
                    run: () => safe(() => setZoom('page'))(),
                  },
                  {
                    id: 'actual-size',
                    label: 'Actual size',
                    icon: 'Expand',
                    pressed: () => scaleMode === '1',
                    run: () => safe(() => setZoom('1'))(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Page display',
            items: [
              {
                col: [
                  {
                    id: 'display-continuous',
                    label: 'Scrolling',
                    icon: 'MoveHorizontal',
                    pressed: () => stack.continuous && !stack.twoUp,
                    run: () => setPageDisplay('continuous'),
                  },
                  {
                    id: 'display-single',
                    label: 'Single page',
                    icon: 'FileText',
                    pressed: () => !stack.continuous && !stack.twoUp,
                    run: () => setPageDisplay('single'),
                  },
                  {
                    id: 'display-two-continuous',
                    label: 'Two-page scrolling',
                    icon: 'Files',
                    pressed: () => stack.continuous && stack.twoUp,
                    run: () => setPageDisplay('two-continuous'),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'display-two',
                    label: 'Two-page',
                    icon: 'LayoutGrid',
                    pressed: () => !stack.continuous && stack.twoUp,
                    run: () => setPageDisplay('two'),
                  },
                  {
                    id: 'show-cover',
                    label: 'Show cover page',
                    icon: 'BookOpen',
                    pressed: () => stack.cover,
                    disabled: () => !stack.twoUp,
                    run: () => setCoverPage(!stack.cover),
                  },
                ],
              },
            ],
          },
          {
            title: 'Show',
            items: [
              {
                id: 'read-mode',
                label: 'Read mode',
                icon: 'BookOpen',
                pressed: () => viewing(),
                run: () => setReadMode(!viewing()),
              },
              {
                id: 'fullscreen',
                label: 'Full screen mode',
                icon: 'Maximize',
                disabled: () => !document.fullscreenEnabled,
                run: () => toggleFullScreen(),
              },
              {
                id: 'dark-pages',
                label: 'Dark page colors',
                icon: 'Moon',
                pressed: () => darkPages,
                run: () => safe(() => setDarkPages(!darkPages))(),
              },
              {
                col: [
                  {
                    id: 'pages-panel',
                    label: 'Pages panel',
                    icon: 'PanelLeft',
                    pressed: () =>
                      !editorRoot.classList.contains('hide-pages') && sidebarTab === 'pages',
                    run: () =>
                      safe(async () => {
                        const shown = !editorRoot.classList.contains('hide-pages');
                        if (shown && sidebarTab === 'pages') return toggleSidebar(false);
                        showSidebarTab('pages');
                        if (!shown) await toggleSidebar(true);
                      })(),
                  },
                  {
                    id: 'outline-panel',
                    label: 'Outline panel',
                    icon: 'ListTree',
                    pressed: () =>
                      !editorRoot.classList.contains('hide-pages') && sidebarTab === 'outline',
                    disabled: () => !outline.hasItems,
                    run: () =>
                      safe(async () => {
                        const shown = !editorRoot.classList.contains('hide-pages');
                        if (shown && sidebarTab === 'outline') return toggleSidebar(false);
                        showSidebarTab('outline');
                        if (!shown) await toggleSidebar(true);
                      })(),
                  },
                  {
                    id: 'comments-panel',
                    label: 'Comments panel',
                    icon: 'MessageSquareText',
                    pressed: () =>
                      !editorRoot.classList.contains('hide-pages') && sidebarTab === 'comments',
                    run: () =>
                      safe(async () => {
                        const shown = !editorRoot.classList.contains('hide-pages');
                        if (shown && sidebarTab === 'comments') return toggleSidebar(false);
                        showSidebarTab('comments');
                        if (!shown) await toggleSidebar(true);
                      })(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'read-aloud',
                    label: 'Read out loud',
                    icon: 'Volume2',
                    menu: () => readingItems(),
                  },
                  {
                    id: 'appearance',
                    label: 'Appearance and account…',
                    icon: 'Settings2',
                    run: () => settings(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'forms',
        label: 'Forms',
        panels: [
          {
            title: 'Fill & Sign',
            items: [
              {
                id: 'fill-forms',
                label: 'Fill in form fields…',
                icon: 'form',
                disabled: () => busy || !access().fill,
                run: () => safe(formDialog)(),
              },
              {
                id: 'fill-signature',
                label: 'Add signature…',
                icon: 'fill-sign',
                disabled: () => busy || !access().edit,
                run: () => safe(insertSignature)(),
              },
              {
                id: 'fill-text',
                label: 'Add text',
                icon: 'add-text',
                tool: 'text',
                pressed: () => tool === 'text',
                disabled: () => busy || !access().edit,
                run: () => safe(() => setTool('text'))(),
              },
              {
                col: [
                  {
                    id: 'fill-check',
                    label: 'Check mark or cross',
                    icon: 'Check',
                    pressed: () =>
                      tool === 'shape' && ['check', 'cross'].includes(shapeSelect.value),
                    disabled: () => busy || !access().edit,
                    run: () =>
                      safe(async () => {
                        if (!['check', 'cross'].includes(shapeSelect.value))
                          shapeSelect.value = 'check';
                        await setTool('shape');
                      })(),
                  },
                ],
              },
            ],
          },
          {
            title: 'Prepare a form',
            items: [
              ...(() => {
                const type = (kind) => ({
                  tool: 'field',
                  pressed: () => tool === 'field' && fieldType === kind,
                  disabled: () => busy || !pdf || !access().edit,
                  run: () =>
                    safe(async () => {
                      fieldType = kind;
                      await setTool('field');
                    })(),
                });
                return [
                  {
                    id: 'field-text',
                    label: 'Text field',
                    icon: 'Type',
                    ...type('text'),
                  },
                  {
                    id: 'field-checkbox',
                    label: 'Check box',
                    icon: 'Check',
                    ...type('checkbox'),
                  },
                  {
                    id: 'field-radio',
                    label: 'Radio button',
                    icon: 'Circle',
                    ...type('radio'),
                  },
                  {
                    id: 'field-dropdown',
                    label: 'Dropdown',
                    icon: 'ChevronDown',
                    ...type('dropdown'),
                  },
                  {
                    id: 'field-listbox',
                    label: 'List box',
                    icon: 'ListTree',
                    ...type('listbox'),
                  },
                  {
                    id: 'field-date',
                    label: 'Date field',
                    icon: 'Hash',
                    ...type('date'),
                  },
                  {
                    id: 'field-button',
                    label: 'Button',
                    icon: 'Square',
                    ...type('button'),
                  },
                  {
                    id: 'field-signature',
                    label: 'Signature field',
                    icon: 'Signature',
                    ...type('signature'),
                  },
                ];
              })(),
              {
                col: [
                  {
                    id: 'detect-fields',
                    label: 'Detect form fields…',
                    icon: 'Search',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => pageDialog(detectFieldsDialog)(),
                  },
                  {
                    id: 'tab-rows',
                    label: 'Tab order: by rows',
                    icon: 'ListChecks',
                    disabled: () => busy || !pdf || !formFields.length || !access().edit,
                    run: () => safe(() => orderFieldTabs('row'))(),
                  },
                  {
                    id: 'tab-cols',
                    label: 'Tab order: by columns',
                    icon: 'ListChecks',
                    disabled: () => busy || !pdf || !formFields.length || !access().edit,
                    run: () => safe(() => orderFieldTabs('column'))(),
                  },
                ],
              },
            ],
          },
        ],
      },
      {
        id: 'protect',
        label: 'Protect',
        panels: [
          {
            title: 'Password',
            items: [
              {
                id: 'protect-password',
                label: () => (protection ? 'Change password…' : 'Protect with password…'),
                icon: 'protect',
                disabled: () => busy,
                run: () => safe(securityDialog)(),
              },
              {
                id: 'remove-password',
                label: 'Remove password',
                icon: 'LockOpen',
                hidden: () => !protection,
                disabled: () => busy,
                run: () =>
                  safe(async () => {
                    if (access().owner || (await unlockOwner())) await setProtection(null);
                  })(),
              },
              {
                col: [
                  {
                    id: 'flatten',
                    label: 'Flatten…',
                    icon: 'flatten',
                    disabled: () => busy || !pdf || !(access().edit && access().annotate),
                    run: () => pageDialog(flattenDialog)(),
                  },
                  {
                    id: 'protect-details',
                    label: 'Document details…',
                    icon: 'Info',
                    disabled: () => busy || !pdf,
                    run: () => pageDialog(detailsDialog)(),
                  },
                ],
              },
            ],
          },
          {
            title: 'PDF standards',
            items: [
              {
                id: 'check-pdfa',
                label: 'Check compliance…',
                icon: 'standards',
                disabled: () => busy || !pdf,
                run: () => pageDialog(() => pdfaDialog('check'))(),
              },
              {
                id: 'convert-pdfa',
                label: 'Save as PDF/A…',
                icon: 'standards',
                disabled: () => busy || !pdf || !access().edit,
                run: () => pageDialog(() => pdfaDialog('convert'))(),
              },
            ],
          },
          {
            title: 'Accessibility',
            items: [
              {
                id: 'a11y-check',
                label: 'Accessibility check',
                icon: 'accessibility',
                disabled: () => busy || !pdf,
                run: () => safe(() => runAccessibilityCheck())(),
              },
              {
                id: 'a11y-tags',
                label: 'Autotag document',
                icon: 'Check',
                disabled: () => busy || !pdf || !access().edit,
                run: () => safe(() => fixAccessibility('tags'))(),
              },
              {
                col: [
                  {
                    id: 'a11y-title',
                    label: 'Set the document title…',
                    icon: 'Type',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('title'))(),
                  },
                  {
                    id: 'a11y-language',
                    label: 'Set the document language…',
                    icon: 'BookOpen',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('language'))(),
                  },
                  {
                    id: 'a11y-alt-text',
                    label: 'Add alternate text…',
                    icon: 'Image',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('alt-text'))(),
                  },
                ],
              },
              {
                col: [
                  {
                    id: 'a11y-field-desc',
                    label: 'Describe form fields…',
                    icon: 'ListChecks',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('field-descriptions'))(),
                  },
                  {
                    id: 'a11y-tab-order',
                    label: 'Set tab order',
                    icon: 'ListTree',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('tab-order'))(),
                  },
                  {
                    id: 'a11y-bookmarks',
                    label: 'Add bookmarks from headings',
                    icon: 'Bookmark',
                    disabled: () => busy || !pdf || !access().edit,
                    run: () => safe(() => fixAccessibility('bookmarks'))(),
                  },
                ],
              },
            ],
          },
        ],
      },
    ],
  });
  const undoButton = ribbon.button('undo');
  const redoButton = ribbon.button('redo');
  // Discard a pending object edit before a pointer click can blur its numeric
  // field and turn that draft into an unintended PDF transaction.
  undoButton.addEventListener('pointerdown', (e) => {
    if (e.button === 0 && pageImages.dirty) e.preventDefault();
    if (e.button === 0) holdNudges();
  });
  redoButton.addEventListener('pointerdown', (e) => {
    if (e.button === 0) holdNudges();
  });
  const editButton = button(
    'Edit',
    'Pencil',
    safe(async () => {
      await setReadMode(false);
      if (!destroyed && !viewing()) workspace.focus({ preventScroll: true });
    }),
    'btn primary viewer-edit',
    { title: 'Edit PDF', 'aria-label': 'Edit PDF' },
  );
  const recognizeButton = button(
    'Recognize dimensions',
    toolIcon('ocr', 18),
    () => {
      pageDialog(recognizeDimensionsDialog)();
    },
    'btn viewer-recognize',
    { title: 'Recognize dimensions', 'aria-label': 'Recognize dimensions' },
  );
  const viewerActions = el('div', { class: 'viewer-actions' }, recognizeButton, editButton);
  const editorRoot = el(
    'div',
    {
      class: ['editor', darkPages ? 'dark-pages' : '', viewOnly ? 'read-mode' : '']
        .filter(Boolean)
        .join(' '),
      'data-tool': tool,
    },
    // One banner over the page: the ribbon across the top and the find bar beneath it. Kept
    // together so no control sits outside a landmark for anyone browsing by region.
    el('header', { class: 'editor-header' }, ribbon.root, pageForms.error),
    el(
      'main',
      { id: 'main', class: 'editor-main', tabindex: '-1' },
      // The panel's tabs come first in the keyboard order, so a tab leads straight into its panel.
      sidebar,
      properties.root,
      el(
        'div',
        { class: 'document-area' },
        el('div', { class: 'contextbar' }, hint, toolOptions),
        searchBar,
        missingFontsBar,
        standardsBar,
        el(
          'div',
          { class: 'document-view' },
          workspace,
          viewerActions,
          el(
            'div',
            { class: 'page-controls statusbar' },
            el('div', { class: 'page-navigation' }, prevButton, pageInput, pageTotal, nextButton),
            el(
              'div',
              { class: 'zoom-controls', role: 'group', 'aria-label': 'Zoom controls' },
              zoomOutButton,
              zoomSelect,
              zoomInButton,
            ),
          ),
        ),
      ),
      accessibleText,
    ),
  );
  /** Reading mode is the pure viewing page: hides the tools and makes pages read-only. */
  const viewing = () => editorRoot.classList.contains('read-mode');
  ribbon.refresh();
  root.replaceChildren(editorRoot);
  const printNotice = el('p', { class: 'print-permissions-message' });
  document.body.append(printNotice);
  const restrictCopy = (event) => {
    if (
      access().copy ||
      destroyed ||
      event.target === searchInput ||
      ['owner-password', 'unlock-password'].includes(event.target?.id) ||
      // The app's own drag sources (Organize pages' tiles) move pages; they carry no content.
      (event.type === 'dragstart' && event.target.closest?.('[draggable="true"]'))
    )
      return;
    event.preventDefault();
    if (event.type !== 'dragstart')
      toast('Copying is not allowed by this PDF’s permissions.', { error: true });
  };
  document.addEventListener('copy', restrictCopy);
  document.addEventListener('cut', restrictCopy);
  document.addEventListener('dragstart', restrictCopy);
  editorRoot.addEventListener('contextmenu', (event) => {
    if (!access().copy && event.target.matches('canvas, img')) event.preventDefault();
  });
  // A draft of right-to-left text is edited in reading order; the PDF draws it in visual order.
  const drawnText = (edit, text) => (edit.direction ? reorderText(text, edit.direction) : text);
  const drawnSegments = (edit, segments) =>
    edit.direction && segments ? reorderSegments(segments, edit.direction) : segments;
  function pendingTextEdit() {
    return Boolean(
      textEdit &&
      (textEdit.positionControl?.pending ||
        textEdit.widthControl?.pending ||
        textEdit.sizeControl?.pending ||
        drawnText(textEdit, textEdit.input.value) !== (textEdit.run?.text || '') ||
        (textEdit.run?.parts &&
          JSON.stringify(drawnSegments(textEdit, textEdit.input.segments())) !==
            JSON.stringify(textEdit.run.segments)) ||
        (textEdit.run &&
          (styleChanged(textEdit) ||
            decorationChanged(textEdit) ||
            Math.abs(textEdit.size - textEdit.run.state.size) > 1e-8 ||
            textEdit.hex !== textColor(textEdit.run) ||
            Math.abs((textEdit.width || 0) - (textEdit.originalWidth || 0)) > 1e-8 ||
            textEdit.offset.some((n) => Math.abs(n) > 1e-8)))),
    );
  }
  // Rewriting text that has not changed still replaces it, and Chrome then closes the typing
  // step of an open text draft: Undo there took back one character at a time.
  const setText = (node, text) => {
    if (node.textContent !== text) node.textContent = text;
  };
  function updateStatus() {
    syncTextTouch();
    if (destroyed) return;
    // A brief refresh must still block duplicate actions, without flashing every control
    // gray. Keep each button's resting appearance until the new page is ready; buttons
    // already unavailable (such as Redo with no history) retain their disabled appearance.
    const refreshing = !initializing && (busy || !pageReady);
    if (refreshing !== editorRoot.classList.contains('refreshing')) {
      editorRoot
        .querySelectorAll(
          '.editor-header button, .statusbar button, .sidebar-tab, .sidebar-head button',
        )
        .forEach((button) => {
          button.classList.toggle(
            'busy-enabled',
            refreshing && !button.disabled && button.getAttribute('aria-disabled') !== 'true',
          );
        });
      editorRoot.classList.toggle('refreshing', refreshing);
    }
    ribbon.refresh();
    textTargets.querySelectorAll('button').forEach((button) => {
      button.disabled = busy || !pageReady;
    });
    setStepOff(zoomInButton, busy || !pdf || zoom >= ZOOM_LEVELS.at(-1) - 1e-9);
    setStepOff(zoomOutButton, busy || !pdf || zoom <= ZOOM_LEVELS[0] + 1e-9);
    recognizeButton.disabled = busy || !pdf;
    setText(nameButton.querySelector('span'), name.replace(/\.pdf$/i, ''));
    nameButton.setAttribute('aria-label', t(`Rename ${name}`));
    // The name is clipped on narrow screens, so the tooltip carries it in full.
    nameButton.title = name;
    pageForms.setBusy(busy || !pageReady, { locked: !access().fill });
    pageImages.setBusy(busy || !pageReady || !access().edit);
    const pendingText =
      pendingTextEdit() || pendingNoteEdit() || pageForms.draft.dirty || pageImages.dirty;
    const unsaved = session.dirty || pendingText || protectionDirty;
    const undoOff = busy || (!session.past.length && !pendingText && !pageForms.draft.past.length);
    const redoOff =
      busy ||
      pendingTextEdit() ||
      pendingNoteEdit() ||
      pageImages.dirty ||
      (!pageForms.draft.future.length && (pageForms.draft.dirty || !session.future.length));
    const title = `${unsaved ? '* ' : ''}${shownTitle || name} · ${t('PDF Editor')}`;
    if (document.title !== title) document.title = title;
    // The host window shows the file, marked while it has unsaved changes;
    // its title bar undo and redo buttons follow the same state. A document with no
    // file and no name of its own sends none, so the host names it in its own language.
    const hostName = !path && name === UNTITLED_NAME ? '' : name;
    hostTitle(hostName, unsaved, !undoOff, !redoOff);
    const readOnlyView = viewing();
    if (reportedViewing !== readOnlyView) {
      reportedViewing = readOnlyView;
      hostViewMode(readOnlyView);
    }
    protectionBadge.hidden = !protection;
    if (tool === 'select' && !access().owner)
      setText(
        hint,
        t('This PDF has document permissions. Select Protected to view them or unlock editing.'),
      );
    protectionBadge.disabled = busy;
    protectionBadge.title = t(
      access().owner
        ? 'Protected. Change or remove the password and restrictions.'
        : 'View permissions or unlock editing with the permissions password.',
    );
    document.body.classList.toggle('pdf-restricted-print', !access().printHighQuality);
    setText(
      printNotice,
      t(
        access().print
          ? 'Use File → Print in PDF Editor to print this document at its allowed resolution.'
          : 'Printing is not allowed by this PDF’s permissions.',
      ),
    );
    setText(
      saveStatus,
      activity
        ? t(activity)
        : saving
          ? t('Saving…')
          : initializing
            ? t('Opening PDF…')
            : unsaved
              ? t('Unsaved changes')
              : path
                ? t('Saved')
                : t('Not saved yet'),
    );
    saveStatus.title = saveStatus.textContent;
    nameButton.disabled = busy || saving;
    centerButton.disabled = busy || !pageReady;
    highlightButton.disabled = busy || !pageReady || !(highlightSelection || highlightCaptureTimer);
    const markupDisabled = busy || !pageReady || !access().annotate;
    const setMarkupDisabled = (control) => {
      control.disabled = markupDisabled;
    };
    highlightTargets.querySelectorAll('button').forEach(setMarkupDisabled);
    properties.root.querySelectorAll('[data-markup-mutation]').forEach(setMarkupDisabled);
    setStepOff(undoButton, undoOff);
    setStepOff(redoButton, redoOff);
    if (pdf) {
      if (!pageInputDirty) pageInput.value = String(pageIndex + 1);
      pageInput.max = String(pdf.numPages);
      setText(pageTotal, `/ ${pdf.numPages}`);
      setText(statusPage, t(`${pdf.numPages} pages`));
    }
    const destination = clampPageIndex(pendingNavigation?.index ?? pageIndex);
    // Side by side, the buttons turn pairs: the other page of the pair on view is in sight.
    const turn = (index) => (stack.twoUp ? stack.pairOf(index) : index);
    setStepOff(prevButton, !pageCount || turn(destination) === 0);
    setStepOff(nextButton, !pageCount || turn(destination) >= turn(pageCount - 1));
    editorRoot.setAttribute('aria-busy', String(busy));
  }
  async function reload(retainedScale = null) {
    if (destroyed) return;
    const token = ++generation;
    editDocument = null;
    textRunCache.clear();
    imageRunCache.clear();
    searchTextCache.clear();
    const keptMatch = currentMatch();
    resetSearch();
    pageRenderGeneration++;
    pageReady = false;
    pageImages.close(true, { preservePreview: true, preserveControls: true });
    gesture = null;
    discardCropDraft();
    if (!committingDrawing) clearOverlay();
    renderTask?.cancel();
    textLayer?.cancel();
    thumbnailObserver?.disconnect();
    // PDF.js removes its FontFaces when the old document is destroyed. A committing
    // draft still needs those faces until its replacement is painted; retaining just
    // the loaded faces avoids keeping the old PDF and its decoded images alive.
    const family = (name) => name.trim().replace(/^["']|["']$/g, '');
    const families = new Set(
      [...paper.querySelectorAll('.page-text-input, .page-text-input [data-part]')].flatMap(
        (node) => getComputedStyle(node).fontFamily.split(',').map(family),
      ),
    );
    const draftFonts = families.size
      ? [...document.fonts].filter((face) => families.has(family(face.family)))
      : [];
    const old = loadingTask;
    documentLayers = null;
    outlineReady = Promise.resolve(false);
    layersReady = Promise.resolve(false);
    pdf = null;
    currentPage = null;
    loadingTask = null;
    await old?.destroy();
    const retainedFonts = draftFonts.filter((face) => !document.fonts.has(face));
    retainedFonts.forEach((face) => document.fonts.add(face));
    try {
      if (destroyed || token !== generation) return;
      const task = loadPdf(session.bytes.slice());
      loadingTask = task;
      const next = await task.promise;
      // Read before the pages are shown, so their thumbnails and caption name them at once.
      const labels = await next.getPageLabels().catch(() => null);
      if (destroyed || token !== generation) {
        await task.destroy();
        return;
      }
      pdf = next;
      pageLabels =
        labels?.length === next.numPages && labels.some((label, i) => label !== String(i + 1))
          ? labels
          : null;
      // A PDF that asks to be shown by its title is named by the title it has now: details,
      // an accessibility fix, removing hidden information, or undo can each change it.
      // Undo, redo, or an edit can add or take away the PDF/A claim too; opening reads it
      // from the file itself (see applyInitialView).
      const changed = !initializing;
      Promise.all([next.getViewerPreferences(), next.getMetadata()])
        .then(([prefs, { info, metadata }]) => {
          if (destroyed || pdf !== next) return;
          shownTitle = (prefs?.get('DisplayDocTitle') && String(info?.Title ?? '').trim()) || null;
          if (changed) {
            pdfaClaim = pdfaClaimOf(metadata?.getRaw?.());
            showStandardsBar();
          }
          updateStatus();
        })
        .catch(() => {});
      // One layer configuration per document, shared by every picture of its pages, so the
      // Layers panel's switches apply everywhere.
      documentLayers = next.getOptionalContentConfig({ intent: 'display' }).then((config) => {
        for (const [id, visible] of layerChoices)
          if (config.getGroup(id)) config.setVisibility(id, visible);
        return config;
      });
      // Keep the count available while the renderer is replaced after an edit, so
      // navigation requests can still be bounded against the displayed document.
      pageCount = pdf.numPages;
      pageIndex = Math.min(pageIndex, pdf.numPages - 1);
      const rebuilt = stack.count !== pageCount;
      if (rebuilt) stack.rebuild(pageCount);
      // Fit width and fit page follow the largest page, whose size can arrive after the
      // current page has been fitted; the zoom then catches up, as it does after a resize.
      stack.loadSizes(next, session.geometry).then(() => {
        if (destroyed || pdf !== next || restoringView) return;
        fitSizesStale = true;
        refitPage();
      });
      renderThumbnails();
      refreshRedactionMarks().catch(() => {});
      const isCurrent = () => !destroyed && pdf === next;
      outlineReady = outline.load(next, { isCurrent }).then((hasOutline) => {
        if (destroyed || pdf !== next) return false;
        sidebarTabs.querySelector('[data-tab="outline"]').hidden = !hasOutline;
        if (!hasOutline && sidebarTab === 'outline') {
          // The last bookmark removed takes the tab and the focus with it; the keyboard goes
          // on from the Pages tab that takes its place rather than from the top of the app.
          const lost = !document.activeElement || document.activeElement === document.body;
          showSidebarTab('pages');
          if (lost && !editorRoot.classList.contains('hide-pages'))
            sidebarTabs.querySelector('[data-tab="pages"]').focus({ preventScroll: true });
        }
        if (hasOutline) outline.setCurrent(pageIndex);
        return hasOutline;
      });
      loadAttachments(next);
      layersReady = documentLayers
        .then((config) => {
          if (destroyed || pdf !== next) return false;
          const any = layers.show(config);
          sidebarTabs.querySelector('[data-tab="layers"]').hidden = !any;
          if (!any && sidebarTab === 'layers') showSidebarTab('pages');
          return any;
        })
        .catch(() => false);
      comments.load(next, { isCurrent }).then((result) => {
        if (destroyed || pdf !== next || !result) return;
        const { total, capped } = result;
        commentsBadge.textContent = total > 99 ? '99+' : String(total);
        commentsBadge.hidden = !total;
        // The badge is decorative, so its number is spelled into the tab's own name. A PDF with
        // more comments than the list holds is counted as "and more", not as that number.
        const commentsTab = sidebarTabs.querySelector('[data-tab="comments"]');
        const shown = capped ? t(`${total.toLocaleString()} or more`) : String(total);
        const commentsLabel = total ? t(`Comments (${shown})`) : t('Comments');
        commentsTab.setAttribute('aria-label', commentsLabel);
        commentsTab.setAttribute('title', commentsLabel);
      });
      updateStatus();
      await renderPage(retainedScale);
      // Pages added or removed move the others; the current page comes back into view.
      if (rebuilt && !destroyed && pdf === next) stack.scrollTo(pageIndex);
      if (!destroyed && pdf === next) stack.refresh();
      if (searchInput.value.trim()) scheduleSearch(0, false, keptMatch);
    } finally {
      // The draft is removed by finishTextEdit in this same microtask turn.
      retainedFonts.forEach((face) => document.fonts.delete(face));
    }
  }
  /**
   * Centering leaves the page at a half device pixel whenever the spare width is odd, which
   * blurs the rendered canvas and the text drafts drawn over it. Nudge it onto whole pixels.
   */
  function snapPaper() {
    if (paper.hidden) return;
    paper.style.left = '0px';
    const ratio = window.devicePixelRatio || 1;
    const left = paper.getBoundingClientRect().left;
    const shift = Math.round(left * ratio) / ratio - left;
    if (Math.abs(shift) > 1e-6) paper.style.left = `${shift}px`;
  }
  let pageRenderGeneration = 0;
  /** What a zoom does once the page is laid out at its new scale (see setZoom). */
  let zoomPlacement = null;
  async function renderPage(retainedScale = null) {
    if (!pdf || destroyed) return;
    const token = ++pageRenderGeneration;
    const placed = zoomPlacement;
    zoomPlacement = null;
    pageReady = false;
    commentThreads = null;
    textTargets.replaceChildren();
    clearHighlightSelection();
    selectedHighlight = null;
    highlightTargets.replaceChildren();
    properties.clear('highlight');
    closeNoteEditor();
    noteTargets.replaceChildren();
    gesture = null;
    // A crop area drawn on this page stays through a zoom or a turned phone, drawn again at the
    // new size; another page lets go of it.
    const keptCrop = tool === 'crop' && cropDraft?.page === pageIndex ? cropDraft : null;
    if (!keptCrop) discardCropDraft();
    if (!committingDrawing) clearOverlay();
    paper.setAttribute('aria-busy', 'true');
    updateStatus();
    renderTask?.cancel();
    textLayer?.cancel();
    const rendered = el('canvas');
    try {
      const page = await pdf.getPage(pageIndex + 1);
      if (token !== pageRenderGeneration || destroyed) return;
      // The page left behind releases its decoded pictures (see the thumbnails).
      if (currentPage && currentPage !== page) currentPage.cleanup();
      currentPage = page;
      const natural = page.getViewport({ scale: 1 });
      // An object's properties dock must not refit the page when its edit redraws it.
      // Preserve the selection's scale until deselection; newer zoom/page choices still win.
      const keepScale =
        retainedScale &&
        retainedScale.page === pageIndex &&
        retainedScale.mode === scaleMode &&
        (retainedScale.request === pendingZoom || pendingZoom?.mode !== scaleMode);
      if (!textCheckpoint && !keepScale) {
        renderedWorkspaceWidth = workspace.clientWidth;
        renderedWorkspaceHeight = workspace.clientHeight;
        fitSizesStale = false;
        zoom = computeZoom(natural);
      }
      syncZoomSelect();
      const nextViewport = page.getViewport({ scale: zoom });
      // Match the device ratio within the pixel budget: drafts are DOM text rasterized at the
      // device ratio, so a page rendered at a lower ratio positions hinted glyphs differently.
      const ratio = Math.min(
        window.devicePixelRatio || 1,
        Math.sqrt(16000000 / (nextViewport.width * nextViewport.height)),
        8192 / nextViewport.width,
        8192 / nextViewport.height,
      );
      // Keep the last complete page visible while PDF.js clears and progressively paints
      // its replacement. Each render owns its buffer, including cancelled zoom/navigation.
      rendered.width = Math.max(1, Math.floor(nextViewport.width * ratio));
      rendered.height = Math.max(1, Math.floor(nextViewport.height * ratio));
      const layers = documentLayers || pdf.getOptionalContentConfig({ intent: 'display' });
      renderTask = page.render({
        canvasContext: rendered.getContext('2d'),
        viewport: nextViewport,
        transform: [ratio, 0, 0, ratio, 0, 0],
        annotationMode: pdfjs.AnnotationMode.ENABLE,
        optionalContentConfigPromise: layers,
      });
      await renderTask.promise;
      if (token !== pageRenderGeneration || destroyed) return;
      if (!missingFontsBar.hidden && missingFonts.some((name) => !missingFontSubstitutions.has(name))) {
        void refreshMissingFontSubstitutions();
      }
      const [content, annotations, layerConfig] = await Promise.all([
        page.getTextContent(),
        page.getAnnotations({ intent: 'display' }).catch(() => []),
        layers,
      ]);
      if (token !== pageRenderGeneration || destroyed) return;
      directIds = new Map();
      const pairs = (a) =>
        COMMENT_KINDS[a.subtype] || a.subtype === 'Link' || a.subtype === 'Redact';
      if (annotations.some((a) => pairs(a) && !/^\d+R\d*$/.test(a.id))) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        directIds = directAnnotationIds(doc.getPage(pageIndex), annotations);
      }
      const hiddenAnnotations = new Set();
      const visibleAnnotations = annotations.filter((annotation) => {
        if (annotationLayerVisible(annotation, layerConfig)) return true;
        hiddenAnnotations.add(editorAnnotationId(annotation.id));
        return false;
      });
      // PDF.js draws nothing for a redaction mark without an appearance stream, as other tools
      // may write them; such marks are outlined as the app's own marks are, so they are seen.
      const bareRedactions = new Set(
        visibleAnnotations
          .filter((a) => a.subtype === 'Redact' && !a.hasAppearance && !(a.annotationFlags & 34))
          // One written straight into /Annots has a PDF.js ID of its own; the marks use its place.
          .map((a) => (/^\d+R\d*$/.test(a.id) ? a.id : directIds.get(a.id))),
      );
      if (bareRedactions.size) {
        const doc =
          editDocument || (await PDFDocument.load(session.bytes, { updateMetadata: false }));
        const { pageRedactionOutlines } = await loadRedaction();
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        const context = rendered.getContext('2d');
        context.setTransform(ratio, 0, 0, ratio, 0, 0);
        context.lineWidth = nextViewport.scale;
        for (const mark of pageRedactionOutlines(doc, pageIndex)) {
          if (!bareRedactions.has(mark.id)) continue;
          context.strokeStyle = mark.outline;
          for (const [x1, y1, x2, y2] of mark.rects) {
            const [a, b] = nextViewport.convertToViewportPoint(x1 + 0.5, y1 + 0.5);
            const [c, d] = nextViewport.convertToViewportPoint(x2 - 0.5, y2 - 0.5);
            context.strokeRect(Math.min(a, c), Math.min(b, d), Math.abs(c - a), Math.abs(d - b));
          }
        }
      }
      viewport = nextViewport;
      pagePixelRatio = ratio;
      stack.place(paper, pageIndex);
      paintCanvas(canvas, rendered, viewport);
      paper.style.width = `${viewport.width}px`;
      paper.style.height = `${viewport.height}px`;
      paper.hidden = false;
      snapPaper();
      placed?.();
      paper.style.setProperty('--scale-factor', zoom);
      paper.style.setProperty('--user-unit', page.userUnit || 1);
      const overlayRatio = Math.min(1, ratio);
      overlay.width = Math.max(1, Math.floor(viewport.width * overlayRatio));
      overlay.height = Math.max(1, Math.floor(viewport.height * overlayRatio));
      if (keptCrop && cropDraft === keptCrop) {
        const { x, y, width, height } = keptCrop.rect;
        const [ax, ay] = viewport.convertToViewportPoint(x, y),
          [bx, by] = viewport.convertToViewportPoint(x + width, y + height);
        keptCrop.screen = normalizeRect({ x: ax, y: ay }, { x: bx, y: by });
        drawCropDraft();
      }
      // PDF.js validates `url`; `unsafeUrl` is whatever the file said, so it is checked here
      // before it can be opened. A link whose address is refused stays listed so it
      // can still be edited or removed, but it opens nothing.
      // Every link is listed, so one that opens another file, starts a program, or runs a
      // script can still be corrected or removed; "next page" and the like are followed.
      links = visibleAnnotations
        .filter((a) => a.subtype === 'Link')
        .map((a) => {
          const url = a.url || safeLinkUrl(a.unsafeUrl);
          const action = !url && !a.dest && namedPage(a.action, 0) != null ? a.action : null;
          return {
            id: directIds.get(a.id) ?? a.id,
            rect: a.rect,
            // A link over words that wrap onto another line (QuadPoints) covers only those words.
            quads: a.quadPoints?.length >= 8 ? Array.from(a.quadPoints) : null,
            url,
            address: a.unsafeUrl || a.url || '',
            dest: a.dest,
            action,
            blocked: !url && !a.dest && !action,
            readOnly: !!(a.annotationFlags & 64),
            locked: !!(a.annotationFlags & 128),
          };
        });
      renderLinkTargets();
      textContainer.replaceChildren();
      textLayer = new pdfjs.TextLayer({
        textContentSource: content,
        container: textContainer,
        viewport,
      });
      await textLayer.render();
      if (token !== pageRenderGeneration || destroyed) return;
      alignTextLayer(textLayer, content, viewport);
      if (
        !viewing() &&
        ['text', 'select'].includes(tool) &&
        access().edit &&
        !(await indexTextRuns(page, token))
      )
        return;
      textRuns = textRunCache.get(pageIndex) || [];
      renderTextTargets();
      pageTextIndex = indexPageText(content.items);
      // PDF.js reports both an unselected button and the selected export "Off" as "Off".
      const ambiguousButtons = new Set(
        annotations
          .filter(
            (a) =>
              a.fieldType === 'Btn' &&
              a.fieldValue === 'Off' &&
              (a.buttonValue === 'Off' || a.exportValue === 'Off'),
          )
          .map((a) => a.fieldName),
      );
      let buttonSelections;
      if (ambiguousButtons.size) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        buttonSelections = formButtonSelections(doc, ambiguousButtons);
      }
      // A tooltip kept on a field above its widgets needs the document, when it is loaded.
      const tooltips =
        editDocument && annotations.some((a) => a.fieldName && !a.alternativeText)
          ? formFieldTooltips(editDocument)
          : undefined;
      // Radio buttons that share an export value: PDF.js reports which value is on, not which
      // button, so the document tells them apart. It is read for them, or when already loaded.
      const radios = annotations.filter((a) => a.radioButton && a.fieldName);
      const sharedRadio = radios.some((a, i) =>
        radios.some(
          (b, j) => j > i && b.fieldName === a.fieldName && b.buttonValue === a.buttonValue,
        ),
      );
      let radioChoices;
      if (radios.length && (editDocument || sharedRadio)) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        radioChoices = radioButtonChoices(doc);
      }
      // Likewise lists whose options share an export value: /I tells which one is chosen.
      let listSelections;
      if (
        annotations.some(
          (a) =>
            a.fieldType === 'Ch' &&
            new Set(a.options?.map((o) => o.exportValue)).size < (a.options?.length ?? 0),
        )
      ) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        listSelections = sharedChoiceSelections(doc);
      }
      // The page's tab order (/Tabs), which PDF.js does not report, for a page with fields to
      // visit. The document is loaded already to edit in Select; a form that may only be
      // filled in is read for it.
      let tabs, structureOrder;
      if (annotations.filter((a) => a.fieldName && a.fieldType !== 'Sig').length > 1) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        tabs = doc.getPage(pageIndex).node.lookup(PDFName.of('Tabs'))?.asString?.().slice(1);
        // In structure order (/Tabs /S), fields are visited as the tags read them.
        if (tabs === 'S') {
          structureOrder = structureAnnotations(await page.getStructTree().catch(() => null));
          if (token !== pageRenderGeneration || destroyed) return;
        }
      }
      pageForms.render(
        annotations,
        viewport,
        `${session.revision}:${pageIndex}`,
        layerConfig,
        buttonSelections,
        tooltips,
        radioChoices,
        listSelections,
        tabs,
        structureOrder,
      );
      pageForms.setBusy(busy || !pageReady, { locked: !access().fill });
      pageForms.setEnabled(tool === 'select' && !preparing && !viewing());
      highlights = [];
      if (
        visibleAnnotations.some((a) => ['Highlight', 'Underline', 'StrikeOut'].includes(a.subtype))
      ) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        highlights = listHighlights(doc, pageIndex).filter(
          (entry) => !hiddenAnnotations.has(entry.id),
        );
      }
      renderHighlightTargets();
      notes = [];
      if (visibleAnnotations.some((a) => a.subtype === 'Text')) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        notes = listNotes(doc, pageIndex).filter((entry) => !hiddenAnnotations.has(entry.id));
      }
      renderNoteTargets();
      let annotationEntries = [];
      if (visibleAnnotations.some((a) => ANNOTATION_KINDS.has(a.subtype))) {
        const doc =
          editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
        if (token !== pageRenderGeneration || destroyed) return;
        editDocument = doc;
        try {
          annotationEntries = listAnnotations(doc, pageIndex).filter(
            (entry) => ANNOTATION_KINDS.has(entry.subtype) && !hiddenAnnotations.has(entry.id),
          );
        } catch {
          annotationEntries = [];
        }
      }
      annotationLayer.render(annotationEntries, viewport);
      annotationLayer.setEnabled(tool === 'select' && !viewing());
      if (!viewing() && tool === 'select' && !(await indexPageObjects(token))) return;
      if (!viewing()) {
        pageImages.render(
          imageRunCache.get(pageIndex) || [],
          viewport,
          `${session.revision}:${pageIndex}`,
          pageIndex,
        );
        pageImages.setEnabled(tool === 'select' && access().edit);
      } else {
        pageImages.setEnabled(false);
      }
      pageReady = true;
      // Words as Read aloud speaks them: a word split between fonts ("Im" in bold, "portant")
      // or hyphenated at a line end is one word, not two.
      accessibleText.textContent = access().accessibility ? pageSpeechText(content.items) : '';
      textContainer.setAttribute('aria-hidden', String(!access().accessibility));
      markSearch();
      // A comment chosen from the list opens once the page is ready to show its editor.
      if (revealComment) applyRevealComment().catch(() => {});
      // A labelled page is named by its label first, as PDF readers show it: "Page iv (4 of 120)".
      const label = pageLabel(pageIndex);
      pageCaption.textContent = t(
        label
          ? `Page ${label} (${pageIndex + 1} of ${pdf.numPages})`
          : `Page ${pageIndex + 1} of ${pdf.numPages}`,
      );
      outline.setCurrent(pageIndex);
      thumbnails
        .querySelectorAll('.thumbnail')
        .forEach((node, i) =>
          node.setAttribute('aria-current', i === pageIndex ? 'page' : 'false'),
        );
      // Tabbing into the pages lands on the current one, unless the list has the focus.
      if (!thumbnails.contains(document.activeElement))
        setThumbnailStop(thumbnails.children[pageIndex]?.querySelector('.thumbnail'));
      if (revealedThumbnail !== pageIndex) revealThumbnail();
      // Re-renders of the same page (zoom, edits) must not repeat the announcement.
      const announcer = document.querySelector('#announcer');
      if (announcer.textContent !== pageCaption.textContent)
        announcer.textContent = pageCaption.textContent;
      updateStatus();
      setTimeout(() => {
        stack.recheck();
        if (fitSizesStale) refitPage();
      }, 0);
      if (preparing) refreshDesigner().catch(() => {});
    } catch (e) {
      if (e.name !== 'RenderingCancelledException' && token === pageRenderGeneration && !destroyed)
        toast('This page could not be rendered. Try another page or reopen the PDF.');
    } finally {
      rendered.width = rendered.height = 0;
      if (token === pageRenderGeneration && !destroyed) {
        paper.setAttribute('aria-busy', 'false');
        updateStatus();
      }
    }
  }
  /** Index editable text once per page and revision. False means the page moved on meanwhile. */
  async function indexTextRuns(page, token) {
    if (textRunCache.has(pageIndex)) return true;
    let runs = [];
    try {
      const [doc, layers] = await Promise.all([
        editDocument || loadPdfDocument(session.bytes, { updateMetadata: false }),
        documentLayers || pdf.getOptionalContentConfig({ intent: 'display' }),
      ]);
      if (token !== pageRenderGeneration || destroyed) return false;
      editDocument = doc;
      runs = groupTextParagraphs(
        groupTextRuns(await inspectText(doc, pageIndex, page, pdfjs.OPS, layers)),
      );
    } catch {
      // Editing support must not prevent an otherwise readable PDF from opening.
    }
    if (token !== pageRenderGeneration || destroyed) return false;
    textRunCache.set(pageIndex, runs);
    return true;
  }
  /** Index editable images, shapes, and drawings once per page and revision. */
  async function indexPageObjects(token) {
    if (imageRunCache.has(pageIndex)) return true;
    let images = [];
    try {
      const doc = editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
      if (token !== pageRenderGeneration || destroyed) return false;
      editDocument = doc;
      images = inspectImages(doc, pageIndex).map((entry, i) => ({
        ...entry,
        kind: 'image',
        labelIndex: i,
      }));
      const counts = { shape: 0, drawing: 0, signature: 0, stamp: 0 };
      const paths = inspectPaths(doc, pageIndex).map((entry, i) => ({
        ...entry,
        ordinal: images.length + i,
        labelIndex: counts[entry.kind]++,
      }));
      images.push(...paths);
      images.sort((a, b) => {
        const x = [...a.path.map((p) => p.start), a.start],
          y = [...b.path.map((p) => p.start), b.start];
        for (let i = 0; i < Math.min(x.length, y.length); i++)
          if (x[i] !== y[i]) return x[i] - y[i];
        return x.length - y.length;
      });
    } catch {
      /* Unsupported object structures do not prevent page rendering. */
    }
    if (token !== pageRenderGeneration || destroyed) return false;
    imageRunCache.set(pageIndex, images);
    return true;
  }
  let revealedThumbnail = -1;
  // A page moved from its thumbnail's menu: the keyboard goes with it ({ from, to }).
  let movedThumbnail = null;
  /** Keep the current page's thumbnail inside the panel's scroll viewport. */
  function revealThumbnail() {
    if (editorRoot.classList.contains('hide-pages')) return;
    const item = thumbnails.children[pageIndex];
    // The list scrolls itself rather than through scrollIntoView, which also moved the browser's
    // starting point for Tab: a keyboard's first Tab in a PDF just opened went to the thumbnails,
    // past the skip link, the menus and the tools.
    if (item) {
      const list = thumbnails.getBoundingClientRect(),
        box = item.getBoundingClientRect();
      if (box.top < list.top) thumbnails.scrollTop -= list.top - box.top;
      else if (box.bottom > list.bottom)
        thumbnails.scrollTop += Math.min(box.bottom - list.bottom, box.top - list.top);
      if (box.left < list.left) thumbnails.scrollLeft -= list.left - box.left;
      else if (box.right > list.right)
        thumbnails.scrollLeft += Math.min(box.right - list.right, box.left - list.left);
    }
    revealedThumbnail = pageIndex;
  }
  function renderThumbnails() {
    if (pdf) {
      followSelectedPages();
      if (selectedAnchor != null && (selectedAnchor < 0 || selectedAnchor >= pdf.numPages))
        selectedAnchor = null;
      for (const i of selectedPages)
        if (i < 0 || i >= pdf.numPages) selectedPages.delete(i);
    }
    // Rebuilding the list would drop the focus a thumbnail's menu returned there, so the same
    // page's button (or menu button) gets it back once the list exists again.
    const focused = document.activeElement;
    const restore = thumbnails.contains(focused)
      ? {
          index: Number(focused.closest('.thumb-item')?.dataset.index),
          menu: focused.classList.contains('thumb-menu'),
        }
      : null;
    if (restore && movedThumbnail?.from === restore.index) restore.index = movedThumbnail.to;
    // A drawn thumbnail stands in until its page is drawn again: the picture of the same page
    // object, which a page moved, or with pages added or removed before it, keeps. Taken by
    // place, a deleted page's picture showed in the next page's place until that was redrawn.
    const canvases = [...thumbnails.querySelectorAll('.thumb-paper canvas')];
    const pageRefs = session.pages?.length === pdf.numPages ? session.pages : null;
    const drawn = new Map();
    if (pageRefs)
      for (const canvas of canvases)
        if (canvas.dataset.page && !drawn.has(canvas.dataset.page))
          drawn.set(canvas.dataset.page, canvas);
    const standIn = (i) => {
      if (!pageRefs) return canvases.length === pdf.numPages ? canvases[i] : null;
      const canvas = drawn.get(pageRefs[i]);
      drawn.delete(pageRefs[i]);
      return canvas;
    };
    thumbnails.replaceChildren();
    const stop = Number.isInteger(restore?.index)
      ? Math.min(restore.index, pdf.numPages - 1)
      : pageIndex;
    const thisPdf = pdf;
    // Crisp previews on dense screens, within roughly the same memory budget as the page canvas.
    const ratio = Math.max(
      1,
      Math.min(
        window.devicePixelRatio || 1,
        2,
        Math.sqrt(16000000 / (thisPdf.numPages * 112 * 158)),
      ),
    );
    thumbnailObserver = new IntersectionObserver(
      (entries) =>
        entries.forEach((entry) => {
          if (!entry.isIntersecting) return;
          thumbnailObserver.unobserve(entry.target);
          const c = entry.target.querySelector('canvas');
          const index = Number(entry.target.dataset.index);
          thisPdf
            .getPage(index + 1)
            .then(async (page) => {
              if (destroyed || pdf !== thisPdf || !c.isConnected) return;
              const natural = page.getViewport({ scale: 1 });
              const v = page.getViewport({
                scale: Math.min(112 / natural.width, 158 / natural.height),
              });
              const rendered = el('canvas', {
                width: Math.max(1, Math.floor(v.width * ratio)),
                height: Math.max(1, Math.floor(v.height * ratio)),
              });
              try {
                await page.render({
                  canvasContext: rendered.getContext('2d'),
                  viewport: v,
                  transform: ratio === 1 ? null : [ratio, 0, 0, ratio, 0, 0],
                  optionalContentConfigPromise: documentLayers || undefined,
                }).promise;
                if (destroyed || pdf !== thisPdf || !c.isConnected) return;
                paintCanvas(c, rendered, v);
                if (page.ref) c.dataset.page = `${page.ref.num} ${page.ref.gen}`;
              } finally {
                rendered.width = rendered.height = 0;
              }
              // PDF.js keeps every decoded picture of a rendered page until told otherwise,
              // which a scan's thumbnails would turn into gigabytes; the page on view keeps
              // its pictures for the next zoom, and cleanup() declines while a render runs.
              if (pdf === thisPdf && index !== pageIndex) page.cleanup();
            })
            .catch(() => {});
        }),
      { root: thumbnails, rootMargin: '150px' },
    );
    for (let i = 0; i < pdf.numPages; i++) {
      const b = el(
        'button',
        {
          type: 'button',
          class: 'thumbnail',
          'data-index': i,
          'aria-label': pageLabel(i)
            ? `Go to page ${i + 1} (${pageLabel(i)})`
            : `Go to page ${i + 1}`,
          'aria-current': i === pageIndex ? 'page' : 'false',
          'aria-pressed': String(selectedPages.has(i)),
          tabindex: i === stop && !restore?.menu ? 0 : -1,
          onclick: (e) => {
            selectThumbnailPages(i, e);
            // A modified click only changes which pages are chosen; it does not turn to the page.
            if (e.shiftKey || e.ctrlKey || e.metaKey) return;
            // On narrow screens the panel overlays the page, so choosing a page dismisses it.
            if (window.matchMedia('(max-width: 760px)').matches) hideSidebar();
            navigate(i);
          },
        },
        el('div', { class: 'thumb-paper' }, standIn(i) || el('canvas', { 'aria-hidden': 'true' })),
        el('span', {}, pageLabel(i) ?? String(i + 1)),
      );
      // Each page has its own menu, on a button beside it and on a right click.
      const menuButton = iconButton(
        `Page ${i + 1} actions`,
        'EllipsisVertical',
        (e) => {
          // Safari does not focus buttons on pointer activation. Give the menu a stable
          // return target so page operations can restore focus when thumbnails rebuild.
          e.currentTarget.focus({ preventScroll: true });
          openMenu({
            anchor: e.currentTarget,
            items: pageItems(i),
            label: `Page ${i + 1}`,
            align: 'auto',
            minWidth: 230,
          });
        },
        {
          class: 'icon-btn thumb-menu',
          'aria-haspopup': 'menu',
          'aria-expanded': 'false',
          tabindex: i === stop && restore?.menu ? 0 : -1,
        },
      );
      const item = el(
        'div',
        {
          class: 'thumb-item',
          'data-index': i,
          oncontextmenu: (e) => {
            e.preventDefault();
            openMenu({
              anchor: menuButton,
              items: pageItems(i),
              label: `Page ${i + 1}`,
              x: e.clientX,
              y: e.clientY,
              minWidth: 230,
            });
          },
        },
        b,
        menuButton,
      );
      thumbnails.append(item);
      thumbnailObserver.observe(b);
    }
    if (restore && Number.isInteger(restore.index)) {
      const item = thumbnails.children[Math.min(restore.index, pdf.numPages - 1)];
      item
        ?.querySelector(restore.menu ? '.thumb-menu' : '.thumbnail')
        ?.focus({ preventScroll: true });
    }
    ribbon.refresh();
  }
  /**
   * The pages are one tab stop, however many there are: Up and Down move between them, Home
   * and End to the first and last, and Right and Left between a page and its menu button.
   */
  function setThumbnailStop(target) {
    if (!target || target.tabIndex === 0) return;
    for (const node of thumbnails.querySelectorAll('[tabindex="0"]')) node.tabIndex = -1;
    target.tabIndex = 0;
  }
  thumbnails.addEventListener('focusin', (e) =>
    setThumbnailStop(e.target.closest?.('.thumbnail, .thumb-menu')),
  );
  thumbnails.addEventListener('keydown', (e) => {
    const target = e.target.closest?.('.thumbnail, .thumb-menu');
    if (!target || e.altKey) return;
    const item = target.closest('.thumb-item'),
      items = thumbnails.children,
      index = Number(item.dataset.index),
      menu = target.classList.contains('thumb-menu');
    if (e.shiftKey && e.key === 'F10' && !menu) {
      // The keyboard's way to the page's menu, as a right click opens it: macOS browsers send
      // no context menu event for Shift+F10, and Mac keyboards have no menu key.
      e.preventDefault();
      const box = target.getBoundingClientRect();
      openMenu({
        anchor: item.querySelector('.thumb-menu'),
        items: pageItems(index),
        label: `Page ${index + 1}`,
        x: box.left + 16,
        y: box.bottom,
        minWidth: 230,
      });
      return;
    }
    // Ctrl/Cmd+A chooses every page; Ctrl/Cmd+Space toggles the focused one.
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'a' && pdf) {
      e.preventDefault();
      selectedPages = new Set([...Array(pdf.numPages).keys()]);
      selectedAnchor = clampPageIndex(pageIndex);
      selectionRevision = session.revision;
      updateThumbnailSelection();
      return;
    }
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key === ' ' && !menu && pdf) {
      e.preventDefault();
      selectThumbnailPages(index, { ctrlKey: true });
      return;
    }
    if (e.ctrlKey || e.metaKey) return;
    if (e.shiftKey) {
      // Shift with the movement keys extends the choice from the last page picked.
      if (menu || !pdf) return;
      let to =
        e.key === 'ArrowDown'
          ? index + 1
          : e.key === 'ArrowUp'
            ? index - 1
            : e.key === 'Home'
              ? 0
              : e.key === 'End'
                ? items.length - 1
                : null;
      if (to == null) return;
      e.preventDefault();
      if (to < 0 || to >= items.length) return;
      items[to]?.querySelector('.thumbnail')?.focus();
      selectThumbnailPages(to, { shiftKey: true });
      return;
    }
    let next;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp')
      next = items[index + (e.key === 'ArrowDown' ? 1 : -1)]?.querySelector(
        menu ? '.thumb-menu' : '.thumbnail',
      );
    else if (e.key === 'Home' || e.key === 'End')
      next = items[e.key === 'Home' ? 0 : items.length - 1]?.querySelector('.thumbnail');
    else if (e.key === 'ArrowRight' && !menu) next = item.querySelector('.thumb-menu');
    else if (e.key === 'ArrowLeft' && menu) next = item.querySelector('.thumbnail');
    else return;
    e.preventDefault();
    next?.focus();
  });
  // Pages can be dragged into a new order with a mouse or pen.
  const reorder = enableThumbnailReorder(thumbnails, {
    canDrag: () => !busy && pageReady && access().assemble,
    onMove: (from, to) => pageAction(() => movePageTo(from, to))(),
  });
  function clampPageIndex(index) {
    return Math.max(0, Math.min(pageCount - 1, Number.isFinite(index) ? Math.floor(index) : 0));
  }
  function navigateBy(direction) {
    const from = clampPageIndex(pendingNavigation?.index ?? pageIndex);
    // Side by side, the next or previous page is the first of the next or previous pair; the
    // other page of the pair on view is already in sight.
    if (stack.twoUp) {
      // From the first or last pair there is none to turn to.
      const pair = stack.pairOf(from) + direction;
      if (pair < 0 || pair > stack.pairOf(pageCount - 1)) return false;
      return navigate(stack.firstOfPair(pair));
    }
    return navigate(from + direction);
  }
  async function navigate(index, comment = null, { scroll = true } = {}) {
    if (destroyed || !pageCount) return false;
    // Resolve relative steps from the requested destination and let the latest choice
    // own the transition. The edit still belongs to its original page until it settles.
    const request = (pendingNavigation = { index: clampPageIndex(index) });
    navigationGeneration++;
    revealComment = null;
    cancelTextSelection();
    updateStatus();
    try {
      await idle();
      if (destroyed || pendingNavigation !== request) return false;
      await finishDrafts();
      if (destroyed || pendingNavigation !== request) return false;
      if (comment && tool !== 'select') {
        await setTool('select');
        if (destroyed || pendingNavigation !== request) return false;
      }
      // Register the comment's navigation before any draft commits or tool changes,
      // and reveal it only after those finish. A newer page choice retires both.
      revealComment = comment?.kind ? comment : null;
      if (comment && pageReady && pageIndex === clampPageIndex(request.index)) {
        await applyRevealComment();
        return !destroyed && pendingNavigation === request && pageReady;
      }
      // A page operation or undo may have changed the count while navigation waited.
      pageIndex = clampPageIndex(request.index);
      syncSingleSelection();
      // A page chosen from the controls comes to the top; one reached by scrolling stays put.
      if (scroll) stack.scrollTo(pageIndex);
      updateStatus();
      await renderPage();
      return !destroyed && pendingNavigation === request && pageReady;
    } catch {
      return false;
    } finally {
      if (pendingNavigation === request) {
        pendingNavigation = null;
        updateStatus();
      }
    }
  }
  /**
   * Go to a destination's page and, when it names a place there, bring that place to the top
   * left of the view, as PDF readers do for bookmarks and links.
   */
  async function showDestination(target) {
    const placed = target.left != null || target.top != null;
    if ((target.page !== pageIndex || !placed) && !(await navigate(target.page))) return;
    if (!placed || destroyed || pageIndex !== target.page || !viewport) return;
    const [x0, , , y1] = viewport.viewBox;
    const [x, y] = viewport.convertToViewportPoint(target.left ?? x0, target.top ?? y1);
    const sheet = paper.getBoundingClientRect(),
      view = workspace.getBoundingClientRect();
    // On a page turned a quarter, the PDF's left and top run down and across the view.
    const turned = viewport.rotation % 180 !== 0;
    if ((turned ? target.left : target.top) != null)
      workspace.scrollTop += sheet.top + y - view.top;
    if ((turned ? target.top : target.left) != null)
      workspace.scrollLeft += sheet.left + x - view.left;
    stack.quiet();
  }
  async function toggleSidebar(show = editorRoot.classList.contains('hide-pages')) {
    // A docked panel changes the page's width, so open drafts are finished first; on narrow
    // screens it overlays the page and a draft carries on underneath.
    if (!window.matchMedia('(max-width: 760px)').matches)
      try {
        await finishDrafts();
      } catch {
        return;
      }
    const hadFocus = sidebar.contains(document.activeElement);
    editorRoot.classList.toggle('hide-pages', !show);
    pagesButton.setAttribute('aria-expanded', String(show));
    ribbon.refresh();
    // The tab of the panel shown takes the keyboard's stop again, wherever the arrow keys moved
    // it while the panel was closed.
    if (show)
      for (const tab of sidebarTabs.querySelectorAll('[role="tab"]'))
        tab.tabIndex = tab.dataset.tab === sidebarTab ? 0 : -1;
    // A control inside a panel that just closed would leave focus on nothing; hand it back to
    // the toggle that opens the panel again.
    if (!show && hadFocus) pagesButton.focus({ preventScroll: true });
    // A hidden panel could not scroll, so an opening one catches up with the current page:
    // its thumbnail, or its bookmark when the Outline tab is the one open.
    if (show && sidebarTab === 'outline') outline.setCurrent(pageIndex, { reveal: true });
    else if (show) revealThumbnail();
    snapPaper();
    // Only a fit-width page whose workspace changed size needs another render: on narrow
    // screens the panel overlays the page, and a fixed zoom keeps its geometry either way.
    setTimeout(refitPage, 0);
  }
  /** Hide the panel without a re-render; as an overlay it does not change the page width. */
  function hideSidebar() {
    // A control chosen in the panel would leave focus on nothing; the page view takes it.
    if (sidebar.contains(document.activeElement)) workspace.focus({ preventScroll: true });
    editorRoot.classList.add('hide-pages');
    pagesButton.setAttribute('aria-expanded', 'false');
    ribbon.refresh();
  }
  if (window.matchMedia('(max-width: 760px)').matches) hideSidebar();
  // The accessibility report has a tab once a check has run.
  sidebarTabs.querySelector('[data-tab="accessibility"]').hidden = true;
  // Scrolling through every page or one page (or spread) at a time, single pages or two side
  // by side; remembered on this device.
  const PAGE_DISPLAY_KEY = 'pdf-editor:page-display';
  const PAGE_DISPLAYS = {
    continuous: { continuous: true, twoUp: false },
    single: { continuous: false, twoUp: false },
    'two-continuous': { continuous: true, twoUp: true },
    two: { continuous: false, twoUp: true },
  };
  const pageDisplay = () =>
    Object.keys(PAGE_DISPLAYS).find(
      (key) =>
        PAGE_DISPLAYS[key].continuous === stack.continuous &&
        PAGE_DISPLAYS[key].twoUp === stack.twoUp,
    );
  function setPageDisplay(display, { remember = true } = {}) {
    const choice = PAGE_DISPLAYS[display] || PAGE_DISPLAYS.continuous;
    stack.setTwoUp(choice.twoUp);
    stack.setContinuous(choice.continuous);
    if (remember)
      try {
        if (display === 'continuous') localStorage.removeItem(PAGE_DISPLAY_KEY);
        else localStorage.setItem(PAGE_DISPLAY_KEY, display);
      } catch {
        /* The preference is optional. */
      }
    if (pdf) {
      safe(() => renderPage())();
      stack.scrollTo(pageIndex);
      stack.refresh();
    }
    ribbon.refresh();
  }
  const COVER_PAGE_KEY = 'pdf-editor:cover-page';
  function setCoverPage(on, { remember = true } = {}) {
    stack.setCover(on);
    ribbon.refresh();
    if (remember)
      try {
        if (on) localStorage.setItem(COVER_PAGE_KEY, 'on');
        else localStorage.removeItem(COVER_PAGE_KEY);
      } catch {
        /* The preference is optional. */
      }
    if (pdf && stack.twoUp) {
      safe(() => renderPage())();
      stack.scrollTo(pageIndex);
      stack.refresh();
      updateStatus();
    }
  }
  try {
    const restoredZoom = restoreView?.zoom;
    if (
      restoredZoom === 'fit' ||
      restoredZoom === 'page' ||
      (restoredZoom != null && Number.isFinite(Number(restoredZoom)) && Number(restoredZoom) > 0)
    )
      scaleMode = String(restoredZoom);
    const restoredDisplay = restoreView?.pageDisplay;
    const stored = PAGE_DISPLAYS[restoredDisplay]
      ? restoredDisplay
      : localStorage.getItem(PAGE_DISPLAY_KEY);
    if (PAGE_DISPLAYS[stored]) setPageDisplay(stored, { remember: false });
    if (typeof restoreView?.cover === 'boolean')
      setCoverPage(restoreView.cover, { remember: false });
    else if (localStorage.getItem(COVER_PAGE_KEY)) setCoverPage(true, { remember: false });
  } catch {
    /* The preference is optional. */
  }
  /** Reading mode is the pure viewing page: only the pages, their controls and Edit. */
  let readModeWork = Promise.resolve();
  function setReadMode(on, { quiet = false } = {}) {
    const apply = async () => {
      if (destroyed) return;
      const next = !!on;
      if (viewing() === next) return;
      if (next) {
        // Finish whatever was being typed before the tools go away.
        await finishDrafts();
        if (destroyed || viewing()) return;
        if (tool !== 'select') await setTool('select');
        if (destroyed) return;
        editorRoot.classList.toggle('read-mode', true);
        selectedHighlight = null;
        gesture = null;
        clearOverlay();
        overlay.classList.remove('active', 'tap-to-place');
        overlay.tabIndex = -1;
        toolOptions.hidden = true;
        pageForms.setEnabled(false);
        pageImages.setEnabled(false);
        annotationLayer.setEnabled(false);
        textTargets.hidden = true;
        textTargets.replaceChildren();
        textTargets.classList.remove('select-text-objects');
        highlightTargets.hidden = true;
        highlightTargets.replaceChildren();
        noteTargets.hidden = true;
        noteTargets.replaceChildren();
        renderLinkTargets();
        if (!quiet)
          toast(
            // A touch screen usually has no Escape key.
            touchScreen?.matches
              ? 'Read mode. Choose Edit to show the tools again.'
              : 'Read mode. Press Escape or choose Edit to show the tools again.',
          );
      } else {
        editorRoot.classList.toggle('read-mode', false);
        // Reopening the tools follows the current tool, bringing back its targets and layers.
        await setTool(tool);
        if (destroyed) return;
      }
      ribbon.refresh();
      updateStatus();
      setTimeout(refitPage, 0);
    };
    readModeWork = readModeWork.catch(() => {}).then(apply);
    return readModeWork;
  }
  function toggleFullScreen() {
    const area = editorRoot.querySelector('.document-area');
    if (document.fullscreenElement) document.exitFullscreen?.().catch(() => {});
    else area.requestFullscreen?.().catch(() => toast('Full screen is not available here.'));
  }
  const onFullscreen = () => {
    editorRoot.classList.toggle('full-screen', !!document.fullscreenElement);
    // Full screen shows the pages alone. A control left with the focus outside them (the View
    // tab's name, after choosing it there) would take the keys meant for reading on.
    const shown = document.fullscreenElement;
    if (shown && editorRoot.contains(shown) && !shown.contains(document.activeElement))
      workspace.focus({ preventScroll: true });
    setTimeout(refitPage, 50);
  };
  document.addEventListener('fullscreenchange', onFullscreen);
  // The Hand tool drags the pages around.
  let panning = null;
  workspace.addEventListener(
    'pointerdown',
    (e) => {
      if (e.button !== 0 || tool !== 'hand') return;
      e.preventDefault();
      e.stopPropagation();
      panning = {
        id: e.pointerId,
        x: e.clientX,
        y: e.clientY,
        left: workspace.scrollLeft,
        top: workspace.scrollTop,
      };
      workspace.setPointerCapture(e.pointerId);
      editorRoot.classList.add('panning');
    },
    true,
  );
  workspace.addEventListener('pointermove', (e) => {
    if (!panning || e.pointerId !== panning.id) return;
    workspace.scrollLeft = panning.left - (e.clientX - panning.x);
    workspace.scrollTop = panning.top - (e.clientY - panning.y);
  });
  const endPan = (e) => {
    if (!panning || e.pointerId !== panning.id) return;
    panning = null;
    editorRoot.classList.remove('panning');
  };
  workspace.addEventListener('pointerup', endPan);
  workspace.addEventListener('pointercancel', endPan);
  ribbon.refresh();
  // A window narrowed past the phone layout while open (a tablet turned upright, a window
  // snapped to half the screen) closes the panel that would now lie over the page, as it
  // starts closed there.
  const overlaidPages = window.matchMedia('(max-width: 760px)');
  const onOverlaidPages = (e) => {
    if (e.matches && !editorRoot.classList.contains('hide-pages')) hideSidebar();
  };
  overlaidPages.addEventListener('change', onOverlaidPages);
  async function mutate(
    operation,
    message,
    permission = 'edit',
    { signal, canCommit, onCommit, retainScale = false } = {},
  ) {
    if (busy || destroyed) return;
    requireAccess(...(Array.isArray(permission) ? permission : [permission]));
    const retainedScale = retainScale
      ? { page: pageIndex, mode: scaleMode, request: pendingZoom }
      : null;
    busy = true;
    updateStatus();
    try {
      const previousPage = pageIndex;
      const place = pagePlace();
      pageOnViewRemoved = false;
      try {
        if (
          (await session.change(operation, {
            signal,
            canCommit,
            streamProtection: protection?.original,
            saveOptions: pdfaClaim?.part === 1 ? { useObjectStreams: false } : undefined,
          })) === false
        )
          return;
      } catch (error) {
        pageIndex = previousPage;
        throw error;
      }
      onCommit?.();
      rememberPageStep(previousPage);
      await reload(retainedScale);
      // A page moved with the page on view, or by pages added or removed before it, takes the
      // view along, the page staying where it was on screen. A page taking the place of the
      // one deleted is shown from its top.
      if (previousPage !== pageIndex) restorePagePlace(pageOnViewRemoved ? null : place);
      settledNavigation = navigationGeneration;
      if (message && !destroyed) toast(message);
    } finally {
      busy = false;
      updateStatus();
    }
  }
  /** Keep a dialog edit local until it succeeds; closing the dialog abandons pending work. */
  async function mutateDialog(dialog, operation, message, permission = 'edit') {
    if (busy || destroyed || !dialog.open) return false;
    let committed = false;
    const controller = new AbortController();
    const abort = () => controller.abort();
    dialog.addEventListener('close', abort, { once: true });
    dialogController.signal.addEventListener('abort', abort, { once: true });
    const controls = [
      ...dialog.querySelectorAll('input, select, textarea, .dialog-actions .primary'),
    ].map((control) => ({ control, disabled: control.disabled }));
    // Disabling the focused control drops the focus; a dialog left open (the edit failed, a
    // header too wide, say) gives it back so the keyboard is still where it was.
    const focused = dialog.contains(document.activeElement) ? document.activeElement : null;
    controls.forEach(({ control }) => {
      control.disabled = true;
    });
    dialog.setAttribute('aria-busy', 'true');
    try {
      await mutate(operation, message, permission, {
        signal: controller.signal,
        // Native close events are queued; the open flag changes synchronously.
        canCommit: () => dialog.open && !destroyed,
        onCommit: () => {
          committed = true;
          // Once committed, close before redrawing so Cancel never offers to undo a saved edit.
          dialog.removeEventListener('close', abort);
          if (dialog.open) dialog.close();
        },
      });
      if (dialog.open) dialog.close();
    } catch (error) {
      if (!controller.signal.aborted) throw error;
    } finally {
      dialog.removeEventListener('close', abort);
      dialogController.signal.removeEventListener('abort', abort);
      dialog.removeAttribute('aria-busy');
      controls.forEach(({ control, disabled }) => {
        control.disabled = disabled;
      });
      if (
        dialog.open &&
        focused?.isConnected &&
        !focused.disabled &&
        !dialog.contains(document.activeElement)
      )
        focused.focus();
    }
    return committed;
  }
  /** Where the page being worked on sits in the view, while it is in sight. */
  function pagePlace() {
    if (!stack.continuous || paper.hidden || !paper.isConnected) return null;
    const box = paper.getBoundingClientRect(),
      view = workspace.getBoundingClientRect();
    return box.bottom > view.top && box.top < view.bottom ? box.top : null;
  }
  /** Bring the page being worked on, moved to another place, back to `place` in the view. */
  function restorePagePlace(place) {
    if (destroyed) return;
    if (place == null || !stack.continuous || paper.hidden) return stack.scrollTo(pageIndex);
    workspace.scrollTop += paper.getBoundingClientRect().top - place;
    stack.quiet();
  }
  /**
   * The page each edit moved the reader from and to, by the revision it made. A page added,
   * deleted, or moved before or at the page on view takes the reader along to the same page;
   * undoing or redoing it does the same, as long as the reader has not moved on since.
   */
  const pageSteps = new Map();
  // Whether the edit under way deletes the page on view.
  let pageOnViewRemoved = false;
  // The navigation count when the last edit or history step settled: a page chosen since, even
  // the same one again, means the reader has moved on.
  let settledNavigation = -1;
  function rememberPageStep(before) {
    if (before === pageIndex) return;
    pageSteps.set(session.revision, { before, after: pageIndex, same: !pageOnViewRemoved });
    // The history keeps 25 steps; older ones can no longer be undone.
    for (const key of pageSteps.keys()) if (pageSteps.size > 50) pageSteps.delete(key);
  }
  let historyTail = Promise.resolve(),
    pendingHistory = 0;
  function history(action) {
    // Keyboard commands can arrive while a previous edit or history step redraws the PDF.
    // Preserve their order, including mixed Undo/Redo, and let output wait for the queue.
    pendingHistory++;
    const task = historyTail
      .then(async () => {
        await idle(false);
        if (!destroyed) await applyHistory(action);
      })
      .finally(() => pendingHistory--);
    // A failed step is reported by its caller, but must not poison later commands.
    historyTail = task.catch(() => {});
    return task;
  }
  async function applyHistory(action) {
    if (action === 'undo' && (pageImages.dirty || pageImages.active)) {
      pageImages.cancel();
      return;
    }
    // The draft held the focus when undone from the keyboard; the page takes it then. A pressed
    // Undo button keeps it, also once it has nothing more to undo (see setStepOff).
    const focusPage = () => {
      if (document.activeElement !== undoButton || undoButton.disabled) overlay.focus();
    };
    // Arrow-key moves still waiting to be saved are saved, then undone (and can be redone),
    // as when the keys have rested; any other change to the text is discarded as a draft.
    if (action === 'undo' && textKeysWaiting()) await finishTextEdit();
    if (action === 'undo' && pendingTextEdit()) {
      await finishTextEdit(false);
      focusPage();
      return;
    }
    // A note being typed is undone by discarding the draft, as text is; committing it first
    // would only put the unwanted note on the redo stack.
    if (action === 'undo' && pendingNoteEdit()) {
      closeNoteEditor();
      focusPage();
      return;
    }
    // The Redo button is disabled while a draft is pending; Redo must match it
    // instead of committing the draft as a side effect.
    if (action === 'redo' && (pendingTextEdit() || pendingNoteEdit() || pageImages.dirty)) return;
    if (pageForms[action]()) return;
    if (pageForms.draft.dirty) return;
    await finishDrafts();
    const undone = session.revision;
    if (session[action]()) {
      const step = pageSteps.get(action === 'undo' ? undone : session.revision);
      const [from, to] =
        action === 'undo' ? [step?.after, step?.before] : [step?.before, step?.after];
      const follow = step && pageIndex === from && navigationGeneration === settledNavigation;
      const place = follow && step.same ? pagePlace() : null;
      if (follow) pageIndex = to;
      // Pressed from the keyboard, the button is disabled while the PDF is redrawn, which drops
      // the focus; it takes it back for the next press unless the focus has moved meanwhile.
      const pressed = [undoButton, redoButton].find((b) => b === document.activeElement);
      // A selected picture's or shape's handle goes with the redrawn page; the page keeps the
      // focus then, as it does when a draft is undone.
      const onObject = pageImages.controls.contains(document.activeElement);
      busy = true;
      updateStatus();
      try {
        await reload();
        // The page goes back to its place in the PDF, and stays where it was on screen.
        if (follow) restorePagePlace(place);
        settledNavigation = navigationGeneration;
      } finally {
        busy = false;
        updateStatus();
        if (pressed && !pressed.disabled && document.activeElement === document.body)
          pressed.focus({ preventScroll: true });
        else if (onObject && !destroyed && document.activeElement === document.body)
          overlay.focus({ preventScroll: true });
      }
    }
  }
  async function setTool(next) {
    // Reading mode stays on the page selection; Edit leaves it and restores the tools.
    if (viewing() && next !== 'select') return;
    const permission = toolPermission(next);
    if (permission) requireAccess(permission);
    cancelTextSelection();
    await finishDrafts();
    tool = next;
    // The field boxes of Prepare a form belong to the field tool.
    if (preparing !== (tool === 'field')) setPreparing(tool === 'field');
    selectedHighlight = null;
    gesture = null;
    discardCropDraft();
    clearOverlay();
    ribbon.refresh();
    const passive = tool === 'select' || tool === 'hand';
    const readOnlyView = viewing();
    overlay.classList.toggle('active', !passive && !readOnlyView);
    overlay.classList.toggle('tap-to-place', !readOnlyView && (tool === 'text' || tool === 'note'));
    overlay.tabIndex = passive || readOnlyView ? -1 : 0;
    textTargets.hidden = readOnlyView || !['text', 'select'].includes(tool);
    textTargets.classList.toggle('select-text-objects', tool === 'select' && !readOnlyView);
    pageForms.setEnabled(tool === 'select' && !preparing && !readOnlyView);
    pageImages.setEnabled(tool === 'select' && access().edit && !readOnlyView);
    renderHighlightTargets();
    renderNoteTargets();
    renderLinkTargets();
    annotationLayer.setEnabled(tool === 'select' && !readOnlyView);
    toolOptions.hidden = readOnlyView || tool === 'select' || tool === 'hand';
    widthInput.hidden = !(
      ['ink', 'cshape', 'pencil'].includes(tool) ||
      (tool === 'shape' && shapeSelect.value !== 'solid-rectangle')
    );
    shapeSelect.hidden = tool !== 'shape';
    commentShape.hidden = tool !== 'cshape';
    measureMode.hidden = measureUnit.hidden = measureRatio.hidden = tool !== 'measure';
    measurePath = [];
    sizeInput.hidden = !['text', 'textbox', 'callout'].includes(tool);
    sizeInput.value = String(['textbox', 'callout'].includes(tool) ? commentSize : textSize);
    boldButton.hidden = italicButton.hidden = tool !== 'text';
    syncStyleButtons();
    centerButton.hidden = UNPLACEABLE.includes(tool);
    colorInput.hidden = ['crop', 'link', 'field'].includes(tool);
    cropMarginsButton.hidden = cropDoneButton.hidden = tool !== 'crop';
    color = toolColors[colorGroup()];
    colorInput.value = color;
    highlightMode.hidden = tool !== 'highlight';
    markupKind.hidden = tool !== 'highlight' || markupKind.value === 'redact';
    highlightButton.hidden = tool !== 'highlight' || highlightArea();
    hint.textContent = t(
      {
      select: selectHint(),
      text: 'Click existing text to edit, or click an empty area to add text.',
      highlight: 'Select text, then choose Highlight selection. Use Area for scanned pages.',
      ink: 'Draw on the page with a mouse, pen, or touch.',
      shape: SHAPE_HINTS[shapeSelect.value],
      note: 'Click where the note should go, or click a note to read or edit it.',
      crop: 'Drag over the part of the page to keep, then choose which pages to crop.',
      link: 'Drag over the text or area that should open a web address or another page.',
      hand: 'Drag to move through the pages.',
      textbox: 'Drag a box for the text comment, or click to place one.',
      callout: 'Drag from the spot the comment points at to where its box goes.',
      cshape: 'Drag to draw a shape. Hold Shift to keep it regular.',
      pencil: 'Draw on the page; each stroke becomes a comment you can move or delete.',
      measure: measureHint(),
      field:
        'Drag a box where the field goes, or click to place one. Drag fields to move them; double-click one for its properties.',
      }[tool],
    );
    hint.textContent = forPointer(hint.textContent);
    syncStyleButtons();
    if (redacting()) {
      hint.textContent = t(
        'Select text, then choose Mark selection for redaction. Choose Area to drag over pictures or any part of the page.',
      );
      colorInput.hidden = true;
    }
    editorRoot.dataset.tool = tool;
    if (tool === 'highlight') updateHighlightMode();
    else clearHighlightSelection();
    const unindexed =
      (!viewing() && ['text', 'select'].includes(tool) && access().edit && !textRunCache.has(pageIndex)) ||
      (!viewing() && tool === 'select' && !imageRunCache.has(pageIndex));
    if (!pageReady || !currentPage) {
      // A render in flight reads the tool once it reaches indexing; restart it as before.
      if (unindexed) await renderPage();
      else renderTextTargets();
      return;
    }
    // The rendered page stays in place: indexing needs the PDF, not another canvas paint.
    const token = pageRenderGeneration;
    if (!viewing() && ['text', 'select'].includes(tool) && access().edit) {
      if (!(await indexTextRuns(currentPage, token))) return;
      textRuns = textRunCache.get(pageIndex) || [];
    }
    if (!viewing() && tool === 'select' && !imageRunCache.has(pageIndex)) {
      if (!(await indexPageObjects(token))) return;
      pageImages.render(
        imageRunCache.get(pageIndex) || [],
        viewport,
        `${session.revision}:${pageIndex}`,
        pageIndex,
      );
      pageImages.setEnabled(tool === 'select' && access().edit);
    }
    renderTextTargets();
    updateStatus();
  }
  function updateHighlightMode() {
    const area = highlightArea();
    overlay.classList.toggle('active', area);
    overlay.tabIndex = area ? 0 : -1;
    highlightButton.hidden = area;
    // Redaction marks share this tool; their hint names their own command.
    hint.textContent = t(
      redacting()
        ? area
          ? 'Drag over an area to mark it for redaction.'
          : 'Select text, then choose Mark selection for redaction. Choose Area to drag over pictures or any part of the page.'
        : area
          ? 'Drag over an area to highlight it.'
          : 'Select text, then choose Highlight selection. Use Area for scanned pages.',
    );
    if (area) {
      if (highlightSelection || highlightCaptureTimer) window.getSelection()?.removeAllRanges();
      clearHighlightSelection();
    } else captureHighlightSelection();
  }
  /**
   * Select the page's own words. In a PDF reader Select All means the text on the page, not
   * the application around it, which is what the browser's own command would reach for.
   * Returns whether the page had any text to select.
   */
  function selectPageText() {
    const selection = window.getSelection();
    if (!selection || !pageReady || !textContainer.firstChild) return false;
    const range = document.createRange();
    range.selectNodeContents(textContainer);
    selection.removeAllRanges();
    selection.addRange(range);
    return true;
  }
  let highlightCaptureTimer = null;
  function clearHighlightSelection() {
    clearTimeout(highlightCaptureTimer);
    highlightCaptureTimer = null;
    highlightSelection = null;
    highlightButton.disabled = true;
  }
  /** Read the selected glyph geometry now. */
  function measureHighlightSelection() {
    clearTimeout(highlightCaptureTimer);
    highlightCaptureTimer = null;
    highlightSelection = selectedTextQuads(textLayer, viewport, paper);
    highlightButton.disabled = !highlightSelection;
  }
  function captureHighlightSelection() {
    if (tool !== 'highlight' || highlightArea() || busy || !pageReady) return;
    if (!pageTextRange(textContainer)) {
      clearHighlightSelection();
      return;
    }
    // Measuring a dense selection still reads many glyph rectangles. Enable the action
    // at once and read the geometry after the selection settles.
    clearTimeout(highlightCaptureTimer);
    highlightSelection = null;
    highlightButton.disabled = false;
    highlightCaptureTimer = setTimeout(measureHighlightSelection, 100);
  }
  async function applyHighlight() {
    if (highlightCaptureTimer) measureHighlightSelection();
    if (!highlightSelection || busy || !pageReady) return;
    const selection = highlightSelection;
    await mutate(
      async (doc) => {
        if (markupKind.value !== 'redact')
          return addHighlight(doc, pageIndex, {
            ...selection,
            hex: color,
            kind: markupKind.value,
            author: '',
          });
        // On the selected glyphs: the selection's line boxes can reach into the next line.
        const { addRedactionMarks, selectionRedactionRects } = await loadRedaction();
        const rects = await selectionRedactionRects(doc, pageIndex, selection.quads);
        return addRedactionMarks(doc, pageIndex, rects, redactionStyle);
      },
      null,
      markupKind.value === 'redact' ? 'edit' : 'annotate',
    );
    window.getSelection()?.removeAllRanges();
    clearHighlightSelection();
  }
  document.addEventListener('selectionchange', captureHighlightSelection);
  // A text selection dragged off the page runs to the page's last (or first) word. Left to
  // itself, the browser maps the empty space below the last page back to where the drag began.
  let textDragPointer = null;
  textContainer.addEventListener('pointerdown', (e) => {
    if (e.button === 0 && e.pointerType !== 'touch') textDragPointer = e.pointerId;
  });
  function endTextDrag(e) {
    if (e.pointerId === textDragPointer) textDragPointer = null;
  }
  function followTextDrag(e) {
    if (e.pointerId !== textDragPointer) return;
    const { clientX: x, clientY: y } = e;
    // After the browser has placed the selection for this move.
    requestAnimationFrame(() => {
      const selection = window.getSelection();
      if (!selection?.anchorNode || !textContainer.contains(selection.anchorNode)) return;
      const box = paper.getBoundingClientRect();
      if (x >= box.left && x <= box.right && y >= box.top && y <= box.bottom) return;
      const after = y > box.bottom || (x > box.right && y >= box.top);
      selection.extend(textContainer, after ? textContainer.childNodes.length : 0);
    });
  }
  document.addEventListener('pointermove', followTextDrag, true);
  document.addEventListener('pointerup', endTextDrag, true);
  document.addEventListener('pointercancel', endTextDrag, true);
  /** Delete a markup, from its Delete button or the Delete key; `control` takes focus back. */
  async function deleteHighlight(entry, control) {
    try {
      await finishDrafts();
      await mutate(
        (doc) => editHighlight(doc, pageIndex, entry.id, { remove: true }),
        null,
        'annotate',
      );
    } catch (error) {
      if (!destroyed && control.isConnected && document.activeElement === document.body)
        control.focus({ preventScroll: true });
      throw error;
    }
    if (!destroyed && document.activeElement === document.body) overlay.focus();
  }
  /** The Delete and Backspace keys delete a markup, as they delete other comments. */
  const deleteHighlightKey = (entry) => (e) => {
    if (!['Delete', 'Backspace'].includes(e.key) || e.repeat || !access().annotate) return;
    // A locked or read-only markup stays, as its absent Delete button says.
    if (entry.readOnly) return;
    e.preventDefault();
    const control = e.currentTarget;
    safe(() => deleteHighlight(entry, control))();
  };
  function renderHighlightTargets() {
    highlightTargets.hidden = viewing() || tool !== 'select';
    highlightTargets.replaceChildren();
    properties.clear('highlight');
    if (viewing() || tool !== 'select' || !viewport) return;
    for (const entry of highlights) {
      const label = MARKUP_KINDS[entry.kind].label;
      // A locked or read-only markup opens to be read, with its thread, as a locked note does.
      const editable = !entry.readOnly && access().annotate;
      entry.quads.forEach((quad, i) => {
        const points = [];
        for (let j = 0; j < 8; j += 2)
          points.push(viewport.convertToViewportPoint(quad[j], quad[j + 1]));
        const xs = points.map((p) => p[0]),
          ys = points.map((p) => p[1]);
        const x = Math.min(...xs),
          y = Math.min(...ys),
          w = Math.max(...xs) - x,
          h = Math.max(...ys) - y;
        const target = el('button', {
          class: 'highlight-target',
          type: 'button',
          'aria-label': `${editable ? '编辑' : '朗读'}${t(label)}${entry.text ? '：' + entry.text.slice(0, 80) : ''}${i ? `（第 ${i + 1} 部分）` : ''}`,
          'aria-pressed': selectedHighlight?.id === entry.id,
          'data-highlight-id': entry.id,
          // One Tab stop for each markup: one across many lines was a stop for every line.
          ...(i > 0 && { tabindex: -1 }),
          onkeydown: deleteHighlightKey(entry),
          onclick: safe(async () => {
            const keep = keepChosenInView(
              () =>
                highlightTargets.querySelectorAll(`[data-highlight-id="${CSS.escape(entry.id)}"]`)[
                  i
                ],
            );
            await selectionProperties(async () => {
              if (busy || !pageReady) return;
              const focusFrom = document.activeElement;
              cancelTextSelection();
              const ordinal = highlights.indexOf(entry);
              await finishDrafts();
              pageImages.close();
              annotationLayer.clear();
              // Finishing a related note may detach this reply and assign it a new ID.
              selectedHighlight = highlights.find((h) => h.id === entry.id) || highlights[ordinal];
              renderHighlightTargets();
              if (canFocusSelection(focusFrom))
                properties.root
                  .querySelector('.highlight-edit-panel input')
                  ?.focus({ preventScroll: true });
            });
            keep();
          }),
        });
        Object.assign(target.style, {
          left: `${x}px`,
          top: `${y}px`,
          width: `${w}px`,
          height: `${h}px`,
          clipPath: `polygon(${[0, 1, 3, 2].map((j) => `${points[j][0] - x}px ${points[j][1] - y}px`).join(',')})`,
        });
        highlightTargets.append(target);
      });
    }
    if (!selectedHighlight) return;
    const entry = selectedHighlight,
      label = MARKUP_KINDS[entry.kind].label,
      Label = label[0].toUpperCase() + label.slice(1);
    const editable = !entry.readOnly && access().annotate;
    const picker = el('input', {
      type: 'color',
      value: entry.hex,
      'aria-label': `${t(Label)}颜色`,
      'data-markup-mutation': '',
      onkeydown: deleteHighlightKey(entry),
      onchange: safe((e) =>
        selectionProperties(async () => {
          if (busy || !pageReady) return;
          const hex = e.target.value;
          try {
            // Typed field values must land in the PDF before the reload that follows the edit.
            await finishDrafts();
            let editedId = entry.id;
            await mutate(
              (doc) => {
                const changed = editHighlight(doc, pageIndex, entry.id, { hex });
                if (typeof changed === 'string') editedId = changed;
                return changed;
              },
              null,
              'annotate',
              { retainScale: true },
            );
            // The reload cleared the selection; keep the highlight selected, as the object panels
            // do, so the color can be adjusted again or the highlight deleted without reselecting.
            if (destroyed || tool !== 'select' || selectedHighlight) return;
            selectedHighlight = highlights.find((h) => h.id === editedId) || null;
            if (!selectedHighlight || !access().annotate) return;
            renderHighlightTargets();
            if (document.activeElement === document.body)
              properties.root
                .querySelector('.highlight-edit-panel input')
                ?.focus({ preventScroll: true });
          } catch (error) {
            picker.value = entry.hex;
            if (!destroyed && picker.isConnected && document.activeElement === document.body)
              picker.focus({ preventScroll: true });
            throw error;
          }
        }),
      ),
    });
    const panel = el(
      'div',
      {
        class: 'highlight-edit-panel',
        role: 'group',
        'aria-label': `${editable ? '编辑' : '朗读'}${t(label)}`,
      },
      editable && picker,
      editable &&
        button(
          `删除${t(label)}`,
          'Trash2',
          safe((e) => deleteHighlight(entry, e.currentTarget)),
          'text-btn',
          { 'data-markup-mutation': '' },
        ),
      iconButton(`关闭${t(label)}编辑器`, 'X', closeHighlightEditor),
    );
    // Its replies and review status, as every other comment shows them.
    const found = threadOf(entry.id);
    const thread =
      found &&
      commentThread(found, (operation, message, control) =>
        changeHighlightThread(entry, operation, message, control),
      );
    // Who marked it, when, and what they wrote: a markup's words were shown nowhere in full.
    const date = found?.modified ?? found?.created;
    const meta = [
      found?.author,
      date?.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }),
    ]
      .filter(Boolean)
      .join(' · ');
    const words = entry.text.trim();
    properties.show(
      'highlight',
      Label,
      thread || meta || words
        ? el(
            'div',
            { class: 'annotation-props' },
            meta ? el('p', { class: 'muted annotation-meta' }, meta) : null,
            words ? el('p', { class: 'markup-comment', dir: 'auto' }, words) : null,
            panel,
            thread && thread.status,
            thread && thread.replies,
            thread && thread.replyText,
            thread && el('div', { class: 'annotation-actions' }, thread.replyButton),
          )
        : panel,
    );
  }
  /** Reply to the selected markup or set its status, keeping it selected afterwards. */
  async function changeHighlightThread(entry, operation, message, control) {
    await finishDrafts();
    // One written into the page's Annots directly takes a new ID when a reply first points at
    // it; its place in the list stays.
    const ordinal = entry.id.startsWith('direct:')
      ? highlights.findIndex((h) => h.id === entry.id)
      : -1;
    await mutate((doc) => operation(doc, entry.id), message, 'annotate', { retainScale: true });
    if (destroyed || tool !== 'select' || selectedHighlight) return;
    selectedHighlight = highlights.find((h) => h.id === entry.id) || highlights[ordinal] || null;
    if (!selectedHighlight) return;
    renderHighlightTargets();
    properties.root.querySelector(`[aria-label="${t(control)}"]`)?.focus({ preventScroll: true });
  }
  /** The selected markup's or note's panel as left, for a redraw of the page that clears it. */
  function heldSelection() {
    const kind = selectedHighlight ? 'highlight' : noteEdit?.entry ? 'note' : null;
    if (!kind) return null;
    const active = document.activeElement;
    const held = properties.root.contains(active) ? active : null;
    const targets = kind === 'note' ? noteTargets : highlightTargets;
    return {
      kind,
      id: kind === 'note' ? noteEdit.entry.id : selectedHighlight.id,
      page: pageIndex,
      reply: properties.root.querySelector(`[aria-label="${t('Reply text')}"]`)?.value ?? '',
      label: held?.getAttribute('aria-label'),
      // Or its place on the page, when that has the keyboard.
      target: targets.contains(active) ? [...targets.children].indexOf(active) : -1,
      range:
        typeof held?.selectionStart === 'number'
          ? [held.selectionStart, held.selectionEnd, held.selectionDirection]
          : null,
    };
  }
  /** Select the markup or note again after a zoom, with the reply being typed and the keyboard. */
  async function restoreSelection(held) {
    if (!held || destroyed || pageIndex !== held.page || selectedHighlight || noteEdit) return;
    if (held.kind === 'note') {
      const entry = notes.find((note) => note.id === held.id);
      if (!entry || !['select', 'note'].includes(tool)) return;
      await openNoteEditor({ entry, canFocus: () => false });
      if (destroyed || noteEdit?.entry?.id !== held.id) return;
    } else {
      if (tool !== 'select') return;
      selectedHighlight = highlights.find((h) => h.id === held.id) || null;
      if (!selectedHighlight) return;
      renderHighlightTargets();
    }
    const reply = properties.root.querySelector(`[aria-label="${t('Reply text')}"]`);
    if (reply && held.reply) reply.value = held.reply;
    // Saving the note's words handed the keyboard to the page meanwhile.
    if (!canFocusSelection(null)) return;
    const targets = held.kind === 'note' ? noteTargets : highlightTargets;
    if (held.target >= 0) targets.children[held.target]?.focus({ preventScroll: true });
    if (!held.label) return;
    const control = [...properties.root.querySelectorAll('[aria-label]')].find(
      (node) => node.getAttribute('aria-label') === held.label,
    );
    control?.focus({ preventScroll: true });
    if (held.range && typeof control?.selectionStart === 'number')
      control.setSelectionRange(...held.range);
  }
  function closeHighlightEditor() {
    const id = selectedHighlight?.id;
    selectedHighlight = null;
    renderHighlightTargets();
    [...highlightTargets.querySelectorAll('button')]
      .find((button) => button.dataset.highlightId === id)
      ?.focus({ preventScroll: true });
  }
  /**
   * Scroll the workspace as little as it takes to show an editor: the whole of `nodes`
   * together when they fit, and the first of them when they do not.
   */
  function revealEditor(...nodes) {
    const boxes = nodes.filter(Boolean).map((node) => node.getBoundingClientRect());
    if (!boxes.length) return;
    const view = workspace.getBoundingClientRect();
    const pad = 8;
    // The distance that brings [start, end] into [from, to], preferring the start edge.
    const shift = (start, end, from, to) => {
      if (start < from) return start - from;
      if (end > to) return Math.min(end - to, start - from);
      return 0;
    };
    const span = (pick) => {
      const all = boxes.map(pick);
      return [Math.min(...all.map((b) => b[0])), Math.max(...all.map((b) => b[1]))];
    };
    const fit = (pick, from, to) => {
      const [start, end] = span(pick);
      if (end - start <= to - from) return shift(start, end, from, to);
      const [only] = [pick(boxes[0])];
      return shift(only[0], only[1], from, to);
    };
    workspace.scrollLeft += fit((b) => [b.left, b.right], view.left + pad, view.right - pad);
    workspace.scrollTop += fit((b) => [b.top, b.bottom], view.top + pad, view.bottom - pad);
  }
  function clearOverlay() {
    const ctx = overlay.getContext('2d');
    ctx.resetTransform();
    ctx.clearRect(0, 0, overlay.width, overlay.height);
    return ctx;
  }
  const screenPoint = (e) => {
    const r = overlay.getBoundingClientRect();
    return {
      x: Math.max(0, Math.min(viewport.width, ((e.clientX - r.left) * viewport.width) / r.width)),
      y: Math.max(0, Math.min(viewport.height, ((e.clientY - r.top) * viewport.height) / r.height)),
    };
  };
  const pdfPoint = (p) => {
    const [x, y] = viewport.convertToPdfPoint(p.x, p.y);
    return { x, y };
  };
  /** Screen units per PDF unit on the page as shown. */
  const screenUnit = () => {
    const [ax, ay] = viewport.convertToViewportPoint(0, 0),
      [bx, by] = viewport.convertToViewportPoint(1, 0);
    return Math.hypot(bx - ax, by - ay);
  };
  /**
   * The PDF rectangle `width` by `height` units that runs right and down from screen point `p`
   * as the page is shown, so a box keeps its shape on a turned page.
   */
  const readerRect = (p, width, height) => {
    const unit = screenUnit();
    return normalizeRect(pdfPoint(p), pdfPoint({ x: p.x + width * unit, y: p.y + height * unit }));
  };
  /** readerRect, moved back as far as it takes to fit on the page: a click by the edge. */
  const readerRectOnPage = (p, width, height) => {
    const unit = screenUnit();
    const fit = (at, size, room) => Math.max(0, Math.min(at, room - size * unit));
    return readerRect(
      { x: fit(p.x, width, viewport.width), y: fit(p.y, height, viewport.height) },
      width,
      height,
    );
  };
  /** Add text where the Text tool was pressed, or let go of the text being edited. */
  function placeText(e) {
    if (busy || !pageReady || gesture || tool !== 'text') return;
    if (textEdit) {
      safe(deselectObjects)();
      return;
    }
    const overText = textLayer?.textDivs.some((node) => {
      const r = node.getBoundingClientRect();
      return (
        node.textContent.trim() &&
        e.clientX >= r.left &&
        e.clientX <= r.right &&
        e.clientY >= r.top &&
        e.clientY <= r.bottom
      );
    });
    if (overText) {
      toast('This text cannot yet be edited. Choose an empty area to add text.');
      return;
    }
    const p = screenPoint(e);
    safe(() => textDialog(p))();
  }
  /** Add a note where the Note tool was pressed, or let go of the note being edited. */
  function placeNote(e) {
    if (busy || !pageReady || gesture || tool !== 'note') return;
    if (noteEdit) {
      safe(deselectObjects)();
      return;
    }
    const p = screenPoint(e);
    safe(() => openNoteEditor({ point: p }))();
  }
  /** The tools that put something where the page is pressed, and what each puts there. */
  const placeOnPress = { text: placeText, note: placeNote };
  // With the Text and Note tools a finger scrolls or zooms the page, as it does in Select mode;
  // a tap (a finger lifted where it came down, which a scroll cancels) adds the text or note.
  let textTouch = null,
    placeTap = null;
  overlay.addEventListener('pointerup', (e) => {
    const touch = textTouch;
    if (touch?.pointerId !== e.pointerId) return;
    textTouch = null;
    if (Math.hypot(e.clientX - touch.clientX, e.clientY - touch.clientY) < 10) placeTap = touch;
  });
  overlay.addEventListener('pointercancel', (e) => {
    if (textTouch?.pointerId === e.pointerId) textTouch = null;
  });
  // The tap's click comes after the focus its press gave the page; what it adds then takes it.
  overlay.addEventListener('click', () => {
    const tap = placeTap;
    placeTap = null;
    if (tap && !viewing()) placeOnPress[tool]?.(tap);
  });
  overlay.addEventListener('pointerdown', (e) => {
    textTouch = placeTap = null;
    if (
      viewing() ||
      busy ||
      !pageReady ||
      gesture ||
      !e.isPrimary ||
      tool === 'select' ||
      e.button !== 0
    )
      return;
    if (placeOnPress[tool] && e.pointerType === 'touch') {
      textTouch = e;
      return;
    }
    e.preventDefault();
    if (placeOnPress[tool]) return placeOnPress[tool](e);
    const p = screenPoint(e);
    if (tool === 'crop') discardCropDraft();
    if (tool === 'measure' && measureMode.value !== 'distance') {
      // Corners clicked on another page are no part of this one.
      if (measurePage !== pageIndex) measurePath = [];
      measurePath.push(pdfPoint(p));
      measurePage = pageIndex;
      drawMeasurePath(p);
      return;
    }
    gesture = {
      pointerId: e.pointerId,
      event: e,
      start: p,
      points: [p],
      type: tool,
      kind: markupKind.value,
      shape:
        tool === 'cshape'
          ? { square: 'rectangle', circle: 'ellipse', cloud: 'rectangle' }[commentShape.value] ||
            commentShape.value
          : shapeSelect.value,
      commentKind: commentShape.value,
      hex: color,
      width: stroke / viewport.userUnit,
      page: pageIndex,
    };
    overlay.setPointerCapture(e.pointerId);
  });
  /** With Shift held, rectangles and ellipses stay regular and lines snap to 45 degrees. */
  function constrainShape(start, end, shape, shift) {
    if (!shift) return end;
    const dx = end.x - start.x,
      dy = end.y - start.y;
    if (shape === 'line' || shape === 'arrow') {
      const length = Math.hypot(dx, dy),
        angle = Math.round(Math.atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
      return { x: start.x + Math.cos(angle) * length, y: start.y + Math.sin(angle) * length };
    }
    const side = Math.min(Math.abs(dx), Math.abs(dy));
    return { x: start.x + Math.sign(dx) * side, y: start.y + Math.sign(dy) * side };
  }
  function previewShape(ctx, shape, a, b) {
    const r = normalizeRect(a, b),
      head =
        shape === 'arrow' ? arrowHead(a, b, ctx.lineWidth, 8 * zoom * viewport.userUnit) : null;
    ctx.beginPath();
    if (shape === 'ellipse')
      ctx.ellipse(
        r.x + r.width / 2,
        r.y + r.height / 2,
        r.width / 2,
        r.height / 2,
        0,
        0,
        2 * Math.PI,
      );
    else if (shape === 'line' || shape === 'arrow') {
      ctx.moveTo(a.x, a.y);
      ctx.lineTo(head?.base.x ?? b.x, head?.base.y ?? b.y);
    } else if (shape === 'check' || shape === 'cross') {
      // Screen space runs downwards, so the mark's box is mirrored from the page version.
      const at = (fx, fy) => [r.x + r.width * fx, r.y + r.height * (1 - fy)];
      if (shape === 'check') {
        ctx.moveTo(...at(0.12, 0.52));
        ctx.lineTo(...at(0.4, 0.18));
        ctx.lineTo(...at(0.9, 0.86));
      } else {
        ctx.moveTo(...at(0.15, 0.85));
        ctx.lineTo(...at(0.85, 0.15));
        ctx.moveTo(...at(0.15, 0.15));
        ctx.lineTo(...at(0.85, 0.85));
      }
    } else ctx.rect(r.x, r.y, r.width, r.height);
    if (shape === 'solid-rectangle') {
      ctx.fill();
      return;
    }
    ctx.stroke();
    if (head) {
      ctx.beginPath();
      ctx.moveTo(head.tip.x, head.tip.y);
      ctx.lineTo(head.left.x, head.left.y);
      ctx.lineTo(head.right.x, head.right.y);
      ctx.closePath();
      ctx.fill();
      ctx.stroke();
    }
  }
  function updateDrawingGesture(e) {
    if (!gesture || e.pointerId !== gesture.pointerId) return;
    gesture.event = e;
    const p =
      gesture.type === 'shape' || gesture.type === 'cshape'
        ? constrainShape(gesture.start, screenPoint(e), gesture.shape, e.shiftKey)
        : screenPoint(e);
    gesture.end = p;
    if (gesture.type === 'ink' || gesture.type === 'pencil') {
      const last = gesture.points.at(-1);
      if (p.x !== last.x || p.y !== last.y) gesture.points.push(p);
    }
    const ctx = clearOverlay();
    ctx.setTransform(overlay.width / viewport.width, 0, 0, overlay.height / viewport.height, 0, 0);
    ctx.strokeStyle = gesture.hex;
    ctx.fillStyle = gesture.hex;
    ctx.lineWidth = gesture.width * zoom * viewport.userUnit;
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';
    if (gesture.type === 'crop') drawCropPreview(ctx, normalizeRect(gesture.start, p));
    else if (['link', 'field'].includes(gesture.type)) {
      const r = normalizeRect(gesture.start, p);
      ctx.fillStyle = getComputedStyle(document.documentElement).getPropertyValue('--brand').trim();
      ctx.globalAlpha = 0.18;
      ctx.fillRect(r.x, r.y, r.width, r.height);
      ctx.globalAlpha = 1;
      ctx.strokeStyle = getComputedStyle(document.documentElement)
        .getPropertyValue('--brand')
        .trim();
      ctx.lineWidth = 1.5;
      ctx.strokeRect(r.x, r.y, r.width, r.height);
    } else if (gesture.type === 'ink' || gesture.type === 'pencil') {
      ctx.beginPath();
      gesture.points.forEach((p, i) => (i ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y)));
      ctx.stroke();
    } else {
      const r = normalizeRect(gesture.start, p);
      if (gesture.type === 'highlight') {
        ctx.globalAlpha = 0.32;
        ctx.fillRect(r.x, r.y, r.width, r.height);
        ctx.globalAlpha = 1;
      } else if (gesture.type === 'measure') {
        previewShape(ctx, 'line', gesture.start, p);
        hint.textContent = measureLabel('distance', [pdfPoint(gesture.start), pdfPoint(p)], {
          ...measureScale,
          userUnit: viewport.userUnit,
        });
      } else if (gesture.type === 'textbox') previewShape(ctx, 'rectangle', gesture.start, p);
      else if (gesture.type === 'callout') previewShape(ctx, 'arrow', p, gesture.start);
      else previewShape(ctx, gesture.shape, gesture.start, p);
    }
  }
  overlay.addEventListener('pointermove', updateDrawingGesture);
  function updateDrawingModifier(e) {
    if (e.key !== 'Shift' || !['shape', 'cshape'].includes(gesture?.type) || e.isComposing) return;
    const { pointerId, clientX, clientY } = gesture.event;
    updateDrawingGesture({ pointerId, clientX, clientY, shiftKey: e.shiftKey });
  }
  window.addEventListener('keydown', updateDrawingModifier);
  window.addEventListener('keyup', updateDrawingModifier);
  async function commitDrawing(operation, permission = 'edit') {
    // Keep the released stroke visible until renderPage paints the PDF and resets
    // the overlay in the same task. Also discard it if saving or rendering fails.
    committingDrawing = true;
    try {
      await mutate(operation, null, permission);
    } finally {
      committingDrawing = false;
      clearOverlay();
    }
  }
  overlay.addEventListener(
    'pointerup',
    safe(async (e) => {
      if (!gesture || e.pointerId !== gesture.pointerId) return;
      const g = gesture;
      updateDrawingGesture(e);
      gesture = null;
      if (COMMENT_TOOLS.includes(g.type)) {
        clearOverlay();
        // A comment shape keeps the Shift constraint its preview showed.
        const end =
          g.type === 'cshape'
            ? constrainShape(g.start, screenPoint(e), g.shape, e.shiftKey)
            : screenPoint(e);
        await placeComment(g, end);
      } else if (g.type === 'field') {
        clearOverlay();
        const end = screenPoint(e);
        if (Math.hypot(end.x - g.start.x, end.y - g.start.y) >= 8)
          await createField(normalizeRect(pdfPoint(g.start), pdfPoint(end)), g.page);
        else {
          // A click places a field of the usual size there, as a drag sizes one: a box
          // centered on the point, other fields starting at it, and all on the page.
          // The usual size is in points; a page with large units (UserUnit) needs fewer of them.
          const [width, height] = (
            ['checkbox', 'radio'].includes(fieldType) ? [14, 14] : [160, 22]
          ).map((points) => points / viewport.userUnit);
          const unit = screenUnit();
          const centered = width === height;
          const at = (value, size, room) =>
            Math.max(0, Math.min(value - (centered ? size / 2 : 0), room - size));
          const start = {
            x: at(g.start.x, width * unit, viewport.width),
            y: at(g.start.y, height * unit, viewport.height),
          };
          await createField(readerRect(start, width, height), g.page);
        }
      } else if (g.type === 'link') {
        clearOverlay();
        const end = screenPoint(e);
        if (Math.hypot(end.x - g.start.x, end.y - g.start.y) < 4) return;
        await placeLink(normalizeRect(pdfPoint(g.start), pdfPoint(end)), g.page);
      } else if (g.type === 'crop') {
        clearOverlay();
        const end = screenPoint(e);
        const screen = normalizeRect(g.start, end);
        if (screen.width < 4 || screen.height < 4) return;
        cropDraft = { page: g.page, screen, rect: normalizeRect(pdfPoint(g.start), pdfPoint(end)) };
        renderCropDraft();
      } else if (g.type === 'ink') {
        // A release may contain a newer sample than the last pointermove, or be
        // the only sample after a quick press. Keep it without turning taps into dots.
        const end = screenPoint(e),
          last = g.points.at(-1);
        if (end.x !== last.x || end.y !== last.y) g.points.push(end);
        if (g.points.length < 2) {
          clearOverlay();
          return;
        }
        const points = g.points.map(pdfPoint);
        await commitDrawing((doc) => drawMark(doc, g.page, { ...g, points }));
      } else {
        const end =
          g.type === 'shape'
            ? constrainShape(g.start, screenPoint(e), g.shape, e.shiftKey)
            : screenPoint(e);
        if (Math.hypot(end.x - g.start.x, end.y - g.start.y) < 4) {
          // A click drops a check mark or cross of a fixed size around the point.
          clearOverlay();
          if (g.type !== 'shape' || !['check', 'cross'].includes(g.shape)) return;
          const center = pdfPoint(g.start),
            half = MARK_SIZE / 2 / viewport.userUnit;
          const rect = {
            x: center.x - half,
            y: center.y - half,
            width: 2 * half,
            height: 2 * half,
          };
          await mutate((doc) => drawOrRedact(doc, g.page, { ...g, rect }));
          return;
        }
        const from = pdfPoint(g.start),
          to = pdfPoint(end);
        const rect = normalizeRect(from, to);
        await commitDrawing(
          (doc) => drawOrRedact(doc, g.page, { ...g, rect, from, to }),
          g.type === 'highlight' && g.kind !== 'redact' ? 'annotate' : 'edit',
        );
      }
    }),
  );
  for (const type of ['pointercancel', 'lostpointercapture'])
    overlay.addEventListener(type, (e) => {
      if (!gesture || e.pointerId !== gesture.pointerId) return;
      // An interrupted gesture must not survive into a later press or release.
      // Normal pointerup clears the gesture before implicit capture loss arrives.
      gesture = null;
      clearOverlay();
    });
  /* ---------- Links ---------- */
  const linkLabel = (url) => {
    try {
      const u = new URL(url);
      if (u.protocol === 'mailto:' || u.protocol === 'tel:') return u.pathname;
      return u.host + (u.pathname !== '/' ? u.pathname : '') + u.search;
    } catch {
      return url;
    }
  };
  /** The page a named navigation action ("NextPage" and the like) goes to from `from`. */
  function namedPage(action, from) {
    const last = pageCount - 1;
    return { FirstPage: 0, LastPage: last, NextPage: from + 1, PrevPage: from - 1 }[action] ?? null;
  }
  async function followLink(link) {
    if (link.readOnly) return;
    if (link.url) {
      window.open(link.url, '_blank', 'noopener');
      return;
    }
    if (link.blocked) {
      toast(
        link.address
          ? 'This link has an address that cannot be opened here.'
          : 'This link opens something that cannot be opened here.',
      );
      return;
    }
    if (link.action) {
      const to = namedPage(link.action, pageIndex);
      if (to >= 0 && to < pageCount && to !== pageIndex) await navigate(to);
      return;
    }
    // Resolving a named destination or page reference can wait on the PDF worker.
    // Claim the navigation now so a newer page or link choice can supersede it.
    const request = (pendingNavigation = { index: pageIndex });
    navigationGeneration++;
    const thisPdf = pdf;
    revealComment = null;
    updateStatus();
    try {
      const target = await destinationTarget(thisPdf, link.dest);
      if (destroyed || pdf !== thisPdf || pendingNavigation !== request) return;
      if (!target) toast('This link points nowhere in the PDF.');
      // A link to a place on this page scrolls there; one to the page itself has arrived.
      else if (target.page !== pageIndex || target.left != null || target.top != null)
        await showDestination(target);
    } finally {
      if (pendingNavigation === request) {
        pendingNavigation = null;
        updateStatus();
      }
    }
  }
  const canEditLink = (link) => access().annotate && !link.readOnly && !link.locked;
  function linkMenuItems(link) {
    const items = [
      {
        permission: 'annotate',
        label: 'Edit link…',
        icon: 'Link',
        disabled: busy || !canEditLink(link),
        onSelect: safe(() => editLink(link)),
      },
      !link.blocked && {
        label: link.url ? 'Open link' : 'Go to linked page',
        icon: link.url ? 'ExternalLink' : 'ArrowRight',
        disabled: link.readOnly,
        onSelect: safe(() => followLink(link)),
      },
      link.url && {
        label: 'Copy link address',
        icon: 'Copy',
        disabled: !access().copy,
        onSelect: safe(async () => {
          requireAccess('copy');
          await copyText(link.url);
          toast('Link address copied.');
        }),
      },
      !link.blocked && { separator: true },
      {
        permission: 'annotate',
        label: 'Remove link',
        icon: 'Unlink',
        disabled: busy || !canEditLink(link),
        onSelect: pageAction(() =>
          mutate((doc) => removeLink(doc, pageIndex, link.id), 'Link removed.', 'annotate'),
        ),
      },
    ].filter(Boolean);
    // Viewing links open on a click; the menu keeps only the reading choices.
    return viewing() ? items.filter((item) => !item.permission && !item.separator) : items;
  }
  /** Where a named page action ("NextPage" and the like) goes, in words. */
  const NAMED_PAGES = {
    FirstPage: 'the first page',
    LastPage: 'the last page',
    NextPage: 'the next page',
    PrevPage: 'the previous page',
  };
  // The page each destination of the PDF on view leads to, found once for its links' names.
  let linkPages = { pdf: null, pages: new Map() };
  function linkPage(dest) {
    if (linkPages.pdf !== pdf) linkPages = { pdf, pages: new Map() };
    const key = JSON.stringify(dest);
    if (!linkPages.pages.has(key)) linkPages.pages.set(key, destinationPage(pdf, dest));
    return linkPages.pages.get(key);
  }
  /** Link targets edit on activation; following a destination is always an explicit action.
   *  In viewing mode a link opens its destination directly, like any PDF reader's link. */
  function renderLinkTargets() {
    const reading = viewing();
    linkTargets.replaceChildren();
    linkTargets.hidden = tool !== 'select';
    if (!viewport) return;
    for (const link of links) {
      const [x0, y0, x1, y1] = link.rect;
      const a = viewport.convertToViewportPoint(x0, y0),
        b = viewport.convertToViewportPoint(x1, y1);
      const width = Math.abs(b[0] - a[0]),
        height = Math.abs(b[1] - a[1]);
      if (width < 1 || height < 1) continue;
      const target = el('button', {
        type: 'button',
        class: 'link-target',
        title: reading
          ? link.blocked || link.readOnly
            ? 'Link options'
            : link.url
              ? 'Open link'
              : 'Go to linked page'
          : canEditLink(link)
            ? 'Edit link'
            : 'Link options',
        'aria-label': link.url
          ? `Link to ${linkLabel(link.url)}`
          : link.blocked
            ? link.address
              ? 'Link with an unsupported address'
              : 'Link with an unsupported action'
            : link.action
              ? `Link to ${NAMED_PAGES[link.action]}`
              : 'Link to another page',
        ...(reading ? {} : { 'aria-haspopup': canEditLink(link) ? 'dialog' : 'menu' }),
        onclick: safe(() => {
          if (busy) return;
          if (reading) return followLink(link);
          if (canEditLink(link)) return editLink(link);
          openMenu({ anchor: target, items: linkMenuItems(link), label: 'Link' });
        }),
      });
      target.dataset.linkId = link.id;
      // A screen reader names the page a link leads to, as a reader's tooltip shows it, once
      // the destination is found; one that leads nowhere keeps the general name.
      if (link.dest && !link.url)
        linkPage(link.dest).then((to) => {
          // A labelled page is named by its label first, as the page caption names it.
          if (to != null && target.isConnected)
            target.setAttribute(
              'aria-label',
              pageLabel(to)
                ? `Link to page ${pageLabel(to)} (${to + 1})`
                : `Link to page ${to + 1}`,
            );
        });
      target.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        const items = linkMenuItems(link);
        if (!items.length) return;
        openMenu({
          anchor: target,
          items,
          label: 'Link',
          x: e.clientX,
          y: e.clientY,
        });
      });
      const left = Math.min(a[0], b[0]),
        top = Math.min(a[1], b[1]);
      Object.assign(target.style, {
        left: `${left}px`,
        top: `${top}px`,
        width: `${width}px`,
        height: `${height}px`,
      });
      // A link over words that wrap (QuadPoints, a box for each line) takes the pointer only
      // over those words: its rectangle spans the lines, and with them other words and links.
      if (link.quads) {
        target.classList.add('is-parted');
        for (let i = 0; i + 8 <= link.quads.length; i += 8) {
          const xs = [],
            ys = [];
          for (let j = i; j < i + 8; j += 2) {
            const [x, y] = viewport.convertToViewportPoint(link.quads[j], link.quads[j + 1]);
            xs.push(x);
            ys.push(y);
          }
          const part = el('span', { class: 'link-part', 'aria-hidden': 'true' });
          Object.assign(part.style, {
            left: `${Math.min(...xs) - left}px`,
            top: `${Math.min(...ys) - top}px`,
            width: `${Math.max(...xs) - Math.min(...xs)}px`,
            height: `${Math.max(...ys) - Math.min(...ys)}px`,
          });
          target.append(part);
        }
      }
      linkTargets.append(target);
    }
  }
  /** Ask where a link should go, then add it over `rect` on page `page`. */
  async function placeLink(rect, page) {
    const choice = await linkDialog();
    if (!choice || destroyed) return;
    await mutate((doc) => addLink(doc, page, { rect, ...choice }), 'Link added.', 'annotate');
    if (!destroyed && tool === 'link') await setTool('select');
  }
  let editingLink = null;
  async function editLink(link) {
    const sourcePage = pageIndex;
    if (editingLink) {
      // Native close() returns focus before its queued close event settles the dialog.
      // Preserve a rapid activation in that gap, after cleanup has restored focus.
      if (!editingLink.dialog || editingLink.dialog.open) return;
      await editingLink.closed;
    }
    if (
      editingLink ||
      busy ||
      destroyed ||
      sourcePage !== pageIndex ||
      link.readOnly ||
      link.locked
    )
      return;
    requireAccess('annotate');
    const version = beginDialogRequest();
    const operation = { dialog: null, closed: null };
    editingLink = operation;
    try {
      await deselectObjects();
      const destination = link.dest
        ? await destinationPage(pdf, link.dest)
        : link.action
          ? Math.min(pageCount - 1, Math.max(0, namedPage(link.action, sourcePage)))
          : null;
      if (!canOpenDialog(version) || sourcePage !== pageIndex) return;
      const initial = { url: link.url || link.address || '', page: destination };
      // Safari does not focus buttons on pointer activation. Give the dialog a
      // stable return target so Escape also allows immediate keyboard editing.
      linkTargets
        .querySelector(`[data-link-id="${CSS.escape(link.id)}"]`)
        ?.focus({ preventScroll: true });
      operation.closed = linkDialog(initial, link, (dialog) => (operation.dialog = dialog));
      const choice = await operation.closed;
      if (!choice || destroyed) return;
      if (choice.remove) {
        await mutate((doc) => removeLink(doc, sourcePage, link.id), 'Link removed.', 'annotate');
        if (!destroyed && document.activeElement === document.body)
          overlay.focus({ preventScroll: true });
        return;
      }
      // Opening, cancelling, or saving an unchanged link must not create history or
      // replace an existing page destination's precise position and zoom.
      if (choice.page != null ? choice.page === initial.page : choice.url === initial.url) return;
      const ordinal = links.findIndex((entry) => entry.id === link.id);
      await mutate(
        (doc) => updateLink(doc, sourcePage, link.id, choice),
        'Link updated.',
        'annotate',
      );
      if (destroyed || sourcePage !== pageIndex) return;
      // Changing a destination preserves link order, but detaching a shared link changes its ID.
      const edited = links.find((entry) => entry.id === link.id) || links[ordinal];
      if (edited && document.activeElement === document.body)
        linkTargets
          .querySelector(`[data-link-id="${CSS.escape(edited.id)}"]`)
          ?.focus({ preventScroll: true });
    } finally {
      if (editingLink === operation) editingLink = null;
    }
  }
  function linkDialog(initial = null, link = null, onOpen) {
    return new Promise((resolve) => {
      let result = null;
      const url = el('input', {
        class: 'input',
        id: 'link-url',
        inputmode: 'url',
        placeholder: 'example.com/page',
        value: initial?.url || '',
        autocomplete: 'off',
        'aria-label': 'Web address to link to',
      });
      const pageNumber = el('input', {
        type: 'number',
        class: 'input',
        id: 'link-page',
        min: 1,
        max: pdf.numPages,
        step: 1,
        value: initial?.page != null ? initial.page + 1 : Math.min(pdf.numPages, pageIndex + 2),
        'aria-label': 'Page to link to',
      });
      const kind = (value, label, checked) =>
        el(
          'label',
          { class: 'choice-row' },
          el('input', { type: 'radio', name: 'link-kind', value, checked }),
          el('span', {}, label),
        );
      const isPage = initial?.page != null;
      const webChoice = kind('url', 'Web address', !isPage),
        pageChoice = kind('page', 'Page in this PDF', isPage);
      url.addEventListener('input', () => {
        webChoice.querySelector('input').checked = true;
      });
      pageNumber.addEventListener('input', () => {
        pageChoice.querySelector('input').checked = true;
      });
      const list = el(
        'div',
        { class: 'choice-list', role: 'radiogroup', 'aria-label': 'Link target' },
        el('div', { class: 'choice-with-input' }, webChoice, url),
        el('div', { class: 'choice-with-input' }, pageChoice, pageNumber),
      );
      const form = el('form', { class: 'stack', novalidate: true }, list);
      const apply = () => {
        const web = list.querySelector('input:checked')?.value !== 'page';
        try {
          if (web) {
            if (initial && url.value === initial.url && initial.page == null) {
              dialog.close();
              return;
            }
            result = { url: normalizeUrl(url.value) };
          } else {
            const to = Number(pageNumber.value);
            if (!Number.isInteger(to) || to < 1 || to > pdf.numPages)
              throw new Error(`Choose a page between 1 and ${pdf.numPages}.`);
            result = { page: to - 1 };
          }
        } catch (error) {
          toast(error.message, { error: true });
          (web ? url : pageNumber).focus();
          return;
        }
        dialog.close();
      };
      form.onsubmit = (e) => {
        e.preventDefault();
        apply();
      };
      const actions = [
        button('Cancel', null, () => dialog.close()),
        button(initial ? 'Save link' : 'Add link', 'Link', apply, 'btn primary'),
      ];
      if (link && !link.blocked)
        actions.unshift(
          button(
            link.url ? 'Open link' : 'Go to linked page',
            link.url ? 'ExternalLink' : 'ArrowRight',
            safe(() => {
              dialog.close();
              return followLink(link);
            }),
          ),
        );
      // Also here, not only in the link's right-click menu: a phone or a keyboard on a Mac
      // has no way to open that menu, and the link could not be removed.
      if (link)
        actions.unshift(
          button(
            'Remove link',
            'Unlink',
            () => {
              result = { remove: true };
              dialog.close();
            },
            'btn danger',
          ),
        );
      const dialog = modal(initial ? 'Edit link' : 'Add link', form, actions);
      dialog.addEventListener('close', () => resolve(result), { once: true });
      onOpen?.(dialog);
      (isPage ? pageNumber : url).focus();
    });
  }
  /* ---------- Crop mode ---------- */
  /** Dim everything outside the kept area and outline it. */
  function drawCropPreview(ctx, r) {
    ctx.save();
    ctx.fillStyle = 'rgba(17, 17, 17, 0.45)';
    ctx.beginPath();
    ctx.rect(0, 0, viewport.width, viewport.height);
    ctx.rect(r.x, r.y, r.width, r.height);
    ctx.fill('evenodd');
    ctx.setLineDash([6, 4]);
    ctx.lineWidth = 1.5;
    ctx.strokeStyle = getComputedStyle(document.documentElement).getPropertyValue('--brand').trim();
    ctx.strokeRect(r.x, r.y, r.width, r.height);
    ctx.restore();
  }
  function discardCropDraft() {
    cropDraft = null;
    properties.clear('crop');
  }
  /** Dim the page around the kept area. */
  function drawCropDraft() {
    const ctx = clearOverlay();
    ctx.setTransform(overlay.width / viewport.width, 0, 0, overlay.height / viewport.height, 0, 0);
    drawCropPreview(ctx, cropDraft.screen);
  }
  /** Show the kept area with the choice of cropping this page or all of them. */
  function renderCropDraft() {
    if (!cropDraft || cropDraft.page !== pageIndex || !viewport) return;
    drawCropDraft();
    const panel = el(
      'div',
      { class: 'crop-panel', role: 'group', 'aria-label': 'Crop area' },
      button(
        'Crop this page',
        'Crop',
        safe(() => applyCrop([cropDraft.page])),
        'btn primary',
      ),
      button(
        'Crop all pages',
        'Files',
        safe(() => applyCrop(Array.from({ length: pdf.numPages }, (_, i) => i))),
        'btn',
      ),
      iconButton('Discard crop area', 'X', () => {
        discardCropDraft();
        clearOverlay();
        overlay.focus({ preventScroll: true });
      }),
    );
    properties.show('crop', 'Crop', panel);
    panel.querySelector('button').focus({ preventScroll: true });
  }
  async function applyCrop(indices) {
    const draft = cropDraft;
    if (!draft || busy) return;
    // The reload after the change drops the draft; a refused crop keeps it for another try.
    await mutate(
      (doc) => cropPages(doc, indices, cropMargins(doc, draft.page, draft.rect)),
      indices.length > 1 ? `All ${indices.length} pages cropped.` : 'Page cropped.',
    );
    if (!destroyed && tool === 'crop') await setTool('select');
  }
  /** Crop by typed margins: the keyboard's way into cropping, and exact when it matters. */
  function cropDialog() {
    if (!pdf) return;
    const fields = ['top', 'right', 'bottom', 'left'].map((key) => {
      const input = el('input', {
        type: 'number',
        class: 'input',
        min: 0,
        step: 'any',
        value: 0,
        required: true,
      });
      return {
        key,
        input,
        row: labeled(`crop-${key}`, `${key[0].toUpperCase()}${key.slice(1)} (pt)`, input),
      };
    });
    // Every page can be chosen at once, as the crop area offers; the current page stays first.
    const choices = pageChoices('crop-pages', pdf.numPages, { all: true, start: 'current' });
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'Trim these margins from the edges of the page as you see it. The content stays in the file; Remove crop shows the full page again.',
      ),
      el('div', { class: 'field-grid' }, ...fields.map((f) => f.row)),
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      if (!form.reportValidity()) return;
      const margins = Object.fromEntries(fields.map((f) => [f.key, Number(f.input.value)]));
      const indices = choices.indices();
      // A range can name a page twice; "All" is said only when every page was chosen.
      const count = new Set(indices).size;
      const committed = await mutateDialog(
        d,
        (doc) => cropPages(doc, indices, margins),
        count === 1
          ? 'Page cropped.'
          : count === pdf.numPages
            ? `All ${count} pages cropped.`
            : `${count} pages cropped.`,
      );
      if (committed && !destroyed && tool === 'crop') await setTool('select');
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Crop pages', form, [
      button('Cancel', null, () => d.close()),
      button('Crop', 'Crop', apply, 'btn primary'),
    ]);
    fields[0].input.focus();
  }
  function textBox(run) {
    const m = matrix(viewport.transform, run.transform);
    const size = Math.hypot(m[2], m[3]);
    return {
      x: m[4] + m[2] * run.ascent,
      y: m[5] + m[3] * run.ascent,
      size,
      width: Math.max(8, (run.advance / run.state.size) * size),
      height: Math.max(size, (run.ascent - run.descent) * size),
      transform: `matrix(${m[0] / size},${m[1] / size},${-m[2] / size},${-m[3] / size},0,0)`,
    };
  }
  const textViewportPoint = (e) => {
    const rect = paper.getBoundingClientRect();
    return [
      ((e.clientX - rect.left) * viewport.width) / rect.width,
      ((e.clientY - rect.top) * viewport.height) / rect.height,
    ];
  };
  const textPointerPoint = (e) => viewport.convertToPdfPoint(...textViewportPoint(e));
  function textCaretAtPdfPoint(edit, point) {
    const position = viewport.convertToViewportPoint(...point);
    const rect = paper.getBoundingClientRect();
    placeTextCaret(edit.input, {
      clientX: rect.left + (position[0] * rect.width) / viewport.width,
      clientY: rect.top + (position[1] * rect.height) / viewport.height,
    });
  }
  // A dock opening on a small screen can occupy the first click's location.
  // Keep native multi-click ownership with the selected text instead of letting
  // the newly inserted properties intercept the second click (or activate Delete).
  let textClickOwner = null;
  const dockInterceptsTextClick = (e) =>
    e.detail === 2 &&
    textClickOwner?.edit === textEdit &&
    textEdit &&
    !textEdit.editing &&
    properties.root.contains(e.target);
  editorRoot.addEventListener(
    'mousedown',
    (e) => {
      if (dockInterceptsTextClick(e)) e.preventDefault();
    },
    true,
  );
  editorRoot.addEventListener(
    'click',
    (e) => {
      if (dockInterceptsTextClick(e)) {
        e.preventDefault();
        e.stopPropagation();
        const { edit, point } = textClickOwner;
        textClickOwner = null;
        setTextEditing(edit, true);
        revealEditor(edit.input);
        textCaretAtPdfPoint(edit, point);
      } else if (e.detail === 1) {
        textClickOwner =
          textEdit && e.target.closest('.text-targets, .text-edit-handles')
            ? { edit: textEdit, point: textPointerPoint(e) }
            : null;
      }
    },
    true,
  );
  function cancelTextSelection() {
    textSelectionVersion++;
    textClickOwner = null;
    textPointer?.edit?.positionControl.cancel();
    textPointer = null;
  }
  function beginTextSelection(e, run) {
    if (tool !== 'select' || busy || !pageReady || e.button !== 0 || !e.isPrimary) return;
    e.preventDefault();
    e.stopPropagation();
    cancelTextSelection();
    const request = (textPointer = {
      start: e,
      last: e,
      from: textPointerPoint(e),
      page: pageIndex,
      ended: false,
      editingPoint: null,
      edit: null,
      focusFrom: document.activeElement,
    });
    textTargets.setPointerCapture(e.pointerId);
    safe(async () => {
      let edit;
      try {
        edit = await textDialog(null, run, { editing: false, reveal: false });
      } finally {
        if (!edit && textPointer === request) textPointer = null;
      }
      if (textPointer !== request || !edit || request.page !== pageIndex || tool !== 'select')
        return;
      request.edit = edit;
      const focus =
        canFocusSelection(request.focusFrom) ||
        edit.handles.contains(document.activeElement) ||
        edit.input.contains(document.activeElement);
      edit.positionControl.begin(request.start, { capture: false, from: request.from, focus });
      edit.positionControl.drag(request.last);
      if (request.editingPoint) setTextEditing(edit, true, request.editingPoint, { focus });
      if (request.ended) {
        textPointer = null;
        edit.positionControl.end(request.last);
      }
    })();
  }
  workspace.addEventListener(
    'pointerdown',
    (e) => {
      const request = textPointer;
      if (
        !request?.ended ||
        e.button !== 0 ||
        !e.isPrimary ||
        e.timeStamp - request.start.timeStamp > 500 ||
        Math.hypot(e.clientX - request.start.clientX, e.clientY - request.start.clientY) > 4
      )
        return;
      // Own the second press at the workspace level: saving the preceding box
      // clears its text targets during rendering, so this press may hit the page
      // underneath. It must still edit the pending selection, not deselect it.
      e.preventDefault();
      e.stopPropagation();
      request.editingPoint = e;
    },
    true,
  );
  textTargets.addEventListener('pointermove', (e) => {
    if (textPointer?.start.pointerId !== e.pointerId || textPointer.ended) return;
    textPointer.last = e;
    textPointer.edit?.positionControl.drag(e);
  });
  textTargets.addEventListener('pointerup', (e) => {
    const request = textPointer;
    if (request?.start.pointerId !== e.pointerId || request.ended) return;
    request.last = e;
    request.ended = true;
    if (request.edit) {
      textPointer = null;
      request.edit.positionControl.end(e);
    }
  });
  textTargets.addEventListener('click', (e) => {
    if (tool !== 'select' || e.detail < 2) return;
    // The second click may arrive before the preceding text box finishes saving.
    if (textPointer) {
      textPointer.editingPoint = e;
      if (textPointer.edit) setTextEditing(textPointer.edit, true, e);
    } else if (textEdit && !textEdit.editing) setTextEditing(textEdit, true, e);
  });
  for (const type of ['pointercancel', 'lostpointercapture'])
    textTargets.addEventListener(type, (e) => {
      if (textPointer?.start.pointerId === e.pointerId && !textPointer.ended) cancelTextSelection();
    });
  function setTextEditing(edit, editing, point, { focus = true } = {}) {
    if (textEdit !== edit) return;
    edit.editing = editing;
    edit.handles.classList.toggle('is-typing', editing);
    edit.input.classList.toggle('text-object-selected', !editing);
    if (edit.input.tagName === 'TEXTAREA') edit.input.readOnly = !editing;
    else edit.input.contentEditable = String(editing);
    edit.input.setAttribute('aria-readonly', String(!editing));
    edit.input.tabIndex = editing ? 0 : -1;
    syncTextTouch();
    layoutTextEdit();
    if (focus && editing) {
      edit.input.focus({ preventScroll: true });
      if (point) placeTextCaret(edit.input, point);
      else edit.input.select();
    } else if (focus) edit.positionControl.handle.focus({ preventScroll: true });
    syncStyleButtons();
  }
  /**
   * Finds `edit`'s text once it is saved and the page indexed again: the editable run with its
   * words (spaces aside, as wrapping moves them) nearest where it was.
   */
  function savedTextRun(edit) {
    const text = drawnText(edit, edit.input.value).replace(/\s/g, '');
    const anchor = edit.run
      ? [edit.run.transform[4] + edit.offset[0], edit.run.transform[5] + edit.offset[1]]
      : [edit.point.x, edit.point.y];
    return () => {
      const candidates = textRuns.filter(
        (run) => run.editable && run.text.replace(/\s/g, '') === text,
      );
      candidates.sort(
        (a, b) =>
          Math.hypot(a.transform[4] - anchor[0], a.transform[5] - anchor[1]) -
          Math.hypot(b.transform[4] - anchor[0], b.transform[5] - anchor[1]),
      );
      return candidates[0];
    };
  }
  /**
   * Show `size` (points) in the Text size list. The list offers the usual sizes and this one: the
   * odd sizes of text selected before (9.26 pt, 13.55 pt…) leave it rather than pile up.
   */
  function showTextSize(size) {
    for (const option of sizeInput.querySelectorAll('option[data-text-size]'))
      if (Number(option.value) !== size) option.remove();
    if (![...sizeInput.options].some((option) => Number(option.value) === size)) {
      const larger = [...sizeInput.options].find((option) => Number(option.value) > size);
      sizeInput.insertBefore(
        el('option', { value: size, 'data-text-size': '' }, `${size} pt`),
        larger || null,
      );
    }
    sizeInput.value = String(size);
  }
  /**
   * A field in the text's properties that takes any size typed, such as 14 pt, where the Text
   * size list offers only the usual ones. Both show the size the text has.
   */
  function textSizeControl(edit) {
    const current = () => Number((edit.size * edit.physicalScale).toFixed(2));
    const field = el('input', {
      type: 'number',
      step: 'any',
      required: true,
      // Text smaller or larger than the usual range still opens as it is.
      min: String(Math.min(1, current())),
      max: String(Math.max(1000, current())),
      'aria-label': 'Font size in points',
      title: 'Type any size in points, such as 14.',
    });
    let shown;
    const sync = () => {
      if (document.activeElement === field) return;
      shown = String(current());
      field.value = shown;
    };
    field.oninput = updateStatus;
    field.onchange = () => {
      if (!field.checkValidity() || textEdit !== edit) return;
      textSize = Number(field.value);
      edit.size = textSize / edit.physicalScale;
      showTextSize(textSize);
      shown = field.value;
      layoutTextEdit();
      updateStatus();
    };
    sync();
    return {
      root: el('div', { class: 'text-position-controls' }, el('label', {}, 'Size', field, 'pt')),
      sync,
      get pending() {
        return field.value !== shown;
      },
      validate: () => {
        if (!field.reportValidity())
          throw new Error(`Choose a text size from ${field.min} to ${field.max} pt.`);
      },
    };
  }
  async function checkpointText(edit) {
    // Typing remains one native undo session. Object drags are individual document edits.
    if (textEdit !== edit || edit.editing || !pendingTextEdit()) return;
    const version = textSelectionVersion,
      page = pageIndex,
      selectedTool = tool;
    const focusedHandle = edit.handles.contains(document.activeElement)
      ? document.activeElement.getAttribute('aria-label')
      : null;
    const saved = savedTextRun(edit);
    textCheckpoint = edit;
    try {
      await finishTextEdit();
      if (
        destroyed ||
        textEdit ||
        textPointer ||
        version !== textSelectionVersion ||
        page !== pageIndex ||
        tool !== selectedTool
      )
        return;
      const run = saved();
      if (run) {
        const focus =
          document.activeElement === document.body || document.activeElement === overlay;
        const restored = await textDialog(null, run, {
          editing: false,
          reveal: false,
          focus,
        });
        if (focus && focusedHandle && restored)
          [...restored.handles.querySelectorAll('button')]
            .find((handle) => handle.getAttribute('aria-label') === focusedHandle)
            ?.focus({ preventScroll: true });
      }
    } finally {
      textCheckpoint = null;
      if (!textEdit) {
        properties.clear('text');
        syncStyleButtons();
        refitPage();
      }
    }
  }
  async function deselectObjects() {
    cancelTextSelection();
    await finishDrafts();
    pageImages.close();
    selectedHighlight = null;
    renderHighlightTargets();
    refitPage();
  }
  workspace.addEventListener('scroll', () => {
    // Scrolling moves the document under a stationary captured pointer. Refresh
    // from its last client position, using the page's current coordinate transform.
    textEdit?.positionControl.refresh();
    textEdit?.widthControl?.refresh();
    pageImages.refresh();
    if (gesture) updateDrawingGesture(gesture.event);
  });
  /** Whether a press lets go of the text, note, markup or object selected or edited beside it. */
  const pressesAway = (e) =>
    e.button === 0 &&
    e.isPrimary &&
    (!busy || finishingText || !!pageImages.selected) &&
    !e.target.closest(
      '.text-target, .text-edit-handles, .page-text-input, .image-target, .path-target, .image-controls button, .note-target, .highlight-target, .form-widget, .link-target, .drawing-overlay.active',
    ) &&
    !!(
      textEdit ||
      finishingText ||
      noteEdit ||
      pageImages.selected ||
      pageImages.active ||
      selectedHighlight ||
      textPointer
    );
  // A finger put down beside the selection may be starting to scroll or pinch the page rather
  // than tapping away from it: what is selected or being typed stays until the finger lifts from
  // a tap. Letting go at once closed a note or a text edit (and its keyboard) whenever the page
  // was scrolled, and a pinch then found the editor busy saving and did not zoom.
  let touchAway = null;
  workspace.addEventListener('pointerup', (e) => {
    const tap = touchAway;
    if (tap?.id !== e.pointerId) return;
    touchAway = null;
    if (Math.hypot(e.clientX - tap.x, e.clientY - tap.y) < 10) letGo(e);
  });
  workspace.addEventListener('pointercancel', (e) => {
    if (touchAway?.id === e.pointerId) touchAway = null;
  });
  workspace.addEventListener('pointerdown', (e) => {
    if (e.pointerType !== 'touch') return letGo(e);
    // A second finger makes it a pinch.
    if (!e.isPrimary) return void (touchAway = null);
    touchAway = { id: e.pointerId, x: e.clientX, y: e.clientY };
    // The field being typed in keeps the focus, and the keyboard, meanwhile.
    if (pressesAway(e)) e.preventDefault();
  });
  function letGo(e) {
    // A press anywhere else lets go of a selected comment.
    if (annotationLayer.selected && !e.target.closest('.annotation-target'))
      annotationLayer.clear();
    if (!pressesAway(e)) return;
    e.preventDefault();
    safe(async () => {
      const priorFocus = document.activeElement;
      await deselectObjects();
      if (
        document.activeElement === document.body ||
        document.activeElement === overlay ||
        document.activeElement === priorFocus
      )
        workspace.focus({ preventScroll: true });
    })();
  }
  // Each run's target, so the keyboard can return to the text it was editing.
  let textTargetOf = new WeakMap();
  // A finger on text not yet selected scrolls or zooms the page, as it does anywhere else on
  // it; a tap selects the text (the run is kept here for the click), and a finger then moves
  // it. Only the selected text's target takes a finger's drag (see .text-movable).
  function syncTextTouch() {
    const target =
      tool === 'select' && textEdit && !textEdit.editing ? textTargetOf.get(textEdit.run) : null;
    if (target === movableTextTarget) return;
    movableTextTarget?.classList.remove('text-movable');
    target?.classList.add('text-movable');
    movableTextTarget = target;
  }
  /**
   * Cancel the text draft from the keyboard. Like a picture or shape, the text hands the
   * keyboard back to its own target, so Tab and Enter carry on from there; new text, or text
   * whose target is gone, leaves it on the page (`fallback`).
   */
  function leaveTextEdit(fallback) {
    const run = textEdit?.run;
    const done = finishTextEdit(false);
    fallback.focus({ preventScroll: true });
    safe(async () => {
      await done;
      const target = run && textTargetOf.get(run);
      if (
        target?.isConnected &&
        [document.body, workspace, overlay].includes(document.activeElement)
      )
        target.focus({ preventScroll: true });
    })();
  }
  function renderTextTargets() {
    textTargets.replaceChildren();
    textTargetOf = new WeakMap();
    movableTextTarget = null;
    const hidden = viewing() || !['text', 'select'].includes(tool) || !access().edit;
    textTargets.hidden = hidden;
    textTargets.classList.toggle('select-text-objects', tool === 'select' && !viewing());
    if (hidden) return;
    for (const run of textRuns) {
      if (!run.text.trim() || !run.editable) continue;
      const box = textBox(run);
      if (!Number.isFinite(box.size) || box.size < 1) continue;
      const target = el('button', {
        class: 'text-target',
        type: 'button',
        'aria-label': `Edit text: ${readingOrder(run.text)?.text ?? run.text}`,
        title: 'Edit text',
        onclick: safe(async (e) => {
          const tapped = touchedText === run;
          touchedText = null;
          if (tool === 'select' && tapped) {
            // The second tap of a double tap types in the text, even while the first one is
            // still saving the text selected before.
            if (textTap?.run === run && e.detail > 1) textTap.editing = e;
            if (e.detail !== 1) return;
            const request = (textTap = { run, editing: null });
            try {
              const edit = await textDialog(null, run, { editing: false, reveal: false });
              if (edit && request.editing && textTap === request)
                setTextEditing(edit, true, request.editing);
            } finally {
              if (textTap === request) textTap = null;
            }
            return;
          }
          if (tool !== 'text' && e.detail) return;
          const point = e.detail ? textPointerPoint(e) : null;
          const edit = await textDialog(null, run, {
            editing: tool === 'text',
            reveal: !e.detail,
          });
          if (edit && point) {
            // A compact toolbar can lose a row when the placement button is hidden.
            // Keep the caret at the same PDF location even if the page shifts on screen.
            textCaretAtPdfPoint(edit, point);
          }
        }),
      });
      textTargetOf.set(run, target);
      target.addEventListener('pointerdown', (e) => {
        touchedText = null;
        if (e.pointerType === 'touch' && tool === 'select' && target !== movableTextTarget) {
          if (e.isPrimary && e.button === 0) touchedText = run;
          return;
        }
        beginTextSelection(e, run);
      });
      Object.assign(target.style, {
        left: `${box.x}px`,
        top: `${box.y}px`,
        width: `${box.width}px`,
        height: `${box.height}px`,
        transform: box.transform,
      });
      textTargets.append(target);
    }
    syncTextTouch();
  }
  let finishingForms;
  /** Saves the words typed into the selected comment's Comment field, which saves on change. */
  let annotationTextDraft = null;
  async function finishDrafts(skipImages = false, { noteMoving = false } = {}) {
    await annotationLayer.finish();
    // A note's move is saved first (it saves the other drafts, without waiting for itself).
    if (!noteMoving && (noteNudge || noteMove)) await saveNoteNudge();
    // A save or download from the keyboard leaves the field focused, so its change is not yet
    // saved; the words typed go out with the PDF too.
    await annotationTextDraft?.();
    if (!skipImages) await pageImages.finish();
    await finishTextEdit();
    await finishNoteEdit();
    if (finishingForms) return finishingForms;
    if (!pageForms.draft.dirty) {
      pageForms.clearHistory();
      return;
    }
    if (busy || destroyed) throw new Error('Please wait for the current edit to finish.');
    const priorFocus = document.activeElement;
    const snapshot = pageForms.draft.snapshot();
    const values = pageForms.draft.values;
    pageForms.rememberFocus();
    pageForms.draft.reset();
    // Keep a baseline if the PDF operation is a no-op and does not trigger a reload.
    pageForms.draft.base = new Map([...snapshot.base, ...snapshot.changes]);
    finishingForms = (async () => {
      try {
        await mutate((doc) => fillFields(doc, values), null, 'fill');
        pageForms.clearError();
      } catch (error) {
        pageForms.restore(snapshot);
        pageForms.showError(error.message, {
          field: error.field,
          focus:
            document.activeElement === document.body ||
            document.activeElement === priorFocus ||
            pageForms.owns(document.activeElement),
        });
        updateStatus();
        throw error;
      } finally {
        finishingForms = null;
      }
    })();
    return finishingForms;
  }
  function finishTextEdit(apply = true) {
    if (finishingText) return finishingText;
    if (!textEdit) return Promise.resolve();
    finishingText = commitTextEdit(apply).finally(() => {
      finishingText = null;
    });
    return finishingText;
  }
  async function commitTextEdit(apply = true) {
    const edit = textEdit;
    if (!edit) return;
    if (busy) throw new Error('Please wait for the current edit to finish.');
    const priorFocus = document.activeElement;
    if (apply) {
      // Finishing from the keyboard can leave a numeric field focused. Blur it to
      // deliver its pending native change before reading the draft.
      const field = document.activeElement;
      if (edit.panel.contains(field) && field.matches('input')) field.blur();
      edit.positionControl.validate();
      edit.widthControl?.validate();
      edit.sizeControl?.validate();
      if (hasCjkText(edit.input.value)) {
        await loadDraftCjkFaces(edit);
        if (textEdit !== edit) return;
        layoutTextEdit();
      }
    }
    // New text is saved line by line as it wrapped at the page edge.
    let value = drawnText(
      edit,
      edit.run || !apply ? edit.input.value : wrappedTextareaValue(edit.input),
    );
    let segments = drawnSegments(edit, edit.input.segments?.());
    const paragraphChanged =
      edit.run?.paragraph &&
      (value !== edit.run.text ||
        JSON.stringify(segments) !== JSON.stringify(edit.run.segments) ||
        Math.abs(edit.size - edit.run.state.size) > 1e-8 ||
        Math.abs(edit.width - edit.originalWidth) > 1e-8 ||
        edit.hex !== textColor(edit.run) ||
        styleChanged(edit));
    const fontStyle = styleChanged(edit)
      ? {
          ...(edit.bold !== edit.original.bold && { bold: edit.bold }),
          ...(edit.italic !== edit.original.italic && { italic: edit.italic }),
        }
      : undefined;
    const flow = apply && paragraphChanged ? edit.input.exportLayout() : null;
    if (flow) {
      value = drawnText(edit, flow.text);
      segments = drawnSegments(edit, flow.segments);
    }
    const lineOffsets =
      flow?.lineOffsets ??
      (apply && !edit.run?.paragraph && value.includes('\n')
        ? edit.input.measureLayout?.().lineOffsets
        : undefined);
    if (!apply || (!edit.run && !value.trim())) {
      clearTextPreview(edit);
      textEdit = null;
      edit.panel.remove();
      edit.input.remove();
      edit.handles.remove();
      properties.clear('text');
      syncStyleButtons();
      updateStatus();
      refitPage();
      return;
    }
    textEdit = null;
    // Keep the draft and its erased-source background over the old page until the
    // replacement is painted. Removing them first briefly resurrected the old words.
    // WebKit can keep editing a focused inert input. Release its native editing
    // focus before locking the draft, so keystrokes cannot change a value already saving.
    if (edit.input.contains(document.activeElement)) document.activeElement.blur();
    edit.input.inert = edit.panel.inert = edit.handles.inert = true;
    edit.previewController?.abort();
    edit.previewController = null;
    try {
      await mutate(
        (doc) =>
          edit.run
            ? replaceTextGroup(doc, edit.page, edit.run, value, {
                segments,
                lineOffsets,
                reflow: Boolean(flow),
                paragraph: flow
                  ? {
                      width: edit.width / edit.physicalScale / edit.widthScale,
                      leading: edit.run.paragraph.leading,
                      softBreaks: flow.softBreaks,
                      indent: edit.run.paragraph.indent,
                      align: edit.run.paragraph.align,
                    }
                  : undefined,
                size: edit.size,
                hex: edit.hex,
                offset: edit.offset,
                fontStyle,
                underline: edit.underline,
                strikethrough: edit.strikethrough,
              })
            : addText(doc, edit.page, {
                text: value,
                ...edit.point,
                size: edit.size,
                hex: edit.hex,
                rotation: edit.rotation,
                variant: textVariant(edit.bold, edit.italic),
                underline: edit.underline,
                strikethrough: edit.strikethrough,
              }),
        null,
        'edit',
        { retainScale: properties.switching },
      );
    } catch (error) {
      textEdit = edit;
      edit.input.inert = edit.panel.inert = edit.handles.inert = false;
      syncStyleButtons();
      if (!edit.background) startTextPreview(edit);
      edit.error.textContent = t(error.message);
      edit.error.hidden = false;
      layoutTextEdit();
      if (document.activeElement === document.body || document.activeElement === priorFocus)
        edit.input.focus();
      updateStatus();
      throw error;
    }
    clearTextPreview(edit);
    edit.panel.remove();
    edit.input.remove();
    edit.handles.remove();
    if (textCheckpoint !== edit) {
      properties.clear('text');
      syncStyleButtons();
      // A no-op commit does not reload, so apply any window resize that the draft deferred.
      refitPage();
    }
    // Return lost focus to the page. External output actions manage their own focus
    // recovery, and a control reached while saving must keep its focus.
    const inDraft = [edit.input, edit.panel, edit.handles].some((part) =>
      part.contains(priorFocus),
    );
    if (!destroyed && document.activeElement === document.body) {
      // A control pressed outside the draft (a tool, say) was turned off while the edit saved,
      // which dropped its focus; it takes the focus back, as it keeps it with no draft open.
      if (
        !inDraft &&
        !saving &&
        !downloading &&
        priorFocus instanceof HTMLButtonElement &&
        priorFocus.isConnected &&
        !priorFocus.disabled &&
        editorRoot.contains(priorFocus)
      )
        priorFocus.focus({ preventScroll: true });
      else if (inDraft || (!saving && !downloading)) overlay.focus({ preventScroll: true });
    }
  }
  function textDialog(...args) {
    return selectionProperties(() => openTextEditor(...args));
  }
  async function openTextEditor(
    p,
    run = null,
    { editing = true, reveal = true, focus = true } = {},
  ) {
    const focusFrom = document.activeElement;
    const version = ++textSelectionVersion;
    if (finishingText) await finishingText;
    if (busy || !pageReady || destroyed || version !== textSelectionVersion) return;
    await finishDrafts();
    if (destroyed || version !== textSelectionVersion || !['select', 'text'].includes(tool)) return;
    pageImages.close();
    annotationLayer.clear();
    selectedHighlight = null;
    renderHighlightTargets();
    // A preceding edit reloads the PDF, so use the freshly indexed target.
    if (run)
      run = textRuns.find(
        (candidate) =>
          candidate.text === run.text &&
          candidate.transform.every((n, i) => Math.abs(n - run.transform[i]) < 0.0001),
      );
    if (!run && !p) return;
    const pageRect = paper.getBoundingClientRect();
    const box = run
      ? textBox(run)
      : {
          x: p.x,
          y: p.y - textSize * zoom * 0.85,
          size: textSize * zoom,
          width: Math.min(240, viewport.width - p.x),
          height: textSize * zoom * 1.35,
          transform: 'none',
        };
    const reading = run && readingOrder(run.text, run.segments);
    const input = run?.parts
      ? textLineInput(reading ? { ...run, text: reading.text, segments: reading.segments } : run)
      : el('textarea', {
          class: 'page-text-input',
          rows: 1,
          // No maxlength: a browser cuts a long paste short without a word; saving says why
          // text is too long and keeps the whole draft for shortening.
          'aria-label': run ? 'Edit text' : 'Text to add',
          placeholder: run ? '' : 'Type your text',
          spellcheck: true,
          // New text wraps at the page edge rather than running off the page.
          wrap: run ? 'off' : 'soft',
        });
    if (reading) {
      // Lay the line out in its own direction, still starting where the PDF's glyphs start.
      input.dir = reading.direction;
      input.style.textAlign = 'left';
    }
    if (!run?.parts) {
      input.value = reading?.text ?? (run?.text || '');
      // Tabs from a copied table have no glyph in the text fonts; they paste as spaces, and
      // the other line breaks apps copy paste as line breaks.
      input.addEventListener('paste', (e) => {
        const text = e.clipboardData?.getData('text/plain') ?? '';
        if (!needsDraftText(text)) return;
        e.preventDefault();
        document.execCommand('insertText', false, draftText(text));
      });
    }
    Object.assign(input.style, {
      left: `${box.x}px`,
      top: `${box.y}px`,
      width: `${Math.max(80, box.width + 12)}px`,
      height: `${Math.max(28, box.height + 4)}px`,
      fontSize: `${box.size}px`,
      fontFamily: run?.fontFamily || 'Noto Sans, sans-serif',
      transform: box.transform,
    });
    input.addEventListener('input', () => {
      if (textEdit?.input === input) applyDraftStyle(textEdit);
      layoutTextEdit();
      updateStatus();
    });
    input.addEventListener('keydown', (e) => {
      // Escape belongs to the input method while it is composing a character.
      if (e.isComposing) return;
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        leaveTextEdit(overlay);
      }
    });
    const error = el('p', { class: 'text-edit-error', role: 'alert', hidden: true });
    const panel = el(
      'div',
      { class: 'text-edit-actions', role: 'group', 'aria-label': 'Text properties' },
      el(
        'div',
        { class: 'text-edit-buttons' },
        button(
          'Delete',
          'Trash2',
          safe(async () => {
            input.value = '';
            await finishDrafts();
          }),
          'btn danger',
          { 'aria-label': 'Delete text' },
        ),
      ),
      error,
    );
    textEdit = {
      input,
      panel,
      error,
      run,
      direction: reading?.direction,
      editing,
      offset: [0, 0],
      page: pageIndex,
      point: p && pdfPoint(p),
      anchor: p,
      physicalScale: run
        ? (Math.hypot(run.transform[2], run.transform[3]) / run.state.size) * viewport.userUnit
        : viewport.userUnit,
      size: run?.state.size || textSize / viewport.userUnit,
      hex: run ? textColor(run) : color,
      rotation: viewport.rotation,
      bold: run ? runStyle(run, isBoldRun) : textBold,
      italic: run ? runStyle(run, isItalicRun) : textItalic,
      underline: run ? Boolean(run.underline) : textUnderline,
      strikethrough: run ? Boolean(run.strikethrough) : textStrikethrough,
    };
    textEdit.original = {
      bold: run ? textEdit.bold : false,
      italic: run ? textEdit.italic : false,
    };
    const edit = textEdit;
    applyDraftStyle(edit);
    syncStyleButtons();
    edit.sizeControl = textSizeControl(edit);
    panel.prepend(edit.sizeControl.root);
    if (run?.paragraph) {
      edit.widthScale =
        Math.hypot(run.transform[0], run.transform[1]) /
        Math.hypot(run.transform[2], run.transform[3]);
      edit.width = edit.originalWidth = run.paragraph.width * edit.physicalScale * edit.widthScale;
      edit.widthControl = textWidthControls({
        input,
        getWidth: () => edit.width,
        setWidth: (width) => {
          edit.width = Math.abs(width - edit.originalWidth) < 0.0005 ? edit.originalWidth : width;
        },
        zoom,
        pointAt: textViewportPoint,
        edited: updateStatus,
        completed: safe(() => checkpointText(edit)),
        changed: () => {
          layoutTextEdit();
          updateStatus();
        },
      });
      panel.prepend(edit.widthControl.root);
    }
    edit.positionControl = textPositionControls({
      getPosition: () =>
        edit.run
          ? [edit.run.transform[4] + edit.offset[0], edit.run.transform[5] + edit.offset[1]]
          : [edit.point.x, edit.point.y],
      setPosition: ([x, y]) => {
        if (edit.run) edit.offset = [x - edit.run.transform[4], y - edit.run.transform[5]];
        else {
          edit.point = { x, y };
          const p = viewport.convertToViewportPoint(x, y);
          edit.anchor = { x: p[0], y: p[1] };
        }
      },
      viewport,
      edited: updateStatus,
      completed: safe(() => checkpointText(edit)),
      dragThreshold: 3,
      pointAt: textPointerPoint,
      changed: () => {
        layoutTextEdit();
        updateStatus();
      },
    });
    panel.prepend(edit.positionControl.root);
    const onTextKey = (e) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        // A move still being saved (arrow keys just pressed) must not select the text again.
        cancelTextSelection();
        leaveTextEdit(overlay);
      } else if (
        e.target === edit.positionControl.handle &&
        (e.key === 'Enter' || e.key === 'F2')
      ) {
        e.preventDefault();
        setTextEditing(edit, true);
      } else if (
        e.target === edit.positionControl.handle &&
        ['Delete', 'Backspace'].includes(e.key)
      ) {
        e.preventDefault();
        input.value = '';
        safe(() => finishTextEdit())();
      }
    };
    edit.handles = el(
      'div',
      { class: 'text-edit-handles' },
      edit.positionControl.handle,
      edit.widthControl?.handle,
    );
    panel.addEventListener('keydown', onTextKey);
    edit.handles.addEventListener('keydown', onTextKey);
    const editOnDoubleClick = (e) => {
      if (!edit.editing) setTextEditing(edit, true, e);
    };
    edit.positionControl.handle.addEventListener('dblclick', editOnDoubleClick);
    edit.positionControl.handle.addEventListener('click', (e) => {
      if (e.detail > 1) editOnDoubleClick(e);
    });
    paper.append(input, edit.handles);
    properties.show('text', 'Text', panel);
    startTextPreview(edit);
    if (run) {
      const physicalSize = Number((textEdit.size * textEdit.physicalScale).toFixed(2));
      showTextSize(physicalSize);
      textSize = physicalSize;
      colorInput.value = /^#[0-9a-f]{6}$/i.test(textEdit.hex) ? textEdit.hex : DEFAULT_COLOR;
      color = colorInput.value;
    }
    setTextEditing(edit, editing, undefined, { focus: focus && canFocusSelection(focusFrom) });
    if (reveal) revealEditor(input);
    else {
      // Contextual controls can add a toolbar row on small screens. Keep the object
      // under the pointer so a drag or the second click of a double-click stays on it.
      const current = paper.getBoundingClientRect();
      workspace.scrollTop += current.top - pageRect.top;
      workspace.scrollLeft += current.left - pageRect.left;
    }
    updateStatus();
    return edit;
  }
  function layoutTextEdit() {
    if (!textEdit) return;
    const edit = textEdit;
    const box = edit.run
      ? textBox({
          ...edit.run,
          transform: edit.run.transform.map((n, i) =>
            i < 4 ? (n * edit.size) / edit.run.state.size : n + edit.offset[i - 4],
          ),
        })
      : {
          x: edit.anchor.x,
          y: edit.anchor.y - edit.size * viewport.userUnit * zoom * 0.85,
          size: edit.size * viewport.userUnit * zoom,
          width: 120,
          height: edit.size * viewport.userUnit * zoom * 1.35,
          transform: 'none',
        };
    const lines = edit.input.value.split('\n');
    // An empty draft shows its placeholder, which must fit too: a textarea that cannot wrap
    // would otherwise clip the hint and grow a scrollbar before anything is typed.
    const shown = edit.input.value ? lines : [edit.input.placeholder || ''];
    const measure = document.createElement('canvas').getContext('2d');
    const face = draftFace(edit);
    measure.fontKerning = 'none';
    measure.font = `${face.style} ${face.weight} ${box.size}px ${face.family || 'sans-serif'}`;
    // A single run keeps Tc/Tw in text-space units when its font size changes. Match
    // those distances in the draft and its width measurement, including page transforms.
    if (edit.run && !edit.run.parts) {
      const scale = box.size / edit.size;
      const letterSpacing = `${edit.run.state.charSpacing * scale}px`;
      const wordSpacing = `${
        !styleChanged(edit) && edit.run.widths.get(' ')?.space
          ? edit.run.state.wordSpacing * scale
          : 0
      }px`;
      Object.assign(edit.input.style, { letterSpacing, wordSpacing });
      Object.assign(measure, { letterSpacing, wordSpacing });
    }
    const metrics = measure.measureText('Mg');
    const lineHeight = box.size * 1.35;
    const ascent = metrics.fontBoundingBoxAscent ?? box.size * 0.9;
    const descent = metrics.fontBoundingBoxDescent ?? box.size * 0.2;
    const baselineOffset = ascent + (lineHeight - ascent - descent) / 2;
    const adjustment = box.size * (edit.run?.ascent || 0.85) - baselineOffset;
    const transform = new DOMMatrix(box.transform === 'none' ? undefined : box.transform);
    // Limit along the text's advance direction, including leftward and vertical writing on rotated pages.
    const availableWidth = Math.max(
      80,
      Math.min(
        ...[
          [transform.a, box.x, viewport.width],
          [transform.b, box.y, viewport.height],
        ]
          .filter(([direction]) => Math.abs(direction) > 1e-8)
          .map(([direction, start, limit]) =>
            direction > 0 ? (limit - start - 4) / direction : (start - 4) / -direction,
          ),
      ),
    );
    const paragraphWidth = edit.run?.paragraph && (edit.width / edit.widthScale) * zoom;
    // An indented paragraph's first line starts further in than its others.
    if (edit.run?.paragraph?.indent)
      edit.input.style.textIndent = `${edit.run.paragraph.indent * edit.physicalScale * zoom}px`;
    edit.widthControl?.sync(Math.max(24, (availableWidth / zoom) * edit.widthScale));
    const characterWidths = new Map();
    const characterWidth = (char) => {
      if (!characterWidths.has(char)) characterWidths.set(char, measure.measureText(char).width);
      return characterWidths.get(char);
    };
    const width =
      paragraphWidth ||
      Math.max(
        80,
        box.width + 8,
        ...shown.map((line) => {
          // Canvas has no ligature switch. Summing individual standard-font letters
          // matches the draft's separate glyphs, including its character spacing.
          const width =
            face.ligatures === 'none'
              ? [...line].reduce((sum, char) => sum + characterWidth(char), 0)
              : measure.measureText(line).width;
          return width + 12;
        }),
      );
    Object.assign(edit.input.style, {
      left: `${box.x + transform.c * adjustment}px`,
      top: `${box.y + transform.d * adjustment}px`,
      width: `${Math.min(width, availableWidth)}px`,
      height: `${Math.max(28, box.height + 6, lines.length * box.size * 1.35 + 6)}px`,
      fontSize: `${box.size}px`,
      fontWeight: draftFace(edit).weight,
      fontStyle: draftFace(edit).style,
      color: edit.hex,
      textDecorationLine:
        [edit.underline && 'underline', edit.strikethrough && 'line-through']
          .filter(Boolean)
          .join(' ') || 'none',
      transform: box.transform,
    });
    // New text wrapped at the page edge grows a row for each line it wraps onto.
    if (!edit.run && edit.input.scrollHeight > edit.input.clientHeight)
      edit.input.style.height = `${edit.input.scrollHeight}px`;
    const value = styleChanged(edit) ? edit.input.value : null;
    const fallbacks =
      edit.input.updateStyle?.(
        edit.hex,
        box.size,
        styleChanged(edit) ? (run) => draftFace(edit, run, value) : undefined,
      ) || [];
    loadFallbackFaces(edit, face.variant ? [...fallbacks, face.variant] : fallbacks);
    const richLayout = edit.input.measureLayout?.();
    if (richLayout) {
      const shift = box.size * edit.run.ascent - richLayout.baseline;
      Object.assign(edit.input.style, {
        left: `${box.x + transform.c * shift}px`,
        top: `${box.y + transform.d * shift}px`,
        width: `${Math.min(paragraphWidth || Math.max(80, box.width + 8, richLayout.width + 12), availableWidth)}px`,
        height: `${Math.max(28, box.height + 6, richLayout.height + 6)}px`,
      });
    }
    if (edit.run?.state.mode === 1 || edit.run?.state.mode === 2) {
      const run = edit.run;
      // PDF.js strokes in text-matrix space, independently of the selected font size.
      const matrixScale = Math.hypot(run.state.tm[0], run.state.tm[1]);
      const strokeWidth =
        run.strokeWidth && matrixScale
          ? (run.strokeWidth / matrixScale) * edit.physicalScale * zoom
          : Math.max(Math.hypot(transform.a, transform.c), Math.hypot(transform.b, transform.d)) /
            Math.abs(transform.a * transform.d - transform.b * transform.c) /
            pagePixelRatio;
      // Leave room for the outline and antialiasing without shifting the glyph baseline.
      const padding = strokeWidth / 2 + 1;
      Object.assign(edit.input.style, {
        webkitTextFillColor: run.state.mode === 1 ? 'transparent' : edit.hex,
        webkitTextStrokeColor: edit.hex === textColor(run) ? run.strokeColor : edit.hex,
        webkitTextStrokeWidth: `${strokeWidth}px`,
        caretColor: edit.hex,
        padding: `${padding}px`,
        left: `${parseFloat(edit.input.style.left) - padding * (transform.a + transform.c)}px`,
        top: `${parseFloat(edit.input.style.top) - padding * (transform.b + transform.d)}px`,
        width: `${parseFloat(edit.input.style.width) + padding * 2}px`,
        height: `${parseFloat(edit.input.style.height) + padding * 2}px`,
      });
    }
    // The selection frame shares the text's own transform, including rotation and skew.
    for (const key of ['left', 'top', 'width', 'height', 'transform'])
      edit.handles.style[key] = edit.input.style[key];
  }
  async function placeCentered() {
    // A box of this size in the middle of the page as it is shown, turned or not.
    const centered = (width, height) => {
      const unit = screenUnit();
      return readerRect(
        {
          x: viewport.width / 2 - (width / 2) * unit,
          y: viewport.height / 2 - (height / 2) * unit,
        },
        width,
        height,
      );
    };
    if (tool === 'field') {
      if (busy || !pageReady) return;
      const size = ['checkbox', 'radio'].includes(fieldType) ? [14, 14] : [160, 22];
      await createField(centered(...size), pageIndex);
      return;
    }
    if (tool === 'link') {
      if (busy || !pageReady) return;
      await placeLink(centered(160, 28), pageIndex);
      return;
    }
    if (!pageReady || busy) return;
    if (tool === 'text') return textDialog({ x: viewport.width * 0.25, y: viewport.height / 2 });
    if (tool === 'note')
      return openNoteEditor({ point: { x: viewport.width * 0.45, y: viewport.height * 0.45 } });
    if (['textbox', 'callout', 'cshape'].includes(tool)) {
      // As if clicked (a text box or callout) or dragged (a shape) about the page's middle.
      const unit = screenUnit() / viewport.userUnit;
      const start =
        tool === 'textbox'
          ? { x: viewport.width / 2 - 90 * unit, y: viewport.height / 2 - 25 * unit }
          : { x: viewport.width * (tool === 'callout' ? 0.3 : 0.35), y: viewport.height * 0.5 };
      const end =
        tool === 'cshape' ? { x: viewport.width * 0.65, y: viewport.height * 0.6 } : start;
      return placeComment(
        {
          type: tool,
          start,
          page: pageIndex,
          hex: color,
          width: stroke / viewport.userUnit,
          commentKind: commentShape.value,
        },
        end,
      );
    }
    if (['highlight', 'shape'].includes(tool)) {
      const a = pdfPoint({ x: viewport.width * 0.25, y: viewport.height * 0.48 });
      const b = pdfPoint({
        x: viewport.width * 0.75,
        y: viewport.height * (tool === 'highlight' ? 0.51 : 0.65),
      });
      await mutate(
        (doc) =>
          drawOrRedact(doc, pageIndex, {
            type: tool,
            kind: markupKind.value,
            shape: shapeSelect.value,
            hex: color,
            width: stroke / viewport.userUnit,
            rect: normalizeRect(a, b),
            from: a,
            to: b,
          }),
        null,
        tool === 'highlight' && markupKind.value !== 'redact' ? 'annotate' : 'edit',
      );
    }
  }
  /** Draw a mark, or, for the Redact tool's area marks, add a redaction mark over it. */
  async function drawOrRedact(doc, page, mark) {
    if (mark.type !== 'highlight' || mark.kind !== 'redact')
      return drawMark(doc, page, { ...mark, author: '' });
    const { x, y, width, height } = mark.rect;
    const { addRedactionMarks } = await loadRedaction();
    return addRedactionMarks(doc, page, [[x, y, x + width, y + height]], redactionStyle);
  }
  async function renderObjectPreview(
    bytes,
    pageIndex,
    background,
    signal,
    { view, width, height, ratio },
  ) {
    signal.throwIfAborted();
    const task = loadPdf(bytes);
    let rendering;
    const abort = () => {
      rendering?.cancel();
      task.destroy().catch(() => {});
    };
    signal.addEventListener('abort', abort, { once: true });
    try {
      const page = await (await task.promise).getPage(pageIndex + 1);
      signal.throwIfAborted();
      const vp = background ? view : page.getViewport({ scale: 1 });
      const out = el('canvas', {
        width: background ? width : Math.ceil(vp.width),
        height: background ? height : Math.ceil(vp.height),
      });
      rendering = page.render({
        canvasContext: out.getContext('2d'),
        viewport: vp,
        ...(background
          ? { transform: [ratio, 0, 0, ratio, 0, 0] }
          : { background: 'rgba(0,0,0,0)' }),
      });
      await rendering.promise;
      return out;
    } finally {
      signal.removeEventListener('abort', abort);
      await task.destroy();
    }
  }
  function clearTextPreview(edit) {
    edit?.previewController?.abort();
    edit?.background?.remove();
    if (edit) {
      edit.previewController = null;
      edit.background = null;
      edit.input.classList.remove('has-text-preview');
    }
  }
  function startTextPreview(edit) {
    if (!edit.run) return;
    clearTextPreview(edit);
    const controller = (edit.previewController = new AbortController()),
      signal = controller.signal;
    const bytes = session.bytes.slice(),
      geometry = {
        view: viewport,
        width: canvas.width,
        height: canvas.height,
        ratio: pagePixelRatio,
      };
    (async () => {
      const doc = await PDFDocument.load(bytes);
      signal.throwIfAborted();
      await replaceTextGroup(doc, edit.page, edit.run, '');
      const background = await renderObjectPreview(
        await savePdf(doc),
        edit.page,
        true,
        signal,
        geometry,
      );
      if (signal.aborted || textEdit !== edit) return;
      background.className = 'text-draft-background';
      background.style.width = `${geometry.view.width}px`;
      background.style.height = `${geometry.view.height}px`;
      edit.background = background;
      paper.append(background);
      edit.input.classList.add('has-text-preview');
    })().catch(() => {});
  }
  async function prepareImagePreview(entry, signal) {
    const source = editDocument,
      bytes = session.bytes.slice(),
      index = pageIndex;
    const view = viewport,
      width = canvas.width,
      height = canvas.height,
      ratio = pagePixelRatio;
    const imageBytes = await (entry.kind && entry.kind !== 'image' ? pathPreview : imagePreview)(
      source,
      entry,
    );
    const copy = await PDFDocument.load(bytes);
    signal.throwIfAborted();
    (entry.kind && entry.kind !== 'image' ? editPath : editImage)(copy, index, entry, {
      remove: true,
    });
    const without = await savePdf(copy);
    signal.throwIfAborted();
    const [background, image] = await Promise.all([
      renderObjectPreview(without, index, true, signal, { view, width, height, ratio }),
      renderObjectPreview(imageBytes, 0, false, signal, { view, width, height, ratio }),
    ]);
    return { background, image };
  }
  async function insertImage() {
    requireAccess('edit');
    try {
      await finishDrafts();
    } catch {
      return;
    }
    const input = el('input', { type: 'file', accept: 'image/png,image/jpeg' });
    input.onchange = safe(async () => {
      const file = input.files[0];
      if (!file || busy) return;
      if (file.size > MAX_IMAGE_SIZE) throw new Error('Choose an image smaller than 20 MB.');
      await setTool('select');
      const index = pageIndex,
        priorFocus = document.activeElement;
      await mutate(async (doc) => {
        // Reading belongs to the edit: output and navigation must wait for the chosen
        // image just as they wait for embedding and rendering it.
        const bytes = new Uint8Array(await file.arrayBuffer());
        await addImage(doc, index, bytes);
      }, 'Image added. Drag to move or resize it.');
      const entry = imageRunCache
        .get(pageIndex)
        ?.filter((entry) => entry.kind === 'image')
        .at(-1);
      if (entry)
        pageImages.selectOrdinal(
          entry.ordinal,
          document.activeElement === document.body || document.activeElement === priorFocus,
        );
      revealPlaced();
    });
    input.click();
  }
  /* ---------- Sticky notes ---------- */
  const pendingNoteEdit = () =>
    !!noteEdit &&
    !noteEdit.entry?.readOnly &&
    (noteEdit.textarea.value.trim() !== (noteEdit.entry?.text || '') ||
      (!!noteEdit.entry && noteEdit.color.value !== noteEdit.entry.hex));
  // A note dragged or nudged with the arrow keys, as a PDF offset not yet saved, and the move
  // being saved. Nudges are shown at once and saved as one move once the keys rest.
  let noteNudge = null,
    noteNudgeTimer = 0,
    noteMove = null,
    noteDrag = null,
    noteDragged = false;
  /** A screen offset on the page as a PDF offset, and back, for any page rotation. */
  function pageOffset(dx, dy, toScreen = false) {
    const convert = (x, y) =>
      toScreen ? viewport.convertToViewportPoint(x, y) : viewport.convertToPdfPoint(x, y);
    const [ax, ay] = convert(0, 0),
      [bx, by] = convert(dx, dy);
    return [bx - ax, by - ay];
  }
  function showNoteNudge(target, [dx, dy]) {
    target.style.transform = dx || dy ? `translate(${dx}px, ${dy}px)` : '';
  }
  /** Save the note's pending move, after any move still being saved. */
  function saveNoteNudge() {
    clearTimeout(noteNudgeTimer);
    if (!noteNudge) return noteMove;
    const { id, ox, oy } = noteNudge;
    noteNudge = null;
    const run = (noteMove ?? Promise.resolve())
      .then(safe(() => moveNote(id, ox, oy)))
      .finally(() => {
        if (noteMove === run) noteMove = null;
      });
    noteMove = run;
    return run;
  }
  async function moveNote(id, ox, oy) {
    const reopen = noteEdit?.entry?.id === id;
    const focused = document.activeElement?.dataset?.noteId === id;
    await finishDrafts(false, { noteMoving: true });
    const entry = notes.find((note) => note.id === id);
    if (destroyed || !entry || !access().annotate) return renderNoteTargets();
    try {
      await mutate(
        (doc) => editNote(doc, pageIndex, id, { x: entry.x + ox, y: entry.y + oy }),
        null,
        'annotate',
        { retainScale: true },
      );
    } finally {
      // A move that was not made shows the note back where it is.
      if (!destroyed) renderNoteTargets();
    }
    if (destroyed || tool === 'hand') return;
    const moved = notes.find((note) => note.id === id);
    // Not waited for: the editor waits for the drafts, this move among them.
    if (reopen && moved) safe(() => openNoteEditor({ entry: moved, canFocus: () => false }))();
    if (focused && document.activeElement === document.body)
      [...noteTargets.children]
        .find((node) => node.dataset.noteId === id)
        ?.focus({
          preventScroll: true,
        });
  }
  /** Drag a note, or nudge it with the arrow keys (Shift for ten points), as shapes move. */
  function makeNoteMovable(target, entry, box) {
    target.classList.add('is-movable');
    const id = entry.id;
    // Kept on the page: a note dragged off it could not be reached again.
    const clamp = (dx, dy) => [
      Math.min(Math.max(dx, -box.left), viewport.width - box.left - box.width),
      Math.min(Math.max(dy, -box.top), viewport.height - box.top - box.height),
    ];
    // Escape during a drag puts the note back; releasing the pointer then neither moves nor
    // opens it.
    const escapeDrag = (e) => {
      if (e.key !== 'Escape' || e.isComposing || noteDrag?.id !== id) return;
      e.preventDefault();
      e.stopPropagation();
      if (target.hasPointerCapture(noteDrag.pointer))
        target.releasePointerCapture(noteDrag.pointer);
      noteDrag = null;
      window.removeEventListener('keydown', escapeDrag, true);
      showNoteNudge(target, [0, 0]);
      noteDragged = true;
      window.addEventListener('pointerup', () => setTimeout(() => (noteDragged = false), 0), {
        capture: true,
        once: true,
      });
    };
    target.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || busy || !pageReady) return;
      saveNoteNudge();
      noteDrag = {
        id,
        pointer: e.pointerId,
        x: e.clientX,
        y: e.clientY,
        moved: false,
        stop: () => window.removeEventListener('keydown', escapeDrag, true),
      };
      target.setPointerCapture(e.pointerId);
      window.addEventListener('keydown', escapeDrag, true);
    });
    target.addEventListener('pointermove', (e) => {
      if (noteDrag?.id !== id || noteDrag.pointer !== e.pointerId) return;
      const [dx, dy] = clamp(e.clientX - noteDrag.x, e.clientY - noteDrag.y);
      if (!noteDrag.moved && Math.hypot(dx, dy) < 3) return;
      noteDrag.moved = true;
      noteDrag.offset = [dx, dy];
      showNoteNudge(target, [dx, dy]);
    });
    target.addEventListener('pointerup', (e) => {
      if (noteDrag?.id !== id || noteDrag.pointer !== e.pointerId) return;
      const done = noteDrag;
      noteDrag = null;
      window.removeEventListener('keydown', escapeDrag, true);
      if (!done.moved) return;
      // The click that ends a drag does not open the note.
      noteDragged = true;
      setTimeout(() => (noteDragged = false), 0);
      const [ox, oy] = pageOffset(...done.offset);
      noteNudge = { id, ox, oy };
      saveNoteNudge();
    });
    target.addEventListener('pointercancel', () => {
      if (noteDrag?.id !== id) return;
      noteDrag = null;
      window.removeEventListener('keydown', escapeDrag, true);
      showNoteNudge(target, [0, 0]);
    });
    target.addEventListener('keydown', (e) => {
      // Delete and Backspace delete the note, as they delete other comments.
      if ((e.key === 'Delete' || e.key === 'Backspace') && !e.repeat) {
        e.preventDefault();
        if (noteNudge?.id === id) {
          noteNudge = null;
          clearTimeout(noteNudgeTimer);
        }
        safe(async () => {
          if (busy || !pageReady) return;
          if (noteEdit?.entry?.id === id) return finishNoteEdit(true);
          const ordinal = notes.findIndex((note) => note.id === id);
          await finishDrafts();
          const current = notes.find((note) => note.id === id) || notes[ordinal];
          if (!current || destroyed) return;
          await mutate(
            (doc) => editNote(doc, pageIndex, current.id, { remove: true }),
            null,
            'annotate',
          );
          if (!destroyed && document.activeElement === document.body)
            overlay.focus({ preventScroll: true });
        })();
        return;
      }
      if (!e.key.startsWith('Arrow') || e.altKey || e.ctrlKey || e.metaKey) return;
      e.preventDefault();
      if (noteNudge && noteNudge.id !== id) saveNoteNudge();
      noteNudge ??= { id, ox: 0, oy: 0 };
      // The way the key points on screen, a point (ten with Shift) on the page at any zoom.
      const [ux, uy] = pageOffset(
        { ArrowLeft: -1, ArrowRight: 1 }[e.key] || 0,
        { ArrowUp: -1, ArrowDown: 1 }[e.key] || 0,
      );
      const step = (e.shiftKey ? 10 : 1) / (Math.hypot(ux, uy) || 1);
      const [ox, oy] = [ux * step, uy * step];
      const [sx, sy] = pageOffset(noteNudge.ox + ox, noteNudge.oy + oy, true);
      const [cx, cy] = clamp(sx, sy);
      [noteNudge.ox, noteNudge.oy] = pageOffset(cx, cy);
      showNoteNudge(target, [cx, cy]);
      clearTimeout(noteNudgeTimer);
    });
    target.addEventListener('keyup', (e) => {
      if (!e.key.startsWith('Arrow') || noteNudge?.id !== id) return;
      clearTimeout(noteNudgeTimer);
      noteNudgeTimer = setTimeout(saveNoteNudge, 180);
    });
    // Leaving the note saves its nudges after the same rest; a save or another edit (which
    // finishes the drafts) saves them at once. Saving on the spot would disable a button
    // pressed meanwhile before its click.
    target.addEventListener('blur', () => {
      if (noteNudge?.id !== id) return;
      clearTimeout(noteNudgeTimer);
      noteNudgeTimer = setTimeout(saveNoteNudge, 180);
    });
    // Nudges not yet saved stay in view when the page is drawn again.
    if (noteNudge?.id === id)
      showNoteNudge(target, clamp(...pageOffset(noteNudge.ox, noteNudge.oy, true)));
  }
  /** Clickable icons for the page's notes, shown in Select and with the Note tool. */
  function renderNoteTargets() {
    // A drag cannot go on across a redraw (a zoom, say): its target and pointer capture are
    // gone. Left behind, it took the next Escape and the next click on the note.
    noteDrag?.stop();
    noteDrag = null;
    noteTargets.replaceChildren();
    noteTargets.hidden = viewing() || !['select', 'note'].includes(tool);
    if (viewing() || !viewport) return;
    for (const entry of notes) {
      const corners = [
        viewport.convertToViewportPoint(entry.x, entry.y),
        viewport.convertToViewportPoint(entry.x + entry.width, entry.y - entry.height),
      ];
      const left = Math.min(corners[0][0], corners[1][0]),
        top = Math.min(corners[0][1], corners[1][1]);
      const target = el('button', {
        class: 'note-target',
        type: 'button',
        'aria-label': `${entry.readOnly || !access().annotate ? '朗读' : '编辑'}便笺：${entry.text.slice(0, 80)}`,
        title: entry.text.slice(0, 200),
        'aria-pressed': noteEdit?.entry?.id === entry.id,
        'data-note-id': entry.id,
        onclick: safe(async () => {
          const keep = keepChosenInView(() =>
            noteTargets.querySelector(`[data-note-id="${CSS.escape(entry.id)}"]`),
          );
          await selectionProperties(async () => {
            if (busy || !pageReady || noteDragged) return;
            if (noteEdit?.entry?.id === entry.id) return;
            const focusFrom = document.activeElement;
            cancelTextSelection();
            const ordinal = notes.indexOf(entry);
            await finishDrafts();
            pageImages.close();
            selectedHighlight = null;
            renderHighlightTargets();
            // A shared thread can acquire new IDs while the previous note is committed.
            await openNoteEditor({
              entry: notes.find((note) => note.id === entry.id) || notes[ordinal],
              canFocus: () => canFocusSelection(focusFrom),
            });
          });
          keep();
        }),
      });
      Object.assign(target.style, {
        left: `${left}px`,
        top: `${top}px`,
        width: `${Math.abs(corners[1][0] - corners[0][0])}px`,
        height: `${Math.abs(corners[1][1] - corners[0][1])}px`,
      });
      // A note without its own appearance would be invisible on the canvas; show an icon.
      if (!entry.hasAppearance) {
        target.classList.add('no-appearance');
        target.style.setProperty('--note-color', entry.hex);
        target.style.setProperty('--note-ink', contrastInk(entry.hex));
        target.append(icon('StickyNote', 16, { plain: true }));
      }
      if (!entry.readOnly && !entry.propertiesLocked && access().annotate)
        makeNoteMovable(target, entry, {
          left,
          top,
          width: Math.abs(corners[1][0] - corners[0][0]),
          height: Math.abs(corners[1][1] - corners[0][1]),
        });
      noteTargets.append(target);
    }
  }
  /** Open note properties while its icon remains selected on the page. */
  function openNoteEditor(options) {
    return selectionProperties(() => showNoteEditor(options));
  }
  async function showNoteEditor({ point, entry, canFocus }) {
    if (busy || !pageReady) return;
    const focusFrom = document.activeElement;
    canFocus ??= () => canFocusSelection(focusFrom);
    cancelTextSelection();
    await finishDrafts();
    if (busy || !pageReady || destroyed || (!point && !entry)) return;
    pageImages.close();
    annotationLayer.clear();
    selectedHighlight = null;
    renderHighlightTargets();
    const textarea = el('textarea', {
      class: 'input note-text',
      // Each comment field and comment shown takes its direction from its own words, so
      // Hebrew or Arabic reads right to left with its punctuation at the right end.
      dir: 'auto',
      rows: 4,
      maxlength: 5000,
      placeholder: 'Write a note',
      'aria-label': entry ? 'Note text' : 'New note text',
      spellcheck: true,
    });
    textarea.value = entry?.text || '';
    const colorPick = el('input', {
      type: 'color',
      value: entry?.hex || toolColors.note,
      'aria-label': 'Note color',
    });
    const when = entry?.modified?.toLocaleString(undefined, {
      dateStyle: 'medium',
      timeStyle: 'short',
    });
    const meta =
      entry && (entry.author || when)
        ? el('p', { class: 'note-meta muted' }, [entry.author, when].filter(Boolean).join(' · '))
        : null;
    const error = el('p', { class: 'text-edit-error', role: 'alert', hidden: true });
    // The note's replies and review status, as every other comment shows them.
    const found = entry && threadOf(entry.id);
    const thread =
      found &&
      commentThread(found, (operation, message, control) =>
        changeNoteThread(entry, operation, message, control),
      );
    const readOnly = !!entry?.readOnly || !access().annotate;
    textarea.readOnly = readOnly || !!entry?.contentsLocked;
    colorPick.disabled = readOnly || !!entry?.propertiesLocked;
    const panel = el(
      'div',
      {
        class: 'note-editor',
        role: 'group',
        'aria-label': entry ? (readOnly ? 'Read note' : 'Edit note') : 'New note',
      },
      meta,
      textarea,
      entry?.contentsLocked && el('p', { class: 'muted' }, 'Text is locked for this note.'),
      error,
      thread && thread.status,
      thread && thread.replies,
      thread && thread.replyText,
      thread && el('div', { class: 'annotation-actions' }, thread.replyButton),
      el(
        'div',
        { class: 'note-editor-actions' },
        colorPick,
        button(
          'Close',
          'X',
          safe(() => finishNoteEdit()),
          'btn',
          { 'aria-label': 'Close note' },
        ),
        entry &&
          !readOnly &&
          !entry.propertiesLocked &&
          button(
            'Delete',
            'Trash2',
            safe(() => finishNoteEdit(true)),
            'btn danger',
            { 'aria-label': 'Delete note' },
          ),
      ),
    );
    panel.addEventListener('keydown', (e) => {
      // Input-method confirmation and cancellation must leave the note draft intact.
      if (e.isComposing) return;
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        closeNoteEditor();
        overlay.focus();
      }
    });
    textarea.addEventListener('input', updateStatus);
    // A new icon hangs right and down from the click as the page is shown, turned or not.
    const size = NOTE_SIZE / viewport.userUnit;
    const corner = entry ? null : readerRectOnPage(point, size, size);
    noteEdit = {
      entry,
      point: entry ? { x: entry.x, y: entry.y } : { x: corner.x, y: corner.y + corner.height },
      panel,
      textarea,
      color: colorPick,
      error,
      page: pageIndex,
    };
    properties.show('note', entry ? 'Note' : 'New note', panel);
    renderNoteTargets();
    if (canFocus()) textarea.focus({ preventScroll: true });
    updateStatus();
  }
  /**
   * Reply to the open note or set its status: the note's own edit is saved first, and the
   * note opens again afterwards with the focus on the control that was used.
   */
  async function changeNoteThread(entry, operation, message, control) {
    const ordinal = notes.findIndex((note) => note.id === entry.id);
    await finishNoteEdit();
    // Saving a shared note's edit can give it a new ID; its place in the list stays.
    const current = notes.find((note) => note.id === entry.id) || notes[ordinal];
    if (!current || destroyed) return;
    await mutate((doc) => operation(doc, current.id), message, 'annotate', { retainScale: true });
    const again = notes.find((note) => note.id === current.id) || notes[ordinal];
    if (!again || destroyed || noteEdit || !['select', 'note'].includes(tool)) return;
    await openNoteEditor({ entry: again, canFocus: () => false });
    properties.root
      .querySelector(`.note-editor [aria-label="${t(control)}"]`)
      ?.focus({ preventScroll: true });
  }
  function closeNoteEditor() {
    const open = noteEdit;
    if (!open) return;
    noteEdit = null;
    open.panel.remove();
    properties.clear('note');
    renderNoteTargets();
    updateStatus();
  }
  /** Save the open note (or remove it) and close its panel; an untouched note just closes. */
  async function finishNoteEdit(remove = false) {
    const edit = noteEdit;
    if (!edit) return;
    if (busy) throw new Error('Please wait for the current edit to finish.');
    const priorFocus = document.activeElement;
    const returnFocus = () => {
      if (
        document.activeElement === document.body &&
        (edit.panel.contains(priorFocus) || (!saving && !downloading))
      )
        overlay.focus({ preventScroll: true });
    };
    const text = edit.textarea.value.trim(),
      hex = edit.color.value;
    const untouched =
      !access().annotate ||
      edit.entry?.readOnly ||
      (!edit.entry && !text) ||
      (edit.entry && text === edit.entry.text && hex === edit.entry.hex);
    if (!remove && untouched) {
      closeNoteEditor();
      returnFocus();
      return;
    }
    noteEdit = null;
    // Keep the dock in place until the edit finishes. Collapsing it while saving
    // expands the workspace and clamps its scroll position, even if the edit fails.
    // WebKit can retain a textarea's native editing focus after it becomes inert.
    if (edit.panel.contains(document.activeElement)) document.activeElement.blur();
    edit.panel.inert = true;
    try {
      await mutate(
        (doc) =>
          edit.entry
            ? editNote(doc, edit.page, edit.entry.id, remove ? { remove: true } : { text, hex })
            : addNote(doc, edit.page, {
                x: edit.point.x,
                y: edit.point.y,
                text,
                hex,
                author: '',
              }),
        null,
        'annotate',
        { retainScale: true },
      );
    } catch (error) {
      noteEdit = edit;
      edit.panel.inert = false;
      properties.show('note', edit.entry ? 'Note' : 'New note', edit.panel);
      edit.error.textContent = t(error.message);
      edit.error.hidden = false;
      if (document.activeElement === document.body || document.activeElement === priorFocus)
        edit.textarea.focus({ preventScroll: true });
      updateStatus();
      throw error;
    }
    edit.panel.remove();
    properties.clear('note');
    if (!remove) toolColors.note = hex;
    returnFocus();
  }
  /**
   * A new signature's or stamp's box in PDF units: `share` of the page across, kept between
   * `least` and `most` points but always well inside a small page, `ratio` as tall as wide.
   */
  function placedMarkSize(share, least, most, ratio) {
    const across = viewport.width / zoom,
      down = viewport.height / zoom;
    const width = Math.min(
      most,
      Math.max(least, across * share),
      across * 0.9,
      (down * 0.9) / ratio,
    );
    return { width: width / viewport.userUnit, height: (width * ratio) / viewport.userUnit };
  }
  /** Ask for a signature and place it in the middle of the page, selected and ready to drag. */
  async function insertSignature() {
    const version = beginDialogRequest();
    requireAccess('edit');
    if (busy || !pageReady) return;
    await finishDrafts();
    if (!canOpenDialog(version)) return;
    const choice = await signatureDialog(dialogOptions);
    if (!choice || destroyed || busy || !pageReady) return;
    const { signature, hex, outline } = choice;
    // About a third of the page across, in the middle, upright however the page is rotated.
    const { width, height } = placedMarkSize(0.35, 120, 320, 0.4);
    const center = pdfPoint({ x: viewport.width / 2, y: viewport.height / 2 });
    const target = { x: center.x - width / 2, y: center.y - height / 2, width, height };
    const rotation = viewport.rotation,
      index = pageIndex;
    await setTool('select');
    const priorFocus = document.activeElement;
    await mutate(
      (doc) => drawSignature(doc, index, signature, target, { hex, outline, rotation }),
      'Signature added. Drag to move or resize it.',
    );
    const entry = imageRunCache
      .get(pageIndex)
      ?.filter((entry) => (signature.type === 'image') === (entry.kind === 'image'))
      .at(-1);
    if (entry)
      pageImages.selectOrdinal(
        entry.ordinal,
        document.activeElement === document.body || document.activeElement === priorFocus,
      );
    revealPlaced();
  }
  /**
   * A picture, signature or stamp lands in the middle of the page, which on a phone can be below
   * what is in view once the selection's properties dock opens; the view follows it there.
   */
  function revealPlaced() {
    const frame = editorRoot.querySelector('.image-move');
    if (!frame) return;
    // Only the page view scrolls, and the corner handles that stand out past the edges show too.
    const box = frame.getBoundingClientRect(),
      margin = 16;
    revealBox({
      top: box.top - margin,
      bottom: box.bottom + margin,
      left: box.left - margin,
      right: box.right + margin,
      width: box.width + 2 * margin,
      height: box.height + 2 * margin,
    });
  }
  /**
   * An object selected by a tap or the keyboard, scrolled into view only when part of it is
   * hidden (behind the phone's properties dock, say), and then only as far as it needs to be.
   */
  function revealSelected() {
    const frame = editorRoot.querySelector('.image-move');
    if (!frame) return;
    const box = frame.getBoundingClientRect(),
      view = workspace.getBoundingClientRect(),
      margin = 16;
    const shift = (start, end, low, high) =>
      start < low
        ? start - margin - low
        : end > high
          ? Math.min(end + margin - high, start - margin - low)
          : 0;
    workspace.scrollTop += shift(box.top, box.bottom, view.top, view.bottom);
    workspace.scrollLeft += shift(box.left, box.right, view.left, view.right);
  }
  /** A stamp lands centered like a signature and is selected for moving and resizing. */
  async function insertStamp() {
    const version = beginDialogRequest();
    requireAccess('edit');
    if (busy || !pageReady) return;
    await finishDrafts();
    if (!canOpenDialog(version) || busy || !pageReady) return;
    const { width, height } = placedMarkSize(0.32, 110, 260, 0.45);
    const choice = await stampDialog({ ...dialogOptions, size: { width, height } });
    if (!choice || destroyed || busy || !pageReady) return;
    const center = pdfPoint({ x: viewport.width / 2, y: viewport.height / 2 });
    const target = { x: center.x - width / 2, y: center.y - height / 2, width, height };
    const rotation = viewport.rotation,
      index = pageIndex;
    await setTool('select');
    const priorFocus = document.activeElement;
    await mutate(
      (doc) => drawStamp(doc, index, choice, target, { rotation }),
      'Stamp added. Drag to move or resize it.',
    );
    const entry = imageRunCache
      .get(pageIndex)
      ?.filter((entry) => entry.kind !== 'image')
      .at(-1);
    if (entry)
      pageImages.selectOrdinal(
        entry.ordinal,
        document.activeElement === document.body || document.activeElement === priorFocus,
      );
    revealPlaced();
  }
  /**
   * The working copy for a dialog to read, or null when the editor closed or the document
   * changed while it was being parsed, so a dialog never opens over the library or on a stale
   * copy after a quick Back, Undo, or edit.
   */
  async function workingDocument(version = dialogVersion()) {
    const revision = session.revision;
    const doc = editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
    if (!canOpenDialog(version) || busy || session.revision !== revision) return null;
    editDocument = doc;
    return doc;
  }
  async function formDialog() {
    const version = beginDialogRequest();
    requireAccess('fill');
    if (busy) return;
    await finishDrafts();
    const doc = await workingDocument(version);
    if (!doc) return;
    // Push buttons hold nothing to fill in.
    const fields = listFields(doc).filter((field) => !field.button);
    if (!fields.some((field) => field.type !== 'unsupported')) {
      // An XFA form keeps its fields in XFA alone, which only Adobe's readers fill in; what
      // its pages show here is usually a note to that effect.
      const xfa = await pdf
        .getMetadata()
        .then(({ info }) => !!info?.IsXFAPresent)
        .catch(() => false);
      if (!canOpenDialog(version)) return;
      toast(
        xfa
          ? 'This PDF is an XFA form, which can be filled in only in Adobe Acrobat or Adobe Reader. Use Text to write on the page.'
          : fields.some((field) => field.signature)
            ? 'This PDF only has signature fields, which cannot be filled in here. Place your signature on the page with Add signature… in Fill & Sign.'
            : 'This PDF has no fillable fields. Use Text to write on the page.',
      );
      return;
    }
    const controls = new Map();
    const changed = new WeakSet();
    const form = el(
      'form',
      {
        class: 'stack',
        oninput: (event) => changed.add(event.target),
        onchange: (event) => changed.add(event.target),
      },
      el(
        'p',
        { class: 'muted' },
        'Complete the PDF’s existing form fields. Changes apply when you save the form.',
      ),
    );
    fields.forEach((field, i) => {
      if (field.type === 'unsupported') {
        form.append(
          el(
            'p',
            { class: 'muted' },
            field.signature
              ? `${field.tooltip || field.name}：签名字段。请在“填写和签名”中使用“添加签名…”放置签名。`
              : `${field.tooltip || field.name}：此字段类型无法在此编辑。`,
          ),
        );
        return;
      }
      const id = `field-${i}`;
      let control, inputOptions;
      if (field.type === 'checkbox')
        control = el('input', {
          type: 'checkbox',
          id,
          checked: field.value,
          disabled: field.readOnly,
        });
      else if (field.editableChoice) {
        inputOptions = choiceInputOptions(field.choices);
        const list = `${id}-options`;
        control = el('input', {
          id,
          type: 'text',
          class: 'input',
          list,
          placeholder: 'Choose or type an option',
          autocomplete: 'off',
          spellcheck: String(field.spellcheck),
          disabled: field.readOnly,
        });
        const selected = Array.isArray(field.value) ? field.value[0] : field.value;
        control.value =
          selected == null
            ? ''
            : inputOptions.find((choice) => choice.value === selected)?.label ||
              selected ||
              '(Empty option)';
        form.append(
          el(
            'datalist',
            { id: list },
            ...inputOptions.map((choice) => el('option', { value: choice.label })),
          ),
        );
      } else if (field.type === 'select')
        control = el(
          'select',
          { id, class: 'input', multiple: field.multiple, disabled: field.readOnly },
          !field.multiple &&
            el('option', { value: '', 'data-placeholder': true }, 'Choose an option'),
          ...field.options.map((option) =>
            el(
              'option',
              {
                value: option,
                selected: Array.isArray(field.value)
                  ? field.value.includes(option)
                  : option === field.value,
              },
              field.choices?.find((choice) => choice.value === option)?.label ||
                option ||
                '(Empty option)',
            ),
          ),
        );
      else {
        control = el(field.multiline ? 'textarea' : 'input', {
          id,
          type: field.multiline ? null : field.password ? 'password' : 'text',
          class: 'input',
          maxlength: field.maxLength,
          placeholder: field.placeholder,
          disabled: field.readOnly,
          autocomplete: field.password ? 'off' : null,
          spellcheck: String(field.spellcheck),
        });
        control.value = field.value;
      }
      // Required, not enforced: a form can be saved while it is being filled in.
      if (field.required) control.setAttribute('aria-required', 'true');
      controls.set(field.name, { control, field, inputOptions });
      form.append(
        el(
          'div',
          { class: field.type === 'checkbox' ? 'checkbox-row' : 'field' },
          // A tooltip is the form author's label for people; field names are often codes.
          el(
            'label',
            { for: id, title: field.tooltip ? field.name : null },
            (field.tooltip || field.name) +
              (field.readOnly ? ' (read only)' : field.required ? ' (required)' : ''),
          ),
          control,
        ),
      );
    });
    const apply = safe(async () => {
      if (!form.reportValidity()) return;
      const values = Object.create(null);
      controls.forEach(({ control, field, inputOptions }, key) => {
        // Native controls can normalize the source value without any user edit.
        if (field.readOnly || !changed.has(control)) return;
        if (field.type === 'checkbox') values[key] = control.checked;
        else if (field.editableChoice)
          values[key] = control.value
            ? [
                inputOptions.find((choice) => choice.label === control.value)?.value ??
                  control.value,
              ]
            : [];
        else if (field.type === 'select')
          values[key] = [...control.selectedOptions]
            .filter((o) => !o.hasAttribute('data-placeholder'))
            .map((o) => o.value);
        else values[key] = control.value;
      });
      try {
        await mutateDialog(d, (doc) => fillFields(doc, values), 'Form saved.', 'fill');
      } catch (error) {
        // A value refused for its field: the message shows, then the field takes the focus.
        const refused = d.open && controls.get(error?.field)?.control;
        if (!refused) throw error;
        // The message goes under the field it names: at the end of a long form it was out of
        // sight while the field took the focus.
        refused.closest('.field, .checkbox-row')?.after(d.querySelector('.dialog-error'));
        toast(error.message, { error: true });
        refused.setAttribute('aria-invalid', 'true');
        refused.addEventListener('input', () => refused.removeAttribute('aria-invalid'), {
          once: true,
        });
        refused.focus();
      }
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Fill forms', form, [
      button('Cancel', null, () => d.close()),
      button('Save form', 'Check', apply, 'btn primary'),
    ]);
  }
  /** Resolve after page operations and queued history, including their redraws, settle. */
  const idle = (includeHistory = true) =>
    new Promise((resolve) => {
      const check = () =>
        !destroyed && (busy || (includeHistory && pendingHistory))
          ? setTimeout(check, 50)
          : resolve();
      check();
    });
  /** A question with a few answers: the chosen value, or 'cancel' when the dialog is dismissed. */
  function choose(title, message, choices) {
    return new Promise((resolve) => {
      const d = modal(
        title,
        el('p', {}, message),
        choices.map(([label, value, style]) =>
          button(
            label,
            null,
            () => {
              resolve(value);
              d.close();
            },
            style,
          ),
        ),
      );
      d.addEventListener('close', () => resolve('cancel'), { once: true });
    });
  }
  const reasonOf = (error) =>
    String(error?.message || error?.error?.message || (typeof error === 'string' ? error : ''))
      .trim()
      .replace(/\.$/, '');
  /** Write `bytes` to disk: through the host, or as a browser download outside the desktop app. */
  async function writeFile(
    bytes,
    fileName,
    { path: targetPath = null, source = null, saveAs = false, track = true, type = 'application/pdf' } = {},
  ) {
    if (!hostAvailable()) {
      download(bytes, fileName, type);
      return { path: targetPath || fileName, name: fileName };
    }
    return hostSaveFile(fileName, bytes, {
      path: targetPath,
      source: source === null ? path : source,
      saveAs,
      track,
    });
  }
  let runningSave = null;
  function save() {
    if (saving) return;
    return (runningSave = saveNow());
  }
  /**
   * Write the PDF: over its own file when it has one, otherwise through the host's save dialog;
   * `saveAs` always asks for a place, `copy` always asks but keeps the document on its own file.
   * Resolves 'saved', 'cancelled', or 'stale' when a newer save or a close replaced this one.
   */
  async function saveNow({ saveAs = false, copy = false } = {}) {
    const token = ++saveGeneration;
    const controller = (saveController = new AbortController());
    const { signal } = controller;
    const priorFocus = document.activeElement;
    // Claimed before the first await: settling drafts takes a turn of the event loop, and a
    // second press in that turn (a double click, or the command twice) would otherwise write
    // the file a second time.
    saving = true;
    updateStatus();
    try {
      // A save asked for during a page operation (from the menu, or leaving) goes after it.
      await waitFor(idle, signal);
      if (destroyed || token !== saveGeneration) return 'stale';
      await waitFor(finishDrafts, signal);
      if (destroyed || token !== saveGeneration) return 'stale';
      const revision = session.revision,
        savedProtection = protection;
      let targetName = name,
        targetPath = copy || saveAs || isRemotePath(path) ? null : path;
      activity = protection ? 'Encrypting…' : null;
      updateStatus();
      let bytes;
      try {
        bytes = await waitFor(exportBytes, signal);
      } finally {
        activity = null;
        if (!destroyed) updateStatus();
      }
      if (destroyed || token !== saveGeneration) return 'stale';
      const current = () => !destroyed && token === saveGeneration && !signal.aborted;
      const ask = saveAs || copy || !targetPath;
      let written;
      try {
        written = await writeFile(bytes, targetName, { path: targetPath, saveAs: ask });
      } catch (error) {
        if (!targetPath || !current()) throw error;
        const reason = reasonOf(error);
        const retry = await choose(
          '此 PDF 无法保存',
          `${name} 无法保存${reason ? `（${t(reason)}）` : ''}。您的更改仍保留在此处。是否改为另存为新文件？`,
          [
            ['Keep editing', 'cancel'],
            ['Save as a new file', 'copy', 'btn primary'],
          ],
        );
        if (retry !== 'copy' || !current()) return 'cancelled';
        targetPath = null;
        written = await writeFile(bytes, targetName, { path: null, saveAs: true });
      }
      if (!written) return 'cancelled';
      if (destroyed || token !== saveGeneration) return 'stale';
      const created = !targetPath;
      if (!copy || !path) {
        path = written.path;
        name = written.name;
        session.markSaved(revision);
        if (protection === savedProtection) protectionDirty = false;
      }
      toast(
        copy && !created
          ? `Saved a copy as ${written.name}.`
          : created
            ? `Saved as ${written.name}.`
            : 'PDF saved.',
      );
      return 'saved';
    } catch (error) {
      if (!signal.aborted) throw error;
      return 'stale';
    } finally {
      if (saveController === controller) {
        saveController = null;
        saving = false;
        if (!destroyed) {
          updateStatus();
          // Disabling the save control can drop keyboard focus while drafts are committed.
          if (document.activeElement === document.body && priorFocus?.isConnected)
            priorFocus.focus({ preventScroll: true });
        }
      }
    }
  }
  /** A file name for part of this PDF: its name, already trimmed to leave room, then `suffix`. */
  const exportName = (suffix) => `${safeName(name).replace(/\.pdf$/i, '')}${suffix}.pdf`;
  /** The bytes that leave the editor: the working copy, encrypted when a password is set. */
  async function exportBytes(bytes = session.bytes.slice(), savedProtection = protection) {
    const output = savedProtection ? await protectPdf(bytes, savedProtection) : bytes;
    if (output.length > MAX_FILE_SIZE)
      throw new Error(
        'This export would exceed the 100 MB PDF limit. Reduce file size before saving or downloading.',
      );
    return output;
  }
  async function downloadPdf() {
    // Claimed before the first await, so a second press while a protected PDF is being
    // encrypted cannot write a second copy of the same file.
    if (saving || downloading) return;
    const priorFocus = document.activeElement;
    downloading = true;
    updateStatus();
    try {
      await saveNow({ copy: true });
    } finally {
      downloading = false;
      if (!destroyed) {
        updateStatus();
        // Restore only lost focus; another control may have been chosen during the export.
        if (document.activeElement === document.body && priorFocus?.isConnected)
          priorFocus.focus({ preventScroll: true });
      }
    }
  }
  async function unlockOwner(request = { version: beginDialogRequest() }) {
    if (busy || destroyed) return false;
    await finishDrafts();
    if (!canOpenDialog(request.version)) return false;
    const current = protection;
    const next = await promptOwner(current, {
      ...dialogOptions,
      isCurrent: () => !destroyed && request.version === dialogVersion(),
      onOpen: () => (request.version = dialogVersion()),
    });
    if (!next || destroyed || protection !== current) return false;
    protection = next;
    await setTool(tool);
    if (destroyed || protection !== next) return false;
    await renderPage();
    if (destroyed || protection !== next) return false;
    updateStatus();
    toast('Editing unlocked. The PDF keeps its existing protection.');
    return true;
  }
  /** Set, change, or remove the password applied when the PDF is downloaded or saved. */
  async function securityDialog() {
    if (busy) return;
    const request = { version: beginDialogRequest() };
    // Encrypting needs Web Crypto, which a page served over plain http does not have; say so
    // before a password is typed rather than at the download that would fail.
    if (!passwordsSupported())
      throw new Error('Password protection needs a secure connection. Open this page over https.');
    if (!access().owner && !(await unlockOwner(request))) return;
    // Authentication still unlocks editing, but a later dialog retires this follow-up.
    if (!canOpenDialog(request.version)) return;
    const next = await protectDialog(protection, dialogOptions);
    if (next === undefined || destroyed) return;
    await setProtection(next);
  }
  async function setProtection(next) {
    requireAccess('owner');
    if (destroyed) return;
    protection = next;
    protectionDirty = true;
    updateStatus();
    toast(
      next
        ? 'The password is applied when you download or save.'
        : 'The password is removed when you download or save.',
    );
  }
  async function saveAs() {
    if (saving) return;
    return saveNow({ saveAs: true });
  }
  /* ---------- Menus ---------- */
  /** A page operation first settles any open draft, as navigation and saving do. */
  const pageAction = (fn) =>
    safe(async () => {
      await finishDrafts();
      await fn();
    });
  const canOpenDialog = (version) =>
    !destroyed && version === dialogVersion() && !document.querySelector('dialog[open]');
  /** A newer dialog choice retires pending preparation without cancelling the draft save. */
  const pageDialog = (fn) =>
    safe(async () => {
      const version = beginDialogRequest();
      try {
        await finishDrafts();
        if (canOpenDialog(version)) await fn(version);
      } catch (error) {
        if (canOpenDialog(version)) throw error;
      }
    });
  /** Menu entries as tool pane commands: submenus are spread out and headers dropped. */
  function menuCommands(items) {
    return permissionMenu(items.filter(Boolean)).flatMap((item) =>
      item.separator || item.header
        ? []
        : item.items
          ? menuCommands(item.items)
          : [
              {
                label: item.label,
                glyph: item.icon,
                onSelect: item.onSelect,
                disabled: item.disabled,
                danger: item.danger,
              },
            ],
    );
  }
  const toolPressed = (id) => tool === id;
  /**
   * The tools the find box offers by name and by the commands they name. Entries are read when
   * they are matched, so their enabled and pressed states are current; commands run through the
   * same guards as the menus. A tool whose commands live on a ribbon tab names that tab, which
   * choosing the tool selects.
   */
  function toolCatalog() {
    const noDocument = () => busy || !pdf;
    return [
      {
        id: 'export',
        label: 'Export a PDF',
        description: 'Save the PDF, or its pages, in another format.',
        tab: 'home',
        keywords:
          'convert word docx excel xlsx spreadsheet powerpoint pptx slides rtf html txt png jpeg jpg',
        sections: () => [
          {
            title: 'Export to',
            items: [
              ...[
                ['docx', 'Microsoft Word (.docx)…', 'export-docx'],
                ['xlsx', 'Spreadsheet (.xlsx)…', 'export-xlsx'],
                ['pptx', 'Presentation (.pptx)…', 'export-pptx'],
                ['rtf', 'Rich text (.rtf)…', 'export-rtf'],
                ['html', 'Web page (.html)…', 'export-html'],
                ['txt', 'Plain text (.txt)…', 'export-txt'],
              ].map(([format, label, glyph]) => ({
                label,
                icon: glyph,
                permission: 'copy',
                disabled: noDocument(),
                onSelect: () => pageDialog(() => officeExportDialog(format))(),
              })),
              {
                label: 'Image (PNG or JPEG)…',
                icon: 'export-image',
                permission: 'copy',
                disabled: noDocument(),
                onSelect: () => pageDialog(pageImagesDialog)(),
              },
              {
                label: 'This page as a picture',
                glyph: 'ImageDown',
                permission: 'copy',
                disabled: noDocument(),
                onSelect: () => pageAction(() => downloadPageImage(pageIndex))(),
              },
              {
                label: 'PDF copy',
                glyph: 'Download',
                disabled: busy,
                onSelect: () => safe(downloadPdf)(),
              },
            ],
          },
        ],
      },
      {
        id: 'edit',
        label: 'Edit a PDF',
        description: 'Change text and images, or add new content to the pages.',
        tab: 'home',
        keywords: 'link hyperlink url',
        permission: 'edit',
        sections: () => [
          {
            title: 'Add content',
            items: [
              {
                label: 'Add text',
                icon: 'add-text',
                pressed: toolPressed('text'),
                permission: 'edit',
                hint: 'Click existing text to edit it',
                onSelect: () => safe(() => setTool('text'))(),
              },
              {
                label: 'Add image',
                icon: 'add-image',
                permission: 'edit',
                disabled: busy,
                onSelect: () => safe(insertImage)(),
              },
              {
                label: 'Add link',
                icon: 'link',
                pressed: toolPressed('link'),
                permission: 'annotate',
                disabled: noDocument(),
                onSelect: () => pageAction(() => setTool('link'))(),
              },
            ],
          },
          {
            title: 'Edit content',
            items: [
              {
                label: 'Edit text and images',
                icon: 'edit',
                pressed: toolPressed('select'),
                hint: 'Double-click text; drag images and shapes',
                onSelect: () => safe(() => setTool('select'))(),
              },
              {
                label: 'Crop pages',
                icon: 'crop',
                pressed: toolPressed('crop'),
                permission: 'edit',
                disabled: busy,
                onSelect: () => pageAction(() => setTool('crop'))(),
              },
            ],
          },
          {
            title: 'Page design',
            items: [
              {
                label: 'Header and footer…',
                icon: 'header-footer',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(headerFooterDialog)(),
              },
              {
                label: 'Watermark…',
                icon: 'watermark',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(watermarkDialog)(),
              },
              {
                label: 'Page numbers…',
                icon: 'page-numbers',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(pageNumbersDialog)(),
              },
              {
                label: 'Bates numbering…',
                icon: 'bates',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () =>
                  pageDialog((version) => headerFooterDialog(version, { bates: true }))(),
              },
              {
                label: 'Remove headers and footers',
                icon: 'remove-header-footer',
                permission: 'edit',
                hint: 'Including page and Bates numbers',
                disabled: noDocument(),
                onSelect: () => safe(() => removeMarks(['Header', 'Footer']))(),
              },
              {
                label: 'Remove watermarks',
                icon: 'remove-watermark',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => safe(() => removeMarks(['Watermark']))(),
              },
            ],
          },
        ],
      },
      {
        id: 'create',
        label: 'Create a PDF',
        description: 'Start a new PDF, or turn pictures into PDF pages.',
        tab: 'home',
        sections: () => [
          {
            title: 'Create',
            items: [
              { label: 'Blank PDF', icon: 'create', onSelect: () => onNew() },
              {
                label: 'From pictures or a PDF on this device…',
                glyph: 'FolderOpen',
                onSelect: () => onOpen(),
              },
            ],
          },
          {
            title: 'Add to this PDF',
            items: [
              {
                label: 'Insert pictures as pages…',
                glyph: 'Images',
                permission: 'assemble',
                disabled: busy,
                onSelect: () => pageAction(() => insertPicturePages(pageIndex))(),
              },
            ],
          },
        ],
      },
      {
        id: 'combine',
        label: 'Combine files',
        keywords: 'merge join pdfs pictures images',
        description: 'Combine PDFs and pictures into one new PDF.',
        run: () =>
          onOpenBytes
            ? pageDialog(combineDialog)()
            : pageDialog((version) => mergeDialog(pageIndex, version))(),
      },
      {
        id: 'organize',
        label: 'Organize pages',
        tab: 'page',
        keywords:
          'rotate delete remove move reorder rearrange insert extract duplicate split pages',
        description:
          'Choose pages in the Pages panel, then rotate, move, insert, extract, or delete them. Drag pages in the panel to reorder.',
        // The commands act on the pages chosen in the Pages panel, or the current page.
        sections: () => {
          const chosen = chosenPages();
          const label = chosen.length === 1 ? `Page ${chosen[0] + 1}` : `${chosen.length} pages`;
          const after = chosenAfter();
          const run = (fn) => () => safe(fn)();
          return [
            {
              title: label,
              items: [
                {
                  label: 'Rotate clockwise',
                  glyph: 'RotateCw',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: run(() => organizeActions.rotate(chosen, 90)),
                },
                {
                  label: 'Rotate counterclockwise',
                  glyph: 'RotateCcw',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: run(() => organizeActions.rotate(chosen, -90)),
                },
                ...[
                  [-1, 'earlier', 'ArrowLeft'],
                  [1, 'later', 'ArrowRight'],
                ].map(([delta, word, glyph]) => ({
                  label:
                    delta < 0
                      ? chosen.length === 1
                        ? '前移页面'
                        : '前移所选页面'
                      : chosen.length === 1
                        ? '后移页面'
                        : '后移所选页面',
                  glyph,
                  permission: 'assemble',
                  disabled: busy || !canMoveChosen(delta),
                  onSelect: run(() => moveChosen(delta)),
                })),
                {
                  label: chosen.length === 1 ? 'Duplicate page' : 'Duplicate pages',
                  glyph: 'Copy',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: run(() => organizeActions.duplicate(chosen)),
                },
                {
                  label: chosen.length === 1 ? 'Extract page' : 'Extract pages',
                  icon: 'extract',
                  permission: 'copy',
                  disabled: busy,
                  onSelect: run(() => organizeActions.extract(chosen)),
                },
                {
                  label: chosen.length === 1 ? 'Delete page' : 'Delete pages',
                  glyph: 'Trash2',
                  danger: true,
                  permission: 'assemble',
                  disabled: busy || !pdf || chosen.length >= pdf.numPages,
                  onSelect: run(() => organizeActions.remove(chosen)),
                },
              ],
            },
            {
              title: `Insert after page ${after + 1}`,
              items: [
                {
                  label: 'Blank page',
                  glyph: 'FilePlus2',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: run(() => organizeActions.insertBlank(after)),
                },
                {
                  label: 'From a PDF…',
                  icon: 'insert-pages',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: () => organizeActions.insertFile(after),
                },
                {
                  label: 'Pictures…',
                  glyph: 'Images',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: () => organizeActions.insertPictures(after),
                },
              ],
            },
            {
              title: 'Whole document',
              items: [
                {
                  label: 'Split PDF…',
                  icon: 'split',
                  permission: 'copy',
                  disabled: noDocument() || pdf.numPages < 2,
                  onSelect: () => pageDialog(splitDialog)(),
                },
                {
                  label: 'Rotate all pages',
                  glyph: 'RotateCw',
                  permission: 'assemble',
                  disabled: busy,
                  onSelect: run(() => mutate((doc) => rotateAllPages(doc), null, 'assemble')),
                },
              ],
            },
          ];
        },
      },
      {
        id: 'comment',
        label: 'Add comments',
        description: 'Leave notes, highlight text, and mark up pages.',
        tab: 'comment',
        keywords: 'annotate markup draw drawing ink freehand strikethrough',
        permission: 'annotate',
        sections: () => [
          {
            title: 'Comment',
            items: [
              {
                label: 'Sticky note',
                icon: 'sticky-note',
                pressed: toolPressed('note'),
                permission: 'annotate',
                onSelect: () => safe(() => setTool('note'))(),
              },
              {
                label: 'Highlight text',
                glyph: 'Highlighter',
                pressed: toolPressed('highlight') && markupKind.value === 'highlight',
                permission: 'annotate',
                onSelect: () => safe(() => setMarkup('highlight'))(),
              },
              {
                label: 'Underline text',
                glyph: 'Underline',
                pressed: toolPressed('highlight') && markupKind.value === 'underline',
                permission: 'annotate',
                onSelect: () => safe(() => setMarkup('underline'))(),
              },
              {
                label: 'Strike through text',
                glyph: 'Strikethrough',
                pressed: toolPressed('highlight') && markupKind.value === 'strikeout',
                permission: 'annotate',
                onSelect: () => safe(() => setMarkup('strikeout'))(),
              },
              {
                label: 'Add text comment',
                icon: 'add-text',
                pressed: toolPressed('textbox'),
                permission: 'annotate',
                onSelect: () => safe(() => setTool('textbox'))(),
              },
              {
                label: 'Callout',
                icon: 'callout',
                pressed: toolPressed('callout'),
                permission: 'annotate',
                onSelect: () => safe(() => setTool('callout'))(),
              },
              {
                label: 'Pencil',
                glyph: 'Pencil',
                pressed: toolPressed('pencil'),
                permission: 'annotate',
                onSelect: () => safe(() => setTool('pencil'))(),
              },
              {
                label: 'Shapes',
                glyph: 'Square',
                pressed: toolPressed('cshape'),
                permission: 'annotate',
                hint: 'Rectangle, oval, line, arrow, or cloud',
                onSelect: () => safe(() => setTool('cshape'))(),
              },
              {
                label: 'Add stamp…',
                icon: 'stamp',
                permission: 'edit',
                disabled: busy,
                onSelect: () => safe(insertStamp)(),
              },
            ],
          },
          {
            title: 'Share comments',
            items: [
              {
                label: 'Export comments (XFDF)',
                glyph: 'Download',
                disabled: noDocument(),
                onSelect: () => safe(() => exportComments('xfdf'))(),
              },
              {
                label: 'Import comments…',
                glyph: 'Upload',
                permission: 'annotate',
                disabled: noDocument(),
                onSelect: () => importComments(),
              },
              {
                label: 'Comment summary',
                glyph: 'FileText',
                disabled: noDocument(),
                onSelect: () => safe(() => exportComments('summary'))(),
              },
            ],
          },
        ],
      },
      {
        id: 'fill-sign',
        label: 'Fill & Sign',
        description: 'Fill in forms and add your signature.',
        tab: 'forms',
        sections: () => [
          {
            title: 'Fill in',
            items: [
              {
                label: 'Fill in form fields…',
                icon: 'form',
                permission: 'fill',
                disabled: busy,
                onSelect: () => safe(formDialog)(),
              },
              {
                label: 'Add text',
                icon: 'add-text',
                pressed: toolPressed('text'),
                permission: 'edit',
                onSelect: () => safe(() => setTool('text'))(),
              },
              {
                label: 'Check mark or cross',
                icon: 'field-checkbox',
                pressed: toolPressed('shape') && ['check', 'cross'].includes(shapeSelect.value),
                permission: 'edit',
                onSelect: () =>
                  safe(async () => {
                    if (!['check', 'cross'].includes(shapeSelect.value))
                      shapeSelect.value = 'check';
                    await setTool('shape');
                  })(),
              },
            ],
          },
          {
            title: 'Sign',
            items: [
              {
                label: 'Add signature…',
                icon: 'fill-sign',
                permission: 'edit',
                disabled: busy,
                onSelect: () => safe(insertSignature)(),
              },
            ],
          },
        ],
      },
      {
        id: 'form',
        label: 'Prepare a form',
        permission: 'edit',
        keywords: 'form fields fillable acroform text field checkbox radio dropdown',
        description: forPointer(
          'Add fillable fields: choose a field type, then drag a box on the page or click to place one. Double-click a field for its properties.',
        ),
        tab: 'forms',
        sections: () => {
          const types = [
            ['text', 'Text field', 'field-text'],
            ['checkbox', 'Check box', 'field-checkbox'],
            ['radio', 'Radio button', 'field-radio'],
            ['dropdown', 'Dropdown', 'field-dropdown'],
            ['listbox', 'List box', 'field-listbox'],
            ['date', 'Date field', 'field-date'],
            ['button', 'Button', 'field-button'],
            ['signature', 'Signature field', 'field-signature'],
          ];
          const onPage = formFields.filter((field) => field.page === pageIndex);
          return [
            {
              title: 'Add a field',
              items: types.map(([type, label, glyph]) => ({
                label,
                icon: glyph,
                pressed: tool === 'field' && fieldType === type,
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () =>
                  safe(async () => {
                    fieldType = type;
                    await setTool('field');
                  })(),
              })),
            },
            {
              title: 'Find fields',
              items: [
                {
                  label: 'Detect form fields…',
                  glyph: 'find',
                  permission: 'edit',
                  disabled: noDocument(),
                  onSelect: () => pageDialog(detectFieldsDialog)(),
                },
                {
                  label: 'Tab order: by rows',
                  glyph: 'ListChecks',
                  permission: 'edit',
                  disabled: noDocument() || !formFields.length,
                  onSelect: () => safe(() => orderFieldTabs('row'))(),
                },
                {
                  label: 'Tab order: by columns',
                  glyph: 'ListChecks',
                  permission: 'edit',
                  disabled: noDocument() || !formFields.length,
                  onSelect: () => safe(() => orderFieldTabs('column'))(),
                },
              ],
            },
            {
              // The PDF's own field names are not the tool's commands, for Find text or tools.
              search: false,
              title: onPage.length
                ? `Fields on page ${pageIndex + 1} (${formFields.length} in all)`
                : `No fields on page ${pageIndex + 1}`,
              items: onPage.slice(0, 60).map((field) => ({
                // The buttons of a radio group share its name; their export values tell them apart.
                label:
                  field.type === 'radio' && field.props?.exportValue
                    ? `${field.name}: ${field.props.exportValue}`
                    : field.name,
                hint: fieldTypeLabel(field.type),
                glyph: 'Pencil',
                permission: 'edit',
                onSelect: () => pageDialog(() => fieldPropertiesDialog(field))(),
              })),
            },
          ];
        },
      },
      {
        id: 'protect',
        label: 'Protect a PDF',
        description: 'Require a password to open the PDF, or limit what others can do with it.',
        tab: 'protect',
        keywords: 'encrypt encryption lock unlock remove password permissions restrict secure',
        sections: () => [
          {
            title: 'Password',
            items: [
              {
                label: protection ? 'Change password…' : 'Protect with password…',
                icon: 'protect',
                disabled: busy,
                onSelect: () => safe(securityDialog)(),
              },
              protection && {
                label: 'Remove password',
                glyph: 'LockOpen',
                disabled: busy,
                onSelect: () =>
                  safe(async () => {
                    if (access().owner || (await unlockOwner())) await setProtection(null);
                  })(),
              },
            ],
          },
        ],
      },
      {
        id: 'redact',
        label: 'Redact a PDF',
        permission: 'edit',
        keywords: 'redaction black out remove sensitive sanitize hidden information',
        description:
          'Mark text, pictures, or areas, then apply to remove them from the file for good.',
        tab: 'comment',
        sections: () => [
          {
            title: 'Mark for redaction',
            items: [
              {
                label: 'Redact text and images',
                icon: 'redact',
                pressed: redacting(),
                hint: 'Select text, or choose Area and drag',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => safe(() => setMarkup('redact'))(),
              },
              {
                label: 'Find text and redact…',
                glyph: 'find',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(findRedactDialog)(),
              },
              {
                label: 'Redact pages…',
                glyph: 'Files',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(redactPagesDialog)(),
              },
              {
                label: 'Redaction properties…',
                glyph: 'Settings2',
                onSelect: () => redactionPropertiesDialog(),
              },
            ],
          },
          {
            title: 'Apply',
            items: [
              {
                label: 'Apply redactions…',
                icon: 'redact',
                permission: 'edit',
                disabled: noDocument() || !redactionMarks.length,
                onSelect: () => pageDialog(applyRedactionsDialog)(),
              },
              {
                label: 'Remove hidden information…',
                glyph: 'sanitize',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(sanitizeDialog)(),
              },
            ],
          },
        ],
      },
      {
        id: 'compress',
        label: 'Compress a PDF',
        permission: 'edit',
        description: 'Make the file smaller by shrinking its pictures.',
        keywords: 'reduce file size optimize',
        run: () => pageDialog(reduceSizeDialog)(),
      },
      {
        id: 'stamp',
        label: 'Stamp',
        permission: 'edit',
        run: () => safe(insertStamp)(),
      },
      {
        id: 'split',
        label: 'Split a PDF',
        permission: 'copy',
        run: () => pageDialog(splitDialog)(),
      },
      {
        id: 'extract',
        label: 'Extract pages',
        permission: 'copy',
        run: () => pageDialog(extractDialog)(),
      },
      {
        id: 'insert-pages',
        label: 'Insert pages',
        permission: 'assemble',
        run: () => pageDialog((version) => mergeDialog(pageIndex, version))(),
      },
      {
        id: 'crop',
        label: 'Crop pages',
        permission: 'edit',
        run: () => pageAction(() => setTool('crop'))(),
      },
      {
        id: 'header-footer',
        label: 'Add header and footer',
        permission: 'edit',
        run: () => pageDialog(headerFooterDialog)(),
      },
      {
        id: 'watermark',
        label: 'Add watermark',
        permission: 'edit',
        run: () => pageDialog(watermarkDialog)(),
      },
      {
        id: 'bates',
        label: 'Bates numbering',
        keywords: 'legal production stamp number',
        permission: 'edit',
        run: () => pageDialog((version) => headerFooterDialog(version, { bates: true }))(),
      },
      {
        id: 'page-numbers',
        label: 'Add page numbers',
        permission: 'edit',
        run: () => pageDialog(pageNumbersDialog)(),
      },
      {
        id: 'flatten',
        label: 'Flatten',
        permission: ['edit', 'annotate'],
        run: () => pageDialog(flattenDialog)(),
      },
      {
        id: 'accessibility',
        label: 'Prepare for accessibility',
        keywords: 'accessibility check tags alt text screen reader pdf/ua reading order',
        description:
          'Check the PDF for accessibility problems and fix them: tags, title, language, alternate text, and more.',
        tab: 'protect',
        sections: () => [
          {
            title: 'Check',
            items: [
              {
                label: 'Accessibility check',
                icon: 'accessibility',
                disabled: noDocument(),
                onSelect: () => safe(() => runAccessibilityCheck())(),
              },
            ],
          },
          {
            title: 'Fix',
            items: [
              ['tags', 'Autotag document', 'Tag headings, paragraphs, lists, and figures'],
              ['title', 'Set the document title…'],
              ['language', 'Set the document language…'],
              ['alt-text', 'Add alternate text…'],
              ['field-descriptions', 'Describe form fields…'],
              ['tab-order', 'Set tab order'],
              ['bookmarks', 'Add bookmarks from headings'],
            ].map(([fix, label, hint]) => ({
              label,
              hint,
              glyph: 'Check',
              permission: 'edit',
              disabled: noDocument(),
              onSelect: () => safe(() => fixAccessibility(fix))(),
            })),
          },
        ],
      },
      {
        id: 'standards',
        label: 'PDF standards',
        keywords: 'pdf/a archive preflight compliance iso 19005 standard',
        description: 'Check a PDF against PDF/A for long-term archiving, or convert it.',
        tab: 'protect',
        sections: () => [
          {
            title: 'PDF/A',
            items: [
              {
                label: 'Check compliance…',
                icon: 'standards',
                disabled: noDocument(),
                onSelect: () => pageDialog(() => pdfaDialog('check'))(),
              },
              {
                label: 'Save as PDF/A…',
                icon: 'standards',
                permission: 'edit',
                disabled: noDocument(),
                onSelect: () => pageDialog(() => pdfaDialog('convert'))(),
              },
            ],
          },
        ],
      },
      {
        id: 'measure',
        label: 'Measure',
        keywords: 'distance perimeter area ruler scale length',
        permission: 'annotate',
        description: 'Measure distances, perimeters, and areas at a drawing scale.',
        tab: 'comment',
        sections: () => [
          {
            title: 'Measure',
            items: [
              ['distance', 'Distance'],
              ['perimeter', 'Perimeter'],
              ['area', '面积'],
            ].map(([mode, label]) => ({
              label,
              icon: `measure-${mode}`,
              pressed: tool === 'measure' && measureMode.value === mode,
              permission: 'annotate',
              disabled: noDocument(),
              onSelect: () =>
                safe(async () => {
                  measureMode.value = mode;
                  measurePath = [];
                  await setTool('measure');
                })(),
            })),
          },
        ],
      },
      {
        id: 'compare',
        label: 'Compare files',
        keywords: 'difference diff versions changes',
        description: 'Find the differences between two versions of a PDF.',
        run: () => pageDialog(compareDialog)(),
      },
      {
        id: 'dimension-recognize',
        label: 'Recognize dimensions',
        icon: 'ocr',
        description: 'Recognize drawing dimensions with the vision model and create a numbered PDF.',
        keywords: 'dimension size drawing ocr recognize number annotation inspection qc bkerp',
        run: () => pageDialog(recognizeDimensionsDialog)(),
      },
      {
        id: 'batch',
        label: 'Batch process',
        keywords: 'action wizard guided actions automate many files bulk',
        description: 'Apply the same steps to several PDFs at once.',
        run: () => pageDialog(batchDialog)(),
      },
      {
        id: 'print',
        label: 'Print',
        permission: 'print',
        run: () => pageDialog(printDialog)(),
      },
      {
        id: 'document-properties',
        label: 'Document properties',
        keywords: 'metadata title author subject info details',
        run: () => pageDialog(detailsDialog)(),
      },
    ];
  }
  /** The export formats offered by the Export menu on the Home tab. */
  function exportItems() {
    const noDocument = () => busy || !pdf;
    return [
      ...[
        ['docx', 'Microsoft Word (.docx)…', 'export-docx'],
        ['xlsx', 'Spreadsheet (.xlsx)…', 'export-xlsx'],
        ['pptx', 'Presentation (.pptx)…', 'export-pptx'],
        ['rtf', 'Rich text (.rtf)…', 'export-rtf'],
        ['html', 'Web page (.html)…', 'export-html'],
        ['txt', 'Plain text (.txt)…', 'export-txt'],
      ].map(([format, label, glyph]) => ({
        label,
        icon: glyph,
        permission: 'copy',
        disabled: noDocument(),
        onSelect: () => pageDialog(() => officeExportDialog(format))(),
      })),
      {
        label: 'Image (PNG or JPEG)…',
        icon: 'export-image',
        permission: 'copy',
        disabled: noDocument(),
        onSelect: () => pageDialog(pageImagesDialog)(),
      },
      {
        label: 'This page as a picture',
        icon: 'ImageDown',
        permission: 'copy',
        disabled: noDocument(),
        onSelect: () => pageAction(() => downloadPageImage(pageIndex))(),
      },
      { separator: true },
      {
        label: 'PDF copy',
        icon: 'Download',
        disabled: busy || downloading,
        onSelect: () => safe(downloadPdf)(),
      },
    ];
  }
  // Menus are built as they open, so every disabled and checked state is current.
  function fileItems(folded) {
    const cloud = saving || busy;
    return [
      { label: 'New blank PDF', icon: 'FilePlus2', onSelect: onNew },
      { label: 'Open…', icon: 'FolderOpen', onSelect: onOpen },
      { separator: true },
      {
        label: 'Save',
        icon: 'Save',
        disabled: cloud,
        onSelect: safe(() => save()),
      },
      {
        label: 'Save as…',
        icon: 'SaveAll',
        disabled: cloud,
        onSelect: safe(saveAs),
      },
      {
        label: 'Save a copy…',
        icon: 'Copy',
        disabled: cloud,
        onSelect: safe(downloadPdf),
      },
      {
        permission: 'print',
        label: 'Print…',
        icon: 'Printer',
        disabled: busy,
        onSelect: pageDialog(printDialog),
      },
      { separator: true },
      {
        label: 'Rename…',
        icon: 'Pencil',
        disabled: busy || saving,
        onSelect: () => nameButton.click(),
      },
      {
        label: 'Document details…',
        icon: 'Info',
        disabled: busy,
        onSelect: pageDialog(detailsDialog),
      },
      {
        permission: 'edit',
        label: 'Reduce file size…',
        icon: 'Shrink',
        disabled: busy,
        onSelect: pageDialog(reduceSizeDialog),
      },
      {
        permission: ['edit', 'annotate'],
        label: 'Flatten…',
        icon: 'Layers',
        disabled: busy,
        onSelect: pageDialog(flattenDialog),
      },
      {
        permission: 'copy',
        label: 'Split PDF…',
        icon: 'Scissors',
        disabled: busy || !pdf || pdf.numPages < 2,
        onSelect: pageDialog(splitDialog),
      },
      {
        permission: 'copy',
        label: 'Download pages as images…',
        icon: 'ImageDown',
        disabled: busy || !pdf,
        onSelect: pageDialog(pageImagesDialog),
      },
      {
        label: protection ? 'Change password…' : 'Protect with password…',
        icon: 'Lock',
        disabled: busy,
        onSelect: safe(securityDialog),
      },
      protection && {
        label: 'Remove password',
        icon: 'LockOpen',
        disabled: busy,
        onSelect: safe(async () => {
          if (access().owner || (await unlockOwner())) await setProtection(null);
        }),
      },
      { separator: true },
      ...(folded
        ? [
            { label: 'Edit', icon: 'Undo2', items: editItems() },
            { label: 'View', icon: 'ZoomIn', items: viewItems() },
            { label: 'Page', icon: 'FileText', items: pageItems() },
            { label: 'Insert', icon: 'Plus', items: insertItems() },
            { separator: true },
          ]
        : []),
    ];
  }
  function editItems() {
    // Undo waits its turn behind an edit being saved: a menu opened meanwhile (a move just made
    // with the arrow keys saves as the menu takes the focus) still offers it.
    const undoQueues = busy && !!(session.past.length || finishingText);
    return [
      {
        label: 'Undo',
        icon: 'Undo2',
        disabled: stepOff(undoButton) && !undoQueues,
        onSelect: safe(() => history('undo')),
      },
      {
        label: 'Redo',
        icon: 'Redo2',
        disabled: stepOff(redoButton),
        onSelect: safe(() => history('redo')),
      },
      { separator: true },
      {
        label: 'Select all text',
        icon: 'Type',
        disabled: !pageReady || !textContainer.firstChild,
        onSelect: () => {
          selectPageText();
          workspace.focus({ preventScroll: true });
        },
      },
      { label: 'Find in PDF', icon: 'Search', onSelect: openSearch },
      {
        label: 'Go to page…',
        icon: 'Hash',
        disabled: !pdf || pdf.numPages < 2 || busy,
        onSelect: safe(goToPage),
      },
      { separator: true },
      {
        permission: 'fill',
        label: 'Fill forms…',
        icon: 'ListChecks',
        disabled: busy,
        onSelect: safe(formDialog),
      },
    ];
  }
  function viewItems() {
    return [
      {
        label: 'Fit width',
        checked: scaleMode === 'fit',
        onSelect: safe(() => setZoom('fit')),
      },
      {
        label: 'Fit page',
        checked: scaleMode === 'page',
        onSelect: safe(() => setZoom('page')),
      },
      {
        label: 'Actual size',
        checked: scaleMode === '1',
        onSelect: safe(() => setZoom('1')),
      },
      { separator: true },
      {
        label: 'Zoom in',
        icon: 'ZoomIn',
        disabled: stepOff(zoomInButton),
        onSelect: safe(() => setZoom(zoomStep(1))),
      },
      {
        label: 'Zoom out',
        icon: 'ZoomOut',
        disabled: stepOff(zoomOutButton),
        onSelect: safe(() => setZoom(zoomStep(-1))),
      },
      { separator: true },
      {
        label: 'Page display',
        icon: 'Files',
        items: [
          ['continuous', 'Scrolling'],
          ['single', 'Single page'],
          ['two-continuous', 'Two-page scrolling'],
          ['two', 'Two-page'],
        ]
          .map(([display, label]) => ({
            label,
            checked: pageDisplay() === display,
            onSelect: () => setPageDisplay(display),
          }))
          .concat([
            { separator: true },
            {
              // Side by side, page 1 alone, as a book's cover, so the pages after it face as
              // printed: 2 and 3, 4 and 5.
              label: 'Show cover page',
              checked: stack.cover,
              disabled: !stack.twoUp,
              onSelect: () => setCoverPage(!stack.cover),
            },
          ]),
      },
      { label: 'Read out loud', icon: 'Volume2', items: readingItems() },
      {
        label: 'Read mode',
        icon: 'BookOpen',
        checked: viewing(),
        onSelect: () => setReadMode(!viewing()),
      },
      {
        label: 'Full screen mode',
        icon: 'Maximize',
        disabled: !document.fullscreenEnabled,
        onSelect: () => toggleFullScreen(),
      },
      { separator: true },
      {
        label: 'Pages panel',
        checked: !editorRoot.classList.contains('hide-pages') && sidebarTab === 'pages',
        onSelect: safe(async () => {
          const shown = !editorRoot.classList.contains('hide-pages');
          if (shown && sidebarTab === 'pages') return toggleSidebar(false);
          showSidebarTab('pages');
          if (!shown) await toggleSidebar(true);
        }),
      },
      {
        label: 'Outline panel',
        checked: !editorRoot.classList.contains('hide-pages') && sidebarTab === 'outline',
        disabled: !outline.hasItems,
        onSelect: safe(async () => {
          const shown = !editorRoot.classList.contains('hide-pages');
          if (shown && sidebarTab === 'outline') return toggleSidebar(false);
          showSidebarTab('outline');
          if (!shown) await toggleSidebar(true);
        }),
      },
      {
        label: 'Comments panel',
        checked: !editorRoot.classList.contains('hide-pages') && sidebarTab === 'comments',
        onSelect: safe(async () => {
          const shown = !editorRoot.classList.contains('hide-pages');
          if (shown && sidebarTab === 'comments') return toggleSidebar(false);
          showSidebarTab('comments');
          if (!shown) await toggleSidebar(true);
        }),
      },
      {
        label: 'Dark page colors',
        icon: 'Moon',
        checked: darkPages,
        onSelect: safe(() => setDarkPages(!darkPages)),
      },
      { separator: true },
      {
        label: 'Previous page',
        icon: 'ChevronLeft',
        disabled: stepOff(prevButton),
        onSelect: () => navigateBy(-1),
      },
      {
        label: 'Next page',
        icon: 'ChevronRight',
        disabled: stepOff(nextButton),
        onSelect: () => navigateBy(1),
      },
      { separator: true },
      { label: 'Appearance and account…', icon: 'Settings2', onSelect: settings },
    ];
  }
  /** The Page menu for the current page, or a thumbnail's menu for the page at `index`. */
  /**
   * Where the view lands once `count` pages have been inserted after `index`: on the first new
   * page when the insertion followed the page being read, else on the same page as before,
   * wherever the insertion moved it. A thumbnail's menu thereby edits its own page while the
   * reader stays put, as the other thumbnail actions do.
   */
  function afterInsert(index, count = 1) {
    if (index === pageIndex) pageIndex = index + 1;
    else if (index < pageIndex) pageIndex += count;
  }
  function pageItems(index = pageIndex) {
    const count = pdf?.numPages || 1;
    return [
      { header: `Page ${index + 1} of ${count}` },
      {
        permission: 'assemble',
        label: 'Rotate clockwise',
        icon: 'RotateCw',
        disabled: busy,
        onSelect: pageAction(() => mutate((doc) => rotatePage(doc, index), null, 'assemble')),
      },
      {
        permission: 'assemble',
        label: 'Rotate counterclockwise',
        icon: 'RotateCcw',
        disabled: busy,
        onSelect: pageAction(() => mutate((doc) => rotatePage(doc, index, -90), null, 'assemble')),
      },
      {
        label: 'All pages',
        icon: 'Files',
        items: [
          {
            permission: 'assemble',
            label: 'Rotate all pages clockwise',
            icon: 'RotateCw',
            disabled: busy,
            onSelect: pageAction(() => mutate((doc) => rotateAllPages(doc), null, 'assemble')),
          },
          {
            permission: 'assemble',
            label: 'Rotate all pages counterclockwise',
            icon: 'RotateCcw',
            disabled: busy,
            onSelect: pageAction(() => mutate((doc) => rotateAllPages(doc, -90), null, 'assemble')),
          },
        ],
      },
      { separator: true },
      {
        permission: 'assemble',
        label: 'Move page earlier',
        icon: 'ArrowUp',
        disabled: busy || index === 0,
        onSelect: pageAction(() => movePageTo(index, index - 1)),
      },
      {
        permission: 'assemble',
        label: 'Move page later',
        icon: 'ArrowDown',
        disabled: busy || index >= count - 1,
        onSelect: pageAction(() => movePageTo(index, index + 1)),
      },
      { separator: true },
      {
        permission: 'assemble',
        label: 'Add bookmark for this page…',
        icon: 'Bookmark',
        disabled: busy,
        onSelect: pageDialog(async () => {
          const title = await promptText('Add bookmark', 'Bookmark name', `Page ${index + 1}`);
          if (title == null || destroyed) return;
          let added = false;
          await mutate(
            (doc) => {
              addBookmark(doc, { title, pageIndex: index });
              added = true;
            },
            'Bookmark added. Find it in the Outline tab.',
            'assemble',
          );
          if (!added || destroyed || editorRoot.classList.contains('hide-pages')) return;
          // The thumbnail whose menu added the bookmark goes with its panel; the Outline tab,
          // there now that the PDF has a bookmark, takes the focus instead of the page body.
          const fromThumbnail = thumbnails.contains(document.activeElement);
          showSidebarTab('outline');
          const tab = sidebarTabs.querySelector('[data-tab="outline"]');
          tab.hidden = false;
          if (fromThumbnail) tab.focus({ preventScroll: true });
        }),
      },
      { separator: true },
      {
        permission: 'edit',
        label: 'Crop pages…',
        icon: 'Crop',
        disabled: busy,
        onSelect: pageAction(async () => {
          // Cropping is drawn on the page, so the chosen page comes into view first.
          if (index !== pageIndex && !(await navigate(index))) return;
          await setTool('crop');
        }),
      },
      {
        permission: 'edit',
        label: 'Remove crop',
        icon: 'Expand',
        disabled: busy,
        onSelect: pageAction(async () => {
          // Stays null when the edit was declined (a signed PDF asks first).
          let changed = null;
          await mutate(
            (doc) => (changed = resetCrop(doc, [index])),
            'The full page is shown again.',
          );
          if (changed === false && !destroyed) toast('This page is not cropped.');
        }),
      },
      { separator: true },
      {
        permission: 'assemble',
        label: 'Insert blank page after',
        icon: 'FilePlus2',
        disabled: busy,
        onSelect: pageAction(() =>
          mutate(
            (doc) => {
              insertBlankPage(doc, index);
              afterInsert(index);
            },
            null,
            'assemble',
          ),
        ),
      },
      {
        permission: 'assemble',
        label: 'Duplicate page',
        icon: 'Copy',
        disabled: busy,
        onSelect: pageAction(() =>
          mutate(
            async (doc) => {
              await duplicatePage(doc, index);
              afterInsert(index);
            },
            'Page duplicated.',
            'assemble',
          ),
        ),
      },
      {
        permission: 'assemble',
        label: 'Insert pictures as pages…',
        icon: 'Images',
        disabled: busy,
        onSelect: pageAction(() => insertPicturePages(index)),
      },
      {
        permission: 'assemble',
        label: 'Insert pages from PDF…',
        icon: 'FileInput',
        disabled: busy,
        onSelect: pageDialog((version) => mergeDialog(index, version)),
      },
      index === pageIndex
        ? {
            permission: 'copy',
            label: 'Extract pages…',
            icon: 'FileOutput',
            disabled: busy,
            onSelect: pageDialog(extractDialog),
          }
        : {
            permission: 'copy',
            label: 'Extract this page',
            icon: 'FileOutput',
            disabled: busy,
            onSelect: pageAction(async () => {
              if (destroyed) return;
              const savedProtection = protection;
              const extracted = await extractPages(session.bytes, [index]);
              if (destroyed) return;
              const bytes = await exportBytes(extracted, savedProtection);
              if (destroyed) return;
              download(bytes, exportName(` 第 ${index + 1} 页`));
              toast(`Page ${index + 1} downloaded as a new PDF.`);
            }),
          },
      {
        permission: 'copy',
        label: 'Download page as image',
        icon: 'ImageDown',
        disabled: busy,
        onSelect: pageAction(() => downloadPageImage(index)),
      },
      { separator: true },
      {
        permission: 'assemble',
        label: 'Delete page',
        icon: 'Trash2',
        danger: true,
        disabled: busy || count === 1,
        onSelect: pageDialog(() => deletePageAt(index)),
      },
    ];
  }
  function insertItems() {
    return [
      {
        permission: 'edit',
        label: 'Text',
        icon: 'Type',
        hint: 'Then click the page where the text goes',
        onSelect: safe(() => setTool('text')),
      },
      { permission: 'edit', label: 'Image…', icon: 'Image', disabled: busy, onSelect: insertImage },
      {
        permission: 'edit',
        label: 'Signature…',
        icon: 'Signature',
        disabled: busy,
        onSelect: safe(insertSignature),
      },
      {
        permission: 'edit',
        label: 'Stamp…',
        icon: 'Stamp',
        disabled: busy,
        onSelect: safe(insertStamp),
      },
      {
        permission: 'annotate',
        label: 'Link…',
        icon: 'Link',
        disabled: busy || !pdf,
        onSelect: pageAction(() => setTool('link')),
      },
      {
        permission: 'edit',
        label: 'Watermark…',
        icon: 'Droplets',
        disabled: busy || !pdf,
        onSelect: pageDialog(watermarkDialog),
      },
      {
        permission: 'edit',
        label: 'Page numbers…',
        icon: 'Hash',
        disabled: busy || !pdf,
        onSelect: pageDialog(pageNumbersDialog),
      },
      {
        permission: 'edit',
        label: 'Header and footer…',
        icon: 'PanelTopBottomDashed',
        disabled: busy || !pdf,
        onSelect: pageDialog(headerFooterDialog),
      },
      { separator: true },
      {
        permission: 'annotate',
        label: 'Note',
        icon: 'StickyNote',
        onSelect: safe(() => setTool('note')),
      },
      {
        permission: 'annotate',
        label: 'Highlight',
        icon: 'Highlighter',
        onSelect: safe(() => setTool('highlight')),
      },
      {
        permission: 'edit',
        label: 'Drawing',
        icon: 'Pencil',
        onSelect: safe(() => setTool('ink')),
      },
      {
        permission: 'edit',
        label: 'Shape',
        icon: 'Square',
        onSelect: safe(() => setTool('shape')),
      },
    ];
  }
  /** Move a page; the page being viewed stays in view, wherever it lands in the new order. */
  function movePageTo(from, to) {
    if (!pdf || from === to || to < 0 || to >= pdf.numPages) return;
    const current = pageIndex;
    return mutate(
      (doc) => {
        movePage(doc, from, to);
        movedThumbnail = { from, to };
        pageIndex =
          from === current
            ? to
            : from < current && to >= current
              ? current - 1
              : from > current && to <= current
                ? current + 1
                : current;
      },
      null,
      'assemble',
    ).finally(() => (movedThumbnail = null));
  }
  /** Delete several pages at once, after one confirmation. */
  async function deletePages(indices) {
    requireAccess('assemble');
    const list = [...new Set(indices)].sort((a, b) => b - a);
    if (!list.length) return false;
    if (list.length >= pdf.numPages) {
      toast('Keep at least one page in the PDF.', { error: true });
      return false;
    }
    if (list.length === 1) return deletePageAt(list[0]);
    if (
      !(await confirmAction(
        `删除 ${list.length} 页？`,
        `移除此 PDF 中的第 ${formatPageRange([...list].reverse())} 页？指向这些页面的书签和链接将转到相邻页面。PDF 打开期间可以撤销此操作。`,
        '删除页面',
      ))
    )
      return false;
    await mutate(
      (doc) => {
        deleteDocumentPages(doc, list);
        if (list.includes(pageIndex)) pageOnViewRemoved = true;
        for (const index of list) if (index < pageIndex) pageIndex--;
        pageIndex = Math.min(pageIndex, doc.getPageCount() - 1);
      },
      `${list.length} 页已删除。`,
      'assemble',
    );
  }
  /** Put the pages in `order`, having moved `moved` of them. */
  function reorderTo(order, moved) {
    if (order.every((i, k) => i === k)) return;
    return mutate(
      (doc) => {
        reorderPages(doc, order);
        pageIndex = order.indexOf(pageIndex);
      },
      moved === 1 ? 'Page moved.' : `${moved} pages moved.`,
      'assemble',
    );
  }
  /** Download chosen pages as a new PDF. */
  async function extractToDownload(indices) {
    requireAccess('copy');
    const list = [...new Set(indices)].sort((a, b) => a - b);
    const savedProtection = protection;
    const extracted = await extractPages(session.bytes, list);
    if (destroyed) return;
    const bytes = await exportBytes(extracted, savedProtection);
    if (destroyed) return;
    const { file, message } = extractedPages(list);
    download(bytes, file);
    toast(message);
  }
  /**
   * The file name and message for downloaded pages: their numbers, or their count when the
   * numbers of scattered pages would not fit a file name.
   */
  function extractedPages(indices) {
    const label = formatPageRange(indices);
    const suffix = indices.length === 1 ? ` 第 ${label} 页` : ` 第 ${label} 页（共 ${indices.length} 页）`;
    const short = suffix.length <= 64;
    return {
      file: exportName(short ? suffix : ` 共 ${indices.length} 页`),
      message: short
        ? indices.length === 1
          ? `第 ${label} 页已作为新的 PDF 下载。`
          : `第 ${label} 页（共 ${indices.length} 页）已作为新的 PDF 下载。`
        : `${indices.length} 页已作为新的 PDF 下载。`,
    };
  }
  async function deletePageAt(index) {
    requireAccess('assemble');
    // A declined deletion says so, as deletePages does, so Organize pages keeps its choice.
    if (
      !(await confirmAction(
        '删除此页面？',
        `移除第 ${index + 1} 页？指向该页的书签和链接将转到${index + 1 < pdf.numPages ? '下一页' : '上一页'}。PDF 打开期间可以撤销此操作。`,
        '删除页面',
      ))
    )
      return false;
    await mutate(
      (doc) => {
        deletePage(doc, index);
        if (index === pageIndex) pageOnViewRemoved = true;
        if (index < pageIndex) pageIndex--;
      },
      null,
      'assemble',
    );
  }
  /** Add a page per chosen picture after the given page, each fitted to a sheet of paper. */
  function insertPicturePages(after = pageIndex) {
    requireAccess('assemble');
    const input = el('input', { type: 'file', accept: 'image/png,image/jpeg', multiple: true });
    input.onchange = safe(async () => {
      const files = [...input.files];
      if (!files.length) return;
      await mutate(
        async (doc) => {
          const images = await normalizeImageFiles(files, {
            maxPages: MAX_PAGES - doc.getPageCount(),
            lazy: true,
            signal: dialogController.signal,
          });
          await addImagePages(doc, images, {
            after,
            paper: defaultPaper(),
            signal: dialogController.signal,
          });
          afterInsert(after, images.length);
        },
        files.length === 1
          ? 'Picture added as a page.'
          : `${files.length} pictures added as pages.`,
        'assemble',
        { signal: dialogController.signal },
      );
    });
    input.click();
  }
  /* ---------- Redaction ---------- */
  /** Find words or patterns on every page and mark the chosen matches for redaction. */
  async function findRedactDialog() {
    requireAccess('edit');
    const { REDACTION_PATTERNS, findTextRects, findAnnotationTextRects, addRedactionMarks } =
      await loadRedaction();
    const query = el('input', { class: 'input', autocomplete: 'off', maxlength: 200 });
    const whole = el('input', { type: 'checkbox', id: 'redact-whole' });
    const patternBoxes = Object.entries(REDACTION_PATTERNS).map(([key, pattern]) => ({
      key,
      box: el('input', { type: 'checkbox', id: `redact-pattern-${key}` }),
      label: pattern.label,
    }));
    const results = el('ul', { class: 'redact-results', 'aria-label': 'Matches' });
    const status = el('p', { class: 'muted', role: 'status' });
    let found = [];
    const search = safe(async () => {
      // Enter submits the form even while the Search button is disabled; a second search
      // would add its matches to the first one's list.
      if (searchButton.disabled) return;
      const text = query.value.trim();
      const patterns = patternBoxes.filter((entry) => entry.box.checked);
      if (!text && !patterns.length) throw new Error('Enter text or choose a pattern to find.');
      searchButton.disabled = true;
      status.textContent = t('Searching…');
      try {
        const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
        found = [];
        // Pages whose fonts do not say which characters they draw: their text cannot be found.
        const unsearchable = [];
        for (let page = 0; page < doc.getPageCount(); page++) {
          if (!d.open) return;
          const queries = [
            ...(text ? [text] : []),
            ...patterns.map((entry) => REDACTION_PATTERNS[entry.key]),
          ];
          const report = {};
          // Text found by both the typed words and a pattern (or two patterns) is listed once.
          const seen = new Set();
          // Every search of the page reads its glyphs once.
          const cache = new Map();
          for (const q of queries)
            for (const match of [
              ...(await findTextRects(doc, page, q, { wholeWord: whole.checked, report, cache })),
              // What was typed into form fields and comments is not in the page's own text.
              ...findAnnotationTextRects(doc, page, q, { wholeWord: whole.checked }),
            ]) {
              const key = JSON.stringify(match.rects);
              if (seen.has(key)) continue;
              seen.add(key);
              found.push({ page, ...match });
            }
          if (report.unsearchable) unsearchable.push(page);
        }
        status.textContent = [
          found.length
            ? `找到 ${found.length} 处匹配。请选择要标记的内容。`
            : '未找到匹配项。',
          unsearchable.length &&
            `第 ${formatPageRange(unsearchable)} 页上的部分文字无法搜索，请人工检查。`,
        ]
          .filter(Boolean)
          .join(' ');
        results.replaceChildren(
          ...found.map((match, i) =>
            el(
              'li',
              {},
              el(
                'label',
                { class: 'result-row' },
                el('input', { type: 'checkbox', checked: true, 'data-index': i }),
                el('span', {}, `第 ${match.page + 1} 页：${match.text}`),
              ),
            ),
          ),
        );
        markButton.disabled = !found.length;
      } finally {
        searchButton.disabled = false;
      }
    });
    const mark = safe(async () => {
      const chosen = [...results.querySelectorAll('input:checked')].map(
        (box) => found[Number(box.dataset.index)],
      );
      if (!chosen.length) throw new Error('Choose at least one match to mark.');
      await mutateDialog(
        d,
        (doc) => {
          const byPage = new Map();
          for (const match of chosen)
            byPage.set(match.page, [...(byPage.get(match.page) || []), ...match.rects]);
          for (const [page, rects] of byPage) addRedactionMarks(doc, page, rects, redactionStyle);
        },
        `${chosen.length} 处匹配已标记为涂黑。选择“应用涂黑”以移除这些内容。`,
      );
    });
    const form = el(
      'form',
      { class: 'stack' },
      labeled('redact-query', 'Find text', query),
      el(
        'label',
        { class: 'checkbox-row', for: 'redact-whole' },
        el('span', {}, 'Whole words only'),
        whole,
      ),
      el('p', { class: 'muted' }, 'Or find patterns'),
      el(
        'div',
        { class: 'redact-patterns' },
        ...patternBoxes.map((entry) =>
          el(
            'label',
            { class: 'checkbox-row', for: entry.box.id },
            el('span', {}, entry.label),
            entry.box,
          ),
        ),
      ),
      status,
      results,
    );
    form.onsubmit = (e) => {
      e.preventDefault();
      search();
    };
    const searchButton = button('Search', 'Search', search, 'btn');
    const markButton = button('Mark selected', null, mark, 'btn primary', { disabled: true });
    const d = modal('Find text and redact', form, [
      button('Cancel', null, () => d.close()),
      searchButton,
      markButton,
    ]);
    query.focus();
  }
  /** What applied redactions look like: the fill color and optional overlay text. */
  function redactionPropertiesDialog() {
    const fill = el('input', { type: 'color', value: redactionStyle.fill });
    const overlay = el('input', {
      class: 'input',
      maxlength: 100,
      value: redactionStyle.overlayText,
      placeholder: 'For example: Redacted',
    });
    const repeat = el('input', {
      type: 'checkbox',
      id: 'redact-repeat',
      checked: redactionStyle.repeat,
    });
    const save = safe(async () => {
      // Applied marks draw overlay text in Helvetica; other characters would be left out.
      const missing = (await loadRedaction()).overlayTextUnsupported(overlay.value);
      if (missing.length) {
        overlay.focus();
        throw new Error(
          `Overlay text cannot show ${missing.slice(0, 5).join(' ')}. Use Latin letters, digits, and punctuation.`,
        );
      }
      redactionStyle.fill = fill.value;
      redactionStyle.overlayText = overlay.value;
      redactionStyle.repeat = repeat.checked;
      d.close();
      toast('New redaction marks use these settings.');
    });
    const form = el(
      'form',
      { class: 'stack' },
      labeled('redact-fill', 'Fill color', fill),
      labeled('redact-overlay', 'Overlay text', overlay),
      el(
        'label',
        { class: 'checkbox-row', for: 'redact-repeat' },
        el('span', {}, 'Repeat overlay text to fill the area'),
        repeat,
      ),
    );
    form.onsubmit = (e) => {
      e.preventDefault();
      save();
    };
    const d = modal('Redaction properties', form, [
      button('Cancel', null, () => d.close()),
      button('Save', null, save, 'btn primary'),
    ]);
  }
  /** Mark whole pages for redaction. */
  async function redactPagesDialog() {
    requireAccess('edit');
    const { addRedactionMarks } = await loadRedaction();
    const choices = pageChoices('redact-pages', pdf.numPages);
    const apply = safe(async () => {
      const indices = choices.indices();
      await mutateDialog(
        d,
        (doc) => {
          for (const index of indices) {
            const page = doc.getPage(index);
            // The whole page, including what its crop box hides but the file still holds.
            // A box may list its corners either way round ([612 792 0 0]).
            const boxes = [page.getMediaBox(), page.getCropBox()];
            const xs = boxes.flatMap((box) => [box.x, box.x + box.width]),
              ys = boxes.flatMap((box) => [box.y, box.y + box.height]);
            const area = [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)];
            addRedactionMarks(doc, index, [area], redactionStyle);
          }
        },
        `${indices.length === 1 ? '页面已标记为涂黑。' : `${indices.length} 页已标记为涂黑。`}`,
      );
    });
    const d = modal('Redact pages', el('div', { class: 'stack' }, choices.list), [
      button('Cancel', null, () => d.close()),
      button('Mark pages', null, apply, 'btn primary'),
    ]);
  }
  /** Apply every mark: what lies under it is removed from the file, then it is filled. */
  async function applyRedactionsDialog() {
    requireAccess('edit');
    if (!pdf) return;
    const { applyRedactions } = await loadRedaction();
    const { sanitizeDocument, SANITIZE_DEFAULTS } = await loadSanitize();
    // The marks may have changed since the Redact commands last read them.
    await readRedactionMarks().catch(() => {});
    if (destroyed || !pdf) return;
    const sanitize = el('input', { type: 'checkbox', id: 'redact-sanitize', checked: true });
    const summary = el('p');
    const marks = el('div', { class: 'redact-marks' });
    const apply = safe(async () => {
      let report = null,
        sanitized = null;
      const committed = await mutateDialog(
        d,
        async (doc) => {
          report = await applyRedactions(doc, { codec: createImageCodec(loadPdf) });
          if (report === false) throw new Error('There are no redaction marks to apply.');
          if (sanitize.checked)
            sanitized = await sanitizeDocument(doc, {
              ...SANITIZE_DEFAULTS,
              comments: false,
              formFields: false,
            });
        },
        null,
      );
      if (!committed || !report || destroyed) return;
      const count = (n, unit) => n && `${n} ${unit}`;
      const removed = [
        count(report.text, '个字符'),
        count(report.images.removed, '张图片'),
        count(report.paths, '个绘图'),
        count(report.annotations, '个批注'),
      ].filter(Boolean);
      // A picture under part of a mark keeps the rest: it was not removed.
      const done = [
        removed.length && `已移除 ${removed.join('、')}`,
        report.images.redacted &&
          `已擦除 ${count(report.images.redacted, '张图片')} 中被标记的部分`,
      ].filter(Boolean);
      const summary = done.length
        ? `已应用涂黑：${done.join('；')}。保存或下载以保留涂黑后的文件。`
        : '已应用涂黑。保存或下载以保留涂黑后的文件。';
      const warnings = [...new Set([...report.warnings, ...(sanitized?.warnings || [])])];
      if (!warnings.length) return toast(summary);
      // What could not be handled as usual must not pass by in a brief message: someone could
      // share the file believing everything under the marks is gone.
      const notice = modal(
        'Check the redacted PDF',
        el(
          'div',
          { class: 'stack' },
          el('p', {}, summary),
          el('p', {}, 'Not everything went as usual. Check these before you share the file:'),
          el('ul', {}, ...warnings.map((warning) => el('li', {}, warning))),
        ),
        [button('OK', null, () => notice.close(), 'btn primary')],
      );
    });
    const applyButton = button('Apply', null, apply, 'btn primary');
    // Several marks on one page are numbered, so each has a name of its own.
    const markName = (mark) =>
      `第 ${mark.page + 1} 页的标记${markNumber(mark)}${mark.overlayText ? `（${mark.overlayText}）` : ''}`;
    const removeMark = async (mark) => {
      if (busy || destroyed) return;
      await mutate(
        async (doc) => (await loadRedaction()).removeRedactionMark(doc, mark.page, mark.id),
        'Redaction mark removed.',
      );
      if (destroyed || !d.open) return;
      await readRedactionMarks().catch(() => {});
      if (destroyed || !d.open) return;
      ribbon.refresh();
      renderMarks();
    };
    /** The marks listed for removal; the count the paragraph and Apply follow. */
    function renderMarks() {
      const count = redactionMarks.length;
      summary.textContent = count
        ? `将应用 ${count} 处标记。每个标记下的文本、图片、绘图、链接和批注都会从 PDF 中移除，而不仅仅是遮盖。标记下的表单字段会在其出现的所有位置被移除。`
        : '每个标记下的文本、图片、绘图、链接和批注都会从 PDF 中移除，而不仅仅是遮盖。标记下的表单字段会在其出现的所有位置被移除。';
      marks.replaceChildren(
        el(
          'div',
          { class: 'redact-marks-title' },
          count ? `${count} ${count === 1 ? 'mark' : 'marks'} to apply` : 'No marks yet',
        ),
        ...redactionMarks.slice(0, 50).map((mark) =>
          el(
            'div',
            { class: 'redact-mark-row' },
            el('span', { class: 'redact-mark-name' }, markName(mark)),
            iconButton(`移除${markName(mark)}`, 'X', safe(() => removeMark(mark))),
          ),
        ),
      );
      applyButton.disabled = !count;
    }
    const d = modal(
      'Apply redactions',
      el(
        'div',
        { class: 'stack' },
        summary,
        marks,
        el(
          'label',
          { class: 'checkbox-row', for: 'redact-sanitize' },
          el(
            'span',
            {},
            // Everything it takes, links and recognized text above all, which readers miss.
            'Also remove hidden information (metadata, scripts, attachments, links to websites and files, hidden text including recognized OCR text, and hidden layers)',
          ),
          sanitize,
        ),
        el(
          'p',
          { class: 'muted' },
          'You can undo this while the PDF is open. Once saved, the removed content cannot be recovered.',
        ),
      ),
      [button('Cancel', null, () => d.close()), applyButton],
    );
    renderMarks();
  }
  /** Remove hidden information, choosing which kinds. */
  async function sanitizeDialog() {
    requireAccess('edit');
    const { sanitizeDocument, sanitizedCount, SANITIZE_DEFAULTS } = await loadSanitize();
    const LABELS = {
      metadata: 'Metadata (author, title, XMP, and the camera, time, and location in photos)',
      privateData: 'Private data of other applications',
      javascript: 'Scripts',
      actions: 'Links and actions that open other files or sites',
      attachments: 'File attachments',
      thumbnails: 'Embedded page thumbnails',
      searchIndex: 'Embedded search index',
      webCapture: 'Web capture information',
      hiddenText: 'Hidden text (including OCR text layers)',
      comments: 'Comments and markups',
      formFields: 'Form fields',
      hiddenLayers: 'Hidden layers',
      alternateImages: 'Alternate images',
      unusedContent: 'Images and drawings the pages do not use',
      bookmarks: 'Bookmarks',
    };
    const boxes = Object.entries(LABELS).map(([key, label]) => ({
      key,
      label,
      box: el('input', {
        type: 'checkbox',
        id: `sanitize-${key}`,
        checked: SANITIZE_DEFAULTS[key],
      }),
    }));
    const apply = safe(async () => {
      if (!boxes.some((entry) => entry.box.checked))
        throw new Error('Choose at least one kind of information to remove.');
      const options = Object.fromEntries(boxes.map((entry) => [entry.key, entry.box.checked]));
      let report = null;
      const committed = await mutateDialog(
        d,
        async (doc) => {
          report = await sanitizeDocument(doc, options);
          // Nothing found leaves the file as it was: no undo step, no unsaved changes.
          if (!sanitizedCount(report)) return false;
        },
        null,
      );
      if (!report || destroyed || (!committed && sanitizedCount(report))) return;
      const summary = committed
        ? 'Hidden information removed. Save or download to keep the cleaned file.'
        : 'No hidden information of the chosen kinds was found.';
      if (!report.warnings.length) return toast(summary);
      // Content that could not be examined may still hide what was asked to go.
      const notice = modal(
        'Check the cleaned PDF',
        el(
          'div',
          { class: 'stack' },
          el('p', {}, summary),
          el('p', {}, 'Not everything could be examined. Check these before you share the file:'),
          el('ul', {}, ...[...new Set(report.warnings)].map((warning) => el('li', {}, warning))),
        ),
        [button('OK', null, () => notice.close(), 'btn primary')],
      );
    });
    const d = modal(
      'Remove hidden information',
      el(
        'div',
        { class: 'stack' },
        el('p', { class: 'muted' }, 'Choose what to remove from the PDF.'),
        ...boxes.map((entry) =>
          el(
            'label',
            { class: 'checkbox-row', for: entry.box.id },
            el('span', {}, entry.label),
            entry.box,
          ),
        ),
      ),
      [button('Cancel', null, () => d.close()), button('Remove', null, apply, 'btn primary')],
    );
  }
  /**
   * Combine files: PDFs and pictures, in an order the person sets, become one new PDF that
   * opens in place of this one (which can come first). Protected PDFs ask for their password.
   */
  function combineDialog() {
    const entries = [];
    const includeCurrent = el('input', {
      type: 'checkbox',
      id: 'combine-current',
      checked: !untouchedBlank(),
    });
    const list = el('ol', { class: 'combine-list', 'aria-label': 'Files to combine' });
    const empty = el('p', { class: 'muted' }, 'Add PDFs or pictures to combine them.');
    // Rows are drawn again after each change; `focus` names the row and button ([up, down,
    // remove]) that takes the keyboard focus, so it is not lost with the pressed button.
    const render = (focus) => {
      empty.hidden = entries.length > 0;
      list.replaceChildren(
        ...entries.map((entry, i) =>
          el(
            'li',
            { class: 'combine-row' },
            el('span', { class: 'combine-name', title: entry.name }, entry.name),
            el(
              'span',
              { class: 'muted combine-kind' },
              entry.kind === 'pdf'
                ? `${entry.pages} 页`
                : '图片',
            ),
            iconButton(`上移 ${entry.name}`, 'ArrowUp', () => move(i, -1), {
              disabled: i === 0,
            }),
            iconButton(`下移 ${entry.name}`, 'ArrowDown', () => move(i, 1), {
              disabled: i === entries.length - 1,
            }),
            iconButton(`移除 ${entry.name}`, 'Trash2', () => {
              entries.splice(i, 1);
              render({ row: Math.min(i, entries.length - 1), button: 2 });
            }),
          ),
        ),
      );
      if (!focus) return;
      const buttons = list.querySelectorAll('.combine-row')[focus.row]?.querySelectorAll('button');
      if (!buttons) return addButton.focus();
      // A move button that has reached the end of the list gives way to the other one.
      const target = buttons[focus.button];
      (target.disabled ? buttons[1 - focus.button] : target).focus();
    };
    const move = (i, step) => {
      const [entry] = entries.splice(i, 1);
      entries.splice(i + step, 0, entry);
      render({ row: i + step, button: step < 0 ? 0 : 1 });
    };
    const addFiles = safe(async () => {
      const input = el('input', {
        type: 'file',
        multiple: true,
        accept: '.pdf,application/pdf,image/png,image/jpeg',
      });
      input.onchange = safe(async () => {
        // A file that cannot be added stops the rest, but those already added are listed.
        try {
          for (const file of input.files) {
            if (!d.open) return;
            if (/^image\/(png|jpeg)$/.test(file.type)) {
              if (file.size > MAX_IMAGE_SIZE) throw new Error(`${file.name} is larger than 20 MB.`);
              entries.push({ kind: 'image', name: file.name, file });
              continue;
            }
            if (file.size > MAX_FILE_SIZE) throw new Error(`${file.name} is larger than 100 MB.`);
            let bytes = new Uint8Array(await file.arrayBuffer());
            let source = await validatePdf(bytes).catch((error) => {
              if (error.code !== 'encrypted') throw error;
              return null;
            });
            if (!source) {
              const unlocked = await promptUnlock(bytes, file.name, dialogOptions);
              if (!unlocked || !d.open) continue;
              if (!documentAccess(unlocked.protection).copy) {
                const owner = await promptOwner(unlocked.protection, dialogOptions);
                if (!owner || !d.open) continue;
                requireDocumentAccess(owner, 'copy');
              }
              bytes = unlocked.bytes;
              source = await PDFDocument.load(bytes, { updateMetadata: false });
            }
            entries.push({ kind: 'pdf', name: file.name, bytes, pages: source.getPageCount() });
          }
        } finally {
          render();
        }
      });
      input.click();
    });
    const combine = safe(async () => {
      const parts = [
        ...(includeCurrent.checked
          ? [{ kind: 'pdf', name, bytes: session.bytes.slice(), current: true }]
          : []),
        ...entries,
      ];
      if (parts.length < 2) throw new Error('Choose at least two files to combine.');
      if (parts[0]?.current) requireAccess('copy');
      combineButton.disabled = true;
      d.setAttribute('aria-busy', 'true');
      try {
        const doc = await PDFDocument.create();
        // The language screen readers read the text in, when every PDF combined names the same.
        const languages = new Set();
        const languageOf = (source) =>
          languages.add(source.catalog.lookup(PDFName.of('Lang'))?.decodeText?.() || null);
        for (const part of parts) {
          if (!d.open) return;
          if (part.kind === 'pdf') await insertPdfPages(doc, part.bytes, { onSource: languageOf });
          else {
            const images = await normalizeImageFiles([part.file], {
              maxPages: MAX_PAGES - doc.getPageCount(),
              lazy: true,
              signal: dialogController.signal,
            });
            await addImagePages(doc, images, { paper: defaultPaper() });
          }
        }
        const [language] = languages;
        if (languages.size === 1 && language)
          doc.catalog.set(PDFName.of('Lang'), PDFString.of(language));
        const bytes = await savePdf(doc);
        if (!d.open || destroyed) return;
        d.close();
        await onOpenBytes(bytes, '合并结果.pdf');
      } finally {
        combineButton.disabled = false;
        d.removeAttribute('aria-busy');
      }
    });
    const combineButton = button('Combine', 'Files', combine, 'btn primary');
    const addButton = button('Add files…', 'Plus', addFiles, 'btn');
    const d = modal(
      'Combine files',
      el(
        'div',
        { class: 'stack combine-dialog' },
        el(
          'label',
          { class: 'checkbox-row', for: 'combine-current' },
          el('span', {}, `Start with ${name}`),
          includeCurrent,
        ),
        addButton,
        empty,
        list,
        el(
          'p',
          { class: 'muted' },
          'Pages are copied in this order into a new PDF. Form fields are flattened so their values stay visible.',
        ),
      ),
      [button('Cancel', null, () => d.close()), combineButton],
    );
    render();
  }
  /** Pick a PDF, then choose which of its pages go where; "after" offers the given page. */
  async function mergeDialog(after = pageIndex, version = beginDialogRequest()) {
    requireAccess('assemble');
    const isCurrent = () => !destroyed && version === dialogVersion();
    const passwordOptions = {
      ...dialogOptions,
      isCurrent,
      // The import's own password prompts advance the dialog generation too.
      onOpen: () => (version = dialogVersion()),
    };
    const input = el('input', { type: 'file', accept: '.pdf,application/pdf' });
    input.onchange = safe(async () => {
      const f = input.files[0];
      if (!f || !canOpenDialog(version)) return;
      try {
        if (f.size > MAX_FILE_SIZE) throw new Error('Choose a PDF smaller than 100 MB.');
        let bytes = new Uint8Array(await f.arrayBuffer());
        if (!canOpenDialog(version)) return;
        let source = await validatePdf(bytes).catch((error) => {
          if (error.code !== 'encrypted') throw error;
          return null;
        });
        if (!canOpenDialog(version)) return;
        if (!source) {
          const unlocked = await promptUnlock(bytes, f.name, passwordOptions);
          if (!unlocked || !canOpenDialog(version)) return;
          if (!documentAccess(unlocked.protection).copy) {
            const owner = await promptOwner(unlocked.protection, passwordOptions);
            if (!owner || !canOpenDialog(version)) return;
            requireDocumentAccess(owner, 'copy');
          }
          bytes = unlocked.bytes;
          source = await PDFDocument.load(bytes, { updateMetadata: false });
        }
        if (!canOpenDialog(version)) return;
        await insertPagesDialog(bytes, f.name, source.getPageCount(), after);
      } catch (error) {
        if (isCurrent()) throw error;
      }
    });
    input.click();
  }
  function insertPagesDialog(bytes, sourceName, sourceCount, current = pageIndex) {
    const rangeInput = el('input', {
      type: 'text',
      class: 'input',
      placeholder: 'e.g. 1-3, 5',
      'aria-label': 'Pages of the other PDF',
      // No number pad: a phone's has no "-" or "," for ranges and lists.
      autocomplete: 'off',
    });
    const choice = (group, value, label, checked) =>
      el(
        'label',
        { class: 'choice-row' },
        el('input', { type: 'radio', name: group, value, checked }),
        el('span', {}, label),
      );
    const rangeChoice = choice('insert-pages', 'range', 'Pages', false);
    rangeInput.addEventListener('input', () => {
      rangeChoice.querySelector('input').checked = true;
    });
    const pages = el(
      'div',
      { class: 'choice-list', role: 'radiogroup', 'aria-label': 'Pages to insert' },
      choice('insert-pages', 'all', `All pages (${sourceCount})`, true),
      el('div', { class: 'choice-with-input' }, rangeChoice, rangeInput),
    );
    const where = el(
      'div',
      { class: 'choice-list', role: 'radiogroup', 'aria-label': 'Where to insert' },
      choice('insert-where', 'after', `After page ${current + 1}`, true),
      choice('insert-where', 'end', 'At the end', false),
      choice('insert-where', 'start', 'At the beginning', false),
    );
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        `${sourceName} 共 ${sourceCount} 页。其中的表单字段将变成固定的页面内容。`,
      ),
      el('p', { class: 'muted' }, 'Pages'),
      pages,
      el('p', { class: 'muted' }, 'Place them'),
      where,
    );
    let inserting = false;
    const apply = safe(async () => {
      if (inserting || destroyed || !d.open) return;
      const indices =
        pages.querySelector('input:checked')?.value === 'range'
          ? parsePageRange(rangeInput.value, sourceCount)
          : Array.from({ length: sourceCount }, (_, i) => i);
      const placement = where.querySelector('input:checked')?.value;
      inserting = true;
      const controls = [insertButton, ...form.querySelectorAll('input')];
      controls.forEach((control) => (control.disabled = true));
      try {
        // Reading the chosen file can take long enough for more edits or history commands.
        // Preserve those changes before inserting pages replaces the rendered document.
        await idle();
        if (destroyed || !d.open) return;
        await finishDrafts();
        if (destroyed || !d.open) return;
        const after = placement === 'start' ? -1 : placement === 'end' ? pdf.numPages - 1 : current;
        d.close();
        await mutate(
          async (doc) => {
            const [first] = await insertPdfPages(doc, bytes, { pages: indices, after });
            // From the page being read the view moves to the new pages; from another page's
            // thumbnail it stays where it is.
            if (current === pageIndex) pageIndex = first;
            else if (after < pageIndex) pageIndex += indices.length;
          },
          placement === 'start'
            ? `${indices.length} 页已插入到开头。`
            : placement === 'end'
              ? `${indices.length} 页已插入到末尾。`
              : `${indices.length} 页已插入到第 ${current + 1} 页之后。`,
          'assemble',
        );
      } finally {
        inserting = false;
        controls.forEach((control) => (control.disabled = false));
      }
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const insertButton = button('Insert pages', 'Files', apply, 'btn primary');
    const d = modal('Insert pages', form, [button('Cancel', null, () => d.close()), insertButton]);
    return new Promise((resolve) => d.addEventListener('close', () => resolve(), { once: true }));
  }
  function goToPage() {
    if (!pdf) return;
    const input = el('input', {
      type: 'number',
      class: 'input',
      id: 'go-to-page',
      inputmode: 'numeric',
      min: 1,
      max: pdf.numPages,
      value: pageIndex + 1,
      required: true,
    });
    const form = el(
      'form',
      {},
      el('label', { for: 'go-to-page' }, `Page number (1 to ${pdf.numPages})`),
      input,
    );
    const go = () => {
      if (!input.reportValidity()) return;
      const target = Number(input.value) - 1;
      d.close();
      navigate(target);
    };
    form.onsubmit = (e) => {
      e.preventDefault();
      go();
    };
    const d = modal('Go to page', form, [
      button('Cancel', null, () => d.close()),
      button('Go', null, go, 'btn primary'),
    ]);
    input.focus();
    input.select();
  }
  /** A radio list of page choices shared by the print and extract dialogs. */
  function pageChoices(
    group,
    count,
    { all = group === 'print-pages', start = all ? 'all' : 'current' } = {},
  ) {
    const rangeInput = el('input', {
      type: 'text',
      class: 'input',
      placeholder: 'e.g. 1-3, 5',
      'aria-label': 'Page range',
      // No number pad: a phone's has no "-" or "," for ranges and lists.
      autocomplete: 'off',
    });
    const choice = (value, label, checked) =>
      el(
        'label',
        { class: 'choice-row' },
        el('input', { type: 'radio', name: group, value, checked }),
        el('span', {}, label),
      );
    const rangeChoice = choice('range', 'Pages', false);
    rangeInput.addEventListener('input', () => {
      rangeChoice.querySelector('input').checked = true;
    });
    const list = el(
      'div',
      { class: 'choice-list', role: 'radiogroup', 'aria-label': 'Pages to include' },
      all && choice('all', `All pages (${count})`, start === 'all'),
      // A labelled page is named by its label first, as the page caption names it.
      choice(
        'current',
        pageLabel(pageIndex)
          ? `Current page ${pageLabel(pageIndex)} (${pageIndex + 1})`
          : `Current page (${pageIndex + 1})`,
        start === 'current',
      ),
      el('div', { class: 'choice-with-input' }, rangeChoice, rangeInput),
    );
    return {
      list,
      indices: () => {
        const selected = list.querySelector('input:checked')?.value;
        if (selected === 'all') return Array.from({ length: count }, (_, i) => i);
        return selected === 'current' ? [pageIndex] : parsePageRange(rangeInput.value, count);
      },
    };
  }
  /** A labeled control inside a dialog form; extra nodes sit in a row beside the control. */
  function labeled(id, label, control, ...beside) {
    control.id = id;
    return el(
      'div',
      { class: 'field' },
      el('label', { for: id }, label),
      beside.length ? el('div', { class: 'field-inline' }, control, ...beside) : control,
    );
  }
  function selectInput(id, options, value) {
    return el(
      'select',
      { id, class: 'input' },
      ...options.map(([key, label]) =>
        el('option', { value: key, selected: key === value }, label),
      ),
    );
  }
  /** "the page" or "N pages" for a page range, which can name a page more than once. */
  const pagesPhrase = (indices) => {
    const count = new Set(indices).size;
    return count === 1 ? '所选页面' : `${count} 页`;
  };
  /** Stamp a centered text watermark on the chosen pages. */
  function watermarkDialog() {
    if (!pdf) return;
    const text = el('input', {
      class: 'input',
      value: 'CONFIDENTIAL',
      maxlength: 200,
      autocomplete: 'off',
      required: true,
      oninput: () => text.removeAttribute('aria-invalid'),
    });
    const layout = selectInput(
      'watermark-layout',
      [
        ['diagonal', 'Diagonal'],
        ['horizontal', 'Horizontal'],
      ],
      'diagonal',
    );
    const size = selectInput(
      'watermark-size',
      Object.keys(WATERMARK_SIZES).map((key) => [key, key[0].toUpperCase() + key.slice(1)]),
      'medium',
    );
    const colorPick = el('input', { type: 'color', value: '#000000' });
    // Said as a percentage, as it is shown: a bare "25" meant nothing to a screen reader.
    const opacity = el('input', {
      type: 'range',
      min: 5,
      max: 100,
      step: 5,
      value: 25,
      'aria-valuetext': '25%',
    });
    const opacityValue = el('output', { for: 'watermark-opacity' }, '25%');
    opacity.oninput = () => {
      opacityValue.textContent = `${opacity.value}%`;
      opacity.setAttribute('aria-valuetext', opacityValue.textContent);
    };
    const choices = pageChoices('watermark-pages', pdf.numPages, { all: true });
    const form = el(
      'form',
      { class: 'stack' },
      labeled('watermark-text', 'Text', text),
      el(
        'div',
        { class: 'field-grid' },
        labeled('watermark-layout', 'Layout', layout),
        labeled('watermark-size', 'Size', size),
        labeled('watermark-color', 'Color', colorPick),
        labeled('watermark-opacity', 'Opacity', opacity, opacityValue),
      ),
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      if (!text.value.trim()) {
        toast('Enter the watermark text.', { error: true });
        // Marked as refused, for screen readers too, until it is typed in.
        text.setAttribute('aria-invalid', 'true');
        text.focus();
        return;
      }
      const indices = choices.indices();
      await mutateDialog(
        d,
        (doc) =>
          addWatermark(doc, indices, {
            text: text.value.trim(),
            layout: layout.value,
            size: size.value,
            hex: colorPick.value,
            opacity: Number(opacity.value) / 100,
          }),
        `水印已添加到${pagesPhrase(indices)}。`,
      );
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Add watermark', form, [
      button('Cancel', null, () => d.close()),
      button('Add watermark', 'Stamp', apply, 'btn primary'),
    ]);
    text.focus();
    text.select();
  }
  /** Text in the corners and centers of the top and bottom edges, with tokens for numbers and dates. */
  async function headerFooterDialog(version = beginDialogRequest(), { bates = false } = {}) {
    if (!pdf) return;
    const { documentDetails } = await import('./core/details.js');
    const doc = await workingDocument(version);
    if (!doc) return;
    const details = documentDetails(doc, session.bytes);
    const labels = {
      topLeft: 'Top left',
      topCenter: 'Top center',
      topRight: 'Top right',
      bottomLeft: 'Bottom left',
      bottomCenter: 'Bottom center',
      bottomRight: 'Bottom right',
    };
    const inputs = Object.fromEntries(
      HEADER_SLOTS.map((slot) => [
        slot,
        el('input', {
          class: 'input',
          maxlength: 200,
          autocomplete: 'off',
          placeholder:
            slot === 'bottomCenter'
              ? 'Page {page} of {pages}'
              : slot === 'topLeft'
                ? '{title}'
                : slot === 'topRight'
                  ? '{date}'
                  : '',
        }),
      ]),
    );
    const size = el('input', {
      type: 'number',
      class: 'input',
      value: 10,
      min: 6,
      max: 36,
      step: 'any',
      required: true,
    });
    const choices = pageChoices('header-pages', pdf.numPages, { all: true });
    // Bates numbers count across the chosen pages with a fixed width, prefix, and suffix.
    const batesFields = {
      prefix: el('input', { class: 'input', maxlength: 40, autocomplete: 'off' }),
      start: el('input', { type: 'number', class: 'input', value: 1, min: 0, step: 1 }),
      digits: el('input', { type: 'number', class: 'input', value: 6, min: 1, max: 15, step: 1 }),
      suffix: el('input', { class: 'input', maxlength: 40, autocomplete: 'off' }),
    };
    const batesSection = el(
      'details',
      { class: 'bates-options', ...(bates && { open: true }) },
      el('summary', {}, 'Bates numbering'),
      el(
        'p',
        { class: 'muted' },
        'Put {bates} in any position to number the chosen pages, such as ABC000001.',
      ),
      el(
        'div',
        { class: 'field-grid' },
        labeled('bates-prefix', 'Prefix', batesFields.prefix),
        labeled('bates-start', 'Start number', batesFields.start),
        labeled('bates-digits', 'Number of digits', batesFields.digits),
        labeled('bates-suffix', 'Suffix', batesFields.suffix),
      ),
    );
    if (bates) inputs.bottomRight.value = '{bates}';
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'Write into any of the six places. {page}, {pages}, {date}, {title}, {file}, and {bates} are filled in for each page.',
      ),
      // Three across, as the places sit on the page: left, center, and right.
      el(
        'div',
        { class: 'field-grid header-slots' },
        ...HEADER_SLOTS.map((slot) => labeled(`header-${slot}`, labels[slot], inputs[slot])),
      ),
      el('div', { class: 'field-grid' }, labeled('header-size', 'Size (pt)', size)),
      batesSection,
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      const indices = choices.indices();
      const slots = Object.fromEntries(HEADER_SLOTS.map((slot) => [slot, inputs[slot].value]));
      const numbered = Object.values(slots).some((text) => /\{bates\}/i.test(text));
      await mutateDialog(
        d,
        (doc) =>
          addHeaderFooter(doc, indices, {
            slots,
            size: size.value,
            title: details.title || '',
            file: name.replace(/\.pdf$/i, ''),
            bates: numbered
              ? {
                  prefix: batesFields.prefix.value,
                  suffix: batesFields.suffix.value,
                  // An emptied field is no number, not zero.
                  start: batesFields.start.value.trim() ? Number(batesFields.start.value) : NaN,
                  digits: Number(batesFields.digits.value),
                }
              : null,
          }),
        `${bates && numbered ? 'Bates 编号' : '页眉和页脚'}已添加到${pagesPhrase(indices)}。`,
      );
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal(bates ? 'Bates numbering' : 'Header and footer', form, [
      button('Cancel', null, () => d.close()),
      bates
        ? button('Add Bates numbers', 'Hash', apply, 'btn primary')
        : button('Add header and footer', 'PanelTopBottomDashed', apply, 'btn primary'),
    ]);
    d.classList.add('header-footer-dialog');
    (bates ? batesFields.prefix : inputs.topLeft).focus();
  }
  /** Number the chosen pages in a corner or centered at the top or bottom. */
  function pageNumbersDialog() {
    if (!pdf) return;
    const position = selectInput(
      'numbers-position',
      NUMBER_POSITIONS.map((key) => {
        const [vertical, horizontal] = key.split('-');
        return [key, `${vertical[0].toUpperCase() + vertical.slice(1)} ${horizontal}`];
      }),
      'bottom-center',
    );
    const format = selectInput(
      'numbers-format',
      Object.entries(NUMBER_FORMATS).map(([key, template]) => [
        key,
        template.replace('{n}', '1').replace('{N}', String(pdf.numPages)),
      ]),
      'of',
    );
    const start = el('input', {
      type: 'number',
      class: 'input',
      value: 1,
      min: 0,
      max: 99999,
      step: 1,
      required: true,
    });
    const size = el('input', {
      type: 'number',
      class: 'input',
      value: 11,
      min: 6,
      max: 72,
      step: 'any',
      required: true,
    });
    const choices = pageChoices('numbers-pages', pdf.numPages, { all: true });
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'div',
        { class: 'field-grid' },
        labeled('numbers-position', 'Position', position),
        labeled('numbers-format', 'Format', format),
        labeled('numbers-start', 'Start at', start),
        labeled('numbers-size', 'Size (pt)', size),
      ),
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      if (!form.reportValidity()) return;
      const indices = choices.indices();
      await mutateDialog(
        d,
        (doc) =>
          addPageNumbers(doc, indices, {
            format: format.value,
            position: position.value,
            start: start.value,
            size: size.value,
          }),
        `页码已添加到${pagesPhrase(indices)}。`,
      );
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Add page numbers', form, [
      button('Cancel', null, () => d.close()),
      button('Add page numbers', 'Hash', apply, 'btn primary'),
    ]);
    position.focus();
  }
  /** Choose what to print, then hand the pages to the browser's print command. */
  function printDialog() {
    requireAccess('print');
    if (!pdf) return;
    const choices = pageChoices('print-pages', pdf.numPages);
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'Each page prints on its own sheet, scaled to fit. Your browser’s print dialog chooses the printer, paper, and copies.',
      ),
      choices.list,
    );
    const print = safe(async () => {
      const indices = choices.indices();
      d.close();
      await runPrint(indices);
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      print();
    };
    const d = modal('Print', form, [
      button('Cancel', null, () => d.close()),
      button('Print', 'Printer', print, 'btn primary'),
    ]);
  }
  /**
   * The layers to print: the PDF's print settings, less the layers switched off in the Layers
   * panel, which print only when visible as other PDF apps do. A layer switched on there still
   * stays off paper when the PDF says it never prints.
   */
  function printLayers() {
    if (!layerChoices.size) return undefined;
    return pdf.getOptionalContentConfig({ intent: 'print' }).then((config) => {
      for (const [id, visible] of layerChoices) {
        const group = config.getGroup(id);
        if (group && (!visible || group.usage?.print?.printState !== 'OFF'))
          config.setVisibility(id, visible);
      }
      return config;
    });
  }
  async function runPrint(indices) {
    requireAccess('print');
    if (busy || destroyed) return;
    // The Print button is disabled while the pages are prepared, which drops its focus; it
    // takes the focus back afterwards, as Undo does, unless the focus has moved on.
    const opener = document.activeElement;
    busy = readingOnly = true;
    updateStatus();
    const controller = new AbortController();
    let handing = false;
    const progress = el('p', { class: 'muted', role: 'status' }, 'Preparing pages…');
    const d = modal(
      'Printing',
      el('div', { class: 'stack' }, progress),
      [button('Cancel', null, () => controller.abort())],
      dialogOptions,
    );
    // Escape and the close button cancel too; the dialog also closes on its own right before
    // the browser's print dialog takes over.
    d.addEventListener('close', () => {
      if (!handing) controller.abort();
    });
    try {
      await printPages(pdf, indices, {
        maxDpi: access().printHighQuality ? Infinity : 150,
        layers: printLayers(),
        signal: controller.signal,
        onProgress: (done, total) => {
          if (done < total) {
            progress.textContent = t(`Preparing page ${done + 1} of ${total}…`);
            return;
          }
          handing = true;
          d.close();
        },
      });
    } catch (error) {
      if (!['AbortError', 'RenderingCancelledException'].includes(error?.name)) throw error;
    } finally {
      if (d.open) d.close();
      busy = readingOnly = false;
      updateStatus();
      if (
        opener?.isConnected &&
        opener !== document.body &&
        !opener.disabled &&
        (!document.activeElement || document.activeElement === document.body)
      )
        opener.focus({ preventScroll: true });
    }
  }
  /** Save one page as a PNG picture at 144 dpi, with its annotations. */
  function downloadPageImage(index) {
    return exportPageImages([index], { type: 'image/png', dpi: 144 });
  }
  /** Show and edit the document's title, author, subject, and keywords, with its facts. */
  async function detailsDialog(version = beginDialogRequest()) {
    if (!pdf) return;
    const { documentDetails, setDocumentDetails } = await import('./core/details.js');
    const doc = await workingDocument(version);
    if (!doc) return;
    const details = documentDetails(doc, session.bytes);
    const inputs = {};
    const initialValues = {};
    const rows = [
      ['title', 'Title'],
      ['author', 'Author'],
      ['subject', 'Subject'],
      ['keywords', 'Keywords'],
    ].map(([key, label]) => {
      const input = el('textarea', {
        class: 'input',
        id: `detail-${key}`,
        readOnly: !access().edit,
        maxlength: 1000,
        autocomplete: 'off',
      });
      input.value = details[key];
      inputs[key] = input;
      // Textareas display line breaks but normalize CR/CRLF to LF. Compare with
      // the initial control value so untouched source metadata remains exact.
      initialValues[key] = input.value;
      const resize = () => {
        input.rows = Math.max(key === 'subject' ? 2 : 1, input.value.split('\n', 4).length);
      };
      resize();
      input.addEventListener('input', resize);
      return el('div', { class: 'field' }, el('label', { for: `detail-${key}` }, label), input);
    });
    const when = (date) =>
      date ? date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '';
    const facts = [
      ['Pages', String(details.pages)],
      ['File size', formatBytes(details.size)],
      ['Created', when(details.created)],
      ['Modified', when(details.modified)],
      ['Created with', details.creator],
      ['Produced by', details.producer],
    ].filter(([, value]) => value);
    // How the PDF asks to open, and the fonts its pages use.
    const view = readInitialView(doc);
    const layout = selectInput(
      'detail-layout',
      [
        ['default', 'Default'],
        ['single', 'Single page'],
        ['continuous', 'Single page, scrolling'],
        ['two', 'Two-page'],
        ['two-continuous', 'Two-page, scrolling'],
      ],
      view.layout,
    );
    const panel = selectInput(
      'detail-panel',
      [
        ['none', 'Page only'],
        ['bookmarks', 'Bookmarks panel and page'],
        ['pages', 'Pages panel and page'],
        ['attachments', 'Attachments panel and page'],
        ['layers', 'Layers panel and page'],
      ],
      view.panel,
    );
    const openPage = el('input', {
      class: 'input',
      type: 'number',
      min: 1,
      max: details.pages,
      step: 1,
      value: view.page + 1,
    });
    const zoom = selectInput(
      'detail-zoom',
      [
        ['default', 'Default'],
        ['fit', 'Fit width'],
        ['page', 'Fit page'],
        // A magnification the list lacks is offered as the file has it, so it is kept.
        ...[0.5, 0.75, 1, 1.25, 1.5, 2, view.zoom]
          .filter((value, i, all) => typeof value === 'number' && all.indexOf(value) === i)
          .sort((a, b) => a - b)
          .map((value) => [String(value), `${Math.round(value * 1000) / 10}%`]),
      ],
      String(view.zoom),
    );
    const displayTitle = el('input', {
      type: 'checkbox',
      id: 'detail-display-title',
      checked: view.displayTitle,
    });
    const initialView = el(
      'details',
      { class: 'detail-section' },
      el('summary', {}, 'Initial view'),
      el(
        'div',
        { class: 'field-grid' },
        labeled('detail-layout', 'Page layout', layout),
        labeled('detail-panel', 'Navigation', panel),
        labeled('detail-open-page', 'Open to page', openPage),
        labeled('detail-zoom', 'Magnification', zoom),
      ),
      el(
        'label',
        { class: 'checkbox-row', for: 'detail-display-title' },
        el('span', {}, 'Window shows the name stored in the document, not the file name'),
        displayTitle,
      ),
    );
    const fonts = listFonts(doc);
    const fontList = el(
      'details',
      { class: 'detail-section' },
      el('summary', {}, `Fonts (${fonts.length})`),
      fonts.length
        ? el(
            'ul',
            { class: 'detail-fonts' },
            ...fonts.map((font) =>
              el(
                'li',
                {},
                el('span', {}, font.name),
                el(
                  'span',
                  { class: 'muted' },
                  `${font.type}${font.encoding ? `，${font.encoding}` : ''}，${
                    font.embedded ? (font.subset ? '已嵌入子集' : '已嵌入') : '未嵌入'
                  }`,
                ),
              ),
            ),
          )
        : el('p', { class: 'muted' }, 'The pages use no fonts.'),
    );
    if (!access().edit)
      [layout, panel, openPage, zoom, displayTitle].forEach((control) => (control.disabled = true));
    const form = el(
      'form',
      { class: 'stack' },
      ...rows,
      el(
        'dl',
        { class: 'detail-facts' },
        ...facts.flatMap(([term, value]) => [el('dt', {}, term), el('dd', {}, value)]),
      ),
      initialView,
      fontList,
    );
    const apply = safe(async () => {
      const values = Object.fromEntries(
        Object.entries(inputs)
          .filter(([key, input]) => input.value !== initialValues[key])
          .map(([key, input]) => [key, input.value]),
      );
      const zoomValue = ['default', 'fit', 'page'].includes(zoom.value)
        ? zoom.value
        : Number(zoom.value);
      const next = {
        layout: layout.value,
        panel: panel.value,
        page: Math.max(0, Math.min(details.pages - 1, Number(openPage.value) - 1 || 0)),
        zoom: zoomValue,
        displayTitle: displayTitle.checked,
      };
      const viewChanges = Object.fromEntries(
        Object.entries(next).filter(([key, value]) => value !== view[key]),
      );
      await mutateDialog(d, (doc) => {
        let changed = setDocumentDetails(doc, values);
        if (Object.keys(viewChanges).length) {
          writeInitialView(doc, viewChanges);
          changed = true;
        }
        return changed;
      });
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Document details', form, [
      button('Cancel', null, () => d.close()),
      ...(access().edit ? [button('Save details', 'Check', apply, 'btn primary')] : []),
    ]);
    inputs.title.focus();
  }
  /** Save the chosen pages as PNG or JPEG pictures, one file or a ZIP of them. */
  function pageImagesDialog() {
    requireAccess('copy');
    if (!pdf) return;
    const format = selectInput(
      'images-format',
      [
        ['image/png', 'PNG (sharp, larger files)'],
        ['image/jpeg', 'JPEG (smaller files)'],
      ],
      'image/png',
    );
    const dpi = selectInput(
      'images-dpi',
      [
        ['72', '72 dpi (screen)'],
        ['144', '144 dpi (sharp)'],
        ['300', '300 dpi (print)'],
      ],
      '144',
    );
    const choices = pageChoices('images-pages', pdf.numPages, { all: true });
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'Each page becomes a picture with its annotations. One page downloads as a file; several download together as a ZIP.',
      ),
      el(
        'div',
        { class: 'field-grid image-export-fields' },
        labeled('images-format', 'Format', format),
        labeled('images-dpi', 'Resolution', dpi),
      ),
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      const indices = choices.indices();
      d.close();
      await exportPageImages(indices, { type: format.value, dpi: Number(dpi.value) });
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Download pages as images', form, [
      button('Cancel', null, () => d.close()),
      button('Download', 'ImageDown', apply, 'btn primary'),
    ]);
    format.focus();
  }
  /**
   * Render the chosen pages to pictures and download them. Rendering a complex page or many
   * pages takes a while, so the editor is held busy behind a progress dialog that can
   * cancel it: an edit part way through would reload the document out from under the render.
   */
  async function exportPageImages(indices, { type, dpi }) {
    requireAccess('copy');
    if (busy || destroyed || !pdf) return;
    // Overlapping ranges describe the same picture. Render each page once, retaining
    // the requested order and avoiding duplicate filenames inside the archive.
    indices = [...new Set(indices)];
    busy = readingOnly = true;
    updateStatus();
    const controller = new AbortController();
    const progress = el('p', { class: 'muted', role: 'status' }, 'Preparing pages…');
    const d = modal(
      'Downloading pages as images',
      el('div', { class: 'stack' }, progress),
      [button('Cancel', null, () => controller.abort())],
      dialogOptions,
    );
    // Escape and the close button cancel too; the dialog closes on its own when done.
    let done = false;
    d.addEventListener('close', () => {
      if (!done) controller.abort();
    });
    const thisPdf = pdf,
      extension = type === 'image/jpeg' ? 'jpg' : 'png',
      base = safeName(name).replace(/\.pdf$/i, '');
    try {
      const files = [];
      let picture,
        total = 0;
      for (const [k, index] of indices.entries()) {
        controller.signal.throwIfAborted();
        progress.textContent = t(`Rendering page ${k + 1} of ${indices.length}…`);
        // Layers turned off in the Layers panel are left out, as they are on screen.
        const blob = await pageImage(thisPdf, index, {
          dpi,
          type,
          signal: controller.signal,
          layers: documentLayers || undefined,
        });
        if (destroyed) return;
        // Limit the base before adding the page number so long names cannot collide in a ZIP.
        const fileName = `${base} 第 ${index + 1} 页.${extension}`;
        // A single image can download directly; only a ZIP needs a copy of its bytes.
        if (indices.length === 1) picture = { name: fileName, blob };
        else {
          // The ZIP is held in memory until it downloads. Many large pictures (a long scan at
          // 300 dpi) stop here, with a way out, rather than once every page has been drawn, or
          // by running the tab out of memory.
          total += blob.size;
          if (total > MAX_SPLIT_BYTES)
            throw new Error(
              'These pictures would add up to more than 1 GB. Choose fewer pages, a lower resolution, or JPEG.',
            );
          files.push({ name: fileName, bytes: new Uint8Array(await blob.arrayBuffer()) });
        }
      }
      controller.signal.throwIfAborted();
      done = true;
      if (picture) download(picture.blob, picture.name);
      else download(new Blob(zipParts(files), { type: 'application/zip' }), `${base} 页面图片.zip`);
      const kind = type === 'image/jpeg' ? 'JPEG' : 'PNG';
      toast(
        indices.length === 1
          ? `Page ${indices[0] + 1} downloaded as a ${kind} picture.`
          : `${files.length} pages downloaded as ${kind} pictures in a ZIP.`,
      );
    } catch (error) {
      if (!['AbortError', 'RenderingCancelledException'].includes(error?.name)) throw error;
    } finally {
      done = true;
      if (d.open) d.close();
      busy = readingOnly = false;
      updateStatus();
    }
  }
  /* ---------- Drawing dimension recognition ---------- */
  const DIMENSION_TARGET_PIXELS = 3200;
  const DIMENSION_DPI_FACTORS = [1, 0.8, 0.65, 0.5];

  /** Render the page as PNG for the vision model, lowering the resolution if it is too large. */
  async function renderDimensionImage(pdfToRead, index, frame, signal) {
    const longSide = Math.max(frame.width, frame.height);
    const baseDpi = Math.min(
      300,
      Math.max(110, Math.round((72 * DIMENSION_TARGET_PIXELS) / longSide)),
    );
    let tried = -1;
    for (const factor of DIMENSION_DPI_FACTORS) {
      const dpi = Math.max(72, Math.round(baseDpi * factor));
      if (dpi === tried) continue;
      tried = dpi;
      const blob = await pageImage(pdfToRead, index, {
        dpi,
        type: 'image/png',
        signal,
        annotations: false,
        layers: documentLayers || undefined,
      });
      if (blob && blob.size > 0 && blob.size <= MAX_DIMENSION_IMAGE_BYTES) return blob;
    }
    throw new Error('The drawing is too large to send for dimension recognition.');
  }

  /** Sample the rendered page so badge placement can keep labels off drawing content. */
  async function previewContentMap(blob, frame) {
    if (typeof createImageBitmap !== 'function' || typeof document === 'undefined') return null;
    const bitmap = await createImageBitmap(blob);
    try {
      const scale = Math.min(1, 900 / Math.max(bitmap.width, bitmap.height));
      const width = Math.max(1, Math.round(bitmap.width * scale));
      const height = Math.max(1, Math.round(bitmap.height * scale));
      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = height;
      const context = canvas.getContext('2d', { willReadFrequently: true });
      if (!context) return null;
      context.fillStyle = '#ffffff';
      context.fillRect(0, 0, width, height);
      context.drawImage(bitmap, 0, 0, width, height);
      return buildContentMap(context.getImageData(0, 0, width, height), frame);
    } finally {
      bitmap.close?.();
    }
  }

  /** Recognize the current page with the company vision model, then let the user confirm the rows. */
  async function recognizeDimensionsDialog() {
    if (destroyed || busy || !pdf) return;
    if (!hostAvailable())
      throw new Error('Dimension recognition is available in the BkCad desktop app.');
    requireAccess('copy');
    await hostRecognizeAccess();
    const thisPdf = pdf;
    const pageNumber = pageIndex + 1;
    const controller = new AbortController();
    const progress = el('p', { class: 'muted', role: 'status' }, `Rendering page ${pageNumber}…`);
    const hint = el('p', { class: 'muted' }, 'This may take a while for a dense drawing.');
    const progressDialog = modal(
      'Recognize dimensions',
      el('div', { class: 'stack' }, progress, hint),
      [button('Cancel', null, () => controller.abort())],
      dialogOptions,
    );
    let finished = false;
    progressDialog.addEventListener('close', () => {
      if (!finished) controller.abort();
    });
    busy = readingOnly = true;
    updateStatus();
    let result = null,
      frame = null,
      preview = null,
      contentMap = null,
      failure = null;
    try {
      const page = await waitFor(() => thisPdf.getPage(pageNumber), controller.signal);
      controller.signal.throwIfAborted();
      const natural = page.getViewport({ scale: 1 });
      frame = { width: natural.width, height: natural.height };
      const blob = await renderDimensionImage(thisPdf, pageNumber - 1, frame, controller.signal);
      controller.signal.throwIfAborted();
      progress.textContent = t('Sending the page to the vision model…');
      const bytes = new Uint8Array(await blob.arrayBuffer());
      result = await hostRecognizeDimensions(bytes, {
        page: pageNumber,
        fileName: name,
        signal: controller.signal,
      });
      controller.signal.throwIfAborted();
      const items = normalizeRecognizedDimensions(result?.dimensions, { page: pageNumber });
      if (!items.length) throw new Error('No dimensions were recognized on this page.');
      contentMap = await previewContentMap(blob, frame).catch(() => null);
      controller.signal.throwIfAborted();
      preview = blob;
    } catch (error) {
      if (
        !controller.signal.aborted &&
        !['AbortError', 'RenderingCancelledException'].includes(error?.name)
      )
        failure = error;
    } finally {
      finished = true;
      if (progressDialog.open) progressDialog.close();
      busy = readingOnly = false;
      if (!destroyed) updateStatus();
    }
    if (destroyed || pdf !== thisPdf) return;
    if (failure) {
      toast(failure.message || 'Dimension recognition failed.', { error: true });
      return;
    }
    if (!result || !frame || !preview) return;
    try {
      openDimensionResultsDialog({
        pageNumber,
        frame,
        previewBlob: preview,
        contentMap,
        initialItems: normalizeRecognizedDimensions(result.dimensions, { page: pageNumber }),
        truncated: !!result.truncated,
        elapsedMs: Number(result.elapsedMs) || 0,
      });
    } catch (error) {
      toast(error?.message || 'Dimension recognition failed.', { error: true });
    }
  }

  /** Confirm, correct and export recognized dimensions; exports never change the open document. */
  function openDimensionResultsDialog({
    pageNumber,
    frame,
    previewBlob,
    contentMap,
    initialItems,
    truncated,
    elapsedMs,
  }) {
    let items = initialItems;
    let activeId = null;
    let working = false;
    let picker = null;
    let dialog = null;
    const previewUrl = URL.createObjectURL(previewBlob);

    const partInput = el('input', {
      id: 'dimension-part-number',
      class: 'input',
      type: 'text',
      maxlength: 100,
      autocomplete: 'off',
      spellcheck: 'false',
      placeholder: 'Part number',
    });
    const previewImg = el('img', { src: previewUrl, draggable: 'false' });
    previewImg.alt = t('Drawing preview');
    const overlay = svgEl('svg', {
      class: 'dimension-overlay',
      viewBox: `0 0 ${frame.width} ${frame.height}`,
      preserveAspectRatio: 'none',
      'aria-hidden': 'true',
    });
    const preview = el('div', { class: 'dimension-preview' }, previewImg, overlay);
    const previewPane = el(
      'section',
      { class: 'dimension-pane' },
      el(
        'div',
        { class: 'dimension-pane-head' },
        el('span', { class: 'dimension-pane-title' }, 'Drawing preview'),
      ),
      el('div', { class: 'dimension-preview-scroll' }, preview),
    );

    const list = el('div', { class: 'dimension-list' });
    const selectToggle = button('Select all', 'ListChecks', () => {
      if (!working) toggleSelectAll();
    }, 'btn dimension-select-toggle');
    const listPane = el(
      'section',
      { class: 'dimension-pane' },
      el(
        'div',
        { class: 'dimension-pane-head' },
        el('span', { class: 'dimension-pane-title' }, 'Recognized dimensions'),
        selectToggle,
      ),
      list,
    );

    const meta = el(
      'div',
      { class: 'dimension-meta' },
      el(
        'span',
        { class: 'dimension-title' },
        `Page ${pageNumber} · ${items.length} dimensions recognized`,
      ),
      elapsedMs > 0
        ? el('span', { class: 'muted' }, `Model time ${(elapsedMs / 1000).toFixed(1)} s`)
        : null,
    );
    const metaRow = el(
      'div',
      { class: 'dimension-meta-row' },
      meta,
      el(
        'div',
        { class: 'dimension-part' },
        el('label', { for: 'dimension-part-number' }, 'Part number'),
        partInput,
      ),
    );
    const warning = truncated
      ? el(
          'p',
          { class: 'dimension-warning', role: 'status' },
          'The model reached its output limit, so some dimensions may be missing from this list.',
        )
      : null;
    const columns = el(
      'div',
      { class: 'dimension-columns' },
      previewPane,
      listPane,
    );
    const body = el('div', { class: 'dimension-dialog-body' }, metaRow, warning, columns);

    const summary = el('span', { class: 'dimension-summary', role: 'status' });
    const copyBtn = button('Copy JSON', 'Copy', safe(copyJson), 'btn dimension-copy');
    const cancelBtn = button('Cancel', null, () => {
      if (dialog?.open) dialog.close();
    }, 'btn dimension-cancel');
    const generateBtn = button(
      'Generate numbered PDF',
      null,
      safe(generateNumberedPdf),
      'btn primary dimension-generate',
    );
    const actions = el(
      'div',
      { class: 'dimension-actions-inner' },
      summary,
      el('div', { class: 'dimension-action-buttons' }, copyBtn, cancelBtn, generateBtn),
    );

    dialog = modal('Confirm recognized dimensions', body, [actions], dialogOptions);
    dialog.classList.add('dimension-dialog');
    const closeBtn = dialog.querySelector('.dialog-head .icon-btn');

    partInput.addEventListener('input', () => partInput.removeAttribute('aria-invalid'));

    dialog.addEventListener(
      'cancel',
      (event) => {
        if (working) {
          event.preventDefault();
          return;
        }
        if (picker) {
          event.preventDefault();
          closePicker(true);
        }
      },
    );
    const blockWhileWorking = (event) => {
      if (!working) return;
      event.preventDefault();
      event.stopImmediatePropagation();
    };
    dialog.addEventListener('pointerdown', blockWhileWorking, true);
    dialog.addEventListener('click', blockWhileWorking, true);
    dialog.addEventListener(
      'close',
      () => {
        closePicker(false);
        URL.revokeObjectURL(previewUrl);
      },
      { once: true },
    );

    function setButtonText(btn, label) {
      const text = t(label);
      const span = btn.querySelector('span');
      if (span) span.textContent = text;
      btn.setAttribute('aria-label', text);
      btn.title = text;
    }

    function clearFeedback() {
      const feedback = dialog.querySelector('.dialog-error');
      if (!feedback) return;
      feedback.hidden = true;
      feedback.textContent = '';
    }

    function fieldWrap(label, control, extraClass = '') {
      return el(
        'div',
        { class: `dimension-field${extraClass ? ` ${extraClass}` : ''}` },
        el('span', {}, label),
        control,
      );
    }

    function textInput(item, field, label, { decimal = false } = {}) {
      const input = el('input', {
        type: 'text',
        class: 'input',
        autocomplete: 'off',
        spellcheck: 'false',
        'aria-label': label,
        'data-field': field,
        value: item[field] ?? '',
      });
      if (decimal) input.setAttribute('inputmode', 'decimal');
      input.addEventListener('input', () => {
        item[field] = input.value;
        input.removeAttribute('aria-invalid');
      });
      return input;
    }

    function focusRowControl(id, selector) {
      const row = list.querySelector(`.dimension-row[data-id="${id}"]`);
      const control = row?.querySelector(selector);
      if (control) control.focus({ preventScroll: true });
    }

    function syncControls() {
      const total = items.length;
      const selected = items.filter((item) => item.included).length;
      const allSelected = total > 0 && selected === total;
      selectToggle.disabled = working || total === 0;
      setButtonText(selectToggle, allSelected ? 'Unselect all' : 'Select all');
      summary.textContent = t(`${selected} of ${total} selected`);
    }

    function toggleSelectAll() {
      const allSelected = items.length > 0 && items.every((item) => item.included);
      for (const item of items) item.included = !allSelected;
      if (!allSelected) activeId = null;
      clearFeedback();
      renumberDimensions(items);
      renderList();
    }

    function setActive(id) {
      if (activeId === id) return;
      activeId = id;
      for (const row of list.querySelectorAll('.dimension-row'))
        row.classList.toggle('active', Number(row.dataset.id) === id);
      renderOverlay();
    }

    let markers = [];
    let markerKey = '';
    function overlayMarkers() {
      const ordered = orderedDimensions(items);
      const key = ordered.map((entry) => entry.id).join(',');
      if (key !== markerKey) {
        markerKey = key;
        markers = layoutBadges(ordered, frame, contentMap);
      }
      return markers;
    }

    function renderOverlay() {
      overlay.replaceChildren();
      const active = items.find((item) => item.id === activeId && item.included);
      if (active) {
        overlay.append(
          svgEl('rect', {
            x: (active.left / 1000) * frame.width,
            y: (active.top / 1000) * frame.height,
            width: Math.max(1, ((active.right - active.left) / 1000) * frame.width),
            height: Math.max(1, ((active.bottom - active.top) / 1000) * frame.height),
            class: 'dimension-overlay-box',
            'stroke-width': Math.max(1.2, frame.width / 500),
          }),
        );
      }
      for (const marker of overlayMarkers()) {
        const x = marker.u;
        const y = frame.height - marker.v;
        const targetX = marker.targetU;
        const targetY = frame.height - marker.targetV;
        const dx = marker.targetU - marker.u;
        const dy = marker.targetV - marker.v;
        const distance = Math.hypot(dx, dy);
        const startX = distance > marker.radius ? marker.u + (dx / distance) * marker.radius : marker.u;
        const startY = distance > marker.radius ? marker.v + (dy / distance) * marker.radius : marker.v;
        const strokeWidth = Math.min(1.6, Math.max(0.5, marker.radius * 0.13));
        overlay.append(
          svgEl('line', {
            x1: startX,
            y1: frame.height - startY,
            x2: targetX,
            y2: targetY,
            stroke: '#db2121',
            'stroke-width': Math.min(1.2, Math.max(0.5, marker.radius * 0.11)),
            'stroke-linecap': 'round',
          }),
          svgEl('circle', {
            cx: x,
            cy: y,
            r: marker.radius,
            fill: 'none',
            stroke: '#db2121',
            'stroke-width': strokeWidth,
          }),
        );
        const label = String(marker.seqNo);
        const scale = label.length <= 2 ? 1.12 : label.length === 3 ? 0.9 : 0.62;
        const text = svgEl('text', {
          x,
          y,
          fill: '#db2121',
          'text-anchor': 'middle',
          'dominant-baseline': 'central',
          'font-family': 'Arial, Helvetica, sans-serif',
          'font-weight': '700',
          'font-size': marker.radius * scale,
        });
        text.textContent = label;
        overlay.append(text);
      }
    }

    function closePicker(restoreFocus = false) {
      if (!picker) return;
      const current = picker;
      picker = null;
      current.listeners.abort();
      current.pop.remove();
      if (current.trigger?.isConnected)
        current.trigger.setAttribute('aria-expanded', 'false');
      dialog.classList.remove('picker-open');
      if (restoreFocus && current.trigger?.isConnected)
        current.trigger.focus({ preventScroll: true });
    }

    function openTypePicker(item, trigger) {
      if (working) return;
      closePicker(false);
      trigger.setAttribute('aria-expanded', 'true');
      dialog.classList.add('picker-open');
      const search = el('input', {
        type: 'text',
        class: 'input dimension-type-search',
        role: 'combobox',
        'aria-expanded': 'true',
        'aria-controls': 'dimension-type-options',
        'aria-autocomplete': 'list',
        'aria-label': 'Search dimension types',
        placeholder: 'Search dimension types',
        autocomplete: 'off',
        spellcheck: 'false',
      });
      const options = el('div', {
        id: 'dimension-type-options',
        class: 'dimension-type-options',
        role: 'listbox',
        'aria-label': 'Dimension types',
      });
      const pop = el('div', { class: 'dimension-type-picker' }, search, options);
      const listeners = new AbortController();
      const { signal } = listeners;
      let filtered = [];
      let activeIndex = Number.isInteger(item.type) ? item.type : 0;

      function renderOptions(query = '') {
        const needle = query.trim().toLowerCase();
        filtered = DIMENSION_TYPE_NAMES.map((name, type) => ({ type, name })).filter(
          (entry) => !needle || entry.name.toLowerCase().includes(needle),
        );
        activeIndex = Math.max(0, Math.min(activeIndex, filtered.length - 1));
        if (!filtered.length) {
          options.replaceChildren(
            el('div', { class: 'dimension-type-empty' }, 'No matching types.'),
          );
          search.removeAttribute('aria-activedescendant');
          return;
        }
        options.replaceChildren(
          ...filtered.map((entry, index) => {
            const option = el('button', {
              type: 'button',
              class: `dimension-type-option${entry.type === item.type ? ' selected' : ''}${index === activeIndex ? ' active' : ''}`,
              id: `dimension-type-option-${entry.type}`,
              role: 'option',
              'aria-selected': String(entry.type === item.type),
              tabindex: '-1',
            });
            option.append(el('span', {}, entry.name));
            if (entry.type === item.type) option.append(icon('Check', 14, { plain: true }));
            option.addEventListener('pointerdown', (event) => event.preventDefault());
            option.addEventListener('click', () => choose(entry.type));
            return option;
          }),
        );
        const active = options.children[activeIndex];
        if (active) {
          search.setAttribute('aria-activedescendant', active.id);
          active.scrollIntoView({ block: 'nearest' });
        } else search.removeAttribute('aria-activedescendant');
      }

      function choose(type) {
        closePicker(false);
        clearFeedback();
        applyDimensionType(item, type);
        renderList();
        focusRowControl(item.id, '.dimension-type-button');
      }

      search.addEventListener('input', () => {
        activeIndex = 0;
        renderOptions(search.value);
      });
      search.addEventListener('keydown', (event) => {
        if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
          if (!filtered.length) return;
          event.preventDefault();
          activeIndex =
            (activeIndex + (event.key === 'ArrowDown' ? 1 : -1) + filtered.length) %
            filtered.length;
          renderOptions(search.value);
        } else if (event.key === 'Enter') {
          if (filtered[activeIndex]) {
            event.preventDefault();
            event.stopPropagation();
            choose(filtered[activeIndex].type);
          }
        } else if (event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          closePicker(true);
        } else if (event.key === 'Tab') {
          closePicker(false);
        }
      });
      const onPointerDown = (event) => {
        if (pop.contains(event.target) || trigger.contains(event.target)) return;
        closePicker(false);
      };
      const onFocusIn = (event) => {
        if (pop.contains(event.target) || trigger.contains(event.target)) return;
        closePicker(false);
      };
      dialog.addEventListener('pointerdown', onPointerDown, { capture: true, signal });
      dialog.addEventListener('focusin', onFocusIn, { capture: true, signal });
      window.addEventListener('resize', () => closePicker(false), { signal });
      list.addEventListener('scroll', () => closePicker(false), { capture: true, signal });

      dialog.append(pop);
      picker = { item, trigger, pop, search, listeners };
      renderOptions('');
      const rect = trigger.getBoundingClientRect();
      pop.style.width = `${Math.min(Math.max(rect.width, 220), window.innerWidth - 16)}px`;
      const popRect = pop.getBoundingClientRect();
      const left = Math.max(8, Math.min(rect.left, window.innerWidth - popRect.width - 8));
      const below = rect.bottom + 4;
      const above = rect.top - 4 - popRect.height;
      const top =
        below + popRect.height <= window.innerHeight - 8
          ? below
          : above >= 8
            ? above
            : Math.max(8, window.innerHeight - popRect.height - 8);
      pop.style.left = `${left}px`;
      pop.style.top = `${top}px`;
      search.focus({ preventScroll: true });
    }

    function validate() {
      clearFeedback();
      dialog
        .querySelectorAll('[aria-invalid="true"]')
        .forEach((node) => node.removeAttribute('aria-invalid'));
      const feedback = dialog.querySelector('.dialog-error');
      const showError = (message) => {
        if (feedback) {
          feedback.textContent = t(message);
          feedback.hidden = false;
          feedback.scrollIntoView({ block: 'nearest' });
        }
        return null;
      };
      if (!partInput.value.trim()) {
        partInput.setAttribute('aria-invalid', 'true');
        partInput.focus({ preventScroll: true });
        partInput.select();
        return showError('Enter a part number.');
      }
      const issues = dimensionIssues(items);
      if (!issues.length) {
        try {
          return { jsonText: serializePartQcDimensions(items, partInput.value) };
        } catch (error) {
          return showError(error?.message || 'Check the highlighted dimension fields.');
        }
      }
      if (issues[0].field === 'selection') {
        const first = items[0]
          ? list.querySelector(
              `.dimension-row[data-id="${items[0].id}"] .dimension-include`,
            )
          : null;
        first?.focus({ preventScroll: true });
        return showError('Select at least one dimension.');
      }
      for (const issue of issues) {
        const field = list.querySelector(
          `.dimension-row[data-id="${issue.id}"] [data-field="${issue.field}"]`,
        );
        if (field) field.setAttribute('aria-invalid', 'true');
      }
      const firstIssue = issues[0];
      const firstItem = items.find((item) => item.id === firstIssue.id);
      const firstField = list.querySelector(
        `.dimension-row[data-id="${firstIssue.id}"] [data-field="${firstIssue.field}"]`,
      );
      firstField?.focus({ preventScroll: true });
      if (firstField instanceof HTMLInputElement) firstField.select();
      const seq = firstItem?.seqNo ?? 0;
      const messages = {
        nominalValue: `Dimension ${seq}: enter a valid nominal value.`,
        upperTolerance: `Dimension ${seq}: enter a valid upper tolerance.`,
        lowerTolerance: `Dimension ${seq}: enter a valid lower tolerance.`,
        nominalText: `Dimension ${seq}: enter the nominal text.`,
      };
      return showError(
        messages[firstIssue.field] || 'Check the highlighted dimension fields.',
      );
    }

    async function copyJson() {
      if (working) return;
      closePicker(false);
      const built = validate();
      if (!built) return;
      await copyText(built.jsonText);
      toast('BKERP C dimension JSON copied.');
    }

    async function generateNumberedPdf() {
      if (working) return;
      closePicker(false);
      const built = validate();
      if (!built) return;
      if (destroyed) return;
      setWorking(true);
      try {
        const annotated = await annotateDimensions(session.bytes.slice(), items, {
          occupancy: contentMap,
        });
        if (destroyed) return;
        const output = await exportBytes(annotated, protection);
        const base = safeName(name).replace(/\.pdf$/i, '').trim() || 'drawing';
        const written = await writeFile(output, `${base}_尺寸编号.pdf`, {
          saveAs: true,
          track: false,
        });
        if (!written) return;
        const jsonName = written.name.replace(/\.pdf$/i, '') + '.json';
        const jsonPath = written.path.replace(/\.pdf$/i, '') + '.json';
        try {
          await writeFile(new TextEncoder().encode(built.jsonText), jsonName, {
            path: jsonPath,
            saveAs: false,
            track: false,
            type: 'application/json',
          });
        } catch (error) {
          throw new Error(
            `The numbered PDF was saved as ${written.name}, but the BKERP C JSON could not be saved: ${reasonOf(error)}.`,
          );
        }
        if (dialog.open) dialog.close();
        if (!destroyed) toast('Saved numbered PDF and BKERP C JSON.');
      } catch (error) {
        if (!destroyed && dialog.open) {
          setWorking(false);
          const feedback = dialog.querySelector('.dialog-error');
          if (feedback) {
            feedback.textContent = t(error?.message || 'The PDF could not be written.');
            feedback.hidden = false;
            feedback.scrollIntoView({ block: 'nearest' });
          }
        }
      } finally {
        if (dialog.open && working) setWorking(false);
      }
    }

    function setWorking(on) {
      working = on;
      dialog.classList.toggle('dimension-working', on);
      dialog.setAttribute('aria-busy', String(on));
      body.inert = on;
      if (closeBtn) closeBtn.disabled = on;
      copyBtn.disabled = on;
      cancelBtn.disabled = on;
      generateBtn.disabled = on;
      setButtonText(generateBtn, on ? 'Generating…' : 'Generate numbered PDF');
      if (on) selectToggle.disabled = true;
      else syncControls();
    }

    function dimensionRow(item) {
      const include = el('input', {
        type: 'checkbox',
        class: 'dimension-include',
        'aria-label': 'Include dimension',
      });
      include.checked = !!item.included;
      include.addEventListener('change', () => {
        item.included = include.checked;
        if (!item.included && activeId === item.id) activeId = null;
        clearFeedback();
        renumberDimensions(items);
        renderList();
        focusRowControl(item.id, '.dimension-include');
      });
      const seq = el(
        'span',
        { class: `dimension-seq${item.included ? '' : ' none'}` },
        item.included ? String(item.seqNo) : '—',
      );
      const raw = el('span', { class: 'dimension-raw' });
      raw.textContent = item.rawText || dimensionTypeName(item.type) || '—';
      raw.title = raw.textContent;
      const remove = iconButton(
        'Delete dimension',
        'Trash2',
        () => {
          items = items.filter((entry) => entry.id !== item.id);
          if (activeId === item.id) activeId = null;
          clearFeedback();
          renumberDimensions(items);
          renderList();
          const first = list.querySelector('.dimension-row .dimension-include');
          first?.focus({ preventScroll: true });
        },
        { class: 'icon-btn dimension-delete' },
      );
      const head = el(
        'div',
        { class: 'dimension-row-head' },
        include,
        seq,
        raw,
        remove,
      );

      const typeLabel = el('span', {}, dimensionTypeName(item.type) || '—');
      const typeButton = el(
        'button',
        {
          type: 'button',
          class: 'input dimension-type-button',
          'aria-haspopup': 'listbox',
          'aria-expanded': 'false',
          'aria-label': 'Dimension type',
          title: 'Dimension type',
        },
        typeLabel,
        icon('ChevronDown', 14),
      );
      typeButton.addEventListener('click', () => {
        if (picker?.trigger === typeButton) closePicker(true);
        else openTypePicker(item, typeButton);
      });
      typeButton.addEventListener('keydown', (event) => {
        if (event.key === 'ArrowDown' && !picker) {
          event.preventDefault();
          openTypePicker(item, typeButton);
        }
      });

      const importance = selectInput(
        `dimension-importance-${item.id}`,
        [
          ['0', 'General'],
          ['1', 'Major'],
          ['2', 'Critical'],
        ],
        String(item.importance),
      );
      importance.setAttribute('aria-label', t('Importance'));
      importance.addEventListener('change', () => {
        item.importance = Number(importance.value);
      });

      const remarks = el('input', {
        type: 'text',
        class: 'input',
        maxlength: 500,
        autocomplete: 'off',
        'data-field': 'remarks',
        'aria-label': 'Remarks',
        value: item.remarks ?? '',
      });
      remarks.addEventListener('input', () => {
        item.remarks = remarks.value;
      });

      const fields = el('div', { class: 'dimension-fields' });
      fields.append(
        fieldWrap('Dimension type', typeButton),
        fieldWrap('Importance', importance),
        fieldWrap('Remarks', remarks),
      );
      if (item.isNumeric) {
        fields.append(
          fieldWrap(
            'Nominal value',
            textInput(item, 'nominalValue', 'Nominal value', { decimal: true }),
          ),
          fieldWrap(
            'Upper tolerance',
            textInput(item, 'upperTolerance', 'Upper tolerance', { decimal: true }),
          ),
          fieldWrap(
            'Lower tolerance',
            textInput(item, 'lowerTolerance', 'Lower tolerance', { decimal: true }),
          ),
        );
      } else {
        fields.append(
          fieldWrap(
            'Nominal text',
            textInput(item, 'nominalText', 'Nominal text'),
            'span-all',
          ),
        );
      }

      const row = el(
        'div',
        {
          class: `dimension-row${item.included ? '' : ' excluded'}${item.id === activeId ? ' active' : ''}`,
          'data-id': String(item.id),
        },
        head,
        fields,
      );
      row.addEventListener('pointerenter', () => setActive(item.id));
      row.addEventListener('focusin', () => setActive(item.id));
      return row;
    }

    function renderList() {
      closePicker(false);
      list.replaceChildren(...items.map((item) => dimensionRow(item)));
      if (!items.length) {
        list.append(
          el(
            'p',
            { class: 'dimension-empty' },
            'No dimensions left. Close this dialog and recognize again.',
          ),
        );
      }
      syncControls();
      renderOverlay();
    }

    renderList();
  }

  /* ---------- Comments drawn as annotations ---------- */
  /**
   * Ask for a comment's text and add the comment with `add(doc, text)`; resolves when the
   * dialog closes. Words that cannot be added (a script the text font lacks) stay in the
   * dialog to be changed, rather than being lost with it.
   */
  function commentTextDialog(title, add) {
    return new Promise((resolve) => {
      const area = el('textarea', { class: 'input', dir: 'auto', rows: 4, maxlength: 20000 });
      const done = safe(async () => {
        // An empty box would be a frame with nothing to read, left on the page.
        if (!area.value.trim()) {
          toast(`请在${t(title)}中填写内容。`, { error: true });
          area.focus();
          return;
        }
        try {
          await mutateDialog(d, (doc) => add(doc, area.value), null, 'annotate');
        } finally {
          // The text field, disabled while the comment was added, takes the keyboard back.
          if (d.open && !destroyed) area.focus();
        }
      });
      const d = modal(
        title,
        el('div', { class: 'stack' }, labeled('comment-text', 'Text', area)),
        [button('Cancel', null, () => d.close()), button('Add', null, done, 'btn primary')],
        dialogOptions,
      );
      d.addEventListener('close', () => resolve(), { once: true });
      area.focus();
    });
  }
  /** Draw the clicked corners of a perimeter or an area, and the edge to the pointer. */
  let measurePage = 0;
  function drawMeasurePath(pointer) {
    const ctx = clearOverlay();
    if (!measurePath.length) return;
    ctx.setTransform(overlay.width / viewport.width, 0, 0, overlay.height / viewport.height, 0, 0);
    ctx.strokeStyle = toolColors.comment;
    ctx.lineWidth = 1.5;
    const screen = measurePath.map((point) => viewport.convertToViewportPoint(point.x, point.y));
    ctx.beginPath();
    screen.forEach(([x, y], i) => (i ? ctx.lineTo(x, y) : ctx.moveTo(x, y)));
    if (pointer) ctx.lineTo(pointer.x, pointer.y);
    if (measureMode.value === 'area') ctx.closePath();
    ctx.stroke();
    const points = pointer ? [...measurePath, pdfPoint(pointer)] : measurePath;
    hint.textContent = measureLabel(measureMode.value === 'area' ? 'area' : 'distance', points, {
      ...measureScale,
      userUnit: viewport.userUnit,
    });
  }
  overlay.addEventListener('pointermove', (e) => {
    if (tool === 'measure' && measurePath.length && measurePage === pageIndex && !gesture)
      drawMeasurePath(screenPoint(e));
  });
  overlay.addEventListener('dblclick', () => {
    if (!viewing() && tool === 'measure' && measurePath.length) safe(finishMeasure)();
  });
  /** Turn the clicked corners into a measured comment: a path or an area with its label. */
  async function finishMeasure() {
    // A double-click also clicked the last corner twice.
    const points = measurePath.filter(
      (point, i, all) => !i || Math.hypot(point.x - all[i - 1].x, point.y - all[i - 1].y) > 0.5,
    );
    const page = measurePage;
    measurePath = [];
    clearOverlay();
    const area = measureMode.value === 'area';
    if (points.length < (area ? 3 : 2)) {
      hint.textContent = measureHint();
      return;
    }
    await addMeasurement(page, area ? 'area' : 'perimeter', points);
  }
  async function addMeasurement(page, kind, points) {
    const scale = { ...measureScale, userUnit: viewport.userUnit };
    const label = measureLabel(kind === 'area' ? 'area' : 'distance', points, scale);
    const author = '';
    const xs = points.map((p) => p.x),
      ys = points.map((p) => p.y);
    const center =
      kind === 'distance'
        ? { x: (points[0].x + points[1].x) / 2, y: (points[0].y + points[1].y) / 2 }
        : {
            x: (Math.min(...xs) + Math.max(...xs)) / 2,
            y: (Math.min(...ys) + Math.max(...ys)) / 2,
          };
    const fontSize = 9 / viewport.userUnit;
    const labelWidth = label.length * fontSize * 0.6 + 8 / viewport.userUnit,
      labelHeight = fontSize * 1.6;
    // The label sits centered just above the middle, as the page reads, turned or not; below
    // it by the top edge of the page, and moved in from the sides, so it stays on the page.
    const [cx, cy] = viewport.convertToViewportPoint(center.x, center.y);
    const unit = screenUnit();
    const above = cy - (2 + labelHeight) * unit;
    const labelRect = readerRectOnPage(
      { x: cx - (labelWidth / 2) * unit, y: above >= 0 ? above : cy + 2 * unit },
      labelWidth,
      labelHeight,
    );
    await mutate(
      async (doc) => {
        const shape = addShapeAnnotation(doc, page, {
          kind: kind === 'area' ? 'polygon' : kind === 'distance' ? 'line' : 'polyline',
          points,
          color: toolColors.comment,
          width: 1 / viewport.userUnit,
          author,
          text: label,
        });
        const caption = await addTextBox(doc, page, {
          rect: labelRect,
          text: label,
          fontSize,
          color: toolColors.comment,
          fill: '#ffffff',
          borderWidth: 0,
          align: 'center',
          author,
        });
        // The label is part of the measurement: listed with it, and moved or deleted with it.
        groupAnnotation(doc, page, caption, shape);
      },
      `Measured: ${label}.`,
      'annotate',
    );
    hint.textContent = measureHint();
  }
  /** Place the comment a gesture drew: a text box, a callout, a shape, or a pencil stroke. */
  async function placeComment(g, end) {
    const author = '';
    const hex = g.hex;
    // At least half a point, in the page's own units, which may be larger than points.
    const width = Math.max(0.5 / viewport.userUnit, g.width);
    const moved = Math.hypot(end.x - g.start.x, end.y - g.start.y) >= 4;
    // A drag along a line holds no box: a text box then takes its clicked size, and a box
    // shape is not drawn, as for a click, instead of hiding its words or failing.
    const boxed = Math.min(Math.abs(end.x - g.start.x), Math.abs(end.y - g.start.y)) >= 8;
    if (g.type === 'measure') {
      if (!moved) return;
      return addMeasurement(g.page, 'distance', [pdfPoint(g.start), pdfPoint(end)]);
    }
    if (g.type === 'pencil') {
      if (g.points.length < 2) return;
      const points = g.points.map(pdfPoint);
      return commitDrawing(
        (doc) => addInkAnnotation(doc, g.page, { strokes: [points], color: hex, width, author }),
        'annotate',
      );
    }
    if (g.type === 'cshape') {
      const kind = g.commentKind;
      if (!moved || (!boxed && kind !== 'line' && kind !== 'arrow')) return;
      const from = pdfPoint(g.start),
        to = pdfPoint(end);
      return commitDrawing(
        (doc) =>
          addShapeAnnotation(doc, g.page, {
            kind,
            ...(kind === 'line' || kind === 'arrow'
              ? { points: [from, to] }
              : { rect: normalizeRect(from, to) }),
            color: hex,
            width,
            author,
          }),
        'annotate',
      );
    }
    // Sizes in points: a page with a UserUnit has larger units than that.
    const pt = 1 / viewport.userUnit;
    const fontSize = commentSize * pt,
      borderWidth = pt;
    if (g.type === 'textbox') {
      const rect = boxed
        ? normalizeRect(pdfPoint(g.start), pdfPoint(end))
        : readerRectOnPage(g.start, 180 * pt, 50 * pt);
      return commentTextDialog('Text box', (doc, text) =>
        addTextBox(doc, g.page, {
          rect,
          text,
          fontSize,
          borderColor: hex,
          borderWidth,
          author,
          // Taller, as the words need, so none are hidden below the box.
          fit: true,
        }),
      );
    }
    if (g.type === 'callout') {
      const anchor = pdfPoint(g.start);
      const corner = moved ? end : { x: g.start.x + 60, y: g.start.y - 60 };
      // The box grows from the dragged-to corner away from its point, which it must not cover:
      // leftwards when dragged to the left, upwards when dragged straight up.
      const unit = screenUnit() * pt;
      const [w, h] = [180 * unit, 50 * unit];
      const x = corner.x < g.start.x ? corner.x - w : corner.x;
      const y = corner.x === g.start.x && corner.y < g.start.y ? corner.y - h : corner.y;
      // Moved onto the page, as long as it does not cover the point; a click by the right
      // edge may put the box on the point's left instead.
      const onPage = [x, ...(moved ? [] : [g.start.x - 60 - w])]
        .map((left) => ({
          x: Math.max(0, Math.min(left, viewport.width - w)),
          y: Math.max(0, Math.min(y, viewport.height - h)),
        }))
        .find(
          (box) =>
            g.start.x < box.x ||
            g.start.x > box.x + w ||
            g.start.y < box.y ||
            g.start.y > box.y + h,
        );
      const rect = readerRect(onPage ?? { x, y }, 180 * pt, 50 * pt);
      return commentTextDialog('Callout', (doc, text) =>
        addCallout(doc, g.page, {
          rect,
          anchor,
          text,
          fontSize,
          borderColor: hex,
          borderWidth,
          author,
          fit: true,
        }),
      );
    }
  }
  async function removeAnnotation(entry) {
    await mutate(
      (doc) => deleteAnnotation(doc, pageIndex, entry.id),
      `已删除${t(entry.kind)}。`,
      'annotate',
    );
    // The deleted comment or its Delete button held the focus; keep it on the page, as
    // deleting a markup does.
    if (!destroyed && document.activeElement === document.body)
      overlay.focus({ preventScroll: true });
  }
  /**
   * A comment's review status, its replies (and theirs, beneath them), and a box to reply:
   * the same controls for every kind of comment. `run(operation, message, control)` applies
   * `operation(doc, id)`; `control` is the label of the control that made the change, for
   * panels that are drawn again afterwards to give the keyboard focus back to.
   */
  function commentThread(entry, run) {
    const author = () => '';
    const status = el(
      'select',
      {
        'aria-label': 'Review status',
        disabled: !access().annotate,
        onchange: () =>
          safe(() =>
            run(
              (doc, id) =>
                setReviewState(doc, pageIndex, id, { state: status.value, author: author() }),
              `状态已设为“${t(status.value)}”。`,
              'Review status',
            ),
          )(),
      },
      ...REVIEW_STATES.map((state) =>
        el('option', { value: state, selected: (entry.state || 'None') === state }, state),
      ),
    );
    const replyText = el('textarea', {
      class: 'input',
      dir: 'auto',
      rows: 2,
      placeholder: 'Write a reply',
      'aria-label': 'Reply text',
    });
    const reply = safe(async () => {
      const text = replyText.value.trim();
      if (!text) return;
      // A panel drawn again while the reply is added does not carry it over as a draft.
      replyText.dataset.sent = replyText.value;
      try {
        await run(
          (doc, id) => addReply(doc, pageIndex, id, { text, author: author() }),
          'Reply added.',
          'Reply text',
        );
      } finally {
        delete replyText.dataset.sent;
      }
    });
    const when = (date) =>
      date ? date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '';
    const replySnippet = (item) => {
      const words = [
        ...String(item.contents || '')
          .trim()
          .replace(/\s+/g, ' '),
      ];
      return words.length ? `: ${words.slice(0, 40).join('')}${words.length > 40 ? '…' : ''}` : '';
    };
    // Replies to a reply sit beneath it, as in the thread they belong to.
    const replyItems = (items) =>
      items.map((item) =>
        el(
          'li',
          {},
          el(
            'div',
            { class: 'reply-head' },
            el(
              'span',
              { class: 'reply-meta muted' },
              [item.author, when(item.modified)].filter(Boolean).join(' · '),
            ),
            // A reply sent by mistake, or no longer wanted, can be taken back as in other
            // PDF editors; replies to it go with it. Named with its first words too: one
            // reviewer's replies all read "Delete reply from Grace" to a screen reader.
            iconButton(
              `删除回复${item.author ? `（来自 ${item.author}）` : ''}${replySnippet(item)}`,
              'Trash2',
              safe(() =>
                run(
                  (doc) => deleteAnnotation(doc, pageIndex, item.id),
                  'Reply deleted.',
                  'Reply text',
                ),
              ),
              {
                class: 'icon-btn reply-delete',
                disabled: !access().annotate || item.locked || item.readOnly,
              },
            ),
          ),
          el('span', { class: 'reply-text', dir: 'auto' }, item.contents || ''),
          item.replies?.length > 0 &&
            el('ul', { class: 'annotation-replies' }, ...replyItems(item.replies)),
        ),
      );
    const replies = replyItems(entry.replies || []);
    return {
      status: el('label', { class: 'annotation-status' }, el('span', {}, 'Status'), status),
      replies:
        replies.length > 0 &&
        el('ul', { class: 'annotation-replies', 'aria-label': 'Replies' }, ...replies),
      replyText,
      replyButton: button('Reply', null, reply, 'btn', { disabled: !access().annotate }),
    };
  }
  /** The selected comment's text, look, replies, and review status in the properties panel. */
  function showAnnotationProperties(entry) {
    annotationTextDraft = null;
    if (!entry) return properties.clear('annotation');
    // A stamp keeps its own art and a read-only comment takes no change: offer only what applies.
    const editable = entry.editable && !entry.locked && !entry.readOnly && access().annotate;
    const accepts = (key) => editable && annotationAccepts(entry.subtype, key);
    // Leaving the Comment field for another control saves it, and the click that left it
    // would otherwise find the editor busy with that save and be dropped: it waits instead.
    const afterText = (action) =>
      safe(async () => {
        await saveText();
        if (!destroyed) await action();
      })();
    const apply = (changes, message = null) =>
      afterText(() =>
        mutate((doc) => editAnnotation(doc, pageIndex, entry.id, changes), message, 'annotate', {
          retainScale: true,
        }),
      );
    const text = el('textarea', {
      class: 'input',
      dir: 'auto',
      rows: 3,
      maxlength: 20000,
      'aria-label': entry.subtype === 'FreeText' ? 'Text' : 'Comment',
      readOnly: !!entry.lockedContents || !!entry.readOnly || !access().annotate,
    });
    text.value = entry.contents || '';
    // Saved once, from whichever comes first: the field's change or a save of the PDF.
    let savedText = text.value,
      savingText = null;
    const saveText = () => {
      if (text.readOnly || !text.isConnected || text.value === savedText) return savingText;
      const previous = savedText,
        value = (savedText = text.value);
      return (savingText = mutate(
        (doc) => editAnnotation(doc, pageIndex, entry.id, { contents: value }),
        null,
        'annotate',
        { retainScale: true },
      ).catch((error) => {
        savedText = previous;
        throw error;
      }));
    };
    annotationTextDraft = saveText;
    text.addEventListener('change', () => safe(saveText)());
    const color = el('input', {
      type: 'color',
      value: entry.color || '#e5322d',
      'aria-label': entry.subtype === 'FreeText' ? 'Text color' : 'Color',
      disabled: !accepts('color'),
      onchange: () => apply({ color: color.value }),
    });
    const fillable = ['Square', 'Circle', 'Polygon', 'FreeText'].includes(entry.subtype);
    const fill = el('input', {
      type: 'color',
      value: entry.fill || '#ffffff',
      'aria-label': 'Fill color',
      disabled: !accepts('fill'),
      onchange: () => apply({ fill: fill.value }),
    });
    const noFill = el('input', {
      type: 'checkbox',
      checked: !entry.fill,
      'aria-label': 'No fill',
      disabled: !accepts('fill'),
      onchange: () => apply({ fill: noFill.checked ? null : fill.value }),
    });
    // Widths and sizes in points, which a page with a UserUnit makes larger than its units.
    const pagePt = viewport.userUnit;
    const points = (entry.width ?? 1) * pagePt;
    const width = el(
      'select',
      {
        'aria-label': 'Line width',
        disabled: !accepts('width'),
        onchange: () => apply({ width: Number(width.value) / pagePt }),
      },
      // A width from another editor is listed too, so the field shows the width it has.
      ...[0.5, 1, 2, 3, 4, 6, 8, Math.round(points * 100) / 100]
        .filter((n, i, all) => all.findIndex((m) => Math.abs(m - n) < 0.01) === i)
        .sort((a, b) => a - b)
        .map((n) => el('option', { value: n, selected: Math.abs(points - n) < 0.01 }, `${n} pt`)),
    );
    const opacity = el('input', {
      type: 'range',
      min: 10,
      max: 100,
      step: 5,
      value: Math.round((entry.opacity ?? 1) * 100),
      'aria-label': 'Opacity',
      // Said as a percentage: a bare "100" meant nothing to a screen reader.
      'aria-valuetext': `${Math.round((entry.opacity ?? 1) * 100)}%`,
      oninput: (e) => e.target.setAttribute('aria-valuetext', `${e.target.value}%`),
      disabled: !accepts('opacity'),
      // Held arrow keys step on until they are let go; a click or drag ends at once.
      onchange: () => !opacityHeld && restOpacity(),
      onkeydown: (e) => {
        if (!e.key.startsWith('Arrow') && !['Home', 'End', 'PageUp', 'PageDown'].includes(e.key))
          return;
        opacityHeld = true;
        clearTimeout(opacityTimer);
      },
      onkeyup: () => {
        if (!opacityHeld) return;
        opacityHeld = false;
        restOpacity();
      },
      // Saved once the keys rest, not on leaving: a save started by a press on Download
      // would turn Download off before its click, and a save takes the opacity along anyway.
      onblur: () => {
        if (!opacityHeld) return;
        opacityHeld = false;
        restOpacity();
      },
    });
    // Each arrow key press steps the opacity. Saved press by press, the panel was drawn again
    // while the next was pressed, and that press was lost: six presses made one step. The
    // steps are saved as one change once the keys rest, as a comment's nudges are.
    let opacityHeld = false,
      opacityTimer = 0,
      savedOpacity = Math.round((entry.opacity ?? 1) * 100);
    const saveOpacity = () => {
      clearTimeout(opacityTimer);
      opacityTimer = 0;
      const value = Number(opacity.value);
      if (opacity.disabled || !opacity.isConnected || value === savedOpacity) return;
      // Another edit being applied would turn this one away: it waits for that one.
      if (busy) return void restOpacity();
      savedOpacity = value;
      return apply({ opacity: value / 100 });
    };
    const restOpacity = () => {
      clearTimeout(opacityTimer);
      opacityTimer = setTimeout(saveOpacity, 250);
    };
    // A save or download meanwhile takes the opacity along, as it does the typed comment.
    annotationTextDraft = async () => {
      await saveText();
      await saveOpacity();
    };
    const fontSize =
      entry.subtype === 'FreeText' &&
      el('input', {
        type: 'number',
        // The sizes a text box takes, 1 to 288 points; the field reports any other value itself.
        min: 1,
        max: 288,
        step: 'any',
        required: true,
        value: Number(((entry.fontSize || 12 / pagePt) * pagePt).toPrecision(12)),
        'aria-label': 'Font size',
        disabled: !accepts('fontSize'),
        onchange: () => {
          if (fontSize.reportValidity()) apply({ fontSize: Number(fontSize.value) / pagePt });
        },
      });
    // The size as the page shows it, in points: the keyboard's way to resize a comment (or a
    // callout's text box), as dragging a corner does. The top left corner stays where it is.
    const sizing = editable && resizeBox(entry);
    const shownBox = (box) => {
      const [x1, y1] = viewport.convertToViewportPoint(box.x, box.y),
        [x2, y2] = viewport.convertToViewportPoint(box.x + box.width, box.y + box.height);
      const unit = screenUnit() / pagePt;
      return {
        x: Math.min(x1, x2),
        y: Math.min(y1, y2),
        size: [Math.abs(x2 - x1) / unit, Math.abs(y2 - y1) / unit],
      };
    };
    const sizeFields = sizing
      ? [0, 1].map((axis) =>
          el('input', {
            type: 'number',
            min: 1,
            max: 14400,
            step: 'any',
            required: true,
            value: Number(shownBox(sizing.box).size[axis].toFixed(2)),
            'aria-label': `${t(entry.kind)}${axis ? '高度' : '宽度'}（磅）`,
            onchange: (e) => {
              if (!e.target.reportValidity()) return;
              const shown = shownBox(sizing.box);
              // As a dragged corner stops at the page's edge, the size stops where the comment
              // would leave the page, as it is shown (turned or not); one already past the edge
              // may keep its size.
              const room =
                ((axis ? viewport.height - shown.y : viewport.width - shown.x) * pagePt) /
                screenUnit();
              const limit = Math.max(1, room, shown.size[axis]);
              if (Number(e.target.value) > limit) e.target.value = Number(limit.toFixed(2));
              const size = shown.size.map((value, i) =>
                i === axis ? Math.min(Number(e.target.value), limit) : value,
              );
              if (Math.abs(size[axis] - shown.size[axis]) < 0.005) return;
              apply({ [sizing.key]: readerRect(shown, size[0] / pagePt, size[1] / pagePt) });
            },
          }),
        )
      : [];
    // A line's or arrow's length and angle as the page shows it: the keyboard's way to move its
    // end, as dragging that end does. The start stays where it is (an arrow's tail).
    const line =
      editable && reshapable(entry) && entry.subtype === 'Line' && entry.points?.length === 2;
    const lineShape = () => {
      const [[x1, y1], [x2, y2]] = entry.points.map((p) =>
        viewport.convertToViewportPoint(p.x, p.y),
      );
      const unit = screenUnit() / pagePt;
      const angle = (Math.atan2(y1 - y2, x2 - x1) * 180) / Math.PI;
      return {
        start: { x: x1, y: y1 },
        length: Math.hypot(x2 - x1, y2 - y1) / unit,
        angle: (angle + 360) % 360,
      };
    };
    const lineFields = line
      ? [
          ['length', 'Length', 'length in points', { min: 1, max: 14400 }],
          ['angle', 'Angle', 'angle in degrees', { min: -360, max: 360 }],
        ].map(([key, shown, spoken, range]) =>
          el(
            'label',
            key === 'length' ? { class: 'annotation-pair' } : {},
            el('span', {}, shown),
            // An angle is shown in degrees, with its sign, as an object's angle is.
            el(
              'span',
              { class: 'annotation-field' },
              el('input', {
                type: 'number',
                ...range,
                step: 'any',
                required: true,
                value: Number(lineShape()[key].toFixed(key === 'angle' ? 1 : 2)),
                'aria-label': `${entry.kind} ${spoken}`,
                onchange: (e) => {
                  if (!e.target.reportValidity()) return;
                  const now = lineShape();
                  const next = { ...now, [key]: Number(e.target.value) };
                  if (Math.abs(next[key] - now[key]) < (key === 'angle' ? 0.05 : 0.005)) return;
                  const reach = (next.length / pagePt) * screenUnit(),
                    turn = (next.angle * Math.PI) / 180;
                  const end = pdfPoint({
                    x: now.start.x + reach * Math.cos(turn),
                    y: now.start.y - reach * Math.sin(turn),
                  });
                  const [start] = entry.points;
                  apply({ points: [{ x: start.x, y: start.y }, end] });
                },
              }),
              key === 'angle' && el('span', { 'aria-hidden': 'true' }, '°'),
            ),
          ),
        )
      : [];
    const when = (date) =>
      date ? date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '';
    const thread = commentThread(entry, async (operation, message, control) => {
      await saveText();
      await mutate((doc) => operation(doc, entry.id), message, 'annotate', { retainScale: true });
      // A reply sent leaves the reply box ready for the next, as for notes and markups.
      const active = document.activeElement;
      if (!destroyed && (active === document.body || properties.root.contains(active)))
        [...properties.root.querySelectorAll('.annotation-props [aria-label]')]
          .find((node) => node.getAttribute('aria-label') === control)
          ?.focus({ preventScroll: true });
    });
    const panel = el(
      'div',
      { class: 'annotation-props', 'data-comment-id': entry.id },
      el(
        'p',
        { class: 'muted annotation-meta' },
        [entry.author, when(entry.modified)].filter(Boolean).join(' · ') || entry.kind,
      ),
      text,
      // A paperclip's file is saved from the paperclip itself, as well as from Attachments.
      entry.fileName &&
        button(
          `Save ${entry.fileName}`,
          'Download',
          safe(async () => {
            const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
            const file = commentFile(doc, pageIndex, entry.id);
            if (!file) throw new Error('This attachment could not be read.');
            download(file.bytes, file.name, 'application/octet-stream');
          }),
          'btn',
        ),
      el(
        'div',
        { class: 'annotation-style' },
        el('label', {}, el('span', {}, 'Color'), color),
        fillable && el('label', {}, el('span', {}, 'Fill'), fill),
        // Said in words: a bare tick beside Fill read as "filled" for a shape with no fill.
        fillable && el('label', { class: 'annotation-check' }, noFill, el('span', {}, 'No fill')),
        // A text box without a frame has no line for a width to change.
        annotationAccepts(entry.subtype, 'width') &&
          (entry.subtype !== 'FreeText' || entry.borderColor) &&
          el('label', {}, el('span', {}, 'Width'), width),
        el('label', {}, el('span', {}, 'Opacity'), opacity),
        fontSize && el('label', {}, el('span', {}, 'Font size'), fontSize),
        ...lineFields,
        ...sizeFields.map((field, axis) =>
          el(
            'label',
            axis ? {} : { class: 'annotation-pair' },
            el('span', {}, axis ? 'H' : 'W'),
            field,
          ),
        ),
      ),
      thread.status,
      thread.replies,
      thread.replyText,
      el(
        'div',
        { class: 'annotation-actions' },
        thread.replyButton,
        button('Delete', 'Trash2', () => afterText(() => removeAnnotation(entry)), 'btn danger', {
          disabled: entry.locked || entry.readOnly || !access().annotate,
        }),
      ),
    );
    // Redrawn after an edit, the panel keeps its place and the keyboard on the same control.
    const previous = properties.root.querySelector(
      `.annotation-props[data-comment-id="${entry.id}"]`,
    );
    const scroller = previous?.parentElement,
      scrollTop = scroller?.scrollTop;
    const active = document.activeElement;
    const held = previous?.contains(active) ? active.getAttribute('aria-label') : null;
    // Words typed and not yet saved or sent stay in their fields, where typing goes on.
    const typed = previous?.drafts?.();
    if (typed?.text != null && !text.readOnly) text.value = typed.text;
    if (typed?.reply) thread.replyText.value = typed.reply;
    panel.drafts = () => {
      const sent = thread.replyText.dataset.sent ?? '';
      const reply = thread.replyText.value;
      return {
        text: text.value === savedText ? null : text.value,
        reply: reply.startsWith(sent) ? reply.slice(sent.length) : reply,
      };
    };
    // A number a field refused (0 for a width, or nothing) went on showing once the field was
    // left, while the comment kept the value it had: left, the field shows that value again.
    panel.addEventListener('focusout', (e) => {
      const field = e.target;
      if (field instanceof HTMLInputElement && field.type === 'number' && !field.checkValidity())
        field.value = field.defaultValue;
    });
    // Escape lets go of the comment from its settings too, as from the comment itself; words
    // typed into its text are kept.
    panel.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape' || e.isComposing || e.defaultPrevented) return;
      e.preventDefault();
      e.stopPropagation();
      safe(async () => {
        await saveText();
        if (destroyed) return;
        annotationLayer.clear();
        overlay.focus({ preventScroll: true });
      })();
    });
    properties.show('annotation', entry.kind, panel);
    if (previous && scroller === panel.parentElement) scroller.scrollTop = scrollTop;
    const control =
      held &&
      [...panel.querySelectorAll('[aria-label]')].find(
        (node) => node.getAttribute('aria-label') === held,
      );
    control?.focus({ preventScroll: true });
    if (control && control.value === active.value && typeof active.selectionStart === 'number')
      control.setSelectionRange(
        active.selectionStart,
        active.selectionEnd,
        active.selectionDirection,
      );
  }
  /** Comments out as XFDF (as other PDF editors exchange them) or a plain text summary. */
  async function exportComments(kind) {
    // As for a download: a note being written and edits still being applied go out too.
    await idle();
    if (destroyed) return;
    await finishDrafts();
    if (destroyed) return;
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    const base = safeName(name).replace(/\.pdf$/i, '');
    // A file with nothing in it would only leave the reader wondering what went wrong.
    if (!doc.getPages().some((page) => listAnnotations(doc, page).length)) {
      toast('This PDF has no comments to export.');
      return;
    }
    if (kind === 'summary') {
      download(
        new Blob([exportCommentSummary(doc)], { type: 'text/plain' }),
        `${base} 批注.txt`,
      );
      return;
    }
    download(
      new Blob([exportXfdf(doc)], { type: 'application/vnd.adobe.xfdf' }),
      `${base} 批注.xfdf`,
    );
  }
  function importComments() {
    requireAccess('annotate');
    const input = el('input', {
      type: 'file',
      accept: '.xfdf,application/vnd.adobe.xfdf,.xml,.fdf,application/vnd.fdf',
    });
    input.onchange = safe(async () => {
      const file = input.files?.[0];
      if (!file) return;
      // Reading a file that cannot be imported anyway would only hold up the tab.
      if (file.size > MAX_XFDF_SIZE) throw new Error('This comments file is too large to import.');
      // As bytes: the file names its own encoding, which may not be UTF-8.
      const xfdf = new Uint8Array(await file.arrayBuffer());
      let result = null;
      await mutate(
        async (doc) => {
          result = await importXfdf(doc, xfdf);
          return result.imported ? undefined : false;
        },
        null,
        'annotate',
      );
      if (!result) return;
      const { imported, skipped } = result;
      // Counted as the Comments panel shows them: replies and review statuses are not comments
      // of their own.
      const count = (n, unit) => (n ? [`${n} 个${unit}`] : []);
      const parts = [
        ...count(result.comments, '批注'),
        ...count(result.replies, '回复'),
        ...count(result.statuses, '审核状态'),
      ];
      if (!parts.length) parts.push(...count(imported, '批注'));
      const added = imported
        ? `已导入 ${parts.join('、')}。`
        : skipped
          ? '未导入任何批注。'
          : '没有新的批注可导入。';
      // Comments left out must not pass by unnoticed: they are missing from the PDF.
      if (skipped) toast(`${added}文件中另有 ${skipped} 条批注无法添加。`, { error: true });
      else toast(added);
    });
    input.click();
  }
  /* ---------- Prepare a form ---------- */
  const FIELD_DEFAULTS = {
    dropdown: { options: ['Option 1', 'Option 2', 'Option 3'] },
    listbox: { options: ['Option 1', 'Option 2', 'Option 3'] },
    button: { label: 'Button' },
    radio: { exportValue: 'Choice 1' },
  };
  async function refreshDesigner() {
    if (!preparing || !pdf || !viewport) return;
    const doc = editDocument || (await loadPdfDocument(session.bytes, { updateMetadata: false }));
    if (!preparing || destroyed) return;
    editDocument = doc;
    const { listFormFields } = await loadForms();
    try {
      formFields = listFormFields(doc);
    } catch {
      formFields = [];
    }
    designer.render(
      formFields.filter((field) => field.page === pageIndex && field.rect),
      viewport,
    );
    designer.setEnabled(true);
  }
  function setPreparing(on) {
    if (viewing()) on = false;
    preparing = on;
    designer.setEnabled(on);
    pageForms.setEnabled(tool === 'select' && !preparing && !viewing());
    if (tool === 'select' && access().owner) hint.textContent = t(forPointer(selectHint()));
    if (on) refreshDesigner().catch(() => {});
  }
  /**
   * An edit of the form's fields. What was typed into a field and not yet applied goes into the
   * PDF first: the redrawn page starts its fields afresh from the PDF.
   */
  async function formDesignEdit(...edit) {
    await finishDrafts();
    return mutate(...edit);
  }
  async function createField(rect, page) {
    let created = null;
    await formDesignEdit(
      async (doc) => {
        created = await (
          await loadForms()
        ).addFormField(doc, page, {
          type: fieldType,
          rect,
          ...(FIELD_DEFAULTS[fieldType] || {}),
        });
      },
      null,
      'edit',
    );
    if (!created || destroyed) return;
    await refreshDesigner();
    const field = formFields.find((entry) => entry.name === created);
    designer.focusField(created);
    if (field) pageDialog(() => fieldPropertiesDialog(field, { created: true }))();
  }
  async function removeFormField(field) {
    await formDesignEdit(
      async (doc) => (await loadForms()).deleteFormField(doc, field.name, field.widgetIndex),
      `已删除${t(fieldTypeLabel(field.type))}“${field.name}”。`,
      'edit',
    );
  }
  /** Visit every page's fields by rows or by columns; an order already in place is no edit. */
  async function orderFieldTabs(order) {
    let changed = null;
    await formDesignEdit(async (doc) => {
      const { setFieldTabOrder } = await loadForms();
      const results = doc.getPageIndices().map((i) => setFieldTabOrder(doc, i, order));
      changed = results.some((result) => result !== false);
      return changed ? undefined : false;
    }, `已将字段的 Tab 访问顺序设为${order === 'row' ? '按行' : '按列'}。`);
    if (changed === false && !destroyed)
      toast(`字段的 Tab 访问顺序已是${order === 'row' ? '按行' : '按列'}。`);
  }
  /** Name, tooltip, flags, and the settings of the field's type. */
  async function fieldPropertiesDialog(field, { created = false } = {}) {
    const { BUTTON_STYLES, cleanFieldName, listFormFields, moveFormWidget, updateFormField } =
      await loadForms();
    const props = field.props || {};
    const checkbox = (id, label, checked) => {
      const box = el('input', { type: 'checkbox', id, checked: !!checked });
      return {
        box,
        row: el('label', { class: 'checkbox-row', for: id }, el('span', {}, label), box),
      };
    };
    const nameInput = el('input', { class: 'input', value: field.name, maxlength: 120 });
    const tooltip = el('input', { class: 'input', value: props.tooltip || '', maxlength: 300 });
    const required = checkbox('field-required', 'Required', props.required);
    const readOnly = checkbox('field-readonly', 'Read only', props.readOnly);
    const border = el('input', { type: 'color', value: props.borderColor || '#000000' });
    const noBorder = checkbox('field-no-border', 'No border', !props.borderColor);
    const fill = el('input', { type: 'color', value: props.backgroundColor || '#ffffff' });
    const noFill = checkbox('field-no-fill', 'No fill', !props.backgroundColor);
    // Choosing a color means having one.
    border.addEventListener('input', () => (noBorder.box.checked = false));
    fill.addEventListener('input', () => (noFill.box.checked = false));
    const fontSize = el('input', {
      class: 'input',
      type: 'number',
      min: 0,
      // As large as a field's text can be set.
      max: 300,
      step: 'any',
      value: props.fontSize ?? 0,
    });
    // The size as the page shows it: the keyboard's way to resize a field.
    const shown = designer.shownSize(field);
    const dimension = (value) =>
      el('input', {
        class: 'input',
        type: 'number',
        min: 4,
        step: 'any',
        value: Math.round(value * 100) / 100,
      });
    const size = shown && { width: dimension(shown.width), height: dimension(shown.height) };
    const sizeOf = () =>
      size && { width: Number(size.width.value), height: Number(size.height.value) };
    const specific = [];
    const read = {};
    if (field.type === 'text' || field.type === 'date') {
      const multiline = checkbox('field-multiline', 'Multi-line', props.multiline);
      const password = checkbox('field-password', 'Password (characters hidden)', props.password);
      const maxLength = el('input', {
        class: 'input',
        type: 'number',
        min: 1,
        step: 1,
        value: props.maxLength ?? '',
        placeholder: 'No limit',
      });
      const alignment = selectInput(
        'field-alignment',
        [
          ['left', 'Left'],
          ['center', 'Center'],
          ['right', 'Right'],
        ],
        props.alignment || 'left',
      );
      const defaultValue = el('input', { class: 'input', value: props.defaultValue || '' });
      specific.push(
        labeled('field-default', 'Default value', defaultValue),
        labeled('field-alignment', 'Alignment', alignment),
        labeled('field-maxlength', 'Character limit', maxLength),
        ...(field.type === 'text' ? [multiline.row, password.row] : []),
      );
      Object.assign(read, {
        defaultValue: () => defaultValue.value,
        alignment: () => alignment.value,
        maxLength: () => (maxLength.value ? Number(maxLength.value) : null),
        ...(field.type === 'text' && {
          multiline: () => multiline.box.checked,
          password: () => password.box.checked,
        }),
      });
    } else if (field.type === 'checkbox' || field.type === 'radio') {
      const exportValue = el('input', { class: 'input', value: props.exportValue || '' });
      const style = selectInput(
        'field-style',
        Object.keys(BUTTON_STYLES).map((key) => [key, key[0].toUpperCase() + key.slice(1)]),
        props.style || 'check',
      );
      const checked = checkbox('field-checked', 'Checked by default', props.checkedByDefault);
      specific.push(
        labeled('field-export', 'Export value', exportValue),
        labeled('field-style', 'Check style', style),
        checked.row,
      );
      Object.assign(read, {
        exportValue: () => exportValue.value,
        style: () => style.value,
        checked: () => checked.box.checked,
        widgetIndex: () => field.widgetIndex,
      });
    } else if (field.type === 'dropdown' || field.type === 'listbox') {
      const options = el('textarea', {
        class: 'input',
        rows: 5,
        'aria-describedby': 'field-options-hint',
      });
      options.value = (props.options || []).map((option) => option.label ?? option).join('\n');
      const editable = checkbox('field-editable', 'Allow typing a custom value', props.editable);
      const multi = checkbox('field-multi', 'Allow choosing several', props.multiSelect);
      specific.push(
        labeled('field-options', 'Options, one per line', options),
        field.type === 'dropdown' ? editable.row : multi.row,
      );
      Object.assign(read, {
        // A listed label keeps its own export value; a new line exports its label.
        options: () =>
          options.value
            .split('\n')
            .map((line) => line.trim())
            .filter(Boolean)
            .map(
              (line) =>
                (props.options || []).find((option) => (option.label ?? option) === line) ?? line,
            ),
        ...(field.type === 'dropdown'
          ? { editable: () => editable.box.checked }
          : { multiSelect: () => multi.box.checked }),
      });
    } else if (field.type === 'button') {
      const label = el('input', { class: 'input', value: props.label || 'Button' });
      specific.push(labeled('field-label', 'Label', label));
      read.label = () => label.value;
    }
    const collect = () => ({
      name: nameInput.value.trim() || field.name,
      tooltip: tooltip.value,
      required: required.box.checked,
      readOnly: readOnly.box.checked,
      borderColor: noBorder.box.checked ? null : border.value,
      backgroundColor: noFill.box.checked ? null : fill.value,
      fontSize: Number(fontSize.value) || 0,
      ...Object.fromEntries(Object.entries(read).map(([key, value]) => [key, value()])),
    });
    // Only what was changed is written: an unchanged default value or "Checked by default"
    // would otherwise reset what was filled in, and a widget is a target, not a change.
    const initial = collect(),
      initialSize = JSON.stringify(sizeOf());
    const save = safe(async () => {
      // Save checks the values as Enter does, with the same messages.
      if (!form.reportValidity()) return;
      const next = Object.fromEntries(
        Object.entries(collect()).filter(
          ([key, value]) =>
            key === 'widgetIndex' || JSON.stringify(value) !== JSON.stringify(initial[key]),
        ),
      );
      const resized = JSON.stringify(sizeOf()) !== initialSize;
      // Nothing changed: no edit to record, and the document stays as it was saved.
      if (!resized && Object.keys(next).every((key) => key === 'widgetIndex')) return d.close();
      const rect = resized ? designer.resizedRect(field, sizeOf()) : null;
      // A name another field has is made unique (Name_2); the field took another name unsaid.
      let otherName = null;
      const saved = await mutateDialog(
        d,
        async (doc) => {
          const renamed = await updateFormField(doc, field.name, next);
          otherName =
            next.name !== undefined && renamed !== cleanFieldName(next.name) ? renamed : null;
          let widgetIndex = field.widgetIndex;
          if (renamed !== field.name) {
            // A radio button named after another group joined it, after that group's buttons.
            const joined =
              field.type === 'radio'
                ? listFormFields(doc).findLast(
                    (entry) =>
                      entry.name === renamed &&
                      entry.page === field.page &&
                      ['x', 'y', 'width', 'height'].every(
                        (key) => entry.rect?.[key] === field.rect?.[key],
                      ),
                  )?.widgetIndex
                : undefined;
            designer.renamed(field.name, renamed, joined);
            widgetIndex = joined ?? widgetIndex;
          }
          if (rect) await moveFormWidget(doc, renamed, widgetIndex, rect);
          return renamed;
        },
        null,
        'edit',
      );
      if (saved && otherName && !destroyed)
        toast(
          `Another field is named “${cleanFieldName(next.name)}”, so this one is named “${otherName}”.`,
        );
    });
    const remove = safe(async () => {
      designer.deleting(field);
      d.close();
      await removeFormField(field);
    });
    const form = el(
      'form',
      { class: 'stack' },
      labeled('field-name', 'Name', nameInput),
      labeled('field-tooltip', 'Tooltip (read to screen reader users)', tooltip),
      el('div', { class: 'field-grid' }, required.row, readOnly.row),
      ...specific,
      el(
        'div',
        { class: 'field-grid' },
        labeled('field-border', 'Border color', border, noBorder.row),
        labeled('field-fill', 'Fill color', fill, noFill.row),
      ),
      labeled('field-size', 'Font size (0 fits the box)', fontSize),
      size &&
        el(
          'div',
          { class: 'field-grid' },
          labeled('field-width', 'Width (pt)', size.width),
          labeled('field-height', 'Height (pt)', size.height),
        ),
    );
    form.onsubmit = (e) => {
      e.preventDefault();
      save();
    };
    // A new field is already on the page: Done keeps it with whatever was set here.
    const d = modal(`${t(fieldTypeLabel(field.type))}属性`, form, [
      button('Delete field', 'Trash2', remove, 'btn danger'),
      ...(created
        ? [button('Done', null, save, 'btn primary')]
        : [button('Cancel', null, () => d.close()), button('Save', null, save, 'btn primary')]),
    ]);
    nameInput.select();
  }
  /** Find fields on a flat form and create the chosen ones, as automatic detection does. */
  async function detectFieldsDialog(version = dialogVersion()) {
    requireAccess('edit');
    const { detectFormFields } = await loadForms();
    // A newer request, another dialog, or an edit meanwhile makes these findings stale.
    const revision = session.revision;
    const current = () => canOpenDialog(version) && session.revision === revision;
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    const found = [];
    for (let page = 0; page < doc.getPageCount(); page++) {
      if (!current()) return;
      const textContent = await (await pdf.getPage(page + 1)).getTextContent();
      for (const candidate of detectFormFields(doc, page, { textContent }))
        found.push({ page, ...candidate });
    }
    if (!current()) return;
    if (!found.length) {
      toast('No new form fields were found. Add fields with the field tools instead.');
      return;
    }
    const list = el(
      'ul',
      { class: 'redact-results', 'aria-label': 'Fields found' },
      ...found.map((field, i) =>
        el(
          'li',
          {},
          el(
            'label',
            { class: 'result-row' },
            el('input', { type: 'checkbox', checked: field.confidence >= 0.5, 'data-index': i }),
            el(
              'span',
              {},
              `第 ${field.page + 1} 页：${t(fieldTypeLabel(field.type))}“${field.name || field.label || '未命名'}”`,
            ),
          ),
        ),
      ),
    );
    const create = safe(async () => {
      const chosen = [...list.querySelectorAll('input:checked')].map(
        (box) => found[Number(box.dataset.index)],
      );
      if (!chosen.length) throw new Error('Choose at least one field to create.');
      await mutateDialog(
        d,
        async (doc) =>
          (await loadForms()).addFormFields(
            doc,
            chosen.map((field) => ({
              page: field.page,
              type: field.type,
              rect: field.rect,
              name: field.name || undefined,
              multiline: field.multiline || undefined,
            })),
          ),
        `${chosen.length} ${chosen.length === 1 ? 'field' : 'fields'} created.`,
        'edit',
      );
    });
    const d = modal(
      'Fields found',
      el(
        'div',
        { class: 'stack' },
        el(
          'p',
          { class: 'muted' },
          `在空白、线条和框中找到 ${found.length} 个可能的表单字段。请选择要创建的项。`,
        ),
        list,
      ),
      [
        button('Cancel', null, () => d.close()),
        button('Create fields', null, create, 'btn primary'),
      ],
    );
  }
  /** Take out headers, footers, page numbers, or watermarks on every page. */
  async function removeMarks(kinds) {
    const { removePageMarks } = await import('./core/page-mark-removal.js');
    let removed = null;
    await mutate((doc) => {
      removed = removePageMarks(doc, doc.getPageIndices(), kinds);
      return removed ? undefined : false;
    }, null);
    // The PDF was not looked at when the edit was declined (a signed PDF asks first).
    if (removed === null || destroyed) return;
    const watermarks = kinds.includes('Watermark');
    toast(
      removed
        ? `已移除 ${removed} 个${watermarks ? '水印' : '页眉或页脚条目'}。`
        : `此 PDF 没有可移除的${watermarks ? '水印' : '页眉或页脚'}。`,
    );
  }
  /* ---------- Accessibility ---------- */
  let accessibilityChecked = false;
  async function runAccessibilityCheck({ open = true } = {}) {
    if (!pdf || destroyed) return;
    const { checkAccessibility } = await import('./core/accessibility.js');
    accessibilityReport.setBusy(true);
    try {
      const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
      if (destroyed) return;
      const report = checkAccessibility(doc, { access: access() });
      // Every fix but changing the protection edits the PDF; a PDF that does not allow
      // editing gets no button that would only end in a refusal (or lose typed alt text).
      if (!access().edit)
        for (const rule of report.categories.flatMap((category) => category.rules))
          if (rule.fix !== 'protection') delete rule.fix;
      accessibilityReport.show(report);
      accessibilityChecked = true;
      sidebarTabs.querySelector('[data-tab="accessibility"]').hidden = false;
      if (open) {
        showSidebarTab('accessibility');
        if (editorRoot.classList.contains('hide-pages')) await toggleSidebar(true);
      }
    } finally {
      accessibilityReport.setBusy(false);
    }
  }
  /** Apply one of the report's fixes, asking for what it needs, then check again. */
  async function fixAccessibility(fix) {
    const a11y = await import('./core/accessibility.js');
    const { autotagDocument, tagAnnotations } = await import('./core/autotag.js');
    // A fix with nothing left to do changes nothing; it says so rather than nothing at all.
    const run = async (operation, message, unchanged) => {
      let result;
      await mutate(async (d) => (result = await operation(d)), message, 'edit');
      if (result === false && unchanged && !destroyed) toast(unchanged);
    };
    switch (fix) {
      case 'title': {
        const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
        // The title readers show, as Document details has it: the XMP one unless Info is newer.
        const { documentDetails } = await import('./core/details.js');
        const title = await promptText('Document title', 'Title', documentDetails(doc).title);
        if (title == null) return;
        await run(
          (d) => a11y.setTitle(d, title),
          'Title set; readers will show it.',
          'The PDF already has this title.',
        );
        break;
      }
      case 'language': {
        // The language the PDF already declares comes first; the device's when it has none.
        const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
        const current = doc.catalog.lookup(PDFName.of('Lang'))?.decodeText?.().trim();
        const lang = await promptText(
          'Document language',
          'Language (for example en-US or fr-CA)',
          current || navigator.language || 'en-US',
        );
        if (lang == null) return;
        await run(
          (d) => a11y.setLanguage(d, lang.trim()),
          'Language set.',
          'The PDF already has this language.',
        );
        break;
      }
      case 'alt-text':
        await altTextDialog();
        break;
      case 'field-descriptions':
        await fieldDescriptionsDialog();
        break;
      case 'protection':
        await securityDialog();
        break;
      case 'tags':
        await run(
          (d) => autotagDocument(d, { lang: navigator.language || undefined }),
          'Tags added. Review the reading order and alternate text.',
          'Autotag found nothing left to tag.',
        );
        break;
      case 'tag-annotations':
        await run(
          (d) => tagAnnotations(d),
          'Annotations tagged.',
          'No annotation is left untagged.',
        );
        break;
      case 'tab-order':
        await run(
          (d) => a11y.setTabOrder(d),
          'Tab order follows the document structure.',
          'The tab order already follows the document structure.',
        );
        break;
      case 'mark-info':
        await run(
          (d) => a11y.setMarked(d),
          'Marked as a tagged PDF.',
          'The PDF is already marked as tagged.',
        );
        break;
      case 'link-descriptions':
        await run(
          (d) => a11y.describeLinks(d),
          'Links described.',
          'No link is missing a description.',
        );
        break;
      case 'bookmarks':
        await run((d) => a11y.addBookmarksFromHeadings(d), 'Bookmarks added from the headings.');
        break;
      default:
        return;
    }
    if (!destroyed && accessibilityChecked) await runAccessibilityCheck();
  }
  /** Resolves once `dialog` has closed and the edit it saved, if any, is in place. */
  const dialogFinished = (dialog, saving) =>
    new Promise((resolve) =>
      dialog.addEventListener('close', () => resolve(saving()?.catch(() => {})), {
        once: true,
      }),
    );
  /** Alternate text for every figure the tags list. */
  async function altTextDialog() {
    const { listFigures, setFigureAltText } = await import('./core/accessibility.js');
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    const figures = listFigures(doc);
    if (!figures.length) {
      toast('The tags list no figures. Autotag the document first if it has none.');
      return;
    }
    const inputs = figures.map((figure, i) => {
      const input = el('textarea', {
        class: 'input',
        rows: 2,
        maxlength: 1000,
        placeholder: 'Describe the picture for someone who cannot see it',
      });
      input.value = figure.alt || '';
      return input;
    });
    const save = safe(async () => {
      const changes = figures
        .map((figure, i) => [figure.ref, inputs[i].value.trim(), figure.alt || ''])
        .filter(([, value, before]) => value !== before);
      if (!changes.length) return d.close();
      saving = mutateDialog(
        d,
        (doc) => changes.forEach(([ref, value]) => setFigureAltText(doc, ref, value)),
        `已为 ${changes.length} 个图形设置替代文本。`,
      );
      await saving;
    });
    let saving = null;
    const d = modal(
      'Alternate text',
      el(
        'div',
        { class: 'stack alt-text-list' },
        ...figures.map((figure, i) =>
          labeled(`alt-${i}`, `第 ${figure.page + 1} 页的图形 ${i + 1}`, inputs[i]),
        ),
      ),
      [button('Cancel', null, () => d.close()), button('Save', null, save, 'btn primary')],
    );
    return dialogFinished(d, () => saving);
  }
  /** Tooltips that name each form field for screen reader users. */
  async function fieldDescriptionsDialog() {
    const { listFormFields } = await loadForms();
    const { setFieldDescriptions } = await import('./core/accessibility.js');
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    const fields = [...new Map(listFormFields(doc).map((field) => [field.name, field])).values()];
    if (!fields.length) return toast('This PDF has no form fields.');
    const inputs = fields.map((field) =>
      el('input', { class: 'input', value: field.props?.tooltip || '', maxlength: 300 }),
    );
    const save = safe(async () => {
      const descriptions = Object.fromEntries(
        fields
          .map((field, i) => [field.name, inputs[i].value.trim(), field.props?.tooltip || ''])
          .filter(([, value, before]) => value !== before)
          .map(([fieldName, value]) => [fieldName, value]),
      );
      if (!Object.keys(descriptions).length) return d.close();
      saving = mutateDialog(
        d,
        (doc) => setFieldDescriptions(doc, descriptions),
        'Fields described.',
      );
      await saving;
    });
    let saving = null;
    const d = modal(
      'Field descriptions',
      el(
        'div',
        { class: 'stack' },
        ...fields.map((field, i) => labeled(`field-tip-${i}`, field.name, inputs[i])),
      ),
      [button('Cancel', null, () => d.close()), button('Save', null, save, 'btn primary')],
    );
    return dialogFinished(d, () => saving);
  }
  /* ---------- PDF standards ---------- */
  function showStandardsBar() {
    standardsBar.hidden = !pdfaClaim;
    if (pdfaClaim)
      standardsText.textContent = t(`This file claims compliance with PDF/A-${pdfaClaim.part}${pdfaClaim.conformance}. Edits keep that claim only if the result still complies.`);
  }
  function substitutionLabel(desc) {
    if (desc.kind === 'bundled') return t(`${desc.name} (built-in)`);
    if (desc.kind === 'generic') return t(`${desc.name} (system fallback)`);
    return desc.name;
  }
  function renderMissingFontsNotice() {
    const shown = missingFonts.slice(0, 6);
    const more = missingFonts.length - shown.length;
    const names =
      shown
        .map((name) => {
          const substitute = missingFontSubstitutions.get(name);
          return substitute ? `${name} → ${substitute}` : name;
        })
        .join(', ') + (more > 0 ? ` (+${more})` : '');
    missingFontsText.textContent = t(
      `This PDF uses fonts that are not embedded; they are shown with substitute fonts: ${names}. The appearance may differ.`,
    );
  }
  async function refreshMissingFontSubstitutions() {
    if (destroyed || !pdf || !missingFonts.length) return;
    const token = ++missingFontLookup;
    let infos = new Map();
    try {
      const page = await pdf.getPage(pageIndex + 1);
      infos = fontInfoByKey(page.commonObjs);
    } catch {
      infos = new Map();
    }
    if (destroyed || token !== missingFontLookup) return;
    const pending = missingFonts
      .filter((name) => !missingFontSubstitutions.has(name))
      .map(async (name) => {
        const info = findFontInfo(infos, missingFontKeys.get(name) || [name]);
        if (!info) return;
        const desc = await resolveFontSubstitution(info).catch(() => null);
        if (!desc || destroyed || token !== missingFontLookup) return;
        missingFontSubstitutions.set(name, substitutionLabel(desc));
      });
    await Promise.all(pending);
    if (destroyed || token !== missingFontLookup) return;
    renderMissingFontsNotice();
  }
  async function showMissingFontsNotice(doc) {
    let fonts = [];
    try {
      fonts = listFonts(doc).filter((font) => !font.embedded && !isStandardFont(font.name));
    } catch {
      fonts = [];
    }
    const missing = [...new Set(fonts.map((font) => font.name))];
    missingFonts = missing;
    missingFontKeys.clear();
    for (const name of missing) {
      const keys = new Set([name]);
      for (const font of fonts) {
        if (font.name !== name) continue;
        if (font.descriptorName) keys.add(font.descriptorName);
      }
      missingFontKeys.set(name, [...keys]);
    }
    missingFontSubstitutions.clear();
    missingFontLookup++;
    missingFontsBar.hidden = missing.length === 0;
    if (!missing.length) {
      missingFontsText.textContent = '';
      return;
    }
    renderMissingFontsNotice();
    await refreshMissingFontSubstitutions();
  }
  /** Check against a PDF/A level, or convert to it, and show what is left to fix. */
  async function pdfaDialog(mode = 'check') {
    const { PDFA_LEVELS } = await import('./core/pdfa.js');
    const levelSelect = selectInput(
      'pdfa-level',
      PDFA_LEVELS.map((entry) => [`${entry.part}${entry.conformance}`, entry.label]),
      pdfaClaim ? `${pdfaClaim.part}${pdfaClaim.conformance}` : '2b',
    );
    const run = safe(async () => {
      const [part, conformance] = [Number(levelSelect.value[0]), levelSelect.value[1]];
      d.close();
      if (mode === 'check') await preflight(part, conformance);
      else await convertPdfA(part, conformance);
    });
    const d = modal(
      mode === 'check' ? 'Check PDF/A compliance' : 'Save as PDF/A',
      el(
        'div',
        { class: 'stack' },
        el(
          'p',
          { class: 'muted' },
          mode === 'check'
            ? 'Preflight the PDF against a PDF/A level and list what does not comply.'
            : 'Fix what can be fixed automatically (color profile, metadata, fonts of the standard 14, scripts, annotation appearances) and report what remains. Password protection is not allowed in PDF/A.',
        ),
        labeled('pdfa-level', 'Level', levelSelect),
      ),
      [
        button('Cancel', null, () => d.close()),
        button(mode === 'check' ? 'Check' : 'Convert', null, run, 'btn primary'),
      ],
    );
  }
  function showPdfaReport(title, report, fixed = []) {
    const issues = report.issues || report.remaining || [];
    const list = el(
      'ul',
      { class: 'pdfa-issues' },
      ...issues.map((issue) =>
        el(
          'li',
          { class: `pdfa-${issue.severity}` },
          el('span', { class: 'pdfa-rule muted' }, issue.rule || ''),
          el(
            'span',
            {},
            `${t(issue.message)}${issue.count > 1 ? `（${issue.count}）` : ''}${Number.isInteger(issue.page) ? ` — 第 ${issue.page} 页` : ''}`,
          ),
        ),
      ),
    );
    const d = modal(
      title,
      el(
        'div',
        { class: 'stack' },
        el(
          'p',
          {},
          report.compliant
            ? '此级别未发现问题。'
            : `仍有 ${issues.length} 个问题。`,
        ),
        fixed.length > 0 &&
          el(
            'details',
            { open: true },
            el('summary', {}, `已修复（${fixed.length}）`),
            el(
              'ul',
              {},
              ...fixed.map((item) =>
                el('li', {}, `${t(item.message)}${item.count > 1 ? `（${item.count}）` : ''}`),
              ),
            ),
          ),
        issues.length ? list : null,
        el(
          'p',
          { class: 'muted' },
          'This check covers the PDF/A rules that matter most in practice; a dedicated validator checks every clause.',
        ),
      ),
      [button('Close', null, () => d.close(), 'btn primary')],
    );
  }
  async function preflight(part, conformance) {
    const { preflightPdfA } = await import('./core/pdfa.js');
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    const report = preflightPdfA(doc, { part, conformance, bytes: session.bytes });
    showPdfaReport(`PDF/A-${part}${conformance} check`, report);
  }
  async function convertPdfA(part, conformance) {
    requireAccess('edit');
    if (protection) throw new Error('Remove the password first: PDF/A files cannot be encrypted.');
    const { convertToPdfA, pdfaIdentification } = await import('./core/pdfa.js');
    let result = null;
    const previous = pdfaClaim;
    pdfaClaim = { part, conformance };
    try {
      await mutate(async (doc) => {
        result = await convertToPdfA(doc, { part, conformance });
      }, null);
    } catch (error) {
      pdfaClaim = previous;
      throw error;
    }
    // Declined (a signed PDF asks first) or not run: the file claims what it did before.
    if (!result) pdfaClaim = previous;
    if (!result || destroyed) return;
    const doc = await PDFDocument.load(session.bytes, { updateMetadata: false });
    pdfaClaim = pdfaIdentification(doc);
    showStandardsBar();
    showPdfaReport(`Saved as PDF/A-${part}${conformance}`, result, result.fixed);
  }
  /* ---------- Compare files ---------- */
  let comparison = null; // { view, tasks }
  /** Compare this PDF with another version, side by side with every change listed. */
  function compareDialog() {
    if (!pdf) return;
    let chosen = null;
    const fileName = el('span', { class: 'muted' }, 'No file chosen');
    const newer = el('input', { type: 'checkbox', id: 'compare-newer' });
    const choose = () => {
      const input = el('input', { type: 'file', accept: '.pdf,application/pdf' });
      input.onchange = safe(async () => {
        const file = input.files?.[0];
        if (!file) return;
        if (file.size > MAX_FILE_SIZE) throw new Error('Choose a PDF smaller than 100 MB.');
        let bytes = new Uint8Array(await file.arrayBuffer());
        const source = await validatePdf(bytes).catch((error) => {
          if (error.code !== 'encrypted') throw error;
          return null;
        });
        if (!source) {
          const unlocked = await promptUnlock(bytes, file.name, dialogOptions);
          if (!unlocked) return;
          bytes = unlocked.bytes;
        }
        chosen = { name: file.name, bytes };
        fileName.textContent = file.name;
        compareButton.disabled = false;
      });
      input.click();
    };
    const run = safe(async () => {
      if (!chosen) throw new Error('Choose the other version of the PDF.');
      d.close();
      await runCompare(chosen, { currentIsNew: newer.checked });
    });
    const compareButton = button('Compare', null, run, 'btn primary', { disabled: true });
    const d = modal(
      'Compare files',
      el(
        'div',
        { class: 'stack' },
        el(
          'p',
          { class: 'muted' },
          `Compare ${name} with another version. Text that was inserted, deleted, or replaced, formatting changes, pictures, and added, removed, or moved pages are shown side by side.`,
        ),
        el(
          'div',
          { class: 'field-inline' },
          button('Choose file…', 'FolderOpen', choose, 'btn'),
          fileName,
        ),
        el(
          'label',
          { class: 'checkbox-row', for: 'compare-newer' },
          el('span', {}, `${name} is the newer version`),
          newer,
        ),
      ),
      [button('Cancel', null, () => d.close()), compareButton],
    );
  }
  async function runCompare(other, { currentIsNew = false } = {}) {
    if (busy || destroyed || !pdf) return;
    const { compareDocuments } = await import('./core/compare.js');
    const { createCompareView, pageFingerprint } = await import('./compare-view.js');
    closeComparison();
    // Comparing only reads this PDF, as printing does: no unsaved change while it runs.
    busy = readingOnly = true;
    updateStatus();
    const controller = new AbortController();
    const bar = el('progress', { max: 1, value: 0, 'aria-label': 'Comparison progress' });
    const progress = el('p', { class: 'muted', role: 'status' }, 'Reading both versions…');
    const d = modal('Comparing', el('div', { class: 'stack' }, progress, bar), [
      button('Cancel', null, () => controller.abort()),
    ]);
    let done = false;
    d.addEventListener('close', () => {
      if (!done) controller.abort();
    });
    const task = loadPdf(other.bytes.slice());
    // The view keeps its own copy of this PDF: an edit made while it is open replaces the
    // editor's document, and the pages compared must still draw.
    const ownTask = loadPdf(session.bytes.slice());
    const tasks = [task, ownTask];
    try {
      const [otherPdf, ownPdf] = await Promise.all(tasks.map((t) => t.promise));
      const [oldPdf, newPdf] = currentIsNew ? [otherPdf, ownPdf] : [ownPdf, otherPdf];
      const [oldName, newName] = currentIsNew ? [other.name, name] : [name, other.name];
      const result = await compareDocuments(oldPdf, newPdf, {
        signal: controller.signal,
        renderPage: pageFingerprint,
        onProgress: ({ phase, done: finished, total }) => {
          // Reading both files is the first nine tenths; comparing them, the last tenth.
          if (total)
            bar.value =
              phase === 'read' ? 0.9 * (finished / total) : 0.9 + 0.1 * (finished / total);
          progress.textContent =
            phase === 'read' ? t(`Reading pages (${finished} of ${total})…`) : t('Comparing…');
        },
      });
      done = true;
      if (d.open) d.close();
      if (destroyed) {
        for (const t of tasks) t.destroy().catch(() => {});
        return;
      }
      const view = createCompareView({
        oldPdf,
        newPdf,
        oldName,
        newName,
        result,
        onClose: () => closeComparison(),
      });
      comparison = { view, tasks };
      editorRoot.querySelector('.document-view').append(view.root);
      editorRoot.classList.add('comparing');
      view.focus();
    } catch (error) {
      for (const t of tasks) t.destroy().catch(() => {});
      if (!['AbortError', 'RenderingCancelledException'].includes(error?.name)) throw error;
    } finally {
      done = true;
      if (d.open) d.close();
      busy = readingOnly = false;
      updateStatus();
    }
  }
  function closeComparison() {
    if (!comparison) return;
    const { view, tasks } = comparison;
    comparison = null;
    view.destroy();
    view.root.remove();
    for (const task of tasks) task.destroy().catch(() => {});
    editorRoot.classList.remove('comparing');
    workspace.focus({ preventScroll: true });
  }
  /** The empty PDF the app opened with, still empty: not a file to combine or process. */
  const untouchedBlank = () => blank && session.revision === 0 && !protection;
  /* ---------- Batch processing ---------- */
  /**
   * Apply one list of steps to several PDFs, as an action wizard does, and download the
   * results together in a ZIP. This PDF can be one of them, as it is now.
   */
  async function batchDialog() {
    const { BATCH_STEPS: BATCH_STEP_LABELS } = await import('./core/batch.js');
    const files = [];
    const includeCurrent = el('input', {
      type: 'checkbox',
      id: 'batch-current',
      checked: !untouchedBlank(),
    });
    const list = el('ul', { class: 'combine-list', 'aria-label': 'Files to process' });
    const renderFiles = () =>
      list.replaceChildren(
        ...files.map((file, i) =>
          el(
            'li',
            { class: 'combine-row' },
            el('span', { class: 'combine-name', title: file.name }, file.name),
            iconButton(`Remove ${file.name}`, 'Trash2', () => {
              files.splice(i, 1);
              renderFiles();
              // The pressed button is gone; the file that takes its place, the one before it,
              // or Add PDFs keeps the keyboard focus in the dialog.
              const buttons = list.querySelectorAll('button');
              (buttons[Math.min(i, buttons.length - 1)] || addButton).focus();
            }),
          ),
        ),
      );
    const addFiles = () => {
      const input = el('input', { type: 'file', multiple: true, accept: '.pdf,application/pdf' });
      input.onchange = safe(async () => {
        // A file that cannot be added stops the rest, but those already added are listed.
        try {
          for (const file of input.files) {
            if (file.size > MAX_FILE_SIZE) throw new Error(`${file.name} is larger than 100 MB.`);
            files.push({ name: file.name, bytes: new Uint8Array(await file.arrayBuffer()) });
          }
        } finally {
          renderFiles();
        }
      });
      input.click();
    };
    // Each step's setting, labelled by the step's own row.
    const controls = {
      rotate: selectInput(
        'batch-rotate-degrees',
        [
          ['90', 'Clockwise'],
          ['270', 'Counterclockwise'],
          ['180', 'Upside down'],
        ],
        '90',
      ),
      watermark: el('input', {
        id: 'batch-watermark-text',
        class: 'input',
        value: 'CONFIDENTIAL',
        maxlength: 200,
        'aria-label': 'Watermark text',
      }),
      pageNumbers: selectInput(
        'batch-numbers-format',
        Object.entries(NUMBER_FORMATS).map(([key, value]) => [
          key,
          value.replace('{n}', '1').replace('{N}', '9'),
        ]),
        'of',
      ),
      bates: el('input', {
        id: 'batch-bates-prefix',
        class: 'input',
        placeholder: 'Prefix, e.g. ABC',
        maxlength: 40,
        'aria-label': 'Bates prefix',
      }),
      compress: selectInput(
        'batch-compress-level',
        Object.entries(COMPRESSION_LEVELS).map(([key, level]) => [key, level.label]),
        'balanced',
      ),
      protect: el('input', {
        id: 'batch-protect-password',
        class: 'input',
        type: 'password',
        autocomplete: 'new-password',
        placeholder: 'Password to open',
        'aria-label': 'Password for the processed files',
      }),
    };
    controls.rotate.setAttribute('aria-label', '旋转角度');
    controls.pageNumbers.setAttribute('aria-label', '页码格式');
    controls.compress.setAttribute('aria-label', '文件大小级别');
    const steps = Object.entries(BATCH_STEP_LABELS).map(([type, label]) => ({
      type,
      box: el('input', { type: 'checkbox', id: `batch-step-${type}` }),
      label,
    }));
    // Setting a step's option means the step is wanted, as typing a split point chooses that
    // way of splitting; otherwise a changed option was left out of the run without a word.
    for (const step of steps)
      for (const event of ['input', 'change'])
        controls[step.type]?.addEventListener(event, () => (step.box.checked = true));
    const stepRows = steps.map((step) =>
      el(
        'div',
        { class: 'batch-step' },
        el(
          'label',
          { class: 'checkbox-row', for: step.box.id },
          el('span', {}, step.label),
          step.box,
        ),
        controls[step.type] && el('div', { class: 'batch-option' }, controls[step.type]),
      ),
    );
    const run = safe(async () => {
      const chosen = steps
        .filter((step) => step.box.checked)
        .map((step) => {
          const value = controls[step.type]?.value;
          switch (step.type) {
            case 'rotate':
              return { type: 'rotate', degrees: Number(value) };
            case 'watermark':
              // Said here, while the dialog is open, rather than once per file afterwards.
              if (!value.trim()) throw new Error('Enter the watermark text.');
              return { type: 'watermark', text: value };
            case 'pageNumbers':
              return { type: 'pageNumbers', format: value, position: 'bottom-center' };
            case 'bates':
              return {
                type: 'bates',
                prefix: value,
                start: 1,
                digits: 6,
                position: 'bottom-right',
              };
            case 'compress':
              return { type: 'compress', level: value };
            case 'protect':
              if (!value) throw new Error('Enter the password for the protected files.');
              return { type: 'protect', open: value };
            default:
              return { type: step.type };
          }
        });
      const inputs = [
        ...(includeCurrent.checked ? [{ name, bytes: session.bytes.slice(), protection }] : []),
        ...files,
      ];
      // Checked while the dialog is open, so the files and steps chosen are still there.
      if (!inputs.length) throw new Error('Add at least one PDF.');
      if (!chosen.length) throw new Error('Choose at least one step.');
      if (includeCurrent.checked) requireAccess('copy');
      d.close();
      await runBatchSteps(inputs, chosen);
    });
    const addButton = button('Add PDFs…', 'Plus', addFiles, 'btn');
    const d = modal(
      'Batch process',
      el(
        'div',
        { class: 'stack batch-dialog' },
        el(
          'p',
          { class: 'muted' },
          'Apply the same steps to several PDFs. The results are saved together.',
        ),
        el(
          'label',
          { class: 'checkbox-row', for: 'batch-current' },
          el('span', {}, `Include ${name}`),
          includeCurrent,
        ),
        addButton,
        list,
        el('h3', { class: 'batch-heading' }, 'Steps, in this order'),
        ...stepRows,
      ),
      [button('Cancel', null, () => d.close()), button('Run', null, run, 'btn primary')],
    );
  }
  async function runBatchSteps(inputs, steps) {
    if (busy || destroyed) return;
    const { runBatch } = await import('./core/batch.js');
    // The files are processed into downloads; this PDF is only read, as printing reads it.
    busy = readingOnly = true;
    updateStatus();
    const controller = new AbortController();
    const progress = el('p', { class: 'muted', role: 'status' }, 'Starting…');
    const bar = el('progress', { max: inputs.length, value: 0, 'aria-label': 'Batch progress' });
    const d = modal('Processing files', el('div', { class: 'stack' }, progress, bar), [
      button('Cancel', null, () => controller.abort()),
    ]);
    let done = false;
    d.addEventListener('close', () => {
      if (!done) controller.abort();
    });
    try {
      const results = await runBatch(inputs, steps, {
        signal: controller.signal,
        codec: createImageCodec(loadPdf),
        onProgress: ({ file, step, index, files }) => {
          bar.value = index;
          progress.textContent = `${file}（${index + 1}/${files}）：${t(step)}…`;
        },
      });
      // The open PDF is worked on without its password. Its copy is locked again as every other
      // export of it is, unless the batch gives the results a password of its own.
      if (!steps.some((step) => step.type === 'protect'))
        for (const [i, result] of results.entries()) {
          if (!result.bytes || !inputs[i].protection) continue;
          try {
            result.bytes = await exportBytes(result.bytes, inputs[i].protection);
          } catch (error) {
            results[i] = { name: result.name, error: error.message };
          }
        }
      done = true;
      if (d.open) d.close();
      if (destroyed) return;
      const good = results.filter((result) => result.bytes);
      const failed = results.filter((result) => result.error);
      if (good.length) {
        const used = new Set();
        const parts = good.map((result) => {
          let fileName = `${safeName(result.name).replace(/\.pdf$/i, '')} 已处理.pdf`;
          for (let n = 2; used.has(fileName); n++)
            fileName = fileName.replace(/(（\d+）)?\.pdf$/, `（${n}）.pdf`);
          used.add(fileName);
          return { name: fileName, bytes: result.bytes };
        });
        if (parts.length === 1) download(parts[0].bytes, parts[0].name);
        else download(new Blob(zipParts(parts), { type: 'application/zip' }), '已处理 PDF.zip');
      }
      const summary = failed.length
        ? `${good.length} 个已处理；${failed.length} 个无法处理：${failed.map((f) => `${f.name}（${t(f.error)}）`).join('；')}`
        : `已处理 ${good.length} 个文件。`;
      const warnings = good.flatMap((result) =>
        (result.warnings || []).map((warning) => `${result.name}：${t(warning)}`),
      );
      if (!warnings.length) {
        toast(summary, { error: failed.length > 0 && !good.length });
        return;
      }
      // Content a step could not read was left in the file; that must not pass by in a brief
      // message, as Remove hidden information on one PDF says too.
      const notice = modal(
        'Check the processed PDFs',
        el(
          'div',
          { class: 'stack' },
          el('p', {}, summary),
          el('p', {}, 'Not everything went as usual. Check these before you share the files:'),
          el('ul', {}, ...warnings.map((warning) => el('li', {}, warning))),
        ),
        [button('OK', null, () => notice.close(), 'btn primary')],
      );
    } catch (error) {
      if (!['AbortError', 'RenderingCancelledException'].includes(error?.name)) throw error;
    } finally {
      done = true;
      if (d.open) d.close();
      busy = readingOnly = false;
      updateStatus();
    }
  }
  /* ---------- Read out loud ---------- */
  // The browser's own speech voices read the page text, page after page when asked.
  let reading = null; // { generation, toEnd }
  const canSpeak = () => !!globalThis.speechSynthesis && access().accessibility;
  const editingPage = () =>
    !!(
      textEdit ||
      textPointer ||
      noteEdit ||
      gesture ||
      cropDraft ||
      pageImages.active ||
      pageImages.dirty ||
      pageForms.draft.dirty
    );
  async function pageWords(index) {
    const page = await pdf.getPage(index + 1);
    return pageSpeechText((await page.getTextContent()).items);
  }
  async function readAloud(toEnd = false) {
    if (!canSpeak()) throw new Error('Reading aloud is not available here.');
    stopReading();
    const generation = Symbol('reading');
    reading = { generation, toEnd };
    // The voice follows the language the PDF says it is written in, not the app's own; an
    // English voice reading French words mispronounces nearly all of them.
    let lang = document.documentElement.lang || 'en';
    try {
      const { info } = await pdf.getMetadata();
      lang = Intl.getCanonicalLocales(info.Language.trim())[0] || lang;
    } catch {
      // No language, or a malformed one: the app's own language reads it.
    }
    if (reading?.generation !== generation || destroyed) return;
    let spoken = false;
    for (let index = pageIndex; index < pageCount; index++) {
      const text = await pageWords(index);
      if (reading?.generation !== generation || destroyed) return;
      // The page follows the voice, except while something on it is being edited: turning
      // the page would save and close the words being typed as they are heard.
      if (index !== pageIndex && !editingPage()) await navigate(index);
      for (const chunk of speechChunks(text, { lang })) {
        if (reading?.generation !== generation || destroyed) return;
        spoken = true;
        const utterance = new SpeechSynthesisUtterance(chunk);
        utterance.lang = lang;
        await new Promise((resolve) => {
          utterance.onend = utterance.onerror = resolve;
          speechSynthesis.speak(utterance);
        });
      }
      if (!toEnd || reading?.generation !== generation) break;
    }
    if (reading?.generation !== generation) return;
    reading = null;
    // Scanned pages are pictures of text; there is nothing to read.
    if (!spoken)
      toast(t(toEnd ? 'The pages from here to the end have no text to read.' : 'This page has no text to read.'));
  }
  function stopReading() {
    reading = null;
    // Chrome stays paused through cancel(), and would never speak the next reading; resuming
    // first, while the paused words are still queued, lets cancel() end them.
    if (globalThis.speechSynthesis?.paused) speechSynthesis.resume();
    globalThis.speechSynthesis?.cancel();
  }
  function readingItems() {
    const speaking = !!reading;
    return [
      {
        label: 'Read this page',
        icon: 'BookOpen',
        disabled: !pdf || !canSpeak(),
        onSelect: safe(() => readAloud(false)),
      },
      {
        label: 'Read to end of document',
        disabled: !pdf || !canSpeak(),
        onSelect: safe(() => readAloud(true)),
      },
      {
        label: globalThis.speechSynthesis?.paused ? 'Resume' : 'Pause',
        disabled: !speaking,
        onSelect: () =>
          speechSynthesis.paused ? speechSynthesis.resume() : speechSynthesis.pause(),
      },
      { label: 'Stop', disabled: !speaking, onSelect: () => stopReading() },
    ];
  }
  /** Export to an Office or text format: choose the pages (and slide pictures for PPTX). */
  function officeExportDialog(format) {
    requireAccess('copy');
    if (!pdf) return;
    const labels = {
      docx: 'Microsoft Word document',
      xlsx: 'Spreadsheet',
      pptx: 'Presentation',
      txt: 'Plain text',
      html: 'Web page',
      rtf: 'Rich text',
    };
    const choices = pageChoices('office-pages', pdf.numPages, { all: true });
    const backgrounds = el('input', { type: 'checkbox', id: 'office-backgrounds' });
    const singleSheet = el('input', { type: 'checkbox', id: 'office-single-sheet' });
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        {
          docx: 'Text becomes editable paragraphs, headings, lists, and tables, with the pictures in place.',
          xlsx: 'Tables and aligned text become worksheet cells, one sheet per page; numbers, money, and dates stay numbers.',
          pptx: 'Each page becomes a slide with its text in editable boxes and its pictures in place.',
          txt: 'The text of each page in reading order.',
          html: 'Headings, paragraphs, lists, tables, and pictures as a web page.',
          rtf: 'Formatted text that most word processors open.',
        }[format],
      ),
      format === 'pptx' &&
        el(
          'label',
          { class: 'checkbox-row', for: 'office-backgrounds' },
          el('span', {}, 'Put a picture of each page behind its slide (keeps drawings and charts)'),
          backgrounds,
        ),
      format === 'xlsx' &&
        el(
          'label',
          { class: 'checkbox-row', for: 'office-single-sheet' },
          el('span', {}, 'Put every page on one worksheet'),
          singleSheet,
        ),
      el('p', { class: 'muted' }, 'Pages'),
      choices.list,
    );
    const apply = safe(async () => {
      const pages = [...new Set(choices.indices())].sort((a, b) => a - b);
      d.close();
      await runOfficeExport(format, pages, {
        slideBackgrounds: backgrounds.checked,
        singleSheet: singleSheet.checked,
        label: labels[format],
      });
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal(`Export to ${labels[format]}`, form, [
      button('Cancel', null, () => d.close()),
      button('Export', 'Download', apply, 'btn primary'),
    ]);
  }
  async function runOfficeExport(format, pages, { slideBackgrounds, singleSheet, label }) {
    requireAccess('copy');
    if (busy || destroyed || !pdf) return;
    busy = readingOnly = true;
    updateStatus();
    const controller = new AbortController();
    const bar = el('progress', { max: 1, value: 0, 'aria-label': 'Export progress' });
    const progress = el('p', { class: 'muted', role: 'status' }, 'Reading the pages…');
    const d = modal(
      `Exporting to ${label}`,
      el('div', { class: 'stack' }, progress, bar),
      [button('Cancel', null, () => controller.abort())],
      dialogOptions,
    );
    let done = false;
    d.addEventListener('close', () => {
      if (!done) controller.abort();
    });
    const thisPdf = pdf;
    // Slide backgrounds are drawn without the text the slides show as text boxes, from one
    // text-free copy of the pages made when the first one is needed.
    let textFree = null,
      textFreeTask = null;
    const textFreePdf = (source) =>
      (textFree ??= (async () => {
        try {
          const { textFreePages } = await import('./core/slide-backgrounds.js');
          const bytes = await textFreePages(source, pages, { signal: controller.signal });
          textFreeTask = loadPdf(bytes);
          const doc = await textFreeTask.promise;
          const layers = doc.getOptionalContentConfig({ intent: 'display' }).then((config) => {
            for (const [id, visible] of layerChoices)
              if (config.getGroup(id)) config.setVisibility(id, visible);
            return config;
          });
          return { doc, layers };
        } catch (error) {
          // Without the copy, the pages are drawn as they are, text and all.
          if (controller.signal.aborted) throw error;
          return null;
        }
      })());
    try {
      const { exportDocument } = await import('./core/export-office.js');
      const { documentDetails } = await import('./core/details.js');
      const source = await PDFDocument.load(session.bytes, { updateMetadata: false });
      const details = documentDetails(source, session.bytes);
      const result = await exportDocument(thisPdf, session.bytes, format, {
        // Layers turned off in the Layers panel are left out, as they are on screen.
        layers: documentLayers || undefined,
        pages,
        signal: controller.signal,
        slideBackgrounds,
        singleSheet,
        title: details.title || name.replace(/\.pdf$/i, ''),
        author: details.author || '',
        onProgress: (finished, total) => {
          bar.value = total ? finished / total : 0;
          // The steps are the pages, then any slide pictures, then writing the file.
          const count = pages.length;
          progress.textContent =
            finished < count
              ? t(`Page ${finished + 1} of ${count}…`)
              : finished < total - 1
                ? t(`Drawing slide ${finished - count + 1} of ${count}…`)
                : t('Writing the file…');
        },
        renderPage: async (index, scale = 2, { text = true, areas, rotation } = {}) => {
          const free = text ? null : await textFreePdf(source);
          const picture = await pageImage(free?.doc || thisPdf, index, {
            areas,
            rotation,
            dpi: 72 * scale,
            type: 'image/png',
            signal: controller.signal,
            layers: free ? free.layers : documentLayers || undefined,
          });
          const bytes = async (blob) => blob && new Uint8Array(await blob.arrayBuffer());
          return areas ? Promise.all(picture.map(bytes)) : bytes(picture);
        },
      });
      controller.signal.throwIfAborted();
      if (destroyed) return;
      done = true;
      const base = safeName(name).replace(/\.pdf$/i, '');
      download(
        result.blob || new Blob([result.bytes], { type: result.mime }),
        `${base}.${result.extension}`,
        result.mime,
      );
      toast(`Exported to ${label}.`);
    } catch (error) {
      if (!['AbortError', 'RenderingCancelledException'].includes(error?.name)) throw error;
    } finally {
      done = true;
      textFreeTask?.destroy().catch(() => {});
      if (d.open) d.close();
      busy = readingOnly = false;
      updateStatus();
    }
  }
  /** Download the PDF as several files in one ZIP. */
  function splitDialog() {
    requireAccess('copy');
    if (!pdf) return;
    // The tools pane offers Split whatever the length; the menus disable it instead.
    if (pdf.numPages < 2)
      throw new Error('This PDF has only one page, so there is nothing to split.');
    const count = pdf.numPages;
    const every = el('input', {
      type: 'number',
      class: 'input count-input',
      min: 1,
      max: count - 1,
      step: 1,
      value: Math.max(Math.min(count - 1, 2), Math.ceil(count / MAX_SPLIT_FILES)),
      'aria-label': 'Pages per part',
      inputmode: 'numeric',
    });
    const points = el('input', {
      type: 'text',
      class: 'input',
      placeholder: 'e.g. 3, 7',
      'aria-label': 'Pages where new parts begin',
      // No number pad: a phone's has no "-" or "," for ranges and lists.
      autocomplete: 'off',
    });
    const choice = (value, label, checked, control) =>
      el(
        'div',
        { class: control ? 'choice-with-input' : undefined },
        el(
          'label',
          { class: 'choice-row' },
          el('input', { type: 'radio', name: 'split-mode', value, checked }),
          el('span', {}, label),
        ),
        control,
      );
    const list = el(
      'div',
      { class: 'choice-list', role: 'radiogroup', 'aria-label': 'How to split' },
      choice('each', `Each page as its own PDF (${count} files)`, count <= MAX_SPLIT_FILES),
      // "Every 2 pages": the number alone did not say what it counts.
      choice('every', 'Every', count > MAX_SPLIT_FILES, [
        every,
        el('span', { 'aria-hidden': 'true' }, 'pages'),
      ]),
      choice('at', 'New part before pages', false, points),
    );
    for (const [input, value] of [
      [every, 'every'],
      [points, 'at'],
    ])
      input.addEventListener('input', () => {
        list.querySelector(`input[value="${value}"]`).checked = true;
        preview();
      });
    list.addEventListener('change', preview);
    const summary = el('p', { class: 'muted', role: 'status' });
    const plan = () => {
      const mode = list.querySelector('input:checked')?.value || 'each';
      const ranges = splitRanges(count, {
        mode,
        every: Number(every.value),
        at: mode === 'at' ? parseSplitPoints(points.value, count) : [],
      });
      if (ranges.length > MAX_SPLIT_FILES)
        throw new Error(
          `Split into at most ${MAX_SPLIT_FILES} files. Choose more pages per part or fewer split points.`,
        );
      return ranges;
    };
    function preview() {
      try {
        const ranges = plan();
        summary.textContent = t(`${ranges.length} PDFs, downloaded together as a ZIP.`);
        downloadButton.disabled = false;
      } catch (error) {
        summary.textContent = t(error.message);
        downloadButton.disabled = true;
      }
    }
    const form = el(
      'form',
      { class: 'stack', novalidate: true },
      el(
        'p',
        { class: 'muted' },
        'The parts are saved on this device in one ZIP file. Form fields in them become fixed page content.',
      ),
      list,
      summary,
    );
    const apply = safe(async () => {
      const ranges = plan();
      const base = name.replace(/\.pdf$/i, '');
      d.close();
      activity = 'Splitting…';
      updateStatus();
      try {
        requireAccess('copy');
        // The source bytes and protection belong to one export, even if the open document
        // changes while its parts are being copied or encrypted.
        const savedProtection = protection;
        const { signal } = dialogController;
        const files = await splitPdf(session.bytes.slice(), ranges, base, { signal });
        for (const file of files) {
          signal.throwIfAborted();
          file.bytes = await exportBytes(file.bytes, savedProtection);
        }
        signal.throwIfAborted();
        download(new Blob(zipParts(files), { type: 'application/zip' }), `${base} 拆分.zip`);
      } finally {
        activity = null;
        updateStatus();
      }
      toast(`${ranges.length} PDFs downloaded as a ZIP.`);
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const downloadButton = button('Download ZIP', 'Download', apply, 'btn primary');
    preview();
    const d = modal('Split PDF', form, [button('Cancel', null, () => d.close()), downloadButton]);
  }
  /** Turn form fields and comments into fixed page content. */
  async function flattenDialog(version = beginDialogRequest()) {
    requireAccess('edit', 'annotate');
    if (!pdf) return;
    const doc = await workingDocument(version);
    if (!doc) return;
    const counts = flattenCounts(doc);
    if (!counts.fields && !counts.annotations) {
      toast('This PDF has no form fields or comments to flatten.');
      return;
    }
    const option = (id, label, count) => {
      const box = el('input', { type: 'checkbox', id, checked: count > 0, disabled: !count });
      return {
        box,
        row: el(
          'label',
          { class: 'checkbox-row', for: id },
          el('span', {}, `${label} (${count})`),
          box,
        ),
      };
    };
    const fields = option('flatten-fields', 'Form fields', counts.fields);
    const annotations = option('flatten-annotations', 'Comments and markups', counts.annotations);
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'Flattened fields and comments become part of the page: every reader shows them the same way, and nobody can fill, move, or delete them afterwards. Anything that cannot be flattened safely stays in the PDF. Links stay clickable. Undo brings the original back.',
      ),
      fields.row,
      annotations.row,
    );
    const apply = safe(async () => {
      const choice = { fields: fields.box.checked, annotations: annotations.box.checked };
      if (!choice.fields && !choice.annotations) {
        toast('Choose what to flatten.', { error: true });
        return;
      }
      d.close();
      let done = false;
      await mutate(async (doc) => {
        const fonts = choice.fields ? await flattenFonts(doc) : [];
        done = flattenDocument(doc, { ...choice, fonts });
        return !!(done && (done.fields || done.annotations));
      });
      if (done) {
        const describe = (counts) =>
          [
            counts.fields && `${counts.fields} 个字段`,
            counts.annotations && `${counts.annotations} 条批注`,
          ]
            .filter(Boolean)
            .join('、');
        const flattened = describe(done);
        const kept = done.unflattened && describe(done.unflattened);
        toast(
          [
            flattened && `已扁平化 ${flattened}。`,
            kept && `保留了 ${kept} 未扁平化，以保持原有内容。`,
          ]
            .filter(Boolean)
            .join(' '),
        );
      }
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Flatten', form, [
      button('Cancel', null, () => d.close()),
      button('Flatten', 'Layers', apply, 'btn primary'),
    ]);
  }
  /** Shrink pictures to their printed resolution and clear leftovers from earlier edits. */
  function reduceSizeDialog() {
    requireAccess('edit');
    if (!pdf) return;
    const rows = Object.entries(COMPRESSION_LEVELS).map(([key, level]) =>
      el(
        'label',
        { class: 'choice-row' },
        el('input', {
          type: 'radio',
          name: 'reduce-level',
          value: key,
          checked: key === 'balanced',
        }),
        el('span', {}, level.label, ' ', el('span', { class: 'muted' }, `· ${level.hint}`)),
      ),
    );
    const list = el(
      'div',
      { class: 'choice-list', role: 'radiogroup', 'aria-label': 'Picture quality' },
      ...rows,
    );
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        `This PDF is ${formatBytes(session.bytes.length)}. Pictures are shrunk to the chosen resolution and saved as JPEG; text, drawings, and form fields stay sharp, and leftovers from earlier edits are removed. Undo brings the original back.`,
      ),
      list,
    );
    const apply = safe(async () => {
      const level = list.querySelector('input:checked')?.value || 'balanced';
      d.close();
      await reduceSize(level);
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      apply();
    };
    const d = modal('Reduce file size', form, [
      button('Cancel', null, () => d.close()),
      button('Reduce size', 'Shrink', apply, 'btn primary'),
    ]);
    list.querySelector('input:checked')?.focus();
  }
  async function reduceSize(level) {
    requireAccess('edit');
    if (busy || destroyed) return;
    busy = true;
    activity = 'Reducing file size…';
    updateStatus();
    try {
      const before = session.bytes.length;
      const result = await compressPdf(session.bytes, {
        level,
        codec: createImageCodec(loadPdf),
        signal: dialogController.signal,
      });
      if (destroyed) return;
      if (result.after >= before * 0.99) {
        toast('This PDF is already as small as it gets here.');
        return;
      }
      session.adopt(result.bytes);
      await reload();
      toast(`File size reduced from ${formatBytes(before)} to ${formatBytes(result.after)}.`);
    } finally {
      busy = false;
      activity = null;
      if (!destroyed) updateStatus();
    }
  }
  /** Save chosen pages as a new PDF on this device. */
  function extractDialog() {
    requireAccess('copy');
    if (!pdf) return;
    const choices = pageChoices('extract-pages', pdf.numPages);
    const progress = el(
      'p',
      { class: 'muted', role: 'status', hidden: true },
      'Preparing your PDF…',
    );
    let extracting = false;
    const form = el(
      'form',
      { class: 'stack' },
      el(
        'p',
        { class: 'muted' },
        'The chosen pages are saved as a new PDF on this device. Form fields in them become fixed page content.',
      ),
      choices.list,
      progress,
    );
    const extract = safe(async () => {
      if (extracting || destroyed || !d.open) return;
      const indices = choices.indices();
      requireAccess('copy');
      extracting = true;
      const controls = [downloadButton, ...form.querySelectorAll('input')];
      controls.forEach((control) => (control.disabled = true));
      progress.hidden = false;
      try {
        const extracted = await extractPages(session.bytes, indices);
        if (destroyed || !d.open) return;
        const bytes = await exportBytes(extracted);
        if (destroyed || !d.open) return;
        // A long list of scattered pages would not fit a file name; their count does. One
        // page is named as Extract page in the page's menu names it.
        const { file, message } = extractedPages(indices);
        download(bytes, file);
        d.close();
        toast(message);
      } catch (error) {
        if (!destroyed && d.open) throw error;
      } finally {
        extracting = false;
        controls.forEach((control) => (control.disabled = false));
        progress.hidden = true;
      }
    });
    form.onsubmit = (e) => {
      e.preventDefault();
      extract();
    };
    const downloadButton = button('Download pages', 'Download', extract, 'btn primary');
    const d = modal(
      'Extract pages',
      form,
      [button('Cancel', null, () => d.close()), downloadButton],
      dialogOptions,
    );
  }
  function openSearch() {
    // The Find bar belongs to the page view, which Compare files stands in for; opened under
    // a comparison, it could not be seen, and took the typing out of sight. A comparison,
    // which may have taken a while, is closed only by asking for Find in so many words, and
    // says so.
    const compared = !!comparison;
    closeComparison();
    searchBar.hidden = false;
    searchInput.focus();
    searchInput.select();
    if (compared) toast('Comparison closed. Choose Compare files to compare again.');
  }
  function resetSearch() {
    clearTimeout(searchTimer);
    searchTimer = null;
    searchGeneration++;
    pendingSearch = null;
    matchedQuery = '';
    searchResults = [];
    activeMatch = -1;
    searchCount.textContent = '';
    clearSearchMarks();
  }
  function claimSearchNavigation() {
    // A new search choice retires older destinations before either lookup finishes.
    pendingNavigation = null;
    revealComment = null;
    navigationGeneration++;
    updateStatus();
    return navigationGeneration;
  }
  /** The match Find is on, by page and place there, while its query is still the one typed. */
  const currentMatch = () =>
    activeMatch >= 0 && matchedQuery === searchQuery(searchInput.value)
      ? locateMatch(activeMatch)
      : null;
  /**
   * `kept` is the match to stay on: a refresh after an edit (a rotated page, a comment, changed
   * words) keeps the reader on the match they were on rather than the page's first one.
   */
  function scheduleSearch(delay = 0, takeNavigation = false, kept = null) {
    resetSearch();
    const query = searchQuery(searchInput.value);
    if (!query || !pdf) return;
    const request = {
      token: searchGeneration,
      query,
      direction: 1,
      navigation: takeNavigation ? claimSearchNavigation() : navigationGeneration,
      kept,
    };
    // A refresh after committing an edit must not inherit the pending page choice's
    // permission to navigate. An explicit search action can claim it again later.
    if (!takeNavigation && pendingNavigation) request.navigation = null;
    pendingSearch = request;
    searchCount.textContent = t('Searching…');
    if (delay) searchTimer = setTimeout(() => findText(request), delay);
    else findText(request);
  }
  async function findText(request) {
    clearTimeout(searchTimer);
    searchTimer = null;
    const { token, query } = request;
    const thisPdf = pdf;
    const isCurrent = () => !destroyed && token === searchGeneration && pdf === thisPdf;
    // Publish one complete result set. A slow page must not expose partial results to
    // navigation, or let an obsolete query append matches to its replacement's results.
    const results = [];
    try {
      for (let i = 0; i < thisPdf.numPages; i++) {
        let haystack = searchTextCache.get(i);
        if (haystack === undefined) {
          // Extraction is the slow part of a search; keep it for the next query.
          const page = await thisPdf.getPage(i + 1);
          if (!isCurrent()) return;
          const text = await page.getTextContent();
          if (!isCurrent()) return;
          const { text: pageText, joins } = indexPageText(text.items);
          haystack = { text: pageText, joins };
          searchTextCache.set(i, haystack);
        }
        const count = findMatches(haystack, query).length;
        if (count) results.push({ page: i, count });
      }
      if (!isCurrent()) return;
      pendingSearch = null;
      matchedQuery = query;
      searchResults = results;
      let kept = -1;
      if (request.kept) {
        let offset = 0;
        for (const { page, count } of results) {
          if (page === request.kept.page) {
            if (request.kept.ordinal < count) kept = offset + request.kept.ordinal;
            break;
          }
          offset += count;
        }
      }
      // Only while the refresh still owns navigation: a page or comment chosen since, or Next
      // pressed while it ran, decides where Find goes instead.
      if (kept >= 0 && request.navigation === navigationGeneration) {
        activeMatch = kept;
        showActiveMatch();
      } else if (totalMatches()) {
        if (request.navigation === navigationGeneration) jumpMatch(request.direction);
        else {
          // Keep the results available, but a newer page choice owns navigation.
          const total = totalMatches();
          searchCount.textContent = `${total} 处匹配`;
          markSearch();
        }
      } else {
        searchCount.textContent = t('No matches');
        markSearch();
      }
    } catch {
      if (isCurrent()) {
        pendingSearch = null;
        searchCount.textContent = t('Search unavailable');
      }
    }
  }
  const totalMatches = () => searchResults.reduce((sum, result) => sum + result.count, 0);
  /** The page holding match `index` across the document, and its ordinal on that page. */
  function locateMatch(index) {
    let offset = 0;
    for (const { page, count } of searchResults) {
      if (index < offset + count) return { page, ordinal: index - offset };
      offset += count;
    }
    return null;
  }
  function jumpMatch(direction) {
    if (pendingSearch) {
      pendingSearch.direction = direction;
      pendingSearch.navigation = claimSearchNavigation();
      pendingSearch.kept = null;
      if (searchTimer !== null) findText(pendingSearch);
      return;
    }
    const total = totalMatches();
    if (!total) return;
    if (activeMatch < 0) {
      // Start at the current page's first/last match, wrapping when needed. This also
      // applies when a search finished after navigation and has no selected result yet.
      let start = direction > 0 ? 0 : total - 1,
        offset = 0;
      for (const result of searchResults) {
        if (direction > 0 && result.page >= pageIndex) {
          start = offset;
          break;
        }
        if (direction < 0 && result.page <= pageIndex) start = offset + result.count - 1;
        offset += result.count;
      }
      activeMatch = start;
    } else activeMatch = (activeMatch + direction + total) % total;
    showActiveMatch();
  }
  /** Count, mark and go to the active match. */
  function showActiveMatch() {
    searchCount.textContent = `第 ${activeMatch + 1} 项，共 ${totalMatches()} 项`;
    const { page } = locateMatch(activeMatch);
    // A same-page match is still a navigation choice when an older request is pending.
    if (page === pageIndex && !pendingNavigation) markSearch();
    else navigate(page);
  }
  function markSearch() {
    if (!pageReady || !pageTextIndex) return;
    const q = matchedQuery;
    const { ranges, origins } = pageTextIndex;
    const matches = findMatches(pageTextIndex, q);
    const current = locateMatch(activeMatch);
    const currentOrdinal = current?.page === pageIndex ? current.ordinal : -1;
    let next = 0;
    textLayer.textDivs.forEach((node, index) => {
      const range = ranges[index],
        origin = origins[index];
      while (next < matches.length && matches[next][1] <= range.start) next++;
      const hits = [];
      for (let m = next; m < matches.length && matches[m][0] < range.end; m++) {
        const from = Math.max(matches[m][0], range.start) - range.start,
          to = Math.min(matches[m][1], range.end) - range.start;
        if (to > from) hits.push([origin[from], origin[to - 1] + 1, m === currentOrdinal]);
      }
      markSpan(node, hits);
    });
    revealCurrentMatch();
  }
  /** Scroll the workspace just enough to show the current match. */
  function revealCurrentMatch() {
    const mark = textContainer.querySelector('.search-hit-current');
    if (!mark) return;
    const box = mark.getBoundingClientRect();
    if (!box.width && !box.height) return;
    revealBox(box);
    // The scroll is Find's, not the reader's: a match near the top of the page, centered,
    // can leave the page above under the middle of the view, and that page is not chosen.
    stack.quiet();
  }
  /**
   * On a phone, a chosen comment's settings open below the page and take the lower part of its
   * view. Whether the comment (the target `find` gives, which a redraw can replace) is in full
   * view is noted now; the function returned keeps it in view above the settings once they are
   * shown. Elsewhere the view keeps its size and nothing moves.
   */
  function keepChosenInView(find) {
    const box = find()?.getBoundingClientRect();
    const view = workspace.getBoundingClientRect();
    const shown = !!box && box.top >= view.top && box.bottom <= view.bottom;
    return () => {
      const now = shown && !destroyed && find()?.getBoundingClientRect();
      const visible = workspace.getBoundingClientRect();
      if (!now || now.bottom <= visible.bottom) return;
      workspace.scrollTop += Math.max(
        0,
        Math.min(now.bottom - visible.bottom + 8, now.top - visible.top - 8),
      );
      stack.quiet();
    };
  }
  /** Scroll the workspace to center a box (client coordinates) that is not fully in view. */
  function revealBox(box) {
    const view = workspace.getBoundingClientRect();
    if (box.top < view.top || box.bottom > view.bottom)
      workspace.scrollTop += box.top - view.top - (view.height - box.height) / 2;
    if (box.left < view.left || box.right > view.right)
      workspace.scrollLeft += box.left - view.left - (view.width - box.width) / 2;
  }
  /** Wrap only the matched characters of a text span, leaving unchanged spans untouched. */
  function markSpan(node, hits) {
    const key = hits.join(';');
    if ((node.dataset.searchHits || '') === key) return;
    const source = node.textContent;
    if (!hits.length) {
      node.textContent = source;
      delete node.dataset.searchHits;
      return;
    }
    const fragment = document.createDocumentFragment();
    let at = 0;
    for (let [from, to, active] of hits) {
      from = Math.max(from, at);
      if (to <= from) continue;
      if (from > at) fragment.append(source.slice(at, from));
      const mark = document.createElement('mark');
      mark.className = active ? 'search-hit search-hit-current' : 'search-hit';
      mark.textContent = source.slice(from, to);
      fragment.append(mark);
      at = to;
    }
    if (at < source.length) fragment.append(source.slice(at));
    node.replaceChildren(fragment);
    node.dataset.searchHits = key;
  }
  function clearSearchMarks() {
    for (const node of textContainer.querySelectorAll('[data-search-hits]')) {
      node.textContent = node.textContent;
      delete node.dataset.searchHits;
    }
  }
  function onKey(e) {
    // Native dialogs own the keyboard while open, including Escape.
    if (e.isComposing || document.querySelector('dialog[open]')) return;
    if (handleShortcut(e)) return;
    if (e.key === 'Escape' && closeOverlaidPanel(e.target)) {
      e.preventDefault();
      return;
    }
    if (e.key === 'Escape' && (textEdit || textPointer)) {
      e.preventDefault();
      cancelTextSelection();
      leaveTextEdit(workspace);
      return;
    }
    if (e.key === 'Escape' && selectedHighlight) {
      closeHighlightEditor();
      e.preventDefault();
      return;
    }
    if (e.key === 'Escape' && (highlightSelection || highlightCaptureTimer)) {
      window.getSelection()?.removeAllRanges();
      clearHighlightSelection();
      e.preventDefault();
      return;
    }
    if (e.key === 'Escape' && gesture) {
      gesture = null;
      clearOverlay();
      e.preventDefault();
      return;
    }
    if (tool === 'measure' && measurePath.length && (e.key === 'Enter' || e.key === 'Escape')) {
      e.preventDefault();
      if (e.key === 'Enter') safe(finishMeasure)();
      else {
        measurePath = [];
        clearOverlay();
        hint.textContent = measureHint();
      }
      return;
    }
    if (e.key === 'Escape' && tool === 'link') {
      e.preventDefault();
      safe(() => setTool('select'))();
      return;
    }
    if (e.key === 'Escape' && tool === 'crop') {
      e.preventDefault();
      if (cropDraft) {
        discardCropDraft();
        clearOverlay();
        overlay.focus({ preventScroll: true });
      } else safe(() => setTool('select'))();
      return;
    }
    if (e.key === 'Escape' && viewing()) {
      e.preventDefault();
      safe(() => setReadMode(false))();
    }
  }
  const nonTextInputs = new Set([
    'button',
    'checkbox',
    'color',
    'file',
    'hidden',
    'image',
    'radio',
    'range',
    'reset',
    'submit',
  ]);
  function isEditableTarget(target) {
    if (!(target instanceof Element)) return false;
    if (target.isContentEditable) return true;
    if (target.closest?.('[contenteditable="true"], [contenteditable=""], [contenteditable="plaintext-only"]'))
      return true;
    if (target.tagName === 'TEXTAREA' || target.tagName === 'SELECT') return true;
    if (target.tagName === 'INPUT') {
      const type = (target.getAttribute('type') || 'text').toLowerCase();
      return !nonTextInputs.has(type);
    }
    return false;
  }
  function handleShortcut(e) {
    const action = matchShortcut(e, shortcuts);
    if (!action) return false;
    // Text fields keep their own undo and redo stacks.
    if ((action === 'undo' || action === 'redo') && isEditableTarget(e.target)) return false;
    if (viewing()) return false;
    e.preventDefault();
    if (action === 'undo' || action === 'redo') {
      safe(() => history(action))();
    } else if (action === 'save') {
      if (!busy) safe(() => save())();
    } else if (action === 'saveAs') {
      if (!busy) safe(saveAs)();
    }
    return true;
  }
  window.addEventListener('keydown', onKey);
  /**
   * Where the side panel lies over the page, Escape from inside it (or from the control that
   * opened it) closes it as it would a popover, and the focus goes back to that control.
   * Docked beside the page it stays, as panels do.
   */
  function closeOverlaidPanel(target) {
    if (!(target instanceof Node)) return false;
    if (
      !editorRoot.classList.contains('hide-pages') &&
      window.matchMedia('(max-width: 760px)').matches &&
      sidebar.contains(target)
    ) {
      hideSidebar();
      pagesButton.focus({ preventScroll: true });
      return true;
    }
    return false;
  }
  /** Whether a fitted page was rendered for a workspace of another size than the current one. */
  const needsRefit = () =>
    (scaleMode === 'fit' && workspace.clientWidth !== renderedWorkspaceWidth) ||
    (scaleMode === 'page' &&
      (workspace.clientWidth !== renderedWorkspaceWidth ||
        workspace.clientHeight !== renderedWorkspaceHeight)) ||
    (fitSizesStale &&
      (scaleMode === 'fit' || scaleMode === 'page') &&
      !!viewport &&
      Math.abs(computeZoom(viewport.clone({ scale: 1 })) - zoom) > 1e-6);
  /** Defer refitting while properties are open, keeping page handles and selection stable. */
  function refitPage() {
    if (
      !busy &&
      !destroyed &&
      !restoringView &&
      !properties.active &&
      !textEdit &&
      !noteEdit &&
      needsRefit()
    )
      safe(async () => {
        if (pageImages.dirty) await pageImages.finish();
        if (needsRefit()) await renderPage();
      })();
  }
  // Ctrl + wheel, which is also what a trackpad pinch sends, zooms the page around the pointer
  // instead of letting the browser zoom the whole application.
  let wheelDistance = 0,
    wheelZooming = false;
  workspace.addEventListener(
    'wheel',
    (e) => {
      if (!(e.ctrlKey || e.metaKey) || !pdf) return;
      e.preventDefault();
      wheelDistance += e.deltaMode === 0 ? e.deltaY : e.deltaY * 24;
      // Pinches arrive as many small deltas; a notch of a mouse wheel as one large one.
      if (Math.abs(wheelDistance) < 24) return;
      const direction = wheelDistance < 0 ? 1 : -1;
      wheelDistance = 0;
      if (wheelZooming || busy) return;
      const next = zoomStep(direction);
      if (next === scaleMode) return;
      wheelZooming = true;
      safe(() => setZoom(next, { x: e.clientX, y: e.clientY }))().finally(() => {
        wheelZooming = false;
      });
    },
    { passive: false },
  );
  // On a touch screen two fingers zoom the page around the point between them, as in a PDF
  // reader. The browser's own pinch magnified the whole application instead, pushing the tools
  // off screen and stretching the rendered page into a blur. The page is scaled while the
  // fingers move and drawn afresh at the new zoom once they lift.
  let pinch = null;
  const touchSpan = ([a, b]) => Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY);
  // Where a finger rests on something that takes touches itself (a drawing tool's surface, say),
  // the browser never zoomed either, so neither does the page. A selected object's frame and
  // handles are the exception: two fingers there zoom, and take back the move one began.
  const takesTouch = (node) => {
    if (pageImages.controls.contains(node)) return false;
    for (let at = node; at && at !== workspace; at = at.parentElement)
      if (getComputedStyle(at).touchAction === 'none') return true;
    return false;
  };
  /** Whether a finger is on the page view. Selecting an object replaces the frame a finger went
   * down on, which then counts by where the finger is. */
  const inWorkspace = ({ target, clientX, clientY }) => {
    if (target.isConnected) return workspace.contains(target);
    const box = workspace.getBoundingClientRect();
    return (
      clientX >= box.left && clientX <= box.right && clientY >= box.top && clientY <= box.bottom
    );
  };
  /** The pages' stretch from a pinch, kept after the fingers lift until the zoom is drawn. */
  function clearPinchScale() {
    if (pinch) return;
    pageStackElement.style.transform = pageStackElement.style.transformOrigin = '';
  }
  function endPinch(commit) {
    if (!pinch) return;
    const { scale, x, y } = pinch;
    pinch = null;
    if (!commit || destroyed || Math.abs(scale - 1) < 0.02) return clearPinchScale();
    const next = Math.max(0.02, Math.round(zoom * scale * 100) / 100);
    // The stretched pages stand in until the page is laid out at the new zoom. Clearing them
    // at once showed the old size for as long as the page took to draw, then the new one.
    safe(() => setZoom(String(next), { x, y }))().finally(clearPinchScale);
  }
  workspace.addEventListener(
    'touchstart',
    (e) => {
      if (e.touches.length !== 2) return endPinch(false);
      const touches = [...e.touches];
      if (!pdf || busy || touches.some((t) => !inWorkspace(t) || takesTouch(t.target))) return;
      panning = null;
      editorRoot.classList.remove('panning');
      // A pinch started while the last one is still being drawn starts from the pages as laid out.
      clearPinchScale();
      const x = (touches[0].clientX + touches[1].clientX) / 2,
        y = (touches[0].clientY + touches[1].clientY) / 2;
      pinch = { span: touchSpan(touches) || 1, x, y, scale: 1 };
      const box = pageStackElement.getBoundingClientRect();
      pageStackElement.style.transformOrigin = `${x - box.left}px ${y - box.top}px`;
    },
    { passive: true },
  );
  workspace.addEventListener(
    'touchmove',
    (e) => {
      if (!pinch || e.touches.length !== 2) return;
      if (e.cancelable) e.preventDefault();
      // Within the zoom's range; a page fitted below its smallest step does not shrink further.
      const least = Math.min(zoom, ZOOM_LEVELS[0]),
        most = Math.max(zoom, ZOOM_LEVELS.at(-1));
      const wanted = (zoom * touchSpan([...e.touches])) / pinch.span;
      pinch.scale = Math.min(most, Math.max(least, wanted)) / zoom;
      pageStackElement.style.transform = `scale(${pinch.scale})`;
    },
    { passive: false },
  );
  workspace.addEventListener('touchend', (e) => {
    if (e.touches.length < 2) endPinch(true);
  });
  workspace.addEventListener('touchcancel', () => endPinch(false));
  let resizeTimer;
  const resizeObserver = new ResizeObserver(() => {
    // Where the page starts below the tool rows: on narrow screens the navigation panel
    // overlays only the page, so the tools stay in reach while it is open.
    editorRoot.style.setProperty(
      '--document-bars',
      `${workspace.parentNode.offsetTop + workspace.offsetTop}px`,
    );
    snapPaper();
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(refitPage, 150);
  });
  resizeObserver.observe(workspace);
  updateStatus();
  function destroy() {
    if (destroyed) return;
    destroyed = true;
    closeComparison();
    stopReading();
    stack.destroy();
    document.removeEventListener('fullscreenchange', onFullscreen);
    overlaidPages.removeEventListener('change', onOverlaidPages);
    saveController?.abort();
    cancelTextSelection();
    dialogController.abort();
    printNotice.remove();
    document.body.classList.remove('pdf-restricted-print');
    document.removeEventListener('copy', restrictCopy);
    document.removeEventListener('cut', restrictCopy);
    document.removeEventListener('dragstart', restrictCopy);
    clearTextPreview(textEdit);
    pageImages.destroy();
    annotationLayer.destroy();
    generation++;
    pageRenderGeneration++;
    searchGeneration++;
    clearTimeout(searchTimer);
    clearTimeout(resizeTimer);
    clearTimeout(highlightCaptureTimer);
    resizeObserver.disconnect();
    thumbnailObserver?.disconnect();
    renderTask?.cancel();
    textLayer?.cancel();
    loadingTask?.destroy().catch(() => {});
    window.removeEventListener('keydown', onKey);
    window.removeEventListener('keydown', updateDrawingModifier);
    window.removeEventListener('keyup', updateDrawingModifier);
    document.removeEventListener('selectionchange', captureHighlightSelection);
    document.removeEventListener('pointermove', followTextDrag, true);
    document.removeEventListener('pointerup', endTextDrag, true);
    document.removeEventListener('pointercancel', endTextDrag, true);
    ribbon.destroy();
    reorder.destroy();
    closeMenu();
    document.querySelector('#announcer').textContent = '';
  }
  const ready = (async () => {
    try {
      await reload();
    } catch (error) {
      if (!destroyed) {
        destroy();
        throw error;
      }
    } finally {
      initializing = false;
      busy = false;
      updateStatus();
    }
    // The PDF can say how it opens: its layout, a side panel, a page, and a zoom.
    if (!destroyed) {
      if (restoreView) await applyRestoreView(restoreView).catch(() => {});
      else await applyInitialView().catch(() => {});
    }
  })();
  async function applyInitialView() {
    const doc = await loadPdfDocument(session.bytes, { updateMetadata: false });
    if (destroyed) return;
    const view = readInitialView(doc);
    pdfaClaim = readPdfaClaim(doc);
    showStandardsBar();
    await showMissingFontsNotice(doc).catch(() => {});
    if (view.displayTitle) {
      const title = doc.getTitle?.()?.trim();
      if (title) shownTitle = title;
    }
    if (view.layout !== 'default') setPageDisplay(view.layout, { remember: false });
    // TwoPageRight and TwoColumnRight put page 1 alone, as a cover.
    if (view.cover != null && stack.twoUp) setCoverPage(view.cover, { remember: false });
    const panel = {
      bookmarks: 'outline',
      pages: 'pages',
      attachments: 'attachments',
      layers: 'layers',
    }[view.panel];
    if (!viewing() && panel && !sidebarTabs.querySelector(`[data-tab="${panel}"]`)?.hidden) {
      showSidebarTab(panel);
      if (editorRoot.classList.contains('hide-pages')) await toggleSidebar(true);
    }
    if (view.page > 0 && view.page < pageCount) await navigate(view.page);
    // A magnification beyond the zoom controls' 25–400% opens at the nearest end of it.
    const asked =
      typeof view.zoom === 'number'
        ? Math.min(ZOOM_LEVELS.at(-1), Math.max(ZOOM_LEVELS[0], view.zoom))
        : view.zoom;
    if (asked !== 'default') await setZoom(String(asked));
    // As for a bookmark, a place on the page (an XYZ destination's top) comes to the view's top.
    if ((view.left != null || view.top != null) && view.page < pageCount && !destroyed)
      await showDestination({ page: view.page, left: view.left, top: view.top });
    updateStatus();
  }
  /** Put a document moved from another window back where it was there. */
  async function applyRestoreView(view) {
    try {
      if (!view || destroyed) return;
      const doc = await loadPdfDocument(session.bytes, { updateMetadata: false }).catch(
        () => null,
      );
      if (destroyed) return;
      if (doc) {
        pdfaClaim = readPdfaClaim(doc);
        showStandardsBar();
        await showMissingFontsNotice(doc).catch(() => {});
        if (readInitialView(doc).displayTitle) {
          const title = doc.getTitle?.()?.trim();
          if (title) shownTitle = title;
        }
      }
      if (destroyed) return;
      const requestedTab = SIDEBAR_TABS.some(([id]) => id === view.sidebarTab)
        ? view.sidebarTab
        : 'pages';
      if (requestedTab === 'outline') await outlineReady;
      else if (requestedTab === 'layers') await layersReady;
      if (destroyed || !pdf) return;
      const tabButton = sidebarTabs.querySelector(`[data-tab="${requestedTab}"]`);
      showSidebarTab(tabButton && !tabButton.hidden ? requestedTab : 'pages');
      if (view.sidebarVisible === true) {
        if (editorRoot.classList.contains('hide-pages')) await toggleSidebar(true);
      } else if (view.sidebarVisible === false) {
        hideSidebar();
      }
      if (destroyed || !pdf) return;
      await stack.loadSizes(pdf, session.geometry);
      if (destroyed || !pdf) return;
      if (Number.isInteger(view.page)) pageIndex = clampPageIndex(view.page);
      outline.setCurrent(pageIndex, { reveal: sidebarTab === 'outline' });
      syncSingleSelection();
      const zoomMode = view.zoom;
      if (
        zoomMode === 'fit' ||
        zoomMode === 'page' ||
        (zoomMode != null && Number.isFinite(Number(zoomMode)) && Number(zoomMode) > 0)
      )
        scaleMode = String(zoomMode);
      await renderPage();
      if (destroyed || !pdf) return;
      const left = Number(view.scrollLeft);
      const top = Number(view.scrollTop);
      workspace.scrollLeft = Number.isFinite(left) ? Math.max(0, left) : 0;
      workspace.scrollTop = Number.isFinite(top) ? Math.max(0, top) : 0;
      stack.quiet();
      stack.refresh();
    } finally {
      restoringView = false;
      if (!destroyed) updateStatus();
    }
  }
  /** Write this document, its history, protection and view for a new window. */
  async function exportTransfer() {
    await ready;
    if (destroyed) throw new Error('The PDF workspace is not available.');
    if (saving && runningSave) await runningSave.catch(() => {});
    await finishDrafts();
    await idle();
    for (let waited = 0; waited < 400; waited++) {
      if (destroyed) throw new Error('The PDF workspace is not available.');
      if (!busy && !pendingHistory && !pendingNavigation && !pendingZoom && pageReady) break;
      await new Promise((resolve) => setTimeout(resolve, 25));
    }
    if (destroyed) throw new Error('The PDF workspace is not available.');
    if (busy || pendingHistory || pendingNavigation || pendingZoom || !pageReady)
      throw new Error('The PDF could not be moved to a new window.');
    const buffers = [session.bytes];
    const stateOf = (state) => {
      const buffer = buffers.length;
      buffers.push(state.bytes);
      return {
        buffer,
        revision: state.revision,
        geometry: state.geometry,
        pages: state.pages,
      };
    };
    const meta = {
      version: 1,
      name,
      path: path || null,
      blank,
      viewing: viewing(),
      protection: serializeProtection(protection),
      protectionDirty,
      session: {
        revision: session.revision,
        savedRevision: session.savedRevision,
        nextRevision: session.nextRevision,
        geometry: session.geometry,
        nextGeometry: session.nextGeometry,
        pages: session.pages,
        past: session.past.map(stateOf),
        future: session.future.map(stateOf),
      },
      view: {
        page: pageIndex,
        zoom: scaleMode,
        pageDisplay: pageDisplay() || 'continuous',
        cover: stack.cover,
        sidebarVisible: !editorRoot.classList.contains('hide-pages'),
        sidebarTab,
        scrollLeft: workspace.scrollLeft,
        scrollTop: workspace.scrollTop,
      },
    };
    return { meta, buffers };
  }
  return {
    ready,
    get dirty() {
      return (
        session.dirty ||
        protectionDirty ||
        saving ||
        (busy && !initializing && !readingOnly) ||
        pendingTextEdit() ||
        pendingNoteEdit() ||
        pageForms.draft.dirty ||
        pageImages.dirty
      );
    },
    get name() {
      return name;
    },
    // A ribbon command by id, for the host's title bar menus and command search.
    runCommand: (id) => {
      if (id === 'find') {
        openSearch();
        return true;
      }
      return ribbon.run(id);
    },
    // Leaving asks to save; one already under way is awaited, and its own caller reports a
    // failure. The caller then checks `dirty` to see whether the PDF was saved.
    save: () =>
      saving
        ? Promise.resolve(runningSave).then(
            () => {},
            () => {},
          )
        : save(),
    exportTransfer,
    setShortcuts: (next) => {
      shortcuts = normalizeShortcuts(next);
    },
    destroy,
  };
}
