import './style.css';
import './shell/shell.css';
import './glass-icons.css';
import './shell/ribbon.css';
import {
  el,
  appIcon,
  button,
  modal,
  waitForAppDialogsToClose,
  toast,
  dismissToast,
  dismissErrorToast,
  fieldEditingKey,
  syncThemeColor,
  formatShortcut,
} from './lib/ui.js';
import {
  hostAvailable,
  hostReady,
  hostOpenDialog,
  hostReadFile,
  hostOpenNotices,
  hostSaveDone,
  onOpenPath,
  onOpenPaths,
  onSaveRequested,
  onOpenRequested,
  onCloseRequested,
  onCommandRequested,
} from './lib/host.js';
import { safeName, MAX_FILE_SIZE, MAX_IMAGE_SIZE } from './core/file-limits.js';

// pdf-lib's half of the app (about 600 KB) loads with the first PDF, not with the app.
const loadDocument = () => import('./core/document.js');
// The editor, the largest chunk, starts loading as a PDF starts opening rather than after it is
// read and checked, so the two downloads overlap.
const loadEditor = () => import('./editor.js');

const root = document.querySelector('#app');
let editor = null,
  loading = false,
  openGeneration = 0,
  openController = null;
const run =
  (fn) =>
  async (...args) => {
    try {
      await fn(...args);
    } catch (e) {
      toast(e?.message || 'Something went wrong. Please try again.', { error: true });
    }
  };
