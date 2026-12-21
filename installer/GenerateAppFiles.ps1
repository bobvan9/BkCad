# Generates the WiX fragment for the app files of the main feature.
#
# WiX's <Files> element creates one MSI component per file, and Windows
# Installer records two registry items for every component under
# HKLM\Software\Microsoft\Windows\CurrentVersion\Installer\UserData\...\Components.
# Grouping the files into one component per directory keeps the same files
# while cutting those registry entries from thousands to a few dozen.
#
# Usage: GenerateAppFiles.ps1 -PublishDir <dir> -Output <generated.wxs>
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$IconsDir = '',
    [Parameter(Mandatory = $true)][string]$Output
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrEmpty($IconsDir)) {
    $IconsDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'icons'
}

function Escape-Xml([string]$value) {
    return $value.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;').Replace('"', '&quot;')
}

function New-DeterministicGuid([string]$name) {
    # RFC 4122 name-based (version 5) UUID with a BkCad-specific namespace.
    $namespace = [Guid]'7A4B1F1E-6D64-4E8B-9A2C-2F0B2F6B9C3D'
    $ns = $namespace.ToByteArray()
    # Guid.ToByteArray() stores the first three fields little-endian; convert
    # to the big-endian byte order used by name-based UUID hashing.
    [byte[]]$nsOrdered = @($ns[3], $ns[2], $ns[1], $ns[0], $ns[5], $ns[4], $ns[7], $ns[6],
        $ns[8], $ns[9], $ns[10], $ns[11], $ns[12], $ns[13], $ns[14], $ns[15])
    [byte[]]$nameBytes = [Text.Encoding]::UTF8.GetBytes($name)
    [byte[]]$data = New-Object byte[] ($nsOrdered.Length + $nameBytes.Length)
    [Array]::Copy($nsOrdered, 0, $data, 0, $nsOrdered.Length)
    [Array]::Copy($nameBytes, 0, $data, $nsOrdered.Length, $nameBytes.Length)
    $sha1 = [Security.Cryptography.SHA1]::Create()
    try { [byte[]]$hash = $sha1.ComputeHash($data) } finally { $sha1.Dispose() }
    [byte[]]$bytes = New-Object byte[] 16
    [Array]::Copy($hash, 0, $bytes, 0, 16)
    $bytes[6] = [byte](($bytes[6] -band 0x0F) -bor 0x50)
    $bytes[8] = [byte](($bytes[8] -band 0x3F) -bor 0x80)
    $hex = ($bytes | ForEach-Object { $_.ToString('X2') }) -join ''
    return '{' + $hex.Substring(0, 8) + '-' + $hex.Substring(8, 4) + '-' + $hex.Substring(12, 4) +
        '-' + $hex.Substring(16, 4) + '-' + $hex.Substring(20, 12) + '}'
}

function New-FileEntry([string]$rel, [string]$full) {
    return New-Object psobject -Property @{ Rel = $rel; Full = $full }
}

function Sort-FileEntries($list) {
    $keys = [string[]]@($list | ForEach-Object { $_.Rel })
    $items = [object[]]@($list | ForEach-Object { $_ })
    [Array]::Sort($keys, $items, [System.StringComparer]::OrdinalIgnoreCase)
    $sorted = New-Object 'System.Collections.Generic.List[object]'
    foreach ($item in $items) { $sorted.Add($item) }
    return $sorted
}

