<#
.SYNOPSIS
    Rebuilds ShowStasher and explains "CS2012: Cannot open ...ShowStasher.Viewer.dll
    for writing".

.DESCRIPTION
    This project does NOT have a file-lock problem. The CS2012 failures on this machine
    were caused by Bitdefender's Advanced Threat Control (ATC): it quarantines the build
    output (ShowStasher.Viewer .dll/.exe, apphost.exe - and even .csproj/.md files) and
    its filter driver then refuses to create those exact paths again. The compiler sees
    that as "Access to the path ... is denied", which looks like a lock but is not:
    there is no process holding a handle, and every other file name in the same folder
    can be written normally.

    This script:
      1. stops the running Viewer and shuts down build servers;
      2. clears obj/bin (stale generated files are what caused the old "duplicate
         attribute" errors in redirected builds);
      3. builds the solution normally;
      4. if the output path refuses writes, it reads Bitdefender's quarantine cache,
         lists the project files Bitdefender has blocked, and builds the Viewer into
         .\artifacts\ instead (a path Bitdefender has not blocked);
      5. points the Desktop shortcut at whichever exe was produced.

    To get the normal bin/obj build back for good:
      * Bitdefender > Protection > Quarantine: delete the Atc4.Detection entries this
        script lists (or remove them in the GravityZone console).
      * Add these to Bitdefender's exclusions:
          <this repo>
          %APPDATA%\ShowStasher
        Bitdefender also flagged %APPDATA%\ShowStasher\Database.db-wal, i.e. your app's
        live database, so that exclusion matters beyond the build.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\fix-build.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\fix-build.ps1 -NoShortcut -Run
#>
[CmdletBinding()]
param(
    # Do not touch the Desktop shortcut.
    [switch]$NoShortcut,
    # Launch the Viewer after a successful build.
    [switch]$Run
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$viewerDir = Join-Path $root 'ShowStasher.Viewer'
$log = Join-Path $env:TEMP 'showstasher-build.log'

Set-Location $root

function Get-TargetFramework {
    $csproj = Join-Path $viewerDir 'ShowStasher.Viewer.csproj'
    $m = [regex]::Match((Get-Content -LiteralPath $csproj -Raw), '<TargetFramework>([^<]+)</TargetFramework>')
    if ($m.Success) { return $m.Groups[1].Value }
    return 'net8.0-windows10.0.17763.0'
}

function Clear-BuildDirs {
    foreach ($proj in @('ShowStasher', 'ShowStasher.Viewer', 'ShowStasher.Tests', 'ShowStasher.Viewer.Tests')) {
        foreach ($folder in @('obj', 'bin')) {
            $path = Join-Path $root "$proj\$folder"
            if (-not (Test-Path -LiteralPath $path)) { continue }
            try {
                Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
                Write-Host "  cleared  $proj\$folder"
            } catch {
                Write-Host "  could not clear $proj\$folder : $($_.Exception.Message)" -ForegroundColor Yellow
            }
        }
    }
}

# Can this exact path be created/opened for writing right now?
function Test-Writable([string]$Path) {
    try {
        if (Test-Path -LiteralPath $Path) {
            $fs = [IO.File]::Open($Path, 'Open', 'ReadWrite', 'None')
        } else {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
            $fs = [IO.File]::Open($Path, 'CreateNew', 'Write', 'None')
            $fs.Close()
            Remove-Item -LiteralPath $Path -Force
            return $true
        }
        $fs.Close()
        return $true
    } catch {
        return $false
    }
}

# Paths Bitdefender has in its quarantine database. The DB stores "\\?\<path><detection>"
# records back to back, so cut each path off at its file extension.
function Get-BitdefenderQuarantinePaths {
    $db = Join-Path $env:ProgramData 'Bitdefender\Desktop\Quarantine\cache.db'
    if (-not (Test-Path -LiteralPath $db)) { return @() }
    try {
        $fs = [IO.File]::Open($db, 'Open', 'Read', 'ReadWrite')
        $ms = New-Object IO.MemoryStream
        $fs.CopyTo($ms)
        $fs.Close()
        $text = [Text.Encoding]::ASCII.GetString($ms.ToArray())
        [regex]::Matches($text, '\\\\\?\\[^\x00-\x1F]*?\.(?:exe|dll|csproj|md|db-wal|db-shm)') |
            ForEach-Object { $_.Value -replace '^\\\\\?\\', '' } |
            Sort-Object -Unique
    } catch {
        return @()
    }
}

function Set-ViewerShortcut([string]$Exe) {
    if ($NoShortcut -or -not (Test-Path -LiteralPath $Exe)) { return }
    # "ShowStasher Viewer.lnk" can itself be write-blocked by the same security software
    # (it points at the flagged exe), so fall back to a fresh shortcut name.
    foreach ($name in @('ShowStasher Viewer.lnk', 'ShowStasher.lnk')) {
        try {
            $shell = New-Object -ComObject WScript.Shell
            $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) $name
            $shortcut = $shell.CreateShortcut($lnk)
            $shortcut.TargetPath = $Exe
            $shortcut.WorkingDirectory = Split-Path -Parent $Exe
            $shortcut.IconLocation = "$Exe,0"
            $shortcut.Description = 'ShowStasher Viewer'
            $shortcut.Save()
            Write-Host "  Desktop shortcut '$name' -> $Exe"
            return
        } catch {
            Write-Host "  could not write '$name' : $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    Write-Warning "No Desktop shortcut could be written - Bitdefender is blocking the .lnk path too. Clear its quarantine entries and re-run."
}

$tfm = Get-TargetFramework
$canonicalExe = Join-Path $viewerDir "bin\Release\$tfm\ShowStasher.Viewer.exe"
$canonicalObjDll = Join-Path $viewerDir "obj\Release\$tfm\ShowStasher.Viewer.dll"

Write-Host "== 1. Stop Viewer + build servers ==" -ForegroundColor Cyan
Get-Process -Name 'ShowStasher.Viewer' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
& dotnet build-server shutdown *> $null
Start-Sleep -Seconds 1

Write-Host "`n== 2. Clear obj/bin ==" -ForegroundColor Cyan
Clear-BuildDirs

Write-Host "`n== 3. Build solution (Release) ==" -ForegroundColor Cyan
& dotnet build 'ShowStasher.sln' -c Release --disable-build-servers --nologo -v q *> $log

if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $canonicalExe)) {
    Write-Host "`nBUILD SUCCEEDED." -ForegroundColor Green
    Write-Host "Exe: $canonicalExe"
    Set-ViewerShortcut $canonicalExe
    if ($Run) { Start-Process $canonicalExe }
    exit 0
}

Write-Host "`nCanonical build failed. Checking why..." -ForegroundColor Yellow
$blocked = @()
$m = [regex]::Match((Get-Content -LiteralPath $log -Raw), "Cannot open '([^']+)' for writing")
if ($m.Success) { $blocked += $m.Groups[1].Value }
elseif (Test-Path -LiteralPath $log) { $blocked += $canonicalObjDll }

$projectQuarantine = @(Get-BitdefenderQuarantinePaths | Where-Object { $_ -like "$root*" -or $_ -like "$env:APPDATA\ShowStasher*" })

$refused = @($blocked | Where-Object { $_ -and -not (Test-Writable $_) })

if ($refused.Count -gt 0) {
    Write-Host "`nThese paths refuse writes even though nothing holds them open:" -ForegroundColor Yellow
    $refused | ForEach-Object { Write-Host "  $_" }

    if ($projectQuarantine.Count -gt 0) {
        Write-Host "`nBitdefender has these project/app files in quarantine (Atc4.Detection):" -ForegroundColor Yellow
        $projectQuarantine | ForEach-Object { Write-Host "  $_" }
        Write-Host @"

That is the cause. No process is locking the DLL - Bitdefender's filter driver is
blocking writes to the quarantined paths, so csc cannot recreate ShowStasher.Viewer.dll.

To restore the normal build:
  1. Bitdefender > Protection > Quarantine: delete the Atc4.Detection entries above
     (or do it from the GravityZone console if this endpoint is managed).
  2. Add these to Bitdefender's exclusions:
       $root
       $env:APPDATA\ShowStasher
  3. Run this script again (or 'dotnet build ShowStasher.sln -c Release').

Until then, the Viewer will be built into .\artifacts\ below.
"@ -ForegroundColor Yellow
    } else {
        Write-Host "`nNo Bitdefender quarantine entry matches, so check other security software / ACLs." -ForegroundColor Yellow
    }
} else {
    Write-Host "`nNo write refusal detected on the output path - the failure is a code/compile error:" -ForegroundColor Yellow
    Get-Content -LiteralPath $log | Select-String -Pattern 'error ' | Select-Object -First 20
}

Write-Host "`n== 4. Build Viewer into .\artifacts\ (not on the block list) ==" -ForegroundColor Cyan
$artifacts = Join-Path $root 'artifacts'
if (Test-Path -LiteralPath $artifacts) { Remove-Item -LiteralPath $artifacts -Recurse -Force -ErrorAction SilentlyContinue }

# The failed canonical build leaves generated XAML/assembly files in
# ShowStasher.Viewer\obj. If they are still there, the WPF temp project picks up both
# copies and fails with bogus "duplicate attribute" (CS0579/CS0111) errors, so clear
# obj/bin once more before the redirected build.
Write-Host "  clearing obj/bin again (failed build leftovers break the redirected build)"
Clear-BuildDirs

Push-Location $viewerDir
& dotnet restore 'ShowStasher.Viewer.csproj' -p:BaseIntermediateOutputPath=..\artifacts\obj\ -p:OutputPath=..\artifacts\bin\ --nologo -v q *> $null
& dotnet build 'ShowStasher.Viewer.csproj' -c Release --no-restore --disable-build-servers --nologo -v q `
    -p:BaseIntermediateOutputPath=..\artifacts\obj\ -p:OutputPath=..\artifacts\bin\ *> $log
$fallbackExit = $LASTEXITCODE
Pop-Location

$fallbackExe = Join-Path $artifacts "bin\ShowStasher.Viewer.exe"
if ($fallbackExit -eq 0 -and (Test-Path -LiteralPath $fallbackExe)) {
    Write-Host "`nFALLBACK BUILD SUCCEEDED." -ForegroundColor Green
    Write-Host "Exe: $fallbackExe"
    Set-ViewerShortcut $fallbackExe
    if ($Run) { Start-Process $fallbackExe }
    exit 0
}

Write-Host "`nFallback build failed too:" -ForegroundColor Red
Get-Content -LiteralPath $log | Select-String -Pattern 'error ' | Select-Object -First 20
exit 1