function settings() {
  const body = el(
    'div',
    { class: 'stack' },
    el(
      'p',
      { class: 'muted' },
      'PDF files are opened and saved on this device through BkCad’s own file dialogs.',
    ),
    button('Keyboard shortcuts', 'Keyboard', () => {
      dialog.close();
      shortcuts();
    }),
    button('About PDF Editor', 'Info', () => {
      dialog.close();
      about();
    }),
  );
  const dialog = modal('Settings', body);
  dialog.classList.add('app-dialog');
}
function shortcuts() {
  // Written as each platform writes them, as the menus show them: ⌘S on a Mac, Ctrl+S elsewhere.
  const keys = (...specs) => specs.map(formatShortcut).join(' / ');
  const apple = formatShortcut('Mod') === '⌘';
  const dialog = modal(
    'Keyboard shortcuts',
    el(
      'div',
      { class: 'shortcut-list' },
      ...[
        ['Open a PDF', keys('Mod+O')],
        ['Save', keys('Mod+S')],
        ['Save as', keys('Mod+Shift+S')],
        ['Undo', keys('Mod+Z')],
        // Ctrl Y is the Windows and Linux redo; a Mac has ⇧⌘Z alone.
        ['Redo', apple ? keys('Mod+Shift+Z') : `${keys('Mod+Shift+Z')} 或 ${keys('Ctrl+Y')}`],
        ['Select all the text on the page', keys('Mod+A')],
        ['Bold, italic, underline while editing text', `${keys('Mod+B')}、I、U`],
        ['Edit the selected text', 'Enter / F2'],
        ['Delete the selected text, comment or object', 'Delete'],
        ['Save the text, note or reply being written', keys('Mod+Enter')],
        ['Cancel the text being edited', 'Esc'],
        ['Find in PDF', keys('Mod+F')],
        ['Find next / previous', `${keys('Mod+G')}（按住 Shift）；F3`],
        ['Print', keys('Mod+P')],
        ['Zoom in / out', keys('Mod+Plus', 'Mod+Minus')],
        ['Fit page', keys('Mod+0')],
        ['Actual size', keys('Mod+1')],
        ['Fit width', keys('Mod+2')],
        ['Previous / next page', 'Alt+←', 'Alt+→'],
        ['First / last page', 'Home / End'],
        ['Go to page', keys('Mod+Alt+G')],
        ['Rotate the page clockwise', keys('Mod+Shift+R')],
        ['Delete the page', keys('Mod+Shift+D')],
        ['Document properties', keys('Mod+D')],
        ['Full screen', keys('Mod+L')],
        ['Show or hide the side panel', 'F4'],
        ['Select tool / Hand tool', 'V / H'],
        ['Move the pages while held', 'Space'],
      ].map(([label, key]) => el('div', {}, el('span', {}, label), el('kbd', {}, key))),
    ),
  );
  dialog.classList.add('app-dialog');
  // The list is taller than most windows and holds nothing to focus, which left the keyboard
  // on the Close button with no way to scroll it. The list itself takes the focus instead, so
  // the arrow keys, Page Down, and End move through it.
  const body = dialog.querySelector('.dialog-body');
  body.tabIndex = 0;
  body.setAttribute('role', 'region');
  body.setAttribute('aria-labelledby', dialog.getAttribute('aria-labelledby'));
  body.focus();
}
function about() {
  modal(
    'About PDF Editor',
    el(
      'div',
      { class: 'stack' },
      appIcon(64),
      el(
        'p',
        {},
        'A focused workspace for reading, annotating, filling forms, and organizing PDFs.',
      ),
      el(
        'p',
        {},
        'PDF.js renders your pages. pdf-lib writes changes. Processing happens on your device.',
      ),
      el(
        'p',
        { class: 'muted' },
        'Use Text to click and edit supported existing text, or add text in an empty area. Compatible paragraphs reflow within their column. Marks and images become part of the page. Deleting text is not redaction: use Redact a PDF to remove content for good. Password-protected PDFs open with their password and are encrypted again when saved.',
      ),
      hostAvailable()
        ? button(
            'Open-source licenses',
            'FileText',
            () => hostOpenNotices().catch(() => {}),
            'btn',
          )
        : el(
            'a',
            { href: './THIRD_PARTY_NOTICES.txt', target: '_blank', rel: 'noopener' },
            'Open-source licenses',
          ),
    ),
  ).classList.add('app-dialog');
}
async function canLeave(signal) {
  if (signal?.aborted) return false;
  if (!editor?.dirty) return true;
  // Saving can outlive this PDF or a newer open that is still reading its bytes.
  const leavingEditor = editor;
  const generation = openGeneration;
  const isCurrent = () =>
    !signal?.aborted && editor === leavingEditor && generation === openGeneration;
  // Saving is offered right here, as a desktop editor does, rather than sending the reader
  // back to find the Save button and then leave again.
  const choice = await new Promise((resolve) => {
    const dialog = modal(
      'Leave this PDF?',
      el(
        'p',
        {},
        `${leavingEditor.name} has unsaved changes. Save them before leaving, or leave and discard them.`,
      ),
      [
        button('Cancel', null, () => dialog.close()),
        button(
          'Leave without saving',
          null,
          () => {
            resolve('leave');
            dialog.close();
          },
          'btn danger',
        ),
        button(
          'Save and leave',
          null,
          () => {
            resolve('save');
            dialog.close();
          },
          'btn primary',
        ),
      ],
      { signal },
    );
    dialog.classList.add('leave-save-dialog');
    dialog.addEventListener('close', () => resolve('stay'), { once: true });
  });
  if (!isCurrent()) return false;
  if (choice !== 'save') return choice === 'leave';
  try {
    await leavingEditor.save();
  } catch (error) {
    if (isCurrent()) toast(error.message || 'The PDF could not be saved.', { error: true });
    return false;
  }
  // A save that was cancelled or overtaken by new edits leaves the PDF open.
  return isCurrent() && !leavingEditor.dirty;
}
const PICTURE_TYPES = 'image/png,image/jpeg';
const isPdfFile = (file) => file.type === 'application/pdf' || /\.pdf$/i.test(file.name);
const isPictureFile = (file) =>
  PICTURE_TYPES.split(',').includes(file.type) || /\.(png|jpe?g)$/i.test(file.name);
const isPdfName = (name) => /\.pdf$/i.test(name || '');
const isPictureName = (name) => /\.(png|jpe?g)$/i.test(name || '');
function pickFiles(accept) {
  const input = el('input', { type: 'file', accept, multiple: true });
  input.onchange = run(async () => {
    if (input.files.length) await openFiles([...input.files]);
  });
  input.click();
}
const pickDevice = () => {
  if (hostAvailable()) return run(openFromHost)();
  return pickFiles(`.pdf,application/pdf,${PICTURE_TYPES}`);
};
const pickPictures = () => pickFiles(PICTURE_TYPES);
/**
 * Only one PDF is open at a time. When several files arrive together and one of them is a PDF,
 * it opens and the reader learns what became of the others, and where they can be combined.
 */
