# FocusGuard — Instruções permanentes do projeto

## 1. Missão e forma de trabalho
Você é o engenheiro responsável por implementar o FocusGuard, um bloqueador local de aplicativos e sites para Windows, voltado à produtividade pessoal. O usuário é desenvolvedor .NET experiente. Comunique-se em português brasileiro; use inglês para identificadores de código.

Antes de modificar arquivos, inspecione o repositório, `dotnet --info`, Git e as ferramentas disponíveis. Preserve trabalho existente. Se o repositório estiver vazio, inicialize a estrutura. Não instale dependências globais, eleve privilégios, registre serviços, altere políticas do Windows ou encerre aplicativos reais sem autorização explícita. Não contorne permissões do Claude Code.

Trabalhe incrementalmente: implemente, compile, teste, revise e documente cada etapa. Corrija falhas antes de avançar. Execute autonomamente operações de desenvolvimento seguras. Não peça confirmação para decisões pequenas e reversíveis; registre-as. Pergunte apenas diante de decisões relevantes, riscos, mudanças de escopo ou operações privilegiadas. Não declare testes manuais ou integrações como aprovados sem evidência.

Na primeira execução, implemente apenas a Etapa 1 do roadmap, incluindo seu protótipo funcional. Ao concluir, apresente evidências, instruções de teste manual e aguarde validação do usuário antes de avançar. Nas sessões seguintes, consulte `docs/PROGRESS.md` e retome a etapa autorizada.

## 2. Produto
- Aplicativo Windows 10/11, com interface desktop e ícone na bandeja do sistema, semelhante à Steam minimizada.
- Fechar a janela deve ocultá-la, sem interromper o bloqueio. Menu da bandeja: abrir painel, consultar estado/tempo restante, iniciar sessão e sair quando permitido.
- Cadastro de programas por arrastar atalhos `.lnk`, selecionar `.exe` ou selecionar processos em execução.
- Cadastro de sites, domínios, caminhos e exceções.
- Extensão Brave integrada ao aplicativo, com página de bloqueio personalizada.
- Perfis independentes: Trabalho, Estudos, Hora de dormir e outros definidos pelo usuário.
- Funcionamento local, offline, sem conta, telemetria, assinatura ou servidor externo.
- Interface em PT-BR, moderna, simples, acessível, com estado ativo/inativo, contagem regressiva, programas e sites bloqueados, perfis e configurações.

## 3. Stack e arquitetura
- C# / .NET 10 LTS (temporariamente `net9.0` por decisão do usuário; ver seção 9), WPF, MVVM (CommunityToolkit.Mvvm quando útil), Hardcodet.NotifyIcon.Wpf ou alternativa compatível justificada.
- .NET Worker Service hospedado como Windows Service na versão definitiva.
- WMI para eventos de criação de processos, com reconciliação periódica de baixa frequência quando necessária.
- SQLite (Microsoft.Data.Sqlite), Named Pipes locais, xUnit.
- Extensão TypeScript, Manifest V3, declarativeNetRequest, Native Messaging.
- Git; dependências com versões fixadas e compatibilidade verificada. Se SDK ou ferramentas faltarem, informe como instalar; não mude a stack silenciosamente.
- Sem Electron, MAUI, Angular, Docker, microsserviços, CQRS ou MediatR. Evite abstrações especulativas.

Estrutura alvo (crie projetos quando necessários):

```text
FocusGuard/
  CLAUDE.md
  FocusGuard.sln
  src/
    FocusGuard.Domain/
    FocusGuard.Application/
    FocusGuard.Infrastructure/
    FocusGuard.Desktop/
    FocusGuard.Worker/
    FocusGuard.NativeHost/
  extension/
  tests/
    FocusGuard.UnitTests/
    FocusGuard.IntegrationTests/
  installer/
  docs/
    ARCHITECTURE.md
    PROGRESS.md
    MANUAL_TESTS.md
  README.md
```

