# Testes manuais

Registre o resultado de cada item (OK / Falhou + observação) em `docs/PROGRESS.md`.

## Preparação

```powershell
dotnet build
```

- App: `src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe`
- Executável descartável: `tests\FocusGuard.TestTarget\bin\Debug\net9.0\FocusGuard.TestTarget.exe`
  (abre um console que só espera; pode ser encerrado sem perda de dados).
- Opcional: crie um atalho para o executável descartável (botão direito → Criar atalho) para testar `.lnk`.

## Etapa 1 — Aceite

| # | Passo | Resultado esperado |
|---|---|---|
| 1.1 | Abra o `FocusGuard.exe`. | Janela "FocusGuard", estado **Inativo**, ícone azul (escudo) na bandeja. |
| 1.2 | Arraste o **atalho** do executável descartável para a janela. | Item aparece com o nome do atalho, caminho do `.exe` e "Atalho: …". |
| 1.3 | Arraste o mesmo `.exe` novamente. | Mensagem "… já está na lista"; nada duplicado. |
| 1.4 | Tente adicionar `C:\Windows\notepad.exe` ou `explorer.exe`. | Recusado como essencial ao Windows. |
| 1.5 | Remova o item e adicione-o de novo pelo botão **+ Adicionar programa…** selecionando o `.exe`. | Remoção e cadastro funcionam antes da sessão. |
| 1.6 | Abra o executável descartável (janela de console fica aberta). Clique **1** (minuto) e **Iniciar sessão**. | Estado **Bloqueio ativo**, contagem regressiva, ícone vermelho com cadeado; a janela de console que já estava aberta é fechada; notificação "Programa bloqueado". |
| 1.7 | Tente abrir o executável descartável novamente. | Ele fecha em ~1–2 s; nova notificação/atividade. |
| 1.8 | Durante a sessão, tente remover o item ou adicionar outro. | Botões desabilitados. |
| 1.9 | Feche a janela (X). | Janela some; aviso de que o app continua na bandeja (só na 1ª vez). |
| 1.10 | Com a janela fechada, abra o executável descartável. | Continua sendo encerrado. |
| 1.11 | Clique com o botão direito no ícone da bandeja. | Menu: Abrir painel, Estado com tempo restante, Iniciar sessão (desabilitado), Encerrar sessão, Sair. |
| 1.12 | Clique (esquerdo) no ícone ou em **Abrir painel**. | Painel reabre com o contador correto. |
| 1.13 | Aguarde a expiração. | Estado **Inativo**, notificação "Sessão concluída", ícone azul. |
| 1.14 | Abra o executável descartável. | Abre normalmente e permanece aberto. |
| 1.15 | Inicie nova sessão e clique **Encerrar sessão**. | Sessão termina imediatamente (nível Normal). |
| 1.16 | Inicie sessão e escolha **Sair do FocusGuard** na bandeja. | Confirmação avisando que sair encerra a proteção; **Não** mantém o app; **Sim** fecha e o programa volta a abrir. |
| 1.17 | Com o app aberto, execute `FocusGuard.exe` de novo. | Nenhuma segunda instância; o painel existente é exibido. |

### Depois do aceite (opcional): Steam

Só faça depois dos passos acima. Feche jogos e downloads da Steam antes.

| # | Passo | Resultado esperado |
|---|---|---|
| S.1 | Arraste o atalho **Steam** (ou `steam.exe`) e inicie sessão de 1 min. | Steam aberta é encerrada; ao tentar abrir, é encerrada em ~1–2 s. |
| S.2 | Observe processos auxiliares (`steamwebhelper.exe`). | Normalmente saem junto com a Steam. Se sobrarem, anote (encerramento da árvore de processos é pendência). |
| S.3 | Aguarde a expiração e abra a Steam. | Abre normalmente. |

Observação: atalhos de jogos da Steam são `.url` (`steam://…`) e ainda não são aceitos.

> Na Etapa 2 a tela mudou: os programas agora ficam dentro de perfis. Para repetir o roteiro 1.x,
> use o perfil "Trabalho" e o botão **Encerrar…** do cartão da sessão.

## Etapa 2 — Perfis, persistência e níveis de desbloqueio

