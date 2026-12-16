<#
.SYNOPSIS
    Fixes "CS2012: Cannot open ...\ShowStasher.Viewer.dll for writing" build failures
    caused by locked obj/bin outputs (typically the OpenCode server holding deny-write
    locks on those exact paths after a restart).

.DESCRIPTION
    1. Closes any running ShowStasher.Viewer and shuts down .NET build servers
       (MSBuild / VBCSCompiler), which are the usual lock holders.
    2. Deletes ShowStasher.Viewer (+ Tests) obj/bin folders. If locked files block
       deletion, the folders are MOVED OUT of the project directory instead (same
       drive, renamed) - a stale obj folder left inside the project would break the
       build with duplicate generated-file errors, so it must leave the project tree.
    3. Builds the solution (Release, build servers disabled).
    4. If the canonical paths are STILL locked (CS2012), falls back to a redirected
       build under %LOCALAPPDATA%\ShowStasher\ViewerBuild, recreates the Desktop
       shortcut to point at that exe, and launches it.

    Permanent cure for the lock itself: restart the OpenCode app once (it holds the
    path locks after a server restart), then run a normal build.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File "D:\Projects\Visual Studio\ShowStasher\Code\scripts\fix-build.ps1"
#>
$ErrorActionPreference = 'Continue'
$root = 'D:\Projects\Visual Studio\ShowStasher\Code'
$sln  = Join-Path $root 'ShowStasher.sln'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

Write-Host "== 1. Close Viewer + shut down build servers ==" -ForegroundColor Cyan
Get-Process -Name 'ShowStasher.Viewer' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
dotnet build-server shutdown 2>&1 | Out-Null
Start-Sleep -Seconds 2

Write-Host "`n== 2. Clear locked obj/bin (delete, or move out of the project) ==" -ForegroundColor Cyan
foreach ($proj in @('ShowStasher.Viewer', 'ShowStasher.Viewer.Tests')) {
    foreach ($folder in @('obj', 'bin')) {
        $path = Join-Path $root "$proj\$folder"
        if (-not (Test-Path $path)) { continue }
        try {
            Remove-Item $path -Recurse -Force -ErrorAction Stop
            Write-Host "  deleted  $proj\$folder"
        } catch {
            $dest = Join-Path $root "$proj-$folder-stale-$stamp"
            try {
                Move-Item $path $dest -Force -ErrorAction Stop
                Write-Host "  locked, moved aside -> $dest"
                Write-Host "  (delete that folder later, after restarting OpenCode)"
            } catch {
                Write-Host "  FAILED to clear $path : $_" -ForegroundColor Yellow
                Write-Host "  Fully quit the OpenCode app, then run this script again." -ForegroundColor Yellow
            }
        }
    }
}

Write-Host "`n== 3. Build solution (Release) ==" -ForegroundColor Cyan
dotnet build $sln -c Release --disable-build-servers --nologo -v q
if ($LASTEXITCODE -eq 0) {
    Write-Host "`nBUILD SUCCEEDED (canonical paths)." -ForegroundColor Green
    $exe = Join-Path $root 'ShowStasher.Viewer\bin\Release\net8.0-windows10.0.17763.0\ShowStasher.Viewer.exe'
    Write-Host "Exe: $exe"
    exit 0
}

Write-Host "`nCanonical paths still locked - falling back to redirected build..." -ForegroundColor Yellow
Write-Host "== 4. Redirected build under %LOCALAPPDATA% ==" -ForegroundColor Cyan
$buildRoot = Join-Path $env:LOCALAPPDATA 'ShowStasher\ViewerBuild'
$objDir    = Join-Path $buildRoot 'obj\'
$outDir    = Join-Path $buildRoot 'Release\'
New-Item -ItemType Directory -Force -Path $buildRoot | Out-Null
$viewerProj = Join-Path $root 'ShowStasher.Viewer\ShowStasher.Viewer.csproj'

dotnet restore $viewerProj -p:BaseIntermediateOutputPath="$objDir" -p:OutputPath="$outDir" 2>&1 | Select-Object -Last 2
dotnet build $viewerProj -c Release --no-restore --disable-build-servers `
    -p:BaseIntermediateOutputPath="$objDir" -p:OutputPath="$outDir" --nologo -v q

$exe = Join-Path $outDir 'ShowStasher.Viewer.exe'
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe)) {
    Write-Host "`nRedirected build failed too - see errors above." -ForegroundColor Red
    Write-Host "Definitive fix: fully quit the OpenCode app, reopen PowerShell, run this script again."
    exit 1
}

Write-Host "`nRedirected build SUCCEEDED: $exe" -ForegroundColor Green

Write-Host "`n== 5. Point Desktop shortcut at the new exe + launch ==" -ForegroundColor Cyan
try {
    $shell = New-Object -ComObject WScript.Shell
    $lnkPath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'ShowStasher Viewer.lnk'
    $lnk = $shell.CreateShortcut($lnkPath)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $outDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'ShowStasher Viewer (fallback build - canonical paths locked, see scripts/fix-build.ps1)'
    $lnk.Save()
    Write-Host "Desktop shortcut -> $exe"
} catch {
    Write-Warning "Could not update Desktop shortcut: $_"
}

Start-Process $exe
Write-Host "Launched ShowStasher Viewer from $exe"
Write-Host "Once you restart OpenCode, a normal 'dotnet build sln -c Release' will work again,"
Write-Host "and you can re-run scripts\pin-viewer-taskbar.ps1 to point shortcuts back at bin\Release."
