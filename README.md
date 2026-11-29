# FocusGuard

Bloqueador local de programas e sites (Brave) para Windows 10/11, voltado à produtividade
pessoal. Funciona offline, sem conta, sem telemetria e sem servidor externo.

> **Estado atual: Etapa 4 — o motor roda como serviço do Windows**, com o painel (desktop) e a
> extensão do Brave como clientes por Named Pipes autenticados. Fechar o painel não interrompe o
> bloqueio, e o serviço inicia com o Windows e retoma as sessões salvas. Veja
> [docs/PROGRESS.md](docs/PROGRESS.md).

## Requisitos

- Windows 10 (1809+) ou 11, x64.
- .NET SDK 9.0 (o projeto mira .NET 10 LTS; ver "Alvo .NET" abaixo).
- Para a extensão: Node.js 20+ (testado com 24) e Brave.

## Compilar e testar

```powershell
dotnet build
dotnet test
cd extension; npm ci; npm run typecheck; npm test; npm run build
```

- `tests/FocusGuard.UnitTests`: domínio, motor, perfis e desbloqueio com relógio, monitor e
  repositórios falsos (sem tocar processos reais).
- `tests/FocusGuard.IntegrationTests`: WMI, Win32, atalhos, SQLite (arquivos temporários) e log
  reais; inicia e encerra **somente** o executável descartável `FocusGuard.TestTarget.exe`.
  Também testa os Named Pipes (painel e NativeHost), o `FocusGuard.NativeHost.exe` e o
  `FocusGuard.Worker.exe` reais em modo console (pipes com nomes únicos, dados temporários; nenhum
  serviço é registrado).
- `extension/test`: correspondência de sites, precedência entre perfis e equivalência das regras
  DNR geradas (`node:test`).

## Serviço do Windows (motor)

Desde a Etapa 4, o bloqueio é feito pelo **motor** (`FocusGuard.Worker`), que roda como serviço do
Windows. O painel (`FocusGuard.exe`) e a extensão do Brave são só clientes: fechar o painel não
interrompe nada, e ao reiniciar o Windows o serviço retoma as sessões salvas sem reiniciar a contagem.

### Instalar ou atualizar o serviço (exige administrador)

```powershell
# 1. Como usuário comum, na pasta do projeto:
dotnet publish src\FocusGuard.Worker -c Release -o artifacts\worker

# 2. Feche o painel do FocusGuard (versões até a Etapa 3 também rodam o motor).

# 3. Em um PowerShell aberto como administrador, na pasta do projeto:
powershell -ExecutionPolicy Bypass -File installer\install-service.ps1
```

O script (use `-WhatIf` para simular):
- copia o Worker para `%ProgramFiles%\FocusGuard\Worker`, que só administradores alteram. O serviço
  roda como SYSTEM e não executa arquivos que um usuário comum consiga trocar;
- cria `%ProgramData%\FocusGuard` (banco e logs do serviço) acessível só a SYSTEM e Administradores,
  para que o banco não seja editado para enfraquecer uma sessão rigorosa;
- na primeira instalação, **copia** o banco de `%LOCALAPPDATA%\FocusGuard` (perfis, rotinas e sessões
  continuam; o original fica onde estava);
- registra o serviço `FocusGuard`:
  - início automático;
  - reinício automático após falha (5 s, 10 s, 60 s);
  - `--owner-sid` do usuário conectado: **só esse usuário** pode usar o painel e o NativeHost;
- inicia o serviço.

Depois, abra o painel normalmente. Ele mostra um aviso no topo enquanto não estiver conectado ao
serviço.

### Desenvolvimento sem instalar o serviço

```powershell
dotnet run --project src\FocusGuard.Worker      # motor em modo console, como o usuário atual
dotnet run --project src\FocusGuard.Desktop     # painel (em outro terminal)
```

Em modo console, o motor usa os dados de `%LOCALAPPDATA%\FocusGuard` (ou `FOCUSGUARD_DATA_DIR`), e
os pipes só aceitam o usuário atual. Com o serviço instalado, o modo console se recusa a iniciar.
Mesmo que fosse iniciado com outros pipes, o painel e o NativeHost só confiam no serviço quando ele
está instalado.

## Painel

```powershell
dotnet run --project src/FocusGuard.Desktop
# ou, após compilar:
src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe
```

Opção `--minimized` inicia apenas na bandeja. Uma segunda execução reabre o painel da instância já aberta.
O painel não inicia sozinho com o Windows (configuração prevista para a Etapa 6); o serviço sim.

### Dados locais

| Item | Serviço | Modo console (desenvolvimento) |
|---|---|---|
| Banco SQLite (perfis, regras, rotinas, sessões) | `%ProgramData%\FocusGuard\focusguard.db` | `%LOCALAPPDATA%\FocusGuard\focusguard.db` |
| Log do motor (1 MB × 6 arquivos) | `%ProgramData%\FocusGuard\logs\engine.log` | `%LOCALAPPDATA%\FocusGuard\logs\engine.log` |
| Log do painel | `%LOCALAPPDATA%\FocusGuard\logs\desktop.log` | idem |