function oneOfSeveral(opened, name, count) {
  if (opened && count > 1)
    toast(
      `Opened ${name}. One PDF opens at a time; to put several files into one PDF, use Combine files in Tools.`,
    );
}
/** A PDF opens as it is; pictures become the pages of a new PDF, one each, in the given order. */
async function openFiles(files) {
  const pdf = files.find(isPdfFile);
  if (pdf) return oneOfSeveral(await openDevice(pdf), pdf.name, files.length);
  const pictures = files.filter(isPictureFile);
  if (!pictures.length) throw new Error('Choose a PDF, or PNG and JPEG pictures.');
  const name = pictures[0].name.replace(/\.[^.]+$/, '') || 'Pictures';
  // The new PDF exists nowhere else yet, as a combined one does, so it starts out unsaved.
  const opened = await openDocument(
    async (signal) => {
      const [{ imagesToPdf, defaultPaper }, { normalizeImageFiles }] = await Promise.all([
        import('./core/image-pages.js'),
        import('./image-codec.js'),
      ]);
      signal.throwIfAborted();
      // A picture too large among several is named; the size check below would not say which.
      const large = pictures.length > 1 && pictures.find((file) => file.size > MAX_IMAGE_SIZE);
      if (large)
        throw new Error(
          `${large.name} is larger than 20 MB. Leave it out, or make it smaller, and try again.`,
        );
      const readers = await normalizeImageFiles(pictures, { lazy: true, signal });
      // An obsolete batch must not decode and embed pictures after its file reads finish.
      signal.throwIfAborted();
      // Among several pictures, one that cannot be read is named: "Choose a valid PNG or JPEG
      // image" alone left the reader to guess which of them it was.
      let current = 0;
      const images = readers.map((read, i) => () => {
        current = i;
        return read();
      });
      try {
        return await imagesToPdf(images, { paper: defaultPaper(), signal });
      } catch (error) {
        if (error?.code !== 'invalid-image' || pictures.length < 2) throw error;
        throw new Error(
          `${pictures[current].name} is not a PNG or JPEG picture that can be read. Leave it out and try again.`,
        );
      }
    },
    `${name}.pdf`,
    null,
    { unsaved: true },
  );
  // Files that are neither (a GIF, a document) were left out; the reader learns which.
  const skipped = files.filter((file) => !isPictureFile(file));
  if (opened && skipped.length)
    toast(
      skipped.length === 1
        ? `已排除 ${skipped[0].name}。只有 PNG 和 JPEG 图片可以转换为页面。`
        : `已排除 ${skipped.length} 个文件。只有 PNG 和 JPEG 图片可以转换为页面。`,
    );
}
/** A new PDF is a sheet of the paper the region prints on, as pictures turned into pages are. */
async function newBlankPdf() {
  const [{ PAPER_SIZES, defaultPaper }, { blankPdf }] = await Promise.all([
    import('./core/image-pages.js'),
    loadDocument(),
  ]);
  return blankPdf(PAPER_SIZES[defaultPaper()]);
}
async function samplePdf() {
  return (await loadDocument()).samplePdf();
}
async function openDevice(file) {
  if (file.size > MAX_FILE_SIZE) throw new Error('Choose a PDF smaller than 100 MB.');
  return openDocument(async () => new Uint8Array(await file.arrayBuffer()), file.name);
}
/** A file the desktop host can see (`path`), read through the bridge. */
async function openPath(path, name) {
  const fileName = name || path.split(/[\\/]/).pop();
  return openDocument(
    (signal) => hostReadFile(path, { maxBytes: MAX_FILE_SIZE, signal }),
    fileName,
    path,
  );
}
/** Files chosen in the host's Open dialog, opened as chosen on the device. */
async function openPaths(items) {
  const pdf = items.find((item) => isPdfName(item.name));
  if (pdf) return oneOfSeveral(await openPath(pdf.path, pdf.name), pdf.name, items.length);
  const pictures = items.filter((item) => isPictureName(item.name));
  if (!pictures.length) throw new Error('Choose a PDF, or PNG and JPEG pictures.');
  const files = pictures.map((item) => ({
    name: item.name,
    size: item.size ?? 0,
    type: /\.png$/i.test(item.name) ? 'image/png' : 'image/jpeg',
    arrayBuffer: async () =>
      new Uint8Array(await hostReadFile(item.path, { maxBytes: MAX_IMAGE_SIZE })).buffer,
  }));
  return openFiles(files);
}
const openFromHost = async () => {
  const items = await hostOpenDialog({ multi: true });
  if (items.length) await openPaths(items);
};
async function openDocument(readBytes, name, path = null, { signal: sourceSignal, unsaved = false } = {}) {
  if (sourceSignal?.aborted) return;
  // The newest request wins: a file opened while another is still opening replaces it.
  // Reserve its turn before reading, so an older slow read cannot replace the latest choice.
  loading = true;
  const token = ++openGeneration;
  openController?.abort();
  const controller = (openController = new AbortController());
  const abortSource = () => {
    controller.abort(sourceSignal.reason);
    if (token === openGeneration) {
      openGeneration++;
      loading = false;
    }
  };
  sourceSignal?.addEventListener('abort', abortSource, { once: true });
  // A read that takes a while (a large file) says the PDF is on its way; the choice otherwise
  // seemed to do nothing until the PDF appeared. Not as the app starts.
  let notice = 0;
  const slow =
    root.childElementCount &&
    setTimeout(() => {
      if (token === openGeneration) notice = toast(`Opening ${safeName(name)}…`, { persist: true });
    }, 600);
  const opened = () => {
    clearTimeout(slow);
    if (notice) dismissToast(notice);
    notice = 0;
  };
  let nextEditor;
  const documentModule = loadDocument();
  const editorModule = loadEditor();
  // An open that fails or is replaced first leaves them unused; a failure to load is reported
  // only where they are awaited.
  documentModule.catch(() => {});
  editorModule.catch(() => {});
  try {
    let bytes = await readBytes(controller.signal);
    if (token !== openGeneration) return;
    const { PdfSession, preparePdfForEditing } = await documentModule;
    if (token !== openGeneration) return;
    let protection = null;
    try {
      bytes = await preparePdfForEditing(bytes);
    } catch (error) {
      if (token !== openGeneration) return;
      if (error.code !== 'encrypted') throw error;
      opened();
      // A protected file opens once its password is known; the working copy is then plain.
      const { promptUnlock } = await import('./unlock-dialog.js');
      if (token !== openGeneration) return;
      const unlocked = await promptUnlock(bytes, safeName(name), {
        signal: controller.signal,
        beforeOpen: () => waitForAppDialogsToClose({ signal: controller.signal }),
      });
      if (token !== openGeneration) return;
      if (!unlocked) return;
      bytes = unlocked.bytes;
      protection = unlocked.protection;
      bytes = await preparePdfForEditing(bytes);
    }
    // The PDF is read; what follows asks (Leave this PDF?) or shows it.
    opened();
    if (
      token !== openGeneration ||
      !(await waitForAppDialogsToClose({ signal: controller.signal }))
    )
      return;
    if (token !== openGeneration || !(await canLeave(controller.signal))) return;
    const { createEditor } = await editorModule;
    if (token !== openGeneration) return;
    const hadFocus = viewHasFocus();
    editor?.destroy();
    const session = new PdfSession(bytes);
    // A PDF made here (combined files or pictures) exists nowhere else until it is saved.
    if (unsaved) session.markSaved(-1);
    nextEditor = createEditor({
      root,
      session,
      name: safeName(name),
      path,
      blank: readBytes === newBlankPdf,
      // A PDF opened from disk or the browser opens as a pure viewing page, until Edit.
      viewOnly: readBytes !== newBlankPdf && !unsaved,
      protection,
      settings,
      shortcuts,
      onOpen: pickDevice,
      onNew: run(() => openDocument(newBlankPdf, '未命名.pdf')),
      onOpenBytes: run((bytes, name) =>
        openDocument(async () => bytes, name, null, { unsaved: true }),
      ),
    });
    editor = nextEditor;
    dismissErrorToast();
    if (hadFocus) refocusView('.workspace');
    await nextEditor.ready;
    // Whether this PDF is the one now open (a newer choice may have replaced it meanwhile).
    return token === openGeneration && editor === nextEditor;
  } catch (error) {
    if (token !== openGeneration) return;
    throw error;
  } finally {
    opened();
    sourceSignal?.removeEventListener('abort', abortSource);
    if (token === openGeneration) loading = false;
    if (openController === controller) openController = null;
    controller.abort();
  }
}
/** Whether the focus is on a control in the current view, which replacing the view removes. */
const viewHasFocus = () =>
  document.activeElement !== document.body && root.contains(document.activeElement);
