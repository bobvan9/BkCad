@echo off
setlocal EnableExtensions

set "BK_SELF=%~f0"

fltmc >nul 2>&1
if errorlevel 1 (
    echo Requesting administrator privileges...
    set "BK_ELEVATE_ARGS=%*"
    powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$a = $env:BK_ELEVATE_ARGS; if ($a) { Start-Process -FilePath $env:BK_SELF -Verb RunAs -ArgumentList $a } else { Start-Process -FilePath $env:BK_SELF -Verb RunAs }"
    if errorlevel 1 (
        echo Could not start an elevated process. Right-click this file and choose "Run as administrator".
        pause
    )
    exit /b
)

set "BK_WHATIF=0"
set "BK_REMOVEDATA=0"
set "BK_NOPAUSE=0"
for %%A in (%*) do (
    if /i "%%~A"=="-WhatIf" set "BK_WHATIF=1"
    if /i "%%~A"=="-RemoveData" set "BK_REMOVEDATA=1"
    if /i "%%~A"=="-NoPause" set "BK_NOPAUSE=1"
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$text = [IO.File]::ReadAllText($env:BK_SELF); $marker = '#===BKCAD-PAYLOAD==='; $i = $text.LastIndexOf($marker, [StringComparison]::Ordinal); if ($i -lt 0) { throw 'BkCad payload marker not found.' }; $sb = [ScriptBlock]::Create($text.Substring($i)); $p = @{}; if ($env:BK_WHATIF -eq '1') { $p['WhatIf'] = $true }; if ($env:BK_REMOVEDATA -eq '1') { $p['RemoveData'] = $true }; & $sb @p"
set "BK_RC=%ERRORLEVEL%"

echo.
if not "%BK_RC%"=="0" (
    echo Tunnel removal finished with error code %BK_RC%.
) else (
    echo Tunnel removal completed.
)
if not "%BK_NOPAUSE%"=="1" pause
exit /b %BK_RC%

#===BKCAD-PAYLOAD===
<#
.SYNOPSIS
Removes the built-in BkCad WireGuard tunnel and remote assistance components from this computer.

.DESCRIPTION
This script removes all tunnel-related BkCad components while keeping the main BkCad application:
- For each installed BkCad product, removes the MSI features TunnelEngine and Remote with a silent
  maintenance uninstall. Removing the MSI features is important: it records both features as
  unselected, so later upgrades and silent auto-updates will not install them again.
- Cleans up leftover services (BKTunnelManager, BkCadTunnelManager, BKTunnel$*, BkCad-owned
  WireGuardTunnel$*, BKRemoteHost), install files, and version markers left by an old or broken
  installation.
- Tunnel and remote configuration files are kept by default. Use -RemoveData to delete them too.

Use -WhatIf to preview all planned changes without modifying anything.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\Remove-BkCadTunnel.ps1 -WhatIf

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\Remove-BkCadTunnel.ps1

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\Remove-BkCadTunnel.ps1 -RemoveData
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'

$upgradeCode = '{D02FB6B8-D84F-46C7-854C-0C12D0B84506}'
$logDir = Join-Path $env:TEMP 'BkCad-TunnelRemoval'
$defaultInstallDir = Join-Path $env:ProgramFiles 'BkCad'
$targetFeatures = @('TunnelEngine', 'Remote')
$legacyRootFiles = @('tunnel.dll', 'wireguard.dll')
$script:Failures = New-Object System.Collections.Generic.List[string]
$script:Hklm64 = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine,
    [Microsoft.Win32.RegistryView]::Registry64)

function Add-Failure {
    param([string]$Message)
    Write-Warning $Message
    $script:Failures.Add($Message)
}

function Remove-BkService {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$Name)
    $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $svc) { return }
    Write-Host "Leftover service: $Name"
    if (-not $PSCmdlet.ShouldProcess($Name, 'Stop and delete service')) { return }
    try {
        $stopped = [System.ServiceProcess.ServiceControllerStatus]::Stopped
        if ($svc.Status -ne $stopped) {
            & sc.exe stop $Name | Out-Null
            for ($i = 0; $i -lt 50; $i++) {
                Start-Sleep -Milliseconds 200
                $current = Get-Service -Name $Name -ErrorAction SilentlyContinue
                if ($null -eq $current -or $current.Status -eq $stopped) { break }
            }
        }
        & sc.exe delete $Name | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Add-Failure "Could not delete service $Name (sc.exe exit $LASTEXITCODE)."
            return
        }
        for ($i = 0; $i -lt 25; $i++) {
            if ($null -eq (Get-Service -Name $Name -ErrorAction SilentlyContinue)) { break }
            Start-Sleep -Milliseconds 200
        }
        if ($null -ne (Get-Service -Name $Name -ErrorAction SilentlyContinue)) {
            Add-Failure "Service $Name still exists after sc.exe delete."
            return
        }
        Write-Host "Deleted service: $Name"
    } catch {
        Add-Failure "Could not remove service ${Name}: $($_.Exception.Message)"
    }
}

