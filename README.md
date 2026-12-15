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
| `src/BkCad.App` | WinForms desktop shell (canvas, floating command line, context menu) |
| `tests/BkCad.Tests` | xUnit suite mirroring the upstream vitest suite |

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
  headless test suite (627 tests) passing.
- Format support: native JSON (`.bkcad`), DXF read/write; DWG via ACadSharp.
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
- Parametric app: the headless parametric kernel (sketch solver, feature
  builder on OpenCascade via NetOcc, drawing views, CAM toolpaths, FEA) lives
  in `src/BkCad.Parametric` with its own xUnit suite
  (`tests/BkCad.Parametric.Tests`). The WinForms parametric workspace
  (`src/BkCad.App/Parametric`, reached by the title bar's CAD | Parametric
  switch) currently covers the title bar with menus and command search, the
  CommandManager ribbon, the design tree (rename, filter, rollback),
  viewport view toolbar and toasts, the PropertyManager feature panels
  (Extrude, Revolve, Fillet, Chamfer, Shell, Draft, Hole, linear/circular
  pattern, Mirror, Plane, Loft, Sweep — live preview, pick list boxes,
  validation and OK/Cancel both in the pane and at the viewport corner),
  and the Equations, Material, Properties, Options, Mass properties,
  Shortcuts and About dialogs. Sheet tabs, the sketch editor,
  drawing/assembly/CAM/FEA panels and the parametric Chinese UI strings are
  still to come.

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
