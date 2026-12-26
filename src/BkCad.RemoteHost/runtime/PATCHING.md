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
- Upstream source tag: `1.5.5` (https://github.com/rustdesk/rustdesk/tree/1.5.5)
- Upstream binary SHA-256:
  `24102101febd3cecd44a31b015c36221bb21bd5369a580435252b43353888cd9`
- Patched archive SHA-256: see `BkRemoteRuntime.zip.sha256` (generated when the
  archive is rebuilt; the host also records the SHA-256 at install time).

## Modifications

`patch-runtime.ps1` applies the complete set of changes. Three upstream binary
files differ from upstream, one file is added, and the remote-printer
components are removed; every other file is byte-identical. The script requires
OpenSSL 3.x (for Ed25519 key generation and signing) on `PATH` or passed with
`-OpenSsl`.

| File | Change |
| --- | --- |
| `rustdesk.exe` -> `BkRemote.exe` | UTF-16LE `RustDesk` replaced by `BkRemote` (4 occurrences), file renamed |
| `librustdesk.dll` | ASCII `RustDesk` replaced by `BkRemote` (1543 occurrences, same byte length); the unique `app-name` custom-client signing key replaced by a newly generated BkCad Ed25519 public key (44 characters, same byte length) |
| `data/app.so` | ASCII `RustDesk` replaced by `BkRemote` (18 occurrences, same byte length) |
| `custom.txt` (added) | Base64 Ed25519-signed custom-client settings, signed with the private key matching the public key embedded in `librustdesk.dll` |
| `printer_driver_adapter.dll` (removed) | Remote printing is disabled in BkCad (`enable-remote-printer = 'N'`, `hide-remote-printer-settings = 'Y'`). The adapter's background thread calls `ExitProcess(3)` shortly after startup when its init fails for the rebranded app name, killing the host server; without the DLL RustDesk's `printer_service` logs a warning and continues. |
| `drivers/RustDeskPrinterDriver/*` (removed) | Printer-driver payload for the removed remote-printer adapter. |

All replacements are the same length, so PE/ELF offsets, signatures of
unrelated data and file sizes are unchanged. Flutter asset PNG/ICO files that
contain `RustDesk` in their names or data are left untouched; they are not part
of the application name, config path or IPC names.

`custom.txt` is loaded from next to `BkRemote.exe` by RustDesk's signed custom
client loader (`read_custom_client`). RustDesk removes `app-name`,
`default-settings` and `override-settings` from the payload; the remaining
top-level strings are hard settings and the overrides map onto the display,
local, server and built-in option stores. The private signing key is generated
only for the build and discarded; each rebuild of this archive generates a
fresh matching pair and signs a new `custom.txt`.

Current payload (`$customPayload` in `patch-runtime.ps1`):

- Hard settings: `disable-settings = 'Y'`, `disable-account = 'Y'`,
  `disable-ab = 'Y'`.
- Chrome and host UI: `hide-tray`, `hide-stop-service`, `hide-help-cards`,
  `hide-powered-by-me`, `hide-username-on-card`,
  `remove-preset-password-warning`; all host settings pages
  (`hide-general-settings`, `hide-security-settings`,
  `hide-network-settings`, `hide-server-settings`, `hide-proxy-settings`,
  `hide-websocket-settings`, `hide-remote-printer-settings`,
  `hide-account-password-login`).
- Toolbar and remote-control extras hidden: camera, terminal, TCP tunnelling,
  voice call (leaves plain text chat), OS password, send-clipboard-keystrokes,
  switch sides, screenshot, keyboard settings, recording button, elevate
  button in the accept window, plus `disable-floating-window`.
- Home peer list: `disable-discovery-panel = 'Y'`,
  `disable-group-panel = 'Y'`, `hideAbTagsPanel = 'Y'`,
  `peer-tab-visible = '[true,true,false,false,false]'` (Recent and Favorites
  only), `enable-confirm-closing-tabs = 'N'`.
- Policy: `allow-auto-update = 'N'`, `enable-lan-discovery = 'N'`,
  `allow-remote-config-modification = 'N'`,
  `enable-perm-change-in-accept-window = 'N'`.
- Viewer style defaults in `custom.txt`: `view-style = 'adaptive'`,
  `scroll-style = 'scrollbar'`, `disable-audio = 'Y'`.
- Default connection permissions: `enable-keyboard`, `enable-clipboard`,
  `enable-file-transfer`, `enable-file-copy-paste`, `enable-block-input`,
  `enable-remote-restart` are `'Y'`; `enable-audio`, `enable-camera`,
  `enable-terminal`, `enable-tunnel`, `enable-remote-printer`,
  `enable-record-session`, `enable-privacy-mode` are `'N'`.

Audio return is off: the host refuses audio capture because the server reads
the overridden `enable-audio = 'N'` permission, and the viewer starts muted
(see `BkRemoteConfig.ApplyViewerConfig` below). File transfer stays enabled.

Entries that RustDesk 1.5.5 does not expose a custom-client option for remain
visible (accepted for the standard trim): the text chat toolbar button, the
"Request Elevation" menu item, and the home ID-card settings button.

The controlled computer gets no tray icon and no general client UI: when a
connection arrives, the server process spawns `BkRemote.exe --tray`, which now
exits immediately because `hide-tray` is set. The host service also runs
`BkCad.RemoteHost.exe --cm-guard` in the active user session: it hides
RustDesk's connection-manager window (`--cm`) and removes its taskbar entry
when no approval is pending, and shows it top-right only while a passwordless
connection is waiting for Accept/Cancel. The approval buttons remain available
for requests without the permanent password, as described below.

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
   `1.5.5` and that `BkRemoteRuntime.zip` contains 100 files.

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
  RustDesk's own accept/decline dialog on the target computer. The host
  service's CM guard (`BkCad.RemoteHost.exe --cm-guard`) tails the current CM
  log under the user profile to detect pending login requests and uses Win32
  calls to hide the `--cm` window and remove its taskbar item when no approval
  is pending, showing it only for pending requests; the host options stay
  `allow-hide-cm = 'N'` because RustDesk's `hide_cm` mode would also hide the
  Accept/Cancel prompt.
- The host tray is disabled by the signed `custom.txt` override
  (`hide-tray = 'Y'`, `hide-stop-service = 'Y'`), so an incoming connection
  does not leave a BkRemote/RustDesk icon or client window on the controlled
  computer.
- Audio return is disabled on both sides (`enable-audio = 'N'` on the host and
  `disable_audio` on the viewer); file transfer, clipboard and input control
  remain enabled.
- Remote printing is removed: `printer_driver_adapter.dll` and
  `drivers/RustDeskPrinterDriver/*` are not shipped, so the host server starts
  without registering or exposing a remote printer.
- The viewer writes `view_style = 'adaptive'`, `scroll_style = 'scrollbar'`
  and `disable_audio = 'Y'` to `BkRemote_default.toml`, and the same style
  values plus a top-level `disable_audio = true` boolean (RustDesk's
  `PeerConfig` deserializes a quoted value as `false`) to existing
  `peers\<id>.toml` files before each connection. Because `PeerConfig`
  defaults read `BkRemote_default.toml` directly and bypass `custom.txt`
  overrides, these files are required for the viewer to start muted. A
  non-maximized viewer window fits the remote desktop instead of overflowing
  and scrolling the remote desktop when the mouse moves near the edges. The
  same view/scroll defaults are also set in `custom.txt` for new peer profiles.
