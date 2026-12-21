# Rebrands an extracted official RustDesk 1.5.5 Windows x64 runtime for BkCad.
# Usage: patch-runtime.ps1 -SourceDir <extracted rustdesk dir> -OutputDir <new dir> [-ZipPath <zip>] [-OpenSsl openssl]
param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [string]$ZipPath = "",
    [string]$OpenSsl = "openssl"
)

$ErrorActionPreference = "Stop"

$oldCustomKey = "5Qbwsde3unUcJBtrx9ZkvUmwFNoExHzpryHuPUdqlWM="
$customPayload = @'
{
  "app-name": "BkRemote",
  "disable-settings": "Y",
  "disable-account": "Y",
  "disable-ab": "Y",
  "override-settings": {
    "hide-tray": "Y",
    "hide-stop-service": "Y",
    "hide-help-cards": "Y",
    "hide-powered-by-me": "Y",
    "hide-username-on-card": "Y",
    "remove-preset-password-warning": "Y",
    "hide-general-settings": "Y",
    "hide-security-settings": "Y",
    "hide-network-settings": "Y",
    "hide-server-settings": "Y",
    "hide-proxy-settings": "Y",
    "hide-websocket-settings": "Y",
    "hide-remote-printer-settings": "Y",
    "hide-account-password-login": "Y",
    "hide-view-camera-menu": "Y",
    "hide-terminal-menu": "Y",
    "hide-tcp-tunneling-menu": "Y",
    "hide-toolbar-view-camera": "Y",
    "hide-toolbar-terminal": "Y",
    "hide-toolbar-tcp-tunneling": "Y",
    "hide-toolbar-voice-call": "Y",
    "hide-toolbar-os-password": "Y",
    "hide-toolbar-send-clipboard-keystrokes": "Y",
    "hide-toolbar-switch-sides": "Y",
    "hide-toolbar-screenshot": "Y",
    "hide-toolbar-keyboard-settings": "Y",
    "hide-recording-button": "Y",
    "hide-elevate-button-in-accept-window": "Y",
    "disable-discovery-panel": "Y",
    "disable-group-panel": "Y",
    "hideAbTagsPanel": "Y",
    "peer-tab-visible": "[true,true,false,false,false]",
    "disable-floating-window": "Y",
    "enable-confirm-closing-tabs": "N",
    "allow-auto-update": "N",
    "enable-lan-discovery": "N",
    "allow-remote-config-modification": "N",
    "enable-perm-change-in-accept-window": "N",
    "view-style": "adaptive",
    "scroll-style": "scrollbar",
    "disable-audio": "Y",
    "enable-keyboard": "Y",
    "enable-clipboard": "Y",
    "enable-file-transfer": "Y",
    "enable-file-copy-paste": "Y",
    "enable-block-input": "Y",
    "enable-remote-restart": "Y",
    "enable-audio": "N",
    "enable-camera": "N",
    "enable-terminal": "N",
    "enable-tunnel": "N",
    "enable-remote-printer": "N",
    "enable-record-session": "N",
    "enable-privacy-mode": "N"
  }
}
'@

function Replace-SameLength([string]$Path, [string]$Old, [string]$New) {
    if ($Old.Length -ne $New.Length) { throw "replacement length mismatch" }
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $oldBytes = [System.Text.Encoding]::UTF8.GetBytes($Old)
    $newBytes = [System.Text.Encoding]::UTF8.GetBytes($New)
    $count = 0
    for ($i = 0; $i -le $bytes.Length - $oldBytes.Length; $i++) {
        $match = $true
        for ($j = 0; $j -lt $oldBytes.Length; $j++) {
            if ($bytes[$i + $j] -ne $oldBytes[$j]) { $match = $false; break }
        }
        if ($match) {
            for ($j = 0; $j -lt $newBytes.Length; $j++) { $bytes[$i + $j] = $newBytes[$j] }
            $count++
            $i += $oldBytes.Length - 1
        }
    }
    [System.IO.File]::WriteAllBytes($Path, $bytes)
    return $count
}

function Invoke-OpenSsl([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "openssl $($Arguments[0]) failed with exit code $LASTEXITCODE" }
}