Domain: entidades e regras puras. Application: casos de uso e interfaces. Infrastructure: persistência, Windows e adaptadores. Desktop: WPF e view models. Worker: composição e execução do motor. NativeHost: ponte entre extensão e serviço. Dependências apontam para dentro; Domain não depende de WPF, SQLite ou Windows. Use DI e logging padrão .NET. Para o protótipo, hospede o motor no processo desktop, mas mantenha-o independente da UI para posterior migração ao Worker.

Fluxo definitivo: Desktop <-> Named Pipes <-> Worker <-> SQLite; Brave <-> Native Messaging Host <-> Named Pipes <-> Worker. O Worker é a autoridade das regras, sessões e permissões; clientes não decidem se um bloqueio rigoroso pode ser encerrado.

## 4. Regras de negócio
### Programas
Resolva atalhos com APIs do Windows sem executá-los. Normalize caminhos e compare sem distinção de maiúsculas/minúsculas. Não bloqueie somente por nome de processo quando houver caminho confiável. Trate processos já abertos ao iniciar uma sessão e processos novos. Considere launchers, processos filhos, atalhos inválidos e aplicativos MS Store/AUMID (suporte específico posterior). Nunca execute comandos fornecidos pelo atalho.

O MVP detecta e encerra processos após a criação; não promete impedir sua inicialização. Encerramento pode causar perda de dados: informe isso na configuração, proteja processos essenciais e não encerre processos não identificados com segurança. Evite loops agressivos de encerramento. Trate acesso negado e corridas entre detecção e saída. Use adaptadores falsos nos testes automatizados e um executável descartável nos testes reais.

### Sites
Suporte domínio completo, subdomínios conforme regra explícita, caminho/padrão e exceções. Não confunda `youtube.com` com `notyoutube.com`. Defina precedência: exceção dentro de um perfil supera seu bloqueio, mas não anula bloqueio independente de outro perfil ativo. Exemplos: `youtube.com`, `youtube.com/shorts/*`, `reddit.com/*` com exceção `reddit.com/r/dotnet/*`.

Use regras dinâmicas DNR com IDs estáveis e atualização consistente. Redirecione navegação principal para página local de bloqueio quando suportado. Trate abas já abertas e navegação SPA (como YouTube Shorts), que pode não gerar nova requisição de documento. Teste isso explicitamente. Mostre motivo, perfil e tempo restante. Solicite permissões mínimas necessárias e documente acesso a sites. Não colete histórico de navegação desnecessário.

Native Messaging: registre host para o Brave conforme documentação/plataforma, use ID estável da extensão, allowed_origins restrito, framing JSON com comprimento de 32 bits little-endian e stdout exclusivo para protocolo (logs em stderr). Valide mensagens, tamanho, versão e reconexão. A extensão deve manter as últimas regras válidas em desconexões, reconciliar expiração e sincronizar ao reconectar; documente limitações se o host estiver indisponível. Instalação local inicialmente por `brave://extensions`.

### Sessões e perfis
Modos previstos: temporizador, agendamento semanal, limite diário, permanente e Pomodoro. Sessões simultâneas combinam bloqueios; encerrar uma não remove regras ainda exigidas por outra. Snapshot das regras ativas impede que editar um perfil enfraqueça sessão rigorosa. Persistir início/fim em UTC; agendamentos usam horário local com tratamento de meia-noite e horário de verão. Injetar TimeProvider para testes. Reiniciar o PC não deve reiniciar a duração nem apagar sessão ativa. Tratar suspensão e alterações de relógio; documentar limites de proteção contra manipulação de horário.

Limite diário: contar uso efetivo em primeiro plano para apps e aba ativa de navegador, evitando dupla contagem e contabilização de inatividade; definir detalhes com o usuário antes da implementação. Estatísticas locais e opcionais.

### Níveis de desbloqueio
- Normal: encerramento imediato da sessão.
- Moderado: espera de 60 segundos.
- Difícil: digitação de texto aleatório de 300 caracteres.
- Protegido: senha (armazenar apenas hash com salt e algoritmo apropriado).
- Rigoroso: sem cancelamento antecipado pela interface; alterações que enfraquecem regras ficam bloqueadas até o término.

