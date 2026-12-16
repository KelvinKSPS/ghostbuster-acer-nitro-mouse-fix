# Compila o Ghostbuster (daemon, cliente de status e testes) com o csc do .NET Framework 4.8.
# Uso: .\build.ps1
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe nao encontrado: $csc" }
$root = $PSScriptRoot
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$common = '/nologo', '/codepage:65001', '/platform:x64', '/optimize+'
Push-Location $root
try {
    & $csc $common /r:System.Drawing.dll /out:"$bin\ghostbuster-tests.exe" src\FilterCore.cs src\Tests.cs src\Lang.cs src\IconFactory.cs
    if ($LASTEXITCODE -ne 0) { throw "falha compilando os testes" }

    & $csc $common /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:"$bin\ghostbuster.exe" src\FilterCore.cs src\Ghostbuster.cs src\Lang.cs src\IconFactory.cs
    if ($LASTEXITCODE -ne 0) { throw "falha compilando o daemon (ele esta rodando? encerre antes)" }

    & $csc $common /out:"$bin\ghostbuster-status.exe" src\GhostbusterStatus.cs src\Lang.cs
    if ($LASTEXITCODE -ne 0) { throw "falha compilando o cliente de status" }
}
finally { Pop-Location }
Write-Host "OK: bin\ghostbuster.exe, bin\ghostbuster-status.exe, bin\ghostbuster-tests.exe" -ForegroundColor Green