$publishRoot = [System.IO.Path]::GetFullPath($PublishDir.TrimEnd('\', '/'))
if (-not (Test-Path -LiteralPath $publishRoot -PathType Container)) {
    throw "Publish directory not found: $publishRoot"
}
$iconsRoot = [System.IO.Path]::GetFullPath($IconsDir.TrimEnd('\', '/'))
if (-not (Test-Path -LiteralPath $iconsRoot -PathType Container)) {
    throw "Icons directory not found: $iconsRoot"
}
$Output = [System.IO.Path]::GetFullPath($Output)
$outputDir = [System.IO.Path]::GetDirectoryName($Output)
if (-not [string]::IsNullOrEmpty($outputDir) -and -not (Test-Path -LiteralPath $outputDir)) {
    [void](New-Item -ItemType Directory -Path $outputDir -Force)
}

# The engine folders are packaged separately and independently versioned; root
# engine files are leftovers of older publish layouts. Culture folders other
# than Simplified / Traditional Chinese are not shipped with the installer.
$excludedTopDirs = @('TunnelEngine', 'Remote', 'Update')
$excludedCultureDirs = @('cs', 'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'ru', 'tr')
$excludedRootPatterns = @(
    'BkCad.TunnelHost.*', 'BkCad.RemoteHost.*', 'BkCad.UpdateHost.*', 'tunnel.dll', 'wireguard.dll'
)

$groups = @{}
Get-ChildItem -LiteralPath $publishRoot -Recurse -File -ErrorAction Stop | ForEach-Object {
    $rel = $_.FullName.Substring($publishRoot.Length + 1).Replace('\', '/')
    $parts = $rel.Split('/')
    $top = $parts[0]
    if ($excludedTopDirs -contains $top) { return }
    if ($parts.Length -gt 1) {
        if ($excludedCultureDirs -contains $top) { return }
        if ($top -eq 'third-party' -and $parts.Length -gt 2 -and $parts[1] -eq 'wireguard') { return }
        $dir = ($parts[0..($parts.Length - 2)] -join '/')
    }
    else {
        $skip = $false
        foreach ($pattern in $excludedRootPatterns) {
            if ($rel -like $pattern) { $skip = $true; break }
        }
        if ($skip) { return }
        $dir = ''
    }
    if (-not $groups.ContainsKey($dir)) {
        $groups[$dir] = New-Object 'System.Collections.Generic.List[object]'
    }
    $groups[$dir].Add((New-FileEntry $rel $_.FullName))
}

$iconFiles = New-Object 'System.Collections.Generic.List[object]'
Get-ChildItem -LiteralPath $iconsRoot -Filter '*.ico' -File -ErrorAction Stop | ForEach-Object {
    $iconFiles.Add((New-FileEntry $_.Name $_.FullName))
}

$hasAppExe = $false
foreach ($dir in @($groups.Keys)) {
    $groups[$dir] = Sort-FileEntries $groups[$dir]
    if ($dir -eq '') {
        foreach ($file in $groups[$dir]) {
            if ($file.Rel -eq 'BkCad.App.exe') { $hasAppExe = $true }
        }
    }
}
if (-not $hasAppExe) { throw "BkCad.App.exe was not found in $publishRoot" }
$iconFiles = Sort-FileEntries $iconFiles

# Every directory that is an ancestor of a generated directory needs a
# <Directory> element; build the parent -> children map in sorted order.
$allDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($dir in $groups.Keys) {
    if ($dir -eq '') { continue }
    $segments = $dir.Split('/')
    for ($i = 1; $i -le $segments.Length; $i++) {
        [void]$allDirs.Add(($segments[0..($i - 1)] -join '/'))
    }
}
$dirList = [string[]]@($allDirs)
[Array]::Sort($dirList, [System.StringComparer]::OrdinalIgnoreCase)

$dirIds = @{}
$usedIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($dir in $dirList) {
    $base = 'D_' + ($dir -replace '[^A-Za-z0-9_]', '_')
    if ($base.Length -gt 50) {
        $sha1 = [Security.Cryptography.SHA1]::Create()
        try {
            [byte[]]$h = $sha1.ComputeHash([Text.Encoding]::UTF8.GetBytes($dir.ToLowerInvariant()))
        }
        finally { $sha1.Dispose() }
        $suffix = (($h[0..3]) | ForEach-Object { $_.ToString('X2') }) -join ''
        $base = $base.Substring(0, 40) + '_' + $suffix
    }
    $id = $base
    $n = 2
    while (-not $usedIds.Add($id)) {
        $id = $base + '_' + $n
        $n++
    }
    $dirIds[$dir] = $id
}

$children = @{}
foreach ($dir in $dirList) {
    $slash = $dir.LastIndexOf('/')
    if ($slash -lt 0) { $parent = ''; $segment = $dir }
    else { $parent = $dir.Substring(0, $slash); $segment = $dir.Substring($slash + 1) }
    if (-not $children.ContainsKey($parent)) {
        $children[$parent] = New-Object 'System.Collections.Generic.List[string]'
    }
    $children[$parent].Add($dir)
}

$componentIds = New-Object 'System.Collections.Generic.List[string]'
$script:lines = $null
$script:componentIndex = 0
$script:fileIndex = 0

function Add-Component([string]$dirKey, [string]$keyRel, $files, [int]$indent) {
    $pad = ' ' * $indent
    $script:componentIndex++
    $compId = 'AppDir' + $script:componentIndex.ToString('000')
    $guid = New-DeterministicGuid ('appfiles/' + $dirKey.ToLowerInvariant())
    $script:lines.Add($pad + '<Component Id="' + $compId + '" Guid="' + $guid + '">')
    $foundKey = $false
    foreach ($file in $files) {
        $script:fileIndex++
        $fileId = 'AppFile' + $script:fileIndex.ToString('0000')
        $source = Escape-Xml ([string]$file.Full)
        if ([string]::Equals([string]$file.Rel, $keyRel, [StringComparison]::OrdinalIgnoreCase)) {
            $script:lines.Add($pad + '  <File Id="' + $fileId + '" Source="' + $source + '" KeyPath="yes" />')
            $foundKey = $true
        }
        else {
            $script:lines.Add($pad + '  <File Id="' + $fileId + '" Source="' + $source + '" />')
        }
    }
    if (-not $foundKey) { throw "Key path file '$keyRel' not found in component $compId." }
    $script:lines.Add($pad + '</Component>')
    $componentIds.Add($compId)
}

function Write-Tree([string]$dir, [int]$indent) {
    $pad = ' ' * $indent
    if ($groups.ContainsKey($dir)) {
        $files = $groups[$dir]
        if ($dir -eq '') { Add-Component $dir 'BkCad.App.exe' $files $indent }
        else { Add-Component $dir ([string]$files[0].Rel) $files $indent }
    }
    if ($children.ContainsKey($dir)) {
        foreach ($child in $children[$dir]) {
            $slash = $child.LastIndexOf('/')
            $segment = if ($slash -lt 0) { $child } else { $child.Substring($slash + 1) }
            $script:lines.Add($pad + '<Directory Id="' + $dirIds[$child] + '" Name="' + (Escape-Xml $segment) + '">')
            Write-Tree $child ($indent + 2)
            $script:lines.Add($pad + '</Directory>')
        }
    }
}

$treeLines = New-Object 'System.Collections.Generic.List[string]'
$script:lines = $treeLines
Write-Tree '' 6

$iconLines = New-Object 'System.Collections.Generic.List[string]'
$script:lines = $iconLines
Add-Component 'icons' ([string]$iconFiles[0].Rel) $iconFiles 6

$out = New-Object 'System.Collections.Generic.List[string]'
$out.Add('<?xml version="1.0" encoding="utf-8"?>')
$out.Add('<!-- Generated by installer/GenerateAppFiles.ps1. Do not edit. -->')
$out.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$out.Add('  <Fragment>')
$out.Add('    <DirectoryRef Id="INSTALLFOLDER">')
foreach ($line in $treeLines) { $out.Add($line) }
$out.Add('    </DirectoryRef>')
$out.Add('    <DirectoryRef Id="IconsFolder">')
foreach ($line in $iconLines) { $out.Add($line) }
$out.Add('    </DirectoryRef>')
$out.Add('    <ComponentGroup Id="AppFiles">')
foreach ($id in $componentIds) { $out.Add('      <ComponentRef Id="' + $id + '" />') }
$out.Add('    </ComponentGroup>')
$out.Add('  </Fragment>')
$out.Add('</Wix>')

[System.IO.File]::WriteAllText($Output, ($out -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
Write-Output ("Generated " + $Output + ": " + $script:componentIndex + " components, " + $script:fileIndex + " files")
