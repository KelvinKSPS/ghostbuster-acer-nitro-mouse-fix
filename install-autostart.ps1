# Registers Ghostbuster at logon with maximum privileges (scheduled task, no UAC prompt).
# Must be run from an elevated PowerShell: powershell -ExecutionPolicy Bypass -File .\install-autostart.ps1
# Without admin rights, use install-startup.ps1 instead (Startup folder shortcut).
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\ghostbuster.exe'
if (-not (Test-Path $exe)) { throw "executable not found: $exe (build it first)" }

$task = 'Ghostbuster'
# the task may not exist: the delete error is expected and must not abort
$ErrorActionPreference = 'Continue'
& schtasks /Delete /TN $task /F 2>$null | Out-Null
$ErrorActionPreference = 'Stop'
& schtasks /Create /TN $task /SC ONLOGON /RL HIGHEST /F /DELAY 0000:15 /TR "`"$exe`" --active"
if ($LASTEXITCODE -ne 0) { throw "schtasks failed (exit $LASTEXITCODE) - run this script as administrator" }

Write-Host "Task '$task' created: starts 15 s after logon, in ACTIVE mode." -ForegroundColor Green
& schtasks /Query /TN $task /FO LIST | Select-String 'TaskName|Status|Run As User|Schedule Type'
