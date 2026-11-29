<#
.SYNOPSIS
    Para e remove o serviço do FocusGuard. Exige administrador.

.DESCRIPTION
    Também serve como recuperação de emergência: parar o serviço suspende todo o bloqueio de
    programas na hora, inclusive de sessões rigorosas (administradores sempre podem fazer isso). As
    sessões continuam salvas em %ProgramData%\FocusGuard e voltam se o serviço for instalado de novo.
    Os dados só são apagados com -RemoveData.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\uninstall-service.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Apaga também %ProgramData%\FocusGuard (perfis, rotinas, sessões e logs do serviço).
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'
$serviceName = 'FocusGuard'
$installDir = Join-Path $env:ProgramFiles 'FocusGuard\Worker'
$dataDir = Join-Path $env:ProgramData 'FocusGuard'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $WhatIfPreference) {
    throw 'Execute este script em um PowerShell aberto como administrador (ou use -WhatIf para simular).'
}

$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped' -and $PSCmdlet.ShouldProcess($serviceName, 'Parar o serviço')) {
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    if ($PSCmdlet.ShouldProcess($serviceName, 'Remover o serviço')) {
        & sc.exe delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Falha ao remover o serviço (sc.exe $LASTEXITCODE)."
        }
        Write-Host "Serviço $serviceName removido."
    }
}
else {
    Write-Host "Serviço $serviceName não está instalado."
}

if ((Test-Path -LiteralPath $installDir) -and $PSCmdlet.ShouldProcess($installDir, 'Remover os arquivos do programa')) {
    Remove-Item -LiteralPath $installDir -Recurse -Force
    $parent = Split-Path -Parent $installDir
    if (-not (Get-ChildItem -LiteralPath $parent -Force)) {
        Remove-Item -LiteralPath $parent -Force
    }
    Write-Host "Arquivos removidos: $installDir"
}

if ($RemoveData) {
    if ((Test-Path -LiteralPath $dataDir) -and $PSCmdlet.ShouldProcess($dataDir, 'Apagar dados e logs do serviço')) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force
        Write-Host "Dados apagados: $dataDir"
    }
}
elseif (Test-Path -LiteralPath $dataDir) {
    Write-Host "Dados mantidos em $dataDir (use -RemoveData para apagar)."
}
