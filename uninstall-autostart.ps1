# Removes Ghostbuster autostart (scheduled task and Startup folder shortcut)
# and stops the process if it is running.
# Usage: powershell -ExecutionPolicy Bypass -File .\uninstall-autostart.ps1
$ErrorActionPreference = 'Continue'
& schtasks /Delete /TN Ghostbuster /F 2>$null
if ($LASTEXITCODE -eq 0) { Write-Host "Scheduled task 'Ghostbuster' removed." -ForegroundColor Green }

$lnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'Ghostbuster.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host "Startup folder shortcut removed." -ForegroundColor Green }
else { Write-Host "Startup folder shortcut did not exist." -ForegroundColor Yellow }

Get-Process ghostbuster -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host "ghostbuster process stopped (if it was running)." -ForegroundColor Green