function New-SignedCustomClient([string]$OutputDir, [string]$OpenSslExe) {
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ("bkremote-custom-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        $priv = Join-Path $work "custom_ed25519.pem"
        $pubDer = Join-Path $work "custom_public.der"
        $payloadPath = Join-Path $work "custom_payload.json"
        $sigPath = Join-Path $work "custom_payload.sig"
        $payloadBytes = [System.Text.Encoding]::UTF8.GetBytes($customPayload)
        [System.IO.File]::WriteAllBytes($payloadPath, $payloadBytes)
        Invoke-OpenSsl $OpenSslExe @("genpkey", "-algorithm", "ed25519", "-out", $priv)
        Invoke-OpenSsl $OpenSslExe @("pkey", "-in", $priv, "-pubout", "-outform", "DER", "-out", $pubDer)
        $der = [System.IO.File]::ReadAllBytes($pubDer)
        if ($der.Length -lt 32) { throw "unexpected Ed25519 public key encoding" }
        [byte[]]$pubRaw = New-Object byte[] 32
        [Array]::Copy($der, $der.Length - 32, $pubRaw, 0, 32)
        $pubBase64 = [Convert]::ToBase64String($pubRaw)
        if ($pubBase64.Length -ne $oldCustomKey.Length) { throw "unexpected custom public key length" }
        Invoke-OpenSsl $OpenSslExe @("pkeyutl", "-sign", "-inkey", $priv, "-rawin", "-in", $payloadPath, "-out", $sigPath)
        $sig = [System.IO.File]::ReadAllBytes($sigPath)
        if ($sig.Length -ne 64) { throw "unexpected Ed25519 signature length: $($sig.Length)" }
        [byte[]]$signed = New-Object byte[] (64 + $payloadBytes.Length)
        [Array]::Copy($sig, 0, $signed, 0, 64)
        [Array]::Copy($payloadBytes, 0, $signed, 64, $payloadBytes.Length)
        [System.IO.File]::WriteAllText(
            (Join-Path $OutputDir "custom.txt"),
            [Convert]::ToBase64String($signed),
            [System.Text.Encoding]::ASCII)
        return $pubBase64
    }
    finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Set-CustomClientPublicKey([string]$Path, [string]$NewKey) {
    if ($NewKey.Length -ne $oldCustomKey.Length) { throw "custom public key length mismatch" }
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $latin1 = [System.Text.Encoding]::GetEncoding(28591)
    $text = $latin1.GetString($bytes)
    $needle = $oldCustomKey + "app-name"
    $index = $text.IndexOf($needle, [System.StringComparison]::Ordinal)
    if ($index -lt 0) { throw "custom client public key pattern not found in $Path" }
    if ($text.IndexOf($needle, $index + 1, [System.StringComparison]::Ordinal) -ge 0) {
        throw "custom client public key pattern is not unique in $Path"
    }
    $newBytes = [System.Text.Encoding]::ASCII.GetBytes($NewKey)
    [Array]::Copy($newBytes, 0, $bytes, $index, $newBytes.Length)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

if (-not (Test-Path -LiteralPath $SourceDir)) { throw "Source directory not found: $SourceDir" }
if (Test-Path -LiteralPath $OutputDir) { throw "Output directory already exists: $OutputDir" }
$opensslCmd = Get-Command $OpenSsl -ErrorAction SilentlyContinue
if (-not $opensslCmd) { throw "OpenSSL 3.x (with Ed25519 support) is required to sign custom.txt." }
$opensslExe = $opensslCmd.Source

$src = (Resolve-Path -LiteralPath $SourceDir).Path
$exe = Join-Path $src "rustdesk.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "rustdesk.exe not found in $SourceDir" }

Copy-Item -LiteralPath $src -Destination $OutputDir -Recurse

# Remote printing is disabled in BkCad, and printer_driver_adapter.dll exits the
# host process with code 3 shortly after startup when its init fails for the
# rebranded app name. Removing the adapter lets printer_service log a warning
# and continue without a remote printer.
$printerAdapter = Join-Path $OutputDir "printer_driver_adapter.dll"
if (Test-Path -LiteralPath $printerAdapter) {
    Remove-Item -LiteralPath $printerAdapter -Force
    Write-Host "removed printer_driver_adapter.dll"
}
$printerDrivers = Join-Path $OutputDir "drivers\RustDeskPrinterDriver"
if (Test-Path -LiteralPath $printerDrivers) {
    Remove-Item -LiteralPath $printerDrivers -Recurse -Force
    Write-Host "removed drivers\RustDeskPrinterDriver"
}
$driversDir = Join-Path $OutputDir "drivers"
if ((Test-Path -LiteralPath $driversDir) -and -not (Get-ChildItem -LiteralPath $driversDir -Force)) {
    Remove-Item -LiteralPath $driversDir -Force
}

$dll = Join-Path $OutputDir "librustdesk.dll"
$so = Join-Path $OutputDir "data\app.so"
$n1 = Replace-SameLength $dll "RustDesk" "BkRemote"
$n2 = Replace-SameLength $so "RustDesk" "BkRemote"

$exeOut = Join-Path $OutputDir "BkRemote.exe"
Rename-Item -LiteralPath (Join-Path $OutputDir "rustdesk.exe") -NewName "BkRemote.exe"
$n3 = Replace-SameLength $exeOut "RustDesk" "BkRemote"   # ASCII pass (none expected)
# UTF-16LE pass for the executable: build the same-length UTF-16LE bytes.
$bytes = [System.IO.File]::ReadAllBytes($exeOut)
$oldU = [System.Text.Encoding]::Unicode.GetBytes("RustDesk")
$newU = [System.Text.Encoding]::Unicode.GetBytes("BkRemote")
$countU = 0
for ($i = 0; $i -le $bytes.Length - $oldU.Length; $i++) {
    $match = $true
    for ($j = 0; $j -lt $oldU.Length; $j++) {
        if ($bytes[$i + $j] -ne $oldU[$j]) { $match = $false; break }
    }
    if ($match) {
        for ($j = 0; $j -lt $newU.Length; $j++) { $bytes[$i + $j] = $newU[$j] }
        $countU++
        $i += $oldU.Length - 1
    }
}
[System.IO.File]::WriteAllBytes($exeOut, $bytes)

$newCustomKey = New-SignedCustomClient -OutputDir $OutputDir -OpenSslExe $opensslExe
Set-CustomClientPublicKey -Path $dll -NewKey $newCustomKey

Write-Host "librustdesk.dll: $n1 replacements, custom client key patched"
Write-Host "data/app.so: $n2 replacements"
Write-Host "BkRemote.exe UTF-16LE: $countU replacements (ASCII pass: $n3)"
Write-Host "custom.txt: signed custom client settings written"

if ($ZipPath -ne "") {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipFull = [System.IO.Path]::GetFullPath($ZipPath)
    if (Test-Path -LiteralPath $zipFull) { Remove-Item -LiteralPath $zipFull -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        (Resolve-Path -LiteralPath $OutputDir).Path, $zipFull,
        [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $hash = (Get-FileHash -LiteralPath $zipFull -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath ($zipFull + ".sha256") -Value ($hash + "  " + [System.IO.Path]::GetFileName($zipFull)) -Encoding Ascii
    Write-Host "Wrote $zipFull ($hash)"
}