Dados: `%LOCALAPPDATA%\FocusGuard\focusguard.db` e logs em `%LOCALAPPDATA%\FocusGuard\logs\`.
Para testar sem mexer nos seus dados reais, abra o app com uma pasta isolada:

```powershell
$env:FOCUSGUARD_DATA_DIR = "$env:TEMP\FocusGuardManual"
src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe
```

(A variável vale só para o terminal em que foi definida. Para os testes de reinício do Windows,
use a pasta padrão.)

### Perfis e cadastro

| # | Passo | Resultado esperado |
|---|---|---|
| 2.1 | Abra o FocusGuard pela primeira vez. | Perfis **Trabalho**, **Estudos** e **Hora de dormir**, todos com nível Normal e sem programas. |
| 2.2 | **+ Novo perfil** → "Teste"; renomeie para "Teste 2"; tente criar "trabalho". | Criação e renomeação funcionam; "trabalho" é recusado (nome repetido). |
| 2.3 | Exclua "Teste 2". Depois tente excluir todos os perfis. | Exclusão funciona; o último perfil não pode ser excluído. |
| 2.4 | Em **Trabalho**, adicione o executável descartável com **+ Arquivo…** (ou arrastando). | Programa aparece só em Trabalho; o resumo do perfil mostra "1 programa". |
| 2.5 | Abra o executável descartável. Em **Estudos**, clique **+ Em execução…** e marque "Mostrar também processos sem janela". | `FocusGuard.TestTarget` aparece na lista (é um console, por isso fica em "sem janela"); ao adicionar, entra só em Estudos. Processos do Windows não aparecem. |
| 2.6 | Feche o FocusGuard pela bandeja (**Sair**) e abra de novo. | Perfis, programas e níveis continuam iguais. |

### Sessões persistentes

| # | Passo | Resultado esperado |
|---|---|---|
| 2.7 | Perfil Trabalho, nível Normal, sessão de **5 min**. Saia pela bandeja (confirme), espere ~1 min e abra de novo. | Notificação "Sessões retomadas"; o contador continua (~4 min), **não** volta para 5:00. O executável descartável volta a ser encerrado. |
| 2.8 | Inicie uma sessão de **10 min** e **reinicie o Windows**. Depois do login, abra o FocusGuard. | Sessão retomada com o tempo restante correto (descontando o tempo do reinício). |
| 2.9 | Inicie uma sessão de 1 min, saia do app, espere 2 min e abra de novo. | Nenhuma sessão ativa; o programa abre normalmente. |

### Níveis de desbloqueio (use sessões de 5 min ou mais)

| # | Passo | Resultado esperado |
|---|---|---|
| 2.10 | **Alterar nível…** → Moderado. Inicie a sessão e clique **Encerrar…**. | Contagem regressiva de 60 s com o botão desabilitado; depois, "Encerrar sessão" encerra. "Continuar focado" mantém a sessão. |
| 2.11 | Nível Difícil → **Encerrar…**. Tente colar (Ctrl+V, menu de contexto) e digite um texto errado. | Colar não funciona; texto errado é recusado; o texto exato (300 caracteres) encerra a sessão. |
| 2.12 | Nível Protegido: tente salvar com senha curta e com confirmação diferente; depois defina uma senha válida. | Erros de validação aparecem; a senha válida é aceita. |
| 2.13 | Com Protegido, **Encerrar…** com a senha errada 5 vezes; depois a certa. | Após 5 erros, bloqueio de 60 s (nem a senha certa é aceita); depois a senha certa encerra. |
| 2.14 | Nível Rigoroso (confirme o aviso). Inicie a sessão. | Cartão mostra "Sem encerramento antecipado"; aviso vermelho no perfil. |
| 2.15 | Durante a sessão rigorosa: tente **Remover** o programa, **Alterar nível…**, **Excluir** o perfil e **Sair** pela bandeja. | Remover e Alterar nível ficam desabilitados; Excluir e Sair são recusados com explicação. Adicionar programas e renomear continuam permitidos. |
| 2.16 | Aguarde o fim da sessão rigorosa. | Sessão termina sozinha; remover/alterar voltam a funcionar. |
| 2.17 | Com sessão de nível acima de Normal ativa, tente **Sair** pela bandeja. | Saída recusada até a sessão terminar ou ser encerrada pelo desafio. |

### Sobreposição e snapshot

| # | Passo | Resultado esperado |
|---|---|---|
| 2.18 | Coloque o executável descartável em Trabalho e em Estudos. Inicie Trabalho (2 min, Normal) e Estudos (5 min). Encerre Trabalho. | Duas sessões no painel; depois de encerrar Trabalho, o programa **continua bloqueado** até Estudos terminar. |
| 2.19 | Perfil com nível Difícil e sessão ativa: remova o programa do perfil e mude o nível para Normal. | Aviso de que as alterações valem para a próxima sessão; o programa continua bloqueado e **Encerrar…** ainda pede o texto de 300 caracteres. |

### Logs e recuperação

| # | Passo | Resultado esperado |
|---|---|---|
| 2.20 | Abra `logs\focusguard.log` na pasta de dados. | Início/fim de sessões, programas encerrados e migrações registrados; **nenhuma senha** ou texto de desbloqueio aparece. |
| 2.21 | (Pasta isolada) Com o app fechado, substitua `focusguard.db` por um arquivo de texto e abra o app. | Mensagem oferece mover o arquivo para backup; **Sim** cria dados novos e mantém `focusguard.db.corrompido-<data>`; **Não** sai sem alterar nada. |

## Etapa 2.5 — Rotinas semanais

Use o perfil **Trabalho** com o executável descartável cadastrado e nível **Normal** (exceto onde
indicado). Para não esperar horários reais, crie rotinas com o **dia de hoje** e horários a poucos
minutos de agora (ex.: agora 14:07 → início 14:09, fim 14:12). A pasta isolada
(`FOCUSGUARD_DATA_DIR`) também serve aqui.

| # | Passo | Resultado esperado |
|---|---|---|
| R.1 | **+ Nova rotina…**: tente salvar sem dia marcado, com início `25:00` e com início igual ao fim. Teste os atalhos **Dias úteis**, **Fins de semana** e **Todos**. | Mensagens de erro claras; nada é salvo. Os atalhos marcam os dias certos. |
| R.2 | Crie a rotina de hoje, início em ~2 min e fim ~3 min depois. Abra o executável descartável. | A lista mostra "próxima: hoje às HH:MM". No horário de início: notificação "Rotina de foco iniciada", cartão "Rotina · termina às HH:MM" em Sessões ativas e o executável descartável é encerrado. |
| R.3 | Aguarde o fim da rotina. | Sessão termina sozinha ("Sessão … concluída"); o programa volta a abrir. A rotina mostra a próxima ocorrência (próxima semana, se só hoje estiver marcado). |
| R.4 | Crie uma rotina que já começou (início 1 min atrás, fim em 10 min). | A sessão começa imediatamente e termina no fim da rotina (não dura 10 min "cheios" a partir de agora). |
| R.5 | Com essa rotina ativa, **Sair** pela bandeja (confirme) e abra o app de novo. | Notificação "Sessões retomadas"; o mesmo fim; **só uma** sessão no painel. |
| R.6 | Saia do app antes do início de uma rotina e abra-o depois que ela começou. | A sessão começa ao abrir, valendo até o fim da rotina. |
| R.7 | Durante uma rotina, clique **Encerrar…** (nível Normal). Aguarde 2 min. | Sessão encerrada e **não** recomeça na mesma ocorrência. |
| R.8 | Rotina começando em 2 min; antes disso, inicie uma sessão manual de **3 min** no mesmo perfil. | Ao iniciar a rotina, nada duplica (o painel mostra a sessão manual). Quando a manual termina, a sessão da rotina começa e vai até o fim da rotina. |
| R.9 | (a) Com uma rotina em andamento e sessão ativa, clique **Desativar**. (b) Crie uma rotina que começa em 2 min, desative-a antes do início, espere passar o início e clique **Ativar**. | (a) A sessão já iniciada continua (aviso "continua até o horário previsto"). (b) Desativada, nada começa; ao ativar dentro do horário, a sessão começa na hora. |
| R.10 | Perfil em nível **Rigoroso** com rotina em andamento. | Cartão "Sem encerramento antecipado". **Editar**, **Desativar/Ativar** e **Excluir** das rotinas ficam desabilitados; **+ Nova rotina…** continua funcionando. Após o fim, os botões voltam. |
| R.11 | Crie uma rotina 22:00–06:00. | A lista mostra "22:00–06:00 (até o dia seguinte)"; o diálogo informa que termina no dia seguinte. |
| R.12 | Rotina em perfil sem programas, em andamento. | Nenhuma sessão é criada (e não há erro). Ao adicionar um programa durante o horário, a sessão começa. |
| R.13 | Exclua um perfil (sem sessão ativa) que tenha rotinas. | Confirmação menciona rotinas; perfil e rotinas somem. |
| R.14 | (Opcional) Rotina em andamento e **reinicie o Windows**; abra o FocusGuard. | Sessão retomada até o fim da rotina, sem duplicar. |

## Etapa 3 — Extensão do Brave

### Preparação (uma vez)

```powershell
dotnet build
cd extension
npm ci            # instala TypeScript e tipos só nesta pasta (nada global)
npm run build     # gera extension\dist
cd ..
powershell -ExecutionPolicy Bypass -File installer\register-native-host.ps1
```

1. No Brave, abra `brave://extensions`, ative **Modo do desenvolvedor**, clique **Carregar sem
   compactação** e escolha a pasta `extension\dist`.