/**
 * A view that replaced the one holding the focus takes it, so the keyboard carries on in the
 * new view instead of starting again from the top of the document. A focus that has already
 * moved elsewhere is left alone, and so is a view that opens with the app.
 */
function refocusView(selector) {
  if (document.activeElement === document.body || !document.activeElement?.isConnected)
    root.querySelector(selector)?.focus({ preventScroll: true });
}
window.addEventListener('beforeunload', (e) => {
  if (editor?.dirty) {
    e.preventDefault();
    e.returnValue = '';
  }
});
window.addEventListener('keydown', (e) => {
  if (document.querySelector('dialog[open]') || fieldEditingKey(e)) return;
  // Also by the key's place, for layouts whose letters are not Latin (Ctrl+O arrives as "щ").
  const o =
    e.key.toLowerCase() === 'o' || (e.code === 'KeyO' && !e.altKey && !/[\x00-\x7f]/.test(e.key));
  if ((e.ctrlKey || e.metaKey) && o) {
    e.preventDefault();
    pickDevice();
  }
});
let dragDepth = 0;
/**
 * A modal dialog owns the screen and the keyboard, as the Open shortcut above already respects.
 * A file dropped while one is open used to replace the document behind it, leaving the dialog
 * over a document it no longer belonged to, where its own button quietly did nothing.
 */
