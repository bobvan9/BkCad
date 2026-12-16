# BkCad

BkCad is a C#/.NET rebuild of the browser-based CAD editor from
[Puter "everything" `src/cad`](https://github.com/HeyPuter/everything/tree/main/src/cad),
rewritten module by module with behavioral fidelity to the original: same
commands, same prompts, same geometry, same edge cases.

The CAD core (model, geometry, rendering, editor engine, file formats) is
platform-agnostic; the desktop shell is WinForms with SkiaSharp rendering.

## Layout

| Project | Contents |
| --- | --- |
| `src/BkCad.Core` | Drawing model: entities, tables (layers, linetypes, text/dim styles, blocks), units, colors, hatch patterns, undo/redo transactions |
| `src/BkCad.Geometry` | Pure geometry: intersections, trim/fillet/offset/join/break, tessellation, text layout, spatial index, object snaps |
| `src/BkCad.Rendering` | Camera, painter / display items (SkiaSharp-agnostic seam used by tests) |
| `src/BkCad.Editor` | Editor engine: command registry and the full command set, grips, picking, snaps, selection windows, input stack, previews |
| `src/BkCad.Io` | File I/O: DXF import/export, native drawing JSON, ACadSharp (DWG) interop hooks |
| `src/BkCad.App` | WinForms desktop shell: launch chooser, PDF workspace (WebView2), 2D drafting canvas and 3D workspace (`src/BkCad.App/ThreeD`) |
| `src/BkCad.PdfApp` | PDF editor web app (React + pdf.js) served to the WebView2 workspace; built output in `dist` |
| `src/BkCad.ThreeD` | 3D engine: import-only model builder on OpenCascade via NetOcc, measure, section and mass properties, STEP/IGES/STL export and STEP/IGES/SolidWorks import |
| `tests/BkCad.Tests` | xUnit suite mirroring the upstream vitest suite |
| `tests/BkCad.ThreeD.Tests` | xUnit suite for the 3D modeling engine |

## Build and test

Requires the .NET 10 SDK (Windows for the `BkCad.App` shell).

```sh
dotnet build BkCad.slnx
dotnet test tests/BkCad.Tests/BkCad.Tests.csproj
dotnet run --project src/BkCad.App
```

The tests drive the editor headlessly through a harness that types at the
command line and answers prompts, so the full command/geometry behavior is
verified without UI. The suite is a 1:1 port of the upstream vitest files:
each C# test file names the reference file it came from.

## Provenance and attribution

Upstream sources are vendored under `reference/everything` (git-ignored; that
tree keeps its own history). Every file ported from it starts with

```csharp
// Ported from reference/everything/src/cad/... (AGPL-3.0-only).
```

The upstream project is licensed AGPL-3.0-only; BkCad is a derivative work
and is released under the same license (see `LICENSE`).

Upstream tests that exercise the browser shell itself (DOM dialogs, WebGL
batch layout, localStorage/IndexedDB persistence, sign-in, ribbon, exports)
are not ported headlessly; those areas are covered by the WinForms `App`
layer as its features land.

## Status

- Core, geometry, rendering seam, and editor engine: ported, with the full
  headless test suite (634 tests) passing; the 3D engine suite adds 141 tests.
- Format support: native JSON (`.bkcad`), DXF read/write, AutoCAD R12 DWG
  read; DWG via ACadSharp.
- Plot/export: plot math (paper sizes, fit/standard scale, margins, centering,
  monochrome, lineweights, dash patterns, background) with SVG, PDF 1.4 and
  PNG writers, plus DWG/DXF export. The Plot dialog has the live preview,
  extents/display/window area pick and persisted settings; the Export dialog
  picks format-specific options.
- App shell: canvas + command line + context menu; Properties palette
  (field editing per object type, current/view properties), the Layer
  manager (new/rename/delete/current, visibility, freeze, lock, plot, color,
  linetype, lineweight, transparency, description) and the Blocks palette
  (thumbnails, search, insert, rename/delete unused blocks, the Insert block
  chooser) docked on the right.
  Application dialogs: Drawing units, Drafting settings, Settings, Text
  styles, Dimension styles, Linetypes, Quick select, Purge unused, Help,
  Keyboard shortcuts, Export and Plot, each applying its changes in one
  transaction.
- Persistence and recovery: settings, theme, dock state, the plot settings
  and the open drawings with their views are kept between runs under
  `%AppData%\BkCad` (`BKCad_DATA` overrides the folder). Every drawing gets
  a recovery copy 1.5 s after it changes; one window owns the session at a
  time, and the next start reopens the drawings (modified ones stay marked
  unsaved, damaged copies are reported). Closing the last window with no
  working recovery asks first.
- Clipboard and drop: COPYCLIP/CUTCLIP/COPYBASE also put the objects and the
  definitions they depend on on the system clipboard as `web-cad-clipboard:`
  JSON (the reference's format, so objects also move between BkCad and the
  browser app), and PASTECLIP reads the system clipboard first, falling back
  to the in-app copy. Ctrl+C/X/V/A stay with the text box while typing in the
  command line, and at a prompt Ctrl+V pastes text there instead of objects.
  Files dragged in from Explorer open like the Open dialog opens them: only
  `.dwg`/`.dxf`/`.cad` are taken, a file that is already open comes forward,
  and an untouched empty drawing is replaced.
- 3D modeling app: a selective port of the upstream parametric app. The
  headless 3D engine (import-only model builder on OpenCascade via NetOcc,
  measure, section, mass properties, STEP/IGES/STL export and
  STEP/IGES/SolidWorks import) lives in `src/BkCad.ThreeD` with its own xUnit
  suite (`tests/BkCad.ThreeD.Tests`). STEP assemblies import with their part
  structure and placement offsets, and rebuilds (rotate, align, edit) run on
  a background builder so the viewport stays responsive. Feature modeling and
  its kernel, the sketch editor and its solver, the design tree, assembly
  editing, CAM, FEA, drawing views, surfaces, weldments, assistant, share and
  sheet metal were dropped and are not part of the port. The WinForms 3D
  workspace (`src/BkCad.App/ThreeD`, reached by the title bar's 2D | 3D
  switch) covers the title bar with menus and command search, the
  CommandManager ribbon, viewport view toolbar and toasts, the
  PropertyManager host, the Measure and Section View tool panels,
  STEP/IGES/STL export and STEP/IGES/SolidWorks import, and the Material,
  Properties, Options, Mass properties, Appearance, Shortcuts and About
  dialogs, all localized in Simplified Chinese.
- Workspaces and launcher: BkCad starts with a chooser (PDF, 2D, 3D, Open)
  and one window switches between three workspaces from the title bar: the
  PDF editor (the web app in `src/BkCad.PdfApp`: vanilla JS, PDF.js and
  pdf-lib, built into `dist`, hosted in a WebView2 panel from an in-process
  virtual host, with Open and Save routed through the desktop shell), the 2D
  drafting app, and the 3D workspace.
- Version and updates: the app icon and version 1.0.0.1 metadata are
  embedded in `BkCad.App.exe`. On startup the updater checks GitHub Releases
  at most once a day, stays silent on network errors, and offers
  download/later/skip for a newer release (a skipped version is not offered
  again). The first launch after a version change shows what's new; the
  previous and skipped versions live in `%AppData%\BkCad\update.json`.
  "Check for updates..." and "About BkCad" are in the 2D app menu and the 3D
  Help menu.

- Localization: the whole UI is available in Simplified Chinese — ribbon,
  menus, command-line prompts and messages, palettes, dialogs, and the help
  text. The language follows the Windows UI culture on first run
  (`BKCad_DATA/lang.txt` overrides it) and is switched in Settings →
  Language. English stays the code and test language: display text is
  translated at paint/creation time through `BkCad.Editor.Loc` (`Loc.T`
  exact lookup, `Loc.F` for composed strings), with the dictionary in
  `src/BkCad.Editor/Localization/` (`TranslationsZh*.cs`); a new entry is
  one `m["English"] = "中文";` line.

## License

GNU Affero General Public License v3.0 (`AGPL-3.0-only`). See `LICENSE`.
