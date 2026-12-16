# Inicia o Ghostbuster no logon SEM privilegios de admin (atalho na pasta Startup).
# Uso: powershell -ExecutionPolicy Bypass -File .\install-startup.ps1
# Para a versao com privilegio maximo (requer admin), use install-autostart.ps1.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\ghostbuster.exe'
if (-not (Test-Path $exe)) { throw "executavel nao encontrado: $exe (compile antes)" }

$startup = [Environment]::GetFolderPath('Startup')
$lnkPath = Join-Path $startup 'Ghostbuster.lnk'
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut($lnkPath)
$lnk.TargetPath = $exe
$lnk.Arguments = '--active'
$lnk.WorkingDirectory = $PSScriptRoot
$ico = Join-Path $PSScriptRoot 'ghostbuster-active.ico'
if (Test-Path $ico) { $lnk.IconLocation = $ico }
$lnk.Description = 'Ghostbuster - filtro de toques fantasmas do touchpad'
$lnk.Save()

Write-Host "Atalho criado: $lnkPath" -ForegroundColor Green
Write-Host "O Ghostbuster inicia no proximo logon em modo ATIVO (sem admin)." -ForegroundColor Green