Para testes isolados em modo console, defina `FOCUSGUARD_DATA_DIR` (caminho absoluto),
`FOCUSGUARD_CONTROL_PIPE_NAME` e `FOCUSGUARD_PIPE_NAME` antes de abrir o motor e o painel.
Senhas são guardadas apenas como hash PBKDF2-SHA256 com salt; nada sai do computador.

### Uso

1. Escolha um perfil (Trabalho, Estudos, Hora de dormir ou um criado por você).
2. Adicione programas: arraste atalhos `.lnk`/executáveis `.exe`, use **+ Arquivo…** ou
   **+ Em execução…** (programas abertos agora).
3. Em **Alterar nível…**, escolha o nível de desbloqueio do perfil:
   - **Normal**: encerra a qualquer momento;
   - **Moderado**: espera de 60 s;
   - **Difícil**: digitar um texto aleatório de 300 caracteres;
   - **Protegido**: senha;
   - **Rigoroso**: sem encerramento antecipado, e o perfil não pode ser enfraquecido até o fim.
4. Escolha a duração (1 a 1440 min) e **Iniciar sessão**. Perfis diferentes podem ter sessões
   simultâneas; um programa fica bloqueado enquanto qualquer sessão que o inclua estiver ativa.
5. Durante a sessão, editar o perfil só vale para a próxima sessão (a sessão usa uma cópia das
   regras do início).
6. **Rotinas**: em **+ Nova rotina…**, marque os dias e o horário (ex.: Qui e Sex, 09:00–18:00). Nesses
   horários o FocusGuard inicia sozinho uma sessão do perfil até o fim da rotina, com o nível de
   desbloqueio do perfil.
   - Fim antes do início (22:00–06:00) = termina no dia seguinte.
   - Abrir o app no meio da rotina bloqueia o restante; encerrar antes do fim não recomeça a
     mesma ocorrência (só a próxima).
   - Se o perfil já tem uma sessão manual, a rotina assume quando ela terminar.
   - Com sessão **Rigorosa** ativa, rotinas do perfil não podem ser editadas, desativadas ou
     excluídas (criar novas é permitido).

Para testar sem arriscar dados, use o executável descartável
`tests\FocusGuard.TestTarget\bin\Debug\net9.0\FocusGuard.TestTarget.exe` (gerado pelo `dotnet build`).
Roteiro completo em [docs/MANUAL_TESTS.md](docs/MANUAL_TESTS.md).

### Bloqueio de sites (Brave)

Os sites de cada perfil (aba **Sites**) são aplicados pela extensão do FocusGuard no Brave. A
extensão recebe as regras do aplicativo por um programa local (`FocusGuard.NativeHost.exe`,
Native Messaging); nada passa pela internet.

Instalação (manual, nesta fase):

```powershell
dotnet build
cd extension; npm ci; npm run build; cd ..     # gera extension\dist (TypeScript local, sem instalação global)
powershell -ExecutionPolicy Bypass -File installer\register-native-host.ps1
```

1. `brave://extensions` → **Modo do desenvolvedor** → **Carregar sem compactação** → pasta `extension\dist`.
2. O ID deve ser `bahlafldgojiijhcpplonckaegaepgnj` (fixo pela chave pública do manifesto; o host
   só aceita essa extensão).
3. Com o motor em execução (serviço ou modo console), o popup da extensão mostra "Conectado ao FocusGuard".

O script de registro grava só no perfil do usuário (sem administrador):
- o manifesto em `%LOCALAPPDATA%\FocusGuard\native-host\com.focusguard.host.json`;
- a chave `HKCU\Software\Google\Chrome\NativeMessagingHosts\com.focusguard.host`. O Brave no
  Windows lê os hosts dessa chave, herdada do Chromium, e não de `HKCU\Software\BraveSoftware`. O
  Chrome, se instalado, também a vê, mas o host só aceita a extensão do FocusGuard.

Para desfazer, use `installer\unregister-native-host.ps1`.

Padrões aceitos: `youtube.com`, `youtube.com/shorts`, `reddit.com/r/dotnet/*`, `*.exemplo.com`.
- O caminho vale para ele e tudo abaixo (`/shorts` não pega `/shortsx`).
- `youtube.com` nunca pega `notyoutube.com`. Com "incluir subdomínios", vale para `www.`, `m.` etc.
- **Exceções** liberam um trecho do que o **próprio perfil** bloqueia, mas não liberam o que outro
  perfil ativo bloqueia.

Permissões da extensão e por quê:
- `declarativeNetRequestWithHostAccess` + acesso a `http(s)://*/*`: redirecionar sites bloqueados
  para a página de bloqueio e verificar abas abertas;
- `webNavigation`: detectar navegação dentro de SPAs (ex.: YouTube Shorts) e abas já abertas;
- `nativeMessaging`: falar com o FocusGuard;
- `storage`: guardar as últimas regras válidas;
- `alarms`: expirar sessões e reconectar.

