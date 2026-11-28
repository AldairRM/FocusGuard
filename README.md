# FocusGuard

Bloqueador local de programas e sites (Brave) para Windows 10/11, voltado à produtividade
pessoal. Funciona offline, sem conta, sem telemetria e sem servidor externo.

> **Estado atual: Etapa 3 — sites no Brave (extensão + NativeHost), além de perfis, rotinas e níveis.**
> O motor roda dentro do aplicativo desktop. Perfis e sessões ficam salvos e a sessão é retomada
> ao reabrir o FocusGuard, mas **enquanto ele estiver fechado não há bloqueio nem rotinas** (serviço do
> Windows chega na Etapa 4). A extensão do Brave mantém as últimas regras de sites até expirarem. Fechar a janela apenas a oculta na bandeja. Veja [docs/PROGRESS.md](docs/PROGRESS.md).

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
  Também testa o Named Pipe e o executável `FocusGuard.NativeHost.exe` reais (pipe com nome único).
- `extension/test`: correspondência de sites, precedência entre perfis e equivalência das regras
  DNR geradas (`node:test`).

## Executar

```powershell
dotnet run --project src/FocusGuard.Desktop
# ou, após compilar:
src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe
```

Opção `--minimized` inicia apenas na bandeja. Uma segunda execução reabre o painel da instância já aberta.

### Dados locais

| Item | Local |
|---|---|
| Banco SQLite (perfis, regras, rotinas, sessões) | `%LOCALAPPDATA%\FocusGuard\focusguard.db` |
| Logs (rotação: 1 MB × 6 arquivos) | `%LOCALAPPDATA%\FocusGuard\logs\focusguard.log` |

Para testes isolados, defina `FOCUSGUARD_DATA_DIR` com um caminho absoluto antes de abrir o app.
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
3. Com o FocusGuard aberto, o popup da extensão mostra "Conectado ao FocusGuard".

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

### Sair e recuperação de emergência

- **Sair** pela bandeja só é permitido sem sessões ativas ou com sessões de nível Normal (com
  confirmação); a sessão fica salva e é retomada ao reabrir. Logoff e desligamento nunca são
  bloqueados.
- Emergência (ex.: sessão rigorosa iniciada por engano): o FocusGuard não desabilita o Gerenciador
  de Tarefas. Encerrar o processo `FocusGuard.exe` suspende o bloqueio, mas a sessão continua salva
  e é retomada ao reabrir até o horário previsto. Para descartar **todos** os dados (perfis e
  sessões), com o app fechado renomeie `%LOCALAPPDATA%\FocusGuard\focusguard.db`.
- Isso é intencional e transparente: quem controla a própria conta do Windows consegue contornar o
  bloqueio. O objetivo é criar atrito contra distrações, não ser à prova de administrador.

## Limitações conhecidas

- **Encerrar à força pode causar perda de dados** no programa bloqueado.
- O MVP detecta e encerra o processo **depois** que ele inicia; não impede a inicialização.
  Sem privilégio de administrador, o WMI verifica novos processos a cada ~1 s.
- Programas executados como administrador não podem ser encerrados por um FocusGuard sem elevação
  (o app avisa e não fica tentando em laço).
- Com o FocusGuard fechado não há bloqueio e as rotinas não começam; ele não inicia sozinho com o
  Windows (Etapas 4/6). Deixe-o minimizado na bandeja para as rotinas funcionarem.
- Atalhos de internet (`.url`, como jogos da Steam) e apps da Microsoft Store ainda não são suportados.
- Sites: só o Brave com a extensão instalada. Os caminhos abaixo contornam o bloqueio de sites (é
  intencionalmente transparente):
  - outro navegador;
  - outro perfil do Brave;
  - janela anônima, se a extensão não estiver permitida nela;
  - desativar a extensão.
- Sites: o bloqueio vale para a navegação principal da aba. Conteúdo incorporado (iframes de outros
  sites) não é bloqueado.
- Sites com o FocusGuard fechado: a extensão aplica as últimas regras recebidas até o fim das
  sessões, mas não recebe sessões novas (nem rotinas).
- Processos filhos que sobrevivem ao programa principal não são encerrados.
- Executáveis essenciais (pasta do Windows, Explorer, Gerenciador de Tarefas, terminais, o próprio
  FocusGuard etc.) são recusados no cadastro.
- Um administrador sempre consegue contornar o bloqueio (inclusive alterando o relógio). O
  FocusGuard não desabilita ferramentas do sistema nem usa técnicas de ocultação.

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
  FocusGuard.Infrastructure/  WMI, Win32, atalhos .lnk, SQLite (migrações), log em arquivo
  FocusGuard.Desktop/         WPF + MVVM, diálogos, ícone na bandeja (executável FocusGuard.exe)
  FocusGuard.NativeHost/      Host de Native Messaging (stdin/stdout ↔ Named Pipe)
tests/
  FocusGuard.UnitTests/       xUnit + FakeTimeProvider + fakes e repositórios em memória
  FocusGuard.IntegrationTests/ WMI/Win32/COM/SQLite/log reais com processo descartável
  FocusGuard.TestTarget/      Executável descartável para testes
extension/                   Extensão MV3 em TypeScript (src, static, test → dist)
installer/                   Registro/remoção do host de Native Messaging (HKCU)
tools/generate-icons.ps1      Gera os ícones .ico
docs/                         ARCHITECTURE, PROGRESS, MANUAL_TESTS
```