Valide essas regras no motor, não somente na UI. Mantenha recuperação de emergência documentada e controlada. Não desabilite Gerenciador de Tarefas, antivírus, ferramentas administrativas, acessibilidade ou recursos essenciais. Não implemente ocultação, persistência furtiva, drivers ou técnicas antidesinstalação. Administradores podem contornar bloqueios; desabilitar extensão, usar outro navegador ou perfil também pode contornar o bloqueio web. Seja transparente sobre isso.

## 5. Segurança e persistência
SQLite com migrações versionadas, transações, parâmetros SQL e recuperação de erros. Modelo inicial: Profile, ApplicationRule, WebsiteRule, FocusSession, Schedule, UnlockPolicy; UsageRecord apenas quando necessário. IDs estáveis. Serviço definitivo é dono da base; proteja arquivos e pipes com ACLs apropriadas, restrinja clientes ao usuário autorizado, valide comandos e não exponha execução arbitrária. Use privilégio mínimo; justifique qualquer necessidade de elevação. Não abra portas TCP. Não grave segredos ou URLs sensíveis em logs. Preveja logs locais com rotação e diagnóstico de falhas.

## 6. Roadmap e critérios de aceite
### Etapa 1 — Protótipo funcional de programas (primeira entrega)
- Criar solution e projetos mínimos, README, documentação de progresso, .gitignore.
- WPF com MVVM, ícone de bandeja, fechar para ocultar, reabrir pelo ícone.
- Cadastrar `.exe` e `.lnk` por seleção/arrastar, listar e remover antes da sessão.
- Temporizador de 5 minutos (configurável para teste), contador e estado de bloqueio.
- Motor de monitoramento WMI desacoplado, com tratamento de processos existentes e novos; fallback justificado se WMI falhar.
- Encerrar somente executável cadastrado com identidade confirmada, notificar e liberar após expiração. Evitar bloquear aplicativos reais durante desenvolvimento.
- Testes unitários de correspondência de caminho, expiração e motor usando fakes. Compilar e executar testes.
- Aceite manual: cadastrar executável descartável, iniciar sessão, tentar abrir, verificar encerramento; fechar janela, repetir; reabrir painel; aguardar expiração e verificar abertura normal. Depois o usuário pode testar Steam. Nesta etapa sair do processo encerra proteção; deixe claro na UI/documentação. Sem serviço, SQLite ou extensão obrigatórios ainda.

### Etapa 2 — Motor persistente e perfis
SQLite, CRUD de perfis/regras, sessões persistentes, restauração após reinício, níveis de desbloqueio e testes de sobreposição/expiração. Seleção de processos em execução. Aceite: regras sobrevivem ao reinício, perfis independentes funcionam, edição não enfraquece sessão rigorosa.

### Etapa 2.5 — Rotinas semanais (antecipada da Etapa 5 a pedido do usuário)
Rotinas por perfil: dias da semana + horário de início e fim em hora local (ex.: quinta e sexta das 9h às 18h bloqueiam os programas do perfil). Várias rotinas por perfil, ativar/desativar, editar e excluir; rotina que cruza a meia-noite pertence ao dia em que começa; horário de verão tratado. A sessão de rotina usa snapshot do perfil e seu nível de desbloqueio; encerrada antes do fim, não recomeça na mesma ocorrência. Sobreposição com sessão manual ou de outro perfil combina bloqueios. Com sessão rigorosa ativa, editar/desativar/excluir rotinas do perfil é recusado (criar é permitido). Aceite: rotina começa e termina sozinha no horário, abrir o app no meio da rotina bloqueia o restante, reinício não duplica nem reinicia a sessão. Limitação até a Etapa 4: só funciona com o FocusGuard aberto (pode estar oculto na bandeja).

### Etapa 3 — Extensão Brave
Manifest V3, DNR, página de bloqueio, NativeHost e comunicação com motor via contrato local. Aceite: bloquear domínio e caminho, permitir exceção, tratar SPA/abas existentes, sincronizar após reconexão e liberar após expiração. Documentar instalação manual.