2. Confira que o ID exibido é **`bahlafldgojiijhcpplonckaegaepgnj`** (o host só aceita esse ID).
3. Abra o FocusGuard. Use a pasta padrão de dados ou `FOCUSGUARD_DATA_DIR`; o pipe é o mesmo.

Após mudar o código da extensão: `npm run build` e o botão de recarregar da extensão em
`brave://extensions`.

| # | Passo | Resultado esperado |
|---|---|---|
| 3.1 | Com o FocusGuard aberto, clique no ícone da extensão (popup). | "Conectado ao FocusGuard"; "Nenhuma sessão com sites ativa". No app: "Extensão do Brave: conectada" (verde). |
| 3.2 | No perfil **Trabalho**, aba **Sites**, **+ Site…**: tente `you tube.com` e `ftp://x.com`; depois adicione `youtube.com/shorts` (Bloquear). | Erros claros para os inválidos; o site válido aparece como "Bloqueado · Inclui subdomínios". |
| 3.3 | Inicie uma sessão de **5 min**. Abra `https://www.youtube.com/shorts/` (qualquer Short). | Página de bloqueio do FocusGuard: site, "Bloqueado por uma sessão de foco", perfil **Trabalho**, horário de liberação e contagem regressiva. Badge **ON** no ícone. |
| 3.4 | Abra `https://www.youtube.com` (início) e clique num Short pela interface (sem digitar a URL). | A página inicial abre normalmente; ao entrar no Short (navegação SPA), a aba vai para a página de bloqueio. |
| 3.5 | Encerre a sessão. Deixe uma aba aberta num Short; inicie nova sessão. | A aba já aberta é redirecionada para a página de bloqueio assim que a sessão começa. |
| 3.6 | Em Trabalho, adicione `reddit.com` (Bloquear) e `reddit.com/r/dotnet` (Exceção). Inicie sessão. Abra `reddit.com/r/dotnet`, `reddit.com/r/games` e `old.reddit.com/r/games`. | `/r/dotnet` abre; os outros dois são bloqueados. |
| 3.7 | Em **Estudos**, adicione `reddit.com` (Bloquear). Com Trabalho ativo, inicie Estudos e abra `reddit.com/r/dotnet`. | Bloqueado: a exceção de Trabalho não anula o bloqueio de Estudos. A página mostra **Estudos**. |
| 3.8 | Com uma página de bloqueio aberta, aguarde o fim da sessão (ou encerre pelo app). | A página volta sozinha para o endereço original, que abre normalmente. |
| 3.9 | Inicie sessão de 3 min e **Sair** do FocusGuard (nível Normal). Abra o popup e um site bloqueado. | Popup: "FocusGuard fechado — mantendo as últimas regras"; o site continua bloqueado. Após o horário de fim, é liberado mesmo com o app fechado. |
| 3.10 | Abra o FocusGuard de novo e inicie uma sessão. | Popup volta a "Conectado"; o bloqueio vale imediatamente (sincronização após reconexão). |
| 3.11 | Com sessão ativa e o app fechado, **feche e reabra o Brave**. | O site continua bloqueado até o horário de fim (regras guardadas na extensão). |
| 3.12 | Perfil **Rigoroso** com sessão ativa: tente **Remover** um site bloqueado e criar uma **Exceção**. Depois adicione um novo bloqueio. | Remover e exceção são recusados com explicação; novo bloqueio é aceito (vale na próxima sessão). |
| 3.13 | Crie uma **rotina** que começa em 2 min num perfil com sites. | No horário, a rotina bloqueia os sites (página mostra "rotina de foco"). |
| 3.14 | Rode `installer\unregister-native-host.ps1` e recarregue a extensão. | Popup: "Sem comunicação com o FocusGuard" (com o motivo); regras já recebidas valem até expirar. Rode o `register` de novo para voltar. |
| 3.15 | (Privacidade) Em `brave://extensions` → FocusGuard → "service worker" → Console: `chrome.storage.local.get(null).then(console.log)`. | Só aparecem sessões e regras (perfil, fim, sites); nenhum histórico de navegação. |

