# Starts Ghostbuster at logon WITHOUT admin privileges (Startup folder shortcut).
# Usage: powershell -ExecutionPolicy Bypass -File .\install-startup.ps1
# For the maximum-privilege version (requires admin), use install-autostart.ps1.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\ghostbuster.exe'
if (-not (Test-Path $exe)) { throw "executable not found: $exe (build it first)" }

$startup = [Environment]::GetFolderPath('Startup')
$lnkPath = Join-Path $startup 'Ghostbuster.lnk'
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut($lnkPath)
$lnk.TargetPath = $exe
$lnk.Arguments = '--active'
$lnk.WorkingDirectory = $PSScriptRoot
$ico = Join-Path $PSScriptRoot 'ghostbuster-active.ico'
if (Test-Path $ico) { $lnk.IconLocation = $ico }
$lnk.Description = 'Ghostbuster - touchpad phantom touch filter'
$lnk.Save()

Write-Host "Shortcut created: $lnkPath" -ForegroundColor Green
Write-Host "Ghostbuster will start at the next logon in ACTIVE mode (no admin)." -ForegroundColor Green