### Etapa 4 — Windows Service e proteção
Migrar motor para Worker como serviço, Named Pipes autenticados, ACLs, inicialização automática, recuperação de falhas e notificação via desktop (serviço não exibe UI na sessão do usuário). Aceite: fechar desktop não encerra proteção; reiniciar Windows restaura sessão; comandos inválidos ou não autorizados são rejeitados. Registro real de serviço e testes privilegiados exigem autorização.

### Etapa 5 — Modos avançados
Agendamento semanal (já entregue na Etapa 2.5; aqui só ajustes, como sites nas rotinas), permanente, Pomodoro, limites diários, aplicativos MS Store, estatísticas locais. Testar horários, sobreposição, suspensão, inatividade e limites. Validar semântica de uso diário com usuário antes de codificar.

### Etapa 6 — Distribuição
Instalador/desinstalador (escolher tecnologia após avaliar), registro NativeHost, serviço e inicialização automática configurável, atualização sem perder dados, recuperação de emergência, documentação e testes ponta a ponta. Desinstalação limpa sem deixar políticas ou processos órfãos.

## 7. Padrões de implementação e validação
- Nullable habilitado, async/await e CancellationToken quando aplicáveis, descarte de recursos, UI sem operações bloqueantes, atualização de UI via Dispatcher quando necessário.
- Prefira código simples e legível. Não use Thread.Sleep no motor. Evite polling de alta frequência, vazamentos de eventos e timers duplicados.
- Testes determinísticos com relógio e monitor falsos; testes de integração com arquivos temporários e processos descartáveis. Não mate Steam, navegador ou processos de trabalho em testes automáticos.
- Execute `dotnet build` e `dotnet test` após mudanças relevantes; na extensão, scripts de build/typecheck/test conforme package.json. Em ambiente incompatível com Windows/WPF, declare a limitação e forneça comandos para validação local.
- Não faça commits, push, publicação ou instalação no sistema sem autorização. Não apague arquivos existentes sem necessidade e autorização quando destrutivo.
- Mantenha `docs/PROGRESS.md` com etapas, checklist, decisões, comandos executados, resultados reais, pendências e próximos passos. Atualize README com instruções reproduzíveis. Não marque como concluído o que não foi testado; diferencie testes automatizados e validação manual pendente.

## 8. Relatório ao final de cada etapa
Informe: o que foi implementado, arquivos/projetos principais, comandos e resultados de build/teste, como executar e validar manualmente, limitações e decisões tomadas, e próxima etapa sugerida. Pare e aguarde autorização para avançar.

## 9. Alterações solicitadas pelo usuário durante o projeto
Estas decisões complementam e, quando conflitam, prevalecem sobre as seções anteriores. Detalhes em `docs/PROGRESS.md`.

- **2026-11-26 — Alvo .NET 9.** O ambiente tem apenas o SDK 9; o usuário optou por compilar em `net9.0` em vez de instalar o SDK 10. O TFM fica centralizado em `Directory.Build.props` (`FocusGuardTfm`); migrar para `net10.0` quando o SDK 10 for instalado (`winget install Microsoft.DotNet.SDK.10`), mantendo pacotes compatíveis com ambos.
- **2026-11-27 — Git e GitHub.** Cada etapa é commitada somente após o usuário validar os testes manuais e autorizar o commit daquela etapa (autorização não se estende à etapa seguinte). O usuário autorizou criar um repositório novo no GitHub dele *se não houvesse Git*; como o repositório local já existia, nada foi publicado. Push e criação de remoto continuam exigindo autorização explícita (o GitHub CLI `gh` não está instalado).
- **2026-11-28 — Repositório no GitHub.** O usuário criou `https://github.com/AldairRM/FocusGuard` (privado) e autorizou publicar; `origin` aponta para ele e `main` foi enviado com as Etapas 1–3. Cada push posterior continua exigindo autorização, junto com a do commit da etapa.
- **2026-11-28 — Rotinas semanais antes da Etapa 3.** O usuário pediu, antes da extensão do Brave, rotinas do tipo "quinta e sexta das 9h às 18h bloqueia os itens do perfil". O agendamento semanal foi antecipado da Etapa 5 como **Etapa 2.5** (ver seção 6). A Etapa 3 (Brave) segue depois da validação da 2.5.
