# Registra o Ghostbuster no logon com privilegio maximo (sem prompt de UAC).
# Execute: powershell -ExecutionPolicy Bypass -File .\install-autostart.ps1
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\ghostbuster.exe'
if (-not (Test-Path $exe)) { throw "executavel nao encontrado: $exe (compile antes)" }

$task = 'Ghostbuster'
# a tarefa pode nao existir: o erro do delete e esperado e nao deve abortar
$ErrorActionPreference = 'Continue'
& schtasks /Delete /TN $task /F 2>$null | Out-Null
$ErrorActionPreference = 'Stop'
& schtasks /Create /TN $task /SC ONLOGON /RL HIGHEST /F /DELAY 0000:15 /TR "`"$exe`" --active"
if ($LASTEXITCODE -ne 0) { throw "schtasks falhou (exit $LASTEXITCODE)" }

Write-Host "Tarefa '$task' criada: inicia em 15 s apos o logon, em modo ATIVO." -ForegroundColor Green
& schtasks /Query /TN $task /FO LIST | Select-String 'TaskName|Status|Run As User|Schedule Type'
