<#
.SYNOPSIS
    Remove o registro do host de Native Messaging do FocusGuard no Brave (usuário atual).
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param()

$ErrorActionPreference = 'Stop'
$hostName = 'com.focusguard.host'
$registryKeys = @(
    "HKCU:\Software\Google\Chrome\NativeMessagingHosts\$hostName",
    # Chave usada por versões anteriores do script de registro.
    "HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\$hostName"
)
$manifestPath = Join-Path $env:LOCALAPPDATA "FocusGuard\native-host\$hostName.json"

foreach ($registryKey in $registryKeys) {
    if ((Test-Path -LiteralPath $registryKey) -and $PSCmdlet.ShouldProcess($registryKey, 'Remover chave')) {
        Remove-Item -LiteralPath $registryKey -Force
        Write-Host "Chave removida: $registryKey"
    }
}

if ((Test-Path -LiteralPath $manifestPath) -and $PSCmdlet.ShouldProcess($manifestPath, 'Remover manifesto')) {
    Remove-Item -LiteralPath $manifestPath -Force
    Write-Host "Manifesto removido: $manifestPath"
}

Write-Host "Host do FocusGuard não está mais registrado no Brave."