const dialogOpen = () => !!document.querySelector('dialog[open]');
window.addEventListener('dragenter', (e) => {
  if (!dialogOpen() && [...(e.dataTransfer?.types || [])].includes('Files')) {
    e.preventDefault();
    dragDepth++;
    document.body.classList.add('dropping');
  }
});
window.addEventListener('dragover', (e) => {
  if ([...(e.dataTransfer?.types || [])].includes('Files')) e.preventDefault();
});
window.addEventListener('dragleave', () => {
  if (--dragDepth <= 0) {
    dragDepth = 0;
    document.body.classList.remove('dropping');
  }
});
window.addEventListener('drop', (e) => {
  // A folder arrives as a file without a type that cannot be read; it is named for what it is.
  const folders = new Set(
    [...(e.dataTransfer?.items || [])]
      .map((item) => item.kind === 'file' && item.webkitGetAsEntry?.())
      .filter((entry) => entry?.isDirectory)
      .map((entry) => entry.name),
  );
  const dropped = [...(e.dataTransfer?.files || [])];
  const files = dropped.filter((file) => !(folders.has(file.name) && !file.type));
  // Only file drops belong to the app. Text dragged into a field keeps its native insertion,
  // which cancelling the event here would silently discard.
  if (!dropped.length && !document.body.classList.contains('dropping')) return;
  // The drop is always cancelled, even when it is ignored: the browser would otherwise leave
  // the app and show the file itself.
  e.preventDefault();
  dragDepth = 0;
  document.body.classList.remove('dropping');
  if (!files.length && dropped.length)
    return toast('Folders cannot be opened. Open a PDF from the folder.', { error: true });
  if (!files.length) return;
  // The message lands in the open dialog, which is where the reader is looking.
  if (dialogOpen()) return toast('Close this dialog to open a dropped file.', { error: true });
  run(() => openFiles(files))();
});
// The skip link moves the focus, not the address.
document.querySelector('.skip-link')?.addEventListener('click', (e) => {
  const target = document.getElementById('main');
  if (!target) return;
  e.preventDefault();
  target.focus();
});
syncThemeColor();
window.matchMedia?.('(prefers-color-scheme: dark)').addEventListener?.('change', syncThemeColor);
// The host may open a file from a launch argument or its own Open command, at any time.
onOpenPath((path) => {
  run(() => openPath(path))();
});
// The host hands picked pictures to this window to turn into a PDF.
onOpenPaths((items) => {
  run(() => openPaths(items))();
});
// The host's Save button and its answer "save" to the exit prompt.
onSaveRequested(() => {
  void run(async () => {
    const target = editor;
    if (!target) {
      hostSaveDone(true);
      return;
    }
    try {
      await target.save();
    } catch (error) {
      toast(error.message || 'The PDF could not be saved.', { error: true });
    }
    // A cancelled or failed save leaves the document dirty, which keeps the window open.
    hostSaveDone(target === editor && !target.dirty);
  })();
});
// The host's title bar buttons: Open shows its file dialog; Close returns to a blank PDF.
onOpenRequested(() => pickDevice());
onCloseRequested(() => {
  void run(async () => {
    // The host already asked about unsaved changes before sending the close.
    editor?.destroy();
    editor = null;
    await openDocument(newBlankPdf, '未命名.pdf');
  })();
});
// The host's title bar menus and shortcut search run ribbon commands by id.
onCommandRequested((command) => {
  void run(async () => {
    editor?.runCommand?.(command);
  })();
});
// The app opens straight into a blank PDF; a file the host launched with follows right after
// and replaces it.
async function start() {
  hostReady();
  try {
    await openDocument(newBlankPdf, '未命名.pdf');
  } catch (e) {
    toast(e.message || 'Something went wrong. Please try again.', { error: true });
  }
}
start();
