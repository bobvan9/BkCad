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
  headless test suite (570 tests) passing.
- Format support: native JSON (`.bkcad`), DXF read/write; DWG via ACadSharp.
- App shell: canvas + command line + context menu working; dialogs,
  persistence/session recovery, blocks palette, properties panel, and
  plot/export (PDF/SVG/raster) are the remaining feature work.

## License

GNU Affero General Public License v3.0 (`AGPL-3.0-only`). See `LICENSE`.