A extensão não envia dados a servidores e não guarda histórico de navegação. Ela guarda só as
regras e os horários das sessões.

### Fechar o painel e recuperação de emergência

- **Fechar o painel** (bandeja → *Fechar o painel*) é sempre permitido: o bloqueio continua no
  serviço, mas as notificações e a contagem só voltam a aparecer quando o painel for aberto de novo.
  Logoff e desligamento nunca são bloqueados.
- **Emergência** (ex.: sessão rigorosa iniciada por engano): um **administrador** pode parar o
  serviço em um PowerShell como administrador, com `Stop-Service FocusGuard`. Isso suspende o bloqueio de programas na hora. As
  sessões continuam salvas e voltam quando o serviço for iniciado (`Start-Service FocusGuard`) ou o
  Windows reiniciar. Para não voltar no próximo boot: `Set-Service FocusGuard -StartupType Manual`.
- Remover o serviço: `installer\uninstall-service.ps1` (como administrador). Os dados em
  `%ProgramData%\FocusGuard` são mantidos, a menos que use `-RemoveData`.
- Isso é intencional e transparente: quem é administrador da própria máquina consegue contornar o
  bloqueio. O objetivo é criar atrito contra distrações, não ser à prova de administrador. Um
  usuário comum não consegue parar o serviço nem editar o banco do serviço.

## Limitações conhecidas

- **Encerrar à força pode causar perda de dados** no programa bloqueado.
- O MVP detecta e encerra o processo **depois** que ele inicia; não impede a inicialização.
  Como serviço, o WMI usa eventos do kernel (`Win32_ProcessStartTrace`); em modo console, sem
  administrador, verifica novos processos a cada ~1 s.
- Em modo console (desenvolvimento), programas executados como administrador não podem ser
  encerrados. O serviço (SYSTEM) consegue.
- O serviço bloqueia o executável cadastrado em **qualquer sessão de usuário** do computador,
  não só na do dono.
- Notificações (programa encerrado, sessão concluída) só aparecem com o painel aberto (o serviço
  não exibe interface).
- Atalhos de internet (`.url`, como jogos da Steam) e apps da Microsoft Store ainda não são suportados.
- Sites: só o Brave com a extensão instalada. Os caminhos abaixo contornam o bloqueio de sites (é
  intencionalmente transparente):
  - outro navegador;
  - outro perfil do Brave;
  - janela anônima, se a extensão não estiver permitida nela;
  - desativar a extensão.
- Sites: o bloqueio vale para a navegação principal da aba. Conteúdo incorporado (iframes de outros
  sites) não é bloqueado.
- Sites com o serviço parado: a extensão aplica as últimas regras recebidas até o fim das sessões,
  mas não recebe sessões novas (nem rotinas).
- Processos filhos que sobrevivem ao programa principal não são encerrados.
- Executáveis essenciais (pasta do Windows, Explorer, Gerenciador de Tarefas, terminais, o próprio
  FocusGuard etc.) são recusados no cadastro.
- Um administrador sempre consegue contornar o bloqueio (parando o serviço ou alterando o
  relógio). O FocusGuard não desabilita ferramentas do sistema nem usa técnicas de ocultação.

## Alvo .NET

A stack definida é .NET 10 LTS, mas o ambiente de desenvolvimento atual só tem o SDK 9.0.315.
Por decisão do usuário, o projeto compila em `net9.0`. O TFM está centralizado em
`Directory.Build.props` (`FocusGuardTfm`): após instalar o SDK 10
(`winget install Microsoft.DotNet.SDK.10`), basta trocar para `net10.0`.

## Estrutura

```text
src/
  FocusGuard.Domain/          Regras puras: caminhos, regras, perfis, rotinas, sessões, níveis, hash de senha
  FocusGuard.Application/     BlockingEngine, FocusService, ProfileService, ScheduleService/Runner, portas
  FocusGuard.Infrastructure/  WMI, Win32, atalhos .lnk, SQLite (migrações), log, Named Pipes (ACL, cliente)
  FocusGuard.Worker/          Motor: Windows Service ou modo console (FocusGuard.Worker.exe)
  FocusGuard.Desktop/         Painel WPF + MVVM, cliente do motor, ícone na bandeja (FocusGuard.exe)
  FocusGuard.NativeHost/      Host de Native Messaging (stdin/stdout ↔ Named Pipe)
tests/
  FocusGuard.UnitTests/       xUnit + FakeTimeProvider + fakes e repositórios em memória
  FocusGuard.IntegrationTests/ WMI/Win32/COM/SQLite/log reais com processo descartável
  FocusGuard.TestTarget/      Executável descartável para testes
extension/                   Extensão MV3 em TypeScript (src, static, test → dist)
installer/                   Serviço (install/uninstall-service.ps1, admin) e host de Native Messaging (HKCU)
tools/generate-icons.ps1      Gera os ícones .ico
docs/                         ARCHITECTURE, PROGRESS, MANUAL_TESTS
```
