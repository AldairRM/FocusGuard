<#
.SYNOPSIS
    Registra o host de Native Messaging do FocusGuard para o Brave (somente o usuário atual).

.DESCRIPTION
    - Gera o manifesto do host em %LOCALAPPDATA%\FocusGuard\native-host\com.focusguard.host.json,
      apontando para FocusGuard.NativeHost.exe e permitindo apenas a extensão do FocusGuard
      (allowed_origins com o ID fixo).
    - Grava a chave HKCU\Software\Google\Chrome\NativeMessagingHosts\com.focusguard.host. O Brave no
      Windows lê os hosts dessa chave (herdada do Chromium), não de HKCU\Software\BraveSoftware; o
      Chrome, se instalado, também a vê, mas allowed_origins só aceita a extensão do FocusGuard.
    Não exige administrador e não altera nada fora do perfil do usuário. Para desfazer, use
    unregister-native-host.ps1.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\register-native-host.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Executável do host. Padrão: saída do "dotnet build" (Debug).
    [string]$HostPath,

    # ID fixo da extensão (derivado da chave pública em extension/static/manifest.json).
    [string]$ExtensionId = 'bahlafldgojiijhcpplonckaegaepgnj'
)

$ErrorActionPreference = 'Stop'
$hostName = 'com.focusguard.host'

if (-not $HostPath) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $HostPath = Join-Path $scriptDir '..\src\FocusGuard.NativeHost\bin\Debug\net9.0-windows\FocusGuard.NativeHost.exe'
}

if (-not (Test-Path -LiteralPath $HostPath)) {
    throw "FocusGuard.NativeHost.exe não encontrado em '$HostPath'. Rode 'dotnet build' antes."
}

if ($ExtensionId -notmatch '^[a-p]{32}$') {
    throw "ID de extensão inválido: '$ExtensionId'."
}

$hostFullPath = (Resolve-Path -LiteralPath $HostPath).Path
$manifestDir = Join-Path $env:LOCALAPPDATA 'FocusGuard\native-host'
$manifestPath = Join-Path $manifestDir "$hostName.json"
$registryKey = "HKCU:\Software\Google\Chrome\NativeMessagingHosts\$hostName"
# Chave usada por versões anteriores deste script; o Brave não a lê.
$legacyRegistryKey = "HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\$hostName"

$manifest = [ordered]@{
    name            = $hostName
    description     = 'FocusGuard: ponte entre a extensão do Brave e o aplicativo local'
    path            = $hostFullPath
    type            = 'stdio'
    allowed_origins = @("chrome-extension://$ExtensionId/")
} | ConvertTo-Json -Depth 3

if ($PSCmdlet.ShouldProcess($manifestPath, 'Gravar manifesto do host')) {
    New-Item -ItemType Directory -Force -Path $manifestDir | Out-Null
    # UTF-8 sem BOM: o navegador não aceita BOM no manifesto.
    [System.IO.File]::WriteAllText($manifestPath, $manifest, (New-Object System.Text.UTF8Encoding($false)))
}

if ($PSCmdlet.ShouldProcess($registryKey, 'Registrar host no Brave (HKCU)')) {
    New-Item -Force -Path $registryKey | Out-Null
    Set-Item -Path $registryKey -Value $manifestPath
}

if ((Test-Path -LiteralPath $legacyRegistryKey) -and $PSCmdlet.ShouldProcess($legacyRegistryKey, 'Remover chave antiga')) {
    Remove-Item -LiteralPath $legacyRegistryKey -Force
}

Write-Host "Host registrado para o Brave (usuário atual)."
Write-Host "  Manifesto: $manifestPath"
Write-Host "  Executável: $hostFullPath"
Write-Host "  Extensão permitida: chrome-extension://$ExtensionId/"
Write-Host "Recarregue a extensão em brave://extensions para reconectar."