function Remove-BkPath {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [string]$Path,
        [string]$Label
    )
    $isDir = $false
    try {
        $isDir = Test-Path -LiteralPath $Path -PathType Container -ErrorAction Stop
        if (-not $isDir -and -not (Test-Path -LiteralPath $Path -ErrorAction Stop)) { return }
    } catch {
        Add-Failure "Could not inspect ${Path}: $($_.Exception.Message)"
        return
    }
    if ($isDir) { Write-Host "Leftover directory: $Path" }
    else { Write-Host "Leftover file: $Path" }
    if (-not $PSCmdlet.ShouldProcess($Path, "Delete $Label")) { return }
    try {
        if ($isDir) { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop }
        else { Remove-Item -LiteralPath $Path -Force -ErrorAction Stop }
        Write-Host "Deleted: $Path"
    } catch {
        Add-Failure "Could not delete ${Path}: $($_.Exception.Message)"
    }
}

function Get-BkRegValue {
    param([string]$Name)
    $key = $script:Hklm64.OpenSubKey('Software\BkCad')
    if ($null -eq $key) { return $null }
    try { return $key.GetValue($Name, $null) } finally { $key.Close() }
}

function Remove-BkRegValue {
    param([string]$Name)
    $key = $script:Hklm64.OpenSubKey('Software\BkCad', $true)
    if ($null -eq $key) { return $false }
    try {
        if ($null -eq $key.GetValue($Name, $null)) { return $false }
        $key.DeleteValue($Name, $false)
        return $true
    } finally {
        $key.Close()
    }
}

