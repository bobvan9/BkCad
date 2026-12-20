# Rebrands an extracted official RustDesk 1.5.5 Windows x64 runtime for BkCad.
# Usage: patch-runtime.ps1 -SourceDir <extracted rustdesk dir> -OutputDir <new dir> [-ZipPath <zip>]
param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [string]$ZipPath = ""
)

$ErrorActionPreference = "Stop"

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

if (-not (Test-Path -LiteralPath $SourceDir)) { throw "Source directory not found: $SourceDir" }
if (Test-Path -LiteralPath $OutputDir) { throw "Output directory already exists: $OutputDir" }

$src = (Resolve-Path -LiteralPath $SourceDir).Path
$exe = Join-Path $src "rustdesk.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "rustdesk.exe not found in $SourceDir" }

Copy-Item -LiteralPath $src -Destination $OutputDir -Recurse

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

Write-Host "librustdesk.dll: $n1 replacements"
Write-Host "data/app.so: $n2 replacements"
Write-Host "BkRemote.exe UTF-16LE: $countU replacements (ASCII pass: $n3)"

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
