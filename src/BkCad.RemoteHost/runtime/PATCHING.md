# BkRemote runtime (RustDesk 1.5.5, rebranded)

`BkRemoteRuntime.zip` is the Windows x64 RustDesk 1.5.5 runtime rebranded for
BkCad. RustDesk is licensed under the GNU Affero General Public License v3.0;
the full license text is in `AGPL-3.0.txt`. RustDesk's Flutter asset licenses
are included inside the runtime (`data/flutter_assets/License.txt` and
`NOTICES.Z`).

The runtime is used as the remote desktop host (`BkRemote.exe --server`, run by
the `BKRemoteHost` Windows service) and as the viewer client embedded in the
BkCad Remote workspace. Looking up the rebranded application name gives BkCad
its own configuration folders (`%APPDATA%\BkRemote`, service profile
`BkRemote`) and IPC namespace, so the official RustDesk installation on the
same computer is never read or modified.

## Upstream

- Project: https://github.com/rustdesk/rustdesk
- Release: `rustdesk-1.5.5-x86_64.exe`
- Upstream source tag: `v1.5.5` (https://github.com/rustdesk/rustdesk/tree/v1.5.5)
- Upstream binary SHA-256:
  `24102101febd3cecd44a31b015c36221bb21bd5369a580435252b43353888cd9`
- Patched archive SHA-256: see `BkRemoteRuntime.zip.sha256` (generated when the
  archive is rebuilt; the host also records the SHA-256 at install time).

## Modifications

`patch-runtime.ps1` applies the complete set of changes. Only three binary
files differ from upstream; every other file is byte-identical.

| File | Change |
| --- | --- |
| `rustdesk.exe` -> `BkRemote.exe` | UTF-16LE `RustDesk` replaced by `BkRemote` (4 occurrences), file renamed |
| `librustdesk.dll` | ASCII `RustDesk` replaced by `BkRemote` (1543 occurrences, same byte length) |
| `data/app.so` | ASCII `RustDesk` replaced by `BkRemote` (18 occurrences, same byte length) |

All replacements are the same length, so PE/ELF offsets, signatures of
unrelated data and file sizes are unchanged. Flutter asset PNG/ICO files and
printer-driver files that contain `RustDesk` in their names or data are left
untouched; they are not part of the application name, config path or IPC
names.

## Rebuilding the archive

1. Download the upstream release `rustdesk-1.5.5-x86_64.exe` and verify its
   SHA-256 against the value above.
2. Run it once on a Windows x64 machine; the portable runtime is extracted to
   `%LOCALAPPDATA%\rustdesk`. Copy that folder to a clean directory, for
   example `C:\temp\rustdesk-orig`.
3. From this directory run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File patch-runtime.ps1 `
       -SourceDir C:\temp\rustdesk-orig `
       -OutputDir C:\temp\bkremote-runtime `
       -ZipPath .\BkRemoteRuntime.zip
   ```

4. Verify that `C:\temp\bkremote-runtime\BkRemote.exe --version` prints
   `1.5.5` and that `BkRemoteRuntime.zip` contains 106 files.

## Affected upstream behavior

- Application name, config directory, IPC pipe names and window class titles
  all derive from the compiled `APP_NAME` constant, which is `BkRemote` after
  the replacement.
- The configuration folder for a LocalSystem process resolves to
  `C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\BkRemote\config`.
  The host service writes `BkRemote.toml` (permanent password, salt) and
  `BkRemote2.toml` (`[options]`) there before starting the server.
- Approval behavior is configured natively by RustDesk options:
  `approve-mode = 'both'`, `verification-method = 'use-permanent-password'`,
  `allow-hide-cm = 'N'`, `disable-change-id = 'Y'`,
  `disable-change-permanent-password = 'Y'`. Connections with the permanent
  password are accepted directly; connections without a password always show
  RustDesk's own accept/decline dialog on the target computer.
