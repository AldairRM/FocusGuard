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