## Etapa 4 — Serviço do Windows

> Desde a Etapa 4, "abrir/fechar o FocusGuard" nos roteiros anteriores corresponde a iniciar/parar
> o **serviço** (o painel só mostra e envia comandos). O passo 3.9 passa a ser: com o serviço
> parado, o popup mostra "Serviço FocusGuard sem conexão — mantendo as últimas regras".

### Preparação (uma vez)

1. Feche o FocusGuard atual pela bandeja (**Sair**). Versões até a Etapa 3 rodam o motor dentro do
   painel e usam o mesmo banco.
2. Como usuário comum, na pasta do projeto:

   ```powershell
   dotnet build
   dotnet publish src\FocusGuard.Worker -c Release -o artifacts\worker
   ```

3. Em um PowerShell **como administrador**, na pasta do projeto:

   ```powershell
   powershell -ExecutionPolicy Bypass -File installer\install-service.ps1
   ```

   A saída mostra o usuário dono (o seu) e termina com "Serviço FocusGuard em execução".
4. Abra o painel: `src\FocusGuard.Desktop\bin\Debug\net9.0-windows\FocusGuard.exe`.

| # | Passo | Resultado esperado |
|---|---|---|
| 4.1 | PowerShell comum: `Get-Service FocusGuard \| Select-Object Status, StartType` e `sc.exe qfailure FocusGuard`. | `Running`, `Automatic`; ações de falha: reiniciar após 5000, 10000 e 60000 ms. |
| 4.2 | Olhe o painel. | Sem aviso no topo; perfis, programas, sites e rotinas de antes aparecem (copiados para o serviço). Atividade: "Conectado ao serviço FocusGuard". |
| 4.3 | No perfil de teste com o `FocusGuard.TestTarget.exe`, inicie uma sessão de **10 min**. Abra o TestTarget. | Encerrado em ~1 s; notificação "Programa bloqueado" com o horário de liberação. |
| 4.4 | Bandeja → **Fechar o painel** (confirme). Abra o TestTarget de novo. | O painel some da bandeja e **o TestTarget continua sendo encerrado**. |
| 4.5 | Abra o painel de novo. | A sessão aparece com o tempo restante correto (não reiniciou). |
| 4.6 | Com a sessão ativa, **reinicie o Windows**. Após o login, **sem abrir o painel**, abra o TestTarget. | Encerrado: o serviço iniciou sozinho e retomou a sessão. Ao abrir o painel, o fim é o mesmo de antes. |
| 4.7 | PowerShell **comum**: `Stop-Service FocusGuard`. | Recusado (acesso negado): um usuário comum não para o serviço. |
| 4.8 | PowerShell **comum**: `Get-ChildItem $env:ProgramData\FocusGuard`. | Acesso negado: banco e logs do serviço só para SYSTEM e Administradores. |
| 4.9 | PowerShell **como administrador**: `Stop-Process -Name FocusGuard.Worker -Force` (simula uma queda). Observe o painel. | Aviso "conexão perdida" no topo e comandos desabilitados; em até ~10 s o serviço volta sozinho (`Get-Service`: Running), o painel reconecta e a sessão continua. |
| 4.10 | Perfil **Rigoroso**: inicie uma sessão e tente **Encerrar** e **Alterar nível**. | Recusados pelo serviço; o painel explica. Fechar o painel continua permitido e o bloqueio segue. |
| 4.11 | Perfil **Protegido** (senha) e **Difícil**: encerre antes do fim. | Senha errada recusada, certa aceita; Difícil exige o texto. Tudo validado pelo serviço. |
| 4.12 | Com o serviço rodando: `dotnet run --project src\FocusGuard.Worker`. | Recusa iniciar: "O serviço FocusGuard já está em execução; o modo console não é necessário." |
| 4.13 | Brave: recarregue a extensão. Abra o popup; inicie uma sessão com sites e **feche o painel**. | Popup "Conectado ao FocusGuard"; os sites são bloqueados mesmo com o painel fechado. |
| 4.14 | **Emergência**: PowerShell como administrador, `Stop-Service FocusGuard` durante uma sessão rigorosa. Abra o TestTarget. Depois `Start-Service FocusGuard`. | Parado: o TestTarget abre normalmente e o painel mostra o aviso. Iniciado: a sessão volta (mesmo fim) e o TestTarget é encerrado de novo. |
| 4.15 | (Diagnóstico) PowerShell como administrador: `Get-Content $env:ProgramData\FocusGuard\logs\engine.log -Tail 30`. | Mostra "Motor iniciando (serviço)", a fonte WMI (esperado: `Win32_ProcessStartTrace`) e as sessões; nenhuma senha ou texto de desbloqueio. |
| 4.16 | (Opcional, no fim) PowerShell como administrador: `installer\uninstall-service.ps1`. | Serviço removido; `%ProgramFiles%\FocusGuard` apagado; dados mantidos em `%ProgramData%\FocusGuard`. Para voltar: `install-service.ps1`. |
