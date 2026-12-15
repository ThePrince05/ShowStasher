<#
.SYNOPSIS
    Builds ShowStasher.Viewer (Release) and creates shortcuts for it:
    Desktop, Start Menu, and an attempt to pin it to the Windows taskbar.

.DESCRIPTION
    The shortcut targets the stable Release output path, so rebuilding the
    Viewer in Visual Studio (Debug or Release) keeps the shortcuts working;
    re-running this script after moving the repo re-points them.

    Taskbar pinning on Windows 11: the script first tries the shell's
    "Pin to taskbar" verb on the Desktop shortcut, and also drops the .lnk
    into the User Pinned\Taskbar folder. If neither takes effect on your
    Windows build, right-click the Desktop/Start-menu shortcut and choose
    "Pin to taskbar" once - the icon itself comes from the exe (embedded
    ApplicationIcon), so it will show correctly either way.

.PARAMETER SkipBuild
    Skip the Release build step (use the existing exe).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\pin-viewer-taskbar.ps1
#>
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$project  = Join-Path $repoRoot 'ShowStasher.Viewer\ShowStasher.Viewer.csproj'
$exeDir   = Join-Path $repoRoot 'ShowStasher.Viewer\bin\Release\net8.0-windows10.0.17763.0'
$exe      = Join-Path $exeDir 'ShowStasher.Viewer.exe'
$name     = 'ShowStasher Viewer'

if (-not $SkipBuild) {
    Write-Host "Building ShowStasher.Viewer (Release)..."
    dotnet build $project -c Release --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Release build failed (exit $LASTEXITCODE)." }
}

if (-not (Test-Path $exe)) { throw "Viewer exe not found at $exe (build first)." }
Write-Host "Target exe: $exe"

$shell = New-Object -ComObject WScript.Shell

function New-ViewerShortcut([string]$path) {
    $dir = Split-Path $path -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath       = $exe
    $lnk.WorkingDirectory = $exeDir
    $lnk.IconLocation     = "$exe,0"   # embedded app icon (ApplicationIcon)
    $lnk.Description      = 'ShowStasher Viewer - Netflix-style library browser for E: (Mr Legend)'
    $lnk.Save()
    Write-Host "Created: $path"
    return $path
}

$desktopLnk  = New-ViewerShortcut (Join-Path ([Environment]::GetFolderPath('Desktop')) "$name.lnk")
$startLnk    = New-ViewerShortcut (Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk")
$taskbarDir  = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\Taskbar'
$taskbarLnk  = New-ViewerShortcut (Join-Path $taskbarDir "$name.lnk")

# Try the shell verbs. Windows 10 exposes 'Pin to taskbar'; current Windows 11
# builds removed it for shortcuts (only 'Pin to Start' remains), where the
# supported one-time flow is: launch the app, right-click its taskbar icon,
# choose 'Pin to taskbar'. We do what we can programmatically and say so.
$pinned = $false
$pinnedToStart = $false
try {
    $shellApp = New-Object -ComObject Shell.Application
    $desktopFolder = $shellApp.NameSpace([Environment]::GetFolderPath('Desktop'))
    $item = $desktopFolder.ParseName("$name.lnk")
    if ($item) {
        foreach ($verb in $item.Verbs()) {
            if ($verb.Name -match 'Pin to taskbar') {
                $verb.DoIt()
                $pinned = $true
                Write-Host "Invoked shell verb: $($verb.Name -replace '&','')"
                break
            }
        }
        if (-not $pinned) {
            foreach ($verb in $item.Verbs()) {
                if ($verb.Name -match 'Pin to Start') {
                    $verb.DoIt()
                    $pinnedToStart = $true
                    Write-Host "Invoked shell verb: $($verb.Name -replace '&','')"
                    break
                }
            }
        }
    }
}
catch { Write-Warning "Taskbar verb attempt failed: $_" }

if ($pinned) {
    Write-Host "ShowStasher Viewer pinned to taskbar (shell verb)."
} else {
    if ($pinnedToStart) { Write-Host "ShowStasher Viewer pinned to Start (shell verb)." }
    Write-Host "NOTE: this Windows build has no programmatic 'Pin to taskbar' verb."
    Write-Host "The shortcut was also placed in the taskbar pins folder; to finish the"
    Write-Host "taskbar pin: launch ShowStasher Viewer, right-click its taskbar icon,"
    Write-Host "and choose 'Pin to taskbar' (one time - it stays pinned afterwards)."
}

Write-Host "Done. Double-click '$name' on the Desktop/Start menu (or its taskbar pin) to launch."
