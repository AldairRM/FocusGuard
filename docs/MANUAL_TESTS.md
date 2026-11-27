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
