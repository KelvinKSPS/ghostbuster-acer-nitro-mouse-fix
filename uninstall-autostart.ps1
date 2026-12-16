# Remove o autostart do Ghostbuster (tarefa agendada e atalho da pasta Startup)
# e encerra o processo, se estiver rodando.
# Execute: powershell -ExecutionPolicy Bypass -File .\uninstall-autostart.ps1
$ErrorActionPreference = 'Continue'
& schtasks /Delete /TN Ghostbuster /F 2>$null
if ($LASTEXITCODE -eq 0) { Write-Host "Tarefa agendada 'Ghostbuster' removida." -ForegroundColor Green }

$lnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'Ghostbuster.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host "Atalho da pasta Startup removido." -ForegroundColor Green }
else { Write-Host "Atalho da pasta Startup nao existia." -ForegroundColor Yellow }

Get-Process ghostbuster -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host "Processo ghostbuster encerrado (se estava rodando)." -ForegroundColor Green