function Get-ServiceImagePath {
    param([string]$Name)
    $key = $script:Hklm64.OpenSubKey("SYSTEM\CurrentControlSet\Services\$Name")
    if ($null -eq $key) { return $null }
    try {
        $value = $key.GetValue('ImagePath', $null)
        if ($null -eq $value) { return $null }
        return [string]$value
    } finally {
        $key.Close()
    }
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$relatedProducts = @($installer.RelatedProducts($upgradeCode))
$products = New-Object System.Collections.Generic.List[string]
foreach ($product in $relatedProducts) {
    if ($product) { $products.Add([string]$product) }
}
if ($products.Count -eq 0) {
    Write-Host 'No installed BkCad product was found. Checking for leftover tunnel components...'
}

foreach ($product in $products) {
    $featuresToRemove = New-Object System.Collections.Generic.List[string]
    foreach ($feature in $targetFeatures) {
        $state = $null
        try {
            $state = [int]$installer.FeatureState($product, $feature)
        } catch {
            Write-Warning "Could not read feature $feature for product ${product}: $($_.Exception.Message)"
            continue
        }
        Write-Host "Found BkCad product $product, feature $feature state=$state"
        if ($state -ne 2 -and $state -ne -1) { $featuresToRemove.Add($feature) }
    }
    if ($featuresToRemove.Count -eq 0) {
        Write-Host "Features $($targetFeatures -join ', ') are already absent for $product."
        continue
    }

    $featureList = $featuresToRemove -join ','
    if (-not $PSCmdlet.ShouldProcess("BkCad product $product", "Remove MSI features $featureList")) { continue }
    try {
        New-Item -ItemType Directory -Path $logDir -Force | Out-Null
        $logPath = Join-Path $logDir ("msiexec-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmssfff'))
        $msiexec = Join-Path $env:SystemRoot 'System32\msiexec.exe'
        $arguments = '/i "{0}" REMOVE={1} /qn /norestart /l*v "{2}"' -f $product, $featureList, $logPath
        $process = Start-Process -FilePath $msiexec -ArgumentList $arguments -Wait -PassThru
        if (@(0, 1641, 3010) -contains $process.ExitCode) {
            Write-Host "MSI feature removal finished (exit $($process.ExitCode)). Log: $logPath"
        } else {
            Add-Failure "msiexec exited with code $($process.ExitCode) for $product; see $logPath"
        }

        $stillPresent = @()
        foreach ($feature in $featuresToRemove) {
            try {
                $newState = [int]$installer.FeatureState($product, $feature)
                if ($newState -ne 2 -and $newState -ne -1) { $stillPresent += "$feature=$newState" }
            } catch {}
        }
        if ($stillPresent.Count -gt 0) {
            Add-Failure "MSI still reports feature(s) installed for ${product}: $($stillPresent -join ', ')"
        }
    } catch {
        Add-Failure "Could not remove MSI features for ${product}: $($_.Exception.Message)"
    }
}

$allServices = @(Get-Service -ErrorAction SilentlyContinue)
$tunnelServices = New-Object System.Collections.Generic.List[string]
foreach ($svc in $allServices) {
    $name = $svc.Name
    if ($name -like 'BKTunnel$*') {
        $tunnelServices.Add($name)
        continue
    }
    if ($name -like 'WireGuardTunnel$*') {
        $imagePath = Get-ServiceImagePath -Name $name
        if ($imagePath -and ($imagePath -match '(?i)BkCad\.TunnelHost|\\TunnelEngine\\')) {
            $tunnelServices.Add($name)
        }
    }
}

$serviceOrder = New-Object System.Collections.Generic.List[string]
$serviceOrder.Add('BKRemoteHost')
foreach ($name in $tunnelServices) { $serviceOrder.Add($name) }
$serviceOrder.Add('BkCadTunnelManager')
$serviceOrder.Add('BKTunnelManager')
$seenServices = @{}
foreach ($name in $serviceOrder) {
    if ($seenServices.ContainsKey($name)) { continue }
    $seenServices[$name] = $true
    Remove-BkService -Name $name -WhatIf:$WhatIfPreference
}

$installDirs = New-Object System.Collections.Generic.List[string]
$installDirValue = Get-BkRegValue -Name 'InstallDir'
if ($installDirValue) {
    $installDirValue = ([string]$installDirValue).Trim().TrimEnd('\')
    if ($installDirValue) { $installDirs.Add($installDirValue) }
}
if (Test-Path -LiteralPath $defaultInstallDir) {
    $installDirs.Add($defaultInstallDir.TrimEnd('\'))
}

$seenDirs = @{}
foreach ($dir in $installDirs) {
    if ($seenDirs.ContainsKey($dir)) { continue }
    $seenDirs[$dir] = $true
    if (-not (Test-Path -LiteralPath $dir)) { continue }
    foreach ($sub in @('TunnelEngine', 'Remote', 'third-party\wireguard')) {
        Remove-BkPath -Path (Join-Path $dir $sub) -Label 'BkCad tunnel/remote files' -WhatIf:$WhatIfPreference
    }
    foreach ($pattern in @('BkCad.TunnelHost.*', 'BkCad.RemoteHost.*')) {
        $files = @(Get-ChildItem -LiteralPath $dir -Filter $pattern -File -ErrorAction SilentlyContinue)
        foreach ($file in $files) {
            Remove-BkPath -Path $file.FullName -Label 'legacy tunnel/remote file' -WhatIf:$WhatIfPreference
        }
    }
    foreach ($name in $legacyRootFiles) {
        Remove-BkPath -Path (Join-Path $dir $name) -Label 'legacy tunnel/remote file' -WhatIf:$WhatIfPreference
    }
}

foreach ($valueName in @('TunnelEngineVersion', 'RemoteEngineVersion')) {
    $current = Get-BkRegValue -Name $valueName
    if ($null -eq $current) { continue }
    Write-Host "Leftover registry value: HKLM\SOFTWARE\BkCad\$valueName"
    if (-not $PSCmdlet.ShouldProcess("HKLM\SOFTWARE\BkCad\$valueName", 'Delete registry value')) { continue }
    try {
        if (Remove-BkRegValue -Name $valueName) {
            Write-Host "Deleted registry value: $valueName"
        }
    } catch {
        Add-Failure "Could not delete registry value ${valueName}: $($_.Exception.Message)"
    }
}

if ($RemoveData) {
    $dataPaths = @(
        (Join-Path $env:ProgramData 'BkCad\WireGuard'),
        (Join-Path $env:ProgramData 'BkCad\Remote'),
        (Join-Path $env:SystemRoot 'ServiceProfiles\LocalService\AppData\Roaming\BkRemote')
    )
    foreach ($path in $dataPaths) {
        Remove-BkPath -Path $path -Label 'BkCad tunnel/remote data' -WhatIf:$WhatIfPreference
    }
} else {
    Write-Host 'Tunnel and remote configuration data was kept. Run with -RemoveData to delete it as well.'
}

$script:Hklm64.Close()

if ($script:Failures.Count -gt 0) {
    Write-Warning "BkCad tunnel removal finished with $($script:Failures.Count) issue(s)."
    foreach ($failure in $script:Failures) { Write-Warning " - $failure" }
    exit 1
}
Write-Host 'Done. BkCad tunnel and remote components are not installed.'
exit 0
