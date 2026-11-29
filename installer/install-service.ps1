<#
.SYNOPSIS
    Instala (ou atualiza) o motor do FocusGuard como Windows Service. Exige administrador.

.DESCRIPTION
    1. Copia o Worker publicado (padrão: artifacts\worker) para %ProgramFiles%\FocusGuard\Worker,
       pasta que só administradores alteram: o serviço roda como SYSTEM e não pode executar um
       arquivo que o usuário comum consiga trocar.
    2. Prepara %ProgramData%\FocusGuard (dados e logs do serviço) com acesso só para SYSTEM e
       Administradores, para que o banco não seja editado para enfraquecer uma sessão rigorosa.
    3. Na primeira instalação, copia (não move) o banco do usuário dono
       (%LOCALAPPDATA%\FocusGuard\focusguard.db), mantendo perfis, rotinas e sessões.
    4. Registra o serviço "FocusGuard" com início automático, conta LocalSystem, recuperação
       (reinício após 5 s, 10 s e 60 s) e --owner-sid: só esse usuário pode usar os pipes do painel
       e do NativeHost.
    5. Inicia o serviço.
    Use -WhatIf para simular sem alterar nada. Para remover: uninstall-service.ps1.

.EXAMPLE
    dotnet publish src\FocusGuard.Worker -c Release -o artifacts\worker
    # Em um PowerShell como administrador:
    powershell -ExecutionPolicy Bypass -File installer\install-service.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    # Pasta com o Worker publicado.
    [string]$SourceDir,

    # Usuário que controla o FocusGuard. Padrão: o usuário conectado ao console (mesmo que o script
    # tenha sido elevado com outra conta de administrador).
    [string]$OwnerSid
)

$ErrorActionPreference = 'Stop'
$serviceName = 'FocusGuard'
$installDir = Join-Path $env:ProgramFiles 'FocusGuard\Worker'
$dataDir = Join-Path $env:ProgramData 'FocusGuard'
$exePath = Join-Path $installDir 'FocusGuard.Worker.exe'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $WhatIfPreference) {
    throw 'Execute este script em um PowerShell aberto como administrador (ou use -WhatIf para simular).'
}

if (-not $SourceDir) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $SourceDir = Join-Path $scriptDir '..\artifacts\worker'
}

if (-not (Test-Path -LiteralPath (Join-Path $SourceDir 'FocusGuard.Worker.exe'))) {
    throw "FocusGuard.Worker.exe não encontrado em '$SourceDir'. Rode antes: dotnet publish src\FocusGuard.Worker -c Release -o artifacts\worker"
}
$SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path

# ---------- Usuário dono ----------
if (-not $OwnerSid) {
    $consoleUser = (Get-CimInstance Win32_ComputerSystem).UserName
    if (-not $consoleUser) {
        throw 'Não há usuário conectado ao console. Informe -OwnerSid.'
    }

    $OwnerSid = (New-Object Security.Principal.NTAccount($consoleUser)).Translate([Security.Principal.SecurityIdentifier]).Value
    Write-Host "Usuário dono: $consoleUser ($OwnerSid)"
}
else {
    Write-Host "Usuário dono: $OwnerSid"
}

$sid = New-Object Security.Principal.SecurityIdentifier($OwnerSid)
if (-not $sid.IsAccountSid()) {
    throw "$OwnerSid não é o SID de uma conta de usuário."
}

# Versões até a Etapa 3 rodavam o motor dentro do painel e usam o mesmo banco.
$panel = Get-Process -Name 'FocusGuard' -ErrorAction SilentlyContinue
if ($panel) {
    $message = 'Feche o FocusGuard (menu da bandeja) antes de instalar o serviço: versões anteriores do painel também rodam o motor.'
    if ($WhatIfPreference) { Write-Warning $message } else { throw $message }
}

# ---------- Parar serviço existente ----------
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped' -and $PSCmdlet.ShouldProcess($serviceName, 'Parar o serviço para atualizar')) {
    Stop-Service -Name $serviceName -Force
    (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

# ---------- Arquivos do programa ----------
if ($PSCmdlet.ShouldProcess($installDir, "Copiar o Worker de '$SourceDir'")) {
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    # /MIR: a pasta de instalação fica idêntica à publicada (remove arquivos de versões antigas).
    & robocopy.exe $SourceDir $installDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "Falha ao copiar os arquivos (robocopy $LASTEXITCODE)."
    }
}

# ---------- Dados do serviço ----------
if ($PSCmdlet.ShouldProcess($dataDir, 'Criar pasta de dados com acesso só para SYSTEM e Administradores')) {
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    & icacls.exe $dataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao definir permissões em $dataDir (icacls $LASTEXITCODE)."
    }
}

$targetDb = Join-Path $dataDir 'focusguard.db'
if (-not (Test-Path -LiteralPath $targetDb)) {
    $profilePath = (Get-CimInstance Win32_UserProfile -Filter "SID='$OwnerSid'").LocalPath
    $sourceDb = if ($profilePath) { Join-Path $profilePath 'AppData\Local\FocusGuard\focusguard.db' } else { $null }
    if ($sourceDb -and (Test-Path -LiteralPath $sourceDb)) {
        if ($PSCmdlet.ShouldProcess($sourceDb, "Copiar perfis, rotinas e sessões para $dataDir")) {
            foreach ($suffix in '', '-wal', '-shm') {
                if (Test-Path -LiteralPath "$sourceDb$suffix") {
                    Copy-Item -LiteralPath "$sourceDb$suffix" -Destination "$targetDb$suffix"
                }
            }
            Write-Host "Dados copiados de $sourceDb (o original foi mantido)."
        }
    }
    else {
        Write-Host 'Nenhum banco anterior encontrado; o serviço começa com dados novos.'
    }
}

# ---------- Serviço ----------
$binaryPath = "`"$exePath`" --owner-sid $OwnerSid"
if ($PSCmdlet.ShouldProcess($serviceName, "Registrar serviço: $binaryPath")) {
    if ($existing) {
        & sc.exe config $serviceName binPath= $binaryPath start= auto obj= LocalSystem DisplayName= 'FocusGuard' | Out-Null
    }
    else {
        New-Service -Name $serviceName -BinaryPathName $binaryPath -DisplayName 'FocusGuard' -StartupType Automatic `
            -Description 'Motor do FocusGuard: bloqueia programas e fornece as regras de sites durante as sessões de foco.' | Out-Null
    }
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        throw "Falha ao configurar o serviço (sc.exe $LASTEXITCODE)."
    }

    # Recuperação: reinicia após falha (5 s, 10 s, 60 s); contador zera após 1 dia sem falhas.
    & sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/10000/restart/60000 | Out-Null
    & sc.exe failureflag $serviceName 1 | Out-Null
}

if ($PSCmdlet.ShouldProcess($serviceName, 'Iniciar o serviço')) {
    Start-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    Write-Host "Serviço $serviceName em execução."
    Write-Host "  Programa: $installDir"
    Write-Host "  Dados e logs: $dataDir (engine.log em logs\)"
    Write-Host 'Abra o painel do FocusGuard: ele se conecta ao serviço.'
}
