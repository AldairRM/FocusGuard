# FocusGuard

Bloqueador local de programas (e, futuramente, sites) para Windows 10/11, voltado à produtividade
pessoal. Funciona offline, sem conta, sem telemetria e sem servidor externo.

> **Estado atual: Etapa 1 — protótipo funcional de bloqueio de programas.**
> O motor roda dentro do aplicativo desktop: **sair do FocusGuard encerra a proteção**.
> Fechar a janela apenas a oculta na bandeja. Veja [docs/PROGRESS.md](docs/PROGRESS.md).

## Requisitos

- Windows 10 (1809+) ou 11, x64.
- .NET SDK 9.0 (o projeto mira .NET 10 LTS; ver "Alvo .NET" abaixo).

## Compilar e testar

```powershell
dotnet build
dotnet test
```

- `tests/FocusGuard.UnitTests`: domínio e motor com relógio e monitor falsos (sem tocar processos reais).
- `tests/FocusGuard.IntegrationTests`: WMI, Win32 e atalhos reais; inicia e encerra **somente** o
  executável descartável `FocusGuard.TestTarget.exe`.

## Executar

```powershell
dotnet run --project src/FocusGuard.Desktop
# ou, após compilar:
src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe
```

Opção `--minimized` inicia apenas na bandeja. Uma segunda execução reabre o painel da instância já aberta.

### Uso

1. Arraste atalhos `.lnk` ou executáveis `.exe` para a janela (ou **+ Adicionar programa…**).
2. Escolha a duração (1 a 1440 minutos; botões rápidos 1/5/25/60) e clique em **Iniciar sessão**.
3. Durante a sessão, programas da lista são encerrados logo após abrirem (e os que já estavam
   abertos são encerrados no início). A lista fica travada até o fim da sessão.
4. Fechar a janela oculta o painel; o ícone na bandeja reabre o painel, mostra o estado e permite
   iniciar/encerrar a sessão ou sair.

Para testar sem arriscar dados, use o executável descartável:
`tests\FocusGuard.TestTarget\bin\Debug\net9.0\FocusGuard.TestTarget.exe` (gerado pelo `dotnet build`).
Roteiro completo em [docs/MANUAL_TESTS.md](docs/MANUAL_TESTS.md).

## Limitações conhecidas (Etapa 1)

- **Encerrar à força pode causar perda de dados** no programa bloqueado.
- O MVP detecta e encerra o processo **depois** que ele inicia; não impede a inicialização.
  Sem privilégio de administrador, o WMI verifica novos processos a cada ~1 s.
- Programas executados como administrador não podem ser encerrados por um FocusGuard sem elevação
  (o app avisa e não fica tentando em laço).
- Sair do FocusGuard, ou encerrá-lo pelo Gerenciador de Tarefas, encerra a proteção. Regras e sessão
  ficam só em memória (persistência chega na Etapa 2; serviço do Windows na Etapa 4).
- Atalhos de internet (`.url`, como jogos da Steam) e apps da Microsoft Store ainda não são suportados.
- Executáveis essenciais (pasta do Windows, Explorer, Gerenciador de Tarefas, terminais, o próprio
  FocusGuard etc.) são recusados no cadastro.
- Um administrador sempre consegue contornar o bloqueio. O FocusGuard não desabilita ferramentas do
  sistema nem usa técnicas de ocultação.

## Alvo .NET

A stack definida é .NET 10 LTS, mas o ambiente de desenvolvimento atual só tem o SDK 9.0.315.
Por decisão do usuário, a Etapa 1 compila em `net9.0`. O TFM está centralizado em
`Directory.Build.props` (`FocusGuardTfm`): após instalar o SDK 10
(`winget install Microsoft.DotNet.SDK.10`), basta trocar para `net10.0`.

## Estrutura

```text
src/
  FocusGuard.Domain/          Regras puras: ExecutablePath, ApplicationRule(Set), FocusSession
  FocusGuard.Application/     BlockingEngine, FocusService, cadastro de regras, portas (interfaces)
  FocusGuard.Infrastructure/  WMI, Win32 (processos), leitura de atalhos .lnk via COM
  FocusGuard.Desktop/         WPF + MVVM, ícone na bandeja (executável FocusGuard.exe)
tests/
  FocusGuard.UnitTests/       xUnit + FakeTimeProvider + fakes
  FocusGuard.IntegrationTests/ WMI/Win32/COM reais com processo descartável
  FocusGuard.TestTarget/      Executável descartável para testes
tools/generate-icons.ps1      Gera os ícones .ico
docs/                         ARCHITECTURE, PROGRESS, MANUAL_TESTS
```
